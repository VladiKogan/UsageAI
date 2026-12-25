import type { ChildProcessWithoutNullStreams } from "node:child_process";
import { randomUUID } from "node:crypto";
import { access, readdir, readFile, readlink } from "node:fs/promises";
import { createServer } from "node:net";
import * as path from "node:path";
import { UsageProviderError } from "../errors";
import { clampPercent, type UsageClient, type UsageMetric, type UsageSnapshot } from "../model";
import {
  collectProcessOutput,
  findExecutable,
  findWindowsPowerShell,
  normalizeToken,
  parseRetryAfter,
  readBoundedText,
  requestJson,
  spawnSecure,
  userHome,
} from "../security";
import { getArray, getNumber, getObject, getString, isObject, parseDate } from "./json";

const quotaEndpoint = "https://cloudcode-pa.googleapis.com/v1internal:retrieveUserQuota";
const codeAssistEndpoint = "https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist";
const tokenRefreshEndpoint = "https://oauth2.googleapis.com/token";
const notSignedInMessage = "Google Gemini is not signed in. Run `agy` to sign in, then refresh.";
const signInAgainMessage = "Google Gemini sign-in has expired. Run `agy` to sign in again, then refresh.";
/**
 * Google stopped serving Gemini CLI OAuth quota to individual, AI Pro and Ultra accounts in June 2026.
 * Signing in again cannot fix it, so it must never read like an expired sign-in.
 */
export const consumerTierShutdownMessage =
  "Google no longer serves Gemini CLI quota for this plan. Use Antigravity or `agy` instead, then refresh.";

interface GeminiCredentials {
  readonly accessToken?: string;
  readonly refreshToken?: string;
  readonly idToken?: string;
  readonly expiresAt?: number;
  readonly sourcePath: string;
}

interface GeminiUsageDependencies {
  readonly fetchAntigravity: (signal?: AbortSignal) => Promise<UsageSnapshot | undefined>;
  readonly fetchAgy: (signal?: AbortSignal) => Promise<UsageSnapshot | undefined>;
  /** Hub only, never the `agy -p /usage` read behind it. Used for the serving-hub short cut. */
  readonly fetchAgyHub?: (signal?: AbortSignal) => Promise<UsageSnapshot | undefined>;
  readonly hasAgyHub?: () => boolean;
  readonly resetAgyBackoff?: () => void;
  readonly loadCredentials: () => Promise<GeminiCredentials>;
  /** Only for the error shown once every path failed: tells "not installed" from "not answering". */
  readonly hasAgyCli?: () => Promise<boolean>;
}

/**
 * The error shown once every Gemini path failed. The Gemini CLI fallback runs last, so its message
 * alone would hide that the Antigravity paths returned nothing too. The first sentence stays the
 * actionable one, because the desktop card shows only that much. Only a sign-in failure gets a
 * sign-in hint: a rate limit or an outage keeps its own message. "Returned no usage" rather than "not
 * found", because a running IDE whose port or token could not be used ends up here as well. Shared
 * wording with the desktop app's `GeminiUsageClient.CombinedError`.
 */
export function combinedGeminiError(agyInstalled: boolean, geminiCliMessage: string): string {
  const tried = agyInstalled
    ? "Antigravity (IDE or editor extension) and `agy` returned no usage"
    : "Antigravity (IDE or editor extension) returned no usage and `agy` is not installed";
  const expired = geminiCliMessage === signInAgainMessage;
  const shutDown = geminiCliMessage === consumerTierShutdownMessage;
  if (expired || shutDown || geminiCliMessage === notSignedInMessage) {
    // Only the Gemini CLI is known to be signed out: agy may be signed in but slow or backing off,
    // and the Antigravity IDE may be installed without the standalone CLI. So the headline blames no
    // sign-in and asks for a check rather than an install.
    const action = agyInstalled
      ? "Check that `agy` is signed in, then refresh."
      : "Sign in to Antigravity or install `agy`, then refresh.";
    const cli = shutDown
      ? "Google no longer serves Gemini CLI quota for this plan"
      : expired
        ? "the Gemini CLI sign-in has expired"
        : "the Gemini CLI is not signed in";
    return `Google Gemini usage is unavailable. ${action} ${tried}, and ${cli}.`;
  }
  const cliMessage = /[.!?]$/.test(geminiCliMessage) ? geminiCliMessage : `${geminiCliMessage}.`;
  return `${cliMessage} ${tried} before the Gemini CLI fallback.`;
}

export interface AntigravityProcess {
  readonly pid: number;
  readonly tokens: readonly string[];
  readonly hintedPort?: number;
  /**
   * Set for an `agy --hub` an editor extension runs: it is queried over plain HTTP on exactly this
   * port, never on its other listening ports. Unset for an Antigravity IDE language server.
   */
  readonly hubPort?: number;
  /**
   * The hub was started with `--app_data_dir`, as Google's Antigravity editor extension does. UsageAI
   * never passes it to its own hubs, so a hub without it belongs to another UsageAI instance: still
   * usable, but tried last, since on a host without a shared sign-in it is the signed-out one.
   */
  readonly editorHub?: boolean;
}

/** The candidate that answered last, so a later refresh can skip the process listing. */
export interface AntigravityCandidate {
  readonly pid: number;
  readonly port: number;
  readonly token: string;
  readonly hub: boolean;
}

export interface AntigravityProbeDependencies {
  readonly detectProcesses: () => Promise<readonly AntigravityProcess[]>;
  readonly listeningPorts: (pid: number) => Promise<readonly number[]>;
  readonly query: (port: number, token: string, signal?: AbortSignal) => Promise<UsageSnapshot | undefined>;
  /** Queries an editor extension's hub. Without it, hub candidates are skipped. */
  readonly queryHub?: (port: number, token: string, signal?: AbortSignal) => Promise<UsageSnapshot | undefined>;
  /** UsageAI's own hub child, which the serving-hub short cut already asks; it is never a candidate. */
  readonly ownHubPid?: () => number | undefined;
  /** Where the last answering candidate is remembered; the default lives for the session. */
  readonly memory?: { last?: AntigravityCandidate | undefined };
}

export class GeminiUsageClient implements UsageClient {
  public readonly id = "gemini";
  public readonly displayName = "Google Gemini";
  public readonly signInCommand = "agy login";
  public readonly accountUrl = "https://aistudio.google.com/";
  private refreshedCredentials: GeminiCredentials | undefined;
  private agyRetryAfter = 0;

  public constructor(private readonly dependencies: GeminiUsageDependencies = {
    fetchAntigravity: tryFetchAntigravitySnapshot,
    fetchAgy: tryFetchAgySnapshot,
    fetchAgyHub: tryFetchAgyHubSnapshot,
    hasAgyHub: hasActiveAgyHub,
    resetAgyBackoff: clearHubStartBackoff,
    loadCredentials,
    hasAgyCli,
  }) {}

  /**
   * Clears both agy backoffs so a refresh the user asked for retries the official CLI at once.
   * Without this a single missed hub start would keep the per-refresh `agy -p /usage` fallback, and
   * its console flash, in place for the whole backoff window.
   */
  public onForcedRefresh(): void {
    this.agyRetryAfter = 0;
    this.dependencies.resetAgyBackoff?.();
  }

  public async getUsage(signal?: AbortSignal): Promise<UsageSnapshot> {
    // Once a hub is serving this session, prefer it: the Antigravity IDE probe costs a PowerShell
    // child process on every refresh and reports the same quota buckets. This asks the hub alone,
    // so a hub that has stopped answering falls through to the ordered chain below instead of
    // spawning `agy -p /usage` ahead of the backoff meant to suppress it.
    if (this.dependencies.hasAgyHub?.() === true) {
      const hubbed = await (this.dependencies.fetchAgyHub ?? this.dependencies.fetchAgy)(signal);
      if (hubbed) {
        return hubbed;
      }
    }

    const antigravity = await this.dependencies.fetchAntigravity(signal);
    if (antigravity) {
      return antigravity;
    }

    const agyWasSkipped = Date.now() < this.agyRetryAfter;
    if (!agyWasSkipped) {
      const agy = await this.dependencies.fetchAgy(signal);
      if (agy) {
        return agy;
      }
      this.agyRetryAfter = Date.now() + 30 * 60_000;
    }

    try {
      return await this.getGeminiCliUsage(signal);
    } catch (error) {
      // The immediate agy retry below is the point of this path, so release the hub backoff too.
      this.agyRetryAfter = 0;
      this.dependencies.resetAgyBackoff?.();
      if (agyWasSkipped) {
        const recovered = await this.dependencies.fetchAgy(signal);
        if (recovered) {
          return recovered;
        }
      }
      // A cancelled refresh reports nothing, so it skips the agy lookup the combined error needs.
      if (signal?.aborted || !(error instanceof UsageProviderError)) {
        throw error;
      }
      // The Gemini CLI is only the last fallback, so its error alone would hide why the Antigravity
      // paths, usually the ones that matter, returned nothing.
      const agyInstalled = await (this.dependencies.hasAgyCli ?? (async () => true))();
      throw new UsageProviderError(combinedGeminiError(agyInstalled, error.message), error.retryAfterMs, { cause: error });
    }
  }

  private async getGeminiCliUsage(signal?: AbortSignal): Promise<UsageSnapshot> {
    let credentials: GeminiCredentials;
    try {
      credentials = await this.dependencies.loadCredentials();
    } catch (error) {
      throw new UsageProviderError(
        notSignedInMessage,
        0,
        { cause: error },
      );
    }
    credentials = await this.ensureFreshCredentials(credentials, signal);
    if (!credentials.accessToken) {
      throw new UsageProviderError("Gemini OAuth credentials do not contain a valid access token.");
    }
    return this.fetchCloudSnapshot(credentials, signal);
  }

  private async fetchCloudSnapshot(
    credentials: GeminiCredentials,
    signal?: AbortSignal,
  ): Promise<UsageSnapshot> {
    const codeAssist = await loadCodeAssist(credentials, signal);
    try {
      const response = await requestJson(quotaEndpoint, {
        method: "POST",
        allowedHosts: ["cloudcode-pa.googleapis.com"],
        headers: {
          Authorization: `Bearer ${credentials.accessToken ?? ""}`,
          "Content-Type": "application/json",
        },
        body: quotaRequestBody(codeAssist.project),
        ...(signal ? { signal } : {}),
      });
      if (response.status === 401) {
        throw new UsageProviderError(signInAgainMessage);
      }
      if (response.status === 403) {
        // Google's consumer-tier shutdown answers loadCodeAssist with an UNSUPPORTED_CLIENT
        // ineligible tier and this request with 403 SUBSCRIPTION_REQUIRED. Any other 403 stays a
        // sign-in problem.
        throw new UsageProviderError(codeAssist.consumerTierShutDown ? consumerTierShutdownMessage : signInAgainMessage);
      }
      if (response.status === 429) {
        throw new UsageProviderError("Google Cloud API rate-limited the quota request.", parseRetryAfter(response.headers));
      }
      if (response.status < 200 || response.status >= 300) {
        throw new UsageProviderError(`Google Gemini API returned HTTP ${response.status} while reading usage.`);
      }
      return parseGeminiQuotaResponse(response.data, codeAssist.plan, extractJwtString(credentials.idToken, "email"));
    } catch (error) {
      if (error instanceof UsageProviderError) {
        throw error;
      }
      throw new UsageProviderError(
        "Could not read Gemini usage because the provider returned invalid or unavailable data.",
        0,
        { cause: error },
      );
    }
  }

  private async ensureFreshCredentials(
    credentials: GeminiCredentials,
    signal?: AbortSignal,
  ): Promise<GeminiCredentials> {
    if (this.refreshedCredentials?.sourcePath === credentials.sourcePath &&
        this.refreshedCredentials.accessToken &&
        (this.refreshedCredentials.expiresAt ?? 0) > Date.now() + 300_000) {
      return this.refreshedCredentials;
    }
    if (credentials.accessToken && (!credentials.expiresAt || credentials.expiresAt > Date.now() + 300_000)) {
      return credentials;
    }
    if (!credentials.refreshToken) {
      throw new UsageProviderError(signInAgainMessage);
    }
    const client = await resolveOAuthClientCredentials();
    const body = new URLSearchParams({
      client_id: client.id,
      client_secret: client.secret,
      refresh_token: credentials.refreshToken,
      grant_type: "refresh_token",
    }).toString();
    try {
      const response = await requestJson(tokenRefreshEndpoint, {
        method: "POST",
        allowedHosts: ["oauth2.googleapis.com"],
        headers: { "Content-Type": "application/x-www-form-urlencoded" },
        body,
        ...(signal ? { signal } : {}),
      });
      if (response.status < 200 || response.status >= 300) {
        throw new UsageProviderError(signInAgainMessage);
      }
      const accessToken = normalizeToken(getString(response.data, "access_token"));
      if (!accessToken) {
        throw new UsageProviderError("Google returned an empty access token upon refresh.");
      }
      const expiresIn = Math.max(60, Math.min(604_800, getNumber(response.data, "expires_in") ?? 3_600));
      const idToken = normalizeToken(getString(response.data, "id_token")) ?? credentials.idToken;
      const refreshed: GeminiCredentials = {
        ...credentials,
        accessToken,
        ...(idToken ? { idToken } : {}),
        expiresAt: Date.now() + expiresIn * 1000,
      };
      this.refreshedCredentials = refreshed;
      return refreshed;
    } catch (error) {
      if (error instanceof UsageProviderError) {
        throw error;
      }
      throw new UsageProviderError(signInAgainMessage, 0, { cause: error });
    }
  }
}

/**
 * A model's remaining fraction. Google's protobuf JSON omits a zero value, so a quota block that still
 * has its reset time but no fraction is exhausted; a block with neither (a model with no quota at all,
 * such as "Gemini 4 Argon") says nothing and is skipped. Mirrors the desktop `QuotaFraction`.
 */
export function quotaFraction(remainingFraction: number | undefined, resetsAt: string | undefined): number | undefined {
  return remainingFraction ?? (resetsAt === undefined ? undefined : 0);
}

export function parseGeminiQuotaResponse(
  root: unknown,
  planFromCodeAssist?: string,
  accountEmail?: string,
): UsageSnapshot {
  const buckets = getArray(root, "buckets");
  if (!buckets) {
    throw new UsageProviderError("Gemini returned account details without quota buckets.");
  }
  const quotas = new Map<string, { readonly remaining: number; readonly resetsAt?: string }>();
  for (const bucket of buckets) {
    const modelId = getString(bucket, "modelId");
    if (!modelId) {
      continue;
    }
    const resetsAt = parseDate(getString(bucket, "resetTime"));
    const remaining = quotaFraction(getNumber(bucket, "remainingFraction"), resetsAt);
    if (remaining === undefined) {
      continue;
    }
    const existing = quotas.get(modelId);
    if (!existing || remaining < existing.remaining) {
      quotas.set(modelId, { remaining, ...(resetsAt ? { resetsAt } : {}) });
    }
  }
  if (quotas.size === 0) {
    throw new UsageProviderError("Gemini quota response contained no valid model quota buckets.");
  }
  const entries = [...quotas.entries()];
  const pro = entries.filter(([id]) => /pro/i.test(id)).sort((a, b) => a[1].remaining - b[1].remaining)[0];
  const flash = entries.filter(([id]) => /flash/i.test(id)).sort((a, b) => a[1].remaining - b[1].remaining)[0];
  const primary = pro ?? flash ?? entries[0];
  if (!primary) {
    throw new UsageProviderError("Gemini quota response contained no valid model quota buckets.");
  }
  const metrics: UsageMetric[] = [geminiModelMetric(primary[0], primary[1])];
  if (pro && flash && pro[0].toLowerCase() !== flash[0].toLowerCase()) {
    metrics.push(geminiModelMetric(flash[0], flash[1]));
  }
  return {
    plan: planFromCodeAssist?.trim() || "Gemini",
    metrics,
    fetchedAt: new Date().toISOString(),
    providerId: "gemini",
    providerName: "Google Gemini",
    ...(accountEmail ? { accountName: accountEmail } : {}),
  };
}

export function parseAntigravityUserStatus(root: unknown): UsageSnapshot | undefined {
  const userStatus = getObject(root, "userStatus");
  if (!userStatus) {
    return undefined;
  }
  const accountName = getString(userStatus, "email");
  const userTier = getObject(userStatus, "userTier");
  const planInfo = getObject(getObject(userStatus, "planStatus"), "planInfo");
  const plan = getString(userTier, "name")
    ?? getString(userTier, "description")
    ?? getString(planInfo, "planDisplayName")
    ?? getString(planInfo, "planName")
    ?? "Google AI Pro";
  const configs = getArray(getObject(userStatus, "cascadeModelConfigData"), "clientModelConfigs") ?? [];
  const grouped = new Map<string, Array<{ readonly remaining: number; readonly resetsAt?: string }>>();
  for (const config of configs) {
    const label = getString(config, "label");
    const quotaInfo = getObject(config, "quotaInfo");
    if (!label || !quotaInfo) {
      continue;
    }
    const resetsAt = parseDate(getString(quotaInfo, "resetTime"));
    const remaining = quotaFraction(getNumber(quotaInfo, "remainingFraction"), resetsAt);
    if (remaining === undefined) {
      continue;
    }
    const entry: { readonly remaining: number; readonly resetsAt?: string } = {
      remaining,
      ...(resetsAt ? { resetsAt } : {}),
    };
    const group = modelGroupName(label);
    const values = grouped.get(group) ?? [];
    if (!values.some((value) => Math.abs(value.remaining - entry.remaining) < 0.001 && value.resetsAt === entry.resetsAt)) {
      values.push(entry);
      grouped.set(group, values);
    }
  }
  const order = ["Gemini Models", "Claude and GPT models"];
  const metrics: UsageMetric[] = [];
  for (const [group, values] of [...grouped].sort((a, b) => order.indexOf(a[0]) - order.indexOf(b[0]))) {
    values.forEach((value, index) => metrics.push({
      name: values.length > 1 ? `${group} (Limit ${index + 1})` : group,
      kind: "rolling",
      usedPercent: clampPercent((1 - value.remaining) * 100),
      ...(value.resetsAt ? { resetsAt: value.resetsAt } : {}),
      durationMinutes: 1_440,
    }));
  }
  if (metrics.length === 0) {
    return undefined;
  }
  return {
    plan,
    metrics,
    fetchedAt: new Date().toISOString(),
    providerId: "gemini",
    providerName: "Google Gemini",
    ...(accountName ? { accountName } : {}),
  };
}

const antigravityMemory: { last?: AntigravityCandidate | undefined } = {};

export async function tryFetchAntigravitySnapshot(
  signal?: AbortSignal,
  dependencies: AntigravityProbeDependencies = {
    detectProcesses: detectAntigravityProcesses,
    listeningPorts,
    query: queryAntigravity,
    queryHub: queryDiscoveredHub,
    ownHubPid: () => activeHub?.child.pid,
    memory: antigravityMemory,
  },
): Promise<UsageSnapshot | undefined> {
  const ask = (candidate: AntigravityCandidate) =>
    (candidate.hub ? dependencies.queryHub : dependencies.query)?.(candidate.port, candidate.token, signal);
  try {
    // The candidate that answered last skips the process listing, which costs a PowerShell child
    // on Windows. Its token came from that pid's command line, which cannot change while the
    // process lives, and ownership is still re-read right before the token is sent.
    const remembered = dependencies.memory?.last;
    if (remembered) {
      if ((await dependencies.listeningPorts(remembered.pid)).includes(remembered.port)) {
        const snapshot = await ask(remembered);
        if (snapshot) {
          return snapshot;
        }
      }
      if (dependencies.memory) {
        dependencies.memory.last = undefined;
      }
    }

    const ownHub = dependencies.ownHubPid?.();
    // Antigravity IDE language servers first, as before; then editor-extension hubs; then hubs other
    // UsageAI instances started.
    const rank = (processInfo: AntigravityProcess) =>
      processInfo.hubPort === undefined ? 0 : processInfo.editorHub ? 1 : 2;
    const processes = [...await dependencies.detectProcesses()]
      .filter((processInfo) => processInfo.pid !== ownHub && (processInfo.hubPort === undefined || dependencies.queryHub))
      .sort((left, right) => rank(left) - rank(right));
    for (const processInfo of processes) {
      const hub = processInfo.hubPort !== undefined;
      const ownedPorts = await dependencies.listeningPorts(processInfo.pid);
      const ports = hub
        // A hub serves only on the port its command line names; its other sockets are not the API.
        ? ownedPorts.filter((port) => port === processInfo.hubPort)
        : processInfo.hintedPort && ownedPorts.includes(processInfo.hintedPort)
          ? [processInfo.hintedPort, ...ownedPorts.filter((port) => port !== processInfo.hintedPort)]
          : ownedPorts;
      if (ports.length === 0) {
        continue;
      }
      // Ownership is re-read after the candidate list is built and before any token is sent, so
      // a port the process has released in between is never handed a CSRF token. Here that is
      // one `netstat` child process per language server: the desktop re-reads per candidate
      // because its lookup is an in-process IP Helper call, but at 15-33 ms a spawn this loop
      // would pay it up to 32 times per refresh for the same guarantee.
      const stillOwned = await dependencies.listeningPorts(processInfo.pid);
      for (const port of ports.slice(0, 32)) {
        if (!stillOwned.includes(port)) {
          continue;
        }
        for (const token of processInfo.tokens) {
          const candidate = { pid: processInfo.pid, port, token, hub };
          const snapshot = await ask(candidate);
          if (snapshot) {
            if (dependencies.memory) {
              dependencies.memory.last = candidate;
            }
            return snapshot;
          }
        }
      }
    }
  } catch {
    // Antigravity probing is best effort; Gemini CLI OAuth remains available.
  }
  return undefined;
}

interface AgyHub {
  readonly child: ChildProcessWithoutNullStreams;
  readonly port: number;
  readonly token: string;
}

const hubReadyTimeoutMs = 20_000;
/** How long a hub that failed to start is left alone before it is tried again. */
export const hubRetryIntervalMs = 30 * 60_000;
let activeHub: AgyHub | undefined;
let pendingHub: Promise<AgyHub | undefined> | undefined;
let hubRetryAfterMs = 0;

/**
 * The Antigravity CLI serves the same quota summary from a long-lived `--hub` server. Reusing one hub
 * for the session keeps refreshes free of child processes, which matters on Windows because `agy -p`
 * boots every configured MCP server through `cmd.exe`, and those grandchildren can flash a console.
 * A hub that never becomes ready is negatively cached, because the `agy -p` fallback starts a child
 * process per refresh and is exactly what the hub exists to avoid.
 */
async function ensureAgyHub(): Promise<AgyHub | undefined> {
  if (activeHub && activeHub.child.exitCode === null && !activeHub.child.killed) {
    return activeHub;
  }
  activeHub = undefined;
  if (shouldSkipHubStart()) {
    return undefined;
  }
  pendingHub ??= startAgyHub().finally(() => {
    pendingHub = undefined;
  });
  return pendingHub;
}

/** True while a hub start that just failed should not be attempted again. */
export function shouldSkipHubStart(now: number = Date.now()): boolean {
  return now < hubRetryAfterMs;
}

/** Holds off further hub starts after one failed to become ready. */
export function recordHubStartFailure(now: number = Date.now()): void {
  hubRetryAfterMs = now + hubRetryIntervalMs;
}

/** Clears the hub start backoff. Called once a hub answers, and when the session's hub is freed. */
export function clearHubStartBackoff(): void {
  hubRetryAfterMs = 0;
}

/**
 * Command line for the session's hub. Older CLI builds read the CSRF token from their own environment;
 * builds from 2026-09 onwards mint their own unless `--csrf_token` supplies one, which is how the
 * Antigravity IDE provisions the language server it starts. `--app_data_dir` is deliberately omitted:
 * the CLI's default data directory is the one holding the Antigravity sign-in.
 */
export function agyHubArguments(port: number, token: string): readonly string[] {
  return ["--hub", `--hub-port=${port}`, `--csrf_token=${token}`];
}

async function startAgyHub(): Promise<AgyHub | undefined> {
  const executable = await findAgyExecutable();
  if (!executable) {
    recordHubStartFailure();
    return undefined;
  }
  const port = await reserveLoopbackPort();
  if (!port) {
    recordHubStartFailure();
    return undefined;
  }
  // The hub authenticates callers with a token supplied when it starts, so minting one here keeps the
  // socket usable by this extension alone. Both the flag and the environment form are sent so either
  // CLI build authenticates this extension.
  const token = randomUUID();
  const child = spawnSecure(
    executable,
    [...agyHubArguments(port, token)],
    ["ANTIGRAVITY_CLI_PATH", "GOOGLE_CLOUD_PROJECT", "NODE_EXTRA_CA_CERTS", "SSL_CERT_DIR", "SSL_CERT_FILE"],
    { ...agyOwnedEnvironment, ANTIGRAVITY_CSRF_TOKEN: token },
  );
  child.stdin.end();
  child.stdout.resume();
  child.stderr.resume();
  child.on("error", () => undefined);
  child.once("exit", () => {
    if (activeHub?.child === child) {
      activeHub = undefined;
    }
  });

  const deadline = Date.now() + hubReadyTimeoutMs;
  while (Date.now() < deadline) {
    if (child.exitCode !== null || child.signalCode !== null) {
      recordHubStartFailure();
      return undefined;
    }
    // Nothing is sent until the child itself listens on the port: before that, anything answering
    // there is another process.
    if (await ownsLoopbackPort(child.pid, port) && await queryHubQuotaSummary(port, token) !== undefined) {
      activeHub = { child, port, token };
      clearHubStartBackoff();
      return activeHub;
    }
    await abortableDelay(400);
  }
  try { child.kill(); } catch { /* It already exited. */ }
  recordHubStartFailure();
  return undefined;
}

/**
 * True while the process still listens on the port at 127.0.0.1. Asked before this extension's own
 * hub is sent its token, exactly as a discovered hub is: the port is picked by binding and releasing
 * it before the child starts, so until the child has bound it, and again if it ever lets go, whoever
 * else binds that loopback port (any account on this machine can) would be handed the token. Mirrors
 * the desktop `AgyUsageProbe.OwnsListeningPort`.
 */
export async function ownsLoopbackPort(
  pid: number | undefined,
  port: number,
  ports: (pid: number) => Promise<readonly number[]> = listeningPorts,
): Promise<boolean> {
  if (pid === undefined || !validPort(port)) {
    return false;
  }
  try {
    return (await ports(pid)).includes(port);
  } catch {
    return false;
  }
}

/** True while a hub started by this session is still running. */
export function hasActiveAgyHub(): boolean {
  return activeHub !== undefined && activeHub.child.exitCode === null && !activeHub.child.killed;
}

/** Frees the session's hub. Called from the extension's deactivate hook. */
export function disposeAgyHub(): void {
  const hub = activeHub;
  activeHub = undefined;
  clearHubStartBackoff();
  if (!hub) {
    return;
  }
  try { hub.child.kill(); } catch { /* It already exited. */ }
}

async function reserveLoopbackPort(): Promise<number | undefined> {
  return new Promise<number | undefined>((resolve) => {
    const server = createServer();
    server.unref();
    server.once("error", () => resolve(undefined));
    server.listen(0, "127.0.0.1", () => {
      const address = server.address();
      const port = typeof address === "object" && address ? address.port : undefined;
      server.close(() => resolve(port !== undefined && validPort(port) ? port : undefined));
    });
  });
}

/**
 * A hub fetches the quota summary from Google on its first request and caches it: measured against
 * an editor extension's cold hub, that first call took 1.4 s once and passed 5 s once, then 1-2 ms.
 */
export const hubQuotaSummaryTimeoutMs = 15_000;

async function requestHub<T = unknown>(
  port: number,
  token: string,
  method: string,
  signal?: AbortSignal,
  timeoutMs = 5_000,
): Promise<T | undefined> {
  try {
    const response = await requestJson<T>(
      `http://127.0.0.1:${port}/exa.language_server_pb.LanguageServerService/${method}`,
      {
        method: "POST",
        allowedHosts: ["127.0.0.1"],
        allowLoopbackPlaintext: true,
        timeoutMs,
        headers: {
          "Connect-Protocol-Version": "1",
          "X-Codeium-Csrf-Token": token,
          "Content-Type": "application/json",
        },
        // This service rejects unknown request fields, and both calls take no arguments.
        body: "{}",
        ...(signal ? { signal } : {}),
      },
    );
    return response.status >= 200 && response.status < 300 ? response.data : undefined;
  } catch {
    return undefined;
  }
}

async function queryHubQuotaSummary(
  port: number,
  token: string,
  signal?: AbortSignal,
  timeoutMs?: number,
): Promise<readonly UsageMetric[] | undefined> {
  const data = await requestHub(port, token, "RetrieveUserQuotaSummary", signal, timeoutMs);
  if (data === undefined) {
    return undefined;
  }
  const metrics = parseAntigravityQuotaSummary(data);
  return metrics.length > 0 ? metrics : undefined;
}

/**
 * An editor extension's `agy --hub`, found by the Antigravity probe. Unlike UsageAI's own hub it may
 * be cold, so this follows the IDE probe: the fast `GetUserStatus` is required, and the quota summary
 * gets a longer wait and is merged when it answers. Without it this refresh still returns the status
 * reading rather than falling through to starting a second hub; the next one gets the cached summary.
 */
export async function queryDiscoveredHub(
  port: number,
  token: string,
  signal?: AbortSignal,
): Promise<UsageSnapshot | undefined> {
  const status = parseAntigravityUserStatus(await requestHub(port, token, "GetUserStatus", signal));
  if (!status) {
    return undefined;
  }
  const summary = await queryHubQuotaSummary(port, token, signal, hubQuotaSummaryTimeoutMs);
  return summary ? { ...status, metrics: mergeQuotaSummary(status.metrics, summary) } : status;
}

/**
 * Asks only the hub. The serving-hub short cut in `getUsage` uses this: falling through to
 * `agy -p /usage` there would reintroduce the per-refresh child process the hub exists to avoid,
 * and would do it ahead of the backoff that is supposed to suppress exactly that.
 */
async function tryFetchAgyHubSnapshot(signal?: AbortSignal): Promise<UsageSnapshot | undefined> {
  const hub = await ensureAgyHub();
  if (!hub) {
    return undefined;
  }
  // Re-read on every refresh, immediately before the token is sent: a hub that no longer owns its
  // port is treated like one that stopped answering.
  if (!await ownsLoopbackPort(hub.child.pid, hub.port)) {
    return undefined;
  }
  const metrics = await queryHubQuotaSummary(hub.port, hub.token, signal);
  if (!metrics) {
    return undefined;
  }
  const status = parseAntigravityUserStatus(await requestHub(hub.port, hub.token, "GetUserStatus", signal));
  return status
    ? { ...status, metrics: mergeQuotaSummary(status.metrics, metrics) }
    : {
      plan: "Antigravity",
      metrics,
      fetchedAt: new Date().toISOString(),
      providerId: "gemini",
      providerName: "Google Gemini",
    };
}

async function tryFetchAgySnapshot(signal?: AbortSignal): Promise<UsageSnapshot | undefined> {
  return (await tryFetchAgyHubSnapshot(signal)) ?? await tryFetchAgyPrintSnapshot(signal);
}

/** Fallback for CLI builds without `--hub`: one short-lived `agy -p /usage` read. */
async function tryFetchAgyPrintSnapshot(signal?: AbortSignal): Promise<UsageSnapshot | undefined> {
  const executable = await findAgyExecutable();
  if (!executable) {
    return undefined;
  }

  const child = spawnSecure(
    executable,
    ["-p", "/usage", "--output-format", "json", "--print-timeout=12s"],
    ["ANTIGRAVITY_CLI_PATH", "GOOGLE_CLOUD_PROJECT", "NODE_EXTRA_CA_CERTS", "SSL_CERT_DIR", "SSL_CERT_FILE"],
    { ...agyOwnedEnvironment },
  );
  child.stdin.end();
  let stdout = "";
  child.stdout.setEncoding("utf8");
  child.stderr.setEncoding("utf8");
  child.stdout.on("data", (chunk: string) => {
    stdout = (stdout + chunk).slice(0, 262_144);
  });
  // Always drain stderr, but never retain or surface the CLI's account/login diagnostics.
  child.stderr.on("data", () => undefined);

  const probeController = new AbortController();
  const timeout = setTimeout(() => probeController.abort(new Error("The Antigravity CLI probe timed out.")), 15_000);
  timeout.unref();
  const abortFromCaller = () => probeController.abort(
    signal?.reason instanceof Error ? signal.reason : new Error("Operation cancelled."),
  );
  signal?.addEventListener("abort", abortFromCaller, { once: true });
  try {
    await new Promise<void>((resolve) => {
      child.once("exit", () => resolve());
      child.once("error", () => resolve());
      probeController.signal.addEventListener("abort", () => resolve(), { once: true });
    });
  } finally {
    clearTimeout(timeout);
    signal?.removeEventListener("abort", abortFromCaller);
    if (child.exitCode === null) {
      try { child.kill(); } catch { /* It already exited. */ }
    }
  }

  return parseAgyUsageOutput(stdout);
}

async function hasAgyCli(): Promise<boolean> {
  return (await findAgyExecutable()) !== undefined;
}

export async function findAgyExecutable(): Promise<string | undefined> {
  const configured = process.env.ANTIGRAVITY_CLI_PATH?.trim().replace(/^"|"$/g, "");
  if (configured && path.isAbsolute(configured)) {
    try {
      await access(configured);
      return path.resolve(configured);
    } catch {
      // Continue through official install locations.
    }
  }

  const candidates = agyExecutableCandidates();
  for (const candidate of candidates.slice(0, 1)) {
    if (!candidate || !path.isAbsolute(candidate)) {
      continue;
    }
    try {
      await access(candidate);
      return candidate;
    } catch {
      // Try the next well-known location.
    }
  }

  const fromPath = await findExecutable(process.platform === "win32" ? ["agy.exe"] : ["agy"]);
  if (fromPath) {
    return fromPath;
  }

  for (const candidate of candidates.slice(1)) {
    if (!candidate || !path.isAbsolute(candidate)) {
      continue;
    }
    try {
      await access(candidate);
      return candidate;
    } catch {
      // Try the next well-known location.
    }
  }
  return undefined;
}

/**
 * The official login, `agy login`, which signs in through the browser and exits; nothing when agy is
 * not installed. A version before it (1.5.28) opens plain, since its terminal UI asks for the
 * sign-in. The version is asked only when the user presses Sign in, never on a refresh.
 */
export async function findAgyLogin(
  readVersion: (executable: string) => Promise<string | undefined> = readAgyVersion,
): Promise<{ readonly executable: string; readonly args: readonly string[] } | undefined> {
  const executable = await findAgyExecutable();
  return executable ? { executable, args: hasLoginCommand(await readVersion(executable)) ? ["login"] : [] } : undefined;
}

/** False only for a version known to be older; one that cannot be read counts as current. */
export function hasLoginCommand(version: string | undefined): boolean {
  const parts = /^(\d+)\.(\d+)\.(\d+)/.exec(version?.trim() ?? "")?.slice(1).map(Number);
  if (!parts) {
    return true;
  }
  const [major = 0, minor = 0, patch = 0] = parts;
  return major !== 1 ? major > 1 : minor !== 5 ? minor > 5 : patch >= 28;
}

async function readAgyVersion(executable: string): Promise<string | undefined> {
  try {
    const result = await collectProcessOutput(spawnSecure(executable, ["--version"], [], { ...agyOwnedEnvironment }), 3_000, 256);
    return result.exitCode === 0 ? result.stdout : undefined;
  } catch {
    return undefined;
  }
}

export function agyExecutableCandidates(): readonly string[] {
  const executable = process.platform === "win32" ? "agy.exe" : "agy";
  const extensionBackend = path.join(userHome(), ".gemini", "bin", executable);
  return process.platform === "win32"
    ? [extensionBackend, path.join(process.env.LOCALAPPDATA ?? "", "agy", "bin", executable)]
    : [extensionBackend, path.join(userHome(), ".local", "bin", executable), "/opt/homebrew/bin/agy", "/usr/local/bin/agy"];
}

export function parseAgyUsageOutput(output: string): UsageSnapshot | undefined {
  if (!output.trim()) {
    return undefined;
  }
  let root: unknown;
  try {
    root = JSON.parse(output) as unknown;
  } catch {
    const start = output.indexOf("{");
    const end = output.lastIndexOf("}");
    if (start < 0 || end <= start) return undefined;
    try {
      root = JSON.parse(output.slice(start, end + 1)) as unknown;
    } catch {
      return undefined;
    }
  }
  const quota = findQuotaContainer(root, 0);
  const metrics = quota ? parseAntigravityQuotaSummary(quota) : [];
  if (metrics.length === 0) return undefined;
  const accountName = findNestedString(root, ["email", "accountEmail"]);
  return {
    plan: findNestedString(root, ["plan", "planName", "tier"]) ?? "Antigravity",
    metrics,
    fetchedAt: new Date().toISOString(),
    providerId: "gemini",
    providerName: "Google Gemini",
    ...(accountName ? { accountName } : {}),
  };
}

function findQuotaContainer(value: unknown, depth: number): unknown | undefined {
  if (depth > 12) return undefined;
  if (parseAntigravityQuotaSummary(value).length > 0) return value;
  if (typeof value === "string" && value.length <= 262_144) {
    try {
      return findQuotaContainer(JSON.parse(value) as unknown, depth + 1);
    } catch {
      return undefined;
    }
  }
  if (Array.isArray(value)) {
    for (const child of value) {
      const found = findQuotaContainer(child, depth + 1);
      if (found) return found;
    }
  } else if (isObject(value)) {
    for (const child of Object.values(value)) {
      const found = findQuotaContainer(child, depth + 1);
      if (found) return found;
    }
  }
  return undefined;
}

function findNestedString(value: unknown, names: readonly string[]): string | undefined {
  if (Array.isArray(value)) {
    for (const child of value) {
      const found = findNestedString(child, names);
      if (found) return found;
    }
  } else if (isObject(value)) {
    for (const [name, child] of Object.entries(value)) {
      if (names.some((candidate) => candidate.toLowerCase() === name.toLowerCase()) && typeof child === "string") {
        return child;
      }
      const found = findNestedString(child, names);
      if (found) return found;
    }
  }
  return undefined;
}

function abortableDelay(milliseconds: number, signal?: AbortSignal): Promise<void> {
  return new Promise((resolve, reject) => {
    const timer = setTimeout(resolve, milliseconds);
    timer.unref();
    signal?.addEventListener("abort", () => {
      clearTimeout(timer);
      reject(signal.reason instanceof Error ? signal.reason : new Error("Operation cancelled."));
    }, { once: true });
  });
}

async function queryAntigravity(
  port: number,
  csrfToken: string,
  signal?: AbortSignal,
): Promise<UsageSnapshot | undefined> {
  try {
    const response = await requestJson(
      `https://127.0.0.1:${port}/exa.language_server_pb.LanguageServerService/GetUserStatus`,
      {
        method: "POST",
        allowedHosts: ["127.0.0.1"],
        allowLoopbackSelfSigned: true,
        timeoutMs: 5_000,
        headers: {
          "Connect-Protocol-Version": "1",
          "X-Codeium-Csrf-Token": csrfToken,
          "Content-Type": "application/json",
        },
        body: JSON.stringify({
          metadata: { ideName: "antigravity", extensionName: "antigravity", ideVersion: "unknown", locale: "en" },
        }),
        ...(signal ? { signal } : {}),
      },
    );
    if (response.status < 200 || response.status >= 300) {
      return undefined;
    }
    const snapshot = parseAntigravityUserStatus(response.data);
    if (!snapshot) {
      return undefined;
    }
    const summary = await queryAntigravityQuotaSummary(port, csrfToken, signal);
    return summary.length > 0 ? { ...snapshot, metrics: mergeQuotaSummary(snapshot.metrics, summary) } : snapshot;
  } catch {
    return undefined;
  }
}

async function queryAntigravityQuotaSummary(
  port: number,
  csrfToken: string,
  signal?: AbortSignal,
): Promise<readonly UsageMetric[]> {
  try {
    const response = await requestJson(
      `https://127.0.0.1:${port}/exa.language_server_pb.LanguageServerService/RetrieveUserQuotaSummary`,
      {
        method: "POST",
        allowedHosts: ["127.0.0.1"],
        allowLoopbackSelfSigned: true,
        timeoutMs: 5_000,
        headers: {
          "Connect-Protocol-Version": "1",
          "X-Codeium-Csrf-Token": csrfToken,
          "Content-Type": "application/json",
        },
        body: JSON.stringify({ request: {}, forceRefresh: false }),
        ...(signal ? { signal } : {}),
      },
    );
    return response.status >= 200 && response.status < 300
      ? parseAntigravityQuotaSummary(response.data)
      : [];
  } catch {
    return [];
  }
}

export function parseAntigravityQuotaSummary(root: unknown): readonly UsageMetric[] {
  const groups = quotaSummaryGroups(root);
  if (!groups) {
    return [];
  }
  const parsed: Array<{ readonly groupOrder: number; readonly windowOrder: number; readonly sourceOrder: number; readonly metric: UsageMetric }> = [];
  let sourceOrder = 0;
  for (const group of groups) {
    const groupName = getString(group, "displayName") ?? getString(group, "name");
    const buckets = getArray(group, "buckets");
    if (!groupName || !buckets) {
      continue;
    }
    for (const bucket of buckets) {
      const remaining = getNumber(bucket, "remainingFraction")
        ?? getNumber(bucket, "remaining_fraction")
        ?? getNumber(getObject(bucket, "remaining"), "remainingFraction")
        ?? getNumber(getObject(bucket, "remaining"), "remaining_fraction");
      if (remaining === undefined) {
        continue;
      }
      const window = classifySummaryWindow(bucket);
      const resetsAt = parseDate(getString(bucket, "resetTime") ?? getString(bucket, "reset_time"));
      parsed.push({
        groupOrder: /^(Gemini Models)$/i.test(groupName) ? 0 : /Claude|GPT/i.test(groupName) ? 1 : 2,
        windowOrder: window.order,
        sourceOrder: sourceOrder++,
        metric: {
          name: `${groupName} (${window.name})`,
          kind: window.kind,
          usedPercent: clampPercent((1 - remaining) * 100),
          ...(resetsAt ? { resetsAt } : {}),
          ...(window.durationMinutes !== undefined ? { durationMinutes: window.durationMinutes } : {}),
        },
      });
    }
  }
  return parsed
    .sort((left, right) => left.groupOrder - right.groupOrder || left.windowOrder - right.windowOrder || left.sourceOrder - right.sourceOrder)
    .map(({ metric }) => metric);
}

function quotaSummaryGroups(root: unknown): readonly unknown[] | undefined {
  return getArray(root, "groups")
    ?? getArray(getObject(root, "response"), "groups")
    ?? getArray(getObject(getObject(root, "response"), "quotaSummary"), "groups")
    ?? getArray(getObject(root, "quotaSummary"), "groups");
}

function classifySummaryWindow(bucket: unknown): {
  readonly name: string;
  readonly kind: "session" | "rolling";
  readonly durationMinutes?: number;
  readonly order: number;
} {
  const displayName = getString(bucket, "displayName") ?? getString(bucket, "name");
  const descriptor = [getString(bucket, "bucketId") ?? getString(bucket, "id"), displayName, getString(bucket, "window")]
    .filter(Boolean)
    .join(" ")
    .toLowerCase();
  if (/week|7-day|7 day|7d/.test(descriptor)) {
    return { name: "Weekly", kind: "rolling", durationMinutes: 10_080, order: 1 };
  }
  if (/5-hour|5 hour|5h|five|session/.test(descriptor)) {
    return { name: "5-hour", kind: "session", durationMinutes: 300, order: 0 };
  }
  return { name: displayName?.trim() || "Quota", kind: "rolling", order: 2 };
}

export function mergeQuotaSummary(
  currentMetrics: readonly UsageMetric[],
  summaryMetrics: readonly UsageMetric[],
): readonly UsageMetric[] {
  const groupName = (metricName: string) => {
    const suffix = metricName.lastIndexOf(" (");
    return suffix > 0 ? metricName.slice(0, suffix) : metricName;
  };
  const groups = [...new Set(summaryMetrics.map((metric) => groupName(metric.name)))];
  const merged: UsageMetric[] = [];
  // The summary names every window a group has, so it is the whole answer for that group. The status
  // reading carries no window name; on a weekly-only plan (Google AI Plus) it is the weekly window
  // again, and borrowing it as "5-hour" showed one limit twice. Mirrors the desktop.
  for (const group of groups) {
    merged.push(...summaryMetrics.filter((metric) => groupName(metric.name).toLowerCase() === group.toLowerCase()));
  }
  merged.push(...currentMetrics.filter((metric) => !groups.some((group) =>
    metric.name.toLowerCase() === group.toLowerCase() || metric.name.toLowerCase().startsWith(`${group.toLowerCase()} (`))));
  return merged;
}

async function detectAntigravityProcesses(): Promise<AntigravityProcess[]> {
  if (process.platform === "win32") {
    const result = await collectProcessOutput(
      spawnSecure(await findWindowsPowerShell(), ["-NoProfile", "-NonInteractive", "-Command", antigravityProcessQuery]),
      3_000,
      262_144,
    );
    return parseAntigravityProcessLines(result.stdout);
  }

  const ps = await findExecutable(["ps"]);
  if (!ps || typeof process.getuid !== "function") {
    return [];
  }
  const result = await collectProcessOutput(spawnSecure(ps, ["-ax", "-ww", "-o", "uid=,pid=,command="]), 3_000, 262_144);
  return parseAntigravityProcessLines(ownProcessLines(result.stdout, process.getuid()));
}

/**
 * One CIM query for both kinds of candidate. The WQL `-Filter` is evaluated by the provider, which
 * measured about 390 ms against about 700 ms for listing every process and filtering it with
 * `Where-Object`. Other users' processes come back without a command line, so they never qualify.
 */
export const antigravityProcessQuery =
  "Get-CimInstance Win32_Process -Filter \"Name LIKE '%language_server%' OR Name = 'agy.exe'\" | ForEach-Object { \"$($_.ProcessId)`t$($_.CommandLine)\" }";

/**
 * Keeps the `pid command` part of `ps -o uid=,pid=,command=` rows owned by `uid`. `ps -ax` lists every
 * user's processes, and on a shared host another user could run a look-alike that would otherwise
 * feed UsageAI made-up quota data.
 */
export function ownProcessLines(stdout: string, uid: number): string {
  const lines: string[] = [];
  for (const line of stdout.split(/\r?\n/)) {
    const match = line.match(/^\s*(\d+)\s+(\d+\s+.*)$/);
    if (match?.[1] && match[2] && Number(match[1]) === uid) {
      lines.push(match[2]);
    }
  }
  return lines.join("\n");
}

function flagValue(command: string, flag: string): string | undefined {
  return command.match(new RegExp(`(?:^|\\s)"?--${flag}(?:\\s+|\\s*=\\s*)"?([^\\s"]+)`))?.[1];
}

export function parseAntigravityProcessLines(stdout: string): AntigravityProcess[] {
  const results: AntigravityProcess[] = [];
  for (const line of stdout.split(/\r?\n/)) {
    if (!line.includes("--csrf_token")) {
      continue;
    }
    const match = line.match(/^\s*(\d+)\s+(.*)$/);
    if (!match?.[1] || !match[2]) {
      continue;
    }
    const pid = Number(match[1]);
    const command = match[2];
    if (!Number.isInteger(pid) || pid <= 0) {
      continue;
    }
    const csrf = flagValue(command, "csrf_token");
    if (/(?:^|\s)"?--hub(?:"|\s|$)/.test(command)) {
      // An editor extension's `agy --hub`: usable only with the port it serves on. An `agy` without
      // `--hub` is a one-off run or an interactive session, not a server.
      const hubPort = Number(flagValue(command, "hub-port"));
      if (csrf && validPort(hubPort)) {
        results.push({ pid, tokens: [csrf], hubPort, editorHub: flagValue(command, "app_data_dir") !== undefined });
      }
    } else if (/language_server/i.test(command)) {
      const extensionCsrf = flagValue(command, "extension_server_csrf_token");
      const hintedPort = Number(flagValue(command, "extension_server_port"));
      const tokens = [...new Set([extensionCsrf, csrf].filter((value): value is string => Boolean(value)))];
      if (tokens.length > 0) {
        results.push({ pid, tokens, ...(validPort(hintedPort) ? { hintedPort } : {}) });
      }
    }
    if (results.length >= 16) {
      break;
    }
  }
  return results;
}

/** One listening socket a request to 127.0.0.1 could reach: on that address itself, or on every address. */
export interface LoopbackListener {
  readonly port: number;
  readonly scope: "loopback" | "any";
  /** Whether the process being asked about holds it. */
  readonly owned: boolean;
}

/**
 * The ports on which a connection to 127.0.0.1 reaches the asked-about process and nobody else. The
 * address matters as much as the port number: every local request goes to 127.0.0.1, and one port
 * number can be held by two processes at once on different addresses, so a token for a server on
 * `[::1]` or on every address would be handed to whoever holds 127.0.0.1 itself. A connection goes
 * to the socket on 127.0.0.1 before one on every address, so another process on 127.0.0.1 always
 * takes the port away, and another on every address does when this process is only there too.
 * Mirrors the desktop `ListeningPortTable.LoopbackPorts`.
 */
export function loopbackPorts(listeners: readonly LoopbackListener[]): number[] {
  const ports: number[] = [];
  for (const listener of listeners) {
    if (!listener.owned || ports.includes(listener.port)) {
      continue;
    }
    const samePort = listeners.filter((other) => other.port === listener.port);
    const onLoopback = samePort.some((other) => other.owned && other.scope === "loopback");
    const contested = samePort.some((other) => !other.owned && (other.scope === "loopback" || !onLoopback));
    if (!contested) {
      ports.push(listener.port);
    }
  }
  return ports;
}

/**
 * The ports on which 127.0.0.1 reaches a pid, parsed from `netstat -ano`. The obvious PowerShell
 * spelling, `Get-NetTCPConnection`, measured 1.2 s per call because PowerShell has to start and
 * autoload NetTCPIP; netstat is a plain native binary and answers in 15-33 ms. Only IPv4 rows
 * count: a listener on `[::1]` alone cannot be reached at 127.0.0.1, and one on both families has
 * an IPv4 row too.
 */
export function parseNetstatListeningPorts(stdout: string, pid: number): number[] {
  const listeners: LoopbackListener[] = [];
  for (const line of stdout.split(/\r?\n/)) {
    const columns = line.trim().split(/\s+/);
    // PROTO  LOCAL  FOREIGN  STATE  PID — UDP rows have only four columns, so the length check
    // also keeps the pid from being read out of the wrong column.
    if (columns.length !== 5) {
      continue;
    }
    const [proto, local, foreign, , owner] = columns;
    if (proto === undefined || local === undefined || foreign === undefined || owner === undefined) {
      continue;
    }
    if (!/^TCP$/i.test(proto)) {
      continue;
    }
    // A listening socket is identified by its wildcard foreign address, never by the state word:
    // netstat localizes that ("ABHÖREN" on German Windows, "ESCUCHAR" on Spanish), so matching
    // "LISTENING" would find nothing outside an English install. This also admits the rarer
    // BOUND rows, which share that foreign address; the cost is one refused request the probe
    // already falls through, and the port is still owned by the pid either way.
    if (!/^(0\.0\.0\.0|\[::\]|\*):0$/.test(foreign)) {
      continue;
    }
    const separator = local.lastIndexOf(":");
    if (separator < 0) {
      continue;
    }
    const address = local.slice(0, separator);
    const scope = address === "127.0.0.1" ? "loopback" : address === "0.0.0.0" ? "any" : undefined;
    const port = Number(local.slice(separator + 1));
    if (scope && validPort(port)) {
      listeners.push({ port, scope, owned: Number(owner) === pid });
    }
  }
  return loopbackPorts(listeners);
}

async function listeningPorts(pid: number): Promise<number[]> {
  if (process.platform === "win32") {
    const systemRoot = process.env.SystemRoot ?? "C:\\Windows";
    const netstat = path.join(systemRoot, "System32", "netstat.exe");
    try {
      // collectProcessOutput truncates silently, so the cap is generous: a busy host's table
      // still has to fit or the server's own row could be the part dropped.
      const result = await collectProcessOutput(spawnSecure(netstat, ["-ano"]), 3_000, 4_194_304);
      return parseNetstatListeningPorts(result.stdout, pid);
    } catch {
      return [];
    }
  }
  if (process.platform === "linux") {
    try {
      return await procListeningPorts(pid);
    } catch {
      // The socket tables are unreadable (an unusual mount or sandbox): try lsof below.
    }
  }
  const lsof = await findExecutable(["lsof"]);
  if (!lsof) {
    return [];
  }
  try {
    const result = await collectProcessOutput(
      spawnSecure(lsof, ["-Pan", "-p", String(pid), "-iTCP", "-sTCP:LISTEN"]),
      3_000,
      65_536,
    );
    return parseLsofListeningPorts(result.stdout);
  } catch {
    return [];
  }
}

/**
 * Ports from `lsof -iTCP -sTCP:LISTEN` rows of one pid, which name each socket as `127.0.0.1:49201`,
 * `*:49201` or `[::1]:49201`. Only the first two can answer a request to 127.0.0.1.
 */
export function parseLsofListeningPorts(stdout: string): number[] {
  return [...new Set(
    [...stdout.matchAll(/(?:^|\s)(?:127\.0\.0\.1|\*):(\d+)\s+\(LISTEN\)/gm)].map((match) => Number(match[1])).filter(validPort),
  )];
}

/** A LISTEN socket from the `/proc` socket tables that a request to 127.0.0.1 could reach. */
export interface ProcListener {
  readonly inode: string;
  readonly port: number;
  readonly scope: "loopback" | "any";
}

/**
 * How a `/proc/net/tcp` or `/proc/net/tcp6` local address answers 127.0.0.1: the address itself
 * (also as an IPv4-mapped IPv6 address), every address, or not at all, as for `::1`. The kernel
 * prints the address in host byte order, so both orders are read.
 */
function procAddressScope(address: string): "loopback" | "any" | undefined {
  const hex = address.toUpperCase();
  if (/^0+$/.test(hex)) {
    return hex.length === 8 || hex.length === 32 ? "any" : undefined;
  }
  return ["0100007F", "7F000001", "0000000000000000FFFF00000100007F", "00000000000000000000FFFF7F000001"].includes(hex)
    ? "loopback"
    : undefined;
}

/**
 * LISTEN sockets from `/proc/net/tcp` or `/proc/net/tcp6` that can answer 127.0.0.1. Columns:
 * `sl local_address rem_address st ... uid timeout inode`, addresses as hex `ip:port`, `0A` is LISTEN.
 */
export function parseProcNetListeners(text: string): ProcListener[] {
  const listeners: ProcListener[] = [];
  for (const line of text.split(/\r?\n/).slice(1)) {
    const columns = line.trim().split(/\s+/);
    if (columns.length < 10 || columns[3] !== "0A") {
      continue;
    }
    const [address, portHex] = columns[1]?.split(":") ?? [];
    const scope = procAddressScope(address ?? "");
    const port = parseInt(portHex ?? "", 16);
    const inode = columns[9];
    if (scope && validPort(port) && inode && inode !== "0") {
      listeners.push({ inode, port, scope });
    }
  }
  return listeners;
}

/** The file-system calls `procListeningPorts` makes, so tests can supply a fake `/proc`. */
export interface ProcFileSystem {
  readonly readFile: (path: string) => Promise<string>;
  readonly readdir: (path: string) => Promise<readonly string[]>;
  readonly readlink: (path: string) => Promise<string>;
}

const realProc: ProcFileSystem = {
  readFile: (file) => readFile(file, "utf8"),
  readdir: (directory) => readdir(directory),
  readlink: (link) => readlink(link),
};

/**
 * Linux ports on which 127.0.0.1 reaches a pid, read straight from `/proc`: no tool to spawn, and it
 * works on servers without `lsof`, where the probe used to find nothing. Throws only when neither socket table
 * can be read, so the caller can try `lsof` instead. A pid whose descriptors cannot be listed, such as
 * another user's or one that just exited, owns nothing: `lsof` could not see more.
 */
export async function procListeningPorts(pid: number, proc: ProcFileSystem = realProc): Promise<number[]> {
  const listeners: ProcListener[] = [];
  let tablesRead = 0;
  for (const table of ["/proc/net/tcp", "/proc/net/tcp6"]) {
    try {
      listeners.push(...parseProcNetListeners(await proc.readFile(table)));
      tablesRead += 1;
    } catch {
      // A kernel without IPv6 has no tcp6 table.
    }
  }
  if (tablesRead === 0) {
    throw new Error("The /proc socket tables are unreadable.");
  }
  let descriptors: readonly string[];
  try {
    descriptors = await proc.readdir(`/proc/${pid}/fd`);
  } catch {
    return [];
  }
  const owned = new Set<string>();
  for (const descriptor of descriptors) {
    try {
      const inode = (await proc.readlink(`/proc/${pid}/fd/${descriptor}`)).match(/^socket:\[(\d+)\]$/)?.[1];
      if (inode) {
        owned.add(inode);
      }
    } catch {
      // The descriptor closed while it was being read.
    }
  }
  return loopbackPorts(listeners.map((listener) => ({
    port: listener.port,
    scope: listener.scope,
    owned: owned.has(listener.inode),
  })));
}

function validPort(value: number): boolean {
  return Number.isInteger(value) && value > 0 && value <= 65_535;
}

async function loadCredentials(): Promise<GeminiCredentials> {
  const sourcePath = path.join(geminiConfigDirectory(), "oauth_creds.json");
  const root = JSON.parse(await readBoundedText(sourcePath)) as unknown;
  const accessToken = normalizeToken(getString(root, "access_token") ?? getString(root, "accessToken"));
  const refreshToken = normalizeToken(getString(root, "refresh_token") ?? getString(root, "refreshToken"));
  const idToken = normalizeToken(getString(root, "id_token") ?? getString(root, "idToken"));
  const expiresAt = getNumber(root, "expiry_date");
  return {
    ...(accessToken ? { accessToken } : {}),
    ...(refreshToken ? { refreshToken } : {}),
    ...(idToken ? { idToken } : {}),
    ...(expiresAt !== undefined ? { expiresAt } : {}),
    sourcePath,
  };
}

function geminiConfigDirectory(): string {
  const configured = process.env.GEMINI_CONFIG_DIR?.trim().replace(/^"|"$/g, "");
  return configured && path.isAbsolute(configured) ? path.resolve(configured) : path.join(userHome(), ".gemini");
}

async function resolveOAuthClientCredentials(): Promise<{ readonly id: string; readonly secret: string }> {
  if (process.env.GEMINI_CLIENT_ID?.trim() && process.env.GEMINI_CLIENT_SECRET?.trim()) {
    return { id: process.env.GEMINI_CLIENT_ID.trim(), secret: process.env.GEMINI_CLIENT_SECRET.trim() };
  }
  try {
    const root = JSON.parse(await readBoundedText(path.join(geminiConfigDirectory(), "client_config.json"))) as unknown;
    const id = getString(root, "client_id")?.trim();
    const secret = getString(root, "client_secret")?.trim();
    if (id && secret) {
      return { id, secret };
    }
  } catch {
    // Use the official Gemini CLI client below.
  }
  return {
    id: Buffer.from([54,56,49,50,53,53,56,48,57,51,57,53,45,111,111,56,102,116,50,111,112,114,100,114,110,112,57,101,51,97,113,102,54,97,118,51,104,109,100,105,98,49,51,53,106,46,97,112,112,115,46,103,111,111,103,108,101,117,115,101,114,99,111,110,116,101,110,116,46,99,111,109]).toString("utf8"),
    secret: Buffer.from([71,79,67,83,80,88,45,52,117,72,103,77,80,109,45,49,111,55,83,107,45,103,101,86,54,67,117,53,99,108,88,70,115,120,108]).toString("utf8"),
  };
}

/**
 * Environment for every `agy` this extension starts. `AGY_CLI_DISABLE_AUTO_UPDATE` keeps the
 * long-lived hub from running the CLI's self-updater; the user's own `agy` sessions still update it,
 * and only the lowercase value is honoured. Mirrors the desktop `AgyUsageProbe`.
 */
export const agyOwnedEnvironment: Readonly<Record<string, string>> = {
  CI: "1",
  AGY_CLI_DISABLE_AUTO_UPDATE: "true",
};

/** What `loadCodeAssist` says about the Gemini CLI account. Mirrors the desktop `CodeAssistInfo`. */
export interface CodeAssistInfo {
  readonly plan?: string;
  /** The Code Assist project quota is reported for, when there is one. */
  readonly project?: string;
  /**
   * True when Google marks this client unsupported for the account (the June 2026 consumer-tier
   * shutdown) and the account has no paid, Standard, or Workspace tier that keeps CLI access.
   */
  readonly consumerTierShutDown: boolean;
}

const unknownCodeAssist: CodeAssistInfo = { consumerTierShutDown: false };

/** The `retrieveUserQuota` body: the Code Assist project when known, otherwise `{}`. */
export function quotaRequestBody(project: string | undefined): string {
  return project ? JSON.stringify({ project }) : "{}";
}

export function parseCodeAssist(data: unknown, hostedDomain: string | undefined): CodeAssistInfo {
  if (!isObject(data)) {
    return unknownCodeAssist;
  }
  const paidTier = getString(getObject(data, "paidTier"), "name");
  const tier = getString(getObject(data, "currentTier"), "id");
  let plan: string | undefined = paidTier;
  if (!plan) {
    if (tier === "standard-tier") plan = "Paid";
    else if (tier === "free-tier" && hostedDomain) plan = "Workspace";
    else if (tier === "free-tier") plan = "Free";
    else if (tier === "legacy-tier") plan = "Legacy";
  }

  // A project is either a plain id or an object carrying one.
  const projectValue = data.cloudaicompanionProject;
  const rawProject = typeof projectValue === "string" ? projectValue : getString(projectValue, "id");
  const project = rawProject && rawProject.length <= 256 && /^[A-Za-z0-9._:-]+$/.test(rawProject) ? rawProject : undefined;

  const unsupportedClient = (getArray(data, "ineligibleTiers") ?? []).some(
    (entry) => getString(entry, "reasonCode")?.toUpperCase() === "UNSUPPORTED_CLIENT",
  );
  // Code Assist Standard or Enterprise and Workspace or education accounts keep Gemini CLI access. A
  // named paid tier alone does not exempt an account: Google AI Pro and Ultra are paid plans too, and
  // they are exactly the ones the shutdown covers.
  const keepsCliAccess = tier === "standard-tier" || Boolean(tier?.toLowerCase().includes("enterprise")) || Boolean(hostedDomain);
  return {
    ...(plan ? { plan } : {}),
    ...(project ? { project } : {}),
    consumerTierShutDown: unsupportedClient && !keepsCliAccess,
  };
}

async function loadCodeAssist(credentials: GeminiCredentials, signal?: AbortSignal): Promise<CodeAssistInfo> {
  if (!credentials.accessToken) {
    return unknownCodeAssist;
  }
  try {
    const response = await requestJson(codeAssistEndpoint, {
      method: "POST",
      allowedHosts: ["cloudcode-pa.googleapis.com"],
      headers: {
        Authorization: `Bearer ${credentials.accessToken}`,
        "Content-Type": "application/json",
      },
      body: JSON.stringify({ metadata: { ideType: "GEMINI_CLI", pluginType: "GEMINI" } }),
      ...(signal ? { signal } : {}),
    });
    if (response.status < 200 || response.status >= 300) {
      return unknownCodeAssist;
    }
    return parseCodeAssist(response.data, extractJwtString(credentials.idToken, "hd"));
  } catch {
    // Plan metadata is optional.
    return unknownCodeAssist;
  }
}

function extractJwtString(token: string | undefined, claim: string): string | undefined {
  const payload = token?.split(".")[1];
  if (!payload) {
    return undefined;
  }
  try {
    const root = JSON.parse(Buffer.from(payload, "base64url").toString("utf8")) as unknown;
    return getString(root, claim);
  } catch {
    return undefined;
  }
}

function geminiModelMetric(
  modelId: string,
  quota: { readonly remaining: number; readonly resetsAt?: string },
): UsageMetric {
  return {
    name: /pro/i.test(modelId) ? "Gemini Pro" : /flash/i.test(modelId) ? "Gemini Flash" : titleCase(modelId),
    kind: "rolling",
    usedPercent: clampPercent((1 - quota.remaining) * 100),
    ...(quota.resetsAt ? { resetsAt: quota.resetsAt } : {}),
    durationMinutes: 1_440,
  };
}

function modelGroupName(label: string): string {
  if (/claude|gpt|openai/i.test(label)) return "Claude and GPT models";
  if (/gemini|flash|pro/i.test(label)) return "Gemini Models";
  return "Other Models";
}

function titleCase(value: string): string {
  return value.replaceAll("-", " ").replaceAll("_", " ").replace(/\b\w/g, (letter) => letter.toUpperCase());
}
