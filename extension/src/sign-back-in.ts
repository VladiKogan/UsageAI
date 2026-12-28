import type { AccountIdentityChange } from "./account-service";
import {
  commandWithEnvironment,
  configDirectoryVariable,
  isAccountProviderId,
  loginArguments,
  loginCommand,
  loginEmail,
  mainSignInCommand,
  type AccountEntry,
  type AccountProviderId,
} from "./accounts";
import type { LoginLaunch } from "./add-account";
import type { ProviderState } from "./model";
import type { UsageProviderId } from "./status-bar-picker";

export const signBackInAction = "Sign Back In…";
export const keepAction = "Keep";

/** The editor surfaces the switch notice uses, so the flow itself needs no VS Code host. */
export interface SignBackInUi {
  /** A warning notification with buttons; the chosen one, or nothing when dismissed. */
  warn(message: string, ...actions: string[]): PromiseLike<string | undefined>;
  info(message: string): void;
  copy(text: string): PromiseLike<void>;
  /**
   * Starts the CLI in an editor terminal. A `null` value removes that variable from the
   * environment the terminal would otherwise inherit from the editor.
   */
  runLogin(options: {
    readonly name: string;
    readonly environment: Readonly<Record<string, string | null>>;
    readonly executable: string;
    readonly args: readonly string[];
    /** Called once the terminal has closed. */
    readonly onClosed?: () => void;
  }): void;
}

export interface DashboardSignInDependencies {
  readonly ui: Pick<SignBackInUi, "info" | "copy" | "runLogin">;
  /** The provider's official CLI and the arguments that sign in, or nothing when it is not installed. */
  readonly findSignIn: (provider: UsageProviderId) => Promise<LoginLaunch | undefined>;
  /** The Claude or Codex account a card shows, or nothing for one that is gone. */
  readonly account: (unitKey: string) => AccountEntry | undefined;
  /** Whether an extra account's folder is still there. */
  readonly folderExists: (folder: string) => Promise<boolean>;
  /** Why UsageAI could not read what a sign-in here saves, and what works instead; else nothing. */
  readonly unreadableLogin?: (provider: UsageProviderId) => Promise<string | undefined>;
  /** False where no terminal may open on this computer: a remote window, or an untrusted folder. */
  readonly canRunLoginInTerminal?: () => boolean;
  /** Reads the provider again once the terminal has closed. */
  readonly refresh: () => void;
}

/**
 * The dashboard's Sign in: runs the provider's own login in a terminal, for Claude Code and Codex in
 * that card's folder, and refreshes once it closes. Without a terminal on this computer, without the
 * CLI, or for an account that is gone, the command is copied instead. No login is started that
 * UsageAI could not read afterwards, nor for a folder that was moved or deleted, which the CLI
 * would create again beside the one it moved to.
 */
export async function signInFromDashboard(dependencies: DashboardSignInDependencies, state: ProviderState): Promise<void> {
  const { ui } = dependencies;
  const [provider = "", accountId] = state.id.split("@");
  const account = dependencies.account(state.id);
  const unreadable = await dependencies.unreadableLogin?.(provider as UsageProviderId);
  if (unreadable) {
    ui.info(unreadable);
    return;
  }
  if (accountId !== undefined && account && !await dependencies.folderExists(account.path)) {
    ui.info(`The folder of this login is gone: ${account.path}. If it moved, add it again from its new place with UsageAI: Add Account….`);
    return;
  }
  const launch = (dependencies.canRunLoginInTerminal?.() ?? true) && (accountId === undefined || account)
    ? await dependencies.findSignIn(provider as UsageProviderId)
    : undefined;
  if (!launch) {
    await ui.copy(state.signInCommand);
    ui.info(`Run this in a terminal on this computer (copied): ${state.signInCommand}`);
    return;
  }
  const email = provider === "claude" ? loginEmail(account?.identity.email) : undefined;
  ui.runLogin({
    name: `UsageAI: ${state.displayName} sign-in`,
    // Only an extra account names its folder; the main login drops an inherited one. `gh` refuses to
    // sign in while a token variable is set, and UsageAI asks it for its saved login without them.
    environment: isAccountProviderId(provider)
      ? { [configDirectoryVariable(provider)]: accountId === undefined || !account ? null : account.path }
      : provider === "copilot" ? { GH_TOKEN: null, GITHUB_TOKEN: null } : {},
    executable: launch.executable,
    args: [...launch.args, ...(email ? ["--email", email] : [])],
    onClosed: dependencies.refresh,
  });
}

export interface SignBackInDependencies {
  readonly ui: SignBackInUi;
  /** The provider's card name, "Claude Code" or "Codex", from its usage client. */
  readonly providerName: (provider: AccountProviderId) => string;
  /** The provider's official CLI, found the way the provider clients find it. */
  readonly findLogin: (provider: AccountProviderId) => Promise<LoginLaunch | undefined>;
  /** False when UsageAI runs on this computer in a remote window, where a terminal opens on the remote host. */
  readonly canRunLoginInTerminal?: () => boolean;
  /** The editor's environment, which decides whether the main login's command clears a variable. */
  readonly environment?: () => NodeJS.ProcessEnv;
  /** Reads who is signed in again once the terminal has closed. */
  readonly refresh?: () => void;
}

export type SignBackInResult = "signIn" | "kept" | "dismissed" | "signedBack";

/**
 * The notice for a login folder now signed in to someone else: "Sign Back In…" starts that folder's
 * own sign-in, "Keep" (or dismissing it) leaves the folder as it is. Once it is signed back in,
 * a message that closes by itself says so, with nothing to answer.
 */
export async function offerSignBackIn(
  dependencies: SignBackInDependencies,
  change: AccountIdentityChange,
): Promise<SignBackInResult> {
  if (change.signedBack) {
    dependencies.ui.info(change.message);
    return "signedBack";
  }
  const choice = await dependencies.ui.warn(change.message, signBackInAction, keepAction);
  if (choice === signBackInAction) {
    await signBackIn(dependencies, change);
    return "signIn";
  }
  return choice === keepAction ? "kept" : "dismissed";
}

/**
 * Runs the folder's own sign-in in a terminal: `claude auth login --claudeai`, with the previous
 * person's email for the login page to fill in, or `codex login`. The main login's terminal drops an inherited
 * `CLAUDE_CONFIG_DIR` / `CODEX_HOME`; another account's gets its folder. Without a terminal on
 * this computer, or without the CLI, the command is copied instead.
 */
export async function signBackIn(dependencies: SignBackInDependencies, change: AccountIdentityChange): Promise<void> {
  const { ui } = dependencies;
  const { account } = change;
  const variable = configDirectoryVariable(account.provider);
  const isMain = account.source === "default";
  const who = change.previous ?? "the account it had before";
  const hint = `Sign in to ${who} in the browser.`;
  const email = account.provider === "claude" ? loginEmail(change.previous) : undefined;
  const launch = (dependencies.canRunLoginInTerminal?.() ?? true) ? await dependencies.findLogin(account.provider) : undefined;
  if (launch) {
    ui.runLogin({
      name: `UsageAI: ${dependencies.providerName(account.provider)} sign-in`,
      environment: { [variable]: isMain ? null : account.path },
      executable: launch.executable,
      args: [...launch.args, ...loginArguments(account.provider), ...(email ? ["--email", email] : [])],
      ...(dependencies.refresh ? { onClosed: dependencies.refresh } : {}),
    });
    ui.info(hint);
    return;
  }
  const line = isMain
    ? mainSignInCommand(account.provider, dependencies.environment?.() ?? process.env)
    : commandWithEnvironment(variable, account.path, loginCommand(account.provider));
  await ui.copy(line);
  ui.info(`Run this in a terminal on this computer (copied): ${line} — ${hint}`);
}
