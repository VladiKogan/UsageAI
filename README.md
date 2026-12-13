<p align="center">
  <img src="Resources/logo.png" alt="UsageAI Logo" width="128" />
</p>

<h1 align="center">UsageAI</h1>

<p align="center">
  <b>Every AI coding limit you're burning through — on every account you have — in your tray or editor.</b><br />
  Windows tray app · VS Code and Antigravity extension<br />
  Codex · Claude Code · GitHub Copilot · Google Gemini<br />
  Several Claude Code and Codex accounts, side by side
</p>

<p align="center">
  <a href="https://github.com/VladiKogan/UsageAI/releases/latest"><img src="https://img.shields.io/github/v/release/VladiKogan/UsageAI?style=flat-square&color=2ea043" alt="Latest release" /></a>
  <a href="https://github.com/VladiKogan/UsageAI/releases"><img src="https://img.shields.io/github/downloads/VladiKogan/UsageAI/total?style=flat-square&color=0aa5c9" alt="Downloads" /></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078d4?style=flat-square" alt="Windows 10 and 11" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue?style=flat-square" alt="MIT license" /></a>
</p>

<p align="center">
  <a href="#-get-it"><b>Download</b></a> ·
  <a href="#-all-your-accounts-side-by-side">Multiple accounts</a> ·
  <a href="#vs-code-and-antigravity-extension">Editor extension</a> ·
  <a href="#-what-youll-see">What you'll see</a> ·
  <a href="#-your-credentials-stay-yours">Privacy</a> ·
  <a href="#-troubleshooting">Troubleshooting</a>
</p>

---

You're mid-refactor and the model stops. Weekly limit. Nobody told you it was close.

**UsageAI** is a tiny Windows tray app that keeps every AI coding limit you have in one glance — how much you've used, how fast you're burning it, and exactly when it resets. No dashboards to open, no logins to repeat, no surprises at 2 a.m.

**And not just one account per tool.** A personal Claude Pro next to a work Team plan, two ChatGPT
logins for Codex — each gets its own card, its own alerts and its own history, so you can see which
one still has room before you switch. [More below.](#-all-your-accounts-side-by-side)

<p align="center">
  <img src="usageai-preview.png?v=0.22.1" alt="UsageAI 0.22.1 compact tray popup" width="420" />
</p>

## ⚡ Get it

Current release: **UsageAI for Windows 0.22.1** and **UsageAI editor extension 0.1.28**.
You can also browse the complete **[Releases page](https://github.com/VladiKogan/UsageAI/releases)**.

**One line in PowerShell** installs the latest release, or updates to it:

```powershell
irm https://raw.githubusercontent.com/VladiKogan/UsageAI/main/scripts/install.ps1 | iex
```

It downloads the Setup.exe below, checks it against its published SHA-256 and the UsageAI release
key's signature, installs it silently (Windows asks for administrator approval) and starts UsageAI.
[Read the script](scripts/install.ps1) first if you like.

| | |
| --- | --- |
| 🚀 **[UsageAI-0.22.1-Setup.exe](https://github.com/VladiKogan/UsageAI/releases/download/v0.22.1/UsageAI-0.22.1-Setup.exe)** ([SHA-256](https://github.com/VladiKogan/UsageAI/releases/download/v0.22.1/UsageAI-0.22.1-Setup.exe.sha256)) | The easy one. Start Menu shortcut, clean uninstall, and it installs the .NET 10 Desktop Runtime for you if you don't have it. |
| 🎒 **[UsageAI-0.22.1-portable.exe](https://github.com/VladiKogan/UsageAI/releases/download/v0.22.1/UsageAI-0.22.1-portable.exe)** ([SHA-256](https://github.com/VladiKogan/UsageAI/releases/download/v0.22.1/UsageAI-0.22.1-portable.exe.sha256)) | One file. No install. Drop it anywhere and double-click — it uses the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) if you already have it. |
| 🧩 **[usageai-0.1.28.vsix](https://open-vsx.org/api/vladikogan/usageai/0.1.28/file/vladikogan.usageai-0.1.28.vsix)** | The VS Code and Antigravity extension. Install it from the editor's **Extensions: Install from VSIX...** command. |

Windows 10 or 11 (x64), plus at least one AI tool you're already signed in to. That's the whole setup — UsageAI reuses the login you already have, so there's nothing new to create, paste, or remember.

### VS Code and Antigravity extension

The pure TypeScript editor extension lives in [`extension/`](extension/README.md). It adds a UsageAI
Activity Bar view that can stay pinned in the Primary or Secondary Sidebar, plus an always-available
Status Bar summary. The Status Bar shows session and weekly percentages side by side; hover it for
segmented meters, the last-updated time, and quick Open/Refresh actions. One VSIX targets both VS Code
and Antigravity. It shows several accounts too, each with its own card and, if you like, its own
Status Bar reading.

## 👥 All your accounts, side by side

Most people who hit limits have more than one plan: a personal Claude Pro and a work Team seat, a
second ChatGPT login for Codex, a client's subscription. UsageAI shows **every Claude Code and Codex
login you have at the same time**, each as its own card in the popup and its own rows in the
dashboard, so the question "which account still has room?" is one glance instead of three logins.

**It finds them for you.** Claude Code and Codex keep each login in a folder of its own — the one
`CLAUDE_CONFIG_DIR` / `CODEX_HOME` points your CLI at. UsageAI looks in your user folder for folders
whose name starts with `.claude` or `.codex` (such as `.claude-work` or `.codex2`) at startup and
once a day, and **asks before showing or reading each one**: a folder that merely appeared is never
read until you say **Show** (you can turn the question off in Settings → Accounts).

**Adding one takes a click.** **Add account…** in Settings either signs you in to another account
with the official `claude auth login` or `codex login`, into a new folder such as
`%USERPROFILE%\.claude-work`, or adds a login folder you already have anywhere on the disk. UsageAI
never sees your password and never changes which account your CLI uses.

**Every account is a first-class citizen:**

- **Its own card**, titled "Claude Code · work" while a provider shows more than one account, that
  you can drag anywhere — next to another provider if you like (keyboard: Alt + an arrow key).
- **Its own alerts**, switched on or off per account, and its own burn-rate forecast and history.
- **Its own refresh.** An expired login goes stale on its own card; the others keep updating.
- **The tray can follow it.** Pick any account under **Tray icon shows**, or let the tray follow
  your main logins automatically.
- **Its own terminal command.** **Terminal command…** writes a small command such as
  `claude-work` that starts the CLI with that account's folder, so you never type the variable
  again. Commands you wrote yourself — a `.cmd`, `.bat` or `.ps1` on your PATH that sets
  `CLAUDE_CONFIG_DIR` / `CODEX_HOME` — are recognised and listed on their account, and never
  changed.

**It keeps them straight when logins move around:**

- **No account is shown twice.** Two folders signed in to the same person and organisation are
  one account; the repeat is hidden and not polled.
- **The folder that switched is the one hidden.** Sign a folder in to someone another card already
  shows, and that folder steps aside — the account that kept its person keeps its card.
- **A switch is announced.** A tray notification and a banner name the folder, who it is signed
  in to now and who it was, with **Sign back in…** (that folder's own sign-in) or **Keep**.
- **History follows the person, not the folder.** Signing a folder in to someone else sets the
  previous person's history and alerts aside, and brings them back if you sign back in.
- **Your main login is always the standard folder**, `%USERPROFILE%\.claude` or `.codex`, however
  UsageAI was started. Started from a terminal that has `CLAUDE_CONFIG_DIR` or `CODEX_HOME` set,
  the folder it names shows up as one more account instead of taking over the main one.

**Settings → Accounts** shows, hides, renames, reorders, re-authenticates and removes accounts, and
turns their alerts on or off. Removing an account leaves your login folders alone; only a folder
UsageAI created for a sign-in can be deleted with it, and it asks first.

## 👀 What you'll see

**A tray icon that actually tells you something.** The UsageAI logo, its tank filling as you burn through your limit. It stays the logo's calm cyan while you're fine, turns amber at your warning threshold (72% by default) and red at the critical one (90%), and becomes a red ring with `!` when no provider can be reached.

**Or every provider at once.** Set the tray icon provider to **All connected** and the tank fills to the busiest limit it lists, turning amber and red at the same thresholds. Point at it for one line per provider, the same limits the popup shows:

```text
UsageAI
Codex 10% | 22%
Claude 5% | 40%
Copilot 33%
Gemini 60% | 30%
```

**Every window each provider reports — not just one number.** Codex 5-hour, weekly, model-specific limits such as Spark, credits and reset credits. Claude 5-hour, weekly, each model's own weekly limit (Opus, Sonnet), extra usage and saved limit resets. Copilot AI credits or premium requests, chat and completions. Gemini model groups (Gemini Models, Claude and GPT models) or Cloud Code API quotas.

**"At this pace, out by 15:20."** A burn-rate forecast for every limit, so you find out you're running hot *before* the wall, not after it.

**A heads-up before it matters.** Tray notifications when a limit crosses the threshold you picked — and again when it resets and you're free to go.

**Reset countdowns, plan and account** for each provider, so you always know what you're on and how long until it refills.

**Every account, not just the first.** A second Claude Code or Codex login is a card of its own, with its own limits, alerts and forecast. See [All your accounts, side by side](#-all-your-accounts-side-by-side).

**The providers look like themselves.** Codex, Claude, GitHub Copilot, and Gemini carry their recognizable brand marks in the popup and dashboard, and monochrome versions colored by the theme in the editor Status Bar.

**One glance or the full picture.** Left-click for a compact popup of ring gauges, two providers to a row; open the dashboard for one table of every limit from Codex, Claude Code, GitHub Copilot, and Google Gemini, in columns that line up — usage, what is used or left, when it resets, and where the current pace lands.

<p align="center">
  <img src="usageai-dashboard-preview.png?v=0.22.1" alt="UsageAI 0.22.1 dashboard" width="750" />
</p>

**It never goes blank.** If a refresh fails, UsageAI keeps the last good reading and marks it **stale**, with the provider's own error message attached. The dashboard says when that good reading was captured and when the next automatic retry is due, with a **Retry** link for that provider alone; the popup dims its rings and explains on hover. Each failed provider wakes independently after its backoff, instead of waiting for the regular polling interval or hammering a rate-limited API.

**It looks like it belongs on your desktop.** Windows 11 rounded corners, context menus and slim scrollbars, native dark title bars, light/dark/follow-Windows themes, your Windows accent color, Windows High Contrast, and window size and position remembered between runs. Gauges ease to new readings, and stay still when Windows' animation effects are off.

## 🖱️ Living in the tray

| Do this | Get this |
| --- | --- |
| Left-click the tray icon | Compact view of every connected provider |
| Point at the tray icon | Usage of the tray provider, or of every provider with **All connected** |
| **Win+Alt+U** | Same thing, from anywhere |
| Right-click ▸ **Open dashboard** | Full dashboard, all providers and metrics |
| Drag a popup tile, or a dashboard provider by its heading row | Put any provider or account where you want it (keyboard: Alt + an arrow key) |
| Right-click ▸ **Tray icon shows** | Pick what the tray icon follows: Automatic, All connected, or one provider or account |
| Right-click ▸ **Show quota as** | Switch every meter between quota used and quota remaining |
| Right-click ▸ **Pause notifications** | Mute usage alerts until you choose **Resume notifications** |
| Right-click ▸ **Settings…** | Preferences |
| Launch UsageAI again | Brings the running window forward |
| `Esc` | Back to the tray |
| `Enter` on a popup provider | Opens the dashboard |
| `Tab` / `Enter` in the dashboard | Walks its links and buttons: open a provider's usage page, copy a sign-in command, or retry one provider |

The dashboard is a normal Windows window: move it, resize it, maximize it, or close it back to the tray. It grows to fit the table, scrolls only when the table is taller than the window, and drops the forecast column on narrow windows rather than squeezing every cell.

## 🔌 Works with what you already use

| Provider | You need |
| --- | --- |
| **Codex** | Codex signed in through the Codex CLI (`codex login`) or OpenAI's Codex editor extension |
| **Claude Code** | Claude Code signed in through the CLI (`claude`) or Anthropic's Claude Code editor extension, or a Claude web session key you supply yourself |
| **GitHub Copilot** | Signed in through a Copilot IDE extension or Copilot CLI |
| **Google Gemini** | Signed in through Google's Antigravity VS Code extension, `agy` (recommended), the `gemini` CLI, or Antigravity IDE |

One is enough to get going. Connect the rest whenever you like — each provider appears as soon as it connects.
Claude Code and Codex can each show [several accounts](#-all-your-accounts-side-by-side) at once.

Codex and Claude Code don't need a separate CLI install: if only their editor extension is installed in VS Code, VS Code Insiders, VSCodium, Cursor, Windsurf, or Antigravity, UsageAI uses the CLI that extension ships.

## 🔒 Your credentials stay yours

UsageAI reads the login your tools already made, and nothing else:

- 🚫 **Never scans your browser storage** — no cookie extraction, ever.
- 🚫 **Never prints your credentials.** UsageAI never submits Claude's shared refresh token or rewrites
  `.credentials.json`. When Claude's short-lived access token expires—or the first usage request
  indicates that a seemingly current login is stale—UsageAI briefly runs the official
  `claude auth status --json` command and, while the stored token is still expired,
  `claude mcp list`, which makes Claude Code refresh its own login, after which UsageAI
  rereads the access token and retries usage once. Explicit environment-token overrides remain
  authoritative and are never replaced through this fallback.
- 🔑 **Codex's login is only read.** UsageAI reads usage straight from ChatGPT with the access token
  your Codex sign-in already holds, the same request the Codex CLI makes, and sends it nowhere else.
  When that token has expired, or the request does not succeed, UsageAI asks the official
  `codex app-server` instead (read-only sandbox, no approvals), which renews the login itself. UsageAI
  never refreshes or rewrites `auth.json`.
- 👥 **Extra accounts are read the same way.** Each one is read only from its own folder, and its
  token goes only where the main login's goes. **Sign in to another account** just starts the
  official CLI login with that folder set; UsageAI never sees your password and never switches
  which account your CLI uses.
- 🏠 **No telemetry or tracking.** Network access is limited to provider usage requests,
  one automatic GitHub release check per day while UsageAI is running, checks you start manually,
  and — unless you turn off "Show provider incidents" — the providers' public status pages
  (`status.claude.com`, `www.githubstatus.com`, `status.openai.com`) at most every five minutes,
  with no credential attached.
- 🗑️ **Your history is yours to delete** — one button in Settings.

For Gemini, UsageAI first reuses a running Antigravity language server, then the `agy --hub` server
Google's Antigravity editor extension runs while an editor with it is open. That uses the editor's
own sign-in, so no second `agy` login is needed even where the two don't share one, such as a Linux
host over Remote-SSH. If neither is available, it starts one long-lived `agy --hub` server of its own
on a loopback port and reads quota from it for the rest of the session, so refreshes launch no child
process of their own. This includes the backend automatically installed by Google's official
Antigravity VS Code extension, whose unified sign-in keeps working after VS Code closes. Should that CLI build predate `--hub`, UsageAI falls back to a
short read-only `agy -p /usage` run with closed stdin, bounded output, and a fifteen-second deadline.
UsageAI never reads or writes Antigravity's credential store; the official CLI remains the sole owner
of that login. A failed `agy` cold start is skipped while a healthy Gemini CLI fallback remains
available. If both paths are stale, the next refresh retries `agy` immediately and keeps the last
successful snapshot visible meanwhile.

Preferences, usage history and the cached last reading live in `%LOCALAPPDATA%\UsageAI` (set `USAGEAI_DATA_DIR` to move them for a portable install). History is just timestamps, provider ids, metric names and percentages.

<details>
<summary><b>Using a Claude web session key (optional)</b></summary>

UsageAI tries Claude authentication in this order:

1. An explicitly supplied Claude web session key from `USAGEAI_CLAUDE_SESSION_KEY` (the compatible `CLAUDE_AI_SESSION_KEY` and `CLAUDE_WEB_SESSION_KEY` names also work).
2. Claude Code's saved OAuth login from its normal credential store.

UsageAI deliberately does not extract cookies from browsers. A Claude session cookie is more privileged than a usage-only token: supply it only to the UsageAI process, keep it out of source control and scripts, and rotate it immediately if it's exposed.

For a process-scoped PowerShell session:

```powershell
$env:USAGEAI_CLAUDE_SESSION_KEY = '<your sessionKey value>'
dotnet run --project .\UsageAI.csproj
Remove-Item Env:USAGEAI_CLAUDE_SESSION_KEY
```

The key is kept in memory, is never forwarded to provider CLI child processes, and is never written to disk by UsageAI. If it's missing, invalid or no longer accepted, UsageAI quietly falls back to Claude Code OAuth.

</details>

## ⚙️ Make it yours

**Settings…** in the tray menu opens a window with one page per subject. Every change applies as
you make it — there is no Save button — and **Ctrl+Tab** moves between the pages. The search box
above the page list (**Ctrl+F**) finds any setting by name, or by a word such as "dark", "login"
or "startup", and takes you straight to it:

- **General** — how often it refreshes and whether to ease off while no window is open, whether
  UsageAI starts with Windows, the global hotkey, and whether history is recorded and the
  burn-rate forecast shown (with a button to delete the history, which asks first)
- **Alerts** — alert thresholds, whether resets get announced, and provider incidents
- **Appearance** — theme; whether meters, headlines, the tray icon, and alert wording show quota
  **used** (the default) or **remaining** — colors and alert thresholds always follow usage;
  where the warning and critical colors kick in; which metrics the full dashboard shows (all
  reported metrics, metered limits only, or the most important Session, Rolling, and Monthly
  limit); and which provider drives the tray icon (or let it follow whichever is running
  hottest, or list **All connected** in its tooltip)
- **Providers** — which providers appear and in what order, and which model group the popup
  shows for a provider that reports several, such as Gemini
- **Accounts** — every Claude Code and Codex login: add, rescan, show or hide, rename, reorder,
  re-authenticate, per-account alerts and terminal commands (see
  [All your accounts, side by side](#-all-your-accounts-side-by-side))
- **About** — the installed desktop-app version, with **What's new** and **Check for updates**,
  and links to **star UsageAI on GitHub** or **report a problem** (a new issue that starts with
  your UsageAI and Windows versions)

After a real upgrade, UsageAI queues bundled release notes and shows them on the first time you open
the popup, dashboard, or Settings. A clean first install stays quiet. Windows High Contrast always
overrides the selected app theme, and the desktop windows rescale when moved between monitors.

UsageAI checks GitHub for a newer release once per day while it is running. You can also open
**Settings…** and use **About** → **Check for updates** at any time. The result says whether your
installed version is current, a newer version is available, or the check could not be completed.
When an update exists, UsageAI asks before downloading or installing anything; choosing **Later** leaves
the current version untouched.
Installed builds can download the matching Setup.exe, verify its published SHA-256, and ask Windows
to install it. A small panel in the tray corner shows the download filling, Windows closes the
running tray process, replaces the executable, and reopens the updated build, which finishes the bar
and confirms the new version with a link to What's New. The whole install takes a few seconds; if it
fails, the panel says so and links to the release page. The first upgrade from a version released
before restart support may still require you to open UsageAI once from the Start menu; later updates
restart it automatically.

## 🩹 Troubleshooting

<details>
<summary><b>Something's not showing up</b></summary>

- **"Codex CLI was not found"** — install the Codex CLI so `codex.cmd` is on your `PATH`, set `CODEX_PATH` to its full path, or install OpenAI's Codex extension in a supported editor; UsageAI then uses the CLI it ships. (UsageAI intentionally uses `codex.cmd` rather than `codex.ps1`, so it works with the default Windows PowerShell execution policy.)
- **"Codex is not signed in"** — run `codex login` in a terminal or sign in through the Codex extension, then hit **Refresh**.
- **"Claude Code is not signed in"** — run `claude` or sign in through the Claude Code extension, or use the session-key method above, then hit **Refresh**.
- **"Google Gemini usage is unavailable"** — UsageAI tried Antigravity (the IDE or the editor extension's backend), the `agy` CLI, and the Gemini CLI, and the message says which of them returned nothing. Run `agy` to check that it is signed in, then hit **Refresh**.
- **"Copilot is not signed in"** — sign in through a Copilot IDE extension or Copilot CLI, then hit **Refresh**.
- **A provider says "stale"** — its latest check failed, so you're looking at its previous good reading. The dashboard shows when that reading succeeded, the provider's error, and when UsageAI will retry automatically. The retry runs independently as soon as its backoff or provider-supplied wait time expires; **Retry** beside it, or **Refresh** for every provider, checks immediately.
- **An account is missing, or says "Duplicate of …"** — two login folders hold the same person and organisation, so only one is shown. Open **Settings…** ▸ **Accounts** to see which folder repeats which; sign the folder that switched back in to its own account (**Re-authenticate**) and it shows again on its own, without a rescan. A folder UsageAI has not found yet appears after **Rescan**, or add it with **Add account…**.
- **The hotkey does nothing** — another app already owns Win+Alt+U. Turn it off in **Settings…** to release it.
- **It didn't start with Windows** — open **Settings…** ▸ **General**. **Start with Windows** shows what Windows would actually do, so if it reads off with a warning underneath, Windows Startup Apps has switched UsageAI off or the entry belongs to another copy of it. Turn it on to repair it.
- **No tray icon** — open the Windows tray overflow menu and pin UsageAI.

</details>

<details>
<summary><b>Supplying your own tokens</b></summary>

- **Custom Claude OAuth token:** set `USAGEAI_CLAUDE_OAUTH_TOKEN` for the UsageAI process. It needs the `user:profile` scope and is never persisted.
- **Custom Copilot token:** set `COPILOT_GITHUB_TOKEN` for the UsageAI process. Used in memory only.
- **GitHub CLI fallback:** set `USAGEAI_ENABLE_GH_TOKEN_FALLBACK=1`. Off by default, because `gh auth token` can expose a broader GitHub token than usage tracking needs.

</details>

Provider protocols and usage endpoints change over time. UsageAI keeps each integration isolated in its own usage client, with response parsing covered by fixture tests, so keeping up stays cheap.

## 🛠️ Build it yourself

<details>
<summary><b>Run from source, test, and package</b></summary>

You'll need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

**Run it:**

```powershell
dotnet run --project .\UsageAI.csproj
```

**Build and test:**

```powershell
dotnet build .\UsageAI.sln -c Release
dotnet run --project .\UsageAI.Tests\UsageAI.Tests.csproj
.\scripts\verify-coverage.ps1
```

The test project is a dependency-free console harness covering credential handling, bounded I/O, provider response parsing, settings validation, history, forecasting and alert behaviour. It runs with `dotnet run`, not `dotnet test`. Run one registered check with `-- --filter "part of check name"`.

**Check one provider without the UI:**

```powershell
dotnet run --project .\UsageAI.csproj -- --diagnose codex
dotnet run --project .\UsageAI.csproj -- --diagnose claude
dotnet run --project .\UsageAI.csproj -- --diagnose copilot
dotnet run --project .\UsageAI.csproj -- --diagnose gemini
```

`--help` lists every switch; `--version` prints the build version. Diagnostic output includes account identity and usage metadata — never provider tokens, but review it before sharing publicly. Its `Attempts` list shows every source the provider tried, in order, with a short outcome (`answered`, `no-answer`, `not-running`, `sign-in-expired`, …) and how long it took; when every source fails, the error goes to stderr and the attempts still go to stdout, which is the most useful thing to paste into an issue.

**Regenerate the screenshots:**

```powershell
dotnet run --project .\UsageAI.csproj -- --render-preview .\usageai-preview.png
dotnet run --project .\UsageAI.csproj -- --render-preview .\usageai-dashboard-preview.png --full
```

Both render at 192 DPI from sample data, with no accounts needed. Add `--quota-display remaining` for the remaining-quota view, `--theme light` or `--theme dark`, or `--dpi 96|192|288`.

**Try a window by hand** with the same sample data, at your monitor's own scale and next to an installed copy:

```powershell
dotnet run --project .\UsageAI.csproj -- --preview-window popup --theme dark --states mixed
```

`--preview-window` also takes `dashboard`, `settings`, `whatsnew`, `prompt`, `warning`, `menu` and `update` (an in-app update played from download to "UsageAI updated"; `--states failed` ends it in a failed install). With `settings`, `--page <name>` opens that page and `--search <text>` types into its search box, so the results show. In the popup and dashboard, **Refresh** alternates between two sets of readings, so the gauges have somewhere to move.

**Film the tray** with the whole app running on sample providers — tray icon, tooltip, popup, dashboard, Settings and alerts, with no accounts, update checks or startup registration:

```powershell
dotnet run --project .\UsageAI.csproj -- --preview-tray --theme dark
```

The tray starts on **All connected** with every limit calm. Each **Refresh** steps the readings to between the warning and critical thresholds, then past critical, then back to calm, so the tank fills and changes color on cue. The stages aim at whatever thresholds Settings holds, and automatic polls or a refresh after sleep never change them. Exit the installed copy first so there is one UsageAI icon, and drag the new icon out of the taskbar's overflow (`^`), where Windows puts every new tray icon. **Exit** in the tray menu ends the preview.

**Build the portable executable:**

```powershell
dotnet publish .\UsageAI.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o .\publish
```

Run `publish\UsageAI.exe`. The single-file, framework-dependent build is deliberately small and uses the installed .NET 10 desktop runtime. Rename it to `UsageAI-<version>-portable.exe` before publishing it as a release asset.

**Build the installer** — install [Inno Setup](https://jrsoftware.org/isinfo.php) 6.3 or newer, publish the portable build above, then:

```powershell
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" .\installer\UsageAI.iss /DMyAppVersion=<version>
```

This produces `installer\Output\UsageAI-<version>-Setup.exe`. It installs to Program Files, adds a Start Menu shortcut and uninstaller, and silently installs the .NET 10 Desktop Runtime at install time if it's missing (see `installer\UsageAI.iss`). The uninstaller removes the copy's "Start with Windows" entry and asks whether to delete the settings and history in `%LOCALAPPDATA%\UsageAI`; they are kept unless you say yes.

**Name and checksum both Windows assets before uploading:**

```powershell
$version = '<version>'
$portable = "publish\UsageAI-$version-portable.exe"
Copy-Item 'publish\UsageAI.exe' $portable

foreach ($file in $portable, "installer\Output\UsageAI-$version-Setup.exe") {
    $hash = (Get-FileHash -Path $file -Algorithm SHA256).Hash.ToLower()
    "$hash  $(Split-Path $file -Leaf)" | Set-Content -NoNewline "$file.sha256"
}
```

**Sign both Windows assets with the release key:**

```powershell
.\scripts\sign-release.ps1 -KeyPath <release key file> -File $portable, "installer\Output\UsageAI-$version-Setup.exe"
```

This writes a `.sig` beside each file. The app and `scripts\install.ps1` install only a `Setup.exe`
whose signature matches the public key they carry, so someone who can edit a GitHub release but
does not hold the key file cannot publish an installer they accept. The key file is not in this
repository; a fork that publishes its own releases makes its own with `-NewKey` and replaces
`ReleasePublicKey` in `Services\UpdateInstaller.cs` and `$releaseKey` in `scripts\install.ps1`.

Releases are built and checked locally, then uploaded manually to GitHub Releases as
`UsageAI-<version>-Setup.exe`, `UsageAI-<version>-portable.exe`, the separately versioned editor VSIX,
their `.sha256` files and the two `.sig` files. The GitHub `Build` workflow only restores, builds and tests — it never publishes.

</details>

---

<p align="center">
  <a href="https://github.com/VladiKogan/UsageAI/releases/latest"><b>⬇️ Download UsageAI</b></a> ·
  <a href="Changelog.md">Changelog</a> ·
  <a href="SECURITY.md">Security</a> ·
  <a href="LICENSE">MIT</a>
</p>
