using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Win32;
using UsageAI.Models;
using UsageAI.Services;
using UsageAI.UI;

namespace UsageAI.Tests;

internal static class Program
{
    private static readonly string[] ProviderIds = { "codex", "claude", "copilot", "gemini" };
    private static readonly int[] EphemeralBounds = { 1, 2, 3, 4 };
    private static readonly string[] PreviewDashboardArgs = { "--preview-window", "dashboard" };
    private static readonly string[] PreviewFlagFollowedByFlagArgs = { "--preview-window", "--theme", "dark" };
    private static readonly string[] TrailingThemeFlagArgs = { "--theme" };

    private static readonly (string Name, Func<Task> Run)[] Tests =
    {
        ("credential input validation", TestCredentialInputAsync),
        ("minimal child environment", TestMinimalChildEnvironmentAsync),
        ("bounded CLI output", TestBoundedCliOutputAsync),
        ("bounded HTTP JSON", TestBoundedHttpJsonAsync),
        ("bounded credential files", TestBoundedCredentialFileAsync),
        ("Claude session-key normalization", TestClaudeSessionKeyAsync),
        ("Claude organization parsing", TestClaudeOrganizationParsingAsync),
        ("Gemini credential ACL and EFS preservation", TestGeminiCredentialAclPreservationAsync),
        ("Gemini credential lost-update protection", TestGeminiCredentialLostUpdateAsync),
        ("cross-process refresh lock", TestCrossProcessLockAsync),
        ("Codex snapshot parsing", TestCodexSnapshotParsingAsync),
        ("Claude snapshot parsing", TestClaudeSnapshotParsingAsync),
        ("Copilot keeps every reported quota", TestCopilotSnapshotParsingAsync),
        ("Copilot names an individual plan from its SKU", TestCopilotPlanFromSkuAsync),
        ("Gemini snapshot parsing", TestGeminiSnapshotParsingAsync),
        ("official agy output and fallback order", TestAgyFallbackAsync),
        ("Gemini JWT claims extraction", TestGeminiJwtExtractionAsync),
        ("Antigravity candidates stay PID-bound", TestAntigravityCandidateBindingAsync),
        ("settings validation and round trip", TestSettingsAsync),
        ("settings pages fill the window and scroll only when longer", TestSettingsScrollLayoutAsync),
        ("provider order and visibility", TestProviderOrderAsync),
        ("tray provider selection, tooltip, and empty icon", TestTrayProviderSelectionAsync),
        ("tray preview steps sample providers on requested refreshes", TestTrayPreviewStagesAsync),
        ("usage history round trip", TestUsageHistoryAsync),
        ("snapshot cache round trip", TestSnapshotCacheAsync),
        ("burn-rate projection", TestForecastAsync),
        ("projection ignores a window reset", TestForecastResetAsync),
        ("alert thresholds and debouncing", TestNotificationsAsync),
        ("alert memory survives a restart and re-arms on a new window", TestAlertMemorySurvivesRestartAsync),
        ("pace and a forecast from the window itself", TestPaceAndWindowForecastAsync),
        ("release version comparison", TestUpdateComparisonAsync),
        ("dashboard metric display selection", TestMetricDisplaySelectionAsync),
        ("bundled release notes and upgrade state", TestReleaseNotesAsync),
        ("High Contrast palette and extreme DPI scale", TestHighContrastAndDpiAsync),
        ("painted tile and table text follow the monitor DPI", TestCardDpiTypographyAsync),
        ("dashboard metric mode UI and settings isolation", CoverageExpansionTests.TestDashboardMetricModeUiAsync),
        ("quota display flips presentation only", CoverageExpansionTests.TestQuotaDisplayAsync),
        ("release notes parser boundary cases", CoverageExpansionTests.TestReleaseNotesBoundariesAsync),
        ("release note bullet summaries", CoverageExpansionTests.TestReleaseNoteSummariesAsync),
        ("What's New first-interaction lifecycle", CoverageExpansionTests.TestWhatsNewLifecycleAsync),
        ("a provider update after the app is disposed is dropped", CoverageExpansionTests.TestUpdateAfterDisposeIsDroppedAsync),
        ("runtime High Contrast surface propagation", CoverageExpansionTests.TestRuntimeHighContrastAsync),
        ("owned-window extreme DPI geometry", CoverageExpansionTests.TestExtremeDpiGeometryAsync),
        ("Primary metric prioritization in tray and header", TestPrimaryMetricTrayTooltipAsync),
        ("Theme usage fill colors and tray pie icon", TestThemeUsageColorsAsync),
        ("redesign foundation: accent legibility, critical threshold, preview isolation", TestRedesignFoundationAsync),
        ("popup rings pick one model group, shortest window first", RedesignTests.TestPopupRingSelectionAsync),
        ("popup model-group setting round trip and validation", RedesignTests.TestPopupGroupSettingAsync),
        ("compact reset label and popup headline sentence", RedesignTests.TestCompactResetAndHeadlineAsync),
        ("provider tile states, indicator and actions at every DPI", RedesignTests.TestProviderTileStatesAsync),
        ("settings pins a provider's popup model group", RedesignTests.TestSettingsPopupGroupPickerAsync),
        ("ring gauge, icon buttons and themed tooltip drawing", RedesignTests.TestRingAndIconDrawingAsync),
        ("dashboard table rows, columns, forecasts and keyboard", RedesignTests.TestUsageLedgerAsync),
        ("dashboard refits its table after a DPI change until the user sizes it", RedesignTests.TestDashboardRefitsOnDpiChangeAsync),
        ("dashboard keeps focus and scroll across updates and retries one provider", RedesignTests.TestDashboardKeepsStateAcrossUpdatesAsync),
        ("settings page sections, toggles and previews", RedesignTests.TestSettingsPageAsync),
        ("prompt dialog, tray menu and ring-only tray icon", RedesignTests.TestPromptMenuAndTrayAsync),
        ("cards drag to a new order in the popup and dashboard", RedesignTests.TestCardReorderAsync),
        ("gauges ease to new values and respect reduced motion", RedesignTests.TestMotionAsync),
        ("controls measure at their window's DPI and repaint once after a rebuild", RedesignTests.TestWindowDpiAndRedrawAsync),
        ("windows stay cloaked until painted, also when the popup becomes the dashboard", RedesignTests.TestWindowsRevealOnlyWhenPaintedAsync),
        ("settings number fields draw themed spin buttons", RedesignTests.TestThemedStepperAsync),
        ("settings window resizes and remembers a size the user chose", RedesignTests.TestSettingsWindowSizeAsync),
        ("settings is its own window and stays visible beside the popup", RedesignTests.TestSettingsWindowStaysVisibleAsync),
        ("settings search matches labels, keywords and page names", SettingsSearchTests.TestSearchMatchingAsync),
        ("settings search drops down, goes to a setting and marks it", SettingsSearchTests.TestSearchInSettingsAsync),
        ("settings shows thresholds and tray choices as the app has them", SettingsSearchTests.TestSettingsShowsWhatIsSavedAsync),
        ("About and What's New link to star the project and report a problem", SupportLinkTests.TestSupportLinksAsync),
        ("scrolling views use a slim scrollbar", RedesignTests.TestSlimScrollBarAsync),
        ("model formatting and provider status states", CoverageExpansionTests.TestModelFormattingAsync),
        ("refresh orchestration, alerts, history, and backoff", CoverageExpansionTests.TestRefreshOrchestrationAsync),
        ("scheduled stale-provider recovery", CoverageExpansionTests.TestScheduledStaleRecoveryAsync),
        ("scheduler advances with no visible providers", CoverageExpansionTests.TestNoVisibleProviderScheduleAsync),
        ("refresh concurrency and shutdown cancellation", CoverageExpansionTests.TestRefreshConcurrencyAsync),
        ("providers publish as each one lands", CoverageExpansionTests.TestIncrementalProviderPublishingAsync),
        ("local probe discovery and candidate ordering", CoverageExpansionTests.TestListeningPortLookupAsync),
        ("Gemini prefers a serving agy hub", CoverageExpansionTests.TestGeminiPrefersServingHubAsync),
        ("reset-aware scheduling polls once per window", CoverageExpansionTests.TestResetAwareSchedulingAsync),
        ("Claude HTTP success and error handling", CoverageExpansionTests.TestClaudeHttpAsync),
        ("Claude delegates refresh ownership to its CLI", CoverageExpansionTests.TestClaudeCredentialsAreReadOnlyAsync),
        ("Copilot HTTP success and error handling", CoverageExpansionTests.TestCopilotHttpAsync),
        ("Copilot sends each token only to its own GitHub and names an ended subscription", CoverageExpansionTests.TestCopilotHostsAndEndedSubscriptionAsync),
        ("--diagnose lists every attempt in a fixed vocabulary", CoverageExpansionTests.TestDiagnosticAttemptsAsync),
        ("provider incidents from public status pages", CoverageExpansionTests.TestProviderIncidentsAsync),
        ("Gemini OAuth HTTP success and error handling", CoverageExpansionTests.TestGeminiHttpAsync),
        ("Codex app-server protocol and errors", CoverageExpansionTests.TestCodexProtocolAsync),
        ("Codex reads usage over HTTPS first and falls back to the app-server", CoverageExpansionTests.TestCodexHttpUsageAsync),
        ("Claude model-scoped weekly limits, reset credits and plans without limits", CoverageExpansionTests.TestClaudeLimitsAndResetCreditsAsync),
        ("Claude web fallback HTTP flows", CoverageExpansionTests.TestClaudeWebHttpAsync),
        ("release update HTTP handling", CoverageExpansionTests.TestUpdateCheckerHttpAsync),
        ("verified update installer download", CoverageExpansionTests.TestUpdateInstallerAsync),
        ("the install script carries the release key", CoverageExpansionTests.TestInstallScriptCarriesReleaseKeyAsync),
        ("update installer rejects unsafe and malformed assets", CoverageExpansionTests.TestUpdateInstallerFailuresAsync),
        ("provider parser edge cases", CoverageExpansionTests.TestProviderParserEdgesAsync),
        ("corrupt local state recovery", CoverageExpansionTests.TestCorruptLocalStateAsync),
        ("security utility edge cases", CoverageExpansionTests.TestSecurityUtilityEdgesAsync),
        ("custom UI rendering paths", CoverageExpansionTests.TestUiRenderingAsync),
        ("dashboard table follows the window width", CoverageExpansionTests.TestDashboardTableWidthAsync),
        ("dashboard table scrolls only when taller than the window", CoverageExpansionTests.TestDashboardScrollsOnlyWhenTallerAsync),
        ("settings provider list reorders by drag", CoverageExpansionTests.TestProviderDragReorderAsync),
        ("settings startup preference", CoverageExpansionTests.TestSettingsStartupPreferenceAsync),
        ("application context lifecycle and tray updates", CoverageExpansionTests.TestApplicationContextAsync),
        ("preview and command-line entry points", CoverageExpansionTests.TestPreviewAndEntryPointsAsync),
        ("provider credential refresh and discovery branches", CoverageExpansionTests.TestProviderCredentialBranchesAsync),
        ("Claude explains a login switched to an API key", CoverageExpansionTests.TestClaudeApiKeyLoginIsExplainedAsync),
        ("Gemini local probe and fallback branches", CoverageExpansionTests.TestGeminiDeepBranchesAsync),
        ("Gemini names every failed path", CoverageExpansionTests.TestGeminiCombinedErrorAsync),
        ("Gemini consumer-tier shutdown and Code Assist project", CoverageExpansionTests.TestGeminiConsumerTierShutdownAsync),
        ("Gemini weekly-only plans show only weekly limits", CoverageExpansionTests.TestGeminiWeeklyOnlyPlanAsync),
        ("Antigravity editor hub discovery and query", CoverageExpansionTests.TestAntigravityEditorHubDiscoveryAsync),
        ("Codex and Claude CLIs bundled in an editor extension", CoverageExpansionTests.TestEditorBundledClisAsync),
        ("remaining UI interaction branches", CoverageExpansionTests.TestRemainingUiBranchesAsync),
        ("stale and retry presentation edge cases", CoverageExpansionTests.TestStalePresentationEdgesAsync),
        ("bounded stream branches", CoverageExpansionTests.TestLimitedReadStreamBranchesAsync),
        ("credential file and decoding branches", CoverageExpansionTests.TestCredentialFileBranchesAsync),
        ("process and message-window branches", CoverageExpansionTests.TestProcessAndMessageBranchesAsync),
        ("startup registration integration", WindowsIntegrationTests.TestStartupRegistrationAsync),
        ("single-instance window-message contract", WindowsIntegrationTests.TestSingleInstanceMessageAsync),
        ("update restart registration contract", WindowsIntegrationTests.TestUpdateRestartRegistrationAsync),
        ("Windows Credential Manager integration", WindowsIntegrationTests.TestCredentialManagerAsync),
        ("installer elevation launch contract", WindowsIntegrationTests.TestInstallerLaunchAsync),
        ("account keys, labels and saved accounts", AccountTests.TestAccountKeysAndSettingsAsync),
        ("account discovery and who is signed in", AccountTests.TestAccountDiscoveryAndIdentityAsync),
        ("account scans, banners, add and remove", AccountTests.TestAccountManagerAsync),
        ("extra accounts read only their own login folder", AccountTests.TestAccountClientsReadOwnFolderAsync),
        ("refresh keeps accounts apart and notices a new person", AccountTests.TestRefreshServiceKeepsAccountsApartAsync),
        ("sign in to another account runs the official login", AccountTests.TestAccountSignInAsync),
        ("signing back in runs the official login in a terminal", AccountTests.TestSignInTerminalAsync),
        ("settings account page and the popup's account banner", AccountTests.TestAccountSettingsAndBannerAsync),
        ("the tray app scans, rebuilds and answers account banners", AccountTests.TestApplicationContextAccountsAsync),
        ("diagnostics name the account, never its token", AccountTests.TestAccountDiagnosticsAsync),
        ("add account dialog signs in, adds a folder or re-authenticates", AccountTests.TestAddAccountDialogAsync),
        ("forgotten and duplicate accounts stay right, and retries wait their turn", AccountTests.TestAccountReviewFixesAsync),
        ("a found folder that repeats someone is still asked about before it is read", AccountTests.TestDuplicateFoldersStillAskAsync),
        ("terminal commands start a CLI on one login folder", AccountTests.TestTerminalCommandsAsync),
        ("your own terminal commands are found for their login folder", AccountTests.TestUserTerminalCommandsAreFoundAsync),
        ("the main login is the standard folder; an inherited one is found and migrated", AccountTests.TestStandardFolderAndMigrationAsync),
        ("settings account list selects on click, passes the wheel on and shows live status", AccountTests.TestAccountListClicksWheelAndLiveStatusAsync),
        ("the folder that switched person is the repeat, and shows again once signed back in", AccountTests.TestSwitchedFolderIsTheRepeatAsync),
        ("a stale Claude profile is corrected from the credential file, without announcing a switch", AccountTests.TestStaleClaudeProfileIsCorrectedAsync),
        ("an in-app update leaves a note for the copy that starts after it", UpdateFlowTests.TestUpdateHandoffAsync),
        ("the update progress window steps through each stage", UpdateFlowTests.TestUpdateProgressWindowAsync),
        ("Windows closing the app for an installer exits it at once", UpdateFlowTests.TestEndSessionExitsAsync),
        ("Windows closing the app exits it even behind a modal dialog", UpdateFlowTests.TestEndSessionExitsFromModalAsync),
        ("an in-app update shows its progress and the installer's outcome", UpdateFlowTests.TestInstallUpdateFlowAsync),
    };

    /// <summary>
    /// The login folder the Claude CLI stand-ins act on, as the real CLI picks it: CLAUDE_CONFIG_DIR
    /// when set, else ~\.claude under the (test-redirected) USERPROFILE.
    /// </summary>
    private static string? FakeClaudeFolder()
    {
        var configured = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.IsPathFullyQualified(configured) ? configured : null;
        }

        var profile = Environment.GetEnvironmentVariable("USERPROFILE");
        return string.IsNullOrWhiteSpace(profile) ? null : Path.Combine(profile, ".claude");
    }

    /// <summary>The Codex app-server stand-in's scenario for the main login, from ~\.codex.</summary>
    private static string? ReadCodexScenario()
    {
        var profile = Environment.GetEnvironmentVariable("USERPROFILE");
        var file = string.IsNullOrWhiteSpace(profile) ? null : Path.Combine(profile, ".codex", CodexScenarioFileName);
        return file is not null && File.Exists(file) ? File.ReadAllText(file).Trim() : null;
    }

    internal const string CodexScenarioFileName = "usageai-test-scenario";

    /// <summary>Tells the Codex app-server stand-in which scenario the main login's server plays.</summary>
    internal static void SetCodexScenario(string scenario)
    {
        var folder = Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE")!, ".codex");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, CodexScenarioFileName), scenario);
    }

    private static async Task<int> Main(string[] args)
    {
        if (args.FirstOrDefault() == "app-server")
        {
            // UsageAI always starts the server with a read-only sandbox and no approvals, as config
            // overrides on the subcommand; an `app-server` without them means it no longer does.
            return args.Length >= 5 && args.AsSpan(1, 4).SequenceEqual(["-c", "sandbox_mode=\"read-only\"", "-c", "approval_policy=\"never\""])
                ? await RunFakeCodexAppServerAsync()
                : 4;
        }

        // Mirrors the real Claude CLI: `auth status` only reports the login and never refreshes an
        // expired token, while `mcp list` needs a live token and so refreshes the credential store.
        if (args.Length >= 2 &&
            args[0] == "auth" &&
            args[1] == "status")
        {
            var configDirectory = FakeClaudeFolder();
            var loggedIn = configDirectory is not null && File.Exists(Path.Combine(configDirectory, ".credentials.json"));
            await Console.Out.WriteLineAsync(loggedIn
                ? "{\"loggedIn\":true,\"authMethod\":\"claude.ai\"}"
                : "{\"loggedIn\":false}");
            return loggedIn ? 0 : 1;
        }

        if (args.Length >= 2 &&
            args[0] == "mcp" &&
            args[1] == "list")
        {
            var configDirectory = FakeClaudeFolder();
            if (configDirectory is null)
            {
                return 1;
            }

            var credentialPath = Path.Combine(configDirectory, ".credentials.json");
            var refreshed = $$"""
                {
                  "claudeAiOauth":{
                    "accessToken":"owner-refreshed-access",
                    "refreshToken":"owner-refreshed-token",
                    "expiresAt":{{DateTimeOffset.UtcNow.AddHours(8).ToUnixTimeMilliseconds()}},
                    "scopes":["user:profile"],
                    "subscriptionType":"pro"
                  }
                }
                """;
            await File.WriteAllTextAsync(credentialPath, refreshed);
            await Console.Out.WriteLineAsync("No MCP servers configured.");
            return 0;
        }

        // Stands in for an official CLI login (`claude auth login`, `codex login`): prints its sign-in
        // link, then writes the credential file into the folder its variable names, or never does.
        if (args.FirstOrDefault() == "usageai-fake-login")
        {
            await Console.Out.WriteLineAsync("Opening browser. If it did not open, visit: https://example.com/oauth/authorize?state=fake.");
            await Console.Out.FlushAsync();
            if (args.Contains("exit"))
            {
                return 1;
            }

            if (args.Contains("hang"))
            {
                await Task.Delay(TimeSpan.FromSeconds(30));
                return 1;
            }

            await Task.Delay(300);
            var claudeFolder = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            var codexFolder = Environment.GetEnvironmentVariable("CODEX_HOME");
            var target = !string.IsNullOrEmpty(claudeFolder)
                ? Path.Combine(claudeFolder, ".credentials.json")
                : Path.Combine(codexFolder!, "auth.json");
            await File.WriteAllTextAsync(target, "{}");
            return 0;
        }

        if (args.Length >= 2 &&
            args[0] == "auth" &&
            args[1] == "token")
        {
            var fixture = Environment.GetEnvironmentVariable("GH_CONFIG_DIR");
            if (fixture == "usageai-test-gh-failure")
            {
                await Console.Error.WriteLineAsync("synthetic gh failure");
                return 1;
            }

            await Console.Out.WriteLineAsync(fixture ?? string.Empty);
            return 0;
        }

        // Keep every file-touching test inside a scratch directory instead of the real profile.
        Environment.SetEnvironmentVariable(
            "USAGEAI_DATA_DIR",
            Path.Combine(Path.GetTempPath(), "UsageAI.SecurityTests", $"data-{Guid.NewGuid():N}"));

        // The main Claude and Codex logins are read from the standard folders under USERPROFILE,
        // whatever CLAUDE_CONFIG_DIR / CODEX_HOME say, so the profile itself is redirected: no check
        // can ever read this machine's real ~\.claude or ~\.codex, or an inherited folder (an agent
        // session running the suite may have CLAUDE_CONFIG_DIR set to a real login). A check that
        // needs either variable sets it itself.
        var testProfile = Path.Combine(Path.GetTempPath(), "UsageAI.SecurityTests", $"profile-{Guid.NewGuid():N}");
        Directory.CreateDirectory(testProfile);
        Environment.SetEnvironmentVariable("USERPROFILE", testProfile);
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", null);
        Environment.SetEnvironmentVariable("CODEX_HOME", null);
        if (!AccountDiscovery.DefaultFolder("claude").StartsWith(testProfile + "\\", StringComparison.OrdinalIgnoreCase) ||
            !AccountDiscovery.DefaultFolder("codex").StartsWith(testProfile + "\\", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("The test profile redirect did not take: refusing to run against the real profile.");
            return 3;
        }

        // Same idea for the registry: a settings dialog driven end to end saves the startup
        // preference, and that must never reach this machine's real Run key.
        var startupRoot = $@"Software\UsageAI-Tests-{Guid.NewGuid():N}";
        StartupManager.SetRegistryRootForTests(startupRoot);

        // No check opens a terminal or starts a real sign-in; one that needs to see it replaces this.
        LoginTerminal.Opener = static _ => null;

        // An exception in a UI callback fails the check that pumped it, rather than opening
        // WinForms' crash dialog on the desktop and leaving the run waiting on it.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);

        // The dashboard table starts focus at its last action when Shift is held, and the checks
        // that walk it with faked keys must not depend on a Shift key pressed at this machine.
        UsageLedger.SetShiftProbe(static () => false);

        var selectedTests = Tests.AsEnumerable();
        var filterIndex = Array.IndexOf(args, "--filter");
        if (filterIndex >= 0)
        {
            if (filterIndex + 1 >= args.Length || string.IsNullOrWhiteSpace(args[filterIndex + 1]))
            {
                Console.Error.WriteLine("--filter requires part of a registered check name.");
                return 2;
            }

            var filter = args[filterIndex + 1];
            selectedTests = selectedTests.Where(test =>
                test.Name.Contains(filter, StringComparison.OrdinalIgnoreCase));
        }

        var testsToRun = selectedTests.ToArray();
        if (testsToRun.Length == 0)
        {
            Console.Error.WriteLine("No registered checks matched the requested filter.");
            return 2;
        }

        var failures = 0;
        foreach (var (name, run) in testsToRun)
        {
            // Constructing a WinForms control installs a WindowsFormsSynchronizationContext on the
            // current thread, and this harness never pumps a message loop. A UI check that leaves
            // one behind would strand the continuation of the next asynchronous check, so every
            // check starts without one, whatever ran before it.
            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                await run();
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception exception)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {name}: {exception.GetType().Name}: {exception.Message}");
            }
        }

        StartupManager.SetRegistryRootForTests(null);
        Registry.CurrentUser.DeleteSubKeyTree(startupRoot, throwOnMissingSubKey: false);
        TryRemoveDataDirectory();
        Console.WriteLine($"{testsToRun.Length - failures}/{testsToRun.Length} checks passed.");
        return failures == 0 ? 0 : 1;
    }

    private static async Task<int> RunFakeCodexAppServerAsync()
    {
        // An account's app-server gets its CODEX_HOME; the main login's gets none and, like the real
        // CLI, falls back to ~\.codex, where a check leaves the scenario it wants.
        var scenario = Environment.GetEnvironmentVariable("CODEX_HOME") ?? ReadCodexScenario() ?? "success";
        if (scenario.EndsWith("premature-exit", StringComparison.Ordinal))
        {
            return 0;
        }

        if (await Console.In.ReadLineAsync() is null)
        {
            return 2;
        }

        await Console.Out.WriteLineAsync("not-json");
        await Console.Out.WriteLineAsync("""{"id":"1","result":{}}""");
        await Console.Out.FlushAsync();

        // The initialized notification and rate-limit request are separate protocol lines.
        if (await Console.In.ReadLineAsync() is null ||
            await Console.In.ReadLineAsync() is null)
        {
            return 3;
        }

        if (scenario.EndsWith("auth-error", StringComparison.Ordinal))
        {
            await Console.Error.WriteLineAsync("authentication login required");
            await Console.Error.FlushAsync();
            await Console.Out.WriteLineAsync(
                """{"id":2,"error":{"message":"authentication required"}}""");
        }
        else if (scenario.EndsWith("missing-result", StringComparison.Ordinal))
        {
            await Console.Out.WriteLineAsync("""{"id":99,"result":{}}""");
            await Console.Out.WriteLineAsync("""{"id":2}""");
        }
        else if (scenario.EndsWith("generic-error", StringComparison.Ordinal))
        {
            await Console.Out.WriteLineAsync(
                """{"id":2,"error":{"message":"server unavailable"}}""");
        }
        else if (scenario.EndsWith("too-many", StringComparison.Ordinal))
        {
            for (var index = 0; index < 512; index++)
            {
                await Console.Out.WriteLineAsync(
                    $"{{\"id\":{index + 1000},\"result\":{{}}}}");
            }
        }
        else
        {
            await Console.Out.WriteLineAsync("""{"method":"server/notice","params":{}}""");
            await Console.Out.WriteLineAsync(
                """
                {"id":2,"result":{"rateLimitsByLimitId":{"codex":{"planType":"pro","primary":{"usedPercent":44,"windowDurationMins":300},"secondary":{"usedPercent":61,"windowDurationMins":10080}}}}}
                """);
            await Console.Out.FlushAsync();

            // The optional account lookup follows; it must never refresh the login.
            var accountRequest = await Console.In.ReadLineAsync();
            if (accountRequest is null ||
                !accountRequest.Contains("\"method\":\"account/read\"", StringComparison.Ordinal) ||
                !accountRequest.Contains("\"refreshToken\":false", StringComparison.Ordinal))
            {
                return 5;
            }

            await Console.Out.WriteLineAsync(scenario.EndsWith("account-error", StringComparison.Ordinal)
                ? """{"id":3,"error":{"message":"method not found"}}"""
                : """{"id":3,"result":{"account":{"type":"chatgpt","email":"dev@example.com","planType":"pro"},"requiresOpenaiAuth":true}}""");
        }

        await Console.Out.FlushAsync();
        return 0;
    }

    private static Task TestCredentialInputAsync()
    {
        Equal("safe-token", CredentialInput.NormalizeToken("  safe-token  "));
        Null(CredentialInput.NormalizeToken("token\r\nInjected: value"));
        Null(CredentialInput.NormalizeToken("token\tvalue"));
        Null(CredentialInput.NormalizeToken("token value"));
        Null(CredentialInput.NormalizeToken("token\u007fvalue"));
        Null(CredentialInput.NormalizeToken(new string('x', CredentialInput.MaxTokenCharacters + 1)));
        return Task.CompletedTask;
    }

    private static Task TestMinimalChildEnvironmentAsync()
    {
        const string secretName = "USAGEAI_SECURITY_TEST_SECRET";
        var original = Environment.GetEnvironmentVariable(secretName);
        try
        {
            Environment.SetEnvironmentVariable(secretName, "must-not-be-inherited");
            var startInfo = new ProcessStartInfo { UseShellExecute = false };
            ProcessSecurity.ApplyMinimalEnvironment(startInfo);

            False(startInfo.Environment.ContainsKey(secretName));
            Equal("1", startInfo.Environment["NO_COLOR"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(secretName, original);
        }

        return Task.CompletedTask;
    }

    private static async Task TestBoundedCliOutputAsync()
    {
        using var validReader = new StringReader("message\r\nnext");
        Equal("message", await ProcessSecurity.ReadBoundedLineAsync(validReader, 16, CancellationToken.None));

        using var oversizedReader = new StringReader(new string('x', 17));
        await ThrowsAsync<InvalidDataException>(() =>
            ProcessSecurity.ReadBoundedLineAsync(oversizedReader, 16, CancellationToken.None));
    }

    private static async Task TestBoundedHttpJsonAsync()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[SecureHttp.MaxJsonResponseBytes + 1]),
        };
        response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");

        await ThrowsAsync<InvalidDataException>(() =>
            SecureHttp.ReadJsonDocumentAsync(response, CancellationToken.None));
    }

    private static Task TestBoundedCredentialFileAsync()
    {
        var directory = CreateTestDirectory();
        try
        {
            var path = Path.Combine(directory, "large.json");
            File.WriteAllText(path, new string('x', 64));
            Throws<InvalidDataException>(() => SecureLocalFile.ReadAllText(path, maxCharacters: 32));
        }
        finally
        {
            DeleteTestDirectory(directory);
        }

        return Task.CompletedTask;
    }

    private static Task TestClaudeSessionKeyAsync()
    {
        Equal("sk-ant-session", ClaudeWebUsageClient.NormalizeSessionKey("sessionKey=sk-ant-session"));
        Equal("sk-ant-session", ClaudeWebUsageClient.NormalizeSessionKey(" sk-ant-session "));
        Null(ClaudeWebUsageClient.NormalizeSessionKey("sk-ant-session; other=value"));
        Null(ClaudeWebUsageClient.NormalizeSessionKey("sk-ant-session\r\nInjected: value"));
        return Task.CompletedTask;
    }

    private static Task TestClaudeOrganizationParsingAsync()
    {
        using var document = JsonDocument.Parse(
            """
            {
              "memberships": [
                { "uuid": "membership-id", "organization": { "uuid": "organization-id" } }
              ]
            }
            """);
        Equal("organization-id", ClaudeWebUsageClient.FindOrganizationId(document.RootElement));
        return Task.CompletedTask;
    }

    private static Task TestGeminiCredentialAclPreservationAsync()
    {
        var directory = CreateTestDirectory();
        try
        {
            var path = Path.Combine(directory, "oauth_creds.json");
            File.WriteAllText(path, GeminiCredentialJson("old-access", "refresh-token"));

            var sid = WindowsIdentity.GetCurrent().User
                ?? throw new InvalidOperationException("The current Windows SID is unavailable.");
            var security = new FileSecurity();
            security.SetOwner(sid);
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                sid,
                FileSystemRights.FullControl,
                AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(security);

            var efsEnabled = false;
            try
            {
                File.Encrypt(path);
                efsEnabled =
                    (File.GetAttributes(path) & FileAttributes.Encrypted) != 0;
            }
            catch (Exception exception) when (exception is IOException
                                                  or UnauthorizedAccessException
                                                  or PlatformNotSupportedException
                                                  or CryptographicException)
            {
                // EFS is optional on Windows editions and filesystems.
            }

            const AccessControlSections comparedSections =
                AccessControlSections.Access | AccessControlSections.Owner | AccessControlSections.Group;
            var before = new FileInfo(path).GetAccessControl(comparedSections)
                .GetSecurityDescriptorSddlForm(comparedSections);

            GeminiUsageClient.TryPersistRefreshedCredentials(
                new GeminiUsageClient.GeminiCredentials(
                    "new-access",
                    "refresh-token",
                    "new-id-token",
                    DateTimeOffset.UtcNow.AddHours(1),
                    path));

            var after = new FileInfo(path).GetAccessControl(comparedSections)
                .GetSecurityDescriptorSddlForm(comparedSections);
            Equal(before, after);
            using var updated = JsonDocument.Parse(File.ReadAllText(path));
            Equal("new-access", updated.RootElement.GetProperty("access_token").GetString());
            Equal("new-id-token", updated.RootElement.GetProperty("id_token").GetString());
            Equal("keep-this-value", updated.RootElement.GetProperty("custom").GetString());
            Equal(0, Directory.GetFiles(directory, ".oauth_creds.json.usageai-tmp.*").Length);
            if (efsEnabled)
            {
                True((File.GetAttributes(path) & FileAttributes.Encrypted) != 0);
            }

            Console.WriteLine($"INFO Gemini EFS preservation exercised: {efsEnabled}");
        }
        finally
        {
            DeleteTestDirectory(directory);
        }

        return Task.CompletedTask;
    }

    private static Task TestGeminiCredentialLostUpdateAsync()
    {
        var directory = CreateTestDirectory();
        try
        {
            var path = Path.Combine(directory, "oauth_creds.json");
            var current = GeminiCredentialJson("other-access", "other-refresh");
            File.WriteAllText(path, current);

            GeminiUsageClient.TryPersistRefreshedCredentials(
                new GeminiUsageClient.GeminiCredentials(
                    "new-access",
                    "stale-refresh",
                    "new-id-token",
                    DateTimeOffset.UtcNow.AddHours(1),
                    path));

            Equal(current, File.ReadAllText(path));
        }
        finally
        {
            DeleteTestDirectory(directory);
        }

        return Task.CompletedTask;
    }

    private static async Task TestCrossProcessLockAsync()
    {
        var directory = CreateTestDirectory();
        try
        {
            var name = $"security-test-{Guid.NewGuid():N}";
            await using (var first = await CrossProcessFileLock.AcquireAsync(
                             name,
                             TimeSpan.FromSeconds(1),
                             CancellationToken.None,
                             directory))
            {
                await ThrowsAsync<TimeoutException>(() => CrossProcessFileLock.AcquireAsync(
                    name,
                    TimeSpan.FromMilliseconds(250),
                    CancellationToken.None,
                    directory));
            }
        }
        finally
        {
            DeleteTestDirectory(directory);
        }
    }

    private static Task TestCodexSnapshotParsingAsync()
    {
        using var document = JsonDocument.Parse(
            """
            {
              "rateLimitsByLimitId": {
                "codex": {
                  "planType": "plus",
                  "primary": { "usedPercent": 43, "windowDurationMins": 300 },
                  "secondary": { "usedPercent": 63, "windowDurationMins": 10080 },
                  "credits": { "balance": "$12.50" }
                }
              },
              "rateLimitResetCredits": { "availableCount": 3 }
            }
            """);

        var snapshot = CodexUsageClient.ParseSnapshot(document.RootElement);
        Equal("Plus", snapshot.Plan);
        Equal(4, snapshot.Metrics.Count);
        Equal("5-hour", snapshot.Metrics[0].Name);
        Equal(UsageMetricKind.Session, snapshot.Metrics[0].Kind);
        Equal(43, snapshot.Metrics[0].UsedPercent);
        Equal(57, snapshot.Metrics[0].RemainingPercent);
        Equal("43% USED", snapshot.Metrics[0].DisplayUsed);
        Equal("57% LEFT", snapshot.Metrics[0].DisplaySecondary);
        Equal("Weekly", snapshot.Metrics[1].Name);
        Equal(UsageMetricKind.Rolling, snapshot.Metrics[1].Kind);
        Equal("Credits", snapshot.Metrics[2].Name);
        Equal("$12.50", snapshot.Metrics[2].DisplayRemaining);
        Equal("$12.50", snapshot.Metrics[2].DisplayUsed);
        False(snapshot.Metrics[2].HasQuota);
        Equal("Reset credits", snapshot.Metrics[3].Name);
        Equal(63, snapshot.HighestUsedPercent);
        Null(snapshot.AccountName);

        // Model-specific buckets such as Spark are shown too, named after the label Codex gives them.
        using var multiBucket = JsonDocument.Parse(
            """
            {
              "rateLimitsByLimitId": {
                "codex_bengalfox": {
                  "limitId": "codex_bengalfox", "limitName": "GPT-5.3-Codex-Spark",
                  "primary": { "usedPercent": 91, "windowDurationMins": 300 },
                  "secondary": { "usedPercent": 12, "windowDurationMins": 10080 }
                },
                "codex": {
                  "limitId": "codex", "planType": "pro",
                  "primary": { "usedPercent": 5, "windowDurationMins": 300 },
                  "secondary": { "usedPercent": 40, "windowDurationMins": 10080 }
                },
                "codex_other": { "limitId": "codex_other", "normalModelSlug": "gpt-mini (preview)",
                  "secondary": { "usedPercent": 3, "windowDurationMins": 10080 } },
                "codex_unnamed": { "primary": { "usedPercent": 1, "windowDurationMins": 300 } },
                "codex_empty": { "limitName": "No windows" }
              }
            }
            """);
        using var account = JsonDocument.Parse(
            """{"account":{"type":"chatgpt","email":"dev@example.com","planType":"plus"}}""");
        var grouped = CodexUsageClient.ParseSnapshot(multiBucket.RootElement, account.RootElement);
        Equal(
            "5-hour|Weekly|GPT-5.3-Codex-Spark 5-hour|GPT-5.3-Codex-Spark Weekly|gpt-mini preview Weekly|Codex Unnamed 5-hour",
            string.Join('|', grouped.Metrics.Select(metric => metric.Name)));
        Equal(91, grouped.Metrics[2].UsedPercent);
        // The rate-limit response's plan wins over the account's; the account only names who is signed in.
        Equal("Pro", grouped.Plan);
        Equal("dev@example.com", grouped.AccountName);
        // The main limits keep their names, so nothing keyed on them moves when Spark appears, and the
        // extra ones carry no parenthesised group, so the popup is not split into groups.
        Equal(0, PopupMetricSelection.Groups(grouped.Metrics).Count);
        return Task.CompletedTask;
    }

    private static Task TestClaudeSnapshotParsingAsync()
    {
        using var document = JsonDocument.Parse(
            """
            {
              "five_hour": { "utilization": 22, "resets_at": "2026-07-27T21:00:00Z" },
              "seven_day": { "utilization": 0.49, "resets_at": "2026-07-31T09:00:00Z" },
              "limits": [
                { "kind": "weekly_all", "group": "weekly", "percent": 51, "resets_at": "2026-07-31T09:00:00Z" },
                { "kind": "weekly_opus", "percent": 12 }
              ],
              "extra_usage": {
                "is_enabled": true,
                "used_credits": 410,
                "monthly_credit_limit": 5000,
                "currency": "USD"
              }
            }
            """);

        var snapshot = ClaudeCodeUsageClient.ParseSnapshot(document.RootElement, "Claude Max 20x");
        Equal("Claude Max 20x", snapshot.Plan);
        Equal(4, snapshot.Metrics.Count);
        Equal(22, snapshot.Metrics[0].UsedPercent);
        // The dedicated weekly limit wins over the seven-day utilisation field.
        Equal("Weekly", snapshot.Metrics[1].Name);
        Equal(51, snapshot.Metrics[1].UsedPercent);
        Equal("Weekly Opus", snapshot.Metrics[2].Name);
        Equal(12, snapshot.Metrics[2].UsedPercent);
        Equal("Extra usage", snapshot.Metrics[3].Name);
        Equal("$4.10 / $50.00", snapshot.Metrics[3].DisplayRemaining);
        return Task.CompletedTask;
    }

    private static Task TestCopilotSnapshotParsingAsync()
    {
        using var document = JsonDocument.Parse(
            """
            {
              "copilot_plan": "individual_pro",
              "login": "octocat",
              "quota_reset_date_utc": "2026-08-01T00:00:00Z",
              "quota_snapshots": {
                "premium_interactions": {
                  "entitlement": 300,
                  "remaining": 72,
                  "percent_remaining": 24,
                  "token_based_billing": true
                },
                "chat": { "unlimited": true },
                "completions": { "unlimited": true }
              }
            }
            """);

        var snapshot = GitHubCopilotUsageClient.ParseSnapshot(document.RootElement);
        Equal("Pro", snapshot.Plan);
        Equal("octocat", snapshot.AccountName);

        // Every reported quota survives; the third one used to be dropped.
        Equal(3, snapshot.Metrics.Count);
        Equal("AI credits", snapshot.Metrics[0].Name);
        Equal(76, snapshot.Metrics[0].UsedPercent);
        Equal("76% USED", snapshot.Metrics[0].DisplayUsed);
        Equal("24% LEFT", snapshot.Metrics[0].DisplayRemaining);
        Equal("72 of 300 left", snapshot.Metrics[0].DisplaySecondary);
        // Only the reset is reported; the window is the calendar month before it, whatever its
        // length and whatever date the reset falls on in local time.
        Equal(31L * 1_440, snapshot.Metrics[0].DurationMinutes);
        static long? Days(string reset) =>
            GitHubCopilotUsageClient.MonthlyWindowMinutes(DateTimeOffset.Parse(reset, CultureInfo.InvariantCulture)) / 1_440;
        Equal(28L, Days("2026-03-01T00:00:00Z"));
        Equal(28L, Days("2026-02-28T16:00:00-08:00"));
        Equal(30L, Days("2026-07-01T00:00:00Z"));
        Equal(31L, Days("2026-01-01T00:00:00Z"));
        Equal(31L, Days("2026-03-31T00:00:00Z"));
        // A placeholder reset leaves the window unknown, and the quota beside it is still read.
        using var placeholder = JsonDocument.Parse(
            """
            {
              "quota_reset_date_utc": "0001-01-01T00:00:00Z",
              "quota_snapshots": { "premium_interactions": { "entitlement": 300, "remaining": 72 } }
            }
            """);
        var unusableReset = GitHubCopilotUsageClient.ParseSnapshot(placeholder.RootElement).Metrics.Single();
        Equal(76, unusableReset.UsedPercent);
        Null(unusableReset.DurationMinutes);
        // A spent allowance reports has_quota false and a remainder below zero; it still leads as
        // full, while a quota the plan does not include (no allowance) stays out.
        using var spentDocument = JsonDocument.Parse(
            """
            {
              "quota_snapshots": {
                "premium_interactions": {
                  "entitlement": 1500,
                  "has_quota": false,
                  "percent_remaining": 0,
                  "quota_remaining": -0.9,
                  "remaining": -1,
                  "token_based_billing": true,
                  "unlimited": false
                },
                "chat": { "entitlement": 0, "has_quota": true, "percent_remaining": 100, "unlimited": true },
                "completions": { "entitlement": 0, "has_quota": false, "unlimited": false }
              }
            }
            """);
        var spent = GitHubCopilotUsageClient.ParseSnapshot(spentDocument.RootElement);
        Equal(2, spent.Metrics.Count);
        Equal("AI credits", spent.Metrics[0].Name);
        True(spent.Metrics[0].HasQuota);
        Equal(100, spent.Metrics[0].UsedPercent);
        Equal("0% LEFT", spent.Metrics[0].DisplayRemaining);
        Equal("0 of 1,500 left", spent.Metrics[0].DisplaySecondary.Replace(
            CultureInfo.CurrentCulture.NumberFormat.NumberGroupSeparator, ",", StringComparison.Ordinal));

        static IReadOnlyList<UsageMetric> Read(string plan, string premium)
        {
            using var reply = JsonDocument.Parse(
                $$"""
                {
                  "copilot_plan": "{{plan}}",
                  "quota_reset_date_utc": "2026-08-01T00:00:00Z",
                  "quota_snapshots": {
                    "premium_interactions": {{premium}},
                    "chat": { "entitlement": "0", "has_quota": false, "unlimited": true }
                  }
                }
                """);
            return GitHubCopilotUsageClient.ParseSnapshot(reply.RootElement).Metrics;
        }

        // One unexpected value skips that field or quota, never the whole reading, and numbers may
        // arrive as strings. An unlimited row stays whatever has_quota says.
        var unread = Read("individual", """{ "entitlement": null, "has_quota": false }""");
        Equal("Chat", unread.Single().Name);
        True(unread[0].IsUnlimited);
        var text = Read("individual", """{ "entitlement": "300", "has_quota": false, "percent_remaining": "0", "quota_remaining": "-0.9", "quota_reset_at": null }""");
        Equal(100, text[0].UsedPercent);
        Equal("0 of 300 left", text[0].DisplaySecondary);
        Equal(new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero), text[0].ResetsAt!.Value.ToUniversalTime());
        Equal(text[0].ResetsAt, Read("individual", """{ "entitlement": 300, "remaining": 0, "quota_reset_at": 1e15 }""")[0].ResetsAt);

        // has_quota false cuts an organization's seat off whatever is left of it, but a personal
        // plan keeps the reported percentage; a spent organization pool stops being unlimited.
        const string partUsed = """{ "entitlement": 300, "has_quota": false, "percent_remaining": 40, "quota_remaining": 120 }""";
        foreach (var plan in new[] { "business", "Enterprise" })
        {
            Equal(100, Read(plan, partUsed)[0].UsedPercent);
            Equal("Allowance used up", Read(plan, partUsed)[0].DisplaySecondary);
        }

        Equal(60, Read("individual", partUsed)[0].UsedPercent);
        Equal("120 of 300 left", Read("individual", partUsed)[0].DisplaySecondary);
        var pool = Read("business", """{ "entitlement": 0, "has_quota": false, "percent_remaining": 100, "unlimited": true }""");
        Equal(2, pool.Count);
        True(pool[0].HasQuota);
        Equal(100, pool[0].UsedPercent);
        Equal("Allowance used up", pool[0].DisplaySecondary);
        True(Read("business", """{ "entitlement": 0, "has_quota": true, "unlimited": true }""")[0].IsUnlimited);
        True(snapshot.Metrics[1].IsUnlimited);
        False(snapshot.Metrics[1].HasQuota);
        Equal(76, snapshot.HighestUsedPercent);
        return Task.CompletedTask;
    }

    private static Task TestCopilotPlanFromSkuAsync()
    {
        // copilot_plan is "individual" for every personal plan; the SKU says which one it is.
        using (var document = JsonDocument.Parse(
                   """
                   {
                     "copilot_plan": "individual",
                     "access_type_sku": "free_faculty_quota",
                     "quota_snapshots": { "chat": { "unlimited": true } }
                   }
                   """))
        {
            Equal("Pro", GitHubCopilotUsageClient.ParseSnapshot(document.RootElement).Plan);
        }

        Equal("Pro", GitHubCopilotUsageClient.ResolvePlan("individual", "monthly_subscriber_quota"));
        Equal("Pro", GitHubCopilotUsageClient.ResolvePlan("individual", "yearly_subscriber_quota"));
        Equal("Pro", GitHubCopilotUsageClient.ResolvePlan("individual", "free_educational_quota"));
        Equal("Pro", GitHubCopilotUsageClient.ResolvePlan("individual", "free_engaged_oss_quota"));
        Equal("Pro+", GitHubCopilotUsageClient.ResolvePlan("individual", "plus_monthly_subscriber_quota"));
        Equal("Pro+", GitHubCopilotUsageClient.ResolvePlan("Individual", " PLUS_YEARLY_SUBSCRIBER_QUOTA "));
        Equal("Free", GitHubCopilotUsageClient.ResolvePlan("individual", "free_limited_copilot"));
        Equal("Pro", GitHubCopilotUsageClient.ResolvePlan(null, "free_faculty_quota"));

        // An unknown SKU keeps the reported plan, and only a personal plan is ever renamed.
        Equal("Individual", GitHubCopilotUsageClient.ResolvePlan("individual", "some_future_quota"));
        Equal("Individual", GitHubCopilotUsageClient.ResolvePlan("individual", null));
        Equal("Business", GitHubCopilotUsageClient.ResolvePlan("business", "monthly_subscriber_quota"));
        Equal("Pro", GitHubCopilotUsageClient.ResolvePlan("individual_pro", "free_limited_copilot"));
        Equal("Some Future Quota", GitHubCopilotUsageClient.ResolvePlan(null, "some_future_quota"));
        Equal("Copilot", GitHubCopilotUsageClient.ResolvePlan(null, null));
        return Task.CompletedTask;
    }

    private static Task TestGeminiSnapshotParsingAsync()
    {
        using var document = JsonDocument.Parse(
            """
            {
              "buckets": [
                {
                  "modelId": "gemini-1.5-pro",
                  "remainingFraction": 0.75,
                  "resetTime": "2026-07-28T20:00:00Z"
                },
                {
                  "modelId": "gemini-1.5-flash",
                  "remainingFraction": 0.90,
                  "resetTime": "2026-07-28T20:00:00Z"
                }
              ]
            }
            """);

        var snapshot = GeminiUsageClient.ParseQuotaResponse(
            document.RootElement,
            planFromCodeAssist: "Gemini Code Assist in Google One AI Pro",
            accountEmail: "user@example.com");

        Equal("Gemini Code Assist in Google One AI Pro", snapshot.Plan);
        Equal("Google Gemini", snapshot.ProviderName);
        Equal("gemini", snapshot.ProviderId);
        Equal("user@example.com", snapshot.AccountName);

        Equal(2, snapshot.Metrics.Count);
        Equal("Gemini Pro", snapshot.Metrics[0].Name);
        Equal(25, snapshot.Metrics[0].UsedPercent);
        Equal("25% USED", snapshot.Metrics[0].DisplayUsed);
        Equal("75% LEFT", snapshot.Metrics[0].DisplayRemaining);

        Equal("Gemini Flash", snapshot.Metrics[1].Name);
        Equal(10, snapshot.Metrics[1].UsedPercent);

        using var antigravityDoc = JsonDocument.Parse(
            """
            {
              "userStatus": {
                "email": "dev@example.com",
                "cascadeModelConfigData": {
                  "clientModelConfigs": [
                    {
                      "label": "Gemini 3.6 Flash (High)",
                      "quotaInfo": { "remainingFraction": 0.80, "resetTime": "2026-07-29T18:00:00Z" }
                    },
                    {
                      "label": "Claude Sonnet 4.6 (Thinking)",
                      "quotaInfo": { "resetTime": "2026-07-29T18:00:00Z" }
                    }
                  ]
                }
              }
            }
            """);

        var agSnapshot = GeminiUsageClient.ParseAntigravityUserStatus(antigravityDoc.RootElement);
        NotNull(agSnapshot);
        Equal(2, agSnapshot!.Metrics.Count);
        Equal("Gemini Models", agSnapshot.Metrics[0].Name);
        Equal(20, agSnapshot.Metrics[0].UsedPercent);
        Equal("Claude and GPT models", agSnapshot.Metrics[1].Name);
        Equal(100, agSnapshot.Metrics[1].UsedPercent);

        using var summaryDoc = JsonDocument.Parse(
            """
            {
              "response": {
                "groups": [
                  {
                    "displayName": "Gemini Models",
                    "buckets": [
                      {
                        "bucketId": "gemini_5h",
                        "displayName": "5 hour",
                        "window": "5h",
                        "remainingFraction": 0.70,
                        "resetTime": "2026-07-29T18:00:00Z"
                      },
                      {
                        "bucketId": "gemini_weekly",
                        "displayName": "Weekly",
                        "window": "weekly",
                        "remainingFraction": 0.55,
                        "resetTime": "2026-08-03T18:00:00Z"
                      }
                    ]
                  },
                  {
                    "displayName": "Claude and GPT models",
                    "buckets": [
                      {
                        "bucketId": "claude_gpt_5h",
                        "displayName": "5 hour",
                        "remainingFraction": 0.40,
                        "resetTime": "2026-07-29T18:00:00Z"
                      },
                      {
                        "bucketId": "claude_gpt_weekly",
                        "displayName": "Weekly",
                        "remainingFraction": 0.25,
                        "resetTime": "2026-08-03T18:00:00Z"
                      }
                    ]
                  }
                ]
              }
            }
            """);

        var summaryMetrics = GeminiUsageClient.ParseQuotaSummaryResponse(summaryDoc.RootElement);
        Equal(4, summaryMetrics.Count);
        Equal("Gemini Models (5-hour)", summaryMetrics[0].Name);
        Equal(UsageMetricKind.Session, summaryMetrics[0].Kind);
        Equal(300L, summaryMetrics[0].DurationMinutes);
        Equal(30, summaryMetrics[0].UsedPercent);
        Equal("Gemini Models (Weekly)", summaryMetrics[1].Name);
        Equal(UsageMetricKind.Rolling, summaryMetrics[1].Kind);
        Equal(10_080L, summaryMetrics[1].DurationMinutes);
        Equal(45, summaryMetrics[1].UsedPercent);
        Equal("Claude and GPT models (5-hour)", summaryMetrics[2].Name);
        Equal("Claude and GPT models (Weekly)", summaryMetrics[3].Name);
        Equal(75, summaryMetrics[3].UsedPercent);

        var mergedMetrics = GeminiUsageClient.MergeAntigravityQuotaSummaryMetrics(
            agSnapshot.Metrics,
            summaryMetrics);
        Equal(4, mergedMetrics.Count);
        Equal("Gemini Models (5-hour)", mergedMetrics[0].Name);
        Equal("Gemini Models (Weekly)", mergedMetrics[1].Name);
        Equal("Claude and GPT models (5-hour)", mergedMetrics[2].Name);
        Equal("Claude and GPT models (Weekly)", mergedMetrics[3].Name);

        using var alternateEnvelopeDoc = JsonDocument.Parse(
            """
            {
              "quotaSummary": {
                "groups": [
                  {
                    "displayName": "Gemini Models",
                    "buckets": [
                      {
                        "bucketId": "gemini_weekly",
                        "remaining": { "remainingFraction": 0.90 }
                      }
                    ]
                  }
                ]
              }
            }
            """);
        var alternateMetrics = GeminiUsageClient.ParseQuotaSummaryResponse(alternateEnvelopeDoc.RootElement);
        Equal(1, alternateMetrics.Count);
        Equal("Gemini Models (Weekly)", alternateMetrics[0].Name);
        Equal(10, alternateMetrics[0].UsedPercent);

        return Task.CompletedTask;
    }

    private static async Task TestAgyFallbackAsync()
    {
        var output =
            """
            {
              "type": "result",
              "result": {
                "planName": "Google AI Pro",
                "accountEmail": "agy@example.com",
                "quotaSummary": {
                  "groups": [
                    {
                      "displayName": "Gemini Models",
                      "buckets": [
                        {
                          "bucketId": "gemini_5h",
                          "remaining": { "remainingFraction": 0.72 },
                          "resetTime": "2026-08-13T17:00:00Z"
                        },
                        {
                          "bucketId": "gemini_weekly",
                          "remainingFraction": 0.44
                        }
                      ]
                    }
                  ]
                }
              }
            }
            """;
        var parsed = AgyUsageProbe.ParseOutput(output);
        NotNull(parsed);
        Equal("Google AI Pro", parsed!.Plan);
        Equal("agy@example.com", parsed.AccountName);
        Equal(2, parsed.Metrics.Count);
        Equal(28, parsed.Metrics[0].UsedPercent);
        Equal(56, parsed.Metrics[1].UsedPercent);
        Null(AgyUsageProbe.ParseOutput(null));
        Null(AgyUsageProbe.ParseOutput(" \r\n"));
        Null(AgyUsageProbe.ParseOutput("not JSON"));
        Null(AgyUsageProbe.ParseOutput("diagnostic {not JSON} complete"));
        Null(AgyUsageProbe.ParseOutput("{}"));

        const string embeddedQuota =
            """
            {"groups":[{"displayName":"Other Models","buckets":[{"bucketId":"daily","remainingFraction":0.5}]}]}
            """;
        var nestedEnvelope = JsonSerializer.Serialize(new
        {
            wrapper = new object[]
            {
                new
                {
                    planName = "Nested Plan",
                    accountEmail = "nested@example.com",
                    payload = embeddedQuota,
                },
            },
        });
        var wrapped = AgyUsageProbe.ParseOutput($"diagnostic\n{nestedEnvelope}\ncomplete");
        NotNull(wrapped);
        Equal("Nested Plan", wrapped!.Plan);
        Equal("nested@example.com", wrapped.AccountName);
        Equal("Other Models (Quota)", wrapped.Metrics.Single().Name);
        Equal(50, wrapped.Metrics.Single().UsedPercent);

        var stringEnvelope = AgyUsageProbe.ParseOutput(JsonSerializer.Serialize(embeddedQuota));
        NotNull(stringEnvelope);
        Equal("Antigravity", stringEnvelope!.Plan);

        object tooDeep = new { value = 1 };
        for (var depth = 0; depth < 14; depth++)
        {
            tooDeep = new[] { tooDeep };
        }
        Null(AgyUsageProbe.ParseOutput(JsonSerializer.Serialize(tooDeep)));

        var currentOutput =
            """
            {
              "status": "SUCCESS",
              "response": "Gemini Models: 81% remaining",
              "command": {
                "name": "usage",
                "data": {
                  "groups": [
                    {
                      "name": "Gemini Models",
                      "buckets": [
                        {
                          "id": "gemini_5h",
                          "name": "5-hour limit",
                          "window": "5h",
                          "remaining_fraction": 0.81,
                          "reset_time": "2026-08-26T14:00:00Z"
                        },
                        {
                          "id": "gemini_weekly",
                          "name": "Weekly limit",
                          "window": "7d",
                          "remaining_fraction": 0.62,
                          "reset_time": "2026-09-01T00:00:00Z"
                        }
                      ]
                    },
                    {
                      "name": "Claude and GPT models",
                      "buckets": [
                        {
                          "id": "other_5h",
                          "window": "5h",
                          "remaining_fraction": 1.2
                        },
                        {
                          "id": "other_weekly",
                          "window": "weekly",
                          "remaining_fraction": -0.2
                        }
                      ]
                    }
                  ]
                }
              }
            }
            """;
        var current = AgyUsageProbe.ParseOutput(currentOutput);
        NotNull(current);
        Equal("Antigravity", current!.Plan);
        Equal(4, current.Metrics.Count);
        Equal("Gemini Models (5-hour)", current.Metrics[0].Name);
        Equal(19, current.Metrics[0].UsedPercent);
        Equal(UsageMetricKind.Session, current.Metrics[0].Kind);
        Equal("Gemini Models (Weekly)", current.Metrics[1].Name);
        Equal(38, current.Metrics[1].UsedPercent);
        NotNull(current.Metrics[1].ResetsAt);
        Equal(0, current.Metrics[2].UsedPercent);
        Equal(100, current.Metrics[3].UsedPercent);

        var executablePaths = AgyUsageProbe.GetWellKnownExecutablePaths(
            Path.Combine("C:\\", "Users", "example"),
            Path.Combine("C:\\", "Users", "example", "AppData", "Local"));
        Equal(Path.Combine("C:\\", "Users", "example", ".gemini", "bin", "agy.exe"), executablePaths[0]);
        Equal(Path.Combine("C:\\", "Users", "example", "AppData", "Local", "agy", "bin", "agy.exe"), executablePaths[1]);
        var startInfo = AgyUsageProbe.CreateStartInfo(executablePaths[0]);
        True(startInfo.CreateNoWindow);
        True(startInfo.RedirectStandardInput);
        Equal("1", startInfo.Environment["CI"]);
        True(startInfo.ArgumentList.Contains("--print-timeout=12s"));
        // An agy UsageAI starts never runs its self-updater; only the lowercase value is honoured.
        Equal("true", startInfo.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"]);

        var hubStartInfo = AgyUsageProbe.CreateHubStartInfo(executablePaths[0], 51234, "TOKEN");
        True(hubStartInfo.CreateNoWindow);
        True(hubStartInfo.ArgumentList.Contains("--hub"));
        True(hubStartInfo.ArgumentList.Contains("--hub-port=51234"));
        // The sign-in lives in the CLI's default data directory, so the hub must not be redirected.
        False(hubStartInfo.ArgumentList.Any(argument => argument.StartsWith("--app_data_dir", StringComparison.Ordinal)));
        Equal("TOKEN", hubStartInfo.Environment["ANTIGRAVITY_CSRF_TOKEN"]);
        Equal("true", hubStartInfo.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"]);
        // CLI builds from 2026-09 onwards ignore the environment token and mint their own unless
        // `--csrf_token` supplies one, so the hub rejects every call and the probe falls back to the
        // per-refresh `agy -p /usage` read the hub exists to avoid.
        True(hubStartInfo.ArgumentList.Contains("--csrf_token=TOKEN"));

        // A hub that fails to start must not be retried on every poll for the same reason.
        AgyUsageProbe.ClearHubStartBackoff();
        var hubFailedAt = DateTimeOffset.UtcNow;
        False(AgyUsageProbe.ShouldSkipHubStart(hubFailedAt));
        AgyUsageProbe.RecordHubStartFailure(hubFailedAt);
        True(AgyUsageProbe.ShouldSkipHubStart(hubFailedAt));
        True(AgyUsageProbe.ShouldSkipHubStart(
            hubFailedAt + AgyUsageProbe.HubRetryInterval - TimeSpan.FromMinutes(1)));
        False(AgyUsageProbe.ShouldSkipHubStart(hubFailedAt + AgyUsageProbe.HubRetryInterval));
        AgyUsageProbe.ClearHubStartBackoff();
        False(AgyUsageProbe.ShouldSkipHubStart(hubFailedAt));

        // A refresh the user asked for must release both backoffs, or one missed hub start keeps the
        // per-refresh `agy -p /usage` fallback, and its console flash, for the whole window.
        var hubBackoffCleared = 0;
        var forcedClient = new GeminiUsageClient(
            new HttpClient(),
            _ => Task.FromResult<UsageSnapshot?>(null),
            _ => Task.FromResult<UsageSnapshot?>(null),
            () => hubBackoffCleared++);
        var agyRetryField = typeof(GeminiUsageClient).GetField(
            "_agyRetryAfterUtc",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        agyRetryField.SetValue(forcedClient, DateTimeOffset.UtcNow.AddMinutes(30));
        ((IForcedRefreshAware)forcedClient).OnForcedRefresh();
        Equal(1, hubBackoffCleared);
        Equal(default(DateTimeOffset), (DateTimeOffset)agyRetryField.GetValue(forcedClient)!);
        True(AgyUsageProbe.IsOwnedProcessName("agy"));
        True(AgyUsageProbe.IsOwnedProcessName("Antigravity CLI"));
        True(AgyUsageProbe.IsOwnedProcessName("language_server"));
        True(AgyUsageProbe.IsOwnedProcessName("language_server_windows_x64"));
        False(AgyUsageProbe.IsOwnedProcessName("agy-helper"));
        False(AgyUsageProbe.IsOwnedProcessName("powershell"));

        using var http = new HttpClient();
        var recoveryDirectory = Path.Combine(Path.GetTempPath(), $"usageai-agy-recovery-{Guid.NewGuid():N}");
        Directory.CreateDirectory(recoveryDirectory);
        var originalGeminiConfig = Environment.GetEnvironmentVariable("GEMINI_CONFIG_DIR");
        try
        {
            Environment.SetEnvironmentVariable("GEMINI_CONFIG_DIR", recoveryDirectory);
            var agyCalls = 0;
            var recoveredSnapshot = new UsageSnapshot(
                "Antigravity",
                new[] { new UsageMetric("Gemini Models", UsageMetricKind.Session, 23) },
                DateTimeOffset.Now,
                "gemini",
                "Google Gemini");
            var recoveryClient = new GeminiUsageClient(
                http,
                _ => Task.FromResult<UsageSnapshot?>(null),
                _ => Task.FromResult<UsageSnapshot?>(++agyCalls == 1 ? recoveredSnapshot : null));
            typeof(GeminiUsageClient)
                .GetField("_agyRetryAfterUtc", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(recoveryClient, DateTimeOffset.UtcNow.AddMinutes(20));
            Equal(recoveredSnapshot, await recoveryClient.GetUsageAsync());
            Equal(1, agyCalls);

            var disconnectedClient = new GeminiUsageClient(
                http,
                _ => Task.FromResult<UsageSnapshot?>(null),
                _ => Task.FromResult<UsageSnapshot?>(null));
            try
            {
                await disconnectedClient.GetUsageAsync();
                throw new InvalidOperationException("Expected GeminiUsageException.");
            }
            catch (GeminiUsageException disconnected)
            {
                True(disconnected.Message.Contains("`agy`", StringComparison.Ordinal));
                False(disconnected.Message.Contains("`gemini`", StringComparison.Ordinal));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("GEMINI_CONFIG_DIR", originalGeminiConfig);
            Directory.Delete(recoveryDirectory, recursive: true);
        }

        var expected = new UsageSnapshot(
            "Antigravity",
            new[] { new UsageMetric("Gemini Models", UsageMetricKind.Rolling, 17) },
            DateTimeOffset.Now,
            "gemini",
            "Google Gemini");
        var client = new GeminiUsageClient(
            http,
            _ => Task.FromResult<UsageSnapshot?>(null),
            _ => Task.FromResult<UsageSnapshot?>(expected));
        Equal(expected, await client.GetUsageAsync());
        Equal("agy login", client.SignInCommand);
    }

    private static Task TestGeminiJwtExtractionAsync()
    {
        // Header: {"alg":"RS256","typ":"JWT"} -> eyJhbGciOiJSUzI1NiIsInR5cCI6IkpXVCJ9
        // Payload: {"email":"dev@example.com","hd":"example.com"} -> eyJlbWFpbCI6ImRldkBleGFtcGxlLmNvbSIsImhkIjoiZXhhbXBsZS5jb20ifQ
        var mockJwt = "eyJhbGciOiJSUzI1NiIsInR5cCI6IkpXVCJ9.eyJlbWFpbCI6ImRldkBleGFtcGxlLmNvbSIsImhkIjoiZXhhbXBsZS5jb20ifQ.signature";

        var email = GeminiUsageClient.ExtractEmailFromJwt(mockJwt);
        Equal("dev@example.com", email);

        var hd = GeminiUsageClient.ExtractHostedDomainFromJwt(mockJwt);
        Equal("example.com", hd);

        Null(GeminiUsageClient.ExtractEmailFromJwt("invalid.jwt"));
        return Task.CompletedTask;
    }

    private static Task TestAntigravityCandidateBindingAsync()
    {
        var process = new GeminiUsageClient.ProcessInfo(
            "synthetic-primary-token",
            "synthetic-extension-token",
            ExtensionPort: 52_000,
            Pid: 42);

        var candidates = process.GetBoundCandidates(new ushort[] { 51_001, 51_001 });
        Equal(2, candidates.Count);
        True(candidates.All(candidate => candidate.Pid == 42));
        True(candidates.All(candidate => candidate.Port == 51_001));
        True(candidates.Any(candidate => candidate.Token == "synthetic-primary-token"));
        True(candidates.Any(candidate => candidate.Token == "synthetic-extension-token"));
        False(candidates.Any(candidate => candidate.Port == 52_000));
        True(process.IsListeningPortStillOwned(candidates[0], new ushort[] { 51_001 }));
        False(process.IsListeningPortStillOwned(candidates[0], new ushort[] { 52_000 }));
        False(process.IsListeningPortStillOwned(
            new GeminiUsageClient.BoundAntigravityCandidate(43, 51_001, "synthetic-token"),
            new ushort[] { 51_001 }));

        var pidless = process with { Pid = null };
        Equal(0, pidless.GetBoundCandidates(new ushort[] { 51_001 }).Count);
        return Task.CompletedTask;
    }

    private static Task TestSettingsAsync()
    {
        var lastUpdateCheck = DateTimeOffset.UtcNow.AddHours(-2);
        var settings = new AppSettings
        {
            RefreshIntervalMinutes = 999,
            WarningPercent = 95,
            CriticalPercent = 10,
            NotifyAtPercent = new[] { 150, 80, 80, 20 },
            TrayProviderId = " claude ",
            LastUpdateCheckUtc = lastUpdateCheck,
            MetricDisplayMode = (MetricDisplayMode)999,
        };
        settings.Save();

        Equal(AppSettings.MaximumRefreshMinutes, settings.RefreshIntervalMinutes);
        Equal(96, settings.CriticalPercent);
        Equal(2, settings.NotifyAtPercent.Length);
        Equal(20, settings.NotifyAtPercent[0]);
        Equal(80, settings.NotifyAtPercent[1]);
        Equal("claude", settings.TrayProviderId);
        Equal(MetricDisplayMode.All, settings.MetricDisplayMode);

        var reloaded = AppSettings.Load();
        Equal(AppSettings.MaximumRefreshMinutes, reloaded.RefreshIntervalMinutes);
        Equal(96, reloaded.CriticalPercent);
        Equal(2, reloaded.NotifyAtPercent.Length);
        Equal("claude", reloaded.TrayProviderId);
        Equal(lastUpdateCheck, reloaded.LastUpdateCheckUtc);

        File.Delete(AppPaths.SettingsFile);
        return Task.CompletedTask;
    }

    private static Task TestProviderOrderAsync()
    {
        var settings = new AppSettings
        {
            ProviderOrder = new[] { "copilot", "codex" },
            HiddenProviders = new[] { "claude" },
        };

        var ordered = settings.OrderProviders(ProviderIds);
        Equal(4, ordered.Count);
        Equal("copilot", ordered[0]);
        Equal("codex", ordered[1]);
        Equal("claude", ordered[2]);
        Equal("gemini", ordered[3]);
        False(settings.IsProviderVisible("claude"));
        True(settings.IsProviderVisible("codex"));

        settings.SetProviderVisible("claude", true);
        True(settings.IsProviderVisible("claude"));
        settings.SetProviderVisible("codex", false);
        False(settings.IsProviderVisible("codex"));
        return Task.CompletedTask;
    }

    private static Task TestSettingsScrollLayoutAsync()
    {
        var settings = new AppSettings { TrayProviderId = "claude" };
        using var form = new SettingsForm(
            settings,
            new[]
            {
                ("codex", "Codex"),
                ("claude", "Claude Code"),
                ("copilot", "GitHub Copilot"),
                ("gemini", "Google Gemini"),
            });
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-10_000, -10_000);
        form.Show();
        // Shorter than its longest page, as on a small screen.
        form.ClientSize = new Size(form.ClientSize.Width, 300);
        form.ShowSection("Appearance");
        Application.DoEvents();
        form.PerformLayout();

        var shell = form.Controls.OfType<TableLayoutPanel>().Single();
        shell.PerformLayout();
        Equal(1, shell.RowCount);

        // The page list sits beside the page, which runs to the bottom of the window: there is
        // no footer, since every change is saved as it is made.
        var navColumn = shell.GetControlFromPosition(0, 0) as TableLayoutPanel
            ?? throw new InvalidOperationException("The search and page list column is missing.");
        True(navColumn.GetControlFromPosition(0, 0) is SettingsSearchBox);
        True(navColumn.GetControlFromPosition(0, 1) is SectionNav);
        // The page scrolls inside a slim-scrollbar frame, which is what the shell lays out.
        var frame = shell.GetControlFromPosition(1, 0) as SlimScrollHost
            ?? throw new InvalidOperationException("The settings content frame is missing.");
        var content = frame.Target as Panel
            ?? throw new InvalidOperationException("The settings content area is missing.");
        Equal(frame.Height, content.Height);
        Equal(shell.ClientSize.Height, frame.Bottom);

        content.PerformLayout();
        if (!content.VerticalScroll.Visible)
        {
            throw new InvalidOperationException(
                $"Expected a vertical scrollbar for {content.DisplayRectangle.Height}px of settings content " +
                $"inside a {content.ClientSize.Height}px viewport.");
        }

        if (content.HorizontalScroll.Visible)
        {
            throw new InvalidOperationException("The settings content unexpectedly requires horizontal scrolling.");
        }

        var settingsTable = content.Controls.OfType<TableLayoutPanel>().Single(table => table.Visible);
        Equal("Appearance", settingsTable.AccessibleName);
        var trayProvider = settingsTable.Controls
            .OfType<ComboBox>()
            .Single(combo => combo.Items.Cast<object>().Any(item => item.ToString() == "Automatic"));
        Equal("Claude Code", trayProvider.SelectedItem!.ToString());

        var finalControl = settingsTable.Controls
            .Cast<Control>()
            .Single(control => settingsTable.GetRow(control) == settingsTable.RowCount - 1);
        content.AutoScrollPosition = new Point(0, content.VerticalScroll.Maximum);
        Application.DoEvents();
        content.PerformLayout();
        var finalControlBottom = settingsTable.Top + finalControl.Bottom;
        if (finalControlBottom > content.ClientSize.Height)
        {
            throw new InvalidOperationException(
                $"The final settings control ends at {finalControlBottom}px after scrolling, " +
                $"outside the {content.ClientSize.Height}px viewport.");
        }

        // Choosing is saving.
        trayProvider.SelectedIndex = trayProvider.Items
            .Cast<object>()
            .Select((item, index) => (Item: item, Index: index))
            .Single(entry => entry.Item.ToString() == "GitHub Copilot")
            .Index;
        Equal("copilot", settings.TrayProviderId);
        return Task.CompletedTask;
    }

    private static void TestAllProvidersTrayTooltip(DateTimeOffset now)
    {
        static ProviderStatus Status(string id, string name, params UsageMetric[] metrics) =>
            new(id, name, new UsageSnapshot("Plan", metrics, DateTimeOffset.Now, id, name), null, false);

        var codex = Status(
            "codex",
            "Codex",
            new UsageMetric("Weekly", UsageMetricKind.Rolling, 22, now.AddDays(3), 10_080),
            new UsageMetric("5-hour", UsageMetricKind.Session, 10, now.AddHours(2), 300));
        var claude = Status(
            "claude",
            "Claude Code",
            new UsageMetric("5-hour", UsageMetricKind.Session, 5, now.AddHours(2), 300),
            new UsageMetric("Weekly", UsageMetricKind.Rolling, 40, now.AddDays(3), 10_080));
        var copilot = Status(
            "copilot",
            "GitHub Copilot",
            new UsageMetric("AI credits", UsageMetricKind.Monthly, 33, now.AddDays(3)),
            new UsageMetric("Chat", UsageMetricKind.Monthly, 0, now.AddDays(3), IsUnlimited: true));
        var gemini = Status(
            "gemini",
            "Gemini",
            new UsageMetric("Gemini Models (5-hour)", UsageMetricKind.Session, 3, now.AddHours(1), 300),
            new UsageMetric("Gemini Models (Weekly)", UsageMetricKind.Rolling, 7, now.AddDays(2), 10_080),
            new UsageMetric("Claude and GPT models (5-hour)", UsageMetricKind.Session, 60, now.AddHours(1), 300),
            new UsageMetric("Claude and GPT models (Weekly)", UsageMetricKind.Rolling, 30, now.AddDays(2), 10_080));
        var credits = Status("credits", "Credits", new UsageMetric("Balance", UsageMetricKind.Balance, null));
        var offline = new ProviderStatus("offline", "Offline", null, "Sign in", false);
        var statuses = new[] { codex, claude, offline, copilot, gemini, credits };
        var settings = new AppSettings { TrayProviderId = "ALL" };

        // Each line carries the popup tile's rings under the editor Status Bar's label, shortest
        // window first, and a multi-group provider reads its busiest group unless one is pinned.
        True(UsageApplicationContext.ShowsAllProviders(settings));
        Equal(
            "UsageAI\nCodex 10% | 22%\nClaude 5% | 40%\nCopilot 33%\nGemini 60% | 30%\nCredits no metered limit",
            UsageApplicationContext.TrayTooltipAll(statuses, settings));
        Equal((60, 60), UsageApplicationContext.TankLevel(statuses, settings));
        settings.SetPopupMetricGroup("gemini", "Gemini Models");
        settings.QuotaDisplay = QuotaDisplay.Remaining;
        Equal(
            "UsageAI\nCodex 90% | 78% left\nClaude 95% | 60% left\nCopilot 67% left\nGemini 97% | 93% left\nCredits no metered limit",
            UsageApplicationContext.TrayTooltipAll(statuses, settings));
        Equal((40, 60), UsageApplicationContext.TankLevel(statuses, settings));
        Equal((0, 0), UsageApplicationContext.TankLevel(new[] { credits }, settings));
        False(UsageApplicationContext.ShowsAllProviders(new AppSettings { TrayProviderId = "codex" }));

        // Providers that would overrun the shell's 127 characters are counted, never cut mid-line.
        var crowded = Enumerable.Range(1, 12)
            .Select(index => codex with { ProviderId = $"provider{index}", ProviderName = $"Provider {index}" })
            .ToArray();
        var tooltip = UsageApplicationContext.TrayTooltipAll(crowded, settings);
        True(tooltip.Length <= 127);
        var lines = tooltip.Split('\n');
        Equal($"+{crowded.Length - (lines.Length - 2)} more", lines[^1]);
        True(lines[1..^1].All(line => line.EndsWith("left", StringComparison.Ordinal)));

        // The tank fills from the bottom and changes colour at the Settings thresholds.
        Theme.Apply(ThemeMode.Dark, 72, 90);
        static Color TankPixel(int used, int fill, double heightFraction)
        {
            using var icon = TrayIconFactory.CreateTank(used, fill, size: 32);
            using var bitmap = icon.ToBitmap();
            return bitmap.GetPixel(16, (int)(32 * heightFraction));
        }

        var tile = Color.FromArgb(31, 31, 31).ToArgb();
        Equal(tile, TankPixel(0, 0, 0.5).ToArgb());
        Equal(Color.FromArgb(96, 205, 255).ToArgb(), TankPixel(10, 25, 0.68).ToArgb());
        Equal(tile, TankPixel(10, 25, 0.5).ToArgb());
        Equal(Color.FromArgb(232, 165, 75).ToArgb(), TankPixel(80, 80, 0.5).ToArgb());
        Equal(Color.FromArgb(240, 96, 90).ToArgb(), TankPixel(95, 95, 0.5).ToArgb());
        Equal(Color.FromArgb(240, 96, 90).ToArgb(), TankPixel(95, 30, 0.68).ToArgb());
        Equal(tile, TankPixel(95, 30, 0.5).ToArgb());

        // The ring takes the status colour too, so a spent quota shown as remaining (an empty
        // tank) still reads as critical rather than as the calm logo.
        Equal(Color.FromArgb(241, 241, 239).ToArgb(), TankPixel(10, 25, 0.79).ToArgb());
        Equal(Theme.DarkWarning.ToArgb(), TankPixel(80, 20, 0.79).ToArgb());
        Equal(Theme.DarkCritical.ToArgb(), TankPixel(100, 0, 0.79).ToArgb());

        // Following one provider, the calm ring wears its colour from the dark palette, whatever
        // the app theme; a warning still overrides it.
        Theme.Apply(ThemeMode.Light, 72, 90);
        using (var claudeTank = TrayIconFactory.CreateTank(10, 10, size: 32, identityColor: Theme.DarkForProvider("claude@1a2b3c4d")))
        using (var claudeBitmap = claudeTank.ToBitmap())
        {
            Equal(Color.FromArgb(222, 155, 112).ToArgb(), claudeBitmap.GetPixel(16, (int)(32 * 0.79)).ToArgb());
        }

        using (var warningTank = TrayIconFactory.CreateTank(80, 80, size: 32, identityColor: Theme.DarkForProvider("codex")))
        using (var warningBitmap = warningTank.ToBitmap())
        {
            Equal(Theme.DarkWarning.ToArgb(), warningBitmap.GetPixel(16, (int)(32 * 0.79)).ToArgb());
        }

        Equal(Color.FromArgb(157, 169, 255).ToArgb(), Theme.DarkForProvider("copilot").ToArgb());
        Equal(Color.FromArgb(100, 170, 255).ToArgb(), Theme.DarkForProvider("gemini").ToArgb());
        Theme.Apply(ThemeMode.Dark, 72, 90);
        using var small = TrayIconFactory.CreateTank(50, 50, size: 16);
        True(small.Width == 16);

        // High Contrast draws every status in one system colour, so the tooltips carry the
        // popup's "!" and "!!" marks instead.
        var hot = Status(
            "claude",
            "Claude Code",
            new UsageMetric("5-hour", UsageMetricKind.Session, 95, now.AddHours(2), 300),
            new UsageMetric("Weekly", UsageMetricKind.Rolling, 75, now.AddDays(3), 10_080));
        var warm = Status("codex", "Codex", new UsageMetric("Weekly", UsageMetricKind.Rolling, 80, now.AddDays(3), 10_080));
        var used = new AppSettings { TrayProviderId = AppSettings.AllProvidersTrayId };
        Equal("UsageAI\nClaude 95% | 75%\nCodex 80%\nCopilot 33%", UsageApplicationContext.TrayTooltipAll(new[] { hot, warm, copilot }, used));
        Theme.SetHighContrastProbe(static () => true);
        try
        {
            Theme.Apply(ThemeMode.Dark, 72, 90);
            Equal(
                "UsageAI\n!! Claude 95% | 75%\n! Codex 80%\nCopilot 33%",
                UsageApplicationContext.TrayTooltipAll(new[] { hot, warm, copilot }, used));
            Equal("UsageAI - Claude: !! 95% used", UsageApplicationContext.TrayTooltip(hot));
            Equal("UsageAI - Copilot: 33% used", UsageApplicationContext.TrayTooltip(copilot));
            Equal(SystemColors.Highlight.ToArgb(), TankPixel(95, 95, 0.5).ToArgb());
        }
        finally
        {
            Theme.SetHighContrastProbe(null);
            Theme.Apply(ThemeMode.Dark, 72, 90);
        }
    }

    private static async Task TestTrayPreviewStagesAsync()
    {
        Theme.Apply(ThemeMode.Dark, 72, 90);
        var (states, _, _) = PreviewRenderer.SampleData(DateTimeOffset.Now);
        var settings = new AppSettings { TrayProviderId = AppSettings.AllProvidersTrayId };
        var stages = new PreviewTrayStages(settings);
        var clients = states.Select(state => new PreviewUsageClient(state, stages, TimeSpan.Zero)).ToArray();

        async Task<(int UsedPercent, int FillPercent)> Poll()
        {
            var polled = new List<ProviderStatus>();
            foreach (var (client, state) in clients.Zip(states))
            {
                polled.Add(state with { Snapshot = await client.GetUsageAsync() });
            }

            return UsageApplicationContext.TankLevel(polled, settings);
        }

        // The preview starts calm and polls repeat the stage; each Refresh the user asks for steps
        // to between warning and critical, then past critical, then round again.
        var calm = await Poll();
        Equal((36, 36), calm);
        Equal(calm, await Poll());
        False(Theme.IsWarningUsage(calm.UsedPercent));
        stages.Advance();
        var warning = await Poll();
        Equal((81, 81), warning);
        True(Theme.IsWarningUsage(warning.UsedPercent) && !Theme.IsCriticalUsage(warning.UsedPercent));
        stages.Advance();
        var critical = await Poll();
        Equal((94, 94), critical);
        True(Theme.IsCriticalUsage(critical.UsedPercent));
        stages.Advance();
        Equal(calm, await Poll());

        // Stages follow thresholds changed in the preview's Settings, up to a full 100%.
        settings.WarningPercent = 85;
        settings.CriticalPercent = 98;
        True(PreviewTrayStages.Targets(settings.WarningPercent, settings.CriticalPercent).SequenceEqual(new[] { 42, 91, 100 }));
        stages.Advance();
        stages.Advance();
        Equal((100, 100), await Poll());
        True(PreviewTrayStages.Targets(89, 90).SequenceEqual(new[] { 44, 89, 94 }));

        // Each poll rebuilds the sample, so reset times stay ahead of the clock.
        var polledAt = DateTimeOffset.Now;
        True((await clients[1].GetUsageAsync()).Metrics.All(metric => metric.ResetsAt is not { } reset || reset > polledAt));

        // Only a Refresh the user asks for raises the stepping event; sleep, unlock and startup
        // refreshes are forced too, which is why the preview no longer steps on a forced refresh.
        settings.GlobalHotkeyEnabled = false;
        using (var context = new UsageApplicationContext(clients, settings, showTrayIcon: false, answerRelaunch: false))
        {
            var raised = 0;
            context.UserRefreshRequested += (_, _) => raised++;
            var menu = (ContextMenuStrip)typeof(UsageApplicationContext)
                .GetField("_menu", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .GetValue(context)!;
            menu.Items.Cast<ToolStripItem>().First(item => item.Text == "Refresh").PerformClick();
            Equal(1, raised);
        }

        // Only metered limits scale, and a scaled one drops usage text that stated sample figures.
        var copilot = PreviewRenderer.Scale(states[2].Snapshot!, 0.5, DateTimeOffset.Now);
        Equal(32, copilot.Metrics[0].UsedPercent);
        Null(copilot.Metrics[0].UsageText);
        Equal(states[2].Snapshot!.Metrics[1], copilot.Metrics[1]);
        Equal("540 of 1,500 left", PreviewRenderer.Scale(states[2].Snapshot!, 1, DateTimeOffset.Now).Metrics[0].UsageText);
        Equal("copilot", clients[2].SignInCommand);
        True(clients[2].AccountUrl.Host.Length > 0);
    }

    private static Task TestTrayProviderSelectionAsync()
    {
        var now = DateTimeOffset.Now;
        var codex = new ProviderStatus(
            "codex",
            "Codex",
            SampleSnapshot(40, now),
            null,
            false);
        var claude = new ProviderStatus(
            "claude",
            "Claude Code",
            SampleSnapshot(80, now) with
            {
                ProviderId = "claude",
                ProviderName = "Claude Code",
            },
            null,
            false);
        var connected = new[] { codex, claude };

        Equal("claude", UsageApplicationContext.SelectTrayStatus(connected, null)!.ProviderId);
        Equal("codex", UsageApplicationContext.SelectTrayStatus(connected, "CODEX")!.ProviderId);
        Equal("claude", UsageApplicationContext.SelectTrayStatus(connected, "copilot")!.ProviderId);
        Null(UsageApplicationContext.SelectTrayStatus(Array.Empty<ProviderStatus>(), "codex"));
        Equal("UsageAI - Claude: 80% used", UsageApplicationContext.TrayTooltip(claude));
        TestAllProvidersTrayTooltip(now);

        using var emptyIcon = TrayIconFactory.Create(
            0,
            size: 16,
            identityColor: Theme.ForProvider("claude"));
        using var emptyBitmap = emptyIcon.ToBitmap();
        var strongPixels = 0;
        for (var y = 0; y < emptyBitmap.Height; y++)
        {
            for (var x = 0; x < emptyBitmap.Width; x++)
            {
                if (emptyBitmap.GetPixel(x, y).A >= 180)
                {
                    strongPixels++;
                }
            }
        }

        True(strongPixels >= 24);
        using var refreshingIcon = TrayIconFactory.CreateRefreshing(90F, size: 16);
        using var refreshingBitmap = refreshingIcon.ToBitmap();
        True(refreshingBitmap.Width == 16 && refreshingBitmap.Height == 16);
        var hasVisibleRefreshPixel = false;
        for (var y = 0; y < refreshingBitmap.Height && !hasVisibleRefreshPixel; y++)
        {
            for (var x = 0; x < refreshingBitmap.Width; x++)
            {
                if (refreshingBitmap.GetPixel(x, y).A > 0)
                {
                    hasVisibleRefreshPixel = true;
                    break;
                }
            }
        }

        True(hasVisibleRefreshPixel);
        return Task.CompletedTask;
    }

    private static Task TestUsageHistoryAsync()
    {
        UsageHistoryStore.Clear();
        var now = DateTimeOffset.Now;
        UsageHistoryStore.Append(new[]
        {
            new UsageSample(now.AddMinutes(-30), "codex", "Session:5-hour", 30),
            new UsageSample(now, "codex", "Session:5-hour", 42),
            new UsageSample(now.AddDays(-30), "codex", "Session:5-hour", 99),
        });

        var loaded = UsageHistoryStore.Load(TimeSpan.FromHours(2));
        Equal(2, loaded.Count);
        Equal(30, loaded[0].UsedPercent);
        Equal(42, loaded[1].UsedPercent);
        Equal("codex", loaded[1].ProviderId);
        Equal("Session:5-hour", loaded[1].MetricKey);

        UsageHistoryStore.Clear();
        Equal(0, UsageHistoryStore.Load(TimeSpan.FromHours(2)).Count);
        return Task.CompletedTask;
    }

    private static Task TestSnapshotCacheAsync()
    {
        var now = DateTimeOffset.Now;
        var snapshot = new UsageSnapshot(
            "Plus",
            new[]
            {
                new UsageMetric("5-hour", UsageMetricKind.Session, 43, now.AddHours(2), 300),
                new UsageMetric("Credits", UsageMetricKind.Balance, null, RemainingText: "$12.50"),
            },
            now,
            "codex",
            "Codex",
            "someone@example.com");

        SnapshotCache.Save(new[] { snapshot });
        var loaded = SnapshotCache.Load();
        Equal(1, loaded.Count);
        Equal("Plus", loaded[0].Plan);
        Equal("someone@example.com", loaded[0].AccountName);
        Equal(2, loaded[0].Metrics.Count);
        Equal(43, loaded[0].Metrics[0].UsedPercent);
        Equal(UsageMetricKind.Session, loaded[0].Metrics[0].Kind);
        Equal("$12.50", loaded[0].Metrics[1].DisplayRemaining);

        SnapshotCache.Clear();
        Equal(0, SnapshotCache.Load().Count);
        return Task.CompletedTask;
    }

    private static Task TestForecastAsync()
    {
        var now = DateTimeOffset.Now;
        var samples = new List<UsageSample>();
        for (var index = 0; index < 6; index++)
        {
            samples.Add(new UsageSample(
                now.AddMinutes(-50 + index * 10),
                "codex",
                "Session:5-hour",
                30 + index * 4));
        }

        var metric = new UsageMetric("5-hour", UsageMetricKind.Session, 50, now.AddHours(4), 300);
        var projection = UsageForecast.Project(samples, "codex", metric, now);
        NotNull(projection);
        True(projection!.PercentPerHour > 20 && projection.PercentPerHour < 28);
        True(projection.BeforeReset);
        True(projection.ExhaustedAt > now && projection.ExhaustedAt < now.AddHours(4));
        return Task.CompletedTask;
    }

    private static Task TestForecastResetAsync()
    {
        var now = DateTimeOffset.Now;
        var samples = new List<UsageSample>
        {
            new(now.AddMinutes(-50), "codex", "Session:5-hour", 80),
            new(now.AddMinutes(-40), "codex", "Session:5-hour", 88),
            new(now.AddMinutes(-30), "codex", "Session:5-hour", 95),
            new(now.AddMinutes(-20), "codex", "Session:5-hour", 3),
            new(now.AddMinutes(-10), "codex", "Session:5-hour", 5),
        };

        // Only the run since the reset counts, and it is too short to project from.
        var metric = new UsageMetric("5-hour", UsageMetricKind.Session, 5, now.AddHours(4), 300);
        Null(UsageForecast.Project(samples, "codex", metric, now));
        return Task.CompletedTask;
    }

    private static Task TestNotificationsAsync()
    {
        var coordinator = new NotificationCoordinator();
        var settings = new AppSettings();
        var now = DateTimeOffset.Now;

        // The first observation is recorded silently, so launching at 70% stays quiet.
        Equal(0, coordinator.Evaluate(SampleSnapshot(70, now), settings, now).Count);

        var crossed = coordinator.Evaluate(SampleSnapshot(85, now), settings, now.AddMinutes(5));
        Equal(1, crossed.Count);
        Equal(AlertLevel.Warning, crossed[0].Level);

        // Still above the same threshold: no repeat.
        Equal(0, coordinator.Evaluate(SampleSnapshot(86, now), settings, now.AddMinutes(10)).Count);

        var critical = coordinator.Evaluate(SampleSnapshot(96, now), settings, now.AddMinutes(15));
        Equal(1, critical.Count);
        Equal(AlertLevel.Critical, critical[0].Level);

        var reset = coordinator.Evaluate(SampleSnapshot(4, now), settings, now.AddMinutes(20));
        Equal(1, reset.Count);
        Equal(AlertLevel.Info, reset[0].Level);
        return Task.CompletedTask;
    }

    private static Task TestPaceAndWindowForecastAsync()
    {
        var now = DateTimeOffset.Parse("2026-11-05T10:00:00Z", CultureInfo.InvariantCulture);
        // A weekly window half over (resets in 3.5 days of 7).
        UsageMetric Weekly(int used, double daysLeft = 3.5) =>
            new("Weekly", UsageMetricKind.Rolling, used, now.AddDays(daysLeft), 10_080);
        var none = Array.Empty<UsageSample>();

        Equal("On pace", UsageForecast.Pace(none, Weekly(48), now)!.Text);
        Equal("20% under pace", UsageForecast.Pace(none, Weekly(30), now)!.Text);
        var over = UsageForecast.Pace(none, Weekly(70), now)!;
        Equal("20% over pace", over.Text);
        True(over.IsOverPace);
        Equal(50, over.ElapsedPercent);

        // No pace without a reset and length, before 5% of the window, at 100%, or with the forecast off.
        Null(UsageForecast.Pace(none, new UsageMetric("Weekly", UsageMetricKind.Rolling, 30, now.AddDays(3)), now));
        Null(UsageForecast.Pace(none, Weekly(1, daysLeft: 6.9), now));
        Null(UsageForecast.Pace(none, Weekly(100), now));
        Null(UsageForecast.Pace(UsageForecast.Disabled, Weekly(30), now));

        // The marker is a position, so it shows from the start of a window and on a full limit too.
        Equal(50F, UsageForecast.EvenPacePercent(Weekly(30), now)!.Value);
        Equal(50F, UsageForecast.EvenPacePercent(Weekly(100), now)!.Value);
        Equal(75F, UsageForecast.EvenPacePercent(Weekly(30), now.AddDays(1.75))!.Value);
        True(UsageForecast.EvenPacePercent(Weekly(1, daysLeft: 6.9), now) is > 1 and < 2);
        Null(UsageForecast.EvenPacePercent(Weekly(30), now.AddDays(4)));
        Null(UsageForecast.EvenPacePercent(new UsageMetric("Weekly", UsageMetricKind.Rolling, 30, now.AddDays(3)), now));
        Null(UsageForecast.EvenPacePercent(new UsageMetric("Credits", UsageMetricKind.Balance, null, now.AddDays(3), 10_080), now));

        // The window's own average projects a run-out without any history: 70% in half a week
        // runs out after about 1.5 more days, before the reset.
        var projection = UsageForecast.ProjectFromWindow(Weekly(70), now)!;
        True(projection.BeforeReset);
        True(Math.Abs((projection.ExhaustedAt - now).TotalDays - 1.5) < 0.01);
        False(UsageForecast.ProjectFromWindow(Weekly(30), now)!.BeforeReset);
        Null(UsageForecast.ProjectFromWindow(Weekly(0), now));

        // Estimate prefers recorded history, falls back to the window, and is silent when disabled.
        NotNull(UsageForecast.Estimate(none, "codex", Weekly(70), now));
        Null(UsageForecast.Estimate(UsageForecast.Disabled, "codex", Weekly(70), now));
        var samples = new[]
        {
            new UsageSample(now.AddHours(-2), "codex", "Rolling:Weekly", 10),
            new UsageSample(now.AddHours(-1), "codex", "Rolling:Weekly", 15),
            new UsageSample(now, "codex", "Rolling:Weekly", 20),
        };
        Equal(5.0, Math.Round(UsageForecast.Estimate(samples, "codex", Weekly(20), now)!.PercentPerHour, 3));

        // History that shows use has stopped is an answer: the window average must not override it
        // with a run-out (70% used early in the window, then flat for hours).
        var flat = new[]
        {
            new UsageSample(now.AddHours(-2), "codex", "Rolling:Weekly", 70),
            new UsageSample(now.AddHours(-1), "codex", "Rolling:Weekly", 70),
            new UsageSample(now, "codex", "Rolling:Weekly", 70),
        };
        NotNull(UsageForecast.ProjectFromWindow(Weekly(70), now));
        Null(UsageForecast.Estimate(flat, "codex", Weekly(70), now));

        // The popup hands the forecast the right source for each setting.
        IReadOnlyList<UsageSample> history = samples;
        True(UsageForecast.IsDisabled(UsagePopupForm.ForecastHistory(new AppSettings { ForecastEnabled = false }, history)));
        Equal(0, UsagePopupForm.ForecastHistory(new AppSettings { HistoryEnabled = false }, history).Count);
        False(UsageForecast.IsDisabled(UsagePopupForm.ForecastHistory(new AppSettings { HistoryEnabled = false }, history)));
        Equal(3, UsagePopupForm.ForecastHistory(new AppSettings(), history).Count);
        return Task.CompletedTask;
    }

    private static Task TestAlertMemorySurvivesRestartAsync()
    {
        var settings = new AppSettings();
        var now = DateTimeOffset.Parse("2026-11-05T10:00:00Z", CultureInfo.InvariantCulture);
        var stateFile = Path.Combine(AppPaths.DataDirectory, $"alert-state-{Guid.NewGuid():N}.json");
        UsageSnapshot Reading(int used, DateTimeOffset resetsAt) => new(
            "Plus",
            new[] { new UsageMetric("5-hour", UsageMetricKind.Session, used, resetsAt, 300) },
            now,
            "codex",
            "Codex");
        var window = now.AddHours(3);
        try
        {
            // A clean install records silently, even well past a threshold.
            var first = new NotificationCoordinator(stateFile);
            Equal(0, first.Evaluate(Reading(70, window), settings, now).Count);
            first.SaveIfChanged(now);
            True(File.Exists(stateFile));

            // Restarted: the limit crossed 95% (the default thresholds are 80 and 95) while UsageAI was closed, so it alerts once.
            var restarted = new NotificationCoordinator(stateFile);
            var crossed = restarted.Evaluate(Reading(96, window), settings, now.AddMinutes(30));
            Equal(1, crossed.Count);
            Equal(AlertLevel.Critical, crossed[0].Level);
            restarted.SaveIfChanged(now.AddMinutes(30));

            // Restarted again in the same window: that alert was already given.
            var again = new NotificationCoordinator(stateFile);
            Equal(0, again.Evaluate(Reading(97, window), settings, now.AddMinutes(40)).Count);

            // A sliding reset that creeps forward by one poll is still the same window...
            Equal(0, again.Evaluate(Reading(98, window.AddMinutes(5)), settings, now.AddMinutes(45)).Count);

            // ...but a rollover that happened while closed re-arms the thresholds: the new window
            // climbed past 95% before UsageAI saw it, so it alerts even though the reading fell.
            again.SaveIfChanged(now.AddMinutes(45));
            var nextWindow = new NotificationCoordinator(stateFile);
            var rolled = nextWindow.Evaluate(Reading(96, window.AddHours(5)), settings, now.AddHours(6));
            Equal(1, rolled.Count);
            Equal(AlertLevel.Critical, rolled[0].Level);

            // Hiding a provider forgets it on disk too, so re-showing it starts silently.
            nextWindow.Forget("codex");
            nextWindow.SaveIfChanged(now.AddHours(6));
            var afterForget = new NotificationCoordinator(stateFile);
            Equal(0, afterForget.Evaluate(Reading(99, window.AddHours(5)), settings, now.AddHours(7)).Count);

            // A damaged file is ignored rather than trusted.
            File.WriteAllText(stateFile, "{not json");
            Equal(0, new NotificationCoordinator(stateFile).Evaluate(Reading(99, window), settings, now).Count);

            // Windows whose reset passed long ago are dropped when saving.
            var pruning = new NotificationCoordinator(stateFile);
            pruning.Evaluate(Reading(10, now.AddDays(-5)), settings, now);
            pruning.SaveIfChanged(now);
            Equal("{}", File.ReadAllText(stateFile));
            True(NotificationCoordinator.StartedNewWindow(
                new NotificationCoordinator.MetricMemory(50, now),
                new UsageMetric("Weekly", UsageMetricKind.Rolling, 1, now.AddHours(2))));
            False(NotificationCoordinator.StartedNewWindow(
                new NotificationCoordinator.MetricMemory(50, null),
                new UsageMetric("Weekly", UsageMetricKind.Rolling, 1, now.AddDays(7))));
        }
        finally
        {
            File.Delete(stateFile);
        }

        return Task.CompletedTask;
    }

    private static Task TestUpdateComparisonAsync()
    {
        True(UpdateChecker.IsNewer("v0.5.0", "0.4.0"));
        True(UpdateChecker.IsNewer("0.4.1", "0.4.0"));
        False(UpdateChecker.IsNewer("v0.3.0", "0.4.0"));
        False(UpdateChecker.IsNewer("v0.4.0", "0.4.0"));
        False(UpdateChecker.IsNewer("not-a-version", "0.4.0"));
        return Task.CompletedTask;
    }

    private static Task TestMetricDisplaySelectionAsync()
    {
        var metrics = new UsageMetric[]
        {
            new("Balance", UsageMetricKind.Balance, null, RemainingText: "$4"),
            new("Session first", UsageMetricKind.Session, 70),
            new("Rolling low", UsageMetricKind.Rolling, 40),
            new("Session tie", UsageMetricKind.Session, 70),
            new("Rolling high", UsageMetricKind.Rolling, 91),
            new("Unlimited", UsageMetricKind.Monthly, 0, IsUnlimited: true),
            new("Monthly", UsageMetricKind.Monthly, 12),
        };

        True(ReferenceEquals(metrics, UsageMetricSelection.Select(metrics, MetricDisplayMode.All)));
        var metered = UsageMetricSelection.Select(metrics, MetricDisplayMode.MeteredOnly);
        Equal("Session first|Rolling low|Session tie|Rolling high|Monthly", string.Join('|', metered.Select(metric => metric.Name)));
        var important = UsageMetricSelection.Select(metrics, MetricDisplayMode.ImportantOnly);
        Equal("Session first|Rolling high|Monthly", string.Join('|', important.Select(metric => metric.Name)));
        True(ReferenceEquals(metrics, UsageMetricSelection.Select(metrics, (MetricDisplayMode)999)));

        var now = DateTimeOffset.Now;
        var snapshot = new UsageSnapshot("Free", new[] { metrics[0] }, now, "codex", "Codex");
        var status = new ProviderStatus("codex", "Codex", snapshot, null, false);
        using var filteredEmpty = new UsageLedger(
            new[] { status },
            MetricDisplayMode.MeteredOnly,
            QuotaDisplay.Used,
            Array.Empty<UsageSample>())
        {
            Width = 520,
        };
        True(filteredEmpty.AccessibleDescription!.Contains("No metered limits reported", StringComparison.Ordinal));
        using var bitmap = new Bitmap(filteredEmpty.Width, filteredEmpty.Height);
        filteredEmpty.DrawToBitmap(bitmap, filteredEmpty.ClientRectangle);
        True(filteredEmpty.Height > 0);
        return Task.CompletedTask;
    }

    private static Task TestReleaseNotesAsync()
    {
        const string markdown = """
            # Changelog
            ## [Unreleased]
            ### Added
            - Hidden draft
            ## [1.4.0] - 2026-09-01
            ### Added
            - Current feature with a
              wrapped continuation.
            ### Removed
            - Ignored category
            ## [1.3.0] - 2026-08-01
            ### Fixed
            - Prior fix
            ## [1.2.0] - 2026-07-01
            ### Security
            - Safer boundary
            ## [1.1.0] - 2026-06-01
            ### Changed
            - Older change
            ## [not-a-version]
            ### Added
            - Malformed
            """;
        var releases = ReleaseNotes.Parse(markdown);
        Equal(4, releases.Count);
        Equal("Current feature with a wrapped continuation.", releases[0].Sections[0].Bullets[0]);
        False(releases.SelectMany(release => release.Sections).Any(section => section.Heading == "Removed"));
        var skipped = ReleaseNotes.ForUpgrade(releases, "1.4.0", new Version(1, 0));
        Equal(3, skipped.Releases.Count);
        True(skipped.HasOlderSkipped);
        Equal("1.4.0", skipped.Releases[0].DisplayVersion);
        Equal(0, ReleaseNotes.Parse(new string('x', ReleaseNotes.MaximumInputCharacters + 1)).Count);
        True(ReleaseNotes.LoadBundled().Any(release => release.DisplayVersion == AppIdentity.Version));

        if (File.Exists(AppPaths.SettingsFile)) File.Delete(AppPaths.SettingsFile);
        var cleanSettings = new AppSettings();
        var beforeForms = Application.OpenForms.Count;
        var clean = UpgradeNotice.Create(cleanSettings, profileExisted: false, "1.4.0", releases);
        Null(clean.Pending);
        Equal("1.4.0", cleanSettings.LastRunVersion);
        Equal(beforeForms, Application.OpenForms.Count);

        var preTracking = UpgradeNotice.Create(new AppSettings(), profileExisted: true, "1.4.0", releases);
        NotNull(preTracking.Pending);
        Equal(1, preTracking.Pending!.Releases.Count);

        var single = UpgradeNotice.Create(
            new AppSettings { LastRunVersion = "1.3.0" },
            profileExisted: true,
            "1.4.0",
            releases);
        Equal(1, single.Pending!.Releases.Count);

        var upgradeSettings = new AppSettings { LastRunVersion = "1.1.0" };
        var upgrade = UpgradeNotice.Create(upgradeSettings, profileExisted: true, "1.4.0", releases);
        NotNull(upgrade.Pending);
        Equal(3, upgrade.Pending!.Releases.Count);
        upgrade.MarkDisplayed("1.4.0");
        Null(upgrade.Pending);
        Equal("1.4.0", AppSettings.Load().LastRunVersion);

        var corrupt = new AppSettings { LastRunVersion = "broken" };
        Null(UpgradeNotice.Create(corrupt, true, "1.4.0", releases).Pending);
        Equal("1.4.0", corrupt.LastRunVersion);
        Null(UpgradeNotice.Create(
            new AppSettings { LastRunVersion = "1.4.0" },
            true,
            "1.4.0",
            releases).Pending);
        var downgrade = new AppSettings { LastRunVersion = "2.0.0" };
        Null(UpgradeNotice.Create(downgrade, true, "1.4.0", releases).Pending);
        Equal("1.4.0", downgrade.LastRunVersion);

        var fallback = new WhatsNewSummary(Array.Empty<ReleaseNotesVersion>(), "1.4.0", 0);
        using var form = new WhatsNewForm(fallback)
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-10_000, -10_000),
        };
        form.Show();
        Application.DoEvents();
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, form.ClientRectangle);
        True(form.Controls.Count > 0);
        form.Hide();
        File.Delete(AppPaths.SettingsFile);
        return Task.CompletedTask;
    }

    /// <summary>
    /// The card paints its own text, and a point-sized font is rasterised once at the DPI the
    /// process started on. Geometry followed <see cref="Control.DeviceDpi"/> to a second monitor
    /// while that text stayed at the primary monitor's scale, which left the dashboard full of gaps
    /// and squeezed every four-metric provider out of the full row layout.
    /// </summary>
    private static Task TestCardDpiTypographyAsync()
    {
        using (var mono96 = Typography.Mono(13.5F, 96))
        using (var mono192 = Typography.Mono(13.5F, 192))
        using (var text96 = Typography.Text(8.5F, 96))
        using (var text192 = Typography.Text(8.5F, 192))
        {
            Equal(GraphicsUnit.Pixel, mono96.Unit);
            Equal(GraphicsUnit.Pixel, text96.Unit);
            True(Math.Abs(mono192.Size - (2 * mono96.Size)) < 0.01F);
            True(Math.Abs(text192.Size - (2 * text96.Size)) < 0.01F);

            var narrow = TextRenderer.MeasureText("0% USED", mono96);
            var wide = TextRenderer.MeasureText("0% USED", mono192);
            True(wide.Width >= narrow.Width * 1.8 && wide.Height >= narrow.Height * 1.8);
        }

        // Point sizes and DPI are both clamped, so an absurd monitor scale still yields a face.
        True(Typography.PixelSize(13.5F, 96) > Typography.PixelSize(13.5F, 48));
        Equal(Typography.PixelSize(13.5F, 48), Typography.PixelSize(13.5F, 24));
        Equal(Typography.PixelSize(13.5F, 600), Typography.PixelSize(13.5F, 4800));
        Equal(Typography.PixelSize(48F, 96), Typography.PixelSize(400F, 96));

        var now = DateTimeOffset.Now;
        var snapshot = new UsageSnapshot(
            "Google AI Pro",
            new UsageMetric[]
            {
                new("GEMINI MODELS (5-HOUR)", UsageMetricKind.Session, 12, now.AddHours(2)),
                new("GEMINI MODELS (WEEKLY)", UsageMetricKind.Rolling, 30, now.AddDays(6)),
                new("CLAUDE AND GPT MODELS (5-HOUR)", UsageMetricKind.Session, 44, now.AddHours(2)),
                new("CLAUDE AND GPT MODELS (WEEKLY)", UsageMetricKind.Rolling, 61, now.AddDays(6)),
            },
            now,
            "gemini",
            "Google Gemini");
        var status = new ProviderStatus("gemini", "Google Gemini", snapshot, null, false);
        var history = snapshot.Metrics
            .SelectMany(metric => new[]
            {
                new UsageSample(now.AddMinutes(-40), "gemini", $"{metric.Kind}:{metric.Name}", 5),
                new UsageSample(now.AddMinutes(-20), "gemini", $"{metric.Kind}:{metric.Name}", 9),
            })
            .ToArray();

        // Painting the same headline at two DPIs has to scale the text with the geometry. The value
        // is right-aligned against a fixed inset, so how far left its ink reaches is exactly the
        // width of the painted face: a face pinned to whichever DPI this machine runs at would
        // measure the same on both cards instead of twice as wide on the larger one.
        // One short-labelled metric, so the only ink on the right of the row is the headline itself.
        var single = new ProviderStatus(
            "codex",
            "Codex",
            new UsageSnapshot(
                "Plus",
                new UsageMetric[] { new("5-HOUR", UsageMetricKind.Session, 44, now.AddHours(2)) },
                now,
                "codex",
                "Codex"),
            null,
            false);

        // Painting the same table at two DPIs has to scale the text with the geometry: every
        // glyph doubles in both directions, so the ink in a row grows about four times. A face
        // pinned to whichever DPI this machine started at would leave the ink nearly unchanged.
        var ink = new Dictionary<int, int>();
        foreach (var dpi in new[] { 96, 192 })
        {
            var scale = new LayoutScale(dpi);
            using var ledger = new UsageLedger(
                new[] { single },
                MetricDisplayMode.All,
                QuotaDisplay.Used,
                Array.Empty<UsageSample>(),
                dpi)
            {
                Width = scale[700],
            };
            Equal(scale[32] + scale[46] + scale[40], ledger.NaturalHeight);
            using var bitmap = new Bitmap(ledger.Width, ledger.Height);
            ledger.DrawToBitmap(bitmap, ledger.ClientRectangle);
            ink[dpi] = InkPixels(bitmap, new Rectangle(0, scale[32 + 46], bitmap.Width, scale[40]));
        }

        var growth = ink[192] / (double)ink[96];
        True(growth is > 3.0 and < 5.0);

        // A provider with two model groups gets a sub-heading per group, and the table's height
        // is known before it is laid out: it never depends on the width.
        foreach (var dpi in new[] { 96, 192 })
        {
            var scale = new LayoutScale(dpi);
            using var grouped = new UsageLedger(new[] { status }, MetricDisplayMode.All, QuotaDisplay.Used, history, dpi)
            {
                Width = scale[340],
            };
            Equal(scale[32] + scale[46] + (2 * scale[28]) + (4 * scale[40]), grouped.NaturalHeight);
            grouped.Width = scale[900];
            Equal(scale[32] + scale[46] + (2 * scale[28]) + (4 * scale[40]), grouped.NaturalHeight);
        }

        // A tile or table measured before it knew its monitor takes its own height back on every
        // hook WinForms offers for the moment a control learns which monitor it is really on: the
        // popup and dashboard size themselves by adding those heights up.
        foreach (var hook in new[] { "OnHandleCreated", "OnDpiChangedAfterParent", "RescaleConstantsForDpi" })
        {
            using var tile = new ProviderTile(single) { Width = 340 };
            Equal(new LayoutScale(tile.DeviceDpi)[156], tile.NaturalHeight);
            tile.Height = 10;
            InvokeHook(tile, hook);
            Equal(tile.NaturalHeight, tile.Height);

            using var table = new UsageLedger(new[] { status }, MetricDisplayMode.All, QuotaDisplay.Used, history) { Width = 340 };
            table.Height = 10;
            InvokeHook(table, hook);
            Equal(table.NaturalHeight, table.Height);
        }

        return Task.CompletedTask;
    }

    /// <summary>Pixels in <paramref name="band"/> that differ from the band's most common colour.</summary>
    private static int InkPixels(Bitmap bitmap, Rectangle band)
    {
        var histogram = new Dictionary<int, int>();
        for (var y = band.Top; y < band.Bottom; y++)
        {
            for (var x = band.Left; x < band.Right; x++)
            {
                var argb = bitmap.GetPixel(x, y).ToArgb();
                histogram[argb] = histogram.GetValueOrDefault(argb) + 1;
            }
        }

        var surface = histogram.MaxBy(entry => entry.Value).Key;
        return histogram.Where(entry => entry.Key != surface).Sum(entry => entry.Value);
    }

    private static void InvokeHook(Control target, string name) =>
        target.GetType()
            .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(
                target,
                name == "RescaleConstantsForDpi"
                    ? new object?[] { target.DeviceDpi * 2, target.DeviceDpi }
                    : new object?[] { EventArgs.Empty });

    private static void SetPrivateField(object target, string name, object value) =>
        target.GetType()
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(target, value);

    private static Task TestHighContrastAndDpiAsync()
    {
        try
        {
            Theme.SetHighContrastProbe(static () => true);
            Theme.Apply(ThemeMode.Dark, 72, 90);
            True(Theme.IsHighContrast);
            Equal(SystemColors.Window.ToArgb(), Theme.Night.ToArgb());
            Equal(SystemColors.WindowText.ToArgb(), Theme.ForProvider("claude").ToArgb());
            Equal("! ", Theme.UsageCue(72));
            Equal("!! ", Theme.UsageCue(90));
            Equal(string.Empty, Theme.UsageCue(71));

            foreach (var dpi in new[] { 96, 192, 288 })
            {
                var scale = new LayoutScale(dpi);
                Equal(dpi / 96F, scale.Factor);
                Equal(dpi, scale[96]);
                True(scale.Rect(2, 3, 40, 20).Width > 0);
                Equal(scale[12], new LayoutScale(dpi)[12]);

                var now = DateTimeOffset.Now;
                var snapshot = new UsageSnapshot(
                    "A representative plan with a long label",
                    new UsageMetric[]
                    {
                        new("Session", UsageMetricKind.Session, 92, now.AddHours(2)),
                        new("Balance", UsageMetricKind.Balance, null, RemainingText: "$5"),
                    },
                    now,
                    "codex",
                    "Codex");
                var status = new ProviderStatus("codex", "Codex", snapshot, null, false);
                using var popup = new UsagePopupForm(new AppSettings(), dpi)
                {
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(-10_000, -10_000),
                };
                popup.SetMode(DashboardMode.Full);
                popup.SetStates(new[] { status }, false, now, Array.Empty<UsageSample>());
                popup.Show();
                Application.DoEvents();
                using (var popupBitmap = new Bitmap(popup.ClientSize.Width, popup.ClientSize.Height))
                {
                    popup.DrawToBitmap(popupBitmap, popup.ClientRectangle);
                }
                True(popup.ClientSize.Width > 0 && popup.ClientSize.Height > 0);
                popup.Hide();

                using var settings = new SettingsForm(
                    new AppSettings(),
                    new[] { ("codex", "Codex"), ("claude", "Claude Code") },
                    _ => Task.FromResult(new UpdateCheckResult(true, null)),
                    _ => Task.CompletedTask,
                    dpi)
                {
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(-10_000, -10_000),
                };
                settings.Show();
                Application.DoEvents();
                using (var settingsBitmap = new Bitmap(settings.ClientSize.Width, settings.ClientSize.Height))
                {
                    settings.DrawToBitmap(settingsBitmap, settings.ClientRectangle);
                }
                True(settings.ClientSize.Width > 0 && settings.ClientSize.Height > 0);
                settings.Hide();

                var summary = new WhatsNewSummary(Array.Empty<ReleaseNotesVersion>(), "1.4.0", 0);
                using var whatsNew = new WhatsNewForm(summary, dpi)
                {
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(-10_000, -10_000),
                };
                whatsNew.Show();
                Application.DoEvents();
                using (var notesBitmap = new Bitmap(whatsNew.ClientSize.Width, whatsNew.ClientSize.Height))
                {
                    whatsNew.DrawToBitmap(notesBitmap, whatsNew.ClientRectangle);
                }
                True(whatsNew.ClientSize.Width > 0 && whatsNew.ClientSize.Height > 0);
                whatsNew.Hide();
            }

            Equal(400, LayoutScale.ScaleBetweenDpis(200, 96, 192));
            Equal(100, LayoutScale.ScaleBetweenDpis(200, 192, 96));
            Equal(0, LayoutScale.ScaleBetweenDpis(-20, 96, 192));
        }
        finally
        {
            Theme.SetHighContrastProbe(null);
            Theme.Apply(ThemeMode.Dark, 72, 90);
        }
        return Task.CompletedTask;
    }

    private static UsageSnapshot SampleSnapshot(int usedPercent, DateTimeOffset at) =>
        new(
            "Plus",
            new[] { new UsageMetric("5-hour", UsageMetricKind.Session, usedPercent, at.AddHours(3), 300) },
            at,
            "codex",
            "Codex");

    private static string GeminiCredentialJson(string accessToken, string refreshToken) =>
        $$"""
        {
          "access_token": "{{accessToken}}",
          "refresh_token": "{{refreshToken}}",
          "id_token": "old-id-token",
          "expiry_date": 1000,
          "custom": "keep-this-value"
        }
        """;

    private static string CreateTestDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "UsageAI.SecurityTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void DeleteTestDirectory(string directory)
    {
        var fullPath = Path.GetFullPath(directory);
        var expectedRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "UsageAI.SecurityTests"));
        if (!fullPath.StartsWith(expectedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Refusing to remove an unexpected test path.");
        }

        if (Directory.Exists(fullPath))
        {
            Directory.Delete(fullPath, recursive: true);
        }
    }

    private static async Task ThrowsAsync<TException>(Func<Task> action)
        where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    private static void Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    private static void True(
        bool value,
        [System.Runtime.CompilerServices.CallerFilePath] string file = "",
        [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!value)
        {
            throw new InvalidOperationException($"Expected true at {Path.GetFileName(file)}:{line}.");
        }
    }

    private static void False(
        bool value,
        [System.Runtime.CompilerServices.CallerFilePath] string file = "",
        [System.Runtime.CompilerServices.CallerLineNumber] int line = 0) => True(!value, file, line);

    private static void Null(object? value)
    {
        if (value is not null)
        {
            throw new InvalidOperationException($"Expected null, got '{value}'.");
        }
    }

    private static void NotNull(object? value)
    {
        if (value is null)
        {
            throw new InvalidOperationException("Expected a value, got null.");
        }
    }

    private static Task TestPrimaryMetricTrayTooltipAsync()
    {
        var now = DateTimeOffset.Now;
        var snapshot = new UsageSnapshot(
            "Claude Pro",
            new[]
            {
                new UsageMetric("5-hour", UsageMetricKind.Session, 8, now.AddHours(3), 300),
                new UsageMetric("Weekly", UsageMetricKind.Rolling, 92, now.AddDays(4), 10_080),
            },
            now,
            "claude",
            "Claude Code");
        var status = new ProviderStatus("claude", "Claude Code", snapshot, null, false);
        var competingSnapshot = new UsageSnapshot(
            "Plus",
            new[]
            {
                new UsageMetric("5-hour", UsageMetricKind.Session, 40, now.AddHours(2), 300),
                new UsageMetric("Weekly", UsageMetricKind.Rolling, 40, now.AddDays(3), 10_080),
            },
            now,
            "codex",
            "Codex");
        var competingStatus = new ProviderStatus("codex", "Codex", competingSnapshot, null, false);
        var statuses = new[] { status, competingStatus };

        Equal("UsageAI - Claude: 8% used", UsageApplicationContext.TrayTooltip(status));
        Equal(8, UsageApplicationContext.TrayUsedPercent(status));
        Equal("codex", UsageApplicationContext.SelectTrayStatus(statuses, null)!.ProviderId);
        Equal("claude", UsageApplicationContext.SelectTrayStatus(statuses, "claude")!.ProviderId);
        // The tray follows each provider's primary window, but the popup headline names the
        // busiest limit of all, so Claude's weekly window at 92% is not hidden behind Codex's 40%.
        var headline = UsagePopupForm.SelectHeadlineMetric(statuses)!.Value;
        Equal("claude", headline.Status.ProviderId);
        Equal("Weekly", headline.Metric.Name);
        return Task.CompletedTask;
    }

    private static Task TestThemeUsageColorsAsync()
    {
        // One calm colour below the warning threshold: only a limit at risk draws the eye.
        Equal(Theme.Success, Theme.ForUsage(8));
        Equal(Theme.Success, Theme.ForUsage(45));
        Equal(Theme.Success, Theme.ForUsage(50));
        Equal(Theme.Success, Theme.ForUsage(70));
        Equal(Theme.Warning, Theme.ForUsage(75));
        Equal(Theme.Critical, Theme.ForUsage(92));

        // A fine figure reads as ordinary text, so colour on a number always means attention.
        Equal(Theme.Text, Theme.TextForUsage(70));
        Equal(Theme.WarningText, Theme.TextForUsage(75));
        Equal(Theme.CriticalText, Theme.TextForUsage(92));

        using var filledIcon = TrayIconFactory.Create(
            45,
            size: 24,
            identityColor: Theme.ForProvider("claude"));
        using var bitmap = filledIcon.ToBitmap();
        True(bitmap.Width == 24 && bitmap.Height == 24);
        return Task.CompletedTask;
    }

    private static Task TestRedesignFoundationAsync()
    {
        // Critical is decided by percentage, never by colour: High Contrast paints every status
        // in WindowText, which once made a 60% limit look critical.
        Theme.SetHighContrastProbe(static () => true);
        try
        {
            Theme.Apply(ThemeMode.Dark, 72, 90);
            Equal(Theme.Success, Theme.Critical);
            False(Theme.IsCriticalUsage(60));
            True(Theme.IsCriticalUsage(90));
        }
        finally
        {
            Theme.SetHighContrastProbe(null);
            Theme.Apply(ThemeMode.Dark, 72, 90);
        }

        // A pale accent on a light window and a deep one on a dark window are both moved until
        // the button stands out (3:1) and its label reads (4.5:1).
        foreach (var (accent, dark) in new[]
                 {
                     (Color.FromArgb(255, 214, 10), false),
                     (Color.FromArgb(255, 241, 118), false),
                     (Color.FromArgb(10, 20, 80), true),
                     (Color.FromArgb(0, 103, 192), false),
                 })
        {
            var legible = Theme.LegibleAccent(accent, dark);
            var background = dark ? Theme.Night : Color.White;
            True(Theme.ContrastRatio(legible, background) >= 3);
            True(Math.Max(
                Theme.ContrastRatio(legible, Color.FromArgb(12, 16, 22)),
                Theme.ContrastRatio(legible, Color.FromArgb(250, 252, 255))) >= 4.5);
        }

        // Windows' own light-mode accent already passes and is left exactly as Windows draws it.
        Equal(Color.FromArgb(0, 103, 192), Theme.LegibleAccent(Color.FromArgb(0, 103, 192), dark: false));
        True(Math.Abs(Theme.ContrastRatio(Color.Black, Color.White) - 21) < 0.01);

        // Preview settings never reach the user's file, whatever the window saves.
        var path = AppPaths.SettingsFile;
        var before = File.Exists(path) ? File.ReadAllText(path) : null;
        new AppSettings { IsEphemeral = true, RefreshIntervalMinutes = 77, DashboardBounds = EphemeralBounds }.Save();
        Equal(before, File.Exists(path) ? File.ReadAllText(path) : null);

        Equal("dashboard", global::UsageAI.Program.ValueAfter(PreviewDashboardArgs, "--preview-window"));
        Equal<string?>(null, global::UsageAI.Program.ValueAfter(PreviewFlagFollowedByFlagArgs, "--preview-window"));
        Equal<string?>(null, global::UsageAI.Program.ValueAfter(TrailingThemeFlagArgs, "--theme"));
        return Task.CompletedTask;
    }

    private static void TryRemoveDataDirectory()
    {
        try
        {
            if (Directory.Exists(AppPaths.DataDirectory))
            {
                DeleteTestDirectory(AppPaths.DataDirectory);
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidOperationException)
        {
            // A leftover scratch directory is harmless.
        }
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
        }
    }
}
