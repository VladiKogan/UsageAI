import { EventEmitter } from "node:events";
import * as path from "node:path";
import {
  accountFolderProblem,
  accountIdForPath,
  accountLabel,
  accountProviderIds,
  claudeProfilePath,
  correctsRememberedIdentity,
  isRememberedPerson,
  credentialFileName,
  defaultAccountId,
  defaultLoginFolder,
  discoverAccountFolders,
  distinctAccountLabels,
  identityKey,
  inheritedLoginFolder,
  nodeAccountFileSystem,
  providerTitle,
  readClaudeIdentity,
  readCodexIdentity,
  rememberedIdentityKey,
  sanitizeAccountSettings,
  unitKey,
  type AccountEntry,
  type AccountFileSystem,
  type AccountIdentity,
  type AccountProviderId,
  type AccountSetting,
  type DiscoveredFolder,
} from "./accounts";

/** globalState key for scan time and the found accounts the user has answered. */
export const accountsStateKey = "usageai.accounts.state.v1";
/** Found logins are looked for at activation, on demand, and otherwise once a day. */
export const accountScanIntervalMs = 24 * 60 * 60_000;
/** How often the open window looks at the known login folders' credential files for a new sign-in. */
export const accountChangeCheckMs = 60_000;
const maxRememberedAnswers = 256;
const maxIdentityKeyCharacters = 512;
const maxPersonCharacters = 512;
const rememberedUnitPattern = /^(claude|codex)(@[0-9a-f]{8})?$/;

/** Who a login folder was last seen signed in to, and since when. */
export interface RememberedIdentity {
  /** `rememberedIdentityKey` of the person: email and organization id. */
  readonly key: string;
  /**
   * When the folder started holding this person (epoch ms). Left out when that is not known — the
   * first reading of the main login, or a folder read before UsageAI remembered this — which counts
   * as earlier than any switch.
   */
  readonly since?: number;
  /** "email (organization)", so a later switch can say who it was. */
  readonly person?: string;
}

export interface AccountState {
  readonly lastScanAt?: number;
  /** Found accounts the user chose to show (or that were shown on the first run). */
  readonly shown: readonly string[];
  readonly ignored: readonly string[];
  /**
   * Set once the main login always reads the standard folder. Before that it followed an inherited
   * `CLAUDE_CONFIG_DIR` / `CODEX_HOME`, so the first scan after the upgrade shows that folder's login
   * at once instead of asking: it is the one the main card was showing.
   */
  readonly standardMain?: true;
  /**
   * Per unit key, the person each known login folder holds. Absent until UsageAI first records
   * them, so every folder known then counts as holding its person from the start.
   */
  readonly identities?: Readonly<Record<string, RememberedIdentity>>;
}

function sanitizeIdentities(value: unknown): Record<string, RememberedIdentity> | undefined {
  if (typeof value !== "object" || value === null || Array.isArray(value)) {
    return undefined;
  }
  const identities: Record<string, RememberedIdentity> = {};
  const entries = Object.entries(value as Record<string, unknown>)
    .filter(([unit]) => rememberedUnitPattern.test(unit))
    .slice(-maxRememberedAnswers);
  for (const [unit, candidate] of entries) {
    if (typeof candidate !== "object" || candidate === null || Array.isArray(candidate)) {
      continue;
    }
    const record = candidate as Record<string, unknown>;
    if (typeof record.key !== "string" || record.key.length === 0 || record.key.length > maxIdentityKeyCharacters) {
      continue;
    }
    const since = typeof record.since === "number" && Number.isFinite(record.since) && record.since > 0 ? record.since : undefined;
    const person = typeof record.person === "string"
      ? record.person.replace(/[\u0000-\u001f\u007f]/g, "").trim().slice(0, maxPersonCharacters)
      : "";
    identities[unit] = { key: record.key, ...(since !== undefined ? { since } : {}), ...(person ? { person } : {}) };
  }
  return identities;
}

/**
 * Names a person for a message: the email, with the organization in brackets unless it is empty or
 * already names the email (Claude calls a personal organization "<email>'s Organization").
 */
export function describePerson(identity: AccountIdentity, fallback = "another account"): string {
  const organization = identity.organizationName?.trim();
  if (!identity.email) {
    return organization || fallback;
  }
  return !organization || organization.toLowerCase().includes(identity.email.toLowerCase())
    ? identity.email
    : `${identity.email} (${organization})`;
}

/** A folder for a message: under the home folder as `~/…`, else as it is. */
export function displayFolder(folder: string, home: string): string {
  const relative = path.relative(home, folder);
  return relative && !relative.startsWith("..") && !path.isAbsolute(relative) ? `~${path.sep}${relative}` : folder;
}

/** A known login folder that is now signed in to someone else. */
export interface AccountIdentityChange {
  readonly account: AccountEntry;
  /** "email (organization)" of the person it holds now. */
  readonly current: string;
  /** The person it held before, when UsageAI knows. */
  readonly previous?: string;
  /** For a folder that now repeats a shown account: that account's label. */
  readonly shownAs?: string;
  /** The folder is back with the person it held before a switch still unanswered: nothing to ask. */
  readonly signedBack?: true;
  readonly message: string;
}

const loginNames: Readonly<Record<AccountProviderId, string>> = { claude: "Claude Code", codex: "Codex" };

/** The stored state, or nothing when it is absent: a fresh install or an upgrade. */
export function sanitizeAccountState(value: unknown): AccountState | undefined {
  if (typeof value !== "object" || value === null || Array.isArray(value)) {
    return undefined;
  }
  const record = value as Record<string, unknown>;
  const ids = (candidate: unknown): string[] => Array.isArray(candidate)
    ? [...new Set(candidate.filter((id): id is string => typeof id === "string" && /^[0-9a-f]{8}$/.test(id)))].slice(-maxRememberedAnswers)
    : [];
  const lastScanAt = typeof record.lastScanAt === "number" && Number.isFinite(record.lastScanAt) && record.lastScanAt > 0
    ? record.lastScanAt
    : undefined;
  const identities = sanitizeIdentities(record.identities);
  return {
    ...(lastScanAt !== undefined ? { lastScanAt } : {}),
    shown: ids(record.shown),
    ignored: ids(record.ignored),
    ...(record.standardMain === true ? { standardMain: true as const } : {}),
    ...(identities ? { identities } : {}),
  };
}

export type ManagedAccountStatus = "shown" | "hidden" | "pending" | "ignored" | "duplicate" | "unavailable";

/** What the user answered for a found login: shown, ignored, or not answered yet. */
export type AccountDecision = "show" | "ignore" | undefined;

/** One login as Manage Accounts lists it. */
export interface ManagedAccount {
  readonly account: AccountEntry;
  readonly status: ManagedAccountStatus;
  /** For a duplicate: the label of the account it repeats. */
  readonly shownAs?: string;
  /** For an unavailable `usageai.accounts` entry: why its folder cannot be read. */
  readonly problem?: string;
  /** The folder is found by the home-folder listing, so it needs no `usageai.accounts` entry. */
  readonly found: boolean;
}

export interface AccountCandidate<T> {
  readonly source: T;
  readonly identity: AccountIdentity;
}

export interface ResolveAccountsInput {
  /** One per provider: the primary login, with the folder its CLI reads today. */
  readonly defaults: readonly AccountCandidate<{ readonly provider: AccountProviderId; readonly path: string }>[];
  /** `usageai.accounts` entries whose folder holds a login. */
  readonly configured: readonly AccountCandidate<AccountSetting>[];
  readonly discovered: readonly AccountCandidate<DiscoveredFolder>[];
  readonly state: AccountState;
}

export interface ResolvedAccounts {
  /** Shown accounts, grouped by provider: the default first, then added folders, then found ones. */
  readonly shown: readonly AccountEntry[];
  /** Found accounts waiting for Show / Ignore. */
  readonly pending: readonly AccountEntry[];
  /** Found or added logins of someone already shown, left out. */
  readonly duplicates: readonly { readonly account: AccountEntry; readonly shownAs: string }[];
  /** Default and added logins the user hid with `"hidden": true`. */
  readonly hidden: readonly AccountEntry[];
  /** Found logins the user answered with Ignore (or removed). */
  readonly ignored: readonly AccountEntry[];
}

/**
 * When a login folder started holding its current person: unknown (the earliest) without a record,
 * the recorded time while the record names the same person, and the latest when it names another
 * one, since then the folder has just switched and its record is not written yet.
 */
function identitySince(state: AccountState, entry: AccountEntry): number {
  const key = identityKey(entry.identity);
  const record = state.identities?.[entry.unitKey];
  if (!key || !record) {
    return Number.NEGATIVE_INFINITY;
  }
  return record.key === key ? record.since ?? Number.NEGATIVE_INFINITY : Number.POSITIVE_INFINITY;
}

/**
 * Decides which logins are shown. A folder the user listed in `usageai.accounts` is shown unless
 * hidden; a found folder is shown once answered with Show; a login whose email and organization
 * match an account already shown is never added twice. When two folders hold one person, the one
 * that has held them longer keeps showing and the one that switched to them is the repeat, the main
 * login included; with no switch recorded the main login wins, then added folders, then found ones.
 * A found folder still waiting for an answer never claims a person.
 */
export function resolveAccounts(input: ResolveAccountsInput): ResolvedAccounts {
  const shown: AccountEntry[] = [];
  const pending: AccountEntry[] = [];
  const duplicates: { account: AccountEntry; shownAs: string }[] = [];
  const hidden: AccountEntry[] = [];
  const ignored: AccountEntry[] = [];
  const shownIds = new Set(input.state.shown);
  const ignoredIds = new Set(input.state.ignored);

  for (const provider of accountProviderIds) {
    const defaultCandidate = input.defaults.find((candidate) => candidate.source.provider === provider);
    const defaultPathId = defaultCandidate ? accountIdForPath(defaultCandidate.source.path) : undefined;
    const handled = new Set<string>(defaultPathId ? [defaultPathId] : []);
    /** In display order: logins that may show (and so claim their person), and found ones waiting. */
    const listed: { readonly entry: AccountEntry; readonly waiting: boolean }[] = [];

    if (defaultCandidate) {
      const override = input.configured.find((candidate) =>
        candidate.source.provider === provider && accountIdForPath(candidate.source.path) === defaultPathId);
      const userLabel = override?.source.label;
      const entry: AccountEntry = {
        provider,
        id: defaultAccountId,
        unitKey: unitKey(provider, defaultAccountId),
        path: defaultCandidate.source.path,
        source: "default",
        identity: defaultCandidate.identity,
        ...(userLabel ? { userLabel } : {}),
        label: accountLabel(userLabel, defaultCandidate.identity, defaultCandidate.source.path),
        hidden: override?.source.hidden ?? false,
      };
      if (!entry.hidden) {
        listed.push({ entry, waiting: false });
      } else {
        hidden.push(entry);
      }
    }

    for (const candidate of input.configured) {
      const id = accountIdForPath(candidate.source.path);
      if (candidate.source.provider !== provider || handled.has(id)) {
        continue;
      }
      handled.add(id);
      const entry: AccountEntry = {
        provider,
        id,
        unitKey: unitKey(provider, id),
        path: candidate.source.path,
        source: "added",
        identity: candidate.identity,
        ...(candidate.source.label ? { userLabel: candidate.source.label } : {}),
        label: accountLabel(candidate.source.label, candidate.identity, candidate.source.path),
        hidden: candidate.source.hidden,
      };
      if (entry.hidden) {
        hidden.push(entry);
      } else {
        listed.push({ entry, waiting: false });
      }
    }

    for (const candidate of input.discovered) {
      if (candidate.source.provider !== provider || handled.has(candidate.source.id)) {
        continue;
      }
      handled.add(candidate.source.id);
      const entry: AccountEntry = {
        provider,
        id: candidate.source.id,
        unitKey: unitKey(provider, candidate.source.id),
        path: candidate.source.path,
        source: "found",
        identity: candidate.identity,
        label: accountLabel(undefined, candidate.identity, candidate.source.path),
        hidden: false,
      };
      if (ignoredIds.has(entry.id)) {
        ignored.push(entry);
        continue;
      }
      listed.push({ entry, waiting: !shownIds.has(entry.id) });
    }

    // Each person goes to the login that has held them longest; ties keep the display order.
    const owners = new Map<string, AccountEntry>();
    listed
      .map((item, index) => ({ ...item, index, since: identitySince(input.state, item.entry) }))
      .filter((item) => !item.waiting)
      .sort((left, right) => (left.since < right.since ? -1 : left.since > right.since ? 1 : 0) || left.index - right.index)
      .forEach(({ entry }) => {
        const key = identityKey(entry.identity);
        if (key && !owners.has(key)) {
          owners.set(key, entry);
        }
      });

    const group: AccountEntry[] = [];
    for (const { entry, waiting } of listed) {
      const key = identityKey(entry.identity);
      const owner = key ? owners.get(key) : undefined;
      if (owner && owner !== entry) {
        duplicates.push({ account: entry, shownAs: owner.label });
      } else if (waiting) {
        // Not claimed while pending, so answering Show cannot turn it into a duplicate of itself.
        pending.push(entry);
      } else {
        group.push(entry);
      }
    }
    shown.push(...distinctAccountLabels(group));
  }
  return { shown, pending, duplicates, hidden, ignored };
}

export interface AccountServiceDependencies {
  readonly home: () => string;
  readonly environment?: () => NodeJS.ProcessEnv;
  /** The raw `usageai.accounts` value. */
  readonly settings: () => unknown;
  readonly loadState: () => unknown;
  readonly saveState: (state: AccountState) => PromiseLike<void> | void;
  readonly now?: () => number;
  readonly fileSystem?: AccountFileSystem;
  /** The one-time message on the first run that found extra logins. */
  readonly announce?: (message: string) => void;
  /** "New Claude account found: x@… — Show / Ignore". Nothing appears until answered. */
  readonly askToShow?: (account: AccountEntry, message: string) => PromiseLike<"show" | "ignore" | undefined>;
  readonly warn?: (message: string) => void;
  /** A shown (or repeating) login folder is now signed in to someone else; told once per change. */
  readonly identityChanged?: (change: AccountIdentityChange) => void;
}

/**
 * Keeps the list of logins: the default ones, folders from `usageai.accounts`, and folders found by
 * one listing of the home folder at activation, on demand and once a day — never on a refresh tick.
 */
export class AccountService {
  private readonly emitter = new EventEmitter();
  private discovered: readonly DiscoveredFolder[] = [];
  /** Who each folder held before a switch the user has not accepted, so signing back in is recognised. */
  private readonly switchedFrom = new Map<string, { readonly key: string; readonly person?: string; readonly change?: AccountIdentityChange }>();
  private input: Omit<ResolveAccountsInput, "state"> = { defaults: [], configured: [], discovered: [] };
  private state: AccountState | undefined;
  /** `usageai.accounts` entries whose folder holds no login, so Manage Accounts can remove them. */
  private unavailable: readonly { readonly setting: AccountSetting; readonly problem: string }[] = [];
  private resolved: ResolvedAccounts = { shown: [], pending: [], duplicates: [], hidden: [], ignored: [] };
  private readonly asking = new Set<string>();
  private lastWarning = "";
  private signature = "";
  /** Providers whose default folder holds a login, so the first-run message never names an empty one. */
  private defaultLogins = new Set<AccountProviderId>();
  /** Each known folder's credential-file write time at the last read, so a check reads only what changed. */
  private writeTimes = new Map<string, number | undefined>();
  private checking: Promise<boolean> | undefined;
  private disposed = false;

  public constructor(private readonly dependencies: AccountServiceDependencies) {
    this.state = sanitizeAccountState(dependencies.loadState());
  }

  /** Shown accounts, the default logins included. */
  public get accounts(): readonly AccountEntry[] {
    return this.resolved.shown;
  }

  public get pending(): readonly AccountEntry[] {
    return this.resolved.pending;
  }

  public get duplicates(): ResolvedAccounts["duplicates"] {
    return this.resolved.duplicates;
  }

  /**
   * Every login UsageAI knows about, for Manage Accounts: per provider the shown ones first, then
   * hidden, waiting, ignored and duplicate ones. `found` says whether the folder came from the home
   * folder listing (or an inherited variable), so it would come back as a found login on its own.
   */
  public catalog(): readonly ManagedAccount[] {
    const found = new Set(this.discovered.map((folder) => `${folder.provider}:${folder.id}`));
    const isFound = (account: AccountEntry): boolean => found.has(`${account.provider}:${accountIdForPath(account.path)}`);
    const all: ManagedAccount[] = [
      ...this.resolved.shown.map((account) => ({ account, status: "shown" as const })),
      ...this.resolved.hidden.map((account) => ({ account, status: "hidden" as const })),
      ...this.resolved.pending.map((account) => ({ account, status: "pending" as const })),
      ...this.resolved.ignored.map((account) => ({ account, status: "ignored" as const })),
      ...this.resolved.duplicates.map(({ account, shownAs }) => ({ account, status: "duplicate" as const, shownAs })),
      ...this.unavailable.map(({ setting, problem }) => {
        const id = accountIdForPath(setting.path);
        const account: AccountEntry = {
          provider: setting.provider,
          id,
          unitKey: unitKey(setting.provider, id),
          path: setting.path,
          source: "added",
          identity: {},
          ...(setting.label ? { userLabel: setting.label } : {}),
          label: accountLabel(setting.label, {}, setting.path),
          hidden: setting.hidden,
        };
        return { account, status: "unavailable" as const, problem };
      }),
    ].map((managed) => ({ ...managed, found: isFound(managed.account) }));
    return accountProviderIds.flatMap((provider) => all.filter((managed) => managed.account.provider === provider));
  }

  public get lastScanAt(): number | undefined {
    return this.state?.lastScanAt;
  }

  public onDidChange(listener: (accounts: readonly AccountEntry[]) => void): () => void {
    this.emitter.on("change", listener);
    return () => this.emitter.off("change", listener);
  }

  public dispose(): void {
    this.disposed = true;
    this.emitter.removeAllListeners();
  }

  /** Scans when the last scan is a day old. */
  public async scanIfDue(): Promise<boolean> {
    const last = this.state?.lastScanAt ?? 0;
    if (this.now() - last < accountScanIntervalMs && this.now() >= last) {
      return false;
    }
    await this.scan();
    return true;
  }

  /** One listing of the home folder, then the found accounts not answered yet are offered. */
  public async scan(): Promise<{ readonly pending: number }> {
    const defaults = this.defaultFolders();
    const listed = await discoverAccountFolders(this.dependencies.home(), Object.fromEntries(
      defaults.map((entry) => [entry.provider, entry.path]),
    ), this.fileSystem());
    const inherited = await this.inheritedFolders();
    this.discovered = [...listed, ...inherited.filter((folder) => !listed.some((entry) => entry.id === folder.id))];
    await this.readInputs();
    const firstRun = this.state === undefined;
    if (firstRun) {
      // A fresh install or an upgrade. A folder the user's own CLAUDE_CONFIG_DIR / CODEX_HOME names
      // is theirs by that variable and shows at once, with one message. A folder only found in the
      // home listing is asked about, as on every later scan: reading a login can start the
      // provider's CLI on that folder's configuration, so a folder that merely appeared there (an
      // extracted archive, a restored backup) is not read before the user has said it is theirs.
      const named = new Set(inherited.map((folder) => folder.id));
      const preview = resolveAccounts({ ...this.input, state: { shown: [], ignored: [] } });
      this.state = {
        shown: preview.pending.filter((entry) => named.has(entry.id)).map((entry) => entry.id),
        ignored: [],
        lastScanAt: this.now(),
        standardMain: true,
      };
    } else {
      const state = this.currentState();
      // The one-time move: the login the main card showed through an inherited variable stays shown.
      const moved = state.standardMain
        ? []
        : inherited.map((folder) => folder.id).filter((id) => !state.ignored.includes(id) && !state.shown.includes(id));
      this.state = { ...state, shown: [...state.shown, ...moved], lastScanAt: this.now(), standardMain: true };
    }
    const switched = this.recordIdentities();
    await this.dependencies.saveState(this.currentState());
    this.apply();
    this.announceSwitches(switched);
    if (firstRun) {
      this.announceFirstRun();
    }
    this.askAboutPending();
    return { pending: this.resolved.pending.length };
  }

  /** Re-reads `usageai.accounts` and the known folders, without listing the home folder again. */
  public async reload(): Promise<void> {
    await this.readInputs();
    const before = this.state;
    const switched = this.recordIdentities();
    if (this.state !== before) {
      await this.dependencies.saveState(this.currentState());
    }
    this.apply();
    this.announceSwitches(switched);
  }

  /**
   * Looks at each known login folder's credential file and re-reads the logins only when one was
   * written since the last read, so a folder signed in to someone else is noticed without waiting
   * for the daily scan. Nothing is parsed while nothing changed. True when the logins were re-read.
   */
  public checkForChanges(): Promise<boolean> {
    this.checking ??= this.changedSinceLastRead()
      .then(async (changed) => {
        if (changed && !this.disposed) {
          await this.reload();
        }
        return changed;
      })
      .finally(() => {
        this.checking = undefined;
      });
    return this.checking;
  }

  private async changedSinceLastRead(): Promise<boolean> {
    for (const [file, time] of this.writeTimes) {
      if (await this.modifiedTime(file) !== time) {
        return true;
      }
    }
    return false;
  }

  private async modifiedTime(file: string): Promise<number | undefined> {
    return (this.fileSystem().modifiedTime ?? nodeAccountFileSystem.modifiedTime)?.(file);
  }

  /** What the user answered for a found login, so a change can be undone exactly. */
  public decisionFor(id: string): AccountDecision {
    const state = this.currentState();
    return state.shown.includes(id) ? "show" : state.ignored.includes(id) ? "ignore" : undefined;
  }

  /** Shows or ignores a found account, as its notification's buttons do; nothing clears the answer. */
  public async answer(id: string, decision: AccountDecision): Promise<void> {
    const state = this.currentState();
    this.state = {
      ...state,
      shown: decision === "show" ? [...state.shown.filter((value) => value !== id), id] : state.shown.filter((value) => value !== id),
      ignored: decision === "ignore" ? [...state.ignored.filter((value) => value !== id), id] : state.ignored.filter((value) => value !== id),
    };
    await this.dependencies.saveState(this.currentState());
    this.apply();
  }

  private currentState(): AccountState {
    return this.state ?? { shown: [], ignored: [] };
  }

  private now(): number {
    return this.dependencies.now?.() ?? Date.now();
  }

  private fileSystem(): AccountFileSystem {
    return this.dependencies.fileSystem ?? nodeAccountFileSystem;
  }

  private environment(): NodeJS.ProcessEnv {
    return this.dependencies.environment?.() ?? process.env;
  }

  /** The main logins: always the standard folders, whatever the editor's environment. */
  private defaultFolders(): Array<{ readonly provider: AccountProviderId; readonly path: string }> {
    const home = this.dependencies.home();
    return accountProviderIds.map((provider) => ({ provider, path: defaultLoginFolder(provider, home) }));
  }

  /**
   * A folder an inherited `CLAUDE_CONFIG_DIR` / `CODEX_HOME` names, found like any other login
   * folder when it holds that provider's credential file.
   */
  private async inheritedFolders(): Promise<DiscoveredFolder[]> {
    const found: DiscoveredFolder[] = [];
    for (const provider of accountProviderIds) {
      const folder = inheritedLoginFolder(provider, this.environment(), this.dependencies.home());
      if (folder && await this.fileSystem().isFile(path.join(folder, credentialFileName(provider)))) {
        found.push({ provider, path: folder, id: accountIdForPath(folder) });
      }
    }
    return found;
  }

  private async identityOf(provider: AccountProviderId, folder: string): Promise<AccountIdentity> {
    if (provider === "codex") {
      return readCodexIdentity(folder);
    }
    return readClaudeIdentity(
      await claudeProfilePath(folder, this.dependencies.home(), (file) => this.fileSystem().isFile(file)),
      path.join(folder, credentialFileName("claude")),
    );
  }

  private async readInputs(): Promise<void> {
    const defaults = this.defaultFolders();
    const defaultIds = new Set(defaults.map((entry) => `${entry.provider}:${accountIdForPath(entry.path)}`));
    const settings = sanitizeAccountSettings(this.dependencies.settings());
    // Taken before the identities are read, so a sign-in written during the read is seen next time.
    const credentialFiles = new Set([
      ...defaults,
      ...settings.entries,
      ...this.discovered,
    ].map((entry) => path.join(entry.path, credentialFileName(entry.provider))));
    const writeTimes = new Map<string, number | undefined>();
    for (const file of credentialFiles) {
      writeTimes.set(file, await this.modifiedTime(file));
    }
    // Claude can keep its token outside the folder (the macOS Keychain, Windows Credential Manager),
    // leaving no credential file to watch: the profile a sign-in rewrites stands in for it. It is
    // written often, but the check runs only once a minute.
    for (const entry of [...defaults, ...settings.entries, ...this.discovered]) {
      if (entry.provider === "claude" && writeTimes.get(path.join(entry.path, credentialFileName(entry.provider))) === undefined) {
        const profile = await claudeProfilePath(entry.path, this.dependencies.home(), (file) => this.fileSystem().isFile(file));
        writeTimes.set(profile, await this.modifiedTime(profile));
      }
    }
    this.writeTimes = writeTimes;
    const rejected = [...settings.rejected];
    const configured: AccountCandidate<AccountSetting>[] = [];
    const unavailable: { setting: AccountSetting; problem: string }[] = [];
    for (const setting of settings.entries) {
      const isDefault = defaultIds.has(`${setting.provider}:${accountIdForPath(setting.path)}`);
      // A label or hidden flag for the default folder needs no login check of its own.
      const problem = isDefault ? undefined : await accountFolderProblem(setting.provider, setting.path, this.fileSystem());
      if (problem) {
        rejected.push(`${setting.path}: ${problem}`);
        unavailable.push({ setting, problem });
        continue;
      }
      configured.push({ source: setting, identity: await this.identityOf(setting.provider, setting.path) });
    }
    const defaultLogins = new Set<AccountProviderId>();
    for (const entry of defaults) {
      if (await this.fileSystem().isFile(path.join(entry.path, credentialFileName(entry.provider)))) {
        defaultLogins.add(entry.provider);
      }
    }
    this.defaultLogins = defaultLogins;
    this.unavailable = unavailable;
    this.input = {
      defaults: await Promise.all(defaults.map(async (entry) => ({
        source: entry,
        identity: await this.identityOf(entry.provider, entry.path),
      }))),
      configured,
      discovered: await Promise.all(this.discovered.map(async (folder) => ({
        source: folder,
        identity: await this.identityOf(folder.provider, folder.path),
      }))),
    };
    const warning = rejected.length > 0
      ? `UsageAI ignored ${rejected.length === 1 ? "an entry" : `${rejected.length} entries`} in usageai.accounts: ${rejected.join("; ")}.`
      : "";
    if (warning && warning !== this.lastWarning) {
      this.dependencies.warn?.(warning);
    }
    this.lastWarning = warning;
  }

  /** Every login folder just read, once per unit key: the main logins, added folders, found ones. */
  private knownLogins(): Array<{ readonly unit: string; readonly identity: AccountIdentity }> {
    const defaultIds = new Map(this.input.defaults.map((candidate) =>
      [`${candidate.source.provider}:${accountIdForPath(candidate.source.path)}`, candidate.source.provider]));
    const logins = new Map<string, AccountIdentity>();
    const add = (unit: string, identity: AccountIdentity): void => {
      if (!logins.has(unit)) logins.set(unit, identity);
    };
    for (const candidate of this.input.defaults) {
      add(candidate.source.provider, candidate.identity);
    }
    for (const candidate of this.input.configured) {
      const id = accountIdForPath(candidate.source.path);
      add(defaultIds.get(`${candidate.source.provider}:${id}`) ?? unitKey(candidate.source.provider, id), candidate.identity);
    }
    for (const candidate of this.input.discovered) {
      add(unitKey(candidate.source.provider, candidate.source.id), candidate.identity);
    }
    return [...logins].map(([unit, identity]) => ({ unit, identity }));
  }

  /**
   * Remembers who each login folder holds and since when. The first record of all, and the main
   * login's first reading, leave the time out (earliest); a folder first seen later, or one now
   * signed in to someone else, gets the current time. A folder whose profile cannot be read keeps
   * its record, so signing back in to the same person is no switch. Returns the folders that switched,
   * and those signed back in after a switch the user has not accepted.
   */
  private recordIdentities(): Array<{ readonly unit: string; readonly previous?: string; readonly signedBack?: true }> {
    const state = this.state;
    if (!state) {
      return [];
    }
    const before = state.identities;
    const next: Record<string, RememberedIdentity> = { ...before };
    const switched: Array<{ unit: string; previous?: string; signedBack?: true }> = [];
    const known = this.knownLogins();
    let changed = before === undefined;
    for (const { unit, identity } of known) {
      const key = rememberedIdentityKey(identity);
      if (!key) {
        continue;
      }
      const person = describePerson(identity).slice(0, maxPersonCharacters);
      const previous = before?.[unit];
      const from = this.switchedFrom.get(unit);
      // A stale Claude profile makes the return arrive as a correction, so it is looked for in both.
      const signedBack = previous !== undefined && previous.key !== key && from !== undefined && isRememberedPerson(identity, from.key);
      if (signedBack) {
        this.switchedFrom.delete(unit);
        switched.push({ unit, signedBack });
      }
      let since: number | undefined;
      if (!previous) {
        since = before === undefined || !unit.includes("@") ? undefined : this.now();
      } else if (previous.key === key || correctsRememberedIdentity(identity, previous.key)) {
        // The same login, or the same one read more accurately (a stale Claude profile): no switch.
        since = previous.since;
      } else {
        since = this.now();
        if (!signedBack) {
          // Until the user accepts a switch, the person to go back to is the one before the first.
          const original = from ?? { key: previous.key, ...(previous.person ? { person: previous.person } : {}) };
          this.switchedFrom.set(unit, original);
          switched.push({ unit, ...(original.person ? { previous: original.person } : {}) });
        }
      }
      const record: RememberedIdentity = { key, ...(since !== undefined ? { since } : {}), person };
      if (!previous || previous.key !== record.key || previous.since !== record.since || previous.person !== record.person) {
        next[unit] = record;
        changed = true;
      }
    }
    // Folders no longer read keep their record (one may come back), the oldest dropped past the bound.
    const current = new Set(known.map((login) => login.unit));
    for (const unit of Object.keys(next)) {
      if (Object.keys(next).length <= maxRememberedAnswers) break;
      if (!current.has(unit)) {
        delete next[unit];
        changed = true;
      }
    }
    if (changed) {
      this.state = { ...state, identities: next };
    }
    return switched;
  }

  /**
   * The user leaves a folder with the person it holds now: going back would be a switch like any
   * other. VS Code keeps every unanswered notice, so an answer to an earlier one changes nothing.
   */
  public acceptSwitch(change: AccountIdentityChange): void {
    const unit = change.account.unitKey;
    if (this.switchedFrom.get(unit)?.change === change) {
      this.switchedFrom.delete(unit);
    }
  }

  /** Tells the user about each shown or repeating folder now signed in to someone else, or signed back in. */
  private announceSwitches(switched: ReturnType<AccountService["recordIdentities"]>): void {
    if (this.disposed || !this.dependencies.identityChanged) {
      return;
    }
    for (const { unit, previous, signedBack } of switched) {
      const duplicate = this.resolved.duplicates.find((entry) => entry.account.unitKey === unit);
      const account = duplicate?.account ?? this.resolved.shown.find((entry) => entry.unitKey === unit);
      // A found folder that only ever repeated someone was never shown or asked about: its change
      // is recorded silently. One the user answered with Show was theirs to see.
      if (!account || (duplicate && account.source === "found" && !this.currentState().shown.includes(account.id))) {
        // Never told about, so there is no switch to go back from.
        this.switchedFrom.delete(unit);
        continue;
      }
      const current = describePerson(account.identity);
      const which = `The ${loginNames[account.provider]} login in ${displayFolder(account.path, this.dependencies.home())}`;
      const was = previous ? ` (was ${previous})` : "";
      const message = signedBack
        ? `${which} is signed back in to ${current}.`
        : duplicate
        ? `${which} is now signed in to ${current}${was}, the account ${duplicate.shownAs} already shows, so it is hidden.`
        : `${which} is now signed in to ${current}${was}.`;
      const change: AccountIdentityChange = {
        account,
        current,
        ...(previous ? { previous } : {}),
        ...(duplicate ? { shownAs: duplicate.shownAs } : {}),
        ...(signedBack ? { signedBack } : {}),
        message,
      };
      const from = this.switchedFrom.get(unit);
      if (from) {
        this.switchedFrom.set(unit, { ...from, change });
      }
      this.dependencies.identityChanged(change);
    }
  }

  private apply(): void {
    this.resolved = resolveAccounts({ ...this.input, state: this.currentState() });
    const signature = JSON.stringify(this.resolved.shown.map((entry) => [entry.unitKey, entry.path, entry.label]));
    if (signature !== this.signature) {
      this.signature = signature;
      if (!this.disposed) {
        this.emitter.emit("change", this.resolved.shown);
      }
    }
  }

  private announceFirstRun(): void {
    const parts: string[] = [];
    for (const provider of accountProviderIds) {
      const accounts = this.resolved.shown.filter((entry) =>
        entry.provider === provider && (entry.source !== "default" || this.defaultLogins.has(provider)));
      if (!accounts.some((entry) => entry.source === "found")) {
        continue;
      }
      parts.push(`Found ${accounts.length} ${providerTitle(provider)} accounts: ${accounts.map((entry) => entry.label).join(", ")}.`);
    }
    if (parts.length > 0) {
      this.dependencies.announce?.(parts.join(" "));
    }
  }

  private askAboutPending(): void {
    for (const account of this.resolved.pending) {
      if (this.asking.has(account.id) || !this.dependencies.askToShow) {
        continue;
      }
      this.asking.add(account.id);
      void Promise.resolve(this.dependencies.askToShow(account, `New ${providerTitle(account.provider)} account found: ${account.label}`))
        .then(async (decision) => {
          // Manage Accounts may have answered first; a late click on this notification must not undo that.
          if (decision && !this.disposed && this.resolved.pending.some((entry) => entry.id === account.id)) {
            await this.answer(account.id, decision);
          }
        }, () => undefined)
        .finally(() => this.asking.delete(account.id));
    }
  }
}
