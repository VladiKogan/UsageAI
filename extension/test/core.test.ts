import assert from "node:assert/strict";
import { access, readFile } from "node:fs/promises";
import { resolve } from "node:path";
import test from "node:test";
import { UsageProviderError } from "../src/errors";
import {
  displayedPercent,
  highestUsedPercent,
  formatResetCountdown,
  normalizeStatusBarProviders,
  normalizeMetricDisplayMode,
  normalizeQuotaDisplay,
  evenPacePercent,
  paceText,
  primaryMetric,
  segmentedUsageBar,
  statusBarMetrics,
  statusBarProvidersFromCheckboxes,
  selectDashboardMetrics,
  type UsageClient,
  type UsageSnapshot,
} from "../src/model";
import { UsageRefreshService } from "../src/refresh-service";
import { normalizeToken } from "../src/security";

const snapshot: UsageSnapshot = {
  plan: "Pro",
  metrics: [
    { name: "Balance", kind: "balance", usedPercent: null, remainingText: "$5" },
    { name: "Weekly", kind: "rolling", usedPercent: 74 },
  ],
  fetchedAt: new Date().toISOString(),
  providerId: "fixture",
  providerName: "Fixture",
};

test("marketplace previews resolve from the extension directory", async () => {
  const packageJson = JSON.parse(
    await readFile(resolve(__dirname, "../../package.json"), "utf8"),
  ) as { vsce?: { baseImagesUrl?: string } };
  assert.equal(
    packageJson.vsce?.baseImagesUrl,
    "https://raw.githubusercontent.com/VladiKogan/UsageAI/main/extension",
  );

  const readme = await readFile(resolve(__dirname, "../../README.md"), "utf8");
  const previewPaths = [...readme.matchAll(/<img src="(media\/[^"]+-preview\.png)"/g)]
    .map((match) => match[1]!);
  assert.deepEqual(previewPaths, [
    "media/dashboard-preview.png",
    "media/status-bar-preview.png",
  ]);
  await Promise.all(previewPaths.map((previewPath) =>
    access(resolve(__dirname, "../..", previewPath))));
});

test("extension manifest exposes the dashboard metric mode contract", async () => {
  const packageJson = JSON.parse(
    await readFile(resolve(__dirname, "../../package.json"), "utf8"),
  ) as {
    contributes?: {
      configuration?: Array<{
        properties?: Record<string, { default?: unknown; enum?: unknown[]; scope?: unknown }>;
      }>;
    };
  };
  const properties = Object.assign({}, ...(
    packageJson.contributes?.configuration ?? []
  ).map((section) => section.properties ?? {}));
  assert.deepEqual(properties["usageai.metricDisplayMode"]?.enum, ["all", "metered", "important"]);
  assert.equal(properties["usageai.metricDisplayMode"]?.default, "all");
  assert.equal(properties["usageai.metricDisplayMode"]?.scope, "application");
  // What decides which logins are read, and whether `gh auth token` runs, is the user's own choice:
  // application scope keeps a repository's .vscode/settings.json from changing it, in a trusted
  // workspace or not.
  for (const setting of ["usageai.providers", "usageai.accounts", "usageai.enableGitHubCliFallback"]) {
    assert.equal(properties[setting]?.scope, "application", setting);
  }
});

test("extension manifest keeps local hosting and a compact view toolbar", async () => {
  const packageJson = JSON.parse(
    await readFile(resolve(__dirname, "../../package.json"), "utf8"),
  ) as {
    extensionKind?: string[];
    contributes?: {
      commands?: Array<{ command: string; title: string; category?: string; icon?: string }>;
      menus?: Record<string, Array<{ command?: string; submenu?: string; when?: string; group?: string }>>;
      submenus?: Array<{ id: string; label: string; icon?: string }>;
      configuration?: Array<{ title: string; properties: Record<string, { description?: string; markdownDescription?: string }> }>;
      views?: Record<string, Array<{ id: string; name: string }>>;
    };
  };

  // Local first: putting "workspace" first would silently move every Remote-SSH, WSL, and dev
  // container user to the remote host, where their providers are often not signed in.
  assert.deepEqual(packageJson.extensionKind, ["ui", "workspace"]);

  // The category keeps "UsageAI: Refresh" in the Command Palette while toolbar tooltips stay short.
  const commands = new Map((packageJson.contributes?.commands ?? []).map((entry) => [entry.command, entry]));
  for (const command of commands.values()) {
    assert.equal(command.category, "UsageAI", command.command);
    assert.doesNotMatch(command.title, /^UsageAI:/, command.command);
  }

  // A view-title command without an icon renders as a text button, which overlapped the view
  // title in a narrow sidebar.
  const viewMenu = (packageJson.contributes?.menus?.["view/title"] ?? [])
    .filter((entry) => entry.when === "view == usageai.dashboard");
  const toolbar = viewMenu.filter((entry) => entry.group?.startsWith("navigation"));
  assert.deepEqual(
    toolbar.map((entry) => entry.command ?? entry.submenu),
    ["usageai.refresh", "usageai.accountsMenu", "usageai.openSettings"],
  );
  // Every account command sits under the one Accounts button, never as a toolbar button of its
  // own; the "…" menu keeps only the Status Bar pickers.
  const submenus = new Map((packageJson.contributes?.submenus ?? []).map((entry) => [entry.id, entry]));
  assert.deepEqual(
    (packageJson.contributes?.menus?.["usageai.accountsMenu"] ?? []).map((entry) => entry.command),
    ["usageai.addAccount", "usageai.manageAccounts", "usageai.rescanAccounts"],
  );
  assert.deepEqual(
    viewMenu.filter((entry) => !entry.group?.startsWith("navigation")).map((entry) => entry.command),
    ["usageai.chooseStatusBarItems", "usageai.chooseStatusBarLimits"],
  );
  for (const entry of toolbar) {
    const icon = entry.command ? commands.get(entry.command)?.icon : submenus.get(entry.submenu ?? "")?.icon;
    assert.match(icon ?? "", /^\$\([a-z-]+\)$/, entry.command ?? entry.submenu);
  }
  assert.equal(submenus.get("usageai.accountsMenu")?.icon, "$(account)");

  // Settings are grouped by what they change, each with a description, and the legacy Status Bar
  // list is read from settings.json but no longer shown beside the checkboxes that replaced it.
  const sections = packageJson.contributes?.configuration ?? [];
  assert.deepEqual(sections.map((section) => section.title), ["Providers and Accounts", "Status Bar", "Display", "Refresh"]);
  assert.deepEqual(Object.keys(sections[1]?.properties ?? {}), [
    "usageai.statusBarProviders.codex",
    "usageai.statusBarProviders.claude",
    "usageai.statusBarProviders.copilot",
    "usageai.statusBarProviders.gemini",
    "usageai.statusBarProviders.hottestWhenNoneSelected",
  ]);
  for (const [key, property] of sections.flatMap((section) => Object.entries(section.properties))) {
    assert.ok(property.description ?? property.markdownDescription, key);
    assert.notEqual(key, "usageai.statusBarProvider");
  }
  assert.equal(commands.get("usageai.refresh")?.icon, "$(refresh)");
  assert.equal(commands.get("usageai.openSettings")?.icon, "$(gear)");

  // Named like its container, so VS Code titles the single-view sidebar "UsageAI", not "UsageAI: Usage".
  assert.equal(packageJson.contributes?.views?.["usageai"]?.find((view) => view.id === "usageai.dashboard")?.name, "UsageAI");
});

test("model selects real quota before balance", () => {
  assert.equal(primaryMetric(snapshot)?.name, "Weekly");
  assert.equal(highestUsedPercent(snapshot), 74);
});

test("dashboard metric modes mirror the desktop selection contract", () => {
  const metrics: UsageSnapshot["metrics"] = [
    { name: "Balance", kind: "balance", usedPercent: null, remainingText: "$5" },
    { name: "Session first", kind: "session", usedPercent: 70 },
    { name: "Rolling lower", kind: "rolling", usedPercent: 40 },
    { name: "Session tie", kind: "session", usedPercent: 70 },
    { name: "Rolling high", kind: "rolling", usedPercent: 91 },
    { name: "Monthly unlimited", kind: "monthly", usedPercent: 0, isUnlimited: true },
    { name: "Monthly", kind: "monthly", usedPercent: 12 },
  ];
  assert.equal(selectDashboardMetrics(metrics, "all"), metrics);
  assert.deepEqual(selectDashboardMetrics(metrics, "metered").map((metric) => metric.name), [
    "Session first", "Rolling lower", "Session tie", "Rolling high", "Monthly",
  ]);
  assert.deepEqual(selectDashboardMetrics(metrics, "important").map((metric) => metric.name), [
    "Session first", "Rolling high", "Monthly",
  ]);
  assert.equal(normalizeMetricDisplayMode("metered"), "metered");
  assert.equal(normalizeMetricDisplayMode("future"), "all");
  assert.equal(normalizeMetricDisplayMode(null), "all");
  assert.deepEqual(selectDashboardMetrics([], "important"), []);
  assert.deepEqual(selectDashboardMetrics([
    { name: "Future kind", kind: "future" as never, usedPercent: 99 },
    { name: "Balance only", kind: "balance", usedPercent: null },
  ], "important"), []);
  // The Status Bar takes the same Important selection, two at most, as the desktop popup's rings.
  assert.deepEqual(statusBarMetrics({ ...snapshot, metrics }).map((metric) => metric.name), [
    "Session first", "Rolling high",
  ]);
});

test("status bar prioritizes session and weekly windows", () => {
  const windows: UsageSnapshot = {
    ...snapshot,
    metrics: [
      { name: "Credits", kind: "balance", usedPercent: null, remainingText: "$5" },
      { name: "Weekly", kind: "rolling", usedPercent: 39 },
      { name: "5-hour", kind: "session", usedPercent: 24 },
      { name: "Weekly Opus", kind: "rolling", usedPercent: 12 },
    ],
  };

  assert.deepEqual(statusBarMetrics(windows).map((metric) => metric.name), ["5-hour", "Weekly"]);
  assert.equal(segmentedUsageBar(24), "■ ■ □ □ □ □ □ □ □ □");
  assert.equal(segmentedUsageBar(39), "■ ■ ■ ■ □ □ □ □ □ □");
});

test("quota display flips the shown percentage and keeps used as the fallback", () => {
  assert.equal(normalizeQuotaDisplay("remaining"), "remaining");
  assert.equal(normalizeQuotaDisplay("used"), "used");
  assert.equal(normalizeQuotaDisplay("REMAINING"), "used");
  assert.equal(normalizeQuotaDisplay(undefined), "used");
  assert.equal(displayedPercent(28, "used"), 28);
  assert.equal(displayedPercent(28, "remaining"), 72);
  assert.equal(displayedPercent(0, "remaining"), 100);
  assert.equal(displayedPercent(100, "remaining"), 0);
  assert.equal(displayedPercent(140, "remaining"), 0);
  assert.equal(displayedPercent(-5, "used"), 0);
  assert.equal(displayedPercent(27.6, "remaining"), 72);
  // The bar and the number come from the same displayed value, so they never disagree.
  assert.equal(segmentedUsageBar(displayedPercent(24, "remaining")), "■ ■ ■ ■ ■ ■ ■ ■ □ □");
});

test("status bar provider selection supports legacy and multiple values", () => {
  assert.deepEqual(normalizeStatusBarProviders("claude"), ["claude"]);
  assert.deepEqual(normalizeStatusBarProviders(["codex", "gemini", "codex"]), ["codex", "gemini"]);
  assert.deepEqual(normalizeStatusBarProviders(["hottest", "claude"]), ["claude"]);
  assert.deepEqual(normalizeStatusBarProviders([]), []);
});

test("status bar checkboxes select providers and retain hottest as a fallback", () => {
  assert.deepEqual(statusBarProvidersFromCheckboxes({
    hottestWhenNoneSelected: true,
    codex: false,
    claude: false,
    copilot: false,
    gemini: false,
  }), ["hottest"]);
  assert.deepEqual(statusBarProvidersFromCheckboxes({
    hottestWhenNoneSelected: true,
    codex: true,
    claude: true,
    copilot: false,
    gemini: false,
  }, ["claude", "gemini", "codex", "copilot"]), ["claude", "codex"]);
  assert.deepEqual(statusBarProvidersFromCheckboxes({
    hottestWhenNoneSelected: false,
    codex: false,
    claude: false,
    copilot: false,
    gemini: false,
  }), []);
});

test("long reset countdowns use days and hours", () => {
  const now = Date.parse("2026-08-11T00:00:00Z");
  assert.equal(formatResetCountdown(undefined, now), "Reset not reported");
  assert.equal(formatResetCountdown("invalid", now), "Reset not reported");
  assert.equal(formatResetCountdown("2026-08-10T00:00:00Z", now), "Reset due");
  assert.equal(formatResetCountdown("2026-08-11T00:01:00Z", now), "Resets in 1m");
  assert.equal(formatResetCountdown("2026-08-17T12:49:00Z", now), "Resets in 6d 12h");
  assert.equal(formatResetCountdown("2026-08-11T23:49:00Z", now), "Resets in 23h 49m");
  assert.equal(formatResetCountdown("2026-08-12T00:00:00Z", now), "Resets in 1d");
});

test("credential normalization rejects whitespace and controls", () => {
  assert.equal(normalizeToken(" token-value "), "token-value");
  assert.equal(normalizeToken("token value"), undefined);
  assert.equal(normalizeToken("line\nbreak"), undefined);
});

test("refresh service keeps the previous snapshot stale after failure", async () => {
  let attempts = 0;
  const client: UsageClient = {
    id: "fixture",
    displayName: "Fixture",
    signInCommand: "fixture login",
    accountUrl: "https://example.com",
    async getUsage() {
      attempts += 1;
      if (attempts > 1) {
        throw new UsageProviderError("Fixture failed.");
      }
      return snapshot;
    },
  };
  const service = new UsageRefreshService({
    clients: [client],
    enabledProviderIds: () => ["fixture"],
    visibleIntervalMs: () => 60_000,
    backgroundIntervalMs: () => 60_000,
  });
  await service.refresh(true);
  await service.refresh(true);
  const state = service.getStates()[0];
  assert.equal(state?.snapshot, snapshot);
  assert.equal(state?.stale, true);
  assert.equal(state?.error, "Fixture failed.");
  assert.ok(state?.lastAttemptedAt);
  assert.ok(state?.nextRefreshAt);
  service.dispose();
});

test("retry-only refresh recovers stale providers without moving regular polling", async () => {
  let healthyAttempts = 0;
  let recoveringAttempts = 0;
  const healthy: UsageClient = {
    id: "healthy",
    displayName: "Healthy",
    signInCommand: "healthy login",
    accountUrl: "https://example.com/healthy",
    async getUsage() {
      healthyAttempts += 1;
      return { ...snapshot, providerId: "healthy", providerName: "Healthy" };
    },
  };
  const recovering: UsageClient = {
    id: "recovering",
    displayName: "Recovering",
    signInCommand: "recovering login",
    accountUrl: "https://example.com/recovering",
    async getUsage() {
      recoveringAttempts += 1;
      if (recoveringAttempts === 2) {
        throw new UsageProviderError("Temporary failure.", 1);
      }
      return { ...snapshot, providerId: "recovering", providerName: "Recovering" };
    },
  };
  const service = new UsageRefreshService({
    clients: [healthy, recovering],
    enabledProviderIds: () => ["healthy", "recovering"],
    visibleIntervalMs: () => 60_000,
    backgroundIntervalMs: () => 60_000,
  });

  await service.refresh(true);
  await service.refresh(true);
  const stale = service.getStates().find((state) => state.id === "recovering");
  assert.equal(stale?.stale, true);
  assert.ok(stale?.nextRefreshAt);
  const retryAt = new Date(stale.nextRefreshAt).getTime();
  while (Date.now() < retryAt) {
    await new Promise((resolve) => setTimeout(resolve, 1));
  }

  const regularDeadline = (service as unknown as { nextRegularRefreshAt: number }).nextRegularRefreshAt;
  await service.refresh(false);

  assert.equal(healthyAttempts, 2);
  assert.equal(recoveringAttempts, 3);
  const recovered = service.getStates().find((state) => state.id === "recovering");
  assert.equal(recovered?.stale, false);
  assert.equal(recovered?.error, undefined);
  assert.equal(recovered?.nextRefreshAt, undefined);
  assert.equal(
    (service as unknown as { nextRegularRefreshAt: number }).nextRegularRefreshAt,
    regularDeadline,
  );
  service.dispose();
});

test("disabled providers do not keep an expired retry timer hot", async () => {
  let enabledProviderIds = ["fixture"];
  let attempts = 0;
  const client: UsageClient = {
    id: "fixture",
    displayName: "Fixture",
    signInCommand: "fixture login",
    accountUrl: "https://example.com/fixture",
    async getUsage() {
      attempts += 1;
      throw new UsageProviderError("Temporary failure.", 1);
    },
  };
  const service = new UsageRefreshService({
    clients: [client],
    enabledProviderIds: () => enabledProviderIds,
    visibleIntervalMs: () => 60_000,
    backgroundIntervalMs: () => 60_000,
  });

  await service.refresh(true);
  await new Promise((resolve) => setTimeout(resolve, 5));
  enabledProviderIds = [];
  service.configurationChanged();

  const timer = (service as unknown as { timer?: NodeJS.Timeout }).timer;
  const scheduledDelay = (timer as unknown as { _idleTimeout?: number } | undefined)?._idleTimeout;
  assert.ok(scheduledDelay !== undefined && scheduledDelay > 50_000);
  await service.refresh(false);
  assert.equal(attempts, 1);
  service.dispose();
});

test("cached snapshots stay stale across generic failures and follow configured order", async () => {
  let enabledProviderIds = ["beta", "alpha"];
  const alpha: UsageClient = {
    id: "alpha",
    displayName: "Alpha",
    signInCommand: "alpha login",
    accountUrl: "https://example.com/alpha",
    async getUsage() {
      throw new Error("internal details must stay private");
    },
  };
  const beta: UsageClient = {
    id: "beta",
    displayName: "Beta",
    signInCommand: "beta login",
    accountUrl: "https://example.com/beta",
    async getUsage() {
      return { ...snapshot, providerId: "beta", providerName: "Beta" };
    },
  };
  const cachedAlpha = { ...snapshot, providerId: "alpha", providerName: "Alpha" };
  const service = new UsageRefreshService({
    clients: [alpha, beta],
    enabledProviderIds: () => enabledProviderIds,
    visibleIntervalMs: () => 60_000,
    backgroundIntervalMs: () => 60_000,
    initialSnapshots: { alpha: cachedAlpha },
  });

  assert.deepEqual(service.getStates().map((state) => state.id), ["beta", "alpha"]);
  assert.equal(service.getStates()[1]?.snapshot, cachedAlpha);
  assert.equal(service.getStates()[1]?.stale, true);
  await service.refresh(true);
  const failed = service.getStates().find((state) => state.id === "alpha");
  assert.equal(failed?.snapshot, cachedAlpha);
  assert.equal(failed?.stale, true);
  assert.equal(failed?.error, "UsageAI could not refresh this provider.");

  enabledProviderIds = ["alpha"];
  service.configurationChanged();
  assert.deepEqual(service.getStates().map((state) => state.id), ["alpha"]);
  service.dispose();
});

test("concurrent refresh calls coalesce and disposal prevents later work", async () => {
  let attempts = 0;
  let complete: ((value: UsageSnapshot) => void) | undefined;
  const pending = new Promise<UsageSnapshot>((resolve) => { complete = resolve; });
  const client: UsageClient = {
    id: "fixture",
    displayName: "Fixture",
    signInCommand: "fixture login",
    accountUrl: "https://example.com/fixture",
    async getUsage() {
      attempts += 1;
      return pending;
    },
  };
  const service = new UsageRefreshService({
    clients: [client],
    enabledProviderIds: () => ["fixture"],
    visibleIntervalMs: () => 60_000,
    backgroundIntervalMs: () => 60_000,
  });

  const first = service.refresh(true);
  const second = service.refresh(true);
  assert.equal(first, second);
  assert.equal(attempts, 1);
  complete?.(snapshot);
  await first;
  assert.equal(service.getStates()[0]?.refreshing, false);
  service.dispose();
  await service.refresh(true);
  assert.equal(attempts, 1);
});

test("a login that changed during a refresh is read by another one", async () => {
  let attempts = 0;
  let signedIn = false;
  let release: (() => void) | undefined;
  const service = new UsageRefreshService({
    clients: [{
      id: "fixture",
      displayName: "Fixture",
      signInCommand: "fixture login",
      accountUrl: "https://example.com/fixture",
      async getUsage() {
        attempts += 1;
        const read = signedIn;
        if (attempts === 1) await new Promise<void>((resolve) => { release = resolve; });
        if (!read) throw new Error("signed out");
        return snapshot;
      },
    }],
    enabledProviderIds: () => ["fixture"],
    visibleIntervalMs: () => 60_000,
    backgroundIntervalMs: () => 60_000,
  });
  const running = service.refresh(true);
  signedIn = true;
  const after = service.refreshAfterCurrent();
  release?.();
  await running;
  await after;
  assert.equal(attempts, 2);
  assert.equal(service.getStates()[0]?.error, undefined);
  assert.equal(service.getStates()[0]?.snapshot, snapshot);
  service.dispose();
});

test("pace compares a window's use with the time it has run, and survives being inlined", () => {
  const now = Date.parse("2026-11-05T10:00:00Z");
  // A weekly window half over.
  const weekly = (usedPercent: number | null, daysLeft = 3.5) => ({
    usedPercent,
    resetsAt: new Date(now + daysLeft * 86_400_000).toISOString(),
    durationMinutes: 10_080,
  });
  assert.equal(paceText(weekly(48), now), "On pace");
  assert.equal(paceText(weekly(30), now), "20% under pace");
  assert.equal(paceText(weekly(70), now), "20% over pace");
  assert.equal(paceText(weekly(1, 6.9), now), "");
  assert.equal(paceText(weekly(100), now), "");
  assert.equal(paceText(weekly(null), now), "");
  assert.equal(paceText({ usedPercent: 30, resetsAt: weekly(30).resetsAt }, now), "");
  assert.equal(paceText({ ...weekly(30), isUnlimited: true }, now), "");
  // The dashboard webview gets this function through toString(), so it must need nothing outside itself.
  const inlined = new Function(`return (${paceText.toString()});`)() as typeof paceText;
  assert.equal(inlined(weekly(70), now), "20% over pace");

  // The marker is a position, so it shows from the start of a window and on a full limit too.
  assert.equal(evenPacePercent(weekly(30), now), 50);
  assert.equal(evenPacePercent(weekly(100), now), 50);
  assert.equal(Math.round(evenPacePercent(weekly(1, 6.9), now) ?? -1), 1);
  assert.equal(evenPacePercent(weekly(30), now + 4 * 86_400_000), undefined);
  assert.equal(evenPacePercent(weekly(null), now), undefined);
  assert.equal(evenPacePercent({ usedPercent: 30, resetsAt: "not a date", durationMinutes: 300 }, now), undefined);
  const inlinedMarker = new Function(`return (${evenPacePercent.toString()});`)() as typeof evenPacePercent;
  assert.equal(inlinedMarker(weekly(30), now), 50);
});
