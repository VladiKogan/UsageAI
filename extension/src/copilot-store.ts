import { getObject, getString, isObject } from "./providers/json";
import { collectProcessOutput, findExecutable, findWindowsPowerShell, spawnSecure } from "./security";

/** The service name the Copilot CLI saves its logins under in the system credential store. */
const service = "copilot-cli";
const maxAccounts = 8;

export interface SavedCopilotLogin {
  /** `<host URL>:<login>`, the name the CLI saves the token under. */
  readonly account: string;
  readonly token: string;
}

/**
 * The accounts the Copilot CLI's own `config.json` names, the one last signed in first. Only these
 * are ever looked up, by their exact name, so nothing else in the credential store is read or listed.
 */
export function copilotStoreAccounts(config: unknown): string[] {
  const users = isObject(config) && Array.isArray(config.loggedInUsers) ? config.loggedInUsers as unknown[] : [];
  const accounts = new Set<string>();
  for (const user of [getObject(config, "lastLoggedInUser"), ...users]) {
    const host = getString(user, "host");
    const login = getString(user, "login");
    if (host && login && /^https:\/\/[A-Za-z0-9.-]{1,253}$/.test(host) && /^[A-Za-z0-9_.-]{1,100}$/.test(login)) {
      accounts.add(`${host}:${login}`);
    }
  }
  return [...accounts].slice(0, maxAccounts);
}

/**
 * Whether a login `copilot login` saves here can be read back: always on Windows, on Linux with
 * libsecret's `secret-tool`. Never on macOS, where the Keychain would ask the user to let a general
 * tool see the entry, which then opens it to every program that runs that tool.
 */
export async function canReadCopilotStore(platform: NodeJS.Platform = process.platform): Promise<boolean> {
  return platform === "win32" || (platform === "linux" && await findExecutable(["secret-tool"]) !== undefined);
}

/** The saved tokens of `accounts`; one that is missing, locked or unreadable is left out. */
export async function readCopilotStore(accounts: readonly string[]): Promise<SavedCopilotLogin[]> {
  if (accounts.length === 0) {
    return [];
  }
  try {
    return process.platform === "win32"
      ? await readWindowsCredentials(accounts)
      : process.platform === "linux" ? await readLibsecret(accounts) : [];
  } catch {
    // An optional source: a policy may block PowerShell, or no keyring may be running.
    return [];
  }
}

/**
 * Reads each credential named on stdin and writes its bytes as one Base64 line, empty when there is
 * none. Written to the console stream directly, which a PowerShell transcript does not record.
 */
const windowsCredentialScript = `$ErrorActionPreference = 'Stop'
Add-Type -Namespace UsageAI -Name Store -MemberDefinition '[DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "CredReadW")] public static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential); [DllImport("advapi32.dll")] public static extern void CredFree(IntPtr credential);'
while ($target = [Console]::In.ReadLine()) {
  $entry = [IntPtr]::Zero
  $secret = ''
  if ([UsageAI.Store]::CredRead($target, 1, 0, [ref]$entry)) {
    $at = 16 + 2 * [IntPtr]::Size
    $size = [Runtime.InteropServices.Marshal]::ReadInt32($entry, $at)
    if ($size -gt 0 -and $size -le 5120) {
      $bytes = New-Object byte[] $size
      [Runtime.InteropServices.Marshal]::Copy([Runtime.InteropServices.Marshal]::ReadIntPtr($entry, $at + [IntPtr]::Size), $bytes, 0, $size)
      $secret = [Convert]::ToBase64String($bytes)
    }
    [UsageAI.Store]::CredFree($entry)
  }
  [Console]::Out.WriteLine($secret)
}`;

async function readWindowsCredentials(accounts: readonly string[]): Promise<SavedCopilotLogin[]> {
  const child = spawnSecure(await findWindowsPowerShell(), ["-NoProfile", "-NonInteractive", "-Command", windowsCredentialScript]);
  child.stdin.on("error", () => undefined);
  child.stdin.end(accounts.map((account) => `${service}/${account}\n`).join(""));
  const result = await collectProcessOutput(child, 10_000, 65_536);
  return result.exitCode === 0 ? parseCredentialLines(accounts, result.stdout) : [];
}

/** One Base64 line per account, in order. The CLI saves UTF-8; other tools save UTF-16. */
export function parseCredentialLines(accounts: readonly string[], output: string): SavedCopilotLogin[] {
  const lines = output.split(/\r?\n/);
  return accounts.flatMap((account, index) => {
    const bytes = Buffer.from(lines[index] ?? "", "base64");
    const token = bytes.toString(bytes.includes(0) ? "utf16le" : "utf8").trim();
    return token ? [{ account, token }] : [];
  });
}

async function readLibsecret(accounts: readonly string[]): Promise<SavedCopilotLogin[]> {
  const secretTool = await findExecutable(["secret-tool"]);
  if (!secretTool) {
    return [];
  }
  const saved: SavedCopilotLogin[] = [];
  for (const account of accounts) {
    const child = spawnSecure(secretTool, ["lookup", "service", service, "account", account], ["DBUS_SESSION_BUS_ADDRESS", "XDG_RUNTIME_DIR"]);
    const result = await collectProcessOutput(child, 5_000, 16_384);
    const token = result.exitCode === 0 ? result.stdout.trim() : "";
    if (token) {
      saved.push({ account, token });
    }
  }
  return saved;
}
