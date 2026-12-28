import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { mkdir, mkdtemp, rm, utimes, writeFile } from "node:fs/promises";
import * as os from "node:os";
import * as path from "node:path";
import test from "node:test";
import {
  AccountService,
  describePerson,
  displayFolder,
  resolveAccounts,
  sanitizeAccountState,
  type AccountIdentityChange,
  type AccountState,
  type ResolveAccountsInput,
} from "../src/account-service";
import {
  accountIdForPath,
  correctsRememberedIdentity,
  identityKey,
  isRememberedPerson,
  loginEmail,
  readClaudeIdentity,
  rememberedIdentityKey,
  type AccountEntry,
  type AccountIdentity,
} from "../src/accounts";
import type { ProviderState } from "../src/model";
import { loginShell } from "../src/login-terminal";
import { canReadCopilotStore } from "../src/copilot-store";
import { copilotSignInHelp, findCopilotLogin } from "../src/providers/copilot";
import { findAgyLogin, hasLoginCommand } from "../src/providers/gemini";
import { keepAction, offerSignBackIn, signInFromDashboard, signBackInAction, type SignBackInDependencies } from "../src/sign-back-in";

const home = path.resolve(os.tmpdir(), "usageai-identity-home");
const folder = (name: string): string => path.join(home, name);
const personal: AccountIdentity = { email: "me@example.com", organizationId: "org-me", organizationName: "me@example.com's Organization" };
const team: AccountIdentity = { email: "team@example.com", organizationId: "org-team", organizationName: "Example Team" };
const key = (identity: AccountIdentity): string => identityKey(identity)!;

/** The main login and an added "Team" folder, holding the given people. */
function input(main: AccountIdentity, extra: AccountIdentity, state: AccountState): ResolveAccountsInput {
  return {
    defaults: [{ source: { provider: "claude", path: folder(".claude") }, identity: main }],
    configured: [{ source: { provider: "claude", path: folder("team"), label: "Team", hidden: false }, identity: extra }],
    discovered: [],
    state,
  };
}

const teamUnit = `claude@${accountIdForPath(folder("team"))}`;
const labels = (entries: readonly AccountEntry[]): string[] => entries.map((entry) => entry.label);

test("the login folder that switched to a shown person is the repeat, the main login included", () => {
  // The main login was signed in to the team's person after the team folder had them.
  const switched = resolveAccounts(input(team, team, {
    shown: [],
    ignored: [],
    identities: {
      claude: { key: key(team), since: 2_000 },
      [teamUnit]: { key: key(team) },
    },
  }));
  assert.deepEqual(labels(switched.shown), ["Team"]);
  assert.deepEqual(switched.duplicates.map((entry) => [entry.account.unitKey, entry.shownAs]), [["claude", "Team"]]);

  // Read before its new person was recorded, a folder counts as the one that just switched.
  const unrecorded = resolveAccounts(input(team, team, {
    shown: [],
    ignored: [],
    identities: { claude: { key: key(personal) }, [teamUnit]: { key: key(team), since: 1_000 } },
  }));
  assert.deepEqual(unrecorded.duplicates.map((entry) => entry.account.unitKey), ["claude"]);

  // Switched back, both show again, the main login first.
  const restored = resolveAccounts(input(personal, team, {
    shown: [],
    ignored: [],
    identities: { claude: { key: key(personal), since: 3_000 }, [teamUnit]: { key: key(team) } },
  }));
  assert.deepEqual(labels(restored.shown), [personal.email, "Team"]);
  assert.equal(restored.duplicates.length, 0);

  // The added folder switching to the main login's person is the repeat in turn.
  const extraSwitched = resolveAccounts(input(personal, personal, {
    shown: [],
    ignored: [],
    identities: { claude: { key: key(personal) }, [teamUnit]: { key: key(personal), since: 4_000 } },
  }));
  assert.deepEqual(labels(extraSwitched.shown), [personal.email]);
  assert.deepEqual(extraSwitched.duplicates.map((entry) => [entry.account.unitKey, entry.shownAs]), [[teamUnit, personal.email]]);
});

test("with no switch recorded, one person keeps today's order: main, then added, then found", () => {
  const found = { provider: "claude" as const, path: folder(".claude-lab"), id: accountIdForPath(folder(".claude-lab")) };
  const withFound = (state: AccountState): ResolveAccountsInput => ({ ...input(team, team, state), discovered: [{ source: found, identity: team }] });

  for (const state of [
    { shown: [found.id], ignored: [] },
    { shown: [found.id], ignored: [], identities: {} },
    { shown: [found.id], ignored: [], identities: { claude: { key: key(team) }, [teamUnit]: { key: key(team) } } },
    { shown: [found.id], ignored: [], identities: { claude: { key: key(team), since: 5 }, [teamUnit]: { key: key(team), since: 5 }, [`claude@${found.id}`]: { key: key(team), since: 5 } } },
  ] satisfies AccountState[]) {
    const resolved = resolveAccounts(withFound(state));
    assert.deepEqual(labels(resolved.shown), [team.email]);
    assert.deepEqual(resolved.duplicates.map((entry) => [entry.account.label, entry.shownAs]), [["Team", team.email], [team.email, team.email]]);
  }
});

test("a found folder waiting for an answer never claims a person", () => {
  const found = { provider: "claude" as const, path: folder(".claude-lab"), id: accountIdForPath(folder(".claude-lab")) };
  const other = { provider: "claude" as const, path: folder(".claude-other"), id: accountIdForPath(folder(".claude-other")) };
  // It has held the person longest, but nobody answered for it: the main login keeps showing them.
  const resolved = resolveAccounts({
    defaults: [{ source: { provider: "claude", path: folder(".claude") }, identity: team }],
    configured: [],
    discovered: [{ source: found, identity: team }],
    state: { shown: [], ignored: [], identities: { claude: { key: key(team), since: 9_000 }, [`claude@${found.id}`]: { key: key(team) } } },
  });
  assert.deepEqual(resolved.shown.map((entry) => entry.unitKey), ["claude"]);
  assert.deepEqual(resolved.duplicates.map((entry) => [entry.account.id, entry.shownAs]), [[found.id, team.email]]);
  assert.equal(resolved.pending.length, 0);

  // Two waiting folders with one person are both asked about; neither repeats the other.
  const waiting = resolveAccounts({
    defaults: [{ source: { provider: "claude", path: folder(".claude") }, identity: personal }],
    configured: [],
    discovered: [{ source: found, identity: team }, { source: other, identity: team }],
    state: { shown: [], ignored: [], identities: { [`claude@${found.id}`]: { key: key(team) } } },
  });
  assert.deepEqual(waiting.pending.map((entry) => entry.id), [found.id, other.id]);
  assert.equal(waiting.duplicates.length, 0);
});

test("remembered identities are sanitized: known unit keys, bounded, no other fields", () => {
  const state = sanitizeAccountState({
    shown: [],
    ignored: [],
    identities: {
      claude: { key: "me@example.com|org-me", since: 5, person: "me@example.com\u0007", token: "secret" },
      "codex@1a2b3c4d": { key: "c@example.com|", since: -1 },
      "copilot": { key: "x" },
      "claude@nothex!!": { key: "x" },
      "claude@aaaaaaaa": { key: "" },
      "claude@bbbbbbbb": "not an object",
      "codex@cccccccc": { key: "k".repeat(600) },
    },
  });
  assert.deepEqual(state?.identities, {
    claude: { key: "me@example.com|org-me", since: 5, person: "me@example.com" },
    "codex@1a2b3c4d": { key: "c@example.com|" },
  });
  assert.equal(sanitizeAccountState({ shown: [], ignored: [], identities: [] })?.identities, undefined);
  const many = Object.fromEntries(Array.from({ length: 300 }, (_, index) => [`claude@${index.toString(16).padStart(8, "0")}`, { key: `k${index}` }]));
  assert.equal(Object.keys(sanitizeAccountState({ shown: [], ignored: [], identities: many })?.identities ?? {}).length, 256);
});

test("a person is named by email, with an organization only when it adds something", () => {
  assert.equal(describePerson(personal), "me@example.com");
  assert.equal(describePerson(team), "team@example.com (Example Team)");
  assert.equal(describePerson({ email: "a@example.com", organizationName: " " }), "a@example.com");
  assert.equal(describePerson({ organizationName: "Example Team" }), "Example Team");
  assert.equal(describePerson({}), "another account");
  assert.equal(displayFolder(path.join(home, ".claude"), home), `~${path.sep}.claude`);
  assert.equal(displayFolder(path.join(os.tmpdir(), "elsewhere"), home), path.join(os.tmpdir(), "elsewhere"));
  assert.equal(displayFolder(home, home), home);
});

async function writeClaudeProfile(file: string, identity: AccountIdentity): Promise<void> {
  await writeFile(file, JSON.stringify({
    oauthAccount: { emailAddress: identity.email, organizationUuid: identity.organizationId, organizationName: identity.organizationName },
  }), "utf8");
}

test("a login folder signed in to someone else is noticed from its credential file and announced once", async () => {
  const root = await mkdtemp(path.join(os.tmpdir(), "usageai-identity-switch-"));
  try {
    const main = path.join(root, ".claude");
    const teamFolder = path.join(root, "profiles", "team");
    for (const login of [main, teamFolder]) {
      await mkdir(login, { recursive: true });
      await writeFile(path.join(login, ".credentials.json"), JSON.stringify({ claudeAiOauth: { accessToken: "token-value" } }), "utf8");
    }
    const mainCredentials = path.join(main, ".credentials.json");
    const mainProfile = path.join(root, ".claude.json");
    await writeClaudeProfile(mainProfile, personal);
    await writeClaudeProfile(path.join(teamFolder, ".claude.json"), team);
    let written = 1_000_000;
    const touch = async (file: string): Promise<void> => {
      written += 60;
      await utimes(file, written, written);
    };
    await touch(mainCredentials);

    let saved: unknown = { shown: [], ignored: [], lastScanAt: 1, standardMain: true };
    let now = 10_000;
    const changes: AccountIdentityChange[] = [];
    const service = new AccountService({
      home: () => root,
      environment: () => ({}),
      settings: () => [{ provider: "claude", path: teamFolder, label: "Team" }],
      loadState: () => saved,
      saveState: (state) => { saved = state; },
      now: () => now,
      identityChanged: (change) => changes.push(change),
    });
    const claudeCards = (): string[] => service.accounts.filter((account) => account.provider === "claude").map((account) => account.label);

    // An upgrade: both folders are recorded with no time, so neither counts as having switched.
    await service.scan();
    assert.deepEqual(claudeCards(), [personal.email, "Team"]);
    const recorded = (saved as AccountState).identities ?? {};
    assert.deepEqual(recorded.claude, { key: key(personal), person: personal.email });
    assert.deepEqual(recorded[`claude@${accountIdForPath(teamFolder)}`], { key: key(team), person: "team@example.com (Example Team)" });
    assert.doesNotMatch(JSON.stringify(saved), /token-value/);
    assert.equal(await service.checkForChanges(), false);

    // The main login signs in to the team's person: nothing is read until its credential file is written.
    now = 20_000;
    await writeClaudeProfile(mainProfile, team);
    assert.equal(await service.checkForChanges(), false);
    assert.deepEqual(claudeCards(), [personal.email, "Team"]);
    await touch(mainCredentials);
    assert.equal(await service.checkForChanges(), true);
    assert.deepEqual(claudeCards(), ["Team"]);
    assert.deepEqual(service.duplicates.map((entry) => [entry.account.unitKey, entry.shownAs]), [["claude", "Team"]]);
    assert.equal(changes.length, 1);
    assert.equal(
      changes[0]?.message,
      `The Claude Code login in ~${path.sep}.claude is now signed in to team@example.com (Example Team) (was me@example.com), the account Team already shows, so it is hidden.`,
    );
    assert.equal(changes[0]?.account.unitKey, "claude");
    assert.equal(changes[0]?.previous, personal.email);
    assert.equal(changes[0]?.shownAs, "Team");
    assert.equal((saved as AccountState).identities?.claude?.since, 20_000);

    // Told once: reading the same person again is no change.
    await touch(mainCredentials);
    assert.equal(await service.checkForChanges(), true);
    await service.reload();
    assert.equal(changes.length, 1);
    assert.deepEqual(claudeCards(), ["Team"]);

    // A sign-out leaves the record alone, so signing back in to the same person is no switch.
    await writeFile(mainProfile, "{}", "utf8");
    await touch(mainCredentials);
    await service.checkForChanges();
    await writeClaudeProfile(mainProfile, team);
    await touch(mainCredentials);
    await service.checkForChanges();
    assert.equal(changes.length, 1);

    // Signed back in to the previous person: both show again, and there is nothing left to answer.
    now = 30_000;
    await writeClaudeProfile(mainProfile, personal);
    await touch(mainCredentials);
    assert.equal(await service.checkForChanges(), true);
    assert.deepEqual(claudeCards(), [personal.email, "Team"]);
    assert.equal(changes.length, 2);
    assert.equal(
      changes[1]?.message,
      `The Claude Code login in ~${path.sep}.claude is signed back in to me@example.com.`,
    );
    assert.equal(changes[1]?.signedBack, true);
    assert.equal(changes[1]?.shownAs, undefined);

    // A folder first seen after the identities were recorded counts as the newest holder.
    const later = path.join(root, ".claude-later");
    await mkdir(later, { recursive: true });
    await writeFile(path.join(later, ".credentials.json"), "{}", "utf8");
    await writeClaudeProfile(path.join(later, ".claude.json"), team);
    now = 40_000;
    await service.scan();
    assert.equal((saved as AccountState).identities?.[`claude@${accountIdForPath(later)}`]?.since, 40_000);
    assert.equal(changes.length, 2);

    // A found folder that only ever repeated someone was never shown: its switch is recorded silently.
    assert.ok(service.duplicates.some((entry) => entry.account.path === later));
    now = 50_000;
    await writeClaudeProfile(path.join(later, ".claude.json"), personal);
    await touch(path.join(later, ".credentials.json"));
    assert.equal(await service.checkForChanges(), true);
    assert.equal((saved as AccountState).identities?.[`claude@${accountIdForPath(later)}`]?.key, key(personal));
    assert.equal(changes.length, 2);

    // With no credential file (the token kept elsewhere), the profile a sign-in rewrites is watched.
    await rm(mainCredentials);
    assert.equal(await service.checkForChanges(), true);
    now = 60_000;
    await writeClaudeProfile(mainProfile, team);
    await touch(mainProfile);
    assert.equal(await service.checkForChanges(), true);
    assert.equal(changes.length, 3);
    assert.equal(changes[2]?.account.unitKey, "claude");

    // The wrong person again: the one to go back to is still the first.
    const guest = { ...personal, email: "guest@example.com" };
    now = 70_000;
    await writeClaudeProfile(mainProfile, guest);
    await touch(mainProfile);
    await service.checkForChanges();
    assert.equal(changes.length, 4);
    assert.equal(changes[3]?.previous, personal.email);
    assert.equal(changes[3]?.signedBack, undefined);

    // Closing the earlier notice changes nothing: this one is still waiting.
    service.acceptSwitch(changes[2]!);
    now = 72_000;
    await writeClaudeProfile(mainProfile, personal);
    await touch(mainProfile);
    await service.checkForChanges();
    assert.equal(changes.pop()?.signedBack, true);
    now = 74_000;
    await writeClaudeProfile(mainProfile, guest);
    await touch(mainProfile);
    await service.checkForChanges();
    assert.equal(changes.length, 5);

    // Kept: going back is then a switch like any other.
    service.acceptSwitch(changes.pop()!);
    now = 80_000;
    await writeClaudeProfile(mainProfile, personal);
    await touch(mainProfile);
    await service.checkForChanges();
    assert.equal(changes.length, 5);
    assert.equal(changes[4]?.signedBack, undefined);
    assert.equal(changes[4]?.previous, "guest@example.com (me@example.com's Organization)");
    service.acceptSwitch(changes[4]!);

    // A folder found and never shown switches silently, so it is not waited for once it is shown.
    now = 90_000;
    await service.answer(accountIdForPath(later), "ignore");
    await writeClaudeProfile(path.join(later, ".claude.json"), { email: "one@example.com", organizationId: "org-1" });
    await touch(path.join(later, ".claude.json"));
    await touch(path.join(later, ".credentials.json"));
    await service.checkForChanges();
    await service.answer(accountIdForPath(later), "show");
    await writeClaudeProfile(path.join(later, ".claude.json"), { email: "two@example.com", organizationId: "org-2" });
    await touch(path.join(later, ".credentials.json"));
    await service.checkForChanges();
    assert.equal(changes.length, 6);
    assert.equal(changes[5]?.previous, "one@example.com");
    service.dispose();
  } finally {
    await rm(root, { recursive: true, force: true });
  }
});

test("a person remembered by organization alone is recognised once the email is known", () => {
  assert.equal(isRememberedPerson(personal, key(personal)!), true);
  assert.equal(isRememberedPerson(personal, "|org-me"), true);
  assert.equal(isRememberedPerson(personal, "|org-team"), false);
  // The stale profile's key names whoever left, never this person.
  assert.equal(isRememberedPerson({ organizationId: "org-me", staleKey: key(team)! }, key(team)!), false);
});

test("the switch notice offers Sign Back In… and Keep, and signs in to the folder it names", async () => {
  const main: AccountEntry = {
    provider: "claude", id: "default", unitKey: "claude", path: folder(".claude"), source: "default", identity: team, label: "Personal", hidden: false,
  };
  const work: AccountEntry = {
    provider: "codex", id: "1a2b3c4d", unitKey: "codex@1a2b3c4d", path: folder(".codex-work"), source: "found", identity: {}, label: "Work", hidden: false,
  };
  const change = (account: AccountEntry, previous?: string): AccountIdentityChange => ({
    account, current: "team@example.com", ...(previous ? { previous } : {}), message: `notice for ${account.label}`,
  });
  const calls: string[] = [];
  const logins: Array<{ environment: Readonly<Record<string, string | null>>; executable: string; args: readonly string[]; onClosed?: () => void }> = [];
  let choice: string | undefined = keepAction;
  let terminal = true;
  let launch: { executable: string; args: readonly string[] } | undefined = { executable: "cli", args: ["--prefix"] };
  const dependencies: SignBackInDependencies = {
    ui: {
      warn: async (message, ...actions) => { calls.push(`warn:${message}|${actions.join("|")}`); return choice; },
      info: (message) => calls.push(`info:${message}`),
      copy: async (text) => { calls.push(`copy:${text}`); },
      runLogin: (options) => { logins.push(options); },
    },
    providerName: (provider) => provider === "claude" ? "Claude Code" : "Codex",
    findLogin: async () => launch,
    canRunLoginInTerminal: () => terminal,
    environment: () => ({}),
  };

  assert.equal(await offerSignBackIn(dependencies, change(main, "me@example.com")), "kept");
  assert.deepEqual(calls, [`warn:notice for Personal|${signBackInAction}|${keepAction}`]);
  assert.equal(logins.length, 0);
  choice = undefined;
  assert.equal(await offerSignBackIn(dependencies, change(main)), "dismissed");

  // The main login's terminal drops an inherited folder variable, and Claude's login page gets the email.
  calls.length = 0;
  choice = signBackInAction;
  assert.equal(await offerSignBackIn(dependencies, change(main, "me@example.com")), "signIn");
  assert.deepEqual(logins[0], { name: "UsageAI: Claude Code sign-in", environment: { CLAUDE_CONFIG_DIR: null }, executable: "cli", args: ["--prefix", "auth", "login", "--claudeai", "--email", "me@example.com"] });
  assert.equal(calls[1], "info:Sign in to me@example.com in the browser.");

  // The accounts are read again once that terminal closes, and a folder signed back in asks nothing.
  let refreshed = 0;
  await offerSignBackIn({ ...dependencies, refresh: () => { refreshed++; } }, change(main, "me@example.com"));
  logins.pop()?.onClosed?.();
  assert.equal(refreshed, 1);
  calls.length = 0;
  assert.equal(await offerSignBackIn(dependencies, { ...change(main), signedBack: true }), "signedBack");
  assert.deepEqual(calls, ["info:notice for Personal"]);

  // Another account's terminal gets its own folder.
  await offerSignBackIn(dependencies, change(work));
  assert.deepEqual(logins[1]?.environment, { CODEX_HOME: folder(".codex-work") });
  assert.deepEqual(logins[1]?.args, ["--prefix", "login"]);
  assert.match(calls.at(-1) ?? "", /Sign in to the account it had before in the browser/);

  // Without a terminal on this computer, or without the CLI, the command is copied.
  terminal = false;
  calls.length = 0;
  await offerSignBackIn(dependencies, change(main, "me@example.com"));
  assert.equal(calls[1], "copy:claude auth login --claudeai");
  launch = undefined;
  terminal = true;
  calls.length = 0;
  await offerSignBackIn(dependencies, change(work));
  assert.match(calls[1] ?? "", /^copy:.*CODEX_HOME.*\.codex-work.*codex login$/);
  assert.match(calls[2] ?? "", /^info:Run this in a terminal on this computer \(copied\)/);
  assert.equal(logins.length, 2);

  // Only a plain address reaches the command line.
  assert.equal(loginEmail("me+team@example.com (Acme & Co)"), "me+team@example.com");
  for (const other of [undefined, "Acme", "another account", "--console@example.com", "me@example.com&calc", "%PATH%@example.com"]) {
    assert.equal(loginEmail(other), undefined);
  }
});

test("the dashboard's Sign in runs each card's own login and refreshes when its terminal closes", async () => {
  const calls: string[] = [];
  const logins: Array<{ environment: Readonly<Record<string, string | null>>; args: readonly string[]; onClosed?: () => void }> = [];
  const entry = (unitKey: string, folderName: string): AccountEntry => ({
    provider: "claude", id: "x", unitKey, path: folder(folderName), source: "found", identity: { email: "me@example.com" }, label: "x", hidden: false,
  });
  const shown = [entry("claude", ".claude"), entry("claude@1a2b3c4d", ".claude-work")];
  const state = (id: string): ProviderState => ({
    id, displayName: "Card", signInCommand: `${id} command`, accountUrl: "https://example.com", stale: false, refreshing: false,
  });
  let terminal = true;
  let installed = true;
  let moved = false;
  let unreadable = "";
  const dependencies = {
    ui: {
      info: (message: string) => { calls.push(`info:${message}`); },
      copy: async (text: string) => { calls.push(`copy:${text}`); },
      runLogin: (options: (typeof logins)[number]) => { logins.push(options); },
    },
    findSignIn: async (provider: string) => installed ? { executable: "cli", args: [provider] } : undefined,
    account: (unitKey: string) => shown.find((candidate) => candidate.unitKey === unitKey),
    folderExists: async () => !moved,
    unreadableLogin: async (provider: string) => provider === unreadable ? "what works instead" : undefined,
    canRunLoginInTerminal: () => terminal,
    refresh: () => { calls.push("refresh"); },
  };

  for (const id of ["claude", "claude@1a2b3c4d", "codex", "copilot", "gemini"]) {
    await signInFromDashboard(dependencies, state(id));
  }
  assert.deepEqual(logins.map((login) => login.environment), [
    { CLAUDE_CONFIG_DIR: null }, { CLAUDE_CONFIG_DIR: folder(".claude-work") }, { CODEX_HOME: null }, { GH_TOKEN: null, GITHUB_TOKEN: null }, {},
  ]);
  assert.deepEqual(logins.map((login) => login.args.join(" ")), [
    "claude --email me@example.com", "claude --email me@example.com", "codex", "copilot", "gemini",
  ]);
  assert.equal(calls.length, 0);
  logins[0]?.onClosed?.();
  assert.equal(calls.join(), "refresh");

  // An account that is gone never signs in as the main login; it, a missing CLI and a remote window copy.
  calls.length = 0;
  await signInFromDashboard(dependencies, state("claude@ffffffff"));
  installed = false;
  await signInFromDashboard(dependencies, state("codex"));
  installed = true;
  terminal = false;
  await signInFromDashboard(dependencies, state("gemini"));
  assert.equal(logins.length, 5);
  assert.deepEqual(calls.filter((call) => call.startsWith("copy:")), ["copy:claude@ffffffff command", "copy:codex command", "copy:gemini command"]);

  // A login UsageAI could not read is never started, and neither is one for a folder that is gone,
  // which the CLI would create again; the main login's standard folder may well be missing.
  terminal = true;
  calls.length = 0;
  unreadable = "copilot";
  await signInFromDashboard(dependencies, state("copilot"));
  assert.deepEqual(calls, ["info:what works instead"]);
  moved = true;
  await signInFromDashboard(dependencies, state("claude@1a2b3c4d"));
  assert.match(calls[1] ?? "", /^info:The folder of this login is gone: .*\.claude-work/);
  assert.equal(calls.length, 2);
  assert.equal(logins.length, 5);
  await signInFromDashboard(dependencies, state("claude"));
  assert.equal(logins.length, 6);
});

test("Copilot signs in through its own CLI or the GitHub CLI, and Gemini through agy login", async () => {
  const root = await mkdtemp(path.join(os.tmpdir(), "usageai-logins-"));
  const saved = { PATH: process.env.PATH, APPDATA: process.env.APPDATA, ANTIGRAVITY_CLI_PATH: process.env.ANTIGRAVITY_CLI_PATH };
  const suffix = process.platform === "win32" ? ".exe" : "";
  try {
    process.env.PATH = root;
    process.env.APPDATA = root;
    const readable = async () => true;
    const unreadableStore = async () => false;
    assert.equal(await findCopilotLogin(true, readable), undefined);
    const gh = path.join(root, `gh${suffix}`);
    const agy = path.join(root, `agy${suffix}`);
    await writeFile(gh, "", { mode: 0o755 });
    await writeFile(agy, "", { mode: 0o755 });
    const gitHub = { executable: gh, args: ["auth", "login", "--hostname", "github.com", "--web"] };
    assert.deepEqual(await findCopilotLogin(true, readable), gitHub);
    assert.equal(await findCopilotLogin(false, readable), undefined);
    // Its own CLI comes first, but only where the login it saves can be read back; an npm install on
    // Windows runs through Node, never its batch file.
    if (process.platform === "win32") {
      const script = path.join(root, "node_modules", "@github", "copilot", "npm-loader.js");
      await mkdir(path.dirname(script), { recursive: true });
      for (const file of [path.join(root, "copilot.cmd"), path.join(root, "node.exe"), script]) await writeFile(file, "");
      assert.deepEqual(await findCopilotLogin(false, readable), { executable: path.join(root, "node.exe"), args: [script, "login"] });
    }
    const copilot = path.join(root, `copilot${suffix}`);
    await writeFile(copilot, "", { mode: 0o755 });
    assert.deepEqual(await findCopilotLogin(true, readable), { executable: copilot, args: ["login"] });
    assert.deepEqual(await findCopilotLogin(true, unreadableStore), gitHub);
    assert.equal(await findCopilotLogin(false, unreadableStore), undefined);
    assert.deepEqual([await canReadCopilotStore("win32"), await canReadCopilotStore("darwin"), await canReadCopilotStore("linux")], [true, false, false]);
    await writeFile(path.join(root, "secret-tool"), "", { mode: 0o755 });
    assert.equal(await canReadCopilotStore("linux"), true);
    assert.match(copilotSignInHelp("linux"), /secret-tool/);
    assert.doesNotMatch(copilotSignInHelp("darwin"), /secret-tool/);
    process.env.ANTIGRAVITY_CLI_PATH = agy;
    assert.deepEqual(await findAgyLogin(async () => "1.6.3\n"), { executable: agy, args: ["login"] });
    assert.deepEqual(await findAgyLogin(async () => "1.5.27"), { executable: agy, args: [] });
    // One that cannot say its version counts as current.
    assert.deepEqual((await findAgyLogin())?.args, ["login"]);
    assert.deepEqual(["1.5.28", "1.6.0", "2.0.0", "", "0.9.99", "1.4.40"].map(hasLoginCommand), [true, true, true, true, false, false]);
  } finally {
    for (const [name, value] of Object.entries(saved)) {
      if (value === undefined) delete process.env[name];
      else process.env[name] = value;
    }
    await rm(root, { recursive: true, force: true });
  }
});

test("a sign-in terminal closes after a success and waits after a failure", () => {
  const launch = { executable: "C:\\a & (b)\\cli.exe", args: ["login", "--email", "me@example.com"] };
  assert.deepEqual(loginShell(launch, "win32", "C:\\Windows"), {
    shellPath: "C:\\Windows\\System32\\cmd.exe",
    shellArgs: "/d /v:off /s /c \"\"C:\\a & (b)\\cli.exe\" \"login\" \"--email\" \"me@example.com\" || pause\"",
  });
  // What cmd would expand, or no system folder to find it in, runs unwrapped.
  assert.deepEqual(loginShell({ executable: "C:\\%TEMP%\\cli.exe", args: ["login"] }, "win32", "C:\\Windows"), { shellPath: "C:\\%TEMP%\\cli.exe", shellArgs: ["login"] });
  assert.equal(loginShell(launch, "win32", "").shellPath, launch.executable);
  assert.deepEqual((loginShell(launch, "linux").shellArgs as string[]).slice(2), ["sh", launch.executable, ...launch.args]);

  // The system's shell really runs it: arguments arrive whole, and only a failure asks for a key.
  const run = (code: number) => {
    const shell = loginShell({ executable: process.execPath, args: ["-e", `console.log(process.argv[1]);process.exit(${code})`, "a & b"] });
    return spawnSync(shell.shellPath, typeof shell.shellArgs === "string" ? [shell.shellArgs] : shell.shellArgs, {
      encoding: "utf8", input: "\n", timeout: 20_000, windowsVerbatimArguments: true,
    });
  };
  const [succeeded, failed] = [run(0), run(7)];
  assert.equal(succeeded.stdout.trim(), "a & b");
  assert.match(failed.stdout, /^a & b\r?\n[\s\S]*\S/);
});

async function writeClaudeLogin(
  folderPath: string,
  profilePath: string,
  profile: { email: string; account: string; organization: string; name: string },
  credentials: { account: string; organization: string },
): Promise<void> {
  await mkdir(folderPath, { recursive: true });
  await writeFile(profilePath, JSON.stringify({
    oauthAccount: { emailAddress: profile.email, accountUuid: profile.account, organizationUuid: profile.organization, organizationName: profile.name },
  }), "utf8");
  await writeFile(path.join(folderPath, ".credentials.json"), JSON.stringify({
    claudeAiOauth: { accessToken: "token-value", refreshToken: "refresh-value", accountUuid: credentials.account, organizationUuid: credentials.organization },
  }), "utf8");
}

test("a stale Claude profile is read through the account its credential file names", async () => {
  const root = await mkdtemp(path.join(os.tmpdir(), "usageai-stale-profile-"));
  try {
    const login = path.join(root, "login");
    const profile = path.join(login, ".claude.json");
    const credentials = path.join(login, ".credentials.json");
    const teamProfile = { email: "me@example.com", account: "acct-team", organization: "org-team", name: "Example Team" };
    const staleKey = "me@example.com|org-team";

    // Agreeing files: the profile's reading, as before.
    await writeClaudeLogin(login, profile, teamProfile, { account: "acct-team", organization: "org-team" });
    assert.deepEqual(await readClaudeIdentity(profile, credentials), { email: "me@example.com", organizationId: "org-team", organizationName: "Example Team" });

    // Signed in to another account, the profile left behind.
    await writeClaudeLogin(login, profile, teamProfile, { account: "acct-personal", organization: "org-personal" });
    const corrected = await readClaudeIdentity(profile, credentials);
    assert.deepEqual(corrected, { organizationId: "org-personal", staleKey });
    assert.equal(identityKey(corrected), undefined);
    assert.equal(rememberedIdentityKey(corrected), "|org-personal");
    assert.equal(correctsRememberedIdentity(corrected, staleKey), true);
    assert.equal(correctsRememberedIdentity(corrected, "|org-personal"), false);
    assert.equal(correctsRememberedIdentity(corrected, undefined), false);
    assert.equal(correctsRememberedIdentity(corrected, "other@example.com|org-9"), false);

    // The same account in another organization keeps its email but not the other's name.
    await writeClaudeLogin(login, profile, teamProfile, { account: "acct-team", organization: "org-personal" });
    const sameAccount = await readClaudeIdentity(profile, credentials);
    assert.deepEqual(sameAccount, { email: "me@example.com", organizationId: "org-personal", staleKey });
    assert.equal(correctsRememberedIdentity(sameAccount, "|org-personal"), true);
    assert.equal(correctsRememberedIdentity({ email: "me@example.com", organizationId: "org-personal" }, "|org-personal"), true);
    assert.equal(correctsRememberedIdentity({ organizationId: "org-personal" }, "|org-x"), false);

    // Credentials without the ids, unreadable, missing or not given: the profile alone.
    for (const content of ["{}", JSON.stringify({ claudeAiOauth: {} }), JSON.stringify({ claudeAiOauth: 7 }), "{broken", "[]"]) {
      await writeFile(credentials, content, "utf8");
      assert.equal(identityKey(await readClaudeIdentity(profile, credentials)), staleKey);
    }
    await rm(credentials);
    assert.equal(identityKey(await readClaudeIdentity(profile, credentials)), staleKey);
    assert.equal(identityKey(await readClaudeIdentity(profile)), staleKey);
    // Credentials without a profile stay unknown: an organization alone is not a person.
    await writeClaudeLogin(login, path.join(root, "unused.json"), teamProfile, { account: "acct-personal", organization: "org-personal" });
    await writeFile(profile, JSON.stringify({ oauthAccount: {} }), "utf8");
    assert.deepEqual(await readClaudeIdentity(profile, credentials), {});
  } finally {
    await rm(root, { recursive: true, force: true });
  }
});

test("a main login read correctly at last shows the account taken for its repeat, announcing nothing", async () => {
  const root = await mkdtemp(path.join(os.tmpdir(), "usageai-stale-main-"));
  try {
    const main = path.join(root, ".claude");
    const mainProfile = path.join(root, ".claude.json");
    const teamFolder = path.join(root, "profiles", "team");
    const teamProfile = { email: "me@example.com", account: "acct-team", organization: "org-team", name: "Example Team" };
    // The main folder signed back in to the personal account; its profile still names the team.
    await writeClaudeLogin(main, mainProfile, teamProfile, { account: "acct-personal", organization: "org-personal" });
    await writeClaudeLogin(teamFolder, path.join(teamFolder, ".claude.json"), teamProfile, { account: "acct-team", organization: "org-team" });
    const teamKey = `claude@${accountIdForPath(teamFolder)}`;
    // What an earlier version remembered: both folders the team's person, the main login first.
    let saved: unknown = {
      shown: [], ignored: [], lastScanAt: 1, standardMain: true,
      identities: { claude: { key: "me@example.com|org-team", person: "me@example.com (Example Team)" }, [teamKey]: { key: "me@example.com|org-team", person: "me@example.com (Example Team)" } },
    };
    const changes: AccountIdentityChange[] = [];
    const service = new AccountService({
      home: () => root,
      environment: () => ({}),
      settings: () => [{ provider: "claude", path: teamFolder, label: "Team" }],
      loadState: () => saved,
      saveState: (state) => { saved = state; },
      now: () => 10_000,
      identityChanged: (change) => changes.push(change),
    });

    await service.scan();
    assert.deepEqual(service.accounts.filter((account) => account.provider === "claude").map((account) => account.unitKey), ["claude", teamKey]);
    assert.deepEqual(service.duplicates, []);
    assert.equal(changes.length, 0);
    assert.deepEqual((saved as AccountState).identities?.claude, { key: "|org-personal", person: "another account" });
    assert.doesNotMatch(JSON.stringify(saved), /token-value|refresh-value/);

    // The profile catches up at the next sign-in: still the same login, nothing announced.
    await writeClaudeLogin(main, mainProfile, { email: "me@example.com", account: "acct-personal", organization: "org-personal", name: "Personal" }, { account: "acct-personal", organization: "org-personal" });
    await service.reload();
    assert.equal(changes.length, 0);
    assert.equal((saved as AccountState).identities?.claude?.key, "me@example.com|org-personal");
    assert.equal((saved as AccountState).identities?.claude?.since, undefined);
    assert.deepEqual(service.duplicates, []);
    service.dispose();
  } finally {
    await rm(root, { recursive: true, force: true });
  }
});
