# Changelog

## Unreleased

### Fixed

- **GitHub Copilot shows a full gauge once the monthly credits run out.** The AI credits limit
  disappeared at that point and left only the unlimited Chat and Completions rows, because GitHub
  marks a spent allowance much like one the plan does not include.
- **Copilot Business and Enterprise seats show when their credits are used up.** A spent organization
  pool, or a seat GitHub has cut off, now reads as full; the pool's limit used to disappear.
- **An unexpected value in Copilot's reply no longer hides limits that can still be read.** A number
  sent as text is understood, and a missing one skips only what it belongs to.

## 0.1.32

### Fixed

- **Signing back in no longer asks you to sign back in.** Once the folder holds its previous account
  again, a short message says so and closes by itself, where a second warning used to offer
  **Sign Back In…** for the account you had just left. The accounts are also read as soon as the
  sign-in terminal closes, not up to a minute later. If you sign in to the wrong account on the way,
  the warning still offers the one you had first.

## 0.1.31

### Changed

- **Sign Back In… goes straight to the sign-in.** For Claude Code the terminal used to open a
  session where you still had to type `/login`; it now runs `claude auth login`, with the previous
  person's email filled in on the login page.
- **The dashboard's Sign in button opens a terminal.** It replaces **Copy sign-in** and runs
  `claude auth login`, `codex login`, `copilot login` or `agy login`, for an extra account in its
  own folder, then refreshes when the terminal closes. The terminal starts in your home folder, never in the open
  project, and stays open after a failed sign-in so you can read why. An `agy` older than 1.5.28 has
  no login command, so it opens and asks for the sign-in itself; close it when you are done. Without
  the CLI, in a folder you have not trusted, or when UsageAI runs on this computer in a remote
  window, the whole command is copied instead. An account whose folder was moved or deleted is not
  signed in; you are told so instead.
- **Copilot works with the Copilot CLI's own login.** The extension now reads the login that
  `copilot login` saves in Windows Credential Manager, or on Linux in the desktop keyring when
  `secret-tool` (libsecret-tools) is installed, so **Sign in** on the Copilot card runs
  `copilot login`. Only the logins the Copilot CLI lists as signed in are looked up, each by its
  exact name. Where that login cannot be read, as on macOS, the button runs `gh auth login` when
  **Enable GitHub CLI Fallback** is on, and otherwise says what works.
- **Claude Code's Sign in on macOS explains the options.** Its login goes to the Keychain, which
  UsageAI does not read, so no sign-in is started that could not connect the card.
- **Add Account… keeps its terminal open after a failed sign-in.** The terminal used to close with
  the login, taking the error with it; it now waits for a key, starts in your home folder, and in a
  folder you have not trusted the command is copied instead.

## 0.1.30

### Added

- **Dashboard bars show where even use would put you.** A small upright line marks how much of the
  5-hour, weekly or monthly window has passed: a meter filled past the line is ahead of an even
  pace, one short of it has room to spare. It moves on with every refresh, and flips with the
  meter when quota is shown as remaining. Copilot's month is counted back from its reset date, so
  its limits now also show their pace. Stale readings have no line. Turn it off with **Show Even
  Pace Line**.

## 0.1.29

### Changed

- **The extension page leads with multiple accounts.** Several Claude Code and Codex accounts,
  each on its own card and, if you like, its own Status Bar reading, are now described near the
  top of the README instead of below the settings.

### Fixed

- **A login folder signed in to someone else no longer hides the account that did not change.**
  When the standard `~/.claude` (or `~/.codex`) folder was signed in to the person an extra
  account already showed, the extra account became the duplicate and the main card showed the
  other person's usage under its old name. The folder that switched is now the duplicate, and it
  shows again once it is signed back in.
- **A Claude login is no longer hidden as a repeat because of an out-of-date profile.** Claude
  Code does not always update the account named in `.claude.json` when a folder signs in to
  another account, so a main login signed back in to a personal plan could still read as the team
  account another folder shows. Who is signed in now comes from the account and organization the
  login's own `.credentials.json` names; correcting the old reading is not announced as a switch.
- **A switch of account is announced within a minute.** A warning names the folder, the new and
  previous person, and whether another account already shows them, with "Sign Back In…" (which
  opens that folder's own sign-in) and "Keep". Only the credential files' write times are checked
  each minute; the logins are read again only when one of them changed.

### Security

- **The packaging tools use `minimatch` 11.0.10, clearing a high-severity advisory.** Versions
  11.0.0 to 11.0.6 took quadratic time to compile a pattern made of thousands of wildcard path
  parts (GHSA-cf2h-pxjq-68xw). Only `@vscode/vsce` uses it, on the extension's own
  `.vscodeignore`, and the npm override now starts at the fixed 11.0.7. It packages exactly the
  same 31 files, and nothing in the published VSIX changes.

## 0.1.28

### Security

- **A Copilot token filed under a server name UsageAI cannot read is no longer sent to
  github.com.** A token saved in `apps.json` or the Copilot CLI's settings under a host written
  without a dot, such as a GitHub Enterprise Server known only by a short name, was taken for a
  github.com token and tried against `api.github.com`. It is now left out, like a token for any
  other self-hosted server.
- **A login folder UsageAI finds is not read until you answer Show, on the first run too.** The
  first run showed every `.claude…` or `.codex…` folder in your home folder at once, and reading
  a login can start the provider's CLI on that folder's own configuration, so a folder that
  merely appeared there, from an extracted archive or a restored backup, could make the CLI run
  what its configuration names. Found folders are now asked about from the start; a folder your
  own `CLAUDE_CONFIG_DIR` or `CODEX_HOME` names still shows at once on a first run. Accounts you
  already see are unchanged.
- **The sign-in command copied for an account is safe to paste for any folder name.** On Windows
  the PowerShell line doubled only `'` inside its quoted folder, but PowerShell also closes such
  a string at the curly quotes a folder name may contain. All five quote characters are doubled
  now.
- **A repository's settings can no longer turn on the GitHub CLI fallback or change which
  providers are read.** `usageai.enableGitHubCliFallback` and `usageai.providers` could be set in
  a folder's `.vscode/settings.json`, which the editor applies even in Restricted Mode, so
  opening a repository could make UsageAI run `gh auth token` without your say. Both are now
  settings of your own (application scope), like `usageai.accounts`. A value you kept in a
  workspace file is ignored from now on: set it in your user settings instead.
- **UsageAI's own `agy` server gets its token only while it owns its port.** The extension picks
  a free loopback port, starts `agy` on it and began asking at once, before `agy` had opened the
  port, so another account on the same computer that opened it first would have been sent the
  token. The port's owner is now checked before the first request of every start and every
  refresh, as it already was for servers UsageAI finds, and as the desktop app does.
- **A local Antigravity token goes only to the process that 127.0.0.1 reaches.** Before sending
  a local server its token UsageAI checked that the server's process held the port number, but
  one number can be held by two programs on different addresses, a server on `[::1]` or on every
  address and another program on `127.0.0.1`, and every request goes to `127.0.0.1`. A port now
  counts only when the process listens on `127.0.0.1` itself, or on every address with nobody
  else on that one.

## 0.1.27

### Added

- **Star, report and review links under the dashboard.** Three quiet links now sit below the
  cards: **★ Star on GitHub** opens the project's page, **Report a problem** opens a new GitHub
  issue with the extension, editor and operating system versions already filled in, and **Write a
  review** opens UsageAI's reviews on the store your editor installs from — the Visual Studio
  Marketplace in VS Code, Open VSX in Antigravity, Cursor, VSCodium and other editors. Each one
  only opens a page in your browser: UsageAI fetches no star or rating counts, never asks
  unprompted, and adds nothing about your providers or accounts to the issue.

## 0.1.26

### Added

- **Choose which limits a Status Bar item shows.** The new **UsageAI: Choose Status Bar
  Limits…** command, also in the dashboard's **…** menu and as **Choose limits** in an item's
  tooltip, pins Gemini to one model group ("Gemini Models" or "Claude and GPT models") and Claude
  to one weekly limit ("Weekly" or a model's, such as "Weekly Fable"), separately for each
  account, or leaves it on **Closest to its limit**. A Codex account that reports a second
  bucket's weekly limit gets the same choice; daily limits never do. It matches the desktop app's
  Popup rings setting, and is the extension's own state, so nothing changes in the Settings editor.
  A removed account's choice is dropped the next time one is saved.

### Changed

- **The Status Bar shows the limits closest to running out.** An item showed the first 5-hour and
  weekly limit its provider reported, so Gemini always showed "Gemini Models" and Claude its
  all-models "Weekly", and a nearly full "Claude and GPT models" or "Weekly Fable" limit never
  appeared there. It now chooses as the desktop popup does: Gemini shows the model group holding
  the busiest limit, both its readings from that group (the tooltip names it), and Claude the
  busiest of its weekly limits. When Gemini is read through a fallback (the Gemini CLI login, or
  Antigravity before its quota summary answers), its two limits are the same kind, so the item now
  shows only the busier one, as the desktop tray always has, instead of both.

- **The warning and critical threshold settings spell "color" the American way.** Their
  descriptions in the Settings editor now match VS Code's own spelling.

## 0.1.25

### Changed

- **Each dashboard card now moves on its own when you drag it.** In 0.1.24 a provider's accounts
  stayed together: dropping a card on another provider moved the whole provider, and its accounts
  were drawn as one joined stack. A card now lands exactly where you drop it, so a second account
  can sit anywhere, and cards are drawn separately again. Only the dragged card fades, and the
  line sits above or below the card under the pointer. The Status Bar follows the same order. An
  order you already dragged is kept. The order is the extension's own, so dragging no longer
  rewrites the `usageai.providers` setting, which now gives the starting order and the place a
  newly shown provider takes; a new account appears after the last card of its provider.

## 0.1.24

### Added

- **An Accounts button in the dashboard's title bar holds every account command.** Add
  Account…, Manage Accounts… and Rescan Accounts were three entries in the **…** menu, next to the
  unrelated Status Bar picker. They now open from one person icon between Refresh and Settings,
  and the **…** menu keeps only **Choose Status Bar Items…**.
- **Drag a card in the dashboard to reorder it.** Drag a card by its header and drop it above or
  below another; with the keyboard, focus the header and press Alt+Up or Alt+Down. A provider's
  accounts stay together: dropping a card on another account of the same provider reorders that
  provider's accounts, and dropping it on a different provider's card moves the whole provider.
  The accounts of one provider are drawn as one joined stack, and while you drag toward another
  provider all of them dim and the drop line sits at the edge of the provider under the pointer,
  so what will move is visible before you drop.
  The Status Bar follows the same order. The provider order is saved in the `usageai.providers`
  setting, as before; the order of a provider's accounts is kept by the extension.

### Changed

- **Settings are grouped by what they change.** One long list under "UsageAI" is now four short
  groups: **Providers and Accounts**, **Status Bar**, **Display** (used or remaining, which limits
  a card lists, warning and critical levels) and **Refresh**. The Status Bar group reads top to
  bottom: a checkbox per provider, then the fallback that applies when nothing is chosen. Descriptions are shorter and say what each setting does. No setting was renamed, so
  your values carry over.
- **The legacy "Status Bar Provider" setting is gone from the Settings editor.** It sat under the
  checkboxes that replaced it, could only be edited in `settings.json`, and made the group hard to
  read. A value you still have in `settings.json` keeps working until you tick a Status Bar
  checkbox or use **Choose Status Bar Items…**; the editor now marks it as unknown, and it can be
  deleted once you have.
- **The Status Bar's extra accounts are no longer a setting.** The "Status Bar Providers: Accounts"
  list was only there so **Choose Status Bar Items…** had somewhere to save, and nobody needed
  to edit it. The picker now keeps its choice in the extension's own storage, so the entry is
  gone from Settings. A list you already have keeps applying until you next use the picker,
  which then takes over; after that the `usageai.statusBarProviders.accounts` line in
  `settings.json` is unused and can be deleted. Accounts can no longer be added to the Status
  Bar by typing a label or email into `settings.json`.

### Fixed

- **Extra accounts sit next to their provider in the Status Bar.** A second Claude Code or Codex
  account was always placed after the last provider, whatever the provider order. Status Bar
  items now follow the dashboard: providers in their chosen order, each followed by its accounts.
- **Claude's "Fable reset" row no longer goes missing with a native Claude Code install.** Claude
  reports saved resets by CLI version, and UsageAI could not tell which version was installed
  when the copy in `~/.local/bin` and the one kept under `~/.local/share/claude/versions` were
  written more than two seconds apart, which the installer routinely does. It then named itself
  as the oldest version it knows, `2.1.0`, and Claude left out the resets that version cannot
  use, while the desktop app, which reads the version from the executable, showed them. The
  installed copy is now matched by size, and by the nearest time only between kept copies of the
  same size.

- **Claude Code says when its login was switched to an API key.** Signing in to Claude Code
  with Console (API) billing, for example from the Claude Code extension, replaces the Claude
  subscription login in that folder, so UsageAI had no subscription to read and only said the
  saved login could not be read, which looked like an unexplained sign-out. When the folder holds
  an API key instead, the Claude card now says so and how to sign in with the subscription
  again. Only whether a key is stored is read; the key itself is never shown or kept.

## 0.1.23

### Added

- **UsageAI: Manage Accounts… renames, hides, shows and removes accounts from one list.** Until
  now the only way to rename or drop an account was to edit `usageai.accounts` by hand in
  `settings.json`, because the Settings editor cannot edit a list of objects. The command is in
  the dashboard's **…** menu, the Command Palette, and linked from the setting's description. It
  lists every Claude Code and Codex login UsageAI knows about, hidden, ignored and waiting ones
  included, and any entry whose folder is gone or signed out, so that entry can be removed too.
  Pick one to rename it, hide or show it, remove one you added, or open or copy its folder. A
  found login is hidden by ignoring it rather than by adding an entry for it, and clearing a found
  login's name drops its entry again. Removing an added login that also sits in your home folder
  ignores it first, so it never reappears, even for a moment. Answering a found login here also
  makes its Show / Ignore notification do nothing. Entries UsageAI cannot read no longer count
  toward the 16-folder limit. UsageAI never deletes or changes a login folder.
- **UsageAI: Choose Status Bar Items… puts any account in the Status Bar with a checkbox.** The
  Status Bar settings offer one checkbox per provider, for its main login only, so a second
  Claude Code or Codex account meant typing its label or email into
  `usageai.statusBarProviders.accounts` by hand. The new command, in the dashboard's **…** menu
  and linked from each Status Bar setting, lists every provider and every account. It ticks
  whatever the Status Bar shows now and writes both the checkboxes and the account list. Names
  you typed yourself are kept while they still match a ticked account. A newly ticked account is
  saved by its id, so renaming it later does not drop it from the Status Bar. A checkbox your
  workspace settings set is changed there, where it takes effect, and a setting that already
  holds the chosen value is left alone, so one choice redraws the Status Bar as few times as it
  can.

### Changed

- **The Status Bar settings say which login each checkbox shows.** The Claude Code and Codex
  checkboxes now read as your main login (`~/.claude`, `~/.codex`), and point to **Accounts** and
  the new command for the others. The fallback setting now says it applies when no provider or
  account is chosen.

### Fixed

- **Adding an account right after the extension updates asks you to reload instead of failing.**
  When VS Code updates the extension while a window is open, it restarts only the extension host.
  The new version's code then runs, but the window keeps the old version's list of settings until
  it reloads. Saving an account in that state failed with "usageai.accounts is not a registered
  configuration", which did not say what to do. UsageAI now says the window needs a reload and
  offers a **Reload Window** button, in any display language. Manage Accounts handles the same case
  the same way. Adding a folder whose entry was hidden now shows it again instead of keeping it
  hidden.

- **Claude's saved limit resets show up again, each kind on its own row.** Claude now reports
  resets only to its own CLI. Every other client gets an empty list marked `ineligible_reason:
  "surface"`, so the "Reset credits" row had quietly disappeared. The one usage request that asks
  for resets now names itself as the CLI does (`claude-cli/<version> (external, cli)`). The version
  is read from the installed CLI's files, never by running it:
  npm's `package.json` (also through the `claude` link on macOS and Linux), the native install's
  version folder (on Windows, the kept copy that matches the installed one), or the Claude Code
  extension's folder name. `2.1.0` is used when none is found. If Claude refuses that request with
  a 400, 401 or 403, it is sent once more as a plain request, so your limits never depend on the
  CLI name. The plain retry and every other request keep UsageAI's own agent. Each kind of reset
  gets its own row, named the way the Claude CLI names it: "Fable reset", "5-hour reset", "Weekly
  reset" or "Full reset". Each row shows how many you have and the earliest use-by date, with the
  year only when it isn't this year.

### Security

- **The packaging tools use `minimatch` 11.0.5, clearing a moderate-severity advisory.**
  `@vscode/vsce` 4.1.0, the newest release, still asks for `minimatch` 10, and every version from
  7.0.0 up to 11.0.0 could be slowed to a halt by a crafted glob pattern (GHSA-g3hv-75wg-m249).
  No 10.x release carries the fix, so an npm override moves it to 11. That release only drops
  Node 18, which the extension's build no longer supports, and it packages exactly the same 29
  files. Nothing in the published VSIX changes.

## 0.1.22

### Changed

- **Your main Claude Code and Codex login is always `~/.claude` and `~/.codex`.** It used to follow
  `CLAUDE_CONFIG_DIR` or `CODEX_HOME` whenever the editor was started with either variable set, so
  opening it from a terminal set up for another login swapped the main card to that login. Now the
  folder such a variable names is found as one more account, and the main card always reads the
  standard folder. The Claude Code and Codex commands UsageAI runs for it get neither variable. The
  first start after the update shows the variable's login straight away, since it is the one the
  main card was showing, instead of asking about it. The main card's sign-in hint clears the
  variable first, so it signs in to the standard folder.
- **Any login folder whose name starts with `.claude` or `.codex` is found now.** Names such as
  `.claude2`, `.claudework` or `.codex.work` are found as well as `.claude-*` and `.claude_*`. Only
  a folder that holds the provider's own login file counts, so the wider rule picks up nothing
  else. The bare `.claude` and `.codex` remain the main logins.
- **The extension is listed under the AI category and found by more search words.** Both
  marketplaces now list it under AI, Machine Learning and Visualization instead of Other, and its
  keywords follow the repository's GitHub topics: `claude-code`, `github-copilot`, `rate-limit`,
  `usage-monitor` and other words people search for, such as `anthropic`, `openai` and `tokens`.

## 0.1.21

### Added

- **Claude Code and Codex can show several accounts, each on its own card.** Login folders in your
  home folder named `.claude-*` or `.codex-*` are found when the extension starts, once a day,
  and with **UsageAI: Rescan Accounts**; logins found on the first run show at once, and one
  found later waits for your **Show** or **Ignore**. Each account refreshes, goes stale and backs
  off on its own, and a login of someone already shown is never added twice.
- **UsageAI: Add Account… signs in to another account or adds a login folder you already have.**
  Signing in runs the provider's own `claude auth login --claudeai` or `codex login` in an editor
  terminal with `CLAUDE_CONFIG_DIR` or `CODEX_HOME` set to a new folder such as `~/.claude-work`,
  which your own CLI can use too. UsageAI still never writes or refreshes a token itself.
- **The `usageai.accounts` setting lists added login folders, with an optional label or hidden
  flag.** Each entry must be an absolute, local folder that holds the provider's credential file;
  any other entry is named in one warning and left out.
- **The Status Bar can show any account.** The provider checkboxes keep following the default
  login, and `usageai.statusBarProviders.accounts` adds others by label or email.

### Changed

- **The dashboard remembers expanded cards per account.** The preference moved to a new storage
  key and is carried over once from the previous one, so single-account users see no change.

## 0.1.20

### Fixed

- **Google Gemini no longer shows a weekly limit twice as "5-hour" and "Weekly".** Google dropped
  the 5-hour window from the Google AI Plus plan, and UsageAI still filled the missing 5-hour row
  from Antigravity's older status reading, which carries no window name and is the weekly figure on
  such a plan. Gemini's quota summary names every window a group has, so it is now the whole answer:
  a weekly-only plan shows only its weekly limits, and a plan with a 5-hour window still shows both.
- **A Gemini model without any quota no longer reads as 100% used.** Antigravity lists some models,
  such as "Gemini 4 Argon", with an empty quota block, which UsageAI took for an exhausted limit. A
  missing fraction now means exhausted only when the block still has its reset time, as Google's
  format omits a zero; a block with neither is skipped.

## 0.1.19

### Fixed

- **GitHub Copilot names a personal plan as Pro, Pro+ or Free instead of "Individual".** GitHub
  reports `copilot_plan` as `individual` for every personal plan, so a Copilot Pro account,
  including one granted free to a verified teacher, student or open-source maintainer, read as
  "Individual". The plan is now named from the account's `access_type_sku` when it is one UsageAI
  recognises; an unrecognised SKU and every Business or Enterprise plan keep the name GitHub reports.
- **Google Gemini says when Google has stopped serving Gemini CLI quota for a plan.** Since June
  2026 Google no longer answers Gemini CLI usage requests for personal, Google AI Pro and Ultra
  accounts, and UsageAI took the refusal for an expired sign-in. It now recognises Google's
  `UNSUPPORTED_CLIENT` answer and points to Antigravity or `agy` instead. Code Assist Standard or Enterprise
  and Workspace accounts keep the sign-in message.
- **A Claude plan without usage limits no longer shows as an error.** Free and some education plans
  report no five-hour or weekly window, and the card showed a parsing error; it now says Claude
  reports no usage limits for the plan.
- **A Cloudflare browser check on claude.ai no longer reads as a dead web session.** When claude.ai
  answers the opt-in web path with Cloudflare's challenge, UsageAI keeps the session key, uses Claude
  Code OAuth, and leaves claude.ai alone for 15 minutes instead of asking again on every refresh.
- **GitHub Copilot says when a subscription has ended.** GitHub answers an ended subscription with
  an ordinary reply, which read as invalid usage data; the card now says the subscription has ended.
- **A GitHub Enterprise Copilot token is never sent to github.com.** UsageAI sent every Copilot
  token it found to api.github.com, including one that belongs to a company's own GitHub Enterprise
  Server. Each token now goes only to the GitHub service it came from, and a token for a host
  UsageAI does not read from is not used at all.

### Added

- **UsageAI shows when a provider reports an incident.** When Claude, GitHub Copilot or Codex reports
  degraded service or an outage on its public status page, the provider's Status Bar item gets a
  warning or error marker, its tooltip names the incident, and its dashboard card shows it, so a card
  that went stale can be told apart from a provider that is down. Only the components that serve the
  usage UsageAI shows count. The pages are read at most every five minutes without any credential;
  `usageai.showProviderIncidents` turns it off. Gemini has no status page that covers its quota.
- **The dashboard says whether you are on pace.** Each metered limit's footer now adds, after the
  reset countdown, how use compares with the time its window has run: "On pace", "12% under pace" or
  "8% over pace", once 5% of the window has passed.
- **Codex shows model-specific limits such as Spark.** Codex reports a separate rate-limit bucket for
  some models, and UsageAI read only the main one. Each extra bucket now shows its own limits, named
  the way Codex names it ("GPT-5.3-Codex-Spark 5-hour"); the main limits keep their names.
- **The Codex card names the signed-in account.** UsageAI asks the Codex CLI which account is signed
  in, without refreshing the login; an older CLI that cannot answer still shows usage.
- **Claude shows your saved limit resets.** Claude grants some accounts free limit resets, and UsageAI
  now asks for them and shows how many you can use right now as "Reset credits"; paused, expired or
  not-yet-started grants are not counted.
- **Claude shows every model's own weekly limit.** Claude now reports weekly limits per model, such as
  Opus or Sonnet, and UsageAI shows each of them by name instead of only Opus.
- **GitHub Copilot works with GitHub Enterprise Cloud (`*.ghe.com`).** A Copilot sign-in to an
  Enterprise Cloud host is now read from that host's own API.

### Changed

- **The README previews show the current dashboard and Status Bar.** The August screenshots
  predated collapsible cards, the metric filter and the new provider icons. `npm.cmd run previews`
  now renders both from the compiled extension and sample providers in Dark Modern colours, so they
  can be regenerated after any UI change instead of retaken by hand.
- The Gemini CLI fallback now asks for quota on the Code Assist project Google reports for the
  account, rather than leaving Google to pick a default project.
- The Codex server UsageAI starts now runs with a read-only sandbox and never asks for approval
  (`-c sandbox_mode="read-only" -c approval_policy="never"` on `app-server` itself), so it can never
  be asked to run or approve anything, whatever sandbox your own Codex configuration uses.
- **The `agy` server UsageAI starts no longer updates itself.** It runs for as long as the editor
  does, so it kept the CLI's background updater alive too; UsageAI now sets
  `AGY_CLI_DISABLE_AUTO_UPDATE` for every `agy` it starts, and `agy` sessions you run yourself
  still update it.
- **Codex usage no longer starts the Codex CLI on every refresh.** UsageAI now reads it straight
  from ChatGPT with the access token your Codex sign-in already holds, the same request the CLI
  makes. When that token has expired, the sign-in is an API key, `config.toml` names another backend,
  or the request does not succeed, UsageAI asks the CLI as before, and the CLI renews the login
  itself; UsageAI never refreshes or writes `auth.json`. A rate limit from ChatGPT is reported with
  its retry window.

## 0.1.18

### Changed

- Google Gemini now reads usage from the `agy` server Google's Antigravity editor extension already
  runs, before starting a second one of its own. On hosts where the standalone `agy` keeps a
  separate login, such as Linux over Remote-SSH, that removes the extra `agy` sign-in reported in
  #17; everywhere it saves the duplicate server, about 175 MB while UsageAI runs. The token comes from
  that process's own command line, goes only to the port the process owns at that moment, and only
  the current user's processes are considered. The cold server's first quota-summary answer can take
  seconds, so it gets 15 seconds, and a reading without it falls back to the status data instead of a
  second server.
- The Antigravity probe now remembers the server that answered and, on later refreshes, only
  re-checks that the process still owns its port before asking it again. Measured here, a refresh
  dropped from about 970 ms (a PowerShell process listing) to about 35 ms. The listing itself now uses
  a provider-side CIM filter, about 390 ms instead of about 700 ms when it does run.
- On Linux, the probe reads listening ports from `/proc` instead of requiring `lsof`, which servers
  often lack and without which the Antigravity probe found nothing.
- The combined Gemini error now names Antigravity's IDE or editor extension rather than the IDE alone.
- **The extension uses UsageAI's new logo: a ring holding the quota that is left.** The
  Marketplace and Open VSX icon (`media/logo.png`) is the same mark as the desktop app, now a real
  PNG with transparent corners instead of a JPEG with a `.png` name, and the Activity Bar icon
  (`media/activity.svg`) is a one-colour version of it in place of the old dial, so the sidebar,
  the Marketplace listing and the tray app read as one product.
- **The packaging tools pick up `qs` 6.17.1, clearing a medium-severity advisory.** `@vscode/vsce`
  reaches `qs` through `typed-rest-client`, and 6.16.0 could throw from `qs.stringify` on crafted
  array elements (GHSA-6pq8-jhm2-2vcw). The fix sits inside the range `typed-rest-client` already
  allows, so only the lock file moves, and nothing in the published VSIX changes.
- **The packaging tools pick up `@azure/msal-node` 7.1.2, clearing a high-severity advisory.**
  `@vscode/vsce` reaches it through `@azure/identity`, and versions before 7.1.0 could disclose
  authorization-code parameters to an attacker-controlled endpoint (GHSA-xcx6-jx8p-x3h5). The fix
  sits inside the ranges already allowed, so only the lock file moves, and nothing in the published
  VSIX changes.

### Fixed

- **Claude no longer reads 100% when a limit is only 1% used.** Anthropic reports utilization as
  a percentage, but values up to 1 were taken for a fraction and multiplied by 100, so a fresh
  5-hour window at 1% showed as full until it passed 1%.

## 0.1.17

### Added

- Added support for the Codex and Claude Code CLIs bundled inside their official VS Code
  extensions. With only OpenAI's Codex extension or Anthropic's Claude Code extension installed and
  signed in, UsageAI now finds the CLI that extension ships, so no separate CLI install is needed.
  `CODEX_PATH` / `CLAUDE_PATH`, a CLI on `PATH`, and standalone install folders still come first.
  Only the extension's own fixed binary paths inside the folder VS Code reports are checked, never a
  search, and only for an extension in UsageAI's own extension host. When UsageAI runs locally in a
  remote window and finds no Codex CLI, the error now points to `remote.extensionKind`, since Codex
  may be installed on the remote host, where a local UsageAI cannot look.
- Added opt-in support for running on a remote host. The extension now declares
  `["ui", "workspace"]`, so it still runs locally by default in Remote-SSH, WSL, and dev container
  windows, and `remote.extensionKind` can move it to the remote host where providers are signed in
  there. The README explains the setting; remote use is community-tested.

### Changed

- Codex and Claude Code sign-in messages now mention signing in through the provider's extension.
  Someone using only the extension has no `codex` or `claude` command to run.
- Google Gemini now says which sign-in paths it tried when all of them fail. Because the Gemini CLI
  fallback runs last, its own "not signed in" used to be the only error shown, even when the
  Antigravity paths were the ones that mattered. The error now opens with "Google Gemini usage is
  unavailable" and what to check, then says that the Antigravity IDE and `agy` (or that `agy` is
  not installed) returned no usage. It no longer claims a sign-out it cannot know about, and a rate
  limit or outage on the Gemini CLI path keeps its own message instead of a sign-in hint.
- Renamed the sidebar view to UsageAI and its dashboard heading to Usage limits. The view title
  now reads **UsageAI** instead of **UsageAI: Usage**, and the heading above the provider cards
  says what they show instead of "Quota instruments".
- Expanded the suite to 58 checks covering bundled-CLI lookup, the remote-window hint, the combined
  Gemini error, and a manifest guard for the hosting order and view toolbar. Aggregate coverage is
  now 81.84% line, 81.42% branch, and 81.01% function coverage.

### Fixed

- Fixed the view's toolbar buttons overlapping the view title in a narrow sidebar. Refresh and
  Open Settings now show as the native `refresh` and `gear` icons, following the active product
  icon theme, with "Refresh" and "Open Settings" as their tooltips; a narrow sidebar now shortens
  the title instead of covering it. The Command Palette still lists them as **UsageAI: Refresh**
  and **UsageAI: Open Settings**, and the command IDs are unchanged.

## 0.1.16

### Added

- Added a Quota Display setting that shows remaining quota instead of used quota. With
  `usageai.quotaDisplay` set to `remaining`, dashboard meters fill by what is left, the card
  headline, metric rows, and collapsed summaries read `72% left`, and the Status Bar reads
  `Codex 72% | 59% left` with matching tooltip meters. Warning and critical colors, Hottest
  provider selection, and Important Only filtering still follow the quota used, so a nearly
  exhausted limit is flagged the same way in both modes. The default stays `used`, so nothing
  changes until the setting is switched.

### Changed

- Expanded the suite to 51 checks with a Claude CLI fixture that, like the real CLI, refreshes an
  expired login only through `mcp list` and never through `auth status`, and with used and remaining
  Quota Display rendering in the Status Bar and dashboard. Aggregate coverage is now 80.46% line,
  80.17% branch, and 81.18% function coverage.
- Updated the Open VSX publishing tool to `ovsx` 1.3.0, clearing a high-severity advisory in the
  build tooling. `ovsx` 1.2.0 bundled its own `@vscode/vsce` 3.9.2, whose `secretlint` chain pulls
  in `braces` 3.0.3 (GHSA-vfj7-8cjw-p6xm, which has no patched release); 1.3.0 shares the
  `@vscode/vsce` 4.0.0 already used for packaging. Nothing in the published VSIX changes.

### Fixed

- Fixed Claude Code staying stale once its access token expired while no Claude Code session was
  running. Recovery relied on `claude auth status`, which only reports that a login exists and never
  refreshes an expired token, so after about eight hours without a Claude Code session on the
  default profile the card kept its last snapshot until one happened to start. While the stored
  token is still expired, recovery now also runs `claude mcp list`, which needs a live token and
  makes the CLI refresh it through its own credential store. The extension returns as soon as the
  new token lands, bounds the child at 20 seconds, skips it whenever the stored token is still
  valid, and still never reads, exchanges, or writes Claude's refresh token.

## 0.1.15

### Changed

- Expanded the suite to 48 checks with provider parser edge cases, Codex protocol failures, bounded
  Claude CLI authentication probes, Gemini cloud and token-refresh failures, the Antigravity hub
  command line, start backoff, and forced-refresh recovery, metric-mode persistence failures, and
  process-owned port parsing. Aggregate coverage is now 79.89% line, 80.10% branch, and 81.41%
  function coverage.
- Mapping a process id to its listening ports no longer starts PowerShell. The Antigravity probe
  reads that mapping twice per language server, because it re-checks ownership after building the
  candidate list and before any CSRF token is sent, so a port the server has released in between is
  never handed one. `Get-NetTCPConnection` measured 1.2 seconds per call; `netstat -ano` answers the
  same question in 15 to 33 milliseconds.

### Fixed

- Fixed Google Gemini starting an `agy.exe` child process on every refresh. Antigravity CLI builds
  from September 2026 onwards ignore the CSRF token passed through the hub's environment and mint
  their own, so every hub call was rejected as unauthenticated and each refresh fell back to a
  short-lived `agy -p /usage` read, which boots MCP servers through `cmd.exe` and flashes a console
  window. The token is now also supplied as `--csrf_token`, the way the Antigravity IDE provisions
  the language server it starts, which both older and newer builds accept.
- Held off further Antigravity hub starts for 30 minutes after one fails to become ready, so a future
  change to the CLI costs one 20-second attempt per half hour rather than an extra child process and
  a 20-second stall on every poll.
- Cleared the Antigravity hub and `agy` probe backoffs when the user asks for a refresh, so a single
  missed hub start cannot hold a provider on the degraded per-refresh path until the window expires.
  The existing immediate-`agy` retry after both paths go stale now releases the hub backoff too.
- Fixed a dashboard metric-mode change that cannot be written to settings leaving the dashboard
  showing a mode the Status Bar and the next reload do not use. The mode is still applied immediately,
  but a rejected write now rolls it back and rerenders instead of being discarded unobserved.
- Applied dashboard metric-mode changes immediately in both the webview and extension host so All,
  Metered only, and Important only no longer depend on configuration-change propagation to rerender.

## 0.1.14

### Added

- Added persistent collapsible provider cards with semantic keyboard-focusable header buttons,
  `aria-expanded`, visible focus treatment, native Enter/Space behavior, chevrons, and content that
  leaves keyboard and accessibility navigation when collapsed.
- Added globally persisted per-provider expansion preferences under a versioned state key. Connected
  providers still start expanded until changed, and preferences survive view disposal, editor
  restart, workspace changes, provider reordering, and provider disable/re-enable.
- Added **Collapse all** and **Expand all** dashboard actions. Restored and incoming state is limited
  to known provider IDs and ignores malformed, duplicate, or unknown values.
- Added an unfiltered collapsed summary showing the highest-used metered metric, its percentage, and
  reset countdown, with **No metered limit** when the provider reports only balances or unlimited
  metrics.
- Added the `usageai.metricDisplayMode` setting and dashboard shortcut with `all`, `metered`, and
  `important` choices. Metered includes every usable percentage limit; Important selects the
  highest-used Session, Rolling, and Monthly metric with stable first-reported tie-breaking.
- Added **No metered limits reported** to expanded connected cards when the active filter removes all
  rows.
- Added one bounded Claude Code OAuth recovery attempt when the initial usage request is rejected as
  unauthorized/forbidden or fails with unexpected unavailable data. The extension asks the official
  `claude auth status --json` command to validate or refresh the login, rereads the credential file,
  and retries usage once without handling or writing the shared refresh token. Explicit environment
  token overrides remain authoritative and bypass this fallback.

### Changed

- Disconnected, errored, and stale cards now expand temporarily so recovery details cannot be hidden.
  Temporary attention never overwrites the saved preference, and recovered cards return to the
  user's remembered state.
- Dashboard metric-mode changes are validated in the extension host, stored globally through VS
  Code's configuration API, and rerender immediately without fetching provider data.
- Metric filtering applies only to expanded dashboard rows. Collapsed summaries and Status Bar
  selection retain the complete provider response and their previous curated behavior.
- Chevron and spinner animation now honors the editor's reduced-motion preference.
- The dashboard now executes the same exported pure selection, attention, and collapsed-summary
  functions covered by the test suite instead of maintaining test-only equivalents.
- Expanded the editor-extension suite to 38 checks. New fixtures cover manifest settings,
  mirrored metric selection, empty and future-kind inputs, global-state sanitization, individual and
  bulk expansion persistence, malformed messages, forced attention and recovery, unfiltered summary
  ties, semantic/hidden webview markup, activation wiring, configuration updates, Claude
  authorization/invalid-response recovery, bounded single retries, and failed CLI validation.
  Aggregate coverage is now 74.10% line, 71.12% branch, and 78.90% function.

### Fixed

- Fixed Claude Code remaining stale when its access token stopped working before the saved expiry
  time, or when a one-off invalid usage response recovered after Claude CLI validation.
- Declared the dashboard metric display mode as application-scoped so a workspace override cannot
  mask changes made with the dashboard selector.
- Prevented temporary stale or disconnected expansion from silently changing a user's saved card
  preference.
- Prevented unknown provider IDs, invalid expansion booleans, and invalid metric modes from being
  persisted or acted on by the extension host.
- Preserved the earliest provider-reported metric when equal percentages tie within the same kind,
  including duplicate Gemini Session and Rolling limits.
- Kept provider names, plan/account details, errors, and summary text escaped through DOM
  `textContent`; no provider content is injected as HTML.

## 0.1.13

- Read Google Gemini quota from one long-lived Antigravity CLI `--hub` server for the session instead of
  starting `agy -p /usage` on every refresh. Refreshes now spawn no child process, and the CLI starts any
  configured MCP servers through `cmd.exe` once per session rather than on every refresh, which is what
  produced transient console windows on Windows.
- Skipped the Antigravity process probe, and the PowerShell child process it costs, while a hub is
  serving the session.
- Removed the Antigravity CLI port-discovery probe: the service rejects the request bodies it sent, so
  the HTTP query never produced a snapshot.
- Passed `-NonInteractive` to the remaining PowerShell process and listening-port queries so a prompt can
  never block a background refresh.

## 0.1.12

- Prevented background Gemini refreshes from preferring the standalone `agy` on `PATH` or allowing
  its headless `/usage` probe to become interactive.
- Made a stale Gemini reading recover from sleep in one refresh even when an earlier `agy` cold-start
  failure was cached, and replaced obsolete Gemini CLI-only sign-in guidance with `agy`.

## 0.1.11

- Added Gemini quota discovery through the official Antigravity VS Code extension's locally installed
  `agy` backend, including its current snake-case `/usage` response format, so VS Code does not need
  to remain open after sign-in.
- Added rotating refresh indicators to dashboard cards, the dashboard header, and Status Bar
  readings while retaining the last visible percentages. Dashboard actions, the view-title button,
  the Status Bar hover action, and **UsageAI: Refresh** now share VS Code's native window progress
  indicator, including when the dashboard is closed or UsageAI Status Bar items are disabled.
- Fixed retry-only refreshes polling healthy providers and postponing the normal refresh schedule.
  Failed providers now retry independently as soon as their backoff or provider-supplied wait time
  expires, and a successful automatic retry clears their stale state without manual intervention.
- Clarified stale timestamps in the dashboard and Status Bar. Stale views now distinguish the last
  successful reading from the later failed check and show when the next automatic retry is due.
- Fixed disabled providers retaining expired backoff timers and waking the extension scheduler once
  per second. Only enabled providers can now influence the next retry wake-up.
- Ignored malformed cached snapshots and invalid reset timestamps during activation so corrupt or
  obsolete global state cannot break dashboard or Status Bar rendering.
- Expanded automated coverage from parser-focused fixtures to live provider request flows, bounded
  HTTP/file/process handling, OAuth refresh reuse, PID-bound Antigravity port revalidation,
  activation, dashboard messaging, and Status Bar lifecycle behavior. CI now enforces line, branch,
  and function coverage thresholds.

## 0.1.10

- Restored automatic Claude usage recovery after access-token expiry through a bounded official
  `claude auth status --json` probe. Claude Code remains the only process that refreshes or writes its
  credentials; UsageAI rereads the result without accessing the shared refresh token.

## 0.1.9

- Fixed the dashboard and Status Bar preview images on Visual Studio Marketplace and Open VSX by
  resolving packaged README assets from the extension's directory in the monorepo.

## 0.1.8

- Added a bounded official `agy /usage` fallback for Gemini when no local Antigravity language server
  is running, with closed stdin, process-tree cleanup, and negative caching after failed cold starts.
- Made Claude Code authentication strictly read-only so the extension no longer exchanges the CLI's shared refresh token or leaves `.credentials.json` with a stale rotated token.

## 0.1.7

- Added provider-specific Codex, Claude, GitHub Copilot, and Gemini icons to Status Bar readings.
- Added side-by-side session and weekly percentages, segmented quota meters, the last-updated time, and Open/Refresh actions to the Status Bar hover card.

## 0.1.6

- Applied the general Providers order to selected Status Bar items instead of rebuilding them in a fixed order.

## 0.1.5

- Organized the Settings UI into General, Status Bar, and Usage Levels sections.

## 0.1.4

- Added native Settings UI checkboxes for choosing each Status Bar provider.
- Retained the earlier array and single-value setting as a hidden compatibility fallback.

## 0.1.3

- Changed reset countdowns of one day or longer to use days and hours instead of large hour and minute values.

## 0.1.2

- Added multi-provider Status Bar selection, with one compact item per selected provider.
- Kept existing single-provider settings compatible during upgrades.

## 0.1.1

- Fixed the Activity Bar and view icons rendering as a solid white square by using a dedicated monochrome, theme-tinted quota dial.

## 0.1.0

- Added a persistent UsageAI webview view and Status Bar summary.
- Added pure TypeScript clients for Codex, Claude Code, GitHub Copilot, Gemini CLI, and local Antigravity quota probing.
- Added per-provider exponential backoff, throttle hints, stale snapshot preservation, and cached last readings.
- Added strict webview CSP, bounded credential/HTTP input, redirect blocking, minimal child environments, and PID-bound Antigravity probing.
- Added parser, credential-normalization, model, and refresh-orchestration tests.
