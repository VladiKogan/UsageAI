using UsageAI.Models;

namespace UsageAI.Services;

internal enum AccountNoticeKind
{
    /// <summary>The first scan found more than one login of a provider: Keep all / Choose….</summary>
    FoundSeveral,

    /// <summary>A later scan found a login that waits for Show / Ignore.</summary>
    NewAccount,

    /// <summary>A known folder is now signed in to someone else.</summary>
    IdentityChanged,
}

/// <summary>
/// A banner the popup shows until it is answered. An <see cref="AccountNoticeKind.IdentityChanged"/>
/// one also goes once its folder is signed back in to <see cref="Previous"/>, which the identity
/// hashes tell.
/// </summary>
internal sealed record AccountNotice(
    AccountNoticeKind Kind,
    string ProviderId,
    string Message,
    string? UnitKey = null,
    string? Previous = null,
    string? PreviousIdentity = null,
    string? Identity = null,
    bool NamesEmail = false);

/// <summary>What adding a login folder came to.</summary>
internal sealed record AccountAddResult(string? UnitKey, string? Problem)
{
    public bool Added => UnitKey is not null && Problem is null;
}

/// <summary>
/// Keeps <see cref="AppSettings.Accounts"/> in step with the login folders on disk: scans the
/// profile when due, adds folders the user chooses, removes accounts, and queues the banners that
/// tell the user about any of it. It never reads or writes a credential itself.
/// </summary>
internal sealed class AccountManager
{
    private readonly AppSettings _settings;
    private readonly string _userProfile;
    private readonly Func<string, string> _defaultFolder;
    private readonly Func<ProviderAccount, IUsageClient> _createClient;
    private readonly Func<IReadOnlyList<FoundLogin>> _inheritedLogins;
    private readonly List<AccountNotice> _notices = new();

    /// <summary>Each repeat's credential-file write time when it was last checked, so a tick reads only what changed.</summary>
    private readonly Dictionary<string, DateTime> _repeatStamps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _shownIdentities = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When each repeat without a credential file last had its profile's write time read.</summary>
    private readonly Dictionary<string, DateTimeOffset> _repeatFallbackCheckedAt = new(StringComparer.OrdinalIgnoreCase);

    private static readonly TimeSpan RepeatFallbackInterval = TimeSpan.FromMinutes(1);

    /// <summary>What <see cref="File.GetLastWriteTimeUtc(string)"/> answers for a file that does not exist.</summary>
    private static readonly DateTime FileMissing = DateTime.FromFileTimeUtc(0);

    private static DateTime WriteTime(string file)
    {
        try
        {
            return File.GetLastWriteTimeUtc(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return FileMissing;
        }
    }

    public AccountManager(
        AppSettings settings,
        string? userProfile = null,
        Func<string, string>? defaultFolder = null,
        Func<ProviderAccount, IUsageClient>? createClient = null,
        Func<IReadOnlyList<FoundLogin>>? inheritedLogins = null)
    {
        _settings = settings;
        _userProfile = userProfile ?? AccountDiscovery.UserProfile();
        _defaultFolder = defaultFolder ?? (providerId => AccountDiscovery.DefaultFolder(providerId, _userProfile));
        _createClient = createClient ?? CreateClient;
        _inheritedLogins = inheritedLogins ?? (() => AccountDiscovery.InheritedLogins(_userProfile));

        // Accounts still waiting for an answer get their banner again after a restart.
        foreach (var pending in _settings.Accounts.Where(account => account.Pending))
        {
            _notices.Add(NewAccountNotice(pending));
        }
    }

    /// <summary>Raised when the account list changed, so the clients are rebuilt.</summary>
    public event EventHandler? AccountsChanged;

    /// <summary>Raised when the banners changed.</summary>
    public event EventHandler? NoticesChanged;

    public IReadOnlyList<AccountNotice> Notices => _notices;

    /// <summary>Writes terminal commands for login folders; null where they are not offered (previews, diagnostics).</summary>
    public TerminalCommands? Terminal { get; init; }

    public string UserProfile => _userProfile;

    public string DefaultFolder(string providerId) => _defaultFolder(providerId);

    /// <summary>
    /// Records a repeat's folder signed in to someone else, as a reading would: the tray app routes
    /// it through <see cref="UsageRefreshService.RecordIdentity"/>, which sets the history aside and
    /// announces the change. Without it the account's identity is only updated.
    /// </summary>
    public Action<string, AccountIdentity>? RecordIdentity { get; set; }

    /// <summary>The provider's default clients followed by one client per extra account folder.</summary>
    public IReadOnlyList<IUsageClient> CreateClients(IEnumerable<IUsageClient> defaultClients) =>
        defaultClients
            .Concat(_settings.Accounts
                .Where(account => !account.IsDefault && account.Path is not null && account.DuplicateOf is null)
                .OrderBy(account => account.Order)
                .Select(_createClient))
            .ToArray();

    private static IUsageClient CreateClient(ProviderAccount account) =>
        account.ProviderId.Equals(AccountDiscovery.ClaudeProviderId, StringComparison.OrdinalIgnoreCase)
            ? new ClaudeCodeUsageClient(account.Path!)
            : new CodexUsageClient(account.Path!);

    /// <summary>Scans when automatic scanning is on and a day has passed since the last scan.</summary>
    public bool ScanIfDue(DateTimeOffset nowUtc)
    {
        if (!_settings.FindAccountsAutomatically && _settings.AccountsInitialized)
        {
            return false;
        }

        if (_settings.AccountsInitialized && !UpdateChecker.IsCheckDue(_settings.LastAccountScanUtc, nowUtc))
        {
            return false;
        }

        Scan(nowUtc);
        return true;
    }

    /// <summary>
    /// Lists the profile once for <c>.claude…</c> / <c>.codex…</c> login folders and adds the new
    /// ones, which wait for Show / Ignore unless the user turned that off. The first scan asks too:
    /// reading a login can start the provider's CLI on that folder's own configuration, so a folder
    /// that merely appeared in the profile (an extracted archive, a restored backup) is never read
    /// before the user has said it is theirs. Only a folder an inherited variable names shows at
    /// once on the first run. Whatever the first scan showed without asking is named in one banner
    /// per provider that has several.
    /// With automatic scanning off, only an inherited folder is offered, plus the first-run bookkeeping.
    /// </summary>
    public int Scan(DateTimeOffset nowUtc)
    {
        var firstRun = !_settings.AccountsInitialized;
        var added = new List<ProviderAccount>();
        var excluded = AccountDiscovery.MultiAccountProviders.Select(_defaultFolder).ToArray();
        // A folder an inherited CLAUDE_CONFIG_DIR / CODEX_HOME names is found like any other login
        // folder (the main tile always reads the standard folder). It is offered even with the
        // profile listing off, since the variable itself names it.
        var inherited = _inheritedLogins();
        var found = (_settings.FindAccountsAutomatically
                ? AccountDiscovery.Scan(_userProfile, excluded)
                : Array.Empty<FoundLogin>())
            .Concat(inherited)
            .DistinctBy(login => login.Folder, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (var login in found)
        {
            var key = ProviderKey.Compose(login.ProviderId, ProviderKey.AccountIdFor(login.Folder));
            if (_settings.FindAccount(key) is not null ||
                _settings.ForgottenAccounts.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var identity = AccountDiscovery.ReadIdentity(login.ProviderId, login.Folder, _userProfile);
            var account = new ProviderAccount
            {
                Id = ProviderKey.AccountIdFor(login.Folder),
                ProviderId = login.ProviderId,
                Source = AccountSource.Found,
                Path = login.Folder,
                Order = _settings.NextAccountOrder(login.ProviderId),
                Identity = identity?.Hash,
                Email = identity?.Email,
                Organization = identity?.OrganizationName,
                IdentitySinceUtc = identity is null ? null : nowUtc.ToUniversalTime(),
            };
            account.DuplicateOf = DuplicateOf(login.ProviderId, identity, exceptKey: key);
            // On the first run a folder the user's own CLAUDE_CONFIG_DIR / CODEX_HOME names is theirs
            // by that variable and shows at once. A folder only found in the profile listing never
            // does: it waits for an answer on the first scan as on every later one.
            var namedByVariable = firstRun && inherited.Any(named =>
                named.Folder.Equals(login.Folder, StringComparison.OrdinalIgnoreCase));
            account.Pending = _settings.AskBeforeShowingNewAccounts && account.DuplicateOf is null && !namedByVariable;
            _settings.Accounts.Add(account);
            added.Add(account);
        }

        foreach (var account in added.Where(account => account.Pending))
        {
            _notices.Add(NewAccountNotice(account));
        }

        if (firstRun)
        {
            foreach (var provider in added
                         .Where(account => account.DuplicateOf is null && !account.Pending)
                         .GroupBy(account => account.ProviderId, StringComparer.OrdinalIgnoreCase))
            {
                var labels = new List<string>();
                if (DefaultHasLogin(provider.Key))
                {
                    labels.Add(DefaultLabel(provider.Key));
                }

                labels.AddRange(provider.Select(account => account.DisplayLabel));
                if (labels.Count > 1)
                {
                    _notices.Add(new AccountNotice(
                        AccountNoticeKind.FoundSeveral,
                        provider.Key,
                        $"Found {labels.Count} {AccountDiscovery.ProviderName(provider.Key)} accounts: {string.Join(", ", labels)}"));
                }
            }
        }

        var duplicatesChanged = RecheckDuplicates();
        RefreshTerminalCommands(findUserCommands: true);
        _settings.AccountsInitialized = true;
        _settings.LastAccountScanUtc = nowUtc.ToUniversalTime();
        _settings.Save();
        WriteCreatedLoginsList();
        if (added.Count > 0 || duplicatesChanged)
        {
            AccountsChanged?.Invoke(this, EventArgs.Empty);
        }

        NoticesChanged?.Invoke(this, EventArgs.Empty);
        return added.Count;
    }

    /// <summary>
    /// The one-time move for a login that was the main one only because UsageAI inherited
    /// <c>CLAUDE_CONFIG_DIR</c> / <c>CODEX_HOME</c>. The main login now always reads the standard
    /// folder, so when the main slot's saved person is the one in the inherited folder (and not the
    /// one in the standard folder), that folder's account (created here when there is none) takes
    /// the slot's label, alerts, place, visibility, tray and popup choices, and — through
    /// <paramref name="moveRecords"/> — its history, alert memory and cached reading. Without the
    /// move the next refresh would see a different person in the slot and clear all of it. An
    /// existing account for the folder was the slot's repeat, so the slot's records merge into it
    /// and it is shown again; a folder the user forgot comes back too, since the slot is how they
    /// were watching it. Runs at startup, before any refresh. Returns the keys it created.
    /// </summary>
    public IReadOnlyList<string> MigrateInheritedMainLogins(Action<string, string?> moveRecords)
    {
        var created = new List<string>();
        var changed = false;
        foreach (var login in _inheritedLogins())
        {
            var mainKey = login.ProviderId;
            if (_settings.FindAccount(mainKey) is not { Identity: { } savedIdentity } main ||
                AccountDiscovery.ReadIdentity(login.ProviderId, login.Folder, _userProfile)?.Hash != savedIdentity ||
                AccountDiscovery.ReadIdentity(login.ProviderId, _defaultFolder(login.ProviderId), _userProfile)?.Hash == savedIdentity)
            {
                continue;
            }

            var accountId = ProviderKey.AccountIdFor(login.Folder);
            var accountKey = ProviderKey.Compose(login.ProviderId, accountId);
            if (_settings.FindAccount(accountKey) is not { } account)
            {
                account = new ProviderAccount
                {
                    Id = accountId,
                    ProviderId = login.ProviderId,
                    Source = AccountSource.Found,
                    Path = login.Folder,
                };
                _settings.Accounts.Add(account);
                created.Add(accountKey);
            }

            _settings.ForgottenAccounts = _settings.ForgottenAccounts
                .Where(key => !key.Equals(accountKey, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            _notices.RemoveAll(notice => accountKey.Equals(notice.UnitKey, StringComparison.OrdinalIgnoreCase));
            account.Label = main.Label ?? account.Label;
            account.Hidden = main.Hidden;
            account.Pending = false;
            account.DuplicateOf = null;
            account.Alerts = main.Alerts;
            account.Identity = main.Identity;
            account.Email = main.Email ?? account.Email;
            account.Organization = main.Organization ?? account.Organization;
            account.IdentitySinceUtc = main.IdentitySinceUtc;

            // The login keeps the slot's place; the slot itself, now a different login, goes last.
            account.Order = main.Order;
            main.Order = _settings.NextAccountOrder(login.ProviderId);
            _settings.UnitOrder = _settings.UnitOrder
                .Where(key => !string.Equals(key, accountKey, StringComparison.OrdinalIgnoreCase))
                .Select(key => string.Equals(key, mainKey, StringComparison.OrdinalIgnoreCase) ? accountKey : key)
                .ToArray();
            if (string.Equals(_settings.TrayProviderId, mainKey, StringComparison.OrdinalIgnoreCase))
            {
                _settings.TrayProviderId = accountKey;
            }

            if (_settings.PopupMetricGroups.Remove(mainKey, out var group))
            {
                _settings.PopupMetricGroups[accountKey] = group;
            }

            moveRecords(mainKey, accountKey);

            // The slot now starts afresh on the standard folder: its first reading is recorded
            // silently. With no login there it stays out of view until one appears
            // (RevealSignedInMainLogins).
            main.Identity = null;
            main.Email = null;
            main.Organization = null;
            main.IdentitySinceUtc = null;
            main.DuplicateOf = null;
            main.Label = null;
            main.Hidden = !DefaultHasLogin(login.ProviderId);
            main.HiddenUntilSignedIn = main.Hidden;
            changed = true;
        }

        if (changed)
        {
            RecheckDuplicates();
            _settings.Save();
        }

        return created;
    }

    /// <summary>
    /// Shows a main login the migration hid for having no login in the standard folder, once one
    /// appears there. Checked on every tick, but it reads the disk only for such a slot. Returns
    /// whether any was shown.
    /// </summary>
    public bool RevealSignedInMainLogins()
    {
        var revealed = false;
        foreach (var main in _settings.Accounts.Where(account => account.IsDefault && account.HiddenUntilSignedIn).ToArray())
        {
            if (DefaultHasLogin(main.ProviderId))
            {
                main.Hidden = false;
                main.HiddenUntilSignedIn = false;
                revealed = true;
            }
        }

        if (revealed)
        {
            Commit();
        }

        return revealed;
    }

    /// <summary>
    /// Whether UsageAI inherited a <c>CLAUDE_CONFIG_DIR</c> / <c>CODEX_HOME</c> login it has no
    /// account for yet. Startup scans for it even with automatic finding off, since the variable
    /// itself names the folder.
    /// </summary>
    public bool HasUnknownInheritedLogin() => _inheritedLogins().Any(login =>
    {
        var key = ProviderKey.Compose(login.ProviderId, ProviderKey.AccountIdFor(login.Folder));
        return _settings.FindAccount(key) is null &&
               !_settings.ForgottenAccounts.Contains(key, StringComparer.OrdinalIgnoreCase);
    });

    /// <summary>
    /// The record mover the tray app uses: history, alert memory and the cached reading move to
    /// <paramref name="newProviderKey"/>, merging with any it has, or are dropped when it is null.
    /// </summary>
    public static void MoveStoredRecords(string providerKey, string? newProviderKey)
    {
        UsageHistoryStore.RenameProvider(providerKey, newProviderKey);
        NotificationCoordinator.RenameInFile(AppPaths.AlertStateFile, providerKey, newProviderKey);
        SnapshotCache.RenameProvider(providerKey, newProviderKey);
    }

    /// <summary>
    /// Brings every account's terminal command up to date, on the same startup and daily tick as the
    /// scan. A command that starts the CLI bundled in an editor extension names that extension's
    /// version folder, which an update deletes; this points it at the copy installed now.
    /// <para>
    /// With <paramref name="findUserCommands"/>, as an account scan asks, it also looks on the
    /// PATH for the user's own commands. Startup with automatic finding off leaves that out, so
    /// turning finding off also stops UsageAI reading the PATH's scripts. The caller saves.
    /// </para>
    /// </summary>
    public int RefreshTerminalCommands(bool findUserCommands = false)
    {
        if (Terminal is null)
        {
            return 0;
        }

        if (findUserCommands)
        {
            FindUserCommands(Terminal);
        }

        return _settings.Accounts
            .Where(account => account is { IsDefault: false, Command: not null, Path: not null })
            .Count(account => Terminal.Refresh(account.ProviderId, account.Path!, account.Command!));
    }

    /// <summary>How many of the user's own commands are kept per account.</summary>
    public const int MaxUserCommands = 8;

    /// <summary>
    /// Records, for each account, the commands the user made for its folder outside UsageAI, so
    /// Settings shows them. The shortest name comes first, as the plain one (<c>claude-work</c>
    /// before <c>claude-work-api</c>).
    /// </summary>
    private void FindUserCommands(TerminalCommands terminal)
    {
        var found = terminal.FindUserCommands();
        foreach (var account in _settings.Accounts.Where(account => account is { IsDefault: false, Path: not null }))
        {
            var files = found
                .Where(command =>
                    command.ProviderId.Equals(account.ProviderId, StringComparison.OrdinalIgnoreCase) &&
                    command.Folder.Equals(account.Path, StringComparison.OrdinalIgnoreCase))
                .OrderBy(command => command.Name.Length)
                .ThenBy(command => command.Name, StringComparer.OrdinalIgnoreCase)
                .Select(command => command.File)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(MaxUserCommands)
                .ToArray();
            if (!files.SequenceEqual(account.UserCommands, StringComparer.OrdinalIgnoreCase))
            {
                account.UserCommands = files;
            }
        }
    }

    /// <summary>
    /// Adds a login folder the user chose, or one "Sign in to another account" just signed in to.
    /// A folder whose person is already shown is refused with the label that shows it.
    /// </summary>
    public AccountAddResult AddFolder(string providerId, string folder, AccountSource source, string? label)
    {
        if (AccountDiscovery.ExistingLoginProblem(providerId, folder) is { } problem)
        {
            return new AccountAddResult(null, problem);
        }

        var path = ProviderKey.NormalizeFolder(folder);
        if (path.Equals(_defaultFolder(providerId), StringComparison.OrdinalIgnoreCase))
        {
            return new AccountAddResult(null, $"Already shown as {DefaultLabel(providerId)}: that is {AccountDiscovery.ProviderName(providerId)}'s standard folder.");
        }

        var key = ProviderKey.Compose(providerId, ProviderKey.AccountIdFor(path));
        var identity = AccountDiscovery.ReadIdentity(providerId, path, _userProfile);
        if (_settings.FindAccount(key) is { } existing)
        {
            if (!existing.Hidden && !existing.Pending && existing.DuplicateOf is null)
            {
                return new AccountAddResult(null, $"Already shown as {existing.DisplayLabel}.");
            }

            if (DuplicateOf(providerId, identity, exceptKey: key) is { } shownAs)
            {
                return new AccountAddResult(null, $"Already shown as {shownAs}.");
            }

            existing.Hidden = false;
            existing.Pending = false;
            existing.DuplicateOf = null;
            existing.Label = string.IsNullOrWhiteSpace(label) ? existing.Label : label.Trim();
            _notices.RemoveAll(notice => key.Equals(notice.UnitKey, StringComparison.OrdinalIgnoreCase));
            Commit();
            return new AccountAddResult(key, null);
        }

        if (DuplicateOf(providerId, identity, exceptKey: key) is { } duplicate)
        {
            return new AccountAddResult(null, $"Already shown as {duplicate}.");
        }

        _settings.ForgottenAccounts = _settings.ForgottenAccounts
            .Where(id => !id.Equals(key, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        _settings.Accounts.Add(new ProviderAccount
        {
            Id = ProviderKey.AccountIdFor(path),
            ProviderId = providerId.ToLowerInvariant(),
            Source = source,
            Path = path,
            Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim(),
            Order = _settings.NextAccountOrder(providerId),
            Identity = identity?.Hash,
            Email = identity?.Email,
            Organization = identity?.OrganizationName,
            IdentitySinceUtc = identity is null ? null : DateTimeOffset.UtcNow,
        });
        Commit();
        return new AccountAddResult(key, null);
    }

    /// <summary>
    /// Removes an account. A folder UsageAI created is deleted with it (the caller confirms first);
    /// any other folder is only forgotten and never touched. The default login cannot be removed.
    /// </summary>
    public string? Remove(string unitKey, bool deleteCreatedFolder)
    {
        if (_settings.FindAccount(unitKey) is not { IsDefault: false } account)
        {
            return $"The login in {AccountDiscovery.DisplayFolder(_defaultFolder(ProviderKey.ProviderOf(unitKey)), _userProfile)} is always read; hide it instead.";
        }

        if (account.Source == AccountSource.Created && deleteCreatedFolder && account.Path is { } path && Directory.Exists(path))
        {
            try
            {
                Directory.Delete(path, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return $"UsageAI could not delete {path}. Close any program using it, then try again.";
            }
        }

        _settings.Accounts.Remove(account);
        // Its popup-ring choice goes with it; a later account never inherits a removed one's key.
        _settings.SetPopupMetricGroup(unitKey, null);
        if (account.Command is { } command)
        {
            Terminal?.Remove(command);
        }

        // Whatever its source, a folder still on disk would be offered again by the next scan if it
        // matches the naming rule, so it is remembered as forgotten until added by hand again.
        if (account.Path is { } remaining && Directory.Exists(remaining))
        {
            Forget(unitKey);
        }

        _notices.RemoveAll(notice => unitKey.Equals(notice.UnitKey, StringComparison.OrdinalIgnoreCase));
        Commit();
        return null;
    }

    /// <summary>Remembers a forgotten key, newest last, dropping the oldest beyond the cap.</summary>
    private void Forget(string unitKey)
    {
        var kept = _settings.ForgottenAccounts
            .Where(id => !id.Equals(unitKey, StringComparison.OrdinalIgnoreCase))
            .Append(unitKey)
            .ToArray();
        _settings.ForgottenAccounts = kept.Length > AppSettings.MaxForgottenAccounts
            ? kept[^AppSettings.MaxForgottenAccounts..]
            : kept;
    }

    /// <summary>
    /// Works out again which accounts repeat a person already shown. The folder that has had a
    /// person longest keeps them (<see cref="ProviderAccount.IdentitySinceUtc"/>); with no switch
    /// to tell them apart the default login comes first, then the provider's accounts in order. So
    /// when one folder is signed in to someone another account already shows, the folder that
    /// switched is the repeat, the main login included, and the account that did not change keeps
    /// its tile. A duplicate is never read, so its folder's identity is read again here: when the
    /// account it repeated is removed or signs in to someone else, it stops being one.
    /// <para>
    /// A found folder that stops being a duplicate waits for Show / Ignore before it is read, like
    /// any other found folder: it may never have been asked about, because a repeat has nothing to
    /// answer. And an account still waiting for its answer is never the one another repeats, or
    /// two unanswered folders of one made-up person would leave the second with no question at all.
    /// </para>
    /// Returns true when anything changed.
    /// </summary>
    public bool RecheckDuplicates()
    {
        var changed = false;
        foreach (var providerId in AccountDiscovery.MultiAccountProviders)
        {
            var accounts = _settings.Accounts
                .Where(account => account.ProviderId.Equals(providerId, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            foreach (var account in accounts.Where(account => account.DuplicateOf is not null))
            {
                RereadIdentity(account, account.Path ?? _defaultFolder(providerId));
            }

            var main = accounts.FirstOrDefault(account => account.IsDefault);
            var mainHash = main?.Identity ??
                           AccountDiscovery.ReadIdentity(providerId, _defaultFolder(providerId), _userProfile)?.Hash;
            var seen = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var account in accounts
                         .Where(account => !account.IsDefault)
                         .Append(main)
                         // Answered accounts first, so one still waiting repeats them and never the
                         // reverse; then whoever had the person first; then the main login.
                         .OrderBy(account => account?.Pending == true)
                         .ThenBy(account => account?.IdentitySinceUtc ?? DateTimeOffset.MinValue)
                         .ThenBy(account => account?.IsDefault != false ? 0 : 1)
                         .ThenBy(account => account?.Order ?? 0)
                         .ToArray())
            {
                if (account?.IsDefault != false)
                {
                    // The main login is always polled while shown, so it is only ever a repeat here,
                    // never waiting for an answer.
                    string? mainRepeats = null;
                    if (mainHash is { } mainKnown && !seen.TryGetValue(mainKnown, out mainRepeats))
                    {
                        seen[mainKnown] = DefaultLabel(providerId);
                    }

                    if (account is not null && account.DuplicateOf != mainRepeats)
                    {
                        account.DuplicateOf = mainRepeats;
                        changed = true;
                    }

                    continue;
                }

                string? duplicateOf = null;
                var repeats = account.Identity is { } known && seen.TryGetValue(known, out duplicateOf);
                // A found folder that has just stopped repeating someone waits for its answer
                // before anything else can repeat it.
                var waits = !repeats && account.DuplicateOf is not null && WaitsForAnswer(account);
                if (!repeats && !waits && !account.Pending && account.Identity is { } hash)
                {
                    seen[hash] = account.DisplayLabel;
                }

                if (account.DuplicateOf == duplicateOf)
                {
                    continue;
                }

                account.DuplicateOf = duplicateOf;
                if (duplicateOf is not null && account.Pending)
                {
                    // Nothing to answer for a person already shown.
                    account.Pending = false;
                    _notices.RemoveAll(notice => account.UnitKey.Equals(notice.UnitKey, StringComparison.OrdinalIgnoreCase));
                }
                else if (waits)
                {
                    account.Pending = true;
                    _notices.RemoveAll(notice =>
                        notice.Kind == AccountNoticeKind.NewAccount &&
                        account.UnitKey.Equals(notice.UnitKey, StringComparison.OrdinalIgnoreCase));
                    _notices.Add(NewAccountNotice(account));
                }

                changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// Whether an account that has just stopped repeating another must be asked about before it is
    /// read. Only a folder the scan found: one the user added or created is theirs by that choice,
    /// and a hidden one is not read anyway.
    /// </summary>
    private bool WaitsForAnswer(ProviderAccount account) =>
        _settings.AskBeforeShowingNewAccounts &&
        account is { Source: AccountSource.Found, Hidden: false, Pending: false };

    /// <summary>Points an account whose folder moved at its new location.</summary>
    public AccountAddResult Locate(string unitKey, string folder)
    {
        if (_settings.FindAccount(unitKey) is not { IsDefault: false } account)
        {
            return new AccountAddResult(null, "Only an account read from its own folder can be located.");
        }

        var source = account.Source == AccountSource.Created ? AccountSource.Created : AccountSource.Added;
        var label = account.Label;
        _settings.Accounts.Remove(account);
        var result = AddFolder(account.ProviderId, folder, source, label);
        if (!result.Added)
        {
            _settings.Accounts.Add(account);
            return result;
        }

        // A banner about the old folder has no account left to act on.
        if (!unitKey.Equals(result.UnitKey, StringComparison.OrdinalIgnoreCase) &&
            _notices.RemoveAll(notice => unitKey.Equals(notice.UnitKey, StringComparison.OrdinalIgnoreCase)) > 0)
        {
            NoticesChanged?.Invoke(this, EventArgs.Empty);
        }

        // The account's terminal command follows it to the new folder, or goes when it cannot.
        // The account has moved either way; a command that could not follow is said, not dropped silently.
        if (account.Command is { } command && _settings.FindAccount(result.UnitKey!) is { Path: { } path } moved)
        {
            var rewritten = Terminal?.Create(moved.ProviderId, path, command, previous: command);
            if (rewritten is { Succeeded: true })
            {
                moved.Command = command;
            }
            else
            {
                Terminal?.Remove(command);
            }

            _settings.Save();
            if (rewritten is { Problem: { } problem })
            {
                return new AccountAddResult(result.UnitKey, $"The account now reads {path}, but its terminal command {command} was deleted. {problem}");
            }
        }

        return result;
    }

    /// <summary>
    /// Gives a login folder a terminal command, such as <c>claude-work</c>, replacing the one it had;
    /// an empty name removes it. Applies at once, like adding or removing an account.
    /// </summary>
    public TerminalCommandResult SetTerminalCommand(string unitKey, string? name)
    {
        if (Terminal is null)
        {
            return new TerminalCommandResult(null, "Terminal commands are not available here.");
        }

        if (_settings.FindAccount(unitKey) is not { IsDefault: false, Path: { } folder } account)
        {
            return new TerminalCommandResult(null, "The standard folder's login already starts with the provider's own command (claude or codex).");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            if (account.Command is { } old)
            {
                Terminal.Remove(old);
                account.Command = null;
                _settings.Save();
            }

            return new TerminalCommandResult(null, null);
        }

        name = name.Trim();
        if (_settings.Accounts.FirstOrDefault(other =>
                !ReferenceEquals(other, account) &&
                name.Equals(other.Command, StringComparison.OrdinalIgnoreCase)) is { } taken)
        {
            return new TerminalCommandResult(null, $"{taken.DisplayLabel} already uses {name}. Choose another name.");
        }

        var result = Terminal.Create(account.ProviderId, folder, name, account.Command);
        if (result.Succeeded)
        {
            account.Command = result.Command;
            _settings.Save();
        }

        return result;
    }

    /// <summary>Show (true) or Ignore (false) for an account waiting on its banner.</summary>
    public void AnswerNewAccount(string unitKey, bool show)
    {
        if (_settings.FindAccount(unitKey) is { } account)
        {
            account.Pending = false;
            account.Hidden = !show;
            account.HiddenUntilSignedIn = false;
        }

        _notices.RemoveAll(notice => unitKey.Equals(notice.UnitKey, StringComparison.OrdinalIgnoreCase));
        Commit();
    }

    public void Dismiss(AccountNotice notice)
    {
        if (notice.Kind == AccountNoticeKind.NewAccount && notice.UnitKey is { } key)
        {
            AnswerNewAccount(key, show: false);
            return;
        }

        _notices.Remove(notice);
        NoticesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Queues the banner for a folder now signed in to someone else and returns its text, which the
    /// tray also shows as a notification. When the new person is one another account already shows,
    /// the folder becomes that account's repeat and the banner says so.
    /// <para>
    /// While an earlier banner for the folder is unanswered, the person it named is still the one
    /// to go back to: signing in to them removes the banner and returns null, since nothing is left
    /// to tell, and signing in to a third person keeps offering them.
    /// </para>
    /// </summary>
    public string? NotifyIdentityChanged(
        string unitKey,
        string? previous,
        string current,
        string? previousIdentity = null,
        AccountIdentity? identity = null)
    {
        // The person who left may have been the one another folder repeated, or the new one may
        // repeat an account already shown.
        var duplicatesChanged = RecheckDuplicates();
        var providerId = ProviderKey.ProviderOf(unitKey);
        var name = AccountDiscovery.ProviderName(providerId);
        var account = _settings.FindAccount(unitKey);
        if (_notices.Find(notice => IsIdentityNotice(notice, unitKey)) is { Previous: not null } unanswered)
        {
            (previous, previousIdentity) = (unanswered.Previous, unanswered.PreviousIdentity);
        }

        _notices.RemoveAll(notice => IsIdentityNotice(notice, unitKey));
        if (identity is not null && identity.IsPerson(previousIdentity))
        {
            AnnounceNotices(duplicatesChanged);
            return null;
        }

        var folder = ProviderKey.IsDefault(unitKey) ? _defaultFolder(providerId) : account?.Path;
        var which = $"The {name} login in {(folder is null ? "its folder" : AccountDiscovery.DisplayFolder(folder, _userProfile))}";
        var was = previous is null ? string.Empty : $" (was {previous})";
        var message = account?.DuplicateOf is { } shownAs
            ? $"{which} is now signed in to {current}{was}, the account {shownAs} already shows, so it is hidden."
            : $"{which} is now signed in to {current}{was}.";
        _notices.Add(new AccountNotice(
            AccountNoticeKind.IdentityChanged,
            providerId,
            message,
            unitKey,
            previous,
            previousIdentity,
            identity?.Hash,
            NamesEmail: identity?.Email is not null));
        AnnounceNotices(duplicatesChanged);
        return message;
    }

    /// <summary>
    /// A folder's person was read more accurately (see <see cref="AccountIdentity.Corrects"/>), which
    /// is no switch. Claude's profile can keep naming the person who left for a while after a sign-in,
    /// so signing back in may arrive this way: the banner goes when it no longer names who is there.
    /// One that knew only the organisation still does once the email is known.
    /// </summary>
    public void IdentityCorrected(string unitKey, AccountIdentity identity)
    {
        if (_notices.RemoveAll(notice =>
                IsIdentityNotice(notice, unitKey) &&
                notice.Identity is { } announced &&
                identity.Hash != announced &&
                (notice.NamesEmail || identity.IsPerson(notice.PreviousIdentity))) > 0)
        {
            NoticesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Reads who a folder holds right after its sign-in window closed. A poll learns that only when
    /// its usage request succeeds, reads the account at all, and finds the credential file rewritten
    /// (Claude's token can live in Credential Manager), and the banner must not wait for any of them.
    /// A found repeat was never announced; <see cref="RecheckRepeatedLogins"/> reads it silently.
    /// </summary>
    public void ReadAfterSignIn(string unitKey)
    {
        var providerId = ProviderKey.ProviderOf(unitKey);
        var account = _settings.FindAccount(unitKey);
        var folder = ProviderKey.IsDefault(unitKey) ? _defaultFolder(providerId) : account?.Path;
        if (AccountDiscovery.SupportsAccounts(providerId) &&
            folder is not null &&
            account is not { Source: AccountSource.Found, DuplicateOf: not null } &&
            AccountDiscovery.ReadIdentity(providerId, folder, _userProfile) is { } identity)
        {
            RecordIdentity?.Invoke(unitKey, identity);
        }
    }

    private static bool IsIdentityNotice(AccountNotice notice, string unitKey) =>
        notice.Kind == AccountNoticeKind.IdentityChanged &&
        unitKey.Equals(notice.UnitKey, StringComparison.OrdinalIgnoreCase);

    private void AnnounceNotices(bool accountsChanged)
    {
        if (accountsChanged)
        {
            Commit();
            return;
        }

        NoticesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// "someone@example.com (Team)": the email, with the organisation when it tells two logins of one
    /// email apart. Claude names a personal organisation after the email, which adds nothing.
    /// </summary>
    public static string DescribePerson(string? email, string? organization, string fallback) =>
        email is null ? organization ?? fallback
        : string.IsNullOrWhiteSpace(organization) || organization.Contains(email, StringComparison.OrdinalIgnoreCase) ? email
        : $"{email} ({organization})";

    /// <summary>Saves a change made to the account list and rebuilds the clients.</summary>
    public void Commit()
    {
        RecheckDuplicates();
        _settings.Save();
        WriteCreatedLoginsList();
        AccountsChanged?.Invoke(this, EventArgs.Empty);
        NoticesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The folders UsageAI created, one per line, which the uninstaller offers to delete. Only
    /// these are ever offered: other login folders are the user's own.
    /// </summary>
    private void WriteCreatedLoginsList()
    {
        if (_settings.IsEphemeral)
        {
            return;
        }

        try
        {
            var created = _settings.Accounts
                .Where(account => account.Source == AccountSource.Created && account.Path is not null)
                .Select(account => account.Path!)
                .ToArray();
            var path = AppPaths.CreatedLoginsFile;
            if (created.Length == 0)
            {
                File.Delete(path);
                return;
            }

            AppPaths.WriteAllTextAtomic(path, string.Join("\r\n", created) + "\r\n");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Only the uninstaller's offer depends on this list.
        }
    }

    /// <summary>The label of an account already shown for the same person, or null.</summary>
    private string? DuplicateOf(string providerId, AccountIdentity? identity, string exceptKey)
    {
        if (identity is null)
        {
            return null;
        }

        var hash = identity.Hash;
        if (!exceptKey.Equals(providerId, StringComparison.OrdinalIgnoreCase) &&
            _settings.FindAccount(providerId)?.DuplicateOf is null &&
            DefaultIdentityHash(providerId) == hash)
        {
            return DefaultLabel(providerId);
        }

        return _settings.Accounts
            .Where(account => !account.IsDefault &&
                              account.ProviderId.Equals(providerId, StringComparison.OrdinalIgnoreCase) &&
                              !account.UnitKey.Equals(exceptKey, StringComparison.OrdinalIgnoreCase) &&
                              !account.Pending &&
                              account.DuplicateOf is null &&
                              account.Identity == hash)
            .Select(account => account.DisplayLabel)
            .FirstOrDefault();
    }

    /// <summary>
    /// Reads a repeat's folder again. A different person there goes through
    /// <see cref="RecordIdentity"/>, as a reading would, for a folder the user has seen: the main
    /// login, or one they added or created. A folder the scan found as a repeat was never shown or
    /// asked about, so its change is recorded silently. The same person only refreshes the names.
    /// </summary>
    private void RereadIdentity(ProviderAccount account, string folder)
    {
        if (AccountDiscovery.ReadIdentity(account.ProviderId, folder, _userProfile) is not { } fresh)
        {
            return;
        }

        if (fresh.Hash != account.Identity && account.Identity is not null &&
            account.Source != AccountSource.Found && RecordIdentity is { } record)
        {
            record(account.UnitKey, fresh);
        }
        else if (fresh.Hash != account.Identity)
        {
            account.IdentitySinceUtc = account.Identity is null || fresh.Corrects(account.Identity)
                ? account.IdentitySinceUtc
                : DateTimeOffset.UtcNow;
            account.Identity = fresh.Hash;
            // Silent, but a banner from when the folder switched must not outlive who it named.
            IdentityCorrected(account.UnitKey, fresh);
        }

        account.Email = fresh.Email;
        account.Organization = fresh.OrganizationName;
    }

    /// <summary>
    /// Re-checks the repeats whose login was written since the last tick. A repeat is never polled,
    /// so this is how a folder signed back in to its own person (or the account it repeated signing
    /// out) shows again without waiting for the daily scan. It reads only a file's write time unless
    /// that changed. Returns whether the account list changed.
    /// </summary>
    public bool RecheckRepeatedLogins(DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var due = false;
        foreach (var account in _settings.Accounts.Where(account => account.DuplicateOf is not null).ToArray())
        {
            var folder = account.Path ?? _defaultFolder(account.ProviderId);
            var stamp = WriteTime(Path.Combine(folder, AccountDiscovery.CredentialFileName(account.ProviderId)));
            var fallback = stamp == FileMissing;
            if (fallback)
            {
                // No credential file: the main login's token can live in Credential Manager instead.
                // The profile a sign-in rewrites is written constantly too, so it is looked at no
                // more than once a minute.
                if (_repeatFallbackCheckedAt.TryGetValue(account.UnitKey, out var checkedAt) && now - checkedAt < RepeatFallbackInterval)
                {
                    continue;
                }

                _repeatFallbackCheckedAt[account.UnitKey] = now;
                stamp = WriteTime(account.ProviderId.Equals(AccountDiscovery.ClaudeProviderId, StringComparison.OrdinalIgnoreCase)
                    ? AccountDiscovery.ClaudeIdentityFile(folder, _userProfile)
                    : Path.Combine(folder, "auth.json"));
            }

            if (!_repeatStamps.TryGetValue(account.UnitKey, out var seen) || seen != stamp)
            {
                _repeatStamps[account.UnitKey] = stamp;
                due = true;
            }
        }

        // A reading can correct who a shown login is without announcing a switch
        // (AccountIdentity.Corrects); the account it was taken to repeat is due again then too.
        foreach (var account in _settings.Accounts.Where(account => account.DuplicateOf is null && account.Identity is not null))
        {
            if (_shownIdentities.TryGetValue(account.UnitKey, out var known) && known != account.Identity)
            {
                due = true;
            }

            _shownIdentities[account.UnitKey] = account.Identity!;
        }

        if (!due || !RecheckDuplicates())
        {
            return false;
        }

        Commit();
        return true;
    }

    private string? DefaultIdentityHash(string providerId) =>
        _settings.FindAccount(providerId)?.Identity ??
        AccountDiscovery.ReadIdentity(providerId, _defaultFolder(providerId), _userProfile)?.Hash;

    private string DefaultLabel(string providerId) =>
        _settings.FindAccount(providerId) is { } account && (account.Label ?? account.Email) is { } known
            ? known
            : AccountDiscovery.ReadIdentity(providerId, _defaultFolder(providerId), _userProfile)?.Email
              ?? $"the login in {AccountDiscovery.DisplayFolder(_defaultFolder(providerId), _userProfile)}";

    private bool DefaultHasLogin(string providerId) =>
        File.Exists(Path.Combine(_defaultFolder(providerId), AccountDiscovery.CredentialFileName(providerId)));

    private static AccountNotice NewAccountNotice(ProviderAccount account) => new(
        AccountNoticeKind.NewAccount,
        account.ProviderId,
        $"New {AccountDiscovery.ProviderName(account.ProviderId)} account found: {account.DisplayLabel}",
        account.UnitKey);
}
