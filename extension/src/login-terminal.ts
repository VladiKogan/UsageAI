import * as path from "node:path";
import type { LoginLaunch } from "./add-account";

export interface LoginShell {
  readonly shellPath: string;
  /** One string on Windows, which VS Code passes to the program as it is. */
  readonly shellArgs: string | string[];
}

/**
 * The login wrapped in the system's own shell, so its terminal closes after a successful sign-in and
 * waits for a key after a failed one: VS Code closes a terminal with its program, taking the CLI's
 * error with it. Every part stays one argument whatever it holds; a part cmd could not quote runs
 * unwrapped. Mirrors the desktop `LoginTerminal.InTerminal`.
 */
export function loginShell(
  launch: LoginLaunch,
  platform: NodeJS.Platform = process.platform,
  systemRoot: string | undefined = process.env.SystemRoot,
): LoginShell {
  const parts = [launch.executable, ...launch.args];
  if (platform !== "win32") {
    return {
      shellPath: "/bin/sh",
      shellArgs: ["-c", '"$@" || { printf "\\nThe sign-in did not finish. Press Enter to close this terminal."; read -r _; }', "sh", ...parts],
    };
  }
  // Inside quotes only % and " still mean something to cmd.
  if (!systemRoot || !path.win32.isAbsolute(systemRoot) || parts.some((part) => /["%\u0000-\u001f\u007f]/.test(part))) {
    return { shellPath: launch.executable, shellArgs: [...launch.args] };
  }
  // /d skips AutoRun, /v:off keeps ! literal, and /s strips exactly the outer pair of quotes.
  return {
    shellPath: path.win32.join(systemRoot, "System32", "cmd.exe"),
    shellArgs: `/d /v:off /s /c "${parts.map((part) => `"${part}"`).join(" ")} || pause"`,
  };
}
