import type { AccountIdentityChange } from "./account-service";
import {
  commandWithEnvironment,
  configDirectoryVariable,
  mainSignInCommand,
  type AccountProviderId,
} from "./accounts";
import type { LoginLaunch } from "./add-account";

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
  }): void;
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
}

export type SignBackInResult = "signIn" | "kept" | "dismissed";

/**
 * The notice for a login folder now signed in to someone else: "Sign Back In…" starts that folder's
 * own sign-in, "Keep" (or dismissing it) leaves the folder as it is.
 */
export async function offerSignBackIn(
  dependencies: SignBackInDependencies,
  change: AccountIdentityChange,
): Promise<SignBackInResult> {
  const choice = await dependencies.ui.warn(change.message, signBackInAction, keepAction);
  if (choice === signBackInAction) {
    await signBackIn(dependencies, change);
    return "signIn";
  }
  return choice === keepAction ? "kept" : "dismissed";
}

/**
 * Opens the folder's own CLI in a terminal: Claude Code interactively, where `/login` switches the
 * person, and `codex login` for Codex. The main login's terminal drops an inherited
 * `CLAUDE_CONFIG_DIR` / `CODEX_HOME`; another account's gets its folder. Without a terminal on
 * this computer, or without the CLI, the command is copied instead.
 */
export async function signBackIn(dependencies: SignBackInDependencies, change: AccountIdentityChange): Promise<void> {
  const { ui } = dependencies;
  const { account } = change;
  const variable = configDirectoryVariable(account.provider);
  const isMain = account.source === "default";
  const who = change.previous ?? "the account it had before";
  const hint = account.provider === "claude"
    ? `In the terminal, type /login and sign in to ${who}.`
    : `Sign in to ${who} in the browser.`;
  const launch = (dependencies.canRunLoginInTerminal?.() ?? true) ? await dependencies.findLogin(account.provider) : undefined;
  if (launch) {
    ui.runLogin({
      name: `UsageAI: ${dependencies.providerName(account.provider)} sign-in`,
      environment: { [variable]: isMain ? null : account.path },
      executable: launch.executable,
      args: [...launch.args, ...(account.provider === "codex" ? ["login"] : [])],
    });
    ui.info(hint);
    return;
  }
  const command = account.provider === "codex" ? "codex login" : "claude";
  const line = isMain
    ? mainSignInCommand(account.provider, dependencies.environment?.() ?? process.env)
    : commandWithEnvironment(variable, account.path, command);
  await ui.copy(line);
  ui.info(`Run this in a terminal on this computer (copied): ${line} — ${hint}`);
}
