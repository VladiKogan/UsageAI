using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Win32;
using UsageAI.Models;
using UsageAI.Services;
using UsageAI.UI;

namespace UsageAI.Tests;

internal static class CoverageExpansionTests
{
    private static readonly string[] SingleSegment = { "Only" };
    private static readonly string[] IconProviderIds = { "codex", "claude", "copilot", "gemini" };
    private static readonly string[] CopilotTokenPair = { "token-one", "token-two" };
    private static readonly string[] SingleCopilotToken = { "synthetic-copilot-token" };
    private static readonly ushort[] CandidatePorts = { 51_234, 51_234, 51_235 };
    private static readonly ushort[] OwnedCandidatePort = { 51_234 };
    private static readonly ushort[] UnrelatedCandidatePort = { 1 };
    private static readonly string[] PreviewDpi96Args = { "--render-preview", "preview.png", "--dpi", "96" };
    private static readonly string[] PreviewDpi192Args = { "--dpi", "192" };
    private static readonly string[] PreviewDpi288Args = { "--dpi", "288" };
    private static readonly string[] PreviewDpiInvalidArgs = { "--dpi", "144" };
    private static readonly string[] MissingFontStack = { "UsageAI missing one", "UsageAI missing two" };

    public static Task TestModelFormattingAsync()
    {
        var now = DateTimeOffset.Now;
        Equal(string.Empty, UsageFormatting.RelativeReset(null, now));
        Equal("resetting now", UsageFormatting.RelativeReset(now, now));
        Equal("resets in 2d 3h", UsageFormatting.RelativeReset(now.AddDays(2).AddHours(3), now));
        Equal("resets in 4h 12m", UsageFormatting.RelativeReset(now.AddHours(4).AddMinutes(12), now));
        Equal("resets in 1m", UsageFormatting.RelativeReset(now.AddSeconds(20), now));
        True(UsageFormatting.AbsoluteReset(now.AddHours(2), now, CultureInfo.CurrentCulture).Length > 0);
        True(UsageFormatting.AbsoluteReset(now.AddDays(2), now, CultureInfo.CurrentCulture).Length > 0);
        Equal(string.Empty, UsageFormatting.AbsoluteReset(null, now, CultureInfo.CurrentCulture));

        // A Hebrew or Korean clock keeps its 24- or 12-hour form, but the words stay English.
        var friday = new DateTimeOffset(2026, 10, 30, 21, 52, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 10, 30, 21, 52, 0)));
        var monday = friday.AddDays(-4);
        Equal("Fri 21:52", UsageFormatting.AbsoluteReset(friday, monday, CultureInfo.GetCultureInfo("he-IL")));
        Equal("Fri 9:52 PM", UsageFormatting.AbsoluteReset(friday, monday, CultureInfo.GetCultureInfo("en-US")));
        True(UsageFormatting.AbsoluteReset(friday, monday, CultureInfo.GetCultureInfo("ko-KR")).StartsWith("Fri ", StringComparison.Ordinal));
        False(UsageFormatting.AbsoluteReset(friday, monday, CultureInfo.GetCultureInfo("ko-KR")).Contains('오'));
        Equal("21:52", UsageFormatting.AbsoluteReset(friday, friday.AddHours(-2), CultureInfo.GetCultureInfo("he-IL")));
        Equal("just now", UsageFormatting.Age(now.AddSeconds(-10), now));
        Equal("42 min ago", UsageFormatting.Age(now.AddMinutes(-42), now));
        Equal("3h ago", UsageFormatting.Age(now.AddHours(-3), now));
        Equal("2d ago", UsageFormatting.Age(now.AddDays(-2), now));

        var quota = new UsageMetric(
            "Session",
            UsageMetricKind.Session,
            120,
            now.AddHours(1),
            300,
            UsageText: "custom detail");
        Equal(0, quota.RemainingPercent);
        Equal("100% USED", quota.DisplayUsed);
        Equal("custom detail", quota.DisplaySecondary);
        Equal("Session:Session", quota.Key);

        var unlimited = new UsageMetric(
            "Chat",
            UsageMetricKind.Monthly,
            0,
            IsUnlimited: true);
        False(unlimited.HasQuota);
        Equal("UNLIMITED", unlimited.DisplayUsed);
        Equal("UNLIMITED", unlimited.DisplayRemaining);
        Equal("No limit reported", unlimited.DisplayUsage);

        var balance = new UsageMetric(
            "Credits",
            UsageMetricKind.Balance,
            null,
            RemainingText: "$9.50",
            UsageText: "Available balance");
        Equal("$9.50", balance.DisplayUsed);
        Equal("Available balance", balance.DisplaySecondary);

        var snapshot = new UsageSnapshot(
            "Pro",
            new[] { balance, quota, unlimited },
            now,
            "test",
            "Test Provider",
            "person@example.com");
        Equal(quota, snapshot.Primary);
        Equal(120, snapshot.HighestUsedPercent);
        var diagnostic = snapshot.ToDiagnosticJson();
        True(diagnostic.Contains("\"ProviderId\": \"test\"", StringComparison.Ordinal));
        True(diagnostic.Contains("\"Kind\": \"Session\"", StringComparison.Ordinal));

        var emptySnapshot = snapshot with { Metrics = Array.Empty<UsageMetric>() };
        Null(emptySnapshot.Primary);
        Equal(0, emptySnapshot.HighestUsedPercent);

        var loading = new ProviderStatus("test", "Test", null, null, true);
        Equal("Refreshing", loading.StatusText);
        False(loading.IsConnected);

        var disconnected = loading with { IsLoading = false };
        Equal("Not connected", disconnected.StatusText);

        var connected = disconnected with { Snapshot = snapshot };
        Equal("Connected", connected.StatusText);
        True(connected.IsConnected);
        False(connected.IsStale);

        var stale = connected with { Error = "temporary failure" };
        Equal("Stale", stale.StatusText);
        True(stale.IsStale);
        var attemptedAt = now.AddMinutes(-2);
        stale = stale with { LastAttemptedAt = attemptedAt };
        Equal(
            "1 provider stale · checked 2 min ago",
            UsagePopupForm.RefreshSummary(
                new[] { connected, stale },
                isRefreshing: false,
                lastRefreshed: now,
                now));
        Equal(
            "Updated just now",
            UsagePopupForm.RefreshSummary(
                new[] { connected },
                isRefreshing: false,
                lastRefreshed: now,
                now));
        Equal("retry due", UsageFormatting.RetryCountdown(now, now));
        Equal("retry in 2m", UsageFormatting.RetryCountdown(now.AddSeconds(90), now));
        return Task.CompletedTask;
    }

    public static async Task TestRefreshOrchestrationAsync()
    {
        UsageHistoryStore.Clear();
        SnapshotCache.Clear();
        var now = DateTimeOffset.Now;
        SnapshotCache.Save(new[] { Snapshot("alpha", "Alpha", 15, now.AddMinutes(-10)) });

        var alpha = new QueueUsageClient("alpha", "Alpha");
        alpha.Enqueue(Snapshot("alpha", "Alpha", 70, now));
        alpha.Enqueue(Snapshot("alpha", "Alpha", 85, now.AddMinutes(1)));
        alpha.Enqueue(Snapshot("alpha", "Alpha", 5, now.AddMinutes(2)));

        var beta = new QueueUsageClient("beta", "Beta");
        beta.Enqueue(new GeminiUsageException("Beta asked us to wait.")
        {
            RetryAfter = TimeSpan.FromHours(1),
        });
        beta.Enqueue(Snapshot("beta", "Beta", 25, now.AddMinutes(2)));

        var hidden = new QueueUsageClient("hidden", "Hidden");
        hidden.Enqueue(Snapshot("hidden", "Hidden", 50, now));

        var settings = new AppSettings
        {
            RefreshIntervalMinutes = 1,
            SlowRefreshWhenHidden = false,
            HistoryEnabled = true,
            NotificationsEnabled = true,
            NotifyAtPercent = new[] { 80, 95 },
            WarningPercent = 80,
            CriticalPercent = 95,
            HiddenProviders = new[] { "hidden" },
            ProviderOrder = new[] { "beta", "alpha" },
        };

        using var service = new UsageRefreshService(new IUsageClient[] { alpha, beta, hidden }, settings);
        Equal(2, service.Statuses.Count);
        Equal("beta", service.Statuses[0].ProviderId);
        var cachedAlpha = service.Statuses.Single(status => status.ProviderId == "alpha");
        Equal(15, cachedAlpha.Snapshot!.Primary!.UsedPercent);
        Equal("Showing the last saved reading.", cachedAlpha.Error);
        True(service.IsDue(DateTimeOffset.Now));

        var updates = 0;
        var alerts = new List<UsageAlert>();
        service.Updated += (_, _) => updates++;
        service.AlertsRaised += (_, eventArgs) => alerts.AddRange(eventArgs.Alerts);

        await service.RefreshAsync(force: false, anyWindowVisible: true);
        Equal(1, alpha.CallCount);
        Equal(1, beta.CallCount);
        Equal(0, hidden.CallCount);
        False(service.IsRefreshing);
        NotNull(service.LastRefreshed);
        False(service.IsDue(DateTimeOffset.Now));
        Equal(1, service.History.Count);
        Equal("Beta asked us to wait.", service.Statuses[0].Error);
        NotNull(service.Statuses[0].LastAttemptedAt);
        NotNull(service.Statuses[0].NextRetryAt);
        Equal(70, service.Statuses[1].Snapshot!.Primary!.UsedPercent);

        // Successful providers remain eligible, while a throttled provider is skipped.
        await service.RefreshAsync(force: false, anyWindowVisible: false);
        Equal(2, alpha.CallCount);
        Equal(1, beta.CallCount);
        Equal(1, alerts.Count);
        Equal(AlertLevel.Warning, alerts[0].Level);
        Equal(2, service.History.Count);

        // Hiding a provider forgets alert state; showing it again starts from a quiet baseline.
        settings.SetProviderVisible("alpha", false);
        service.ApplySettings();
        Equal(1, service.Statuses.Count);
        True(service.IsDue(DateTimeOffset.Now));
        settings.SetProviderVisible("alpha", true);
        service.ApplySettings();
        await service.RefreshAsync(force: true, anyWindowVisible: true);

        Equal(3, alpha.CallCount);
        Equal(2, beta.CallCount);
        Null(service.Statuses[0].NextRetryAt);
        Equal(1, alerts.Count);
        Equal(4, service.History.Count);
        True(updates >= 6);
        Equal(2, SnapshotCache.Load().Count);

        UsageHistoryStore.Clear();
        SnapshotCache.Clear();
    }

    public static async Task TestScheduledStaleRecoveryAsync()
    {
        UsageHistoryStore.Clear();
        SnapshotCache.Clear();
        try
        {
            var now = DateTimeOffset.Now;
            var healthy = new QueueUsageClient("healthy", "Healthy");
            healthy.Enqueue(Snapshot("healthy", "Healthy", 10, now));
            healthy.Enqueue(Snapshot("healthy", "Healthy", 11, now.AddMinutes(1)));

            var recovering = new QueueUsageClient("recovering", "Recovering");
            recovering.Enqueue(Snapshot("recovering", "Recovering", 20, now));
            recovering.Enqueue(new InvalidOperationException("temporary failure"));
            recovering.Enqueue(Snapshot("recovering", "Recovering", 21, now.AddMinutes(2)));

            var settings = new AppSettings
            {
                RefreshIntervalMinutes = AppSettings.MaximumRefreshMinutes,
                SlowRefreshWhenHidden = false,
                HistoryEnabled = false,
                NotificationsEnabled = false,
            };
            using var service = new UsageRefreshService(
                new IUsageClient[] { healthy, recovering },
                settings);

            await service.RefreshAsync(force: true, anyWindowVisible: false);
            await service.RefreshAsync(force: false, anyWindowVisible: false);

            var stale = service.Statuses.Single(status => status.ProviderId == "recovering");
            True(stale.IsStale);
            NotNull(stale.LastAttemptedAt);
            NotNull(stale.NextRetryAt);
            Equal(2, healthy.CallCount);
            Equal(2, recovering.CallCount);

            var regularRefreshBeforeRetry = GetPrivateFieldValue<DateTimeOffset>(
                service,
                "_nextRegularRefresh");
            var retrySchedule = GetPrivateField<Dictionary<string, DateTimeOffset>>(
                service,
                "_nextAttempt");
            retrySchedule["recovering"] = DateTimeOffset.Now.AddSeconds(-1);

            True(service.IsDue(DateTimeOffset.Now));
            await service.RefreshDueAsync(anyWindowVisible: false);

            Equal(2, healthy.CallCount);
            Equal(3, recovering.CallCount);
            var recovered = service.Statuses.Single(status => status.ProviderId == "recovering");
            False(recovered.IsStale);
            Null(recovered.Error);
            Null(recovered.NextRetryAt);
            Equal(
                regularRefreshBeforeRetry,
                GetPrivateFieldValue<DateTimeOffset>(service, "_nextRegularRefresh"));
            False(service.IsDue(DateTimeOffset.Now));
        }
        finally
        {
            UsageHistoryStore.Clear();
            SnapshotCache.Clear();
        }
    }

    public static async Task TestNoVisibleProviderScheduleAsync()
    {
        var hidden = new QueueUsageClient("hidden", "Hidden");
        hidden.Enqueue(Snapshot("hidden", "Hidden", 25, DateTimeOffset.Now));
        var settings = new AppSettings
        {
            HiddenProviders = new[] { "hidden" },
            RefreshIntervalMinutes = 5,
            SlowRefreshWhenHidden = false,
            HistoryEnabled = false,
            NotificationsEnabled = false,
        };
        using var service = new UsageRefreshService(new[] { hidden }, settings);

        True(service.IsDue(DateTimeOffset.Now));
        await service.RefreshDueAsync(anyWindowVisible: false);

        Equal(0, hidden.CallCount);
        False(service.IsDue(DateTimeOffset.Now));
        False(service.IsRefreshing);
    }

    /// <summary>
    /// A fast provider must reach the UI while a slow one is still in flight, so one slow
    /// provider cannot hold every other card in its loading state for the whole refresh.
    /// </summary>
    public static async Task TestIncrementalProviderPublishingAsync()
    {
        UsageHistoryStore.Clear();
        SnapshotCache.Clear();
        var now = DateTimeOffset.Now;

        var fast = new QueueUsageClient("fast", "Fast");
        fast.Enqueue(Snapshot("fast", "Fast", 40, now));

        var slow = new GatedUsageClient("slow", "Slow", Snapshot("slow", "Slow", 60, now));

        var settings = new AppSettings
        {
            RefreshIntervalMinutes = 1,
            SlowRefreshWhenHidden = false,
            HistoryEnabled = false,
            NotificationsEnabled = false,
        };

        using var service = new UsageRefreshService(new IUsageClient[] { fast, slow }, settings);

        // Completed by the Updated handler the first time the fast card is done while the
        // slow one is still loading. Batching every provider into one update never reaches
        // that state, so a regression fails here as a timeout rather than a silent pass.
        var landedEarly = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var spinnerStillTurning = false;
        service.Updated += (_, _) =>
        {
            var fastStatus = service.Statuses.Single(status => status.ProviderId == "fast");
            var slowStatus = service.Statuses.Single(status => status.ProviderId == "slow");
            if (fastStatus is { IsLoading: false, Snapshot: not null } && slowStatus.IsLoading)
            {
                spinnerStillTurning = service.IsRefreshing;
                landedEarly.TrySetResult();
            }
        };

        var refresh = service.RefreshAsync(force: true, anyWindowVisible: true);
        try
        {
            await landedEarly.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            slow.Release();
        }

        await refresh;
        True(spinnerStillTurning);

        Equal(40, service.Statuses.Single(status => status.ProviderId == "fast").Snapshot!.Primary!.UsedPercent);
        Equal(60, service.Statuses.Single(status => status.ProviderId == "slow").Snapshot!.Primary!.UsedPercent);
        False(service.IsRefreshing);
    }

    /// <summary>
    /// The Antigravity probe reads owner-to-port mapping from the IP Helper API instead of
    /// shelling out, and retries the combination that answered last before the others.
    /// </summary>
    public static Task TestListeningPortLookupAsync()
    {
        Equal(443, ListeningPortTable.ToHostPort(0xBB01));
        Equal(0, ListeningPortTable.ToHostPort(0));

        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var expected = (ushort)((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            var ports = ListeningPortTable.ForProcess((uint)Environment.ProcessId);
            True(ports.Contains(expected));
            Equal(ports.Count, ports.Distinct().Count());
        }
        finally
        {
            listener.Stop();
        }

        // A pid that owns nothing must come back empty rather than throw.
        Equal(0, ListeningPortTable.ForProcess(uint.MaxValue).Count);

        // A listener on IPv6 loopback alone is not reachable at 127.0.0.1, where every request
        // goes, so its port is not this process's: whoever holds 127.0.0.1 on that number would
        // be sent the token instead.
        try
        {
            using var ipv6 = new System.Net.Sockets.TcpListener(System.Net.IPAddress.IPv6Loopback, 0);
            ipv6.Start();
            var ipv6Port = (ushort)((System.Net.IPEndPoint)ipv6.LocalEndpoint).Port;
            False(ListeningPortTable.ForProcess((uint)Environment.ProcessId).Contains(ipv6Port));
            ipv6.Stop();
        }
        catch (System.Net.Sockets.SocketException)
        {
            // A machine without IPv6 has nothing to tell apart.
        }

        // The same rule on a made-up table: address and port together, not the port number alone.
        const uint loopback = ListeningPortTable.LoopbackAddress;
        const uint any = ListeningPortTable.AnyAddress;
        const uint lan = 0x0A01A8C0;
        var table = new ListeningPortTable.Listener[]
        {
            new(loopback, 5001, 42),
            new(loopback, 5001, 42),
            new(any, 5002, 42),
            new(any, 5003, 42),
            new(loopback, 5003, 99),
            new(loopback, 5004, 42),
            new(any, 5004, 99),
            new(any, 5005, 42),
            new(any, 5005, 99),
            new(loopback, 5006, 42),
            new(loopback, 5006, 99),
            new(lan, 5007, 42),
            new(loopback, 0, 42),
            new(any, 5008, 42),
            new(lan, 5008, 99),
        };
        // Its own loopback listeners once each; one on every address while nobody else is on
        // 127.0.0.1 or shares it; never a port another process holds on 127.0.0.1, and never one
        // it listens to on some other address only.
        Equal("5001|5002|5004|5008", string.Join('|', ListeningPortTable.LoopbackPorts(table, 42)));
        Equal("5003", string.Join('|', ListeningPortTable.LoopbackPorts(table, 99)));
        Equal(0, ListeningPortTable.LoopbackPorts(table, 7).Count);
        Equal(0, ListeningPortTable.LoopbackPorts(Array.Empty<ListeningPortTable.Listener>(), 42).Count);

        // Discovery has to hold up whether or not a language server happens to be running on
        // the machine running the suite, so this asserts the shape rather than the population.
        var live = GeminiUsageClient.ProcessInfo.FindLiveLanguageServers();
        Null(GeminiUsageClient.ProcessInfo.TryServeFromCache(new Dictionary<uint, long> { [uint.MaxValue] = 1 }));

        // A pid whose start time could not be read is never served from the cache, because
        // there is nothing to tell it apart from a recycled id.
        Null(GeminiUsageClient.ProcessInfo.TryServeFromCache(new Dictionary<uint, long> { [uint.MaxValue] = 0 }));

        // A live server the command-line query yields nothing for — another product's language
        // server, or one not yet given a CSRF token — is a known answer, not a cache miss. If it
        // read as a miss, the query this cache exists to avoid would run on every refresh.
        Equal(0, GeminiUsageClient.ProcessInfo.TryServeFromCache(new Dictionary<uint, long>())!.Count);

        var detected = GeminiUsageClient.ProcessInfo.DetectLocalLanguageServerProcesses();
        True(detected.All(info => !string.IsNullOrWhiteSpace(info.CsrfToken)));
        True(detected.Count <= live.Count);

        // The second call is served from the command-line cache and must agree with the first.
        var repeated = GeminiUsageClient.ProcessInfo.DetectLocalLanguageServerProcesses();
        Equal(detected.Count, repeated.Count);

        // Ownership is revalidated against a freshly read table, never the one that built the
        // candidates: a port released between the two reads must not be handed a CSRF token.
        var owner = new GeminiUsageClient.ProcessInfo("primary", "extension", ExtensionPort: 5_002, Pid: 42);
        var released = owner.GetBoundCandidates(new ushort[] { 5_001, 5_002 })
            .Single(candidate => candidate.Port == 5_002 && candidate.Token == "extension");
        False(owner.IsListeningPortStillOwned(released, new ushort[] { 5_001 }));
        True(owner.IsListeningPortStillOwned(released, new ushort[] { 5_001, 5_002 }));

        var first = new GeminiUsageClient.BoundAntigravityCandidate(7, 51_001, "extension");
        var second = new GeminiUsageClient.BoundAntigravityCandidate(7, 51_002, "primary");
        var candidates = new[] { first, second };

        Equal(second, GeminiUsageClient.Prioritize(candidates, second).First());
        Equal(first, GeminiUsageClient.Prioritize(candidates, first).First());
        Equal(first, GeminiUsageClient.Prioritize(candidates, null).First());
        Equal(
            first,
            GeminiUsageClient.Prioritize(
                candidates,
                new GeminiUsageClient.BoundAntigravityCandidate(9, 9_999, "stale")).First());
        return Task.CompletedTask;
    }

    /// <summary>
    /// Once an agy hub is serving, Gemini must go straight to it. The Antigravity IDE probe
    /// ahead of it still reads command lines through PowerShell and reports the same buckets,
    /// so paying for it on every refresh is wasted work. Mirrors the editor extension.
    /// </summary>
    public static async Task TestGeminiPrefersServingHubAsync()
    {
        var hubbed = Snapshot("gemini", "Google Gemini", 21, DateTimeOffset.Now);
        var probed = Snapshot("gemini", "Google Gemini", 78, DateTimeOffset.Now);

        using var http = new HttpClient(new StubHttpHandler((_, _, _) =>
            throw new InvalidOperationException("HTTP should not be reached.")));

        var probeCalls = 0;
        var hubCalls = 0;
        Task<UsageSnapshot?> Probe(CancellationToken _)
        {
            probeCalls++;
            return Task.FromResult<UsageSnapshot?>(probed);
        }

        Task<UsageSnapshot?> Hub(CancellationToken _)
        {
            hubCalls++;
            return Task.FromResult<UsageSnapshot?>(hubbed);
        }

        var serving = new GeminiUsageClient(http, Probe, Hub, () => { }, () => true);
        Equal(hubbed, await serving.GetUsageAsync());
        Equal(0, probeCalls);
        Equal(1, hubCalls);

        // With no hub the probe keeps its place at the front of the chain.
        probeCalls = 0;
        hubCalls = 0;
        var noHub = new GeminiUsageClient(http, Probe, Hub, () => { }, () => false);
        Equal(probed, await noHub.GetUsageAsync());
        Equal(1, probeCalls);
        Equal(0, hubCalls);

        // A hub that claims to be serving but answers nothing must not strand the provider.
        probeCalls = 0;
        hubCalls = 0;
        var emptyHub = new GeminiUsageClient(
            http,
            Probe,
            _ => Task.FromResult<UsageSnapshot?>(null),
            () => { },
            () => true);
        Equal(probed, await emptyHub.GetUsageAsync());
        Equal(1, probeCalls);
        Equal(0, hubCalls);

        // The short cut asks the hub alone. A hub that has stopped answering must fall through to
        // the ordered chain, never reach the full agy probe from here: that one spawns
        // `agy -p /usage`, which is the per-refresh child process the hub exists to avoid, and it
        // would run ahead of the backoff meant to suppress it.
        var fullAgyCalls = 0;
        var hubOnlyCalls = 0;
        var silentHub = new GeminiUsageClient(
            http,
            Probe,
            agyProbe: _ =>
            {
                fullAgyCalls++;
                return Task.FromResult<UsageSnapshot?>(null);
            },
            resetAgyBackoff: () => { },
            hasAgyHub: () => true,
            agyHubProbe: _ =>
            {
                hubOnlyCalls++;
                return Task.FromResult<UsageSnapshot?>(null);
            });

        probeCalls = 0;
        Equal(probed, await silentHub.GetUsageAsync());
        Equal(1, hubOnlyCalls);
        Equal(1, probeCalls);

        // The local probe answered, so the chain stopped before the full agy probe entirely.
        Equal(0, fullAgyCalls);
    }

    /// <summary>
    /// A metered window that has rolled over earns one prompt poll, so the tray stops showing a
    /// spent quota long after it reset. It must happen once per window, and must never override
    /// a provider's failure backoff.
    /// </summary>
    public static async Task TestResetAwareSchedulingAsync()
    {
        UsageHistoryStore.Clear();
        SnapshotCache.Clear();
        var now = DateTimeOffset.Now;

        // Snapshot() puts the reset two hours after the fetch time, so an old fetch time is a
        // window that has already rolled over.
        var alpha = new QueueUsageClient("alpha", "Alpha");
        alpha.Enqueue(Snapshot("alpha", "Alpha", 90, now.AddHours(-3)));
        alpha.Enqueue(Snapshot("alpha", "Alpha", 90, now.AddHours(-3)));
        alpha.Enqueue(Snapshot("alpha", "Alpha", 5, now.AddHours(-2).AddMinutes(-1)));

        var beta = new QueueUsageClient("beta", "Beta");
        beta.Enqueue(Snapshot("beta", "Beta", 80, now.AddHours(-3)));
        beta.Enqueue(new GeminiUsageException("Beta is unavailable."));

        var settings = new AppSettings
        {
            // Far enough out that nothing below can be a regular refresh.
            RefreshIntervalMinutes = 120,
            SlowRefreshWhenHidden = false,
            HistoryEnabled = false,
            NotificationsEnabled = false,
        };

        using var service = new UsageRefreshService(new IUsageClient[] { alpha, beta }, settings);
        await service.RefreshAsync(force: true, anyWindowVisible: true);
        Equal(1, alpha.CallCount);
        Equal(1, beta.CallCount);

        // Both now hold a window whose reset is in the past, so the scheduler wakes for it even
        // though the two-hour regular deadline is nowhere near.
        True(service.IsDue(DateTimeOffset.Now));

        await service.RefreshDueAsync(anyWindowVisible: true);
        Equal(2, alpha.CallCount);
        Equal(2, beta.CallCount);

        // alpha still reports the window it just left, and beta is in failure backoff. Neither
        // may be polled again: one is rate-limited by the handled-reset guard, the other by its
        // own retry schedule.
        False(service.IsDue(DateTimeOffset.Now));
        await service.RefreshDueAsync(anyWindowVisible: true);
        Equal(2, alpha.CallCount);
        Equal(2, beta.CallCount);

        var betaStatus = service.Statuses.Single(status => status.ProviderId == "beta");
        NotNull(betaStatus.NextRetryAt);
        Equal(80, betaStatus.Snapshot!.Primary!.UsedPercent);
    }

    public static async Task TestRefreshConcurrencyAsync()
    {
        UsageHistoryStore.Clear();
        SnapshotCache.Clear();
        var settings = new AppSettings { HistoryEnabled = false };
        var blocking = new BlockingUsageClient("blocking", "Blocking");
        using (var service = new UsageRefreshService(new[] { blocking }, settings))
        {
            var first = service.RefreshAsync(force: true, anyWindowVisible: true);
            await blocking.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await service.RefreshAsync(force: true, anyWindowVisible: true);
            Equal(1, blocking.CallCount);
            True(service.IsRefreshing);
            blocking.Complete(Snapshot("blocking", "Blocking", 40, DateTimeOffset.Now));
            await first;
            False(service.IsRefreshing);
            Equal(40, service.Statuses[0].Snapshot!.Primary!.UsedPercent);
        }

        var cancelling = new CancellingUsageClient();
        var cancellationService = new UsageRefreshService(new[] { cancelling }, settings);
        var refresh = cancellationService.RefreshAsync(force: true, anyWindowVisible: true);
        await cancelling.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellationService.Dispose();
        await refresh;
        False(cancellationService.IsRefreshing);
        await cancellationService.RefreshAsync(force: true, anyWindowVisible: true);
        Equal(1, cancelling.CallCount);
    }

    public static async Task TestClaudeHttpAsync()
    {
        var environment = SaveEnvironment(
            "USAGEAI_CLAUDE_OAUTH_TOKEN",
            "USAGEAI_CLAUDE_OAUTH_SCOPES",
            "USAGEAI_CLAUDE_SESSION_KEY",
            "CLAUDE_AI_SESSION_KEY",
            "CLAUDE_WEB_SESSION_KEY");
        try
        {
            Environment.SetEnvironmentVariable("USAGEAI_CLAUDE_OAUTH_TOKEN", "synthetic-claude-token");
            Environment.SetEnvironmentVariable("USAGEAI_CLAUDE_OAUTH_SCOPES", "user:profile");
            Environment.SetEnvironmentVariable("USAGEAI_CLAUDE_SESSION_KEY", null);
            Environment.SetEnvironmentVariable("CLAUDE_AI_SESSION_KEY", null);
            Environment.SetEnvironmentVariable("CLAUDE_WEB_SESSION_KEY", null);

            var successHandler = new StubHttpHandler((request, _, _) =>
            {
                Equal(HttpMethod.Get, request.Method);
                Equal("Bearer", request.Headers.Authorization?.Scheme);
                True(request.Headers.Contains("anthropic-beta"));
                return Task.FromResult(JsonResponse(
                    HttpStatusCode.OK,
                    """{"five_hour":{"utilization":31},"seven_day":{"utilization":52}}"""));
            });
            using (var http = new HttpClient(successHandler))
            {
                var snapshot = await new ClaudeCodeUsageClient(http).GetUsageAsync();
                Equal("Claude (OAuth)", snapshot.Plan);
                Equal(2, snapshot.Metrics.Count);
                Equal(31, snapshot.Metrics[0].UsedPercent);
            }

            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)))))
            {
                var authProbes = 0;
                var exception = await ThrowsAsync<ClaudeCodeUsageException>(
                    () => new ClaudeCodeUsageClient(
                        http,
                        () => Array.Empty<string>(),
                        _ =>
                        {
                            authProbes++;
                            return Task.FromResult(true);
                        }).GetUsageAsync());
                True(exception.Message.Contains("expired", StringComparison.OrdinalIgnoreCase));
                Equal(0, authProbes);
            }

            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                   {
                       var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                       response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(37));
                       return Task.FromResult(response);
                   })))
            {
                var exception = await ThrowsAsync<ClaudeCodeUsageException>(
                    () => new ClaudeCodeUsageClient(http).GetUsageAsync());
                Equal(TimeSpan.FromSeconds(37), exception.RetryAfter);
            }

            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       Task.FromResult(JsonResponse(HttpStatusCode.OK, "{broken")))))
            {
                var exception = await ThrowsAsync<ClaudeCodeUsageException>(
                    () => new ClaudeCodeUsageClient(http).GetUsageAsync());
                True(exception.InnerException is JsonException);
            }

            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)))))
            {
                var exception = await ThrowsAsync<ClaudeCodeUsageException>(
                    () => new ClaudeCodeUsageClient(http).GetUsageAsync());
                True(exception.Message.Contains("cannot read", StringComparison.OrdinalIgnoreCase));
            }

            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       throw new OperationCanceledException())))
            {
                var exception = await ThrowsAsync<ClaudeCodeUsageException>(
                    () => new ClaudeCodeUsageClient(http).GetUsageAsync());
                True(exception.Message.Contains("15 seconds", StringComparison.OrdinalIgnoreCase));
            }

            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       throw new InvalidOperationException("synthetic transport failure"))))
            {
                var exception = await ThrowsAsync<ClaudeCodeUsageException>(
                    () => new ClaudeCodeUsageClient(http).GetUsageAsync());
                True(exception.InnerException is InvalidOperationException);
            }

            Environment.SetEnvironmentVariable("USAGEAI_CLAUDE_OAUTH_SCOPES", "other:scope");
            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       throw new InvalidOperationException("HTTP should not be reached."))))
            {
                var exception = await ThrowsAsync<ClaudeCodeUsageException>(
                    () => new ClaudeCodeUsageClient(http).GetUsageAsync());
                True(exception.Message.Contains("user:profile", StringComparison.Ordinal));
            }
        }
        finally
        {
            RestoreEnvironment(environment);
        }
    }

    public static async Task TestClaudeCredentialsAreReadOnlyAsync()
    {
        var environment = SaveEnvironment(
            "USAGEAI_CLAUDE_OAUTH_TOKEN",
            "USAGEAI_CLAUDE_SESSION_KEY",
            "CLAUDE_AI_SESSION_KEY",
            "CLAUDE_WEB_SESSION_KEY",
            "CLAUDE_CONFIG_DIR",
            "CLAUDE_PATH");
        // The main login is the standard ~\.claude under the test-redirected profile.
        var directory = Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE")!, ".claude");
        Directory.CreateDirectory(directory);
        try
        {
            Environment.SetEnvironmentVariable("USAGEAI_CLAUDE_OAUTH_TOKEN", null);
            Environment.SetEnvironmentVariable("USAGEAI_CLAUDE_SESSION_KEY", null);
            Environment.SetEnvironmentVariable("CLAUDE_AI_SESSION_KEY", null);
            Environment.SetEnvironmentVariable("CLAUDE_WEB_SESSION_KEY", null);
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", null);
            Environment.SetEnvironmentVariable(
                "CLAUDE_PATH",
                Environment.ProcessPath ?? throw new InvalidOperationException("The test executable path is unavailable."));

            var credentialPath = Path.Combine(directory, ".credentials.json");
            var original = $$"""
                {
                  "claudeAiOauth":{
                    "accessToken":"expired-access",
                    "refreshToken":"shared-refresh-token",
                    "expiresAt":{{DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds()}},
                    "scopes":["user:profile"],
                    "subscriptionType":"pro"
                  }
                }
                """;
            File.WriteAllText(credentialPath, original);

            var requests = 0;
            using var http = new HttpClient(new StubHttpHandler((request, _, _) =>
            {
                requests++;
                False(request.RequestUri!.AbsolutePath.Contains("oauth/token", StringComparison.Ordinal));
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"five_hour":{"utilization":12}}"""));
            }));

            var exception = await ThrowsAsync<ClaudeCodeUsageException>(
                () => new ClaudeCodeUsageClient(
                    http,
                    () => Array.Empty<string>(),
                    _ => Task.FromResult(false)).GetUsageAsync());
            True(exception.Message.Contains("expired", StringComparison.OrdinalIgnoreCase));
            Equal(0, requests);
            Equal(original, File.ReadAllText(credentialPath));

            var snapshot = await new ClaudeCodeUsageClient(
                http,
                () => Array.Empty<string>(),
                ClaudeCodeUsageClient.RunClaudeAuthRecoveryAsync).GetUsageAsync();
            Equal(12, snapshot.Primary!.UsedPercent);
            Equal(1, requests);

            using var refreshedDocument = JsonDocument.Parse(File.ReadAllText(credentialPath));
            var refreshedOauth = refreshedDocument.RootElement.GetProperty("claudeAiOauth");
            Equal("owner-refreshed-access", refreshedOauth.GetProperty("accessToken").GetString());
            Equal("owner-refreshed-token", refreshedOauth.GetProperty("refreshToken").GetString());

            var freshCredentials = $$"""
                {
                  "claudeAiOauth":{
                    "accessToken":"fresh-access",
                    "refreshToken":"shared-refresh-token",
                    "expiresAt":{{DateTimeOffset.UtcNow.AddHours(8).ToUnixTimeMilliseconds()}},
                    "scopes":["user:profile"],
                    "subscriptionType":"pro"
                  }
                }
                """;
            File.WriteAllText(credentialPath, freshCredentials);

            var recoveryRequests = 0;
            var recoveryProbes = 0;
            using (var recoveryHttp = new HttpClient(new StubHttpHandler((_, _, _) =>
                   {
                       recoveryRequests++;
                       // An expired login refuses the reset request and its plain retry alike.
                       return Task.FromResult(recoveryRequests <= 2
                           ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                           : JsonResponse(HttpStatusCode.OK, """{"five_hour":{"utilization":27}}"""));
                   })))
            {
                var recovered = await new ClaudeCodeUsageClient(
                    recoveryHttp,
                    () => Array.Empty<string>(),
                    _ =>
                    {
                        recoveryProbes++;
                        return Task.FromResult(true);
                    }).GetUsageAsync();
                Equal(27, recovered.Primary!.UsedPercent);
                Equal(3, recoveryRequests);
                Equal(1, recoveryProbes);
                Equal(freshCredentials, File.ReadAllText(credentialPath));
            }

            // A login that is still fresh on disk is not "refreshed" by starting MCP servers.
            var freshProbeRequests = 0;
            using (var freshProbeHttp = new HttpClient(new StubHttpHandler((_, _, _) =>
                   {
                       freshProbeRequests++;
                       return Task.FromResult(freshProbeRequests <= 2
                           ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                           : JsonResponse(HttpStatusCode.OK, """{"five_hour":{"utilization":33}}"""));
                   })))
            {
                var recovered = await new ClaudeCodeUsageClient(
                    freshProbeHttp,
                    () => Array.Empty<string>(),
                    ClaudeCodeUsageClient.RunClaudeAuthRecoveryAsync).GetUsageAsync();
                Equal(33, recovered.Primary!.UsedPercent);
                Equal(3, freshProbeRequests);
                Equal(freshCredentials, File.ReadAllText(credentialPath));
            }

            var invalidResponseRequests = 0;
            using (var invalidResponseHttp = new HttpClient(new StubHttpHandler((_, _, _) =>
                   {
                       invalidResponseRequests++;
                       return Task.FromResult(invalidResponseRequests == 1
                           ? JsonResponse(HttpStatusCode.OK, "{broken")
                           : JsonResponse(HttpStatusCode.OK, """{"seven_day":{"utilization":41}}"""));
                   })))
            {
                var recovered = await new ClaudeCodeUsageClient(
                    invalidResponseHttp,
                    () => Array.Empty<string>(),
                    _ => Task.FromResult(true)).GetUsageAsync();
                Equal(41, recovered.Primary!.UsedPercent);
                Equal(2, invalidResponseRequests);
            }

            var failedRecoveryRequests = 0;
            using (var failedRecoveryHttp = new HttpClient(new StubHttpHandler((_, _, _) =>
                   {
                       failedRecoveryRequests++;
                       return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
                   })))
            {
                var failedException = await ThrowsAsync<ClaudeCodeUsageException>(() =>
                    new ClaudeCodeUsageClient(
                        failedRecoveryHttp,
                        () => Array.Empty<string>(),
                        _ => Task.FromResult(false)).GetUsageAsync());
                True(failedException.Message.Contains("cannot read", StringComparison.OrdinalIgnoreCase));
                // A 403 to the reset-credits request is asked once more without the parameter before
                // it counts as a login that cannot read usage.
                Equal(2, failedRecoveryRequests);
            }

            var boundedRetryRequests = 0;
            var boundedRetryProbes = 0;
            using (var boundedRetryHttp = new HttpClient(new StubHttpHandler((_, _, _) =>
                   {
                       boundedRetryRequests++;
                       return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
                   })))
            {
                var boundedException = await ThrowsAsync<ClaudeCodeUsageException>(() =>
                    new ClaudeCodeUsageClient(
                        boundedRetryHttp,
                        () => Array.Empty<string>(),
                        _ =>
                        {
                            boundedRetryProbes++;
                            return Task.FromResult(true);
                        }).GetUsageAsync());
                True(boundedException.Message.Contains("expired", StringComparison.OrdinalIgnoreCase));
                // Each attempt is the reset request and its plain retry; recovery runs once between them.
                Equal(4, boundedRetryRequests);
                Equal(1, boundedRetryProbes);
            }
        }
        finally
        {
            RestoreEnvironment(environment);
            Directory.Delete(directory, recursive: true);
        }
    }

    public static async Task TestCopilotHttpAsync()
    {
        var environment = SaveEnvironment(
            "COPILOT_GITHUB_TOKEN",
            "USAGEAI_ENABLE_GH_TOKEN_FALLBACK");
        try
        {
            Environment.SetEnvironmentVariable("COPILOT_GITHUB_TOKEN", "synthetic-copilot-token");
            Environment.SetEnvironmentVariable("USAGEAI_ENABLE_GH_TOKEN_FALLBACK", null);

            var successHandler = new StubHttpHandler((request, _, _) =>
            {
                Equal("Bearer", request.Headers.Authorization?.Scheme);
                True(request.Headers.UserAgent.Count > 0);
                return Task.FromResult(JsonResponse(
                    HttpStatusCode.OK,
                    """
                    {
                      "copilot_plan":"business",
                      "login":"coverage-user",
                      "quota_snapshots":{
                        "premium_interactions":{"entitlement":100,"remaining":35}
                      }
                    }
                    """));
            });
            using (var http = new HttpClient(successHandler))
            {
                var client = new GitHubCopilotUsageClient(
                    http,
                    _ => Task.FromResult<IReadOnlyList<string>>(SingleCopilotToken));
                var first = await client.GetUsageAsync();
                var second = await client.GetUsageAsync();
                Equal("Business", first.Plan);
                Equal(65, first.Primary!.UsedPercent);
                Equal(first.Primary.UsedPercent, second.Primary!.UsedPercent);
                Equal(2, successHandler.CallCount);
            }

            var rejectedHandler = new StubHttpHandler((_, _, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)));
            using (var http = new HttpClient(rejectedHandler))
            {
                var exception = await ThrowsAsync<GitHubCopilotUsageException>(
                    () => new GitHubCopilotUsageClient(
                        http,
                        _ => Task.FromResult<IReadOnlyList<string>>(SingleCopilotToken))
                        .GetUsageAsync());
                True(exception.Message.Contains("cannot access Copilot", StringComparison.Ordinal));
                True(rejectedHandler.CallCount > 0);
            }

            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)))))
            {
                var exception = await ThrowsAsync<GitHubCopilotUsageException>(
                    () => new GitHubCopilotUsageClient(
                        http,
                        _ => Task.FromResult<IReadOnlyList<string>>(SingleCopilotToken))
                        .GetUsageAsync());
                True(exception.InnerException is GitHubCopilotUsageException);
            }

            foreach (var failure in new Func<HttpResponseMessage>[]
                     {
                         () => throw new OperationCanceledException(),
                         () => throw new InvalidOperationException("synthetic transport failure"),
                     })
            {
                using var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                    Task.FromResult(failure())));
                var exception = await ThrowsAsync<GitHubCopilotUsageException>(
                    () => new GitHubCopilotUsageClient(
                        http,
                        _ => Task.FromResult<IReadOnlyList<string>>(
                            SingleCopilotToken))
                        .GetUsageAsync());
                True(exception.InnerException is GitHubCopilotUsageException);
            }
        }
        finally
        {
            RestoreEnvironment(environment);
        }
    }

    public static async Task TestGeminiHttpAsync()
    {
        var environment = SaveEnvironment(
            "GEMINI_CONFIG_DIR",
            "GEMINI_CLIENT_ID",
            "GEMINI_CLIENT_SECRET");
        var directory = Path.Combine(AppPaths.DataDirectory, $"gemini-http-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            Environment.SetEnvironmentVariable("GEMINI_CONFIG_DIR", directory);
            Environment.SetEnvironmentVariable("GEMINI_CLIENT_ID", "synthetic-client-id");
            Environment.SetEnvironmentVariable("GEMINI_CLIENT_SECRET", "synthetic-client-secret");
            WriteGeminiCredentials(directory, "old-access", refreshToken: null, DateTimeOffset.UtcNow.AddHours(1));

            var successHandler = GeminiHandler(HttpStatusCode.OK);
            using (var http = new HttpClient(successHandler))
            {
                var client = new GeminiUsageClient(http, NoLocalGeminiSnapshot);
                var snapshot = await client.GetUsageAsync();
                Equal("Gemini Code Assist Pro", snapshot.Plan);
                Equal(20, snapshot.Primary!.UsedPercent);
                Equal("gemini-cli", snapshot.Source);
                Equal(2, successHandler.CallCount);
            }

            var unauthorizedHandler = GeminiHandler(HttpStatusCode.Unauthorized);
            using (var http = new HttpClient(unauthorizedHandler))
            {
                var exception = await ThrowsAsync<GeminiUsageException>(
                    () => new GeminiUsageClient(http, NoLocalGeminiSnapshot).GetUsageAsync());
                True(exception.Message.Contains("expired", StringComparison.OrdinalIgnoreCase));
            }

            var throttledHandler = GeminiHandler(HttpStatusCode.TooManyRequests);
            using (var http = new HttpClient(throttledHandler))
            {
                var exception = await ThrowsAsync<GeminiUsageException>(
                    () => new GeminiUsageClient(http, NoLocalGeminiSnapshot).GetUsageAsync());
                Equal(TimeSpan.FromSeconds(29), exception.RetryAfter);
            }

            WriteGeminiCredentials(
                directory,
                "expired-access",
                "synthetic-refresh",
                DateTimeOffset.UtcNow.AddMinutes(-10));
            var refreshHandler = new StubHttpHandler((request, _, _) =>
            {
                if (request.RequestUri!.AbsoluteUri.Contains("oauth2.googleapis.com/token", StringComparison.Ordinal))
                {
                    return Task.FromResult(JsonResponse(
                        HttpStatusCode.OK,
                        """{"access_token":"new-access","expires_in":3600}"""));
                }

                if (request.RequestUri.AbsoluteUri.Contains("loadCodeAssist", StringComparison.Ordinal))
                {
                    return Task.FromResult(JsonResponse(
                        HttpStatusCode.OK,
                        """{"currentTier":{"id":"free-tier"}}"""));
                }

                return Task.FromResult(JsonResponse(
                    HttpStatusCode.OK,
                    """{"buckets":[{"modelId":"gemini-flash","remainingFraction":0.65}]}"""));
            });
            using (var http = new HttpClient(refreshHandler))
            {
                var snapshot = await new GeminiUsageClient(http, NoLocalGeminiSnapshot).GetUsageAsync();
                Equal("Free", snapshot.Plan);
                Equal(35, snapshot.Primary!.UsedPercent);
                Equal(3, refreshHandler.CallCount);
            }

            var local = Snapshot("gemini", "Google Gemini", 12, DateTimeOffset.Now);
            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       throw new InvalidOperationException("HTTP should not be reached."))))
            {
                var client = new GeminiUsageClient(http, _ => Task.FromResult<UsageSnapshot?>(local));
                Equal(local, await client.GetUsageAsync());
            }
        }
        finally
        {
            RestoreEnvironment(environment);
            Directory.Delete(directory, recursive: true);
        }
    }

    public static Task TestGeminiWeeklyOnlyPlanAsync()
    {
        // A Google AI Plus account's real answers: the summary names only weekly windows, and the
        // status call repeats the same weekly fractions without any window name, plus a model with
        // an empty quota block.
        using var summary = JsonDocument.Parse(
            """
            {"response":{"groups":[
              {"displayName":"Gemini Models","buckets":[{"bucketId":"gemini-weekly","window":"weekly","remainingFraction":1,"resetTime":"2026-11-12T06:22:21Z"}]},
              {"displayName":"Claude and GPT models","buckets":[{"bucketId":"3p-weekly","window":"weekly","remainingFraction":0.060413,"resetTime":"2026-11-10T06:16:45Z"}]}]}}
            """);
        using var status = JsonDocument.Parse(
            """
            {"userStatus":{"cascadeModelConfigData":{"clientModelConfigs":[
              {"label":"Gemini 3.8 Flash (High)","quotaInfo":{"remainingFraction":1,"resetTime":"2026-11-12T06:22:21Z"}},
              {"label":"Claude Sonnet 4.6 (Thinking)","quotaInfo":{"remainingFraction":0.060413,"resetTime":"2026-11-10T06:16:45Z"}},
              {"label":"GPT-OSS 120B (Medium)","quotaInfo":{"remainingFraction":0.060413,"resetTime":"2026-11-10T06:16:45Z"}},
              {"label":"Gemini 4 Argon","quotaInfo":{}}]}}}
            """);
        var statusSnapshot = GeminiUsageClient.ParseAntigravityUserStatus(status.RootElement)!;

        // The empty quota block is skipped rather than read as an exhausted Gemini Models limit.
        Equal(
            "Gemini Models|Claude and GPT models",
            string.Join('|', statusSnapshot.Metrics.Select(metric => metric.Name)));
        Equal(0, statusSnapshot.Metrics[0].UsedPercent);

        // The summary is the whole answer: weekly only, never a "5-hour" row borrowed from the status call.
        var merged = GeminiUsageClient.MergeAntigravityQuotaSummaryMetrics(
            statusSnapshot.Metrics,
            GeminiUsageClient.ParseQuotaSummaryResponse(summary.RootElement));
        Equal(
            "Gemini Models (Weekly)|Claude and GPT models (Weekly)",
            string.Join('|', merged.Select(metric => metric.Name)));
        Equal(94, merged[1].UsedPercent);

        // An omitted fraction that still has its reset time remains an exhausted limit (commit ee68e33).
        Equal(0.0, GeminiUsageClient.QuotaFraction(null, DateTimeOffset.UtcNow));
        Null(GeminiUsageClient.QuotaFraction(null, null));
        Equal(0.4, GeminiUsageClient.QuotaFraction(0.4, null));
        return Task.CompletedTask;
    }

    public static async Task TestGeminiConsumerTierShutdownAsync()
    {
        static GeminiUsageClient.CodeAssistInfo Parse(string json, string? hostedDomain = null)
        {
            using var document = JsonDocument.Parse(json);
            return GeminiUsageClient.ParseCodeAssist(document.RootElement, hostedDomain);
        }

        // The June 2026 shutdown marks the CLI unsupported for a consumer account.
        const string shutDown = """{"currentTier":{"id":"free-tier"},"ineligibleTiers":[{"reasonCode":"UNSUPPORTED_CLIENT","reasonMessage":"Use Antigravity"}],"cloudaicompanionProject":"proj-9"}""";
        var consumer = Parse(shutDown);
        True(consumer.IsConsumerTierShutDown);
        Equal("Free", consumer.Plan);
        Equal("proj-9", consumer.Project);

        // Accounts that keep Gemini CLI access are never told it was shut down.
        // A paid personal plan (AI Pro, Ultra) is exactly what the shutdown covers; Enterprise is exempt.
        True(Parse("""{"paidTier":{"name":"Google AI Pro"},"currentTier":{"id":"free-tier"},"ineligibleTiers":[{"reasonCode":"UNSUPPORTED_CLIENT"}]}""").IsConsumerTierShutDown);
        False(Parse("""{"currentTier":{"id":"enterprise-tier"},"ineligibleTiers":[{"reasonCode":"UNSUPPORTED_CLIENT"}]}""").IsConsumerTierShutDown);
        False(Parse("""{"currentTier":{"id":"standard-tier"},"ineligibleTiers":[{"reasonCode":"UNSUPPORTED_CLIENT"}]}""").IsConsumerTierShutDown);
        False(Parse(shutDown, hostedDomain: "school.example").IsConsumerTierShutDown);
        False(Parse("""{"currentTier":{"id":"free-tier"},"ineligibleTiers":[{"reasonCode":"RESTRICTED_AGE"}]}""").IsConsumerTierShutDown);
        Equal("Workspace", Parse("""{"currentTier":{"id":"free-tier"}}""", "school.example").Plan);
        Equal("Legacy", Parse("""{"currentTier":{"id":"legacy-tier"}}""").Plan);
        Null(Parse("[]").Plan);

        // The project is a plain id or an object carrying one, and anything else is dropped.
        Equal("proj-object", Parse("""{"cloudaicompanionProject":{"id":"proj-object","name":"x"}}""").Project);
        Null(Parse("""{"cloudaicompanionProject":"bad project\"id"}""").Project);
        Null(Parse("""{"cloudaicompanionProject":42}""").Project);
        Equal("{}", GeminiUsageClient.QuotaRequestBody(null));
        Equal("""{"project":"proj-9"}""", GeminiUsageClient.QuotaRequestBody("proj-9"));

        var environment = SaveEnvironment("GEMINI_CONFIG_DIR");
        var directory = Path.Combine(AppPaths.DataDirectory, $"gemini-shutdown-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            Environment.SetEnvironmentVariable("GEMINI_CONFIG_DIR", directory);
            WriteGeminiCredentials(directory, "live-access", refreshToken: null, DateTimeOffset.UtcNow.AddHours(1));

            string? quotaBody = null;
            StubHttpHandler Handler(string codeAssistJson) => new(async (request, _, cancellationToken) =>
            {
                if (request.RequestUri!.AbsoluteUri.Contains("loadCodeAssist", StringComparison.Ordinal))
                {
                    return JsonResponse(HttpStatusCode.OK, codeAssistJson);
                }

                quotaBody = await request.Content!.ReadAsStringAsync(cancellationToken);
                return JsonResponse(HttpStatusCode.Forbidden, """{"error":{"code":403,"status":"PERMISSION_DENIED","details":[{"reason":"SUBSCRIPTION_REQUIRED"}]}}""");
            });

            // The shutdown reads as such, never as an expired sign-in, and the project went along.
            using (var http = new HttpClient(Handler(shutDown)))
            {
                var exception = await ThrowsAsync<GeminiUsageException>(
                    () => new GeminiUsageClient(http, NoLocalGeminiSnapshot, hasAgyCli: () => true).GetUsageAsync());
                Equal(
                    "Google Gemini usage is unavailable. Check that `agy` is signed in, then refresh. Antigravity (IDE or editor extension) and `agy` returned no usage, and Google no longer serves Gemini CLI quota for this plan.",
                    exception.Message);
                Equal(GeminiUsageClient.ConsumerTierShutdownMessage, exception.InnerException!.Message);
                Equal("""{"project":"proj-9"}""", quotaBody);
            }

            // The same 403 for an account Google did not flag stays a sign-in problem.
            using (var http = new HttpClient(Handler("""{"currentTier":{"id":"free-tier"}}""")))
            {
                var exception = await ThrowsAsync<GeminiUsageException>(
                    () => new GeminiUsageClient(http, NoLocalGeminiSnapshot, hasAgyCli: () => true).GetUsageAsync());
                True(exception.Message.EndsWith("the Gemini CLI sign-in has expired.", StringComparison.Ordinal));
                Equal("{}", quotaBody);
            }
        }
        finally
        {
            RestoreEnvironment(environment);
            Directory.Delete(directory, recursive: true);
        }
    }

    public static async Task TestAntigravityEditorHubDiscoveryAsync()
    {
        var listing = string.Join(
            "\r\n",
            @"7	C:\Users\me\.gemini\bin\agy.exe --hub --hub-port=49193 --app_data_dir=antigravity --csrf_token=hub-token --add-dir=d:\work",
            @"8	""C:\Program Files\agy\agy.exe"" --hub --hub-port 50002 --csrf_token second",
            "10	agy.exe --hub --csrf_token=no-port",
            "11	agy.exe --hub --hub-port=70000 --csrf_token=bad-port",
            "12	agy.exe -p /usage --csrf_token=one-off",
            "13	agy.exe --hub-port=50003 --csrf_token=no-hub-flag",
            "14	language_server_windows_x64.exe --csrf_token=ide --extension_server_csrf_token ext --extension_server_port 4100",
            "15	agy.exe --bg-updater --app_data_dir=antigravity-cli",
            "noise");
        var parsed = GeminiUsageClient.ProcessInfo.ParseCommandLines(listing);
        Equal(3, parsed.Count);
        // Only the editor extension passes --app_data_dir; UsageAI's own hubs never do.
        Equal(new GeminiUsageClient.ProcessInfo("hub-token", null, null, 7, 49_193, EditorHub: true), parsed[0]);
        Equal(new GeminiUsageClient.ProcessInfo("second", null, null, 8, 50_002, EditorHub: false), parsed[1]);
        Equal(new GeminiUsageClient.ProcessInfo("ide", "ext", 4_100, 14), parsed[2]);

        // One provider-side CIM filter covers both kinds; Where-Object listed every process first.
        True(GeminiUsageClient.ProcessInfo.CommandLineQuery.Contains(
            "-Filter \\\"Name LIKE '%language_server%' OR Name = 'agy.exe'\\\"",
            StringComparison.Ordinal));
        False(GeminiUsageClient.ProcessInfo.CommandLineQuery.Contains("Where-Object", StringComparison.Ordinal));

        // Language servers first, then editor hubs, then other UsageAI instances' hubs; this process's
        // own hub child never.
        var ordered = GeminiUsageClient.OrderCandidateProcesses(
            new[]
            {
                new GeminiUsageClient.ProcessInfo("other-usageai", null, null, 6, 50_010),
                new GeminiUsageClient.ProcessInfo("editor", null, null, 7, 50_011, EditorHub: true),
                new GeminiUsageClient.ProcessInfo("own", null, null, 8, 50_012),
                new GeminiUsageClient.ProcessInfo("ide", null, null, 9),
            },
            ownHubProcessId: 8).Select(process => process.CsrfToken).ToArray();
        Equal("ide,editor,other-usageai", string.Join(',', ordered));

        // A hub is asked only on the port its command line names, and its candidates say so.
        var hub = parsed[0];
        var candidates = hub.GetBoundCandidates(new ushort[] { 49_193, 50_339 });
        Equal(1, candidates.Count);
        Equal(new GeminiUsageClient.BoundAntigravityCandidate(7, 49_193, "hub-token", Hub: true), candidates[0]);
        Equal(0, hub.GetBoundCandidates(new ushort[] { 50_339 }).Count);

        // The status call is required; the summary gets the longer wait and is merged when it answers.
        var statusJson = """{"userStatus":{"email":"dev@example.com","cascadeModelConfigData":{"clientModelConfigs":[{"label":"Gemini Pro","quotaInfo":{"remainingFraction":0.8}}]}}}""";
        var summaryJson = """{"response":{"groups":[{"displayName":"Gemini Models","buckets":[{"bucketId":"gemini_5h","remainingFraction":0.7}]}]}}""";
        var calls = new List<(string Method, TimeSpan Timeout)>();
        var summaryAnswers = true;
        var statusAnswers = true;
        Task<JsonDocument?> Post(ushort port, string token, string method, TimeSpan timeout, CancellationToken _)
        {
            Equal((ushort)49_193, port);
            Equal("hub-token", token);
            calls.Add((method, timeout));
            var json = method == "GetUserStatus"
                ? (statusAnswers ? statusJson : null)
                : (summaryAnswers ? summaryJson : null);
            return Task.FromResult(json is null ? null : JsonDocument.Parse(json));
        }

        var full = await AgyUsageProbe.TryQueryDiscoveredHubAsync(49_193, "hub-token", CancellationToken.None, Post);
        NotNull(full);
        True(full!.Metrics.Any(metric => metric.Name == "Gemini Models (5-hour)"));
        Equal(2, calls.Count);
        Equal(("GetUserStatus", TimeSpan.FromSeconds(5)), calls[0]);
        Equal(("RetrieveUserQuotaSummary", AgyUsageProbe.DiscoveredHubSummaryTimeout), calls[1]);

        // A cold hub that cannot produce the summary in time still yields the status reading.
        summaryAnswers = false;
        var statusOnly = await AgyUsageProbe.TryQueryDiscoveredHubAsync(49_193, "hub-token", CancellationToken.None, Post);
        NotNull(statusOnly);
        False(statusOnly!.Metrics.Any(metric => metric.Name == "Gemini Models (5-hour)"));

        // Without a status answer (a wrong token is a 401) nothing is returned, and no summary is asked.
        statusAnswers = false;
        calls.Clear();
        Null(await AgyUsageProbe.TryQueryDiscoveredHubAsync(49_193, "hub-token", CancellationToken.None, Post));
        Equal(1, calls.Count);

        // A hub answering in an unexpected shape is skipped rather than ending the probe.
        Null(await AgyUsageProbe.TryQueryDiscoveredHubAsync(
            49_193,
            "hub-token",
            CancellationToken.None,
            (_, _, _, _, _) => throw new InvalidOperationException("unexpected shape")));
    }

    public static async Task TestGeminiCombinedErrorAsync()
    {
        // The actionable sentence comes first, because the card's single stale-error line shows only that much.
        Equal(
            "Google Gemini usage is unavailable. Check that `agy` is signed in, then refresh. Antigravity (IDE or editor extension) and `agy` returned no usage, and the Gemini CLI is not signed in.",
            GeminiUsageClient.CombinedError(true, "Google Gemini is not signed in. Run `agy` to sign in, then refresh."));
        Equal(
            "Google Gemini usage is unavailable. Sign in to Antigravity or install `agy`, then refresh. Antigravity (IDE or editor extension) returned no usage and `agy` is not installed, and the Gemini CLI sign-in has expired.",
            GeminiUsageClient.CombinedError(false, "Google Gemini sign-in has expired. Run `agy` to sign in again, then refresh."));
        // A failure that is not about sign-in keeps its own message and gets no sign-in hint.
        Equal(
            "Google Cloud API rate-limited the quota request. Antigravity (IDE or editor extension) and `agy` returned no usage before the Gemini CLI fallback.",
            GeminiUsageClient.CombinedError(true, "Google Cloud API rate-limited the quota request."));
        True(GeminiUsageClient.CombinedError(true, "Google Gemini API returned HTTP 500")
            .StartsWith("Google Gemini API returned HTTP 500. Antigravity (IDE or editor extension)", StringComparison.Ordinal));

        var environment = SaveEnvironment("GEMINI_CONFIG_DIR");
        var directory = Path.Combine(AppPaths.DataDirectory, $"gemini-combined-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            // No Gemini CLI credentials, so the last fallback fails with its own "not signed in".
            Environment.SetEnvironmentVariable("GEMINI_CONFIG_DIR", directory);
            using var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                throw new InvalidOperationException("HTTP should not be reached.")));
            var client = new GeminiUsageClient(http, NoLocalGeminiSnapshot, hasAgyCli: () => false);
            var exception = await ThrowsAsync<GeminiUsageException>(() => client.GetUsageAsync());
            True(exception.Message.StartsWith("Google Gemini usage is unavailable. Sign in to Antigravity", StringComparison.Ordinal));
            True(exception.InnerException is GeminiUsageException);

            // A cancelled refresh keeps the CLI's own error and never looks for agy.
            var agyLookups = 0;
            var cancelled = new GeminiUsageClient(http, NoLocalGeminiSnapshot, hasAgyCli: () =>
            {
                agyLookups++;
                return true;
            });
            using var cancellation = new CancellationTokenSource();
            await cancellation.CancelAsync();
            try
            {
                await cancelled.GetUsageAsync(cancellation.Token);
                throw new InvalidOperationException("Expected the cancelled refresh to fail.");
            }
            catch (Exception failure) when (failure is GeminiUsageException or OperationCanceledException)
            {
                False(failure.Message.Contains("returned no usage", StringComparison.Ordinal));
            }

            Equal(0, agyLookups);
        }
        finally
        {
            RestoreEnvironment(environment);
            Directory.Delete(directory, recursive: true);
        }
    }

    public static Task TestEditorBundledClisAsync()
    {
        var profile = Path.Combine(AppPaths.DataDirectory, $"editor-profile-{Guid.NewGuid():N}");
        var extensions = Path.Combine(profile, ".vscode", "extensions");
        var current = Path.Combine(extensions, "anthropic.claude-code-2.1.301-win32-x64");
        var stale = Path.Combine(extensions, "anthropic.claude-code-2.1.300-win32-x64");
        void Touch(string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, string.Empty);
        }

        void WriteManifest(string relativeLocation) => File.WriteAllText(
            Path.Combine(extensions, "extensions.json"),
            $$"""[{"identifier":{"id":"other.extension"},"relativeLocation":"other"},{"identifier":{"id":"Anthropic.Claude-Code"},"relativeLocation":{{JsonSerializer.Serialize(relativeLocation)}}}]""");

        try
        {
            Equal(null, EditorExtensionBinaries.FindClaude(profile, Architecture.X64));
            Equal(null, EditorExtensionBinaries.FindClaude("relative", Architecture.X64));

            // Only the version the editor's manifest names is used, never a leftover older folder.
            Touch(Path.Combine(stale, "resources", "native-binary", "claude.exe"));
            WriteManifest("anthropic.claude-code-2.1.301-win32-x64");
            Directory.CreateDirectory(current);
            Equal(null, EditorExtensionBinaries.FindClaude(profile, Architecture.X64));

            var single = Path.Combine(current, "resources", "native-binary", "claude.exe");
            Touch(single);
            Equal(single, EditorExtensionBinaries.FindClaude(profile, Architecture.X64));

            // A multi-platform package wins, and Windows on ARM prefers its own build.
            var x64 = Path.Combine(current, "resources", "native-binaries", "win32-x64", "claude.exe");
            Touch(x64);
            Equal(x64, EditorExtensionBinaries.FindClaude(profile, Architecture.X64));
            Equal(x64, EditorExtensionBinaries.FindClaude(profile, Architecture.Arm64));
            var arm64 = Path.Combine(current, "resources", "native-binaries", "win32-arm64", "claude.exe");
            Touch(arm64);
            Equal(arm64, EditorExtensionBinaries.FindClaude(profile, Architecture.Arm64));

            // The manifest can never point outside the extensions folder.
            WriteManifest(Path.Combine("..", "anthropic.claude-code-2.1.301-win32-x64"));
            Equal(null, EditorExtensionBinaries.FindClaude(profile, Architecture.X64));
            WriteManifest("..");
            Equal(null, EditorExtensionBinaries.FindClaude(profile, Architecture.X64));

            File.WriteAllText(Path.Combine(extensions, "extensions.json"), "{ not json");
            Equal(null, EditorExtensionBinaries.FindClaude(profile, Architecture.X64));
            File.WriteAllText(Path.Combine(extensions, "extensions.json"), "{}");
            Equal(null, EditorExtensionBinaries.FindClaude(profile, Architecture.X64));

            // An entry whose folder an interrupted update removed is skipped for a later valid one.
            File.WriteAllText(
                Path.Combine(extensions, "extensions.json"),
                """[{"identifier":{"id":"anthropic.claude-code"},"relativeLocation":"anthropic.claude-code-9.9.9-win32-x64"},{"identifier":{"id":"anthropic.claude-code"},"relativeLocation":"anthropic.claude-code-2.1.301-win32-x64"}]""");
            Equal(arm64, EditorExtensionBinaries.FindClaude(profile, Architecture.Arm64));

            // Codex follows its extension's bin/windows-<arch> layout, in any VS Code-based editor.
            Equal(null, EditorExtensionBinaries.FindCodex(profile, Architecture.X64));
            var cursorExtensions = Path.Combine(profile, ".cursor", "extensions");
            var codexFolder = Path.Combine(cursorExtensions, "openai.chatgpt-26.1007.21434-win32-x64");
            Directory.CreateDirectory(cursorExtensions);
            File.WriteAllText(
                Path.Combine(cursorExtensions, "extensions.json"),
                """[{"identifier":{"id":"openai.chatgpt"},"relativeLocation":"openai.chatgpt-26.1007.21434-win32-x64"}]""");
            var codexX64 = Path.Combine(codexFolder, "bin", "windows-x86_64", "codex.exe");
            Touch(codexX64);
            Equal(codexX64, EditorExtensionBinaries.FindCodex(profile, Architecture.X64));
            Equal(codexX64, EditorExtensionBinaries.FindCodex(profile, Architecture.Arm64));
            var codexArm64 = Path.Combine(codexFolder, "bin", "windows-aarch64", "codex.exe");
            Touch(codexArm64);
            Equal(codexArm64, EditorExtensionBinaries.FindCodex(profile, Architecture.Arm64));
        }
        finally
        {
            if (Directory.Exists(profile))
            {
                Directory.Delete(profile, recursive: true);
            }
        }

        return Task.CompletedTask;
    }

    public static async Task TestProviderIncidentsAsync()
    {
        var claudePage = new Uri("https://status.claude.com/");
        static JsonElement Json(string json)
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }

        string[] claudeComponents = ["claude.ai", "Claude API", "Claude Code"];

        // All operational: no incident.
        Null(ProviderIncidentService.ParseStatuspage(Json(
            """{"components":[{"name":"claude.ai","status":"operational"},{"name":"Claude Code","status":"operational"}],"incidents":[],"scheduled_maintenances":[]}"""),
            "claude", claudePage, claudeComponents));

        // An incident on an allowlisted component counts, titled and linked; another product's does not.
        var incident = ProviderIncidentService.ParseStatuspage(Json(
            """
            {"components":[{"name":"Claude Code","status":"degraded_performance"},{"name":"Claude Cowork","status":"major_outage"}],
             "incidents":[
               {"id":"abc123","name":"Cowork is down","status":"investigating","impact":"critical","components":[{"name":"Claude Cowork","status":"major_outage"}]},
               {"id":"def456","name":"Elevated errors on Claude Code","status":"identified","impact":"minor","components":[{"name":"Claude Code","status":"degraded_performance"}]},
               {"id":"old","name":"Resolved yesterday","status":"resolved","impact":"critical","components":[]}],
             "scheduled_maintenances":[]}
            """), "claude", claudePage, claudeComponents)!;
        Equal(IncidentSeverity.Degraded, incident.Severity);
        Equal("Elevated errors on Claude Code", incident.Title);
        Equal(new Uri("https://status.claude.com/incidents/def456"), incident.Page);
        False(incident.IsOutage);
        Equal("Degraded", incident.SeverityLabel);

        // A component outage with no incident written yet still counts, named after the component.
        var componentOnly = ProviderIncidentService.ParseStatuspage(Json(
            """{"components":[{"name":"Claude API (api.anthropic.com)","status":"partial_outage"}],"incidents":[],"scheduled_maintenances":[]}"""),
            "claude", claudePage, claudeComponents)!;
        True(componentOnly.IsOutage);
        Equal("Claude API (api.anthropic.com): partial outage", componentOnly.Title);

        // An incident opened before components are attached may be about any product, so it is not
        // pinned on Copilot ("Incident with Actions" usually starts like this).
        Null(ProviderIncidentService.ParseStatuspage(Json(
            """{"components":[{"name":"Copilot","status":"operational"}],"incidents":[{"id":"x1","name":"Incident with Actions","status":"investigating","impact":"minor","components":[]}],"scheduled_maintenances":[]}"""),
            "copilot", new Uri("https://www.githubstatus.com/"), ["Copilot"]));

        // Maintenance in progress counts; scheduled maintenance does not yet.
        Equal(IncidentSeverity.Maintenance, ProviderIncidentService.ParseStatuspage(Json(
            """{"components":[],"incidents":[],"scheduled_maintenances":[{"id":"m1","name":"Copilot maintenance","status":"in_progress","components":[{"name":"Copilot","status":"under_maintenance"}]}]}"""),
            "copilot", new Uri("https://www.githubstatus.com/"), ["Copilot"])!.Severity);
        Null(ProviderIncidentService.ParseStatuspage(Json(
            """{"components":[],"incidents":[],"scheduled_maintenances":[{"name":"Later","status":"scheduled","components":[{"name":"Copilot","status":"operational"}]}]}"""),
            "copilot", new Uri("https://www.githubstatus.com/"), ["Copilot"]));

        // incident.io (OpenAI): only components in the "Codex" group count.
        const string openAi = """
            {"summary":{
              "structure":{"items":[
                {"group":{"name":"APIs","components":[{"component_id":"api-1"}]}},
                {"group":{"name":"Codex","components":[{"component_id":"codex-1"},{"component_id":"codex-2"}]}}]},
              "affected_components":[{"component_id":"api-1","status":"full_outage"},{"component_id":"codex-2","status":"degraded_performance"}],
              "ongoing_incidents":[{"name":"Responses API outage"},{"name":"Codex tasks are slow"}]}}
            """;
        var codex = ProviderIncidentService.ParseIncidentIo(Json(openAi), "codex", new Uri("https://status.openai.com/"), "Codex")!;
        Equal(IncidentSeverity.Degraded, codex.Severity);
        Equal("Codex tasks are slow", codex.Title);
        Null(ProviderIncidentService.ParseIncidentIo(Json(
            """{"summary":{"structure":{"items":[{"group":{"name":"Codex","components":[{"component_id":"codex-1"}]}}]},"affected_components":[]}}"""),
            "codex", new Uri("https://status.openai.com/"), "Codex"));

        // The service polls at most every five minutes, keeps the last answer when a check fails,
        // and clears everything when the setting is off.
        var degraded = """{"components":[{"name":"Copilot","status":"degraded_performance"}],"incidents":[],"scheduled_maintenances":[]}""";
        var respond = (HttpStatusCode.OK, degraded);
        var requests = 0;
        using var http = new HttpClient(new StubHttpHandler((request, _, _) =>
        {
            requests++;
            Equal("www.githubstatus.com", request.RequestUri!.Host);
            return Task.FromResult(respond.Item1 == HttpStatusCode.OK
                ? JsonResponse(HttpStatusCode.OK, respond.Item2)
                : new HttpResponseMessage(respond.Item1));
        }));
        var service = new ProviderIncidentService(http, [ProviderIncidentService.Sources.Single(source => source.ProviderId == "copilot")]);
        var changes = 0;
        service.Changed += (_, _) => changes++;
        var now = DateTimeOffset.UtcNow;
        await service.RefreshIfDueAsync(enabled: true, now);
        Equal(IncidentSeverity.Degraded, service.For("copilot")!.Severity);
        Equal(1, changes);
        await service.RefreshIfDueAsync(enabled: true, now.AddMinutes(1));
        Equal(1, requests);
        respond = (HttpStatusCode.ServiceUnavailable, string.Empty);
        await service.RefreshIfDueAsync(enabled: true, now.AddMinutes(6));
        Equal(2, requests);
        NotNull(service.For("copilot"));
        Equal(1, changes);
        await service.RefreshIfDueAsync(enabled: false, now.AddMinutes(7));
        Null(service.For("copilot"));
        Equal(2, changes);

        // The tray tooltip names the incident on its own line; the icon draws the dot.
        var tooltip = UsageApplicationContext.WithIncident("UsageAI - Copilot: 40% used", service.For("copilot") ?? incident with { ProviderId = "copilot" });
        True(tooltip.Contains("\nCopilot degraded: ", StringComparison.Ordinal));

        // In the all-providers tooltip, which already fills most of the shell's 127 characters, the
        // incident line goes right after the first line and survives; usage lines are trimmed instead.
        var full = "UsageAI\nCodex 10% | 22%\nClaude 34% | 78%\nCopilot 64%\nGemini 14% | 48%\nOne more provider line to fill it up";
        var withLongIncident = UsageApplicationContext.WithIncident(full, new ProviderIncident("claude", IncidentSeverity.MajorOutage, new string('x', 200), new Uri("https://status.claude.com/")));
        True(withLongIncident.Length <= 127);
        True(withLongIncident.StartsWith("UsageAI\nClaude outage: xxx", StringComparison.Ordinal));
        Equal("UsageAI - Copilot: 40% used", UsageApplicationContext.WithIncident("UsageAI - Copilot: 40% used", null));
        using var plain = TrayIconFactory.Create(40, size: 32);
        using var marked = TrayIconFactory.Create(40, size: 32, incident: IncidentSeverity.MajorOutage);
        using var plainBitmap = plain.ToBitmap();
        using var markedBitmap = marked.ToBitmap();
        True(plainBitmap.GetPixel(29, 2).A < markedBitmap.GetPixel(29, 2).A);
        using var tank = TrayIconFactory.CreateTank(40, 40, size: 32, incident: IncidentSeverity.Degraded);

        // Turning incidents off while a check is still in flight is not undone by its late answer.
        var release = new TaskCompletionSource();
        using var slow = new HttpClient(new StubHttpHandler(async (_, _, _) =>
        {
            await release.Task;
            return JsonResponse(HttpStatusCode.OK, degraded);
        }));
        var racing = new ProviderIncidentService(slow, [ProviderIncidentService.Sources.Single(source => source.ProviderId == "copilot")]);
        var inFlight = racing.RefreshIfDueAsync(enabled: true, now);
        await racing.RefreshIfDueAsync(enabled: false, now);
        release.SetResult();
        await inFlight;
        Null(racing.For("copilot"));

        // Like provider polling, status pages are not read while the session is locked; unlocking
        // checks them at once.
        var lockedRequests = 0;
        using var lockedHttp = new HttpClient(new StubHttpHandler((_, _, _) =>
        {
            lockedRequests++;
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, degraded));
        }));
        var lockedClient = new QueueUsageClient("copilot", "GitHub Copilot");
        for (var index = 0; index < 4; index++)
        {
            lockedClient.Enqueue(Snapshot("copilot", "GitHub Copilot", 40, DateTimeOffset.Now));
        }

        using var context = new UsageApplicationContext(
            new IUsageClient[] { lockedClient },
            new AppSettings { GlobalHotkeyEnabled = false, HistoryEnabled = false, NotificationsEnabled = false },
            showTrayIcon: false,
            incidents: new ProviderIncidentService(lockedHttp, [ProviderIncidentService.Sources.Single(source => source.ProviderId == "copilot")]));
        context.HandleSessionSwitch(Microsoft.Win32.SessionSwitchReason.SessionLock);
        await InvokePrivateTaskAsync(context, "RefreshIncidentsIfDueAsync");
        Equal(0, lockedRequests);
        context.HandleSessionSwitch(Microsoft.Win32.SessionSwitchReason.SessionUnlock);
        await WaitForConditionAsync(() => lockedRequests == 1);
    }

    public static async Task TestDiagnosticAttemptsAsync()
    {
        static string Describe(IReadOnlyList<ProviderAttempt> attempts) =>
            string.Join(',', attempts.Select(attempt => $"{attempt.Source}:{attempt.Outcome}"));

        // Nothing is recorded outside a diagnostic run.
        False(ProviderAttempts.IsRecording);
        ProviderAttempts.Record("agy", "answered");

        var attempts = ProviderAttempts.Begin();
        try
        {
            ProviderAttempts.Record("agy-hub", "no-answer");
            // Anything outside the fixed vocabulary is replaced, so no text from a provider can leak.
            ProviderAttempts.Record("Bearer ghp_secret", "answered at port 51234");
            Equal("a", await ProviderAttempts.TrackAsync("tracked", () => Task.FromResult<string?>("a")));
            Null(await ProviderAttempts.TrackAsync("tracked", () => Task.FromResult<string?>(null)));
            await ThrowsAsync<InvalidOperationException>(() =>
                ProviderAttempts.TrackAsync<string>("tracked", () => throw new InvalidOperationException("detail")));
            Equal("agy-hub:no-answer,unknown:unknown,tracked:answered,tracked:no-answer,tracked:failed", Describe(attempts));
            for (var index = 0; index < 40; index++)
            {
                ProviderAttempts.Record("filler", "answered");
            }

            Equal(32, attempts.Count);

            var json = global::UsageAI.Program.DiagnosticJson(null, attempts.Take(2).ToArray());
            True(json.Contains("\"Attempts\"", StringComparison.Ordinal));
            False(json.Contains("ghp_secret", StringComparison.Ordinal));
            var withSnapshot = global::UsageAI.Program.DiagnosticJson(Snapshot("codex", "Codex", 12, DateTimeOffset.Now), attempts.Take(1).ToArray());
            True(withSnapshot.Contains("\"Plan\"", StringComparison.Ordinal));
            True(withSnapshot.Contains("\"agy-hub\"", StringComparison.Ordinal));
        }
        finally
        {
            ProviderAttempts.End();
        }

        // Gemini reports every path it tried, in order, before its combined error.
        var environment = SaveEnvironment("GEMINI_CONFIG_DIR");
        var directory = Path.Combine(AppPaths.DataDirectory, $"gemini-attempts-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            Environment.SetEnvironmentVariable("GEMINI_CONFIG_DIR", directory);
            using var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                throw new InvalidOperationException("HTTP should not be reached.")));
            var gemini = ProviderAttempts.Begin();
            try
            {
                await ThrowsAsync<GeminiUsageException>(() =>
                    new GeminiUsageClient(http, NoLocalGeminiSnapshot, hasAgyCli: () => true).GetUsageAsync());
                Equal("agy-hub-serving:not-running,antigravity-local:no-answer,agy:no-answer,gemini-cli:not-signed-in", Describe(gemini));
            }
            finally
            {
                ProviderAttempts.End();
            }
        }
        finally
        {
            RestoreEnvironment(environment);
            Directory.Delete(directory, recursive: true);
        }

        Equal("unsupported-client", GeminiUsageClient.GeminiCliOutcome(new GeminiUsageException(GeminiUsageClient.ConsumerTierShutdownMessage)));
        Equal("rate-limited", GeminiUsageClient.GeminiCliOutcome(new GeminiUsageException("Google Cloud API rate-limited the quota request.")));
        Equal("timeout", GeminiUsageClient.GeminiCliOutcome(new GeminiUsageException("Gemini usage request timed out after 15 seconds.")));
        Equal("failed", GeminiUsageClient.GeminiCliOutcome(new GeminiUsageException("Something else.")));

        // Codex says whether its HTTP path was usable before the app-server answered.
        using (var unused = new HttpClient(new StubHttpHandler((_, _, _) =>
                   throw new InvalidOperationException("HTTP should not be reached."))))
        {
            static Task<(JsonElement RateLimits, JsonElement? Account)> AppServer(CancellationToken _)
            {
                using var rateLimits = JsonDocument.Parse(
                    """{"rateLimitsByLimitId":{"codex":{"primary":{"usedPercent":4,"windowDurationMins":300}}}}""");
                return Task.FromResult<(JsonElement, JsonElement?)>((rateLimits.RootElement.Clone(), null));
            }

            var codex = ProviderAttempts.Begin();
            try
            {
                await new CodexUsageClient(unused, () => null, AppServer).GetUsageAsync();
                Equal("chatgpt-http:no-usable-login,codex-app-server:answered", Describe(codex));
            }
            finally
            {
                ProviderAttempts.End();
            }
        }
    }

    public static async Task TestCopilotHostsAndEndedSubscriptionAsync()
    {
        // A token goes only to the GitHub service that issued it.
        Equal(new Uri("https://api.github.com/copilot_internal/user"), GitHubCopilotUsageClient.UserEndpointFor("github.com"));
        Equal(new Uri("https://api.octocorp.ghe.com/copilot_internal/user"), GitHubCopilotUsageClient.UserEndpointFor("https://OctoCorp.ghe.com/login"));
        Null(GitHubCopilotUsageClient.UserEndpointFor("github.mycorp.com"));
        Null(GitHubCopilotUsageClient.UserEndpointFor("ghe.com"));
        Null(GitHubCopilotUsageClient.UserEndpointFor("evil.ghe.com.attacker.example"));
        Null(GitHubCopilotUsageClient.UserEndpointFor("api.ghe.com@attacker.example"));
        Null(GitHubCopilotUsageClient.UserEndpointFor(null));

        // Only keys that look like a host name one.
        Equal("github.com", GitHubCopilotUsageClient.HostFromKey("github.com:Ov23liExample", holdsToken: true));
        Equal("octocorp.ghe.com", GitHubCopilotUsageClient.HostFromKey("https://octocorp.ghe.com:dev", holdsToken: true));
        Equal("github.mycorp.com", GitHubCopilotUsageClient.HostFromKey("github.mycorp.com", holdsToken: true));
        Null(GitHubCopilotUsageClient.HostFromKey("settings.panel", holdsToken: false));
        Null(GitHubCopilotUsageClient.HostFromKey("first", holdsToken: true));

        // A key written as a host that cannot be read as one is not github.com's.
        True(GitHubCopilotUsageClient.NamesUnreadableHost("ghes:Iv1Example"));
        True(GitHubCopilotUsageClient.NamesUnreadableHost("https://ghes/"));
        False(GitHubCopilotUsageClient.NamesUnreadableHost("github.com:Ov23liExample"));
        False(GitHubCopilotUsageClient.NamesUnreadableHost("settings.panel"));
        False(GitHubCopilotUsageClient.NamesUnreadableHost("first"));

        var directory = Path.Combine(AppPaths.DataDirectory, $"copilot-hosts-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var appsJson = Path.Combine(directory, "apps.json");
            File.WriteAllText(
                appsJson,
                """
                {
                  "github.com:Ov23liExample": {"user": "dev", "oauth_token": "gh-token", "githubAppId": "Ov23liExample"},
                  "octocorp.ghe.com:Iv1Example": {"user": "dev", "oauth_token": "ghe-token"},
                  "github.mycorp.com": {"user": "dev", "oauth_token": "ghes-token"},
                  "ghes:Iv1Example": {"user": "dev", "oauth_token": "single-label-token"},
                  "nested": {"copilotTokens": {"https://second.ghe.com:dev": "ghe-cli-token", "https://ghes:dev": "single-label-cli-token", "plain": "plain-token"}}
                }
                """);
            var tokens = new HashSet<string>(StringComparer.Ordinal);
            InvokePrivateStatic<object?>(typeof(GitHubCopilotUsageClient), "AddTokensFromFile", tokens, appsJson);
            // The self-hosted Enterprise Server tokens are left out rather than sent to github.com,
            // a server known only by a single-label name included.
            Equal("gh-token,ghe-token,ghe-cli-token,plain-token", string.Join(',', tokens));

            // Windows Credential Manager names the host in the account the token was saved under.
            GitHubCopilotUsageClient.AddSavedToken(tokens, "https://github.com:dev", "saved-gh-token");
            GitHubCopilotUsageClient.AddSavedToken(tokens, "https://third.ghe.com:dev", "saved-ghe-token");
            GitHubCopilotUsageClient.AddSavedToken(tokens, "https://github.mycorp.com:dev", "saved-ghes-token");
            GitHubCopilotUsageClient.AddSavedToken(tokens, "https://ghes:dev", "saved-single-label-token");
            GitHubCopilotUsageClient.AddSavedToken(tokens, "dev", "saved-plain-token");
            Equal(
                "gh-token,ghe-token,ghe-cli-token,plain-token,saved-gh-token,saved-ghe-token,saved-plain-token",
                string.Join(',', tokens));

            var hosts = new Dictionary<string, string>(StringComparer.Ordinal);
            using var http = new HttpClient(new StubHttpHandler((request, _, _) =>
            {
                hosts[request.Headers.Authorization!.Parameter!] = request.RequestUri!.Host;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }));
            await ThrowsAsync<GitHubCopilotUsageException>(() =>
                new GitHubCopilotUsageClient(http, _ => Task.FromResult<IReadOnlyList<string>>(tokens.ToArray())).GetUsageAsync());
            Equal("api.github.com", hosts["gh-token"]);
            Equal("api.octocorp.ghe.com", hosts["ghe-token"]);
            Equal("api.second.ghe.com", hosts["ghe-cli-token"]);
            Equal("api.github.com", hosts["plain-token"]);
            Equal("api.github.com", hosts["saved-gh-token"]);
            Equal("api.third.ghe.com", hosts["saved-ghe-token"]);
            Equal("api.github.com", hosts["saved-plain-token"]);
            False(hosts.ContainsKey("ghes-token"));
            False(hosts.ContainsKey("saved-ghes-token"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        // An ended subscription says so, instead of a generic "invalid data" error, and other tokens
        // are not tried once GitHub has answered for the account.
        var calls = 0;
        using var ended = new HttpClient(new StubHttpHandler((_, _, _) =>
        {
            calls++;
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"access_type_sku":"subscription_ended","copilot_plan":"individual"}"""));
        }));
        var endedException = await ThrowsAsync<GitHubCopilotUsageException>(() =>
            new GitHubCopilotUsageClient(ended, _ => Task.FromResult<IReadOnlyList<string>>(["first-token", "second-token"])).GetUsageAsync());
        Equal(GitHubCopilotUsageClient.SubscriptionEndedMessage, endedException.Message);
        Equal(1, calls);
    }

    public static async Task TestClaudeLimitsAndResetCreditsAsync()
    {
        var now = DateTimeOffset.Parse("2026-11-05T10:00:00Z", CultureInfo.InvariantCulture);
        static JsonElement Json(string json)
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }

        // The shape api/oauth/usage?cedar_ember=1 returns, with model-scoped weekly limits and grants.
        var usage = Json(
            """
            {
              "five_hour": {"utilization": 28.0, "resets_at": "2026-11-05T12:29:59.539726+00:00"},
              "seven_day": {"utilization": 46.0, "resets_at": "2026-11-09T12:59:59.539741+00:00"},
              "seven_day_opus": {"utilization": 99.0},
              "seven_day_sonnet": {"utilization": 15.0, "resets_at": "2026-11-09T12:59:59Z"},
              "extra_usage": {"is_enabled": false},
              "limits": [
                {"kind": "session", "group": "session", "percent": 28, "resets_at": "2026-11-05T12:29:59Z", "scope": null},
                {"kind": "weekly_all", "group": "weekly", "percent": 46, "resets_at": "2026-11-09T12:59:59Z", "scope": null},
                {"kind": "weekly_scoped", "group": "weekly", "percent": 61, "resets_at": "2026-11-09T12:59:59Z",
                 "scope": {"model": {"id": "claude-opus-5", "display_name": "Claude Opus 5"}}},
                {"kind": "weekly_scoped", "group": "weekly", "percent": 12, "scope": {"model": {"id": "claude-haiku-5"}}},
                {"kind": "weekly_scoped", "group": "weekly", "percent": "n/a", "scope": {"model": {"display_name": "Broken"}}}
              ],
              "cedar_ember": {
                "eligible": true,
                "grants": [
                  {"id": "grant-handle-never-read", "resets_left": 2, "paused": false, "starts_at": "2026-11-01T00:00:00Z", "ends_at": "2026-12-01T00:00:00Z"},
                  {"resets_left": 1, "paused": true},
                  {"resets_left": 1},
                  {"resets_left": 1, "paused": false, "starts_at": "2026-11-06T00:00:00Z"},
                  {"resets_left": 1, "paused": false, "ends_at": "2026-11-05T09:00:00Z"},
                  {"resets_left": 1, "paused": false}
                ]
              }
            }
            """);
        var snapshot = ClaudeCodeUsageClient.ParseSnapshot(usage, "Pro", now);
        Equal(
            "5-hour|Weekly|Weekly Opus 5|Weekly claude-haiku-5|Weekly Sonnet|Reset credits",
            string.Join('|', snapshot.Metrics.Select(metric => metric.Name)));
        Equal(46, snapshot.Metrics[1].UsedPercent);
        // The scoped "Weekly Opus 5" already covers the legacy seven_day_opus reading, so it is not shown twice.
        Equal(61, snapshot.Metrics[2].UsedPercent);
        Equal(UsageMetricKind.Rolling, snapshot.Metrics[2].Kind);
        Equal(15, snapshot.Metrics[4].UsedPercent);
        // Two resets from the live grant plus one from the open-ended one; paused, unflagged, not yet
        // started and expired grants do not count.
        Equal("3", snapshot.Metrics[5].RemainingText);
        Equal(UsageMetricKind.Balance, snapshot.Metrics[5].Kind);

        Equal("Free limit resets · use by " + ClaudeCodeUsageClient.UseByText(DateTimeOffset.Parse("2026-12-01T00:00:00Z", CultureInfo.InvariantCulture), now), snapshot.Metrics[5].UsageText);

        // An implausible total is treated as malformed rather than shown.
        Equal(0, ClaudeCodeUsageClient.ParseResetGrants(
            Json("""{"cedar_ember":{"grants":[{"resets_left":40,"paused":false},{"resets_left":20,"paused":false}]}}"""), now).Count);
        Equal(0, ClaudeCodeUsageClient.ParseResetGrants(Json("""{"cedar_ember":null}"""), now).Count);

        // Each kind of reset is its own row, named as the Claude CLI names it: one that gives back
        // weekly use is a Fable reset whatever its type, else the type decides, else what it clears.
        var kinds = ClaudeCodeUsageClient.ParseResetGrants(
            Json(
                """
                {"cedar_ember":{"eligible":true,"grants":[
                  {"resets_left":1,"paused":false,"type":"full","gives_back_weekly":true,"clears":["five_hour"],"ends_at":"2026-11-17T07:59:00Z"},
                  {"resets_left":1,"paused":false,"type":"full","ends_at":"2026-11-20T00:00:00Z"},
                  {"resets_left":2,"paused":false,"clears":["five_hour"]},
                  {"resets_left":1,"paused":false,"clears":["seven_day"]},
                  {"resets_left":1,"paused":false,"type":"session","ends_at":"2026-11-12T00:00:00Z"},
                  {"resets_left":1,"paused":false,"clears":["five_hour","seven_day"],"ends_at":"2026-11-18T00:00:00Z"}
                ]}}
                """),
            now);
        Equal(
            "Fable reset=1|5-hour reset=3|Weekly reset=1|Full reset=2",
            string.Join('|', kinds.Select(metric => $"{metric.Name}={metric.RemainingText}")));
        Equal(
            "Gives back what Fable used this week · use by " + ClaudeCodeUsageClient.UseByText(DateTimeOffset.Parse("2026-11-17T07:59:00Z", CultureInfo.InvariantCulture), now),
            kinds[0].UsageText);
        // A kind's earliest deadline is the one shown; a grant without one adds no date.
        Equal(
            "Clears the 5-hour limit · use by " + ClaudeCodeUsageClient.UseByText(DateTimeOffset.Parse("2026-11-12T00:00:00Z", CultureInfo.InvariantCulture), now),
            kinds[1].UsageText);
        Equal("Clears the weekly limit", kinds[2].UsageText);
        Equal(
            "Clears the 5-hour and weekly limits · use by " + ClaudeCodeUsageClient.UseByText(DateTimeOffset.Parse("2026-11-18T00:00:00Z", CultureInfo.InvariantCulture), now),
            kinds[3].UsageText);
        True(kinds.All(metric => metric.Kind == UsageMetricKind.Balance && !metric.HasQuota));

        // A use-by date names its year only when it is not this one.
        var midYear = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 6, 15, 12, 0, 0)));
        Equal("17 Nov", ClaudeCodeUsageClient.UseByText(midYear.AddDays(155), midYear));
        Equal("5 Jan 2027", ClaudeCodeUsageClient.UseByText(new DateTimeOffset(2027, 1, 5, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2027, 1, 5, 12, 0, 0))), midYear));

        // The reset request names itself as the CLI, with a version only when it is a plain x.y.z.
        Equal("claude-cli/2.1.321 (external, cli)", ClaudeCodeUsageClient.ClaudeCliUserAgent("2.1.321"));
        Equal("claude-cli/2.1.0 (external, cli)", ClaudeCodeUsageClient.ClaudeCliUserAgent(null));
        Equal("claude-cli/2.1.0 (external, cli)", ClaudeCodeUsageClient.ClaudeCliUserAgent("2.1.321\r\nX: y"));
        Equal("claude-cli/2.1.0 (external, cli)", ClaudeCodeUsageClient.ClaudeCliUserAgent("2.1"));

        // The installed version is read from the CLI's files, never by running it: npm's package.json,
        // or a native executable's file version.
        var cliFolder = Path.Combine(Path.GetTempPath(), "usageai-claude-cli-" + Guid.NewGuid().ToString("N"));
        var claudePath = Environment.GetEnvironmentVariable("CLAUDE_PATH");
        try
        {
            var package = Path.Combine(cliFolder, "node_modules", "@anthropic-ai", "claude-code");
            Directory.CreateDirectory(package);
            await File.WriteAllTextAsync(Path.Combine(package, "cli.js"), string.Empty);
            await File.WriteAllTextAsync(Path.Combine(package, "package.json"), """{"name":"@anthropic-ai/claude-code","version":"9.8.7-beta.1"}""");
            await File.WriteAllTextAsync(Path.Combine(cliFolder, "node.exe"), string.Empty);
            await File.WriteAllTextAsync(Path.Combine(cliFolder, "claude.cmd"), "@echo off");
            Environment.SetEnvironmentVariable("CLAUDE_PATH", Path.Combine(cliFolder, "claude.cmd"));
            ClaudeCodeUsageClient.ForgetInstalledClaudeCliVersion();
            Equal("9.8.7", ClaudeCodeUsageClient.InstalledClaudeCliVersion());

            // Kept for a while: a changed install is read again only once the cached answer ages out.
            Environment.SetEnvironmentVariable("CLAUDE_PATH", Environment.ProcessPath);
            Equal("9.8.7", ClaudeCodeUsageClient.InstalledClaudeCliVersion());
            ClaudeCodeUsageClient.ForgetInstalledClaudeCliVersion();
            var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(Environment.ProcessPath!);
            Equal(
                info.FileMajorPart + info.FileMinorPart + info.FileBuildPart > 0 ? $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}" : null,
                ClaudeCodeUsageClient.InstalledClaudeCliVersion());

            // The Claude Code editor extension's copy is read by its folder's version, as the extension reads it.
            var bundled = Path.Combine(cliFolder, "anthropic.claude-code-2.1.400-win32-x64", "resources", "native-binary");
            Directory.CreateDirectory(bundled);
            await File.WriteAllTextAsync(Path.Combine(bundled, "claude.exe"), string.Empty);
            Environment.SetEnvironmentVariable("CLAUDE_PATH", Path.Combine(bundled, "claude.exe"));
            ClaudeCodeUsageClient.ForgetInstalledClaudeCliVersion();
            Equal("2.1.400", ClaudeCodeUsageClient.InstalledClaudeCliVersion());

            // A malformed package.json costs only the version, never an exception into the usage request.
            foreach (var malformed in new[] { "[]", "\"2.1.321\"", """{"version":["2.1.321"]}""", """{"version":"2.1"}""", "{" })
            {
                await File.WriteAllTextAsync(Path.Combine(package, "package.json"), malformed);
                Environment.SetEnvironmentVariable("CLAUDE_PATH", Path.Combine(cliFolder, "claude.cmd"));
                ClaudeCodeUsageClient.ForgetInstalledClaudeCliVersion();
                Null(ClaudeCodeUsageClient.InstalledClaudeCliVersion());
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLAUDE_PATH", claudePath);
            ClaudeCodeUsageClient.ForgetInstalledClaudeCliVersion();
            Directory.Delete(cliFolder, recursive: true);
        }

        // A plan Claude meters nothing for reads as such, never as 0% used or as a failure.
        var free = ClaudeCodeUsageClient.ParseSnapshot(
            Json("""{"five_hour": null, "seven_day": null, "limits": []}"""), "Free", now);
        Equal(1, free.Metrics.Count);
        Equal(ClaudeCodeUsageClient.NoLimitsReportedText, free.Metrics[0].UsageText);
        False(free.Metrics[0].HasQuota);
        await ThrowsAsync<ClaudeCodeUsageException>(() =>
            Task.FromResult(ClaudeCodeUsageClient.ParseSnapshot(Json("""{"unexpected": true}"""), "Pro", now)));

        // Reset credits are asked for; an API that rejects the parameter is asked again without it.
        var environment = SaveEnvironment(
            "USAGEAI_CLAUDE_OAUTH_TOKEN",
            "USAGEAI_CLAUDE_OAUTH_SCOPES",
            "USAGEAI_CLAUDE_SESSION_KEY",
            "CLAUDE_AI_SESSION_KEY",
            "CLAUDE_WEB_SESSION_KEY");
        try
        {
            Environment.SetEnvironmentVariable("USAGEAI_CLAUDE_OAUTH_TOKEN", "claude-access-token");
            Environment.SetEnvironmentVariable("USAGEAI_CLAUDE_OAUTH_SCOPES", "user:profile");
            Environment.SetEnvironmentVariable("USAGEAI_CLAUDE_SESSION_KEY", null);
            Environment.SetEnvironmentVariable("CLAUDE_AI_SESSION_KEY", null);
            Environment.SetEnvironmentVariable("CLAUDE_WEB_SESSION_KEY", null);
            // Only the reset request carries the Claude CLI's agent; the plain retry is UsageAI's own.
            var urls = new List<string>();
            using (var http = new HttpClient(new StubHttpHandler((request, _, _) =>
                   {
                       urls.Add($"{request.RequestUri!.AbsoluteUri} {request.Headers.UserAgent}");
                       return Task.FromResult(request.RequestUri.Query.Contains("cedar_ember", StringComparison.Ordinal)
                           ? new HttpResponseMessage(HttpStatusCode.BadRequest)
                           : JsonResponse(HttpStatusCode.OK, """{"five_hour":{"utilization":7}}"""));
                   })))
            {
                var retried = await new ClaudeCodeUsageClient(http, () => Array.Empty<string>(), claudeCliVersion: () => "2.1.321").GetUsageAsync();
                Equal(7, retried.Primary!.UsedPercent);
                Equal(
                    "https://api.anthropic.com/api/oauth/usage?cedar_ember=1 claude-cli/2.1.321 (external, cli)|" +
                    $"https://api.anthropic.com/api/oauth/usage {AppIdentity.UserAgent}",
                    string.Join('|', urls));
            }

            // Usage never depends on the CLI's agent: a 401 to that request is asked again plainly too.
            var refusedAgent = 0;
            using (var http = new HttpClient(new StubHttpHandler((request, _, _) =>
                   {
                       var asCli = request.Headers.UserAgent.ToString().StartsWith("claude-cli/", StringComparison.Ordinal);
                       refusedAgent += asCli ? 1 : 0;
                       return Task.FromResult(asCli
                           ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                           : JsonResponse(HttpStatusCode.OK, """{"five_hour":{"utilization":11}}"""));
                   })))
            {
                var plain = await new ClaudeCodeUsageClient(http, () => Array.Empty<string>(), claudeCliVersion: () => null).GetUsageAsync();
                Equal(11, plain.Primary!.UsedPercent);
                Equal(1, refusedAgent);
            }

            // The web path asks for reset credits too, and its overage refresh keeps them.
            Environment.SetEnvironmentVariable("USAGEAI_CLAUDE_SESSION_KEY", "sk-ant-sid01-synthetic");
            var webUrls = new List<string>();
            using (var web = new HttpClient(new StubHttpHandler((request, _, _) =>
                   {
                       var address = request.RequestUri!.AbsoluteUri;
                       webUrls.Add(address);
                       return Task.FromResult(address switch
                       {
                           _ when address.EndsWith("/api/account", StringComparison.Ordinal) => JsonResponse(
                               HttpStatusCode.OK,
                               """{"email_address":"dev@example.com","memberships":[{"organization":{"uuid":"org-1"}}]}"""),
                           _ when address.EndsWith("/usage?cedar_ember=1", StringComparison.Ordinal) => JsonResponse(
                               HttpStatusCode.OK,
                               """{"five_hour":{"utilization":5},"cedar_ember":{"grants":[{"resets_left":1,"paused":false}]}}"""),
                           _ when address.EndsWith("/overage_spend_limit", StringComparison.Ordinal) => JsonResponse(
                               HttpStatusCode.OK,
                               """{"is_enabled":true,"used_credits":250,"monthly_credit_limit":1000,"currency":"USD"}"""),
                           _ => new HttpResponseMessage(HttpStatusCode.NotFound),
                       });
                   })))
            {
                var viaWeb = await ClaudeWebUsageClient.GetUsageAsync(web, CancellationToken.None);
                True(webUrls.Any(url => url.EndsWith("/organizations/org-1/usage?cedar_ember=1", StringComparison.Ordinal)));
                True(viaWeb.Metrics.Any(metric => metric.Name == "Reset credits" && metric.RemainingText == "1"));
                True(viaWeb.Metrics.Any(metric => metric.Name == "Extra usage"));
            }

            // A Cloudflare browser check is not a dead session: it pauses the web path, keeps the key,
            // and is never retried without the parameter.
            var challenged = 0;
            using (var cloudflare = new HttpClient(new StubHttpHandler((request, _, _) =>
                   {
                       challenged++;
                       var response = new HttpResponseMessage(HttpStatusCode.Forbidden)
                       {
                           Content = new StringContent("<html>Just a moment...</html>", Encoding.UTF8, "text/html"),
                       };
                       response.Headers.TryAddWithoutValidation("cf-mitigated", "challenge");
                       return Task.FromResult(response);
                   })))
            {
                var blocked = await ThrowsAsync<ClaudeWebUsageException>(() =>
                    ClaudeWebUsageClient.GetUsageAsync(cloudflare, CancellationToken.None));
                True(blocked.Message.Contains("browser check", StringComparison.Ordinal));
                Equal(TimeSpan.FromMinutes(15), blocked.RetryAfter);
            }

            using (var html = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                   {
                       Content = new StringContent("<html></html>", Encoding.UTF8, "text/html"),
                   })
            {
                html.Headers.Server.ParseAdd("cloudflare");
                True(ClaudeWebUsageClient.IsCloudflareChallenge(html));
            }

            using (var plain = new HttpResponseMessage(HttpStatusCode.Forbidden)
                   {
                       Content = new StringContent("{}", Encoding.UTF8, "application/json"),
                   })
            {
                False(ClaudeWebUsageClient.IsCloudflareChallenge(plain));
            }
        }
        finally
        {
            RestoreEnvironment(environment);
        }
    }

    public static async Task TestCodexHttpUsageAsync()
    {
        static string Jwt(object payload)
        {
            static string Segment(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return $"{Segment("""{"alg":"none"}""")}.{Segment(JsonSerializer.Serialize(payload))}.signature";
        }

        var now = DateTimeOffset.UtcNow;
        var live = Jwt(new { exp = now.AddHours(1).ToUnixTimeSeconds() });
        Equal(now.AddHours(1).ToUnixTimeSeconds(), CodexUsageClient.JwtExpiry(live)!.Value.ToUnixTimeSeconds());
        Null(CodexUsageClient.JwtExpiry("not-a-jwt"));
        Null(CodexUsageClient.JwtExpiry("a.!!!.c"));

        var home = Path.Combine(AppPaths.DataDirectory, $"codex-http-{Guid.NewGuid():N}");
        Directory.CreateDirectory(home);
        try
        {
            void WriteAuth(string json) => File.WriteAllText(Path.Combine(home, "auth.json"), json);
            CodexHttpCredentials? Read() => CodexUsageClient.ReadHttpCredentials(home, now);

            // No login file, or an API-key login, leaves usage to the app-server.
            Null(Read());
            WriteAuth("""{"auth_mode":"apikey","OPENAI_API_KEY":"sk-synthetic"}""");
            Null(Read());

            static string Auth(object tokens) => JsonSerializer.Serialize(new { auth_mode = "chatgpt", tokens });
            WriteAuth(Auth(new { access_token = live, account_id = "acct-123_x", refresh_token = "never-read" }));
            var credentials = Read();
            Equal(live, credentials!.AccessToken);
            Equal("acct-123_x", credentials.AccountId);
            False(credentials.ToString().Contains(live, StringComparison.Ordinal));

            // An expired or nearly expired token is the CLI's to renew.
            WriteAuth(Auth(new { access_token = Jwt(new { exp = now.AddSeconds(30).ToUnixTimeSeconds() }) }));
            Null(Read());

            // A token that is no JWT is used as is; a malformed account id is left out.
            WriteAuth("""{"tokens":{"access_token":"opaque-token","account_id":"bad id\r\n"}}""");
            Equal("opaque-token", Read()!.AccessToken);
            Null(Read()!.AccountId);
            WriteAuth("""{"tokens":{"access_token":"bad token"}}""");
            Null(Read());
            WriteAuth("not json");
            Null(Read());

            // A custom backend is honoured by the app-server only, so the token never goes elsewhere.
            WriteAuth(Auth(new { access_token = live }));
            File.WriteAllText(Path.Combine(home, "config.toml"), "# chatgpt_base_url = \"https://example.test\"\nmodel = \"x\"\n");
            NotNull(Read());
            File.WriteAllText(Path.Combine(home, "config.toml"), "[profile]\n  chatgpt_base_url = \"https://example.test\"\n");
            Null(Read());
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }

        const string usageJson = """
            {
              "email": "dev@example.com",
              "plan_type": "pro",
              "rate_limit": {
                "primary_window": { "used_percent": 12.6, "limit_window_seconds": 18000, "reset_at": 1793883681 },
                "secondary_window": { "used_percent": 71, "limit_window_seconds": 604800, "reset_at": 1794140279 }
              },
              "additional_rate_limits": [
                { "limit_name": "GPT-5.3-Codex-Spark", "rate_limit": { "primary_window": { "used_percent": 40, "limit_window_seconds": 18000 } } },
                { "limit_name": "No windows", "rate_limit": {} },
                "noise"
              ],
              "credits": { "has_credits": true, "unlimited": false, "balance": "4.50" },
              "rate_limit_reset_credits": { "available_count": 2, "applicable_available_count": 0 }
            }
            """;
        using (var document = JsonDocument.Parse(usageJson))
        {
            var parsed = CodexUsageClient.ParseHttpSnapshot(document.RootElement);
            Equal("Pro", parsed.Plan);
            Equal("dev@example.com", parsed.AccountName);
            Equal(
                "5-hour|Weekly|GPT-5.3-Codex-Spark 5-hour|Credits|Reset credits",
                string.Join('|', parsed.Metrics.Select(metric => metric.Name)));
            Equal(13, parsed.Metrics[0].UsedPercent);
            Equal(300L, parsed.Metrics[0].DurationMinutes);
            Equal(10_080L, parsed.Metrics[1].DurationMinutes);
            Equal(DateTimeOffset.FromUnixTimeSeconds(1794140279), parsed.Metrics[1].ResetsAt);
            Equal("4.50", parsed.Metrics[3].RemainingText);
            Equal("2", parsed.Metrics[4].RemainingText);
        }

        using (var noWindows = JsonDocument.Parse("""{"rate_limit":{"primary_window":null}}"""))
        {
            await ThrowsAsync<CodexUsageException>(() => Task.FromResult(CodexUsageClient.ParseHttpSnapshot(noWindows.RootElement)));
        }

        var appServerCalls = 0;
        Task<(JsonElement RateLimits, JsonElement? Account)> AppServer(CancellationToken _)
        {
            appServerCalls++;
            using var rateLimits = JsonDocument.Parse(
                """{"rateLimitsByLimitId":{"codex":{"planType":"plus","primary":{"usedPercent":44,"windowDurationMins":300}}}}""");
            return Task.FromResult<(JsonElement, JsonElement?)>((rateLimits.RootElement.Clone(), null));
        }

        var credentialsForClient = new CodexHttpCredentials("access-token", "acct-1");
        async Task<UsageSnapshot> Fetch(Func<HttpRequestMessage, HttpResponseMessage> respond, CodexHttpCredentials? withCredentials = null)
        {
            using var http = new HttpClient(new StubHttpHandler((request, _, _) => Task.FromResult(respond(request))));
            return await new CodexUsageClient(http, () => withCredentials ?? credentialsForClient, AppServer).GetUsageAsync();
        }

        // A live ChatGPT login is read over HTTPS, and the app-server is never started.
        var viaHttp = await Fetch(request =>
        {
            Equal(CodexUsageClient.UsageEndpoint, request.RequestUri);
            Equal("Bearer access-token", request.Headers.Authorization!.ToString());
            Equal("acct-1", request.Headers.GetValues("ChatGPT-Account-Id").Single());
            return JsonResponse(HttpStatusCode.OK, usageJson);
        });
        Equal("chatgpt-http", viaHttp.Source);
        Equal(0, appServerCalls);

        // A rejected token, an outage, or an unexpected answer falls back to the app-server.
        foreach (var respond in new Func<HttpRequestMessage, HttpResponseMessage>[]
                 {
                     _ => new HttpResponseMessage(HttpStatusCode.Unauthorized),
                     _ => new HttpResponseMessage(HttpStatusCode.InternalServerError),
                     _ => JsonResponse(HttpStatusCode.OK, """{"unexpected":true}"""),
                     _ => JsonResponse(HttpStatusCode.OK, "not json"),
                     _ => throw new HttpRequestException("synthetic network failure"),
                 })
        {
            var fallback = await Fetch(respond);
            Equal("codex-app-server", fallback.Source);
            Equal(44, fallback.Metrics[0].UsedPercent);
        }

        Equal(5, appServerCalls);

        // A rate limit is reported with its retry window rather than retried through the app-server.
        var throttled = await ThrowsAsync<CodexUsageException>(() => Fetch(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(120));
            return response;
        }));
        Equal(TimeSpan.FromSeconds(120), throttled.RetryAfter);
        Equal(5, appServerCalls);

        // Without usable credentials HTTP is never attempted.
        using (var unused = new HttpClient(new StubHttpHandler((_, _, _) =>
                   throw new InvalidOperationException("HTTP should not be reached."))))
        {
            var withoutLogin = await new CodexUsageClient(unused, () => null, AppServer).GetUsageAsync();
            Equal("codex-app-server", withoutLogin.Source);
        }
    }

    public static async Task TestCodexProtocolAsync()
    {
        var environment = SaveEnvironment("CODEX_PATH", "CODEX_HOME");
        try
        {
            var executable = Environment.ProcessPath
                ?? throw new InvalidOperationException("The test executable path is unavailable.");
            True(File.Exists(executable));
            True(executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
            Environment.SetEnvironmentVariable("CODEX_PATH", executable);

            UsageAI.Tests.Program.SetCodexScenario("usageai-test-success");
            // An inherited CODEX_HOME never reaches the main login's app-server: it reads ~\.codex.
            Environment.SetEnvironmentVariable("CODEX_HOME", "usageai-test-auth-error");
            var snapshot = await new CodexUsageClient().GetUsageAsync();
            Environment.SetEnvironmentVariable("CODEX_HOME", null);
            Equal("Pro", snapshot.Plan);
            Equal(44, snapshot.Metrics[0].UsedPercent);
            Equal(61, snapshot.Metrics[1].UsedPercent);
            // The sandboxed server (the fixture refuses a bare `app-server`) names the account.
            Equal("dev@example.com", snapshot.AccountName);
            Equal("app-server -c sandbox_mode=\"read-only\" -c approval_policy=\"never\" --listen stdio://", string.Join(' ', CodexUsageClient.AppServerArguments));

            // An older CLI without account/read still returns usage, just without the account.
            UsageAI.Tests.Program.SetCodexScenario("usageai-test-account-error");
            var unnamed = await new CodexUsageClient().GetUsageAsync();
            Equal(44, unnamed.Metrics[0].UsedPercent);
            Null(unnamed.AccountName);
            Equal("Codex", new CodexUsageClient().DisplayName);
            Equal("codex login", new CodexUsageClient().SignInCommand);

            UsageAI.Tests.Program.SetCodexScenario("usageai-test-auth-error");
            var authentication = await ThrowsAsync<CodexUsageException>(
                () => new CodexUsageClient().GetUsageAsync());
            True(authentication.Message.Contains("codex login", StringComparison.OrdinalIgnoreCase));

            UsageAI.Tests.Program.SetCodexScenario("usageai-test-missing-result");
            var missing = await ThrowsAsync<CodexUsageException>(
                () => new CodexUsageClient().GetUsageAsync());
            True(missing.Message.Contains("without usage data", StringComparison.Ordinal));

            UsageAI.Tests.Program.SetCodexScenario("usageai-test-premature-exit");
            var stopped = await ThrowsAsync<CodexUsageException>(
                () => new CodexUsageClient().GetUsageAsync());
            True(stopped.Message.Contains("stopped", StringComparison.OrdinalIgnoreCase));

            UsageAI.Tests.Program.SetCodexScenario("usageai-test-generic-error");
            var generic = await ThrowsAsync<CodexUsageException>(
                () => new CodexUsageClient().GetUsageAsync());
            True(generic.Message.Contains("could not read", StringComparison.OrdinalIgnoreCase));

            UsageAI.Tests.Program.SetCodexScenario("usageai-test-too-many");
            var excessive = await ThrowsAsync<CodexUsageException>(
                () => new CodexUsageClient().GetUsageAsync());
            True(excessive.Message.Contains("too many", StringComparison.OrdinalIgnoreCase));

            Environment.SetEnvironmentVariable("CODEX_PATH", "relative-codex.exe");
            var invalidPath = await ThrowsAsync<CodexUsageException>(
                () => new CodexUsageClient().GetUsageAsync());
            True(invalidPath.Message.Contains("absolute path", StringComparison.OrdinalIgnoreCase));

            var launchDirectory = Path.Combine(AppPaths.DataDirectory, $"codex-launch-{Guid.NewGuid():N}");
            Directory.CreateDirectory(launchDirectory);
            try
            {
                var command = Path.Combine(launchDirectory, "codex.cmd");
                File.WriteAllText(command, "@echo off");
                Throws<CodexUsageException>(() =>
                    InvokePrivateStatic<object>(
                        typeof(CodexUsageClient),
                        "CreateLaunch",
                        command));

                var script = Path.Combine(
                    launchDirectory,
                    "node_modules",
                    "@openai",
                    "codex",
                    "bin",
                    "codex.js");
                Directory.CreateDirectory(Path.GetDirectoryName(script)!);
                File.WriteAllText(script, "// synthetic");
                var pathBeforeMissingNode = Environment.GetEnvironmentVariable("PATH");
                try
                {
                    Environment.SetEnvironmentVariable("PATH", launchDirectory);
                    Throws<CodexUsageException>(() =>
                        InvokePrivateStatic<object>(
                            typeof(CodexUsageClient),
                            "CreateLaunch",
                            command));
                }
                finally
                {
                    Environment.SetEnvironmentVariable("PATH", pathBeforeMissingNode);
                }

                var node = Path.Combine(launchDirectory, "node.exe");
                File.Copy(executable, node);
                var launch = InvokePrivateStatic<object>(
                    typeof(CodexUsageClient),
                    "CreateLaunch",
                    command);
                Equal(Path.GetFullPath(node), GetProperty<string>(launch, "Executable"));
                Equal(script, GetProperty<string>(launch, "Script"));

                var previousPath = Environment.GetEnvironmentVariable("PATH");
                try
                {
                    Environment.SetEnvironmentVariable("CODEX_PATH", null);
                    Environment.SetEnvironmentVariable("PATH", launchDirectory);
                    var codexExe = Path.Combine(launchDirectory, "codex.exe");
                    File.Copy(executable, codexExe);
                    var discovered = InvokePrivateStatic<object>(
                        typeof(CodexUsageClient),
                        "FindCodexLaunch");
                    Equal(Path.GetFullPath(codexExe), GetProperty<string>(discovered, "Executable"));
                }
                finally
                {
                    Environment.SetEnvironmentVariable("PATH", previousPath);
                }
            }
            finally
            {
                Directory.Delete(launchDirectory, recursive: true);
            }

            Equal(
                string.Empty,
                await InvokePrivateStaticTaskResultAsync<string>(
                    typeof(CodexUsageClient),
                    "TryReadErrorAsync",
                    Task.FromException<string>(
                        new InvalidOperationException("synthetic stderr failure"))));
            using var unstarted = new Process();
            var stopTask = InvokePrivateStatic<object>(
                typeof(CodexUsageClient),
                "StopProcessAsync",
                unstarted) as Task
                ?? throw new InvalidOperationException("StopProcessAsync returned no task.");
            await stopTask;
        }
        finally
        {
            RestoreEnvironment(environment);
            File.Delete(Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE")!, ".codex", UsageAI.Tests.Program.CodexScenarioFileName));
        }
    }

    public static async Task TestClaudeWebHttpAsync()
    {
        var environment = SaveEnvironment(
            "USAGEAI_CLAUDE_SESSION_KEY",
            "CLAUDE_AI_SESSION_KEY",
            "CLAUDE_WEB_SESSION_KEY");
        try
        {
            Environment.SetEnvironmentVariable("USAGEAI_CLAUDE_SESSION_KEY", "synthetic-web-session");
            Environment.SetEnvironmentVariable("CLAUDE_AI_SESSION_KEY", null);
            Environment.SetEnvironmentVariable("CLAUDE_WEB_SESSION_KEY", null);

            var successHandler = new StubHttpHandler((request, _, _) =>
            {
                True(request.Headers.TryGetValues("Cookie", out var cookies));
                True(cookies!.Single().StartsWith("sessionKey=", StringComparison.Ordinal));
                True(request.Headers.Contains("anthropic-client-platform"));

                var path = request.RequestUri!.AbsolutePath;
                if (path == "/api/account")
                {
                    return Task.FromResult(JsonResponse(
                        HttpStatusCode.OK,
                        """
                        {
                          "email_address":"web@example.com",
                          "rate_limit_tier":"max_5x",
                          "memberships":[{"organization":{"uuid":"org/id"}}]
                        }
                        """));
                }

                if (path.EndsWith("/usage", StringComparison.Ordinal))
                {
                    True(request.RequestUri.AbsoluteUri.Contains("org%2Fid", StringComparison.OrdinalIgnoreCase));
                    return Task.FromResult(JsonResponse(
                        HttpStatusCode.OK,
                        """{"five_hour":{"utilization":18},"seven_day":{"utilization":42}}"""));
                }

                return Task.FromResult(JsonResponse(
                    HttpStatusCode.OK,
                    """
                    {
                      "is_enabled":true,
                      "used_credits":250,
                      "monthly_credit_limit":1000,
                      "currency":"USD"
                    }
                    """));
            });
            using (var http = new HttpClient(successHandler))
            {
                var snapshot = await ClaudeWebUsageClient.GetUsageAsync(http, CancellationToken.None);
                Equal("Max 5X", snapshot.Plan);
                Equal("web@example.com", snapshot.AccountName);
                Equal(3, snapshot.Metrics.Count);
                Equal(3, successHandler.CallCount);
            }

            var fallbackHandler = new StubHttpHandler((request, _, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/api/account")
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
                }

                if (path == "/api/organizations")
                {
                    return Task.FromResult(JsonResponse(
                        HttpStatusCode.OK,
                        """[{"uuid":"fallback-org"}]"""));
                }

                if (path.EndsWith("/usage", StringComparison.Ordinal))
                {
                    return Task.FromResult(JsonResponse(
                        HttpStatusCode.OK,
                        """{"five_hour":{"utilization":33}}"""));
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });
            using (var http = new HttpClient(fallbackHandler))
            {
                var snapshot = await ClaudeWebUsageClient.GetUsageAsync(http, CancellationToken.None);
                Equal("Claude", snapshot.Plan);
                Equal(1, snapshot.Metrics.Count);
                Equal(4, fallbackHandler.CallCount);
            }

            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)))))
            {
                var exception = await ThrowsAsync<ClaudeWebUsageException>(
                    () => ClaudeWebUsageClient.GetUsageAsync(http, CancellationToken.None));
                True(exception.Message.Contains("no longer valid", StringComparison.Ordinal));
            }

            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       throw new OperationCanceledException())))
            {
                var exception = await ThrowsAsync<ClaudeWebUsageException>(
                    () => ClaudeWebUsageClient.GetUsageAsync(http, CancellationToken.None));
                True(exception.Message.Contains("timed out", StringComparison.Ordinal));
            }

            Environment.SetEnvironmentVariable("USAGEAI_CLAUDE_SESSION_KEY", null);
            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       throw new InvalidOperationException("HTTP should not be reached."))))
            {
                var exception = await ThrowsAsync<ClaudeWebUsageException>(
                    () => ClaudeWebUsageClient.GetUsageAsync(http, CancellationToken.None));
                True(exception.Message.Contains("not configured", StringComparison.Ordinal));
            }
        }
        finally
        {
            RestoreEnvironment(environment);
        }
    }

    public static async Task TestUpdateCheckerHttpAsync()
    {
        var successHandler = new StubHttpHandler((request, _, _) =>
        {
            Equal(HttpMethod.Get, request.Method);
            True(request.Headers.Contains("X-GitHub-Api-Version"));
            return Task.FromResult(JsonResponse(
                HttpStatusCode.OK,
                """
                {
                  "tag_name":"v99.0.0",
                  "html_url":"https://github.com/VladiKogan/UsageAI/releases/tag/v99.0.0",
                  "assets":[
                    {
                      "name":"UsageAI-99.0.0-Setup.exe",
                      "size":123,
                      "browser_download_url":"https://github.com/VladiKogan/UsageAI/releases/download/v99.0.0/UsageAI-99.0.0-Setup.exe"
                    },
                    {
                      "name":"UsageAI-99.0.0-Setup.exe.sha256",
                      "size":100,
                      "browser_download_url":"https://github.com/VladiKogan/UsageAI/releases/download/v99.0.0/UsageAI-99.0.0-Setup.exe.sha256"
                    },
                    {
                      "name":"UsageAI-99.0.0-Setup.exe.sig",
                      "size":88,
                      "browser_download_url":"https://github.com/VladiKogan/UsageAI/releases/download/v99.0.0/UsageAI-99.0.0-Setup.exe.sig"
                    }
                  ]
                }
                """));
        });
        using (var http = new HttpClient(successHandler))
        {
            var check = await UpdateChecker.CheckForUpdateAsync(http, CancellationToken.None);
            True(check.Succeeded);
            var release = check.Release;
            NotNull(release);
            Equal("v99.0.0", release!.Tag);
            Equal("99.0.0", release.Version);
            Equal("UsageAI-99.0.0-Setup.exe", release.Installer!.Name);
            Equal("UsageAI-99.0.0-Setup.exe.sha256", release.Checksum!.Name);
            Equal("UsageAI-99.0.0-Setup.exe.sig", release.Signature!.Name);
            True(release.CanInstall);
            // Without the release key's signature the app only offers the release page.
            False((release with { Signature = null }).CanInstall);
        }

        using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                   Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"tag_name":"v0.1.0"}""")))))
        {
            var check = await UpdateChecker.CheckForUpdateAsync(http, CancellationToken.None);
            True(check.Succeeded);
            Null(check.Release);
        }

        using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                   Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"other":"value"}""")))))
        {
            var check = await UpdateChecker.CheckForUpdateAsync(http, CancellationToken.None);
            False(check.Succeeded);
            Null(check.Release);
        }

        using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                   Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)))))
        {
            False((await UpdateChecker.CheckForUpdateAsync(http, CancellationToken.None)).Succeeded);
        }

        using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                   Task.FromResult(JsonResponse(HttpStatusCode.OK, "{invalid")))))
        {
            False((await UpdateChecker.CheckForUpdateAsync(http, CancellationToken.None)).Succeeded);
        }

        // Well-formed JSON of the wrong shape must report a failed check, not throw: reading a
        // property off a non-object raises InvalidOperationException, which the caller does not
        // catch and which would surface on the UI thread from the timer and the Settings button.
        foreach (var rootless in new[] { "[]", "\"release\"", "123", "{\"tag_name\":[\"v9.9.9\"]}" })
        {
            using var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                Task.FromResult(JsonResponse(HttpStatusCode.OK, rootless))));
            False((await UpdateChecker.CheckForUpdateAsync(http, CancellationToken.None)).Succeeded);
        }

        // A valid release whose asset entries are not objects still reports the release, with no
        // installer to download, rather than failing the whole check.
        foreach (var assets in new[] { "[1]", "[[]]", "[null]", "[\"UsageAI-9.9.9-Setup.exe\"]" })
        {
            using var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                Task.FromResult(JsonResponse(
                    HttpStatusCode.OK,
                    $"{{\"tag_name\":\"v9.9.9\",\"assets\":{assets}}}"))));
            var assetCheck = await UpdateChecker.CheckForUpdateAsync(http, CancellationToken.None);
            True(assetCheck.Succeeded);
            NotNull(assetCheck.Release);
            Null(assetCheck.Release!.Installer);
        }

        using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                   throw new HttpRequestException("synthetic failure"))))
        {
            False((await UpdateChecker.CheckForUpdateAsync(http, CancellationToken.None)).Succeeded);
        }
        using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                   throw new InvalidDataException("synthetic invalid body"))))
        {
            False((await UpdateChecker.CheckForUpdateAsync(http, CancellationToken.None)).Succeeded);
        }
        using (var cancellation = new CancellationTokenSource())
        using (var http = new HttpClient(new StubHttpHandler((_, _, token) =>
                   Task.FromCanceled<HttpResponseMessage>(token))))
        {
            cancellation.Cancel();
            False((await UpdateChecker.CheckForUpdateAsync(http, cancellation.Token)).Succeeded);
        }

        var malformedAssets = JsonSerializer.Serialize(new
        {
            tag_name = "v99.1.0",
            html_url = "http://github.com/VladiKogan/UsageAI/releases/tag/v99.1.0",
            assets = new object[]
            {
                new { },
                new { name = 1, browser_download_url = "unused", size = 1 },
                new { name = "missing-url" },
                new { name = "bad-url-kind", browser_download_url = 1, size = 1 },
                new { name = "missing-size", browser_download_url = "https://github.com/VladiKogan/UsageAI/releases/download/v99.1.0/x" },
                new { name = "bad-size-kind", browser_download_url = "https://github.com/VladiKogan/UsageAI/releases/download/v99.1.0/x", size = "1" },
                new { name = " ", browser_download_url = "https://github.com/VladiKogan/UsageAI/releases/download/v99.1.0/x", size = 1 },
                new { name = new string('x', 129), browser_download_url = "https://github.com/VladiKogan/UsageAI/releases/download/v99.1.0/x", size = 1 },
                new { name = "zero-size", browser_download_url = "https://github.com/VladiKogan/UsageAI/releases/download/v99.1.0/x", size = 0 },
                new { name = "invalid-uri", browser_download_url = "not a URI", size = 1 },
                new { name = "wrong-host", browser_download_url = "https://example.com/VladiKogan/UsageAI/releases/x", size = 1 },
                new { name = "wrong-path", browser_download_url = "https://github.com/other/repository/releases/x", size = 1 },
                new { name = "notes.txt", browser_download_url = "https://github.com/VladiKogan/UsageAI/releases/download/v99.1.0/notes.txt", size = 1 },
            },
        });
        using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                   Task.FromResult(JsonResponse(HttpStatusCode.OK, malformedAssets)))))
        {
            var check = await UpdateChecker.CheckForUpdateAsync(http, CancellationToken.None);
            True(check.Succeeded);
            NotNull(check.Release);
            Null(check.Release!.Installer);
            Null(check.Release.Checksum);
            Equal("https://github.com/VladiKogan/UsageAI/releases/latest", check.Release.ReleasePageUrl.AbsoluteUri);
        }

        foreach (var invalidTag in new[] { "", new string('v', 33), "not-a-version" })
        {
            using var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                Task.FromResult(JsonResponse(
                    HttpStatusCode.OK,
                    JsonSerializer.Serialize(new { tag_name = invalidTag })))));
            var check = await UpdateChecker.CheckForUpdateAsync(http, CancellationToken.None);
            False(check.Succeeded);
            Null(check.Release);
        }
        using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                   Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"tag_name":42}""")))))
        {
            False((await UpdateChecker.CheckForUpdateAsync(http, CancellationToken.None)).Succeeded);
        }

        foreach (var (json, currentVersion, expected) in new[]
                 {
                     ("{}", "1.0.0", (UpdateRelease?)null),
                     ("""{"tag_name":42}""", "1.0.0", null),
                     ("""{"tag_name":" "}""", "1.0.0", null),
                     (JsonSerializer.Serialize(new { tag_name = new string('v', 33) }), "1.0.0", null),
                     ("""{"tag_name":"v1.0.0"}""", "1.0.0", null),
                 })
        {
            using var document = JsonDocument.Parse(json);
            Equal(
                expected,
                InvokePrivateStatic<UpdateRelease?>(
                    typeof(UpdateChecker),
                    "ParseRelease",
                    document.RootElement,
                    currentVersion));
        }

        using (var document = JsonDocument.Parse(
                   """
                   {"tag_name":"v99-beta.1","assets":{},"html_url":"not a URI"}
                   """))
        {
            var prerelease = InvokePrivateStatic<UpdateRelease?>(
                typeof(UpdateChecker),
                "ParseRelease",
                document.RootElement,
                "1.0.0");
            NotNull(prerelease);
            Equal("99.0", prerelease!.Version);
            Null(prerelease.Installer);
            Null(prerelease.Checksum);
        }
        using (var document = JsonDocument.Parse(
                   """
                   {"tag_name":"v99.2.0","html_url":42}
                   """))
        {
            var numericPage = InvokePrivateStatic<UpdateRelease?>(
                typeof(UpdateChecker),
                "ParseRelease",
                document.RootElement,
                "1.0.0");
            NotNull(numericPage);
            Equal("https://github.com/VladiKogan/UsageAI/releases/latest", numericPage!.ReleasePageUrl.AbsoluteUri);
        }

        True(InvokePrivateStatic<bool>(
            typeof(UpdateChecker),
            "IsExpectedGitHubReleaseUri",
            new Uri("https://github.com/VladiKogan/UsageAI/releases/tag/v99.0.0")));
        False(InvokePrivateStatic<bool>(
            typeof(UpdateChecker),
            "IsExpectedGitHubReleaseUri",
            new Uri("http://github.com/VladiKogan/UsageAI/releases/tag/v99.0.0")));
        False(InvokePrivateStatic<bool>(
            typeof(UpdateChecker),
            "IsExpectedGitHubReleaseUri",
            new Uri("https://example.com/VladiKogan/UsageAI/releases/tag/v99.0.0")));
        False(InvokePrivateStatic<bool>(
            typeof(UpdateChecker),
            "IsExpectedGitHubReleaseUri",
            new Uri("https://github.com/other/repository/releases/tag/v99.0.0")));

        True(UpdateChecker.IsNewer("6-beta.1", "5.9.0"));
        False(UpdateChecker.IsNewer("5+build", "5.0"));
        False(UpdateChecker.IsNewer("invalid", "5.0"));
        False(UpdateChecker.IsNewer("6.0", "invalid"));
        Equal(new Version(7, 0), UpdateChecker.ParseVersion("7"));
        Null(UpdateChecker.ParseVersion("not-a-version"));
        var now = DateTimeOffset.UtcNow;
        True(UpdateChecker.IsCheckDue(null, now));
        False(UpdateChecker.IsCheckDue(now.AddHours(-23), now));
        True(UpdateChecker.IsCheckDue(now.AddHours(-24), now));
    }

    /// <summary>A release whose assets are signed with a key made for the check.</summary>
    private sealed class SignedReleaseFixture : IDisposable
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public SignedReleaseFixture(string version, string contents)
        {
            InstallerName = $"UsageAI-{version}-Setup.exe";
            InstallerBytes = Encoding.UTF8.GetBytes(contents);
            ChecksumBytes = Encoding.ASCII.GetBytes(ChecksumLine(InstallerBytes, InstallerName));
            SignatureBytes = Sign(InstallerBytes, InstallerName);
            var point = _key.ExportParameters(includePrivateParameters: false).Q;
            PublicKey = Convert.ToBase64String(point.X!.Concat(point.Y!).ToArray());
            var download = $"https://github.com/VladiKogan/UsageAI/releases/download/v{version}/{InstallerName}";
            Release = new UpdateRelease(
                $"v{version}",
                version,
                new Uri($"https://github.com/VladiKogan/UsageAI/releases/tag/v{version}"),
                new UpdateAsset(InstallerName, new Uri(download), InstallerBytes.Length),
                new UpdateAsset($"{InstallerName}.sha256", new Uri($"{download}.sha256"), ChecksumBytes.Length),
                new UpdateAsset($"{InstallerName}.sig", new Uri($"{download}.sig"), SignatureBytes.Length));
        }

        public string InstallerName { get; }

        public byte[] InstallerBytes { get; }

        public byte[] ChecksumBytes { get; }

        public byte[] SignatureBytes { get; }

        public string PublicKey { get; }

        public UpdateRelease Release { get; }

        public static string ChecksumLine(byte[] installer, string name) =>
            $"{Convert.ToHexString(SHA256.HashData(installer)).ToLowerInvariant()}  {name}";

        /// <summary>The <c>.sig</c> asset the key would publish for these bytes under this name.</summary>
        public byte[] Sign(byte[] installer, string name) =>
            Encoding.ASCII.GetBytes(Convert.ToBase64String(
                _key.SignData(Encoding.ASCII.GetBytes(ChecksumLine(installer, name)), HashAlgorithmName.SHA256)));

        /// <summary>Answers the checksum, the signature and the installer, in the order they are asked for.</summary>
        public HttpClient Serve(byte[]? checksum = null, byte[]? signature = null, byte[]? installer = null) =>
            new(new StubHttpHandler((_, call, _) => Task.FromResult(BinaryResponse(call switch
            {
                1 => checksum ?? ChecksumBytes,
                2 => signature ?? SignatureBytes,
                _ => installer ?? InstallerBytes,
            }))));

        public void Dispose() => _key.Dispose();
    }

    public static async Task TestUpdateInstallerAsync()
    {
        using var fixture = new SignedReleaseFixture("99.0.0", "synthetic verified installer");
        var handler = new StubHttpHandler((request, call, _) => call switch
        {
            1 => Task.FromResult(RedirectResponse(
                "https://release-assets.githubusercontent.com/usageai/checksum")),
            2 => Task.FromResult(BinaryResponse(fixture.ChecksumBytes)),
            3 => Task.FromResult(RedirectResponse(
                "https://release-assets.githubusercontent.com/usageai/signature")),
            4 => Task.FromResult(BinaryResponse(fixture.SignatureBytes)),
            5 => Task.FromResult(RedirectResponse(
                "https://release-assets.githubusercontent.com/usageai/installer")),
            6 => Task.FromResult(BinaryResponse(fixture.InstallerBytes)),
            _ => throw new InvalidOperationException($"Unexpected update request: {request.RequestUri}"),
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "UsageAI.UpdateTests",
            Guid.NewGuid().ToString("N"));
        try
        {
            using var http = new HttpClient(handler);
            var reports = new List<double>();
            string installerPath;
            using (var verified = await UpdateInstaller.DownloadAndVerifyAsync(
                       fixture.Release,
                       http,
                       directory,
                       CancellationToken.None,
                       new UpdateFlowTests.ImmediateProgress(reports.Add),
                       fixture.PublicKey))
            {
                installerPath = verified.Path;
                True(File.Exists(installerPath));
                // The progress window's bar follows the bytes, ending at the whole installer.
                True(reports.Count > 0 && reports.Zip(reports.Skip(1)).All(pair => pair.First <= pair.Second));
                Equal(1D, reports[^1]);
                Equal(6, handler.CallCount);

                // While the verified installer is held, the checked file cannot be swapped: it can
                // be read (Windows has to start it) but not written, replaced, renamed or deleted.
                using (var reader = new FileStream(installerPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    Equal(fixture.InstallerBytes.Length, (int)reader.Length);
                }

                static void Refused(Action change)
                {
                    try
                    {
                        change();
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        return;
                    }

                    throw new InvalidOperationException("The held installer could be changed.");
                }

                Refused(() => File.WriteAllText(installerPath, "swapped"));
                Refused(() => File.Move(installerPath, installerPath + ".moved"));
                Refused(() => File.Delete(installerPath));
                var replacement = Path.Combine(directory, "replacement.exe");
                File.WriteAllText(replacement, "swapped");
                Refused(() => File.Move(replacement, installerPath, overwrite: true));
                Refused(() => Directory.Move(directory, directory + ".moved"));
                True(File.ReadAllBytes(replacement).Length > 0);
                File.Delete(replacement);
            }

            True(File.ReadAllBytes(installerPath).SequenceEqual(fixture.InstallerBytes));
            File.Delete(installerPath);

            // The shipped key is not the one this fixture signed with, so the same assets are refused.
            using (var shippedKeyHttp = fixture.Serve())
            {
                var unsigned = await ThrowsAsync<UpdateInstallException>(() => UpdateInstaller.DownloadAndVerifyAsync(
                    fixture.Release,
                    shippedKeyHttp,
                    directory,
                    CancellationToken.None));
                Equal("The downloaded installer is not signed by the UsageAI release key.", unsigned.Message);
            }

            // A release edited by someone without the key: another installer with a checksum that
            // matches it, under the original signature.
            var otherBytes = Encoding.UTF8.GetBytes("an installer nobody signed");
            var otherChecksum = Encoding.ASCII.GetBytes(SignedReleaseFixture.ChecksumLine(otherBytes, fixture.InstallerName));
            var editedRelease = fixture.Release with
            {
                Installer = fixture.Release.Installer! with { Size = otherBytes.Length },
                Checksum = fixture.Release.Checksum! with { Size = otherChecksum.Length },
            };
            using (var editedHttp = fixture.Serve(checksum: otherChecksum, installer: otherBytes))
            {
                var edited = await ThrowsAsync<UpdateInstallException>(() => UpdateInstaller.DownloadAndVerifyAsync(
                    editedRelease,
                    editedHttp,
                    directory,
                    CancellationToken.None,
                    releasePublicKey: fixture.PublicKey));
                Equal("The downloaded installer is not signed by the UsageAI release key.", edited.Message);
            }

            // A signed installer republished under a later version's name is refused too: the
            // name is part of what was signed.
            using (var renamed = new SignedReleaseFixture("99.9.0", "synthetic verified installer"))
            using (var renamedHttp = renamed.Serve(signature: fixture.SignatureBytes))
            {
                var replayed = await ThrowsAsync<UpdateInstallException>(() => UpdateInstaller.DownloadAndVerifyAsync(
                    renamed.Release,
                    renamedHttp,
                    directory,
                    CancellationToken.None,
                    releasePublicKey: fixture.PublicKey));
                Equal("The downloaded installer is not signed by the UsageAI release key.", replayed.Message);
            }

            var badChecksum = Encoding.ASCII.GetBytes($"{new string('0', 64)}  {fixture.InstallerName}");
            using var badHttp = fixture.Serve(checksum: badChecksum);
            var mismatch = await ThrowsAsync<UpdateInstallException>(() => UpdateInstaller.DownloadAndVerifyAsync(
                fixture.Release with { Checksum = fixture.Release.Checksum! with { Size = badChecksum.Length } },
                badHttp,
                directory,
                CancellationToken.None,
                releasePublicKey: fixture.PublicKey));
            Equal("The downloaded installer failed its SHA-256 verification.", mismatch.Message);

            // Nothing a refused download left behind can be started later.
            Equal(0, Directory.EnumerateFiles(directory, "UsageAI-*").Count());

            // The key the app ships is a well-formed P-256 point, and garbage is never a signature.
            Equal(64, Convert.FromBase64String(UpdateInstaller.ReleasePublicKey).Length);

            // What scripts\sign-release.ps1 writes is what the app reads: this signature was made
            // by the script with the release key, over a text fixture named as a version older
            // than any release. A replaced key needs a new one made the same way.
            var scriptSigned = Convert.FromHexString("4b26b71537b94fff3765b340bb34c9e3fc81dbda88c6a8a7bd067f57925ed903");
            var scriptSignature = Convert.FromBase64String(
                "o1fVpnfmgZmv4ZWFp04ec8bXvf1gD+BaYvrPpVcOoo1Ebna5IdwPU7CGzi1DG3YW4SHk3cnCdUl3zG8dOXtwYA==");
            True(UpdateInstaller.IsSignedByReleaseKey(
                scriptSigned,
                "UsageAI-0.0.1-Setup.exe",
                scriptSignature,
                UpdateInstaller.ReleasePublicKey));
            False(UpdateInstaller.IsSignedByReleaseKey(
                scriptSigned,
                "UsageAI-9.9.9-Setup.exe",
                scriptSignature,
                UpdateInstaller.ReleasePublicKey));
            var hash = SHA256.HashData(fixture.InstallerBytes);
            var signature = Convert.FromBase64String(Encoding.ASCII.GetString(fixture.SignatureBytes));
            True(UpdateInstaller.IsSignedByReleaseKey(hash, fixture.InstallerName, signature, fixture.PublicKey));
            False(UpdateInstaller.IsSignedByReleaseKey(hash, fixture.InstallerName, signature, UpdateInstaller.ReleasePublicKey));
            False(UpdateInstaller.IsSignedByReleaseKey(hash, fixture.InstallerName, signature.AsSpan(0, 63), fixture.PublicKey));
            False(UpdateInstaller.IsSignedByReleaseKey(hash, fixture.InstallerName, new byte[64], fixture.PublicKey));
            False(UpdateInstaller.IsSignedByReleaseKey(hash, fixture.InstallerName, signature, "not base64"));
            False(UpdateInstaller.IsSignedByReleaseKey(hash, fixture.InstallerName, signature, Convert.ToBase64String(new byte[64])));
            False(UpdateInstaller.IsSignedByReleaseKey(hash, fixture.InstallerName, signature, Convert.ToBase64String(new byte[12])));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    /// <summary>
    /// The key in scripts\install.ps1 is the one the app carries, and the installer the script
    /// accepts without a signature is named by its full SHA-256. Skipped when the check runs
    /// outside a checkout.
    /// </summary>
    public static Task TestInstallScriptCarriesReleaseKeyAsync()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "UsageAI.sln")))
        {
            folder = folder.Parent;
        }

        var script = folder is null ? null : Path.Combine(folder.FullName, "scripts", "install.ps1");
        if (script is null || !File.Exists(script))
        {
            return Task.CompletedTask;
        }

        var text = File.ReadAllText(script);
        True(text.Contains($"$releaseKey = '{UpdateInstaller.ReleasePublicKey}'", StringComparison.Ordinal));
        True(System.Text.RegularExpressions.Regex.IsMatch(text, @"\$unsignedReleases = @\{\s*('UsageAI-[0-9.]+-Setup\.exe' = '[0-9a-f]{64}'\s*)*\}"));
        return Task.CompletedTask;
    }

    public static async Task TestUpdateInstallerFailuresAsync()
    {
        using var fixture = new SignedReleaseFixture("99.0.1", "synthetic installer");
        var release = fixture.Release;
        var directory = Path.Combine(
            Path.GetTempPath(),
            "UsageAI.UpdateFailureTests",
            Guid.NewGuid().ToString("N"));
        try
        {
            using var unusedHttp = new HttpClient(new StubHttpHandler((_, _, _) =>
                throw new InvalidOperationException("No HTTP request was expected.")));
            foreach (var incomplete in new[] { release with { Checksum = null }, release with { Signature = null }, release with { Installer = null } })
            {
                var missing = await ThrowsAsync<UpdateInstallException>(() =>
                    UpdateInstaller.DownloadAndVerifyAsync(
                        incomplete,
                        unusedHttp,
                        directory,
                        CancellationToken.None));
                Equal("This release does not include a verifiable Windows installer.", missing.Message);
            }

            foreach (var missized in new[]
                     {
                         release with { Installer = release.Installer! with { Size = 0 } },
                         release with { Signature = release.Signature! with { Size = UpdateInstaller.MaximumSignatureBytes + 1 } },
                     })
            {
                var invalidSize = await ThrowsAsync<UpdateInstallException>(() =>
                    UpdateInstaller.DownloadAndVerifyAsync(
                        missized,
                        unusedHttp,
                        directory,
                        CancellationToken.None));
                Equal("The published update has an unexpected size.", invalidSize.Message);
            }

            var unsafeHandler = new StubHttpHandler((_, _, _) => Task.FromResult(
                RedirectResponse("https://downloads.example.com/installer")));
            using (var unsafeHttp = new HttpClient(unsafeHandler))
            {
                var unsafeRedirect = await ThrowsAsync<UpdateInstallException>(() =>
                    UpdateInstaller.DownloadAndVerifyAsync(
                        release,
                        unsafeHttp,
                        directory,
                        CancellationToken.None));
                Equal("GitHub returned an unsafe update download address.", unsafeRedirect.Message);
                Equal(1, unsafeHandler.CallCount);
            }

            var wrongNameBytes = Encoding.ASCII.GetBytes(
                $"{Convert.ToHexString(SHA256.HashData(fixture.InstallerBytes)).ToLowerInvariant()}  another.exe");
            var wrongNameRelease = release with
            {
                Checksum = release.Checksum! with { Size = wrongNameBytes.Length },
            };
            var wrongNameHandler = new StubHttpHandler((_, _, _) =>
                Task.FromResult(BinaryResponse(wrongNameBytes)));
            using (var wrongNameHttp = new HttpClient(wrongNameHandler))
            {
                var malformed = await ThrowsAsync<UpdateInstallException>(() =>
                    UpdateInstaller.DownloadAndVerifyAsync(
                        wrongNameRelease,
                        wrongNameHttp,
                        directory,
                        CancellationToken.None));
                Equal("The published checksum is invalid.", malformed.Message);
                Equal(1, wrongNameHandler.CallCount);
            }

            // A signature asset that is not 64 bytes of Base64 stops the update before the
            // installer is fetched.
            foreach (var badSignature in new[]
                     {
                         Encoding.ASCII.GetBytes("not base64 !"),
                         Encoding.ASCII.GetBytes(Convert.ToBase64String(new byte[63])),
                         new byte[] { 0xff, 0xfe, 0x41, 0x41 },
                     })
            {
                var badSignatureHandler = new StubHttpHandler((_, call, _) =>
                    Task.FromResult(BinaryResponse(call == 1 ? fixture.ChecksumBytes : badSignature)));
                using var badSignatureHttp = new HttpClient(badSignatureHandler);
                var invalidSignature = await ThrowsAsync<UpdateInstallException>(() =>
                    UpdateInstaller.DownloadAndVerifyAsync(
                        release with { Signature = release.Signature! with { Size = badSignature.Length } },
                        badSignatureHttp,
                        directory,
                        CancellationToken.None,
                        releasePublicKey: fixture.PublicKey));
                Equal("The published signature is invalid.", invalidSignature.Message);
                Equal(2, badSignatureHandler.CallCount);
            }

            using (var failedHttp = new HttpClient(new StubHttpHandler((_, _, _) =>
                       Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)))))
            {
                var notFound = await ThrowsAsync<UpdateInstallException>(() =>
                    UpdateInstaller.DownloadAndVerifyAsync(
                        release,
                        failedHttp,
                        directory,
                        CancellationToken.None));
                Equal("GitHub did not return the requested update file.", notFound.Message);
            }

            static Process NeverStarted(ProcessStartInfo _) => throw new InvalidOperationException("Nothing may be started.");
            var unverifiedPath = Path.Combine(directory, "not-an-installer.txt");
            Directory.CreateDirectory(directory);
            File.WriteAllText(unverifiedPath, "not executable");
            Throws<UpdateInstallException>(() => UpdateInstaller.Launch(unverifiedPath, NeverStarted));
            Throws<UpdateInstallException>(() => UpdateInstaller.Launch(
                Path.Combine(directory, "missing.exe"),
                NeverStarted));
            using (var gone = new VerifiedInstaller(Path.Combine(directory, "missing.exe")))
            {
                Throws<UpdateInstallException>(() => UpdateInstaller.Launch(gone));
            }

            Equal(0, Directory.EnumerateFiles(directory, "*.partial").Count());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    public static Task TestProviderParserEdgesAsync()
    {
        using (var document = JsonDocument.Parse(
                   """
                   {
                     "rateLimitsByLimitId":{
                       "fallback":{
                         "planType":"business",
                         "primary":{"usedPercent":120,"windowDurationMins":120},
                         "secondary":{"usedPercent":-5,"windowDurationMins":20160},
                         "credits":{"balance":17}
                       }
                     },
                     "rateLimitResetCredits":{"availableCount":1}
                   }
                   """))
        {
            var snapshot = CodexUsageClient.ParseSnapshot(document.RootElement);
            Equal("Business", snapshot.Plan);
            Equal("2-hour", snapshot.Metrics[0].Name);
            Equal(100, snapshot.Metrics[0].UsedPercent);
            Equal("2-week", snapshot.Metrics[1].Name);
            Equal(0, snapshot.Metrics[1].UsedPercent);
            Equal("17", snapshot.Metrics[2].DisplayRemaining);
            Equal("Full reset available", snapshot.Metrics[3].DisplayUsage);
        }

        using (var document = JsonDocument.Parse("""{"rateLimits":{"primary":{"usedPercent":25}}}"""))
        {
            var snapshot = CodexUsageClient.ParseSnapshot(document.RootElement);
            Equal("Session", snapshot.Primary!.Name);
            Equal("Codex", snapshot.Plan);
        }

        using (var document = JsonDocument.Parse("""{}"""))
        {
            Throws<CodexUsageException>(() => CodexUsageClient.ParseSnapshot(document.RootElement));
        }
        Equal(
            "Session",
            InvokePrivateStatic<string>(
                typeof(CodexUsageClient),
                "FormatWindowName",
                null,
                "Session"));
        Equal(
            "Fallback",
            InvokePrivateStatic<string>(
                typeof(CodexUsageClient),
                "FormatWindowName",
                90L,
                "Fallback"));
        Equal(
            "Codex could not read the account rate limits.",
            InvokePrivateStatic<string>(
                typeof(CodexUsageClient),
                "ToFriendlyError",
                (object?)null));
        foreach (var plan in new[] { "prolite", "team", "enterprise", "edu" })
        {
            True(InvokePrivateStatic<string>(
                    typeof(CodexUsageClient),
                    "FormatPlan",
                    plan)
                .Length > 0);
        }

        using (var document = JsonDocument.Parse(
                   """
                   {
                     "fiveHour":{"utilization":1.0,"resetsAt":"not-a-date"},
                     "extraUsage":{"isEnabled":false}
                   }
                   """))
        {
            var snapshot = ClaudeCodeUsageClient.ParseSnapshot(document.RootElement);
            // Utilization is a percentage: 1.0 is 1% used, not a fraction meaning 100%.
            Equal(1, snapshot.Primary!.UsedPercent);
            Equal(1, snapshot.Metrics.Count);
        }

        Equal("Max 20X", ClaudeCodeUsageClient.FormatPlan("max_20x"));
        Equal("Claude Pro", ClaudeCodeUsageClient.FormatPlan("pro"));
        Equal("Claude", ClaudeCodeUsageClient.FormatPlan(null));
        using (var document = JsonDocument.Parse("""{}"""))
        {
            Throws<ClaudeCodeUsageException>(
                () => ClaudeCodeUsageClient.ParseSnapshot(document.RootElement));
        }
        using (var document = JsonDocument.Parse(
                   """
                   {
                     "five_hour":{},
                     "limits":[
                       null,
                       {},
                       {"kind":"other","percent":10},
                       {"kind":"weekly_all","group":"daily","percent":20},
                       {"kind":"weekly_all","group":"weekly"},
                       {"kind":"weekly_all","group":"weekly","percent":35}
                     ]
                   }
                   """))
        {
            var snapshot = ClaudeCodeUsageClient.ParseSnapshot(document.RootElement);
            Equal("Weekly", snapshot.Primary!.Name);
            Equal(35, snapshot.Primary.UsedPercent);
        }
        using (var document = JsonDocument.Parse("""{"is_enabled":true,"used_credits":500}"""))
        {
            NotNull(ClaudeCodeUsageClient.CreateExtraUsageMetric(document.RootElement));
        }
        using (var document = JsonDocument.Parse("""{"is_enabled":true}"""))
        {
            Equal("ENABLED", ClaudeCodeUsageClient.FormatExtraUsageObject(document.RootElement));
        }

        using (var document = JsonDocument.Parse(
                   """
                   {
                     "access_type_sku":"enterprise",
                     "quota_reset_date":"invalid",
                     "quota_snapshots":{
                       "premium_interactions":{
                         "entitlement":200,
                         "quota_remaining":50,
                         "quota_reset_at":999999999999
                       },
                       "chat":{"has_quota":false}
                     }
                   }
                   """))
        {
            var snapshot = GitHubCopilotUsageClient.ParseSnapshot(document.RootElement);
            Equal("Enterprise", snapshot.Plan);
            Equal(75, snapshot.Primary!.UsedPercent);
            Null(snapshot.Primary.ResetsAt);
        }

        using (var document = JsonDocument.Parse("""{"quota_snapshots":{"chat":{"has_quota":false}}}"""))
        {
            Throws<GitHubCopilotUsageException>(
                () => GitHubCopilotUsageClient.ParseSnapshot(document.RootElement));
        }

        using (var document = JsonDocument.Parse(
                   """
                   {
                     "buckets":[
                       {"modelId":"custom_model","remainingFraction":1.5},
                       {"modelId":"custom_model","remainingFraction":0.4},
                       null,
                       {"remainingFraction":0.2}
                     ]
                   }
                   """))
        {
            var snapshot = GeminiUsageClient.ParseQuotaResponse(document.RootElement);
            Equal("Custom Model", snapshot.Primary!.Name);
            Equal(60, snapshot.Primary.UsedPercent);
        }

        using (var document = JsonDocument.Parse("""{"response":{}}"""))
        {
            Equal(0, GeminiUsageClient.ParseQuotaSummaryResponse(document.RootElement).Count);
            Null(GeminiUsageClient.ParseAntigravityUserStatus(document.RootElement));
        }

        using (var document = JsonDocument.Parse("""{}"""))
        {
            Throws<GeminiUsageException>(
                () => GeminiUsageClient.ParseQuotaResponse(document.RootElement));
        }

        using (var document = JsonDocument.Parse("""{"buckets":[]}"""))
        {
            Throws<GeminiUsageException>(() => GeminiUsageClient.ParseQuotaResponse(document.RootElement));
        }

        using (var document = JsonDocument.Parse(
                   """
                   {
                     "groups":[
                       null,
                       {"displayName":"","buckets":[]},
                       {"displayName":"Other Models","buckets":[null,{},{"remainingFraction":0.5,"displayName":"Daily"}]}
                     ]
                   }
                   """))
        {
            var metrics = GeminiUsageClient.ParseQuotaSummaryResponse(document.RootElement);
            Equal(1, metrics.Count);
            Equal("Other Models (Daily)", metrics[0].Name);
        }

        foreach (var json in new[]
                 {
                     """{"response":{"groups":[{"displayName":"Gemini Models","buckets":[{"remainingFraction":0.4,"bucketId":"7d"}]}]}}""",
                     """{"response":{"quotaSummary":{"groups":[{"displayName":"Gemini Models","buckets":[{"remainingFraction":0.4,"bucketId":"5h"}]}]}}}""",
                 })
        {
            using var document = JsonDocument.Parse(json);
            Equal(1, GeminiUsageClient.ParseQuotaSummaryResponse(document.RootElement).Count);
        }
        Equal(
            1,
            GeminiUsageClient.MergeAntigravityQuotaSummaryMetrics(
                new[]
                {
                    new UsageMetric("Existing", UsageMetricKind.Session, 20),
                },
                Array.Empty<UsageMetric>())
            .Count);

        var credentials = new GeminiUsageClient.GeminiCredentials(
            "access",
            "refresh",
            null,
            DateTimeOffset.UtcNow.AddMinutes(2),
            null);
        True(credentials.IsExpired);
        var claudeCredentials = new ClaudeCodeUsageClient.ClaudeCredentials(
            "access",
            DateTimeOffset.UtcNow.AddHours(1),
            Array.Empty<string>(),
            "Claude");
        False(claudeCredentials.IsExpired);

        var forecastNow = DateTimeOffset.Now;
        Null(UsageForecast.Project(
            Array.Empty<UsageSample>(),
            "codex",
            new UsageMetric("Balance", UsageMetricKind.Balance, null),
            forecastNow));
        Null(UsageForecast.Project(
            Array.Empty<UsageSample>(),
            "codex",
            new UsageMetric("Session", UsageMetricKind.Session, 100),
            forecastNow));
        var forecastMetric = new UsageMetric("Session", UsageMetricKind.Session, 50);
        Null(UsageForecast.Project(
            ForecastSamples(forecastNow, 10, 20, 30, TimeSpan.FromMinutes(5)),
            "codex",
            forecastMetric,
            forecastNow));
        Null(UsageForecast.Project(
            ForecastSamples(forecastNow, 30, 25, 20, TimeSpan.FromMinutes(30)),
            "codex",
            forecastMetric,
            forecastNow));
        Null(UsageForecast.Project(
            ForecastSamples(forecastNow, 10, 10, 11, TimeSpan.FromHours(15)),
            "codex",
            forecastMetric,
            forecastNow));
        Null(UsageForecast.Project(
            ForecastSamples(forecastNow, 0, 0, 1, TimeSpan.FromHours(5)),
            "codex",
            new UsageMetric("Session", UsageMetricKind.Session, 0),
            forecastNow));
        return Task.CompletedTask;
    }

    public static Task TestCorruptLocalStateAsync()
    {
        AppPaths.EnsureDirectory();
        File.WriteAllText(AppPaths.SettingsFile, "{not-json");
        var defaults = AppSettings.Load();
        Equal(5, defaults.RefreshIntervalMinutes);

        File.WriteAllText(
            AppPaths.SettingsFile,
            """
            {
              "RefreshIntervalMinutes":-10,
              "WarningPercent":99,
              "CriticalPercent":1,
              "NotifyAtPercent":null,
              "HiddenProviders":[null,"claude","CLAUDE",""],
              "ProviderOrder":["gemini","GEMINI"],
              "TrayProviderId":"   ",
              "DashboardBounds":[1,2,3]
            }
            """);
        var repaired = AppSettings.Load();
        Equal(AppSettings.MinimumRefreshMinutes, repaired.RefreshIntervalMinutes);
        Equal(99, repaired.WarningPercent);
        Equal(100, repaired.CriticalPercent);
        Equal(2, repaired.NotifyAtPercent.Length);
        Equal(1, repaired.HiddenProviders.Length);
        Equal(1, repaired.ProviderOrder.Length);
        Null(repaired.TrayProviderId);
        Null(repaired.DashboardBounds);
        Equal(80, repaired.AlertThreshold(0, 12));
        Equal(12, repaired.AlertThreshold(5, 12));
        Equal(TimeSpan.FromMinutes(3), repaired.EffectiveRefreshInterval(anyWindowVisible: false));
        repaired.SlowRefreshWhenHidden = false;
        Equal(TimeSpan.FromMinutes(1), repaired.EffectiveRefreshInterval(anyWindowVisible: false));

        var now = DateTimeOffset.Now;
        File.WriteAllLines(
            AppPaths.HistoryFile,
            new[]
            {
                string.Empty,
                "{bad",
                """{"t":"2026-01-01T00:00:00Z"}""",
                $$"""{"t":"{{now.AddMinutes(-1):O}}","p":"codex","m":"Session:5-hour","u":150}""",
                $$"""{"t":"{{now.AddMinutes(-2):O}}","p":"codex","m":"Session:5-hour","u":-20}""",
                // A value of the wrong kind is a line to skip, never an exception: the typed readers
                // throw on one, and the history is read while the app starts.
                """{"t":1,"p":"codex","m":"Session:5-hour","u":5}""",
                $$"""{"t":"{{now:O}}","p":2,"m":"Session:5-hour","u":5}""",
                $$"""{"t":"{{now:O}}","p":"codex","m":["Session:5-hour"],"u":5}""",
                $$"""{"t":"{{now:O}}","p":"codex","m":null,"u":5}""",
                $$"""{"t":"{{now:O}}","p":"codex","m":"Session:5-hour","u":"5"}""",
                "[]",
            });
        var history = UsageHistoryStore.Load(TimeSpan.FromHours(1));
        Equal(2, history.Count);
        Equal(0, history[0].UsedPercent);
        Equal(100, history[1].UsedPercent);
        UsageHistoryStore.Append(Array.Empty<UsageSample>());

        var recentLine =
            $$"""{"t":"{{now.AddMinutes(-3):O}}","p":"gemini","m":"Rolling:Quota","u":45}""";
        File.WriteAllText(
            AppPaths.HistoryFile,
            new string(' ', 530_000) + Environment.NewLine + recentLine + Environment.NewLine);
        UsageHistoryStore.Append(new[]
        {
            new UsageSample(now, "gemini", "Rolling:Quota", 46),
        });
        True(new FileInfo(AppPaths.HistoryFile).Length < 530_000);
        Equal(2, UsageHistoryStore.Load(TimeSpan.FromHours(1)).Count);

        File.WriteAllText(AppPaths.HistoryFile, new string('x', 4 * 1024 * 1024 + 1));
        Equal(0, UsageHistoryStore.Load(TimeSpan.FromHours(1)).Count);

        File.WriteAllText(AppPaths.SnapshotCacheFile, "{broken");
        Equal(0, SnapshotCache.Load().Count);
        File.WriteAllText(AppPaths.SnapshotCacheFile, "null");
        Equal(0, SnapshotCache.Load().Count);

        // The file is plain JSON, so a reading can lack anything the types promise. Only whole
        // readings come back; the rest used to fail later, in the code that draws them.
        var fetched = DateTimeOffset.Now.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        File.WriteAllText(
            AppPaths.SnapshotCacheFile,
            $$"""
            [
              null,
              {"Plan":"Pro","Metrics":[],"FetchedAt":"{{fetched}}","ProviderId":null,"ProviderName":"Codex"},
              {"Plan":"Pro","Metrics":[],"FetchedAt":"{{fetched}}","ProviderId":"","ProviderName":"Codex"},
              {"Plan":"Pro","FetchedAt":"{{fetched}}","ProviderId":"claude","ProviderName":"Claude Code"},
              {"Plan":"Pro","Metrics":null,"FetchedAt":"{{fetched}}","ProviderId":"claude","ProviderName":"Claude Code"},
              {"Plan":null,"Metrics":[],"FetchedAt":"{{fetched}}","ProviderId":"claude","ProviderName":"Claude Code"},
              {"Plan":"Pro","Metrics":[],"FetchedAt":"{{fetched}}","ProviderId":"claude","ProviderName":null},
              {"Plan":"Pro","Metrics":[null],"FetchedAt":"{{fetched}}","ProviderId":"claude","ProviderName":"Claude Code"},
              {"Plan":"Pro","Metrics":[{"Name":null,"Kind":"Session","UsedPercent":5}],"FetchedAt":"{{fetched}}","ProviderId":"claude","ProviderName":"Claude Code"},
              {"Plan":"Pro","Metrics":[{"Name":"5-hour","Kind":99,"UsedPercent":5}],"FetchedAt":"{{fetched}}","ProviderId":"claude","ProviderName":"Claude Code"},
              {"Plan":"Pro","Metrics":[{"Name":"5-hour","Kind":"Session","UsedPercent":5}],"FetchedAt":"{{fetched}}","ProviderId":"gemini","ProviderName":"Google Gemini"}
            ]
            """);
        Equal("gemini", string.Join('|', SnapshotCache.Load().Select(snapshot => snapshot.ProviderId)));
        using (var service = new UsageRefreshService(new IUsageClient[] { new GeminiUsageClient() }, new AppSettings { IsEphemeral = true }))
        {
            Equal(5, service.AllStatuses.Single().Snapshot!.Metrics.Single().UsedPercent);
        }
        SnapshotCache.Save(new[]
        {
            Snapshot("old", "Old", 20, DateTimeOffset.Now.AddDays(-3)),
        });
        Equal(0, SnapshotCache.Load().Count);

        File.Delete(AppPaths.SettingsFile);
        Equal(5, AppSettings.Load().RefreshIntervalMinutes);
        UsageHistoryStore.Clear();
        SnapshotCache.Clear();
        Equal(0, SnapshotCache.Load().Count);
        return Task.CompletedTask;
    }

    public static async Task TestSecurityUtilityEdgesAsync()
    {
        True(AppIdentity.Version.Length > 0);
        True(AppIdentity.UserAgent.StartsWith("UsageAI/", StringComparison.Ordinal));
        using (var client = SecureHttp.CreateClient(TimeSpan.FromSeconds(3)))
        {
            Equal(TimeSpan.FromSeconds(3), client.Timeout);
            Equal(SecureHttp.MaxJsonResponseBytes, client.MaxResponseContentBufferSize);
        }

        using (var response = JsonResponse(HttpStatusCode.OK, """{"ok":true}""", "application/problem+json"))
        using (var document = await SecureHttp.ReadJsonDocumentAsync(response, CancellationToken.None))
        {
            True(document.RootElement.GetProperty("ok").GetBoolean());
        }

        using (var response = new HttpResponseMessage(HttpStatusCode.OK)
               {
                   Content = new StringContent("<html>no</html>", Encoding.UTF8, "text/html"),
               })
        {
            await ThrowsAsync<InvalidDataException>(
                () => SecureHttp.ReadJsonDocumentAsync(response, CancellationToken.None));
        }

        using (var response = new HttpResponseMessage(HttpStatusCode.OK)
               {
                   Content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes("""{"value":"too long"}"""))),
               })
        {
            await ThrowsAsync<InvalidDataException>(
                () => SecureHttp.ReadJsonDocumentAsync(response, CancellationToken.None, maxBytes: 5));
        }

        var directory = Path.Combine(AppPaths.DataDirectory, $"security-edges-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var textPath = Path.Combine(directory, "text.txt");
            File.WriteAllText(textPath, "small");
            Equal("small", SecureLocalFile.ReadAllText(textPath, 5));
            File.WriteAllText(textPath, new string('x', 20));
            Throws<InvalidDataException>(() => SecureLocalFile.ReadAllText(textPath, 4));

            var executable = Path.Combine(directory, "coverage-tool.exe");
            File.WriteAllBytes(executable, Array.Empty<byte>());
            var previousPath = Environment.GetEnvironmentVariable("PATH");
            try
            {
                Environment.SetEnvironmentVariable(
                    "PATH",
                    $"relative{Path.PathSeparator}\"{directory}\"");
                Equal(Path.GetFullPath(executable), ProcessSecurity.FindAbsoluteExecutableOnPath("coverage-tool.exe"));
                Null(ProcessSecurity.FindAbsoluteExecutableOnPath("missing.exe"));
            }
            finally
            {
                Environment.SetEnvironmentVariable("PATH", previousPath);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        using (var reader = new StringReader(new string('a', 20)))
        {
            Equal("aaaaa", await ProcessSecurity.DrainTextAsync(reader, 5, CancellationToken.None));
        }

        using (var reader = new StringReader(string.Empty))
        {
            Null(await ProcessSecurity.ReadBoundedLineAsync(reader, 10, CancellationToken.None));
        }

        using (var reader = new StringReader("a\rb\n"))
        {
            Equal("ab", await ProcessSecurity.ReadBoundedLineAsync(reader, 10, CancellationToken.None));
        }

        ProcessSecurity.TryKill(null);
        using (var unstarted = new Process())
        {
            ProcessSecurity.TryKill(unstarted);
        }
        var commandProcessor = Environment.GetEnvironmentVariable("COMSPEC")
            ?? Path.Combine(Environment.SystemDirectory, "cmd.exe");
        using var completed = Process.Start(new ProcessStartInfo
        {
            FileName = commandProcessor,
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "/c", "exit", "0" },
        }) ?? throw new InvalidOperationException("Could not start a completed-process fixture.");
        await completed.WaitForExitAsync();
        ProcessSecurity.TryKill(completed);
    }

    public static Task TestUiRenderingAsync()
    {
        using (var minimumFont = Typography.Text(1F))
        using (var maximumFont = Typography.Mono(100F))
        using (var displayFont = Typography.Display(9F, FontStyle.Italic))
        {
            Equal(5F, minimumFont.Size);
            Equal(48F, maximumFont.Size);
            Equal(9F, displayFont.Size);
        }
        Equal(
            FontStyle.Italic,
            InvokePrivateStatic<FontStyle>(
                typeof(Typography),
                "AvailableStyle",
                "UsageAI definitely missing font",
                FontStyle.Italic));
        using (var installedFonts = new System.Drawing.Text.InstalledFontCollection())
        {
            var regularOnly = installedFonts.Families.FirstOrDefault(family =>
                family.IsStyleAvailable(FontStyle.Regular) &&
                !family.IsStyleAvailable(FontStyle.Bold));
            if (regularOnly is not null)
            {
                Equal(
                    FontStyle.Regular,
                    InvokePrivateStatic<FontStyle>(
                        typeof(Typography),
                        "AvailableStyle",
                        regularOnly.Name,
                        FontStyle.Bold));
            }
        }
        True(!string.IsNullOrWhiteSpace(InvokePrivateStatic<string>(
            typeof(Typography),
            "Resolve",
            (object)new[] { "UsageAI missing one", FontFamily.GenericSansSerif.Name })));
        True(!string.IsNullOrWhiteSpace(InvokePrivateStatic<string>(
            typeof(Typography),
            "Resolve",
            (object)MissingFontStack)));

        var themeChanges = 0;
        EventHandler handler = (_, _) => themeChanges++;
        Theme.Changed += handler;
        try
        {
            Theme.Apply(ThemeMode.Dark, 70, 90);
            True(Theme.IsDark);
            Theme.Apply(ThemeMode.Light, 70, 90);
            False(Theme.IsDark);
            Theme.Reapply(ThemeMode.Dark);
            True(themeChanges >= 3);
            Equal(Color.Red.ToArgb(), Theme.Blend(Color.Red, Color.Blue, 1).ToArgb());
            Equal(Color.Blue.ToArgb(), Theme.Blend(Color.Red, Color.Blue, 0).ToArgb());
            Equal(Theme.Codex, Theme.ForProvider("unknown"));

            using var bitmap = new Bitmap(760, 520);
            using var graphics = Graphics.FromImage(bitmap);
            using (var square = DrawingHelpers.RoundedRectangle(new Rectangle(0, 0, 20, 20), 0))
            {
                True(square.PointCount > 0);
            }

            using (var rounded = DrawingHelpers.RoundedRectangle(new RectangleF(5, 5, 40, 20), 50))
            {
                True(rounded.PointCount > 4);
            }

            DrawingHelpers.FillCard(graphics, new Rectangle(2, 2, 100, 40), Color.White, Color.Black, 8);
            DrawingHelpers.DrawCapacityMeter(graphics, new Rectangle(5, 50, 120, 8), 0, Color.Red, Color.Gray);
            DrawingHelpers.DrawCapacityMeter(graphics, new Rectangle(5, 65, 120, 8), 1, Color.Red, Color.Gray);
            DrawingHelpers.DrawCapacityMeter(graphics, new Rectangle(5, 80, 120, 8), 150, Color.Red, Color.Gray);
            DrawingHelpers.DrawCapacityMeter(graphics, Rectangle.Empty, 50, Color.Red, Color.Gray);
            True(ProviderIconPainter.IsBrandFontAvailable);
            foreach (var provider in IconProviderIds)
            {
                ProviderIconPainter.Draw(graphics, new Rectangle(170, 5, 48, 48), provider);
            }

            var now = DateTimeOffset.Now;
            var snapshot = new UsageSnapshot(
                "Pro",
                new[]
                {
                    new UsageMetric("Session", UsageMetricKind.Session, 92, now.AddHours(2), 300),
                    new UsageMetric("Credits", UsageMetricKind.Balance, null, RemainingText: "$5"),
                    new UsageMetric("Chat", UsageMetricKind.Monthly, 0, IsUnlimited: true),
                },
                now,
                "codex",
                "Codex",
                "person@example.com");
            var history = Enumerable.Range(0, 6)
                .Select(index => new UsageSample(
                    now.AddMinutes(-50 + index * 10),
                    "codex",
                    "Session:Session",
                    30 + index * 10))
                .ToArray();
            var connected = new ProviderStatus(
                "codex",
                "Codex",
                snapshot,
                null,
                false,
                now,
                "codex login",
                new Uri("https://example.com/usage"));
            var stale = connected with { Error = "Temporary provider failure.", LastUpdated = now.AddHours(-2) };
            var disconnected = new ProviderStatus(
                "claude",
                "Claude Code",
                null,
                "Sign in required.",
                false,
                null,
                "claude",
                new Uri("https://example.com/claude"));
            var loading = disconnected with { ProviderId = "gemini", ProviderName = "Google Gemini", IsLoading = true };

            using var compact = new ProviderTile(connected)
            {
                Width = 420,
            };
            DrawControl(compact);

            // The dashboard table carries every state at once: stale with its error, signed out
            // with a Sign in button, and still loading.
            using var ledger = new UsageLedger(
                new[] { stale, disconnected, loading },
                MetricDisplayMode.All,
                QuotaDisplay.Used,
                history)
            {
                Width = 620,
            };
            DrawControl(ledger);
            True(ledger.AccessibleDescription!.Contains("Temporary provider failure.", StringComparison.Ordinal));
            True(ledger.AccessibleDescription.Contains("Sign in required.", StringComparison.Ordinal));
            True(ledger.AccessibleDescription.Contains("Reading Google Gemini usage", StringComparison.Ordinal));

            // Tab walks the table's actions in order and Enter takes the focused one.
            var actions = new List<ProviderCardAction>();
            ledger.ActionInvoked += (_, eventArgs) => actions.Add(eventArgs.Action);
            InvokeProtected(ledger, "OnGotFocus", EventArgs.Empty);
            var copyIndex = ledger.Actions.ToList().FindIndex(action => action.Action == ProviderCardAction.SignIn);
            True(copyIndex > 0);
            for (var step = 0; step < copyIndex; step++)
            {
                InvokeProtected(ledger, "OnKeyDown", new KeyEventArgs(Keys.Tab));
            }

            InvokeProtected(ledger, "OnKeyDown", new KeyEventArgs(Keys.Enter));
            Equal(ProviderCardAction.SignIn, actions.Single());

            var settings = new AppSettings
            {
                DashboardBounds = new[] { -10_000, -10_000, 640, 480 },
                ForecastEnabled = true,
            };
            using var popup = new UsagePopupForm(settings)
            {
                Location = new Point(-10_000, -10_000),
            };
            var refreshRequested = 0;
            var settingsRequested = 0;
            popup.RefreshRequested += (_, _) => refreshRequested++;
            popup.SettingsRequested += (_, _) => settingsRequested++;
            popup.SetStates(
                new[] { connected, stale, disconnected, loading },
                isRefreshing: true,
                lastRefreshed: now,
                history);
            popup.SetMode(DashboardMode.Full);
            popup.Show();
            Application.DoEvents();
            DrawControl(popup);

            // While a refresh runs the header's refresh icon is disabled and says so to a screen
            // reader; it spins instead of swapping in a bitmap.
            var refreshButton = Descendants(popup)
                .OfType<IconButton>()
                .Single(button => button.Text == "Refresh");
            False(refreshButton.Enabled);
            Equal("Refreshing", refreshButton.AccessibleName);
            DrawControl(refreshButton);

            foreach (var button in Descendants(popup).OfType<Button>())
            {
                if (button.Text is "Refresh")
                {
                    InvokeProtected(button, "OnClick", EventArgs.Empty);
                }
                else if (button.Text == "Settings")
                {
                    InvokeProtected(button, "OnClick", EventArgs.Empty);
                }
            }

            if (refreshRequested != 1 || settingsRequested != 1)
            {
                throw new InvalidOperationException(
                    $"Expected one refresh and settings request, got {refreshRequested} and {settingsRequested}.");
            }
            popup.SetMode(DashboardMode.Compact);
            popup.SetStates(Array.Empty<ProviderStatus>(), false, null, Array.Empty<UsageSample>());
            True(refreshButton.Enabled);
            Equal("Refresh", refreshButton.AccessibleName);
            Equal(0F, refreshButton.Rotation);
            Application.DoEvents();
            DrawControl(popup);
            popup.CloseForExit();
        }
        finally
        {
            Theme.Changed -= handler;
            Theme.Apply(ThemeMode.Dark, 72, 90);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// The startup tick reports whether Windows would really launch this copy, not whether a
    /// registry value exists. A vetoed or misdirected entry reads as off and says why, ticking it
    /// repairs it, and saving a dialog nobody touched writes nothing.
    /// </summary>
    public static Task TestSettingsStartupPreferenceAsync()
    {
        // Constructing a WinForms control installs a WindowsFormsSynchronizationContext on this
        // thread, and the harness never pumps a message loop. Leaving it behind would strand the
        // continuation of the next async check on a queue nobody drains, so it is put back.
        var entrySyncContext = SynchronizationContext.Current;
        try
        {
            return RunSettingsStartupPreference();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(entrySyncContext);
        }
    }

    private static Task RunSettingsStartupPreference()
    {
        var providers = new[] { ("codex", "Codex") };
        const string Installed = @"C:\Program Files\UsageAI\UsageAI.exe";
        var written = new List<bool>();
        var state = new StartupState(StartupStatus.NotRegistered, null);

        // Like the real registry, a write changes what is read back.
        SettingsForm Open() => new(
            new AppSettings { IsEphemeral = true },
            providers,
            _ => Task.FromResult(new UpdateCheckResult(true, null)),
            _ => Task.CompletedTask,
            96,
            () => state,
            value =>
            {
                written.Add(value);
                state = value ? new StartupState(StartupStatus.Enabled, Installed) : new StartupState(StartupStatus.NotRegistered, null);
            });

        using (var dialog = Open())
        {
            var box = GetPrivateField<CheckBox>(dialog, "_startWithWindows");
            var hint = GetPrivateField<Label>(dialog, "_startupHint");
            False(box.Checked);
            Equal(Theme.Muted, hint.ForeColor);

            // Opening the window is not a registry write; flipping the switch is, at once.
            Equal(0, written.Count);
            box.Checked = true;
            Equal(1, written.Count);
            True(written[0]);
            True(box.Checked);
            True(hint.Text.Contains("starts in the tray", StringComparison.Ordinal));
        }

        written.Clear();
        state = new StartupState(StartupStatus.Enabled, Installed);
        using (var dialog = Open())
        {
            var box = GetPrivateField<CheckBox>(dialog, "_startWithWindows");
            var hint = GetPrivateField<Label>(dialog, "_startupHint");
            True(box.Checked);
            Equal(Theme.Muted, hint.ForeColor);
            Equal(0, written.Count);

            box.Checked = false;
            Equal(1, written.Count);
            False(written[0]);

            // A switch already showing what Windows will do is not a change to write.
            written.Clear();
            InvokePrivate(dialog, "ApplyStartupPreference");
            Equal(0, written.Count);
        }

        // Both broken states read as off, explain themselves, and are repaired by turning the
        // switch on — the registration already exists, so this is the case a presence check
        // would call satisfied.
        foreach (var broken in new[] { StartupStatus.BlockedByWindows, StartupStatus.PathMismatch })
        {
            written.Clear();
            state = new StartupState(broken, Installed);
            using var dialog = Open();
            var box = GetPrivateField<CheckBox>(dialog, "_startWithWindows");
            var hint = GetPrivateField<Label>(dialog, "_startupHint");
            False(box.Checked);
            Equal(Theme.WarningText, hint.ForeColor);
            True(hint.Text.Contains("Turn this on", StringComparison.Ordinal));

            // A theme change must not repaint the warning as ordinary body text.
            InvokePrivate(dialog, "ApplyThemeColors");
            Equal(Theme.WarningText, hint.ForeColor);

            // Left alone, the entry another copy of UsageAI owns is never deleted.
            Equal(0, written.Count);

            box.Checked = true;
            Equal(1, written.Count);
            True(written[0]);
            Equal(Theme.Muted, hint.ForeColor);
        }

        // A registry the user cannot write is reported beside the switch, which goes back to what
        // Windows will really do, rather than thrown out of the window.
        state = new StartupState(StartupStatus.NotRegistered, null);
        using (var failing = new SettingsForm(
                   new AppSettings { IsEphemeral = true },
                   providers,
                   _ => Task.FromResult(new UpdateCheckResult(true, null)),
                   _ => Task.CompletedTask,
                   96,
                   () => state,
                   _ => throw new UnauthorizedAccessException("denied")))
        {
            var box = GetPrivateField<CheckBox>(failing, "_startWithWindows");
            var hint = GetPrivateField<Label>(failing, "_startupHint");
            box.Checked = true;
            False(box.Checked);
            True(hint.Text.Contains("did not accept", StringComparison.Ordinal));
            Equal(Theme.WarningText, hint.ForeColor);
            InvokePrivate(failing, "ApplyThemeColors");
            Equal(Theme.WarningText, hint.ForeColor);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// The provider list reorders by dragging an entry as well as by the buttons. The gesture is
    /// driven with real mouse messages rather than by invoking the handlers, because the bug it
    /// guards against lives in what the native list box does on button-up: CheckOnClick ticks the
    /// row that is selected by then, which after a drag is the entry that was just moved.
    /// </summary>
    public static Task TestProviderDragReorderAsync()
    {
        var settings = new AppSettings { HiddenProviders = new[] { "copilot" } };
        using var dialog = new SettingsForm(
            settings,
            new[]
            {
                ("codex", "Codex"),
                ("claude", "Claude Code"),
                ("copilot", "GitHub Copilot"),
                ("gemini", "Google Gemini"),
            })
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-10_000, -10_000),
        };
        dialog.Show();
        Application.DoEvents();

        var list = GetPrivateField<CheckedListBox>(dialog, "_providers");
        Equal(4, list.Items.Count);
        var original = ProviderNames(list);
        Equal("Codex", original[0]);
        True(list.GetItemChecked(0));
        False(list.GetItemChecked(2));

        // Press the first row and move onto the third: the entry follows the pointer, so the row
        // the user is looking at is the row that gets dropped.
        DragProvider(dialog, list, 0, 2);
        var reordered = ProviderNames(list);
        Equal("Claude Code", reordered[0]);
        Equal("GitHub Copilot", reordered[1]);
        Equal("Codex", reordered[2]);
        Equal(2, list.SelectedIndex);

        // The whole point of the gesture: the ticks belong to the providers, and a reorder is not
        // a click, so a full press-move-release must leave every one of them exactly as it was.
        True(list.GetItemChecked(2));
        False(list.GetItemChecked(1));
        Equal(3, list.CheckedItems.Count);

        // The drop is saved as it lands; nothing waits for a Save.
        Application.DoEvents();
        Equal("claude,copilot,codex,gemini", string.Join(',', settings.ProviderOrder));
        False(settings.IsProviderVisible("copilot"));

        // The drag is over, so a stray move must not keep dragging.
        MoveOver(dialog, list, 0);
        True(reordered.SequenceEqual(ProviderNames(list)));

        // A press that never passes the drag threshold stays a click, and a click still ticks.
        var settled = ProviderNames(list);
        var ticked = list.GetItemChecked(0);
        ClickProvider(list, 0);
        Equal(-1, GetPrivateFieldValue<int>(dialog, "_dragIndex"));
        True(settled.SequenceEqual(ProviderNames(list)));
        Equal(!ticked, list.GetItemChecked(0));
        ClickProvider(list, 0);
        Equal(ticked, list.GetItemChecked(0));

        // Escape abandons a drag in flight. It has to be claimed by ProcessCmdKey: Escape
        // otherwise closes Settings, and the half-dragged order would be left as it stood.
        Press(list, 0);
        MoveOver(dialog, list, 3);
        Equal("Claude Code", list.Items[3].ToString());
        True(InvokeProcessCmdKey(dialog, Keys.Escape));
        True(settled.SequenceEqual(ProviderNames(list)));
        Equal(-1, GetPrivateFieldValue<int>(dialog, "_dragIndex"));
        Release(list, 0);

        // With no drag running Escape is not ours, and falls through to closing the window.
        False(InvokeProcessCmdKey(dialog, Keys.Escape));

        // A drag that lost the mouse without a button-up must not still be armed: the next press
        // has to start from scratch rather than resume the stale entry.
        SetPrivateField(dialog, "_dragIndex", 1);
        Press(list, 0);
        Equal(-1, GetPrivateFieldValue<int>(dialog, "_dragIndex"));
        Equal(0, GetPrivateFieldValue<int>(dialog, "_dragCandidate"));
        Release(list, 0);

        // Only the left button reorders, so a right-click never grabs a row.
        var centre = ProviderCentre(list, 0);
        InvokePrivate(
            dialog,
            "OnProvidersMouseDown",
            null,
            new MouseEventArgs(MouseButtons.Right, 1, centre.X, centre.Y, 0));
        Equal(-1, GetPrivateFieldValue<int>(dialog, "_dragCandidate"));

        // Neither does pressing the empty strip below the last row.
        InvokePrivate(
            dialog,
            "OnProvidersMouseDown",
            null,
            new MouseEventArgs(MouseButtons.Left, 1, centre.X, list.Height - 2, 0));
        Equal(-1, GetPrivateFieldValue<int>(dialog, "_dragCandidate"));

        // Straying sideways still means the row the cursor is level with. IndexFromPoint rejects
        // anything outside the client rectangle, so without clamping X the entry would jump to
        // the end of the list the moment the pointer left the narrow column.
        var row = ProviderCentre(list, 1);
        Equal(1, InvokePrivate<int>(dialog, "ProviderIndexFromPoint", new Point(-50, row.Y)));
        Equal(1, InvokePrivate<int>(dialog, "ProviderIndexFromPoint", new Point(list.Width + 50, row.Y)));

        // Only a genuine miss above or below the rows falls back to an end.
        Equal(3, InvokePrivate<int>(dialog, "ProviderIndexFromPoint", new Point(4, list.Height * 4)));
        Equal(0, InvokePrivate<int>(dialog, "ProviderIndexFromPoint", new Point(4, -20)));

        // The ends hold: nothing climbs past the top or falls past the bottom, and an entry
        // dropped back where it started is left alone rather than removed and reinserted.
        var ends = ProviderNames(list);
        var last = list.Items.Count - 1;
        InvokePrivate(dialog, "MoveProvider", 0, -1);
        InvokePrivate(dialog, "MoveProvider", last, last + 1);
        InvokePrivate(dialog, "MoveProvider", 1, 1);
        True(ends.SequenceEqual(ProviderNames(list)));

        // With nothing selected there is nothing for the buttons or the shortcut to move.
        list.ClearSelected();
        InvokePrivate(dialog, "MoveSelected", -1);
        True(ends.SequenceEqual(ProviderNames(list)));

        // Alt+Down is the keyboard equal of the drag, and must not fire from anywhere else.
        list.SelectedIndex = 0;
        var head = list.Items[0].ToString();
        dialog.Activate();
        list.Focus();
        Application.DoEvents();
        if (list.Focused)
        {
            True(InvokeProcessCmdKey(dialog, Keys.Alt | Keys.Down));
            Equal(head, list.Items[1].ToString());
            Equal(1, list.SelectedIndex);
            True(InvokeProcessCmdKey(dialog, Keys.Alt | Keys.Up));
            Equal(head, list.Items[0].ToString());
        }

        False(InvokeProcessCmdKey(dialog, Keys.Alt | Keys.Right));

        // Whatever the list shows is what is saved, ticks included, as each change is made.
        var saved = list.Items.Cast<object>()
            .Select(item => GetProperty<string>(item, "Id"))
            .ToArray();
        True(saved.SequenceEqual(settings.ProviderOrder));
        False(settings.IsProviderVisible("copilot"));
        True(settings.IsProviderVisible("codex"));

        // A card order made by dragging in the popup is replaced only after asking. Kept, the drop
        // goes back where it came from; replaced, the dragged order is cleared once, so the next
        // reorder does not ask again.
        var asked = 0;
        var answer = false;
        dialog.Confirm = prompt =>
        {
            asked++;
            True(prompt.Title.Contains("card order", StringComparison.Ordinal));
            return answer;
        };
        settings.UnitOrder = new[] { "codex", "claude" };
        var before = ProviderNames(list);
        DragProvider(dialog, list, 0, 3);
        Application.DoEvents();
        Equal(1, asked);
        True(before.SequenceEqual(ProviderNames(list)));
        True(saved.SequenceEqual(settings.ProviderOrder));
        Equal(2, settings.UnitOrder.Length);

        list.SelectedIndex = 0;
        InvokePrivate(dialog, "MoveSelected", 1);
        Equal(2, asked);
        True(before.SequenceEqual(ProviderNames(list)));

        answer = true;
        DragProvider(dialog, list, 0, 3);
        Application.DoEvents();
        Equal(3, asked);
        Equal(before[0], list.Items[3].ToString());
        Equal(0, settings.UnitOrder.Length);
        list.SelectedIndex = 0;
        InvokePrivate(dialog, "MoveSelected", 1);
        Equal(3, asked);

        dialog.Hide();
        return Task.CompletedTask;
    }

    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int MkLButton = 0x0001;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageW(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    private static string?[] ProviderNames(CheckedListBox list) =>
        list.Items.Cast<object>().Select(item => item.ToString()).ToArray();

    private static Point ProviderCentre(CheckedListBox list, int index)
    {
        var bounds = list.GetItemRectangle(index);
        return new Point(bounds.Left + (bounds.Width / 2), bounds.Top + (bounds.Height / 2));
    }

    /// <summary>
    /// Posts a real mouse message to the list so the native control does its own work - taking
    /// capture, moving the selection, and ticking on button-up - alongside the form's handlers.
    /// </summary>
    private static void SendMouse(CheckedListBox list, int message, int buttons, Point point)
    {
        var lParam = (IntPtr)((point.Y << 16) | (point.X & 0xFFFF));
        SendMessageW(list.Handle, message, (IntPtr)buttons, lParam);
        Application.DoEvents();
    }

    private static void Press(CheckedListBox list, int index) =>
        SendMouse(list, WmLButtonDown, MkLButton, ProviderCentre(list, index));

    /// <summary>
    /// The move is the one step that cannot be a real message: WinForms builds the MouseMove
    /// arguments from the physical mouse via <see cref="Control.MouseButtons"/> rather than from
    /// the message's own wParam, so a synthetic WM_MOUSEMOVE always reports no button held. The
    /// press and the release stay real, which is what matters - the tick this guards against is
    /// applied by the native list on button-up.
    /// </summary>
    private static void MoveOver(SettingsForm dialog, CheckedListBox list, int index)
    {
        var centre = ProviderCentre(list, index);
        InvokePrivate(
            dialog,
            "OnProvidersMouseMove",
            null,
            new MouseEventArgs(MouseButtons.Left, 0, centre.X, centre.Y, 0));
    }

    private static void Release(CheckedListBox list, int index) =>
        SendMouse(list, WmLButtonUp, 0, ProviderCentre(list, index));

    private static void DragProvider(SettingsForm dialog, CheckedListBox list, int from, int to)
    {
        Press(list, from);
        MoveOver(dialog, list, to);
        Release(list, to);
    }

    /// <summary>A press and release on one row, with no move in between.</summary>
    private static void ClickProvider(CheckedListBox list, int index)
    {
        Press(list, index);
        Release(list, index);
    }

    private static bool InvokeProcessCmdKey(SettingsForm dialog, Keys keyData)
    {
        var method = typeof(SettingsForm).GetMethod(
            "ProcessCmdKey",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing ProcessCmdKey.");
        var arguments = new object?[] { default(Message), keyData };
        return (bool)method.Invoke(dialog, arguments)!;
    }

    /// <summary>
    /// The full dashboard always paints a fixed 2x2 grid sized to its client area, so a
    /// scrollbar can never reveal anything. It used to appear anyway: the freshly built cards
    /// are laid out at their natural height before the grid compacts them, and that transient
    /// overflow latched a scrollbar which then stole width from every card.
    /// </summary>
    public static Task TestDashboardScrollsOnlyWhenTallerAsync()
    {
        var now = DateTimeOffset.Now;
        var providers = new[]
        {
            ("codex", "Codex"),
            ("claude", "Claude Code"),
            ("copilot", "GitHub Copilot"),
            ("gemini", "Google Gemini"),
        };
        var states = providers
            .Select((provider, index) => new ProviderStatus(
                provider.Item1,
                provider.Item2,
                Snapshot(provider.Item1, provider.Item2, 20 + index * 10, now),
                null,
                false,
                now))
            .ToArray();

        using var popup = new UsagePopupForm(new AppSettings(), 96)
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-10_000, -10_000),
        };
        popup.SetStates(states, false, now, Array.Empty<UsageSample>());
        popup.SetMode(DashboardMode.Full);
        popup.Show();
        Application.DoEvents();

        var content = GetPrivateField<FlowLayoutPanel>(popup, "_content");
        var frame = GetPrivateField<SlimScrollHost>(popup, "_contentFrame");

        // The table spans the window at every size, never with a horizontal scrollbar. Its frame
        // runs to the window's edge so the slim scrollbar can sit there; the table keeps the
        // window's 16 px inset, which the thumb's gutter fits inside.
        // It scrolls exactly when it is taller than the window, and stays fully reachable then.
        foreach (var size in new[] { new Size(1_020, 820), new Size(760, 620), new Size(600, 300) })
        {
            popup.ClientSize = size;
            popup.PerformLayout();
            Application.DoEvents();

            var ledger = content.Controls.OfType<UsageLedger>().Single();
            Equal(ledger.NaturalHeight, ledger.Height);
            False(content.HorizontalScroll.Visible);
            Equal(ledger.NaturalHeight > content.Height, content.AutoScroll);
            True(ledger.Right <= content.ClientSize.Width);
            Equal(frame.Width - 16, ledger.Right);
            True(frame.ScrollInset <= 16);
            True(content.DisplayRectangle.Height >= ledger.Height);
        }

        // The popup sizes itself to its tiles and scrolls only when the screen cannot hold them;
        // an automatic scrollbar used to latch on before the window grew and wrap every row.
        popup.SetMode(DashboardMode.Compact);
        Application.DoEvents();
        popup.ApplyPreferredSize(new Rectangle(0, 0, 1_920, 1_080));
        False(content.AutoScroll);
        var tiles = content.Controls.OfType<ProviderTile>().ToArray();
        Equal(4, tiles.Length);
        Equal(tiles[0].Top, tiles[1].Top);
        True(tiles[2].Top > tiles[0].Bottom);

        popup.ApplyPreferredSize(new Rectangle(0, 0, 1_920, 300));
        Application.DoEvents();
        True(content.AutoScroll);
        Equal(tiles[0].Top, tiles[1].Top);
        True(tiles[1].Right <= content.ClientSize.Width);

        popup.CloseForExit();

        // First open builds the table before the form has a handle, then shows it in restored
        // bounds that are too short for it: it must keep its natural height and scroll, not be
        // squeezed into the window or laid out where nothing can reach it.
        using (var firstOpen = new UsagePopupForm(new AppSettings(), 96)
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-10_000, -10_000),
        })
        {
            firstOpen.SetStates(states, false, now, Array.Empty<UsageSample>());
            firstOpen.SetMode(DashboardMode.Full);
            False(firstOpen.IsHandleCreated);
            var pending = GetPrivateField<FlowLayoutPanel>(firstOpen, "_content");
            False(pending.Controls.OfType<UsageLedger>().Single().IsHandleCreated);

            // Bounds saved from a session that had more room than this one does.
            SetPrivateField(firstOpen, "_dashboardBounds", new Rectangle(0, 0, 700, 340));
            InvokePrivate(firstOpen, "ShowDashboard", new Rectangle(0, 0, 1_024, 768), false);
            Application.DoEvents();

            var opened = pending.Controls.OfType<UsageLedger>().Single();
            True(opened.IsHandleCreated);
            Equal(opened.NaturalHeight, opened.Height);
            True(pending.AutoScroll);
            True(pending.DisplayRectangle.Height >= opened.Height);
            False(pending.HorizontalScroll.Visible);
            firstOpen.CloseForExit();
        }

        // However many providers there are, each gets its group in the one table.
        foreach (var count in new[] { 5, 6 })
        {
            var extra = Enumerable.Range(0, count)
                .Select(index => new ProviderStatus(
                    $"p{index}",
                    $"Provider {index}",
                    Snapshot($"p{index}", $"Provider {index}", 20 + index, now),
                    null,
                    false,
                    now))
                .ToArray();

            using var wide = new UsagePopupForm(new AppSettings(), 96)
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-10_000, -10_000),
            };
            wide.SetStates(extra, false, now, Array.Empty<UsageSample>());
            wide.SetMode(DashboardMode.Full);
            wide.Show();
            wide.ClientSize = new Size(900, 700);
            wide.PerformLayout();
            Application.DoEvents();

            var table = GetPrivateField<FlowLayoutPanel>(wide, "_content").Controls.OfType<UsageLedger>().Single();
            Equal(count, table.Rows.Count(row => row.Kind == UsageLedger.RowKind.Provider));
            True(table.Right <= GetPrivateField<FlowLayoutPanel>(wide, "_content").ClientSize.Width);
            wide.CloseForExit();
        }

        return Task.CompletedTask;
    }

    public static Task TestDashboardTableWidthAsync()
    {
        var now = DateTimeOffset.Now;
        var providers = new[]
        {
            ("codex", "Codex"),
            ("claude", "Claude Code"),
            ("copilot", "GitHub Copilot"),
            ("gemini", "Google Gemini"),
        };
        var states = providers
            .Select((provider, index) => new ProviderStatus(
                provider.Item1,
                provider.Item2,
                Snapshot(provider.Item1, provider.Item2, 20 + index * 10, now),
                null,
                false,
                now))
            .ToArray();

        using var popup = new UsagePopupForm(new AppSettings(), 96)
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-10_000, -10_000),
        };
        popup.SetStates(states, false, now, Array.Empty<UsageSample>());
        popup.SetMode(DashboardMode.Full);
        popup.Show();
        Application.DoEvents();

        // The table follows the window's width, and a narrow window drops the forecast column
        // rather than squeezing every cell.
        var content = GetPrivateField<FlowLayoutPanel>(popup, "_content");
        var widths = new List<int>();
        foreach (var (size, forecast) in new[] { (new Size(760, 620), true), (new Size(1_020, 820), true), (new Size(560, 620), false) })
        {
            popup.ClientSize = size;
            popup.PerformLayout();
            Application.DoEvents();
            var ledger = content.Controls.OfType<UsageLedger>().Single();
            widths.Add(ledger.Width);
            Equal(forecast, ledger.ShowsForecastColumn);
            DrawControl(ledger);
        }

        True(widths[1] > widths[0] && widths[0] > widths[2]);
        DrawControl(popup);
        popup.CloseForExit();

        return Task.CompletedTask;
    }

    public static async Task TestApplicationContextAsync()
    {
        var previousSynchronizationContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new InlineSynchronizationContext());
        try
        {
        UsageHistoryStore.Clear();
        SnapshotCache.Clear();
        var client = new QueueUsageClient("context", "Context Provider");
        client.Enqueue(Snapshot("context", "Context Provider", 55, DateTimeOffset.Now));
        client.Enqueue(new InvalidOperationException("Synthetic internal detail must not leak."));
        client.Enqueue(Snapshot("context", "Context Provider", 58, DateTimeOffset.Now));
        client.Enqueue(Snapshot("context", "Context Provider", 61, DateTimeOffset.Now));
        client.Enqueue(Snapshot("context", "Context Provider", 64, DateTimeOffset.Now));
        client.Enqueue(Snapshot("context", "Context Provider", 67, DateTimeOffset.Now));
        var settings = new AppSettings
        {
            GlobalHotkeyEnabled = false,
            HistoryEnabled = false,
            NotificationsEnabled = false,
            SlowRefreshWhenHidden = false,
        };

        using var context = new UsageApplicationContext(new[] { client }, settings, showTrayIcon: false);
        var popup = GetPrivateField<UsagePopupForm>(context, "_popup");
        popup.Location = new Point(-10_000, -10_000);

        await InvokePrivateTaskAsync(context, "RefreshAsync", true);
        Application.DoEvents();
        Equal(1, client.CallCount);
        var service = GetPrivateField<UsageRefreshService>(context, "_service");
        Equal(55, service.Statuses[0].Snapshot!.Primary!.UsedPercent);
        InvokePrivate(context, "UpdateTray");
        var tray = GetPrivateField<NotifyIcon>(context, "_trayIcon");
        True(tray.Text.Contains("55% used", StringComparison.Ordinal));

        // One provider draws the same tank as All connected: its centre holds water, where the
        // old ring gauge left a hole.
        using (var trayBitmap = tray.Icon!.ToBitmap())
        {
            var centre = trayBitmap.GetPixel(trayBitmap.Width / 2, trayBitmap.Height / 2);
            True(centre.A == 255);
            Equal(Theme.DarkSignal.ToArgb(), centre.ToArgb());
        }

        await InvokePrivateTaskAsync(context, "RefreshAsync", true);
        Application.DoEvents();
        Equal(2, client.CallCount);
        True(service.Statuses[0].IsStale);
        Equal("Context Provider usage is temporarily unavailable.", service.Statuses[0].Error);

        settings.SetProviderVisible("context", false);
        service.ApplySettings();
        InvokePrivate(context, "PushStateToPopup");
        InvokePrivate(context, "UpdateTray");
        True(tray.Text.Contains("no connected providers", StringComparison.Ordinal));

        settings.SetProviderVisible("context", true);
        service.ApplySettings();
        InvokePrivate(context, "RefreshOnFirstIdle", context, EventArgs.Empty);
        await WaitForConditionAsync(() => client.CallCount >= 3);
        Equal(58, service.Statuses[0].Snapshot!.Primary!.UsedPercent);

        popup.Hide();
        InvokePrivate(context, "ToggleCompactPopup");
        Application.DoEvents();
        True(popup.Visible);
        Equal(DashboardMode.Compact, popup.Mode);
        InvokePrivate(context, "ToggleCompactPopup");
        False(popup.Visible);

        InvokePrivate(
            context,
            "TrayIconOnMouseUp",
            null,
            new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
        Application.DoEvents();
        True(popup.Visible);
        popup.Hide();
        InvokePrivate(context, "OpenDashboard");
        Application.DoEvents();
        True(popup.Visible);
        Equal(DashboardMode.Full, popup.Mode);
        popup.Hide();

        settings.NotificationsEnabled = true;
        InvokePrivate(
            context,
            "OnAlertsRaised",
            context,
            new UsageAlertEventArgs(new[]
            {
                new UsageAlert(
                    "context",
                    new string('T', 80),
                    new string('M', 280),
                    AlertLevel.Critical),
                new UsageAlert("context", "Secondary", "Another threshold.", AlertLevel.Warning),
            }));
        Application.DoEvents();

        InvokePrivate(
            context,
            "OnPowerModeChanged",
            context,
            new Microsoft.Win32.PowerModeChangedEventArgs(Microsoft.Win32.PowerModes.Resume));
        await WaitForConditionAsync(() => client.CallCount >= 4);
        Equal(61, service.Statuses[0].Snapshot!.Primary!.UsedPercent);

        // While the session is locked a due poll waits; unlocking refreshes at once.
        InvokePrivate(
            context,
            "OnSessionSwitch",
            context,
            new Microsoft.Win32.SessionSwitchEventArgs(
                Microsoft.Win32.SessionSwitchReason.SessionLock));
        await WaitForConditionAsync(() => context.IsSessionLocked);
        var callsBeforeLockedTick = client.CallCount;
        SetPrivateField(service, "_nextRegularRefresh", DateTimeOffset.MinValue);
        await InvokePrivateTaskAsync(context, "RefreshIfDueAsync");
        Equal(callsBeforeLockedTick, client.CallCount);

        InvokePrivate(
            context,
            "OnSessionSwitch",
            context,
            new Microsoft.Win32.SessionSwitchEventArgs(
                Microsoft.Win32.SessionSwitchReason.SessionUnlock));
        await WaitForConditionAsync(() => !context.IsSessionLocked);
        await WaitForConditionAsync(() => client.CallCount >= 5);
        Equal(64, service.Statuses[0].Snapshot!.Primary!.UsedPercent);
        SetPrivateField(service, "_nextRegularRefresh", DateTimeOffset.MinValue);
        await InvokePrivateTaskAsync(context, "RefreshIfDueAsync");
        Equal(6, client.CallCount);
        Equal(67, service.Statuses[0].Snapshot!.Primary!.UsedPercent);

        settings.Theme = ThemeMode.System;
        InvokePrivate(
            context,
            "OnUserPreferenceChanged",
            context,
            new Microsoft.Win32.UserPreferenceChangedEventArgs(
                Microsoft.Win32.UserPreferenceCategory.Color));
        Application.DoEvents();

        settings.GlobalHotkeyEnabled = true;
        InvokePrivate(context, "ApplyHotkeySetting");
        settings.GlobalHotkeyEnabled = false;
        InvokePrivate(context, "ApplyHotkeySetting");

        var colorTableType = typeof(MenuRenderer).GetNestedType(
            "MenuColorTable",
            BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("MenuColorTable was not found.");
        var colorTable = Activator.CreateInstance(colorTableType)
            ?? throw new InvalidOperationException("MenuColorTable could not be created.");
        foreach (var property in colorTableType.GetProperties(
                     BindingFlags.Instance | BindingFlags.Public))
        {
            if (property.DeclaringType == colorTableType)
            {
                NotNull(property.GetValue(colorTable));
            }
        }

        // Exercise guarded event paths without changing machine settings.
        InvokePrivate(
            context,
            "TrayIconOnMouseUp",
            null,
            new MouseEventArgs(MouseButtons.Right, 1, 0, 0, 0));
        InvokePrivate(
            context,
            "OnPowerModeChanged",
            context,
            new Microsoft.Win32.PowerModeChangedEventArgs(Microsoft.Win32.PowerModes.StatusChange));
        InvokePrivate(
            context,
            "OnSessionSwitch",
            context,
            new Microsoft.Win32.SessionSwitchEventArgs(Microsoft.Win32.SessionSwitchReason.SessionLock));
        InvokePrivate(
            context,
            "OnUserPreferenceChanged",
            context,
            new Microsoft.Win32.UserPreferenceChangedEventArgs(
                Microsoft.Win32.UserPreferenceCategory.Keyboard));
        InvokePrivate(
            context,
            "OnAlertsRaised",
            context,
            new UsageAlertEventArgs(Array.Empty<UsageAlert>()));

        var ranOnUi = false;
        InvokePrivate(context, "RunOnUi", (Action)(() => ranOnUi = true));
        Application.DoEvents();
        True(ranOnUi);

        var postedToUi = false;
        await Task.Run(() =>
            InvokePrivate(context, "RunOnUi", (Action)(() => postedToUi = true)));
        await WaitForConditionAsync(() => postedToUi);

        SetPrivateField(context, "_isExiting", true);
        await InvokePrivateTaskAsync(context, "RefreshAsync", true);
        await InvokePrivateTaskAsync(context, "RefreshIfDueAsync");
        InvokePrivate(context, "ToggleCompactPopup");
        InvokePrivate(context, "OpenDashboard");
        InvokePrivate(context, "OnServiceUpdated", context, EventArgs.Empty);
        Equal(6, client.CallCount);
        SnapshotCache.Clear();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousSynchronizationContext);
        }
    }

    public static async Task TestPreviewAndEntryPointsAsync()
    {
        var directory = Path.Combine(AppPaths.DataDirectory, $"entry-points-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var compactPath = Path.Combine(directory, "compact.png");
            var compact96Path = Path.Combine(directory, "compact-96.png");
            var fullPath = Path.Combine(directory, "full.png");
            // Rendering creates forms, which install WinForms' synchronization context; Render
            // must hand the thread back without it, or the awaits below deadlock.
            var callerContext = SynchronizationContext.Current;
            PreviewRenderer.Render(new[] { "--render-preview", compactPath });
            PreviewRenderer.Render(new[] { "--render-preview", compact96Path, "--dpi", "96" });
            PreviewRenderer.Render(new[] { "--render-preview", fullPath, "--full" });
            True(ReferenceEquals(callerContext, SynchronizationContext.Current));
            True(new FileInfo(compactPath).Length > 1_000);
            True(new FileInfo(compact96Path).Length > 1_000);
            True(new FileInfo(fullPath).Length > 1_000);
            using (var compact = Image.FromFile(compactPath))
            using (var compact96 = Image.FromFile(compact96Path))
            {
                Equal(compact96.Width * 2, compact.Width);
                Equal(compact96.Height * 2, compact.Height);
            }

            // Windows caps a window at about the screen's height, which cut a high-DPI popup short
            // on a small screen; the render extends the content and draws every tile whole.
            using (var capped = new UsagePopupForm(new AppSettings(), 96))
            {
                capped.ShowNearTray(DashboardMode.Compact);
                capped.SetStates(PreviewRenderer.SampleData(DateTimeOffset.Now).States, false, DateTimeOffset.Now, Array.Empty<UsageSample>());
                capped.ApplyPreferredSize(new Rectangle(0, 0, 4000, 4000));
                var whole = capped.ClientSize;
                capped.ClientSize = new Size(whole.Width, whole.Height - 120);
                capped.Location = new Point(-30_000, -30_000);
                Application.DoEvents();
                using var window = new Bitmap(capped.ClientSize.Width, capped.ClientSize.Height);
                capped.DrawToBitmap(window, capped.ClientRectangle);
                using var composed = InvokePrivateStatic<Bitmap>(typeof(PreviewRenderer), "ComposeAllTiles", capped, window);
                Equal(whole, composed.Size);
                capped.Hide();
            }

            var applicationAssembly = typeof(ProviderStatus).Assembly.Location;
            var applicationExecutable = Path.ChangeExtension(applicationAssembly, ".exe");
            True(File.Exists(applicationExecutable));

            var help = await RunProcessAsync(applicationExecutable, "--help");
            Equal(0, help.ExitCode);
            True(help.StandardOutput.Contains("UsageAI", StringComparison.Ordinal));

            var version = await RunProcessAsync(applicationExecutable, "--version");
            Equal(0, version.ExitCode);
            True(version.StandardOutput.Trim().Length > 0);

            var diagnostic = await RunProcessAsync(
                applicationExecutable,
                "--diagnose",
                "unknown-provider");
            Equal(1, diagnostic.ExitCode);
            True(diagnostic.StandardError.Contains("Unknown usage provider", StringComparison.Ordinal));

            var processPreviewPath = Path.Combine(directory, "process-preview.png");
            var preview = await RunProcessAsync(
                applicationExecutable,
                "--render-preview",
                processPreviewPath,
                "--full");
            Equal(0, preview.ExitCode);
            True(new FileInfo(processPreviewPath).Length > 1_000);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    public static async Task TestClaudeApiKeyLoginIsExplainedAsync()
    {
        var environment = SaveEnvironment(
            "USAGEAI_CLAUDE_OAUTH_TOKEN",
            "USAGEAI_CLAUDE_SESSION_KEY",
            "CLAUDE_AI_SESSION_KEY",
            "CLAUDE_WEB_SESSION_KEY",
            "CLAUDE_CONFIG_DIR");
        var profile = Environment.GetEnvironmentVariable("USERPROFILE")!;
        var directory = Path.Combine(profile, ".claude");
        Directory.CreateDirectory(directory);
        var credentialPath = Path.Combine(directory, ".credentials.json");
        var profilePath = Path.Combine(profile, ".claude.json");
        var savedCredentials = File.Exists(credentialPath) ? File.ReadAllText(credentialPath) : null;
        var savedProfile = File.Exists(profilePath) ? File.ReadAllText(profilePath) : null;
        var account = Path.Combine(AppPaths.DataDirectory, $".claude-console-{Guid.NewGuid():N}");
        const string apiKey = "sk-ant-api-test-secret";
        try
        {
            foreach (var name in environment.Keys)
            {
                Environment.SetEnvironmentVariable(name, null);
            }

            ClaudeCodeUsageClient Client(HttpClient http, string? folder = null) =>
                new(http, () => Array.Empty<string>(), _ => throw new InvalidOperationException("No CLI recovery for a missing login."), folder, () => null);
            using var unreachable = new HttpClient(new StubHttpHandler((_, _, _) =>
                throw new InvalidOperationException("HTTP should not be reached.")));

            // Signing in with Console billing leaves the credential file without the subscription
            // login (only MCP tokens) and puts an API key in the profile: say so, never the key.
            File.WriteAllText(credentialPath, """{"mcpOAuth":{}}""");
            File.WriteAllText(profilePath, $$$"""{"primaryApiKey":"{{{apiKey}}}","oauthAccount":{"emailAddress":"me@example.com"}}""");
            var exception = await ThrowsAsync<ClaudeCodeUsageException>(() => Client(unreachable).GetUsageAsync());
            Equal(ClaudeCodeUsageClient.ApiKeyLoginMessage(null), exception.Message);
            False(exception.Message.Contains(apiKey, StringComparison.Ordinal));
            True(AccountDiscovery.HasClaudeApiKeyLogin(directory));

            File.Delete(credentialPath);
            exception = await ThrowsAsync<ClaudeCodeUsageException>(() => Client(unreachable).GetUsageAsync());
            Equal(ClaudeCodeUsageClient.ApiKeyLoginMessage(null), exception.Message);

            // No key, a blank key or an unreadable profile keep the ordinary messages.
            foreach (var other in new[] { """{"oauthAccount":{}}""", """{"primaryApiKey":"  "}""", """{"primaryApiKey":7}""", "{invalid", "[]" })
            {
                File.WriteAllText(profilePath, other);
                False(AccountDiscovery.HasClaudeApiKeyLogin(directory));
                exception = await ThrowsAsync<ClaudeCodeUsageException>(() => Client(unreachable).GetUsageAsync());
                True(exception.Message.Contains("not signed in", StringComparison.OrdinalIgnoreCase));
            }

            File.Delete(profilePath);
            False(AccountDiscovery.HasClaudeApiKeyLogin(directory));

            // A subscription login that is still there wins even beside a stored API key.
            File.WriteAllText(profilePath, $$"""{"primaryApiKey":"{{apiKey}}"}""");
            File.WriteAllText(
                credentialPath,
                $$$"""{"claudeAiOauth":{"accessToken":"file-access","expiresAt":{{{DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds()}}},"scopes":["user:profile"],"subscriptionType":"pro"}}""");
            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"five_hour":{"utilization":12}}""")))))
            {
                Equal(12, (await Client(http).GetUsageAsync()).Primary!.UsedPercent);
            }

            // An extra account reads the profile inside its own folder and names the folder.
            Directory.CreateDirectory(account);
            File.WriteAllText(Path.Combine(account, ".claude.json"), $$"""{"primaryApiKey":"{{apiKey}}"}""");
            exception = await ThrowsAsync<ClaudeCodeUsageException>(() => Client(unreachable, account).GetUsageAsync());
            Equal(ClaudeCodeUsageClient.ApiKeyLoginMessage(account), exception.Message);
            True(exception.Message.Contains("Settings → Accounts", StringComparison.Ordinal));

            // A folder that is gone keeps its own message.
            Directory.Delete(account, recursive: true);
            exception = await ThrowsAsync<ClaudeCodeUsageException>(() => Client(unreachable, account).GetUsageAsync());
            True(exception.Message.Contains("not found", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            RestoreEnvironment(environment);
            RestoreFile(credentialPath, savedCredentials);
            RestoreFile(profilePath, savedProfile);
            if (Directory.Exists(account))
            {
                Directory.Delete(account, recursive: true);
            }
        }
    }

    private static void RestoreFile(string path, string? contents)
    {
        if (contents is null)
        {
            File.Delete(path);
        }
        else
        {
            File.WriteAllText(path, contents);
        }
    }

    public static async Task TestProviderCredentialBranchesAsync()
    {
        var environment = SaveEnvironment(
            "USAGEAI_CLAUDE_OAUTH_TOKEN",
            "USAGEAI_CLAUDE_OAUTH_SCOPES",
            "USAGEAI_CLAUDE_SESSION_KEY",
            "CLAUDE_AI_SESSION_KEY",
            "CLAUDE_WEB_SESSION_KEY",
            "CLAUDE_CONFIG_DIR",
            "USAGEAI_ENABLE_GH_TOKEN_FALLBACK");
        var directory = Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE")!, ".claude");
        Directory.CreateDirectory(directory);
        try
        {
            Environment.SetEnvironmentVariable("USAGEAI_CLAUDE_OAUTH_TOKEN", null);
            Environment.SetEnvironmentVariable("USAGEAI_CLAUDE_OAUTH_SCOPES", null);
            Environment.SetEnvironmentVariable("USAGEAI_CLAUDE_SESSION_KEY", null);
            Environment.SetEnvironmentVariable("CLAUDE_AI_SESSION_KEY", null);
            Environment.SetEnvironmentVariable("CLAUDE_WEB_SESSION_KEY", null);
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", null);

            File.WriteAllText(
                Path.Combine(directory, ".credentials.json"),
                $$"""
                {
                  "claudeAiOauth":{
                    "accessToken":"file-access",
                    "refreshToken":"file-refresh",
                    "expiresAt":{{DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds()}},
                    "scopes":["user:profile"],
                    "subscriptionType":"team"
                  }
                }
                """);
            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       Task.FromResult(JsonResponse(
                           HttpStatusCode.OK,
                           """{"five_hour":{"utilization":21}}""")))))
            {
                var client = new ClaudeCodeUsageClient(http);
                Equal("Claude Code", client.DisplayName);
                Equal("claude auth login --claudeai", client.SignInCommand);
                var snapshot = await client.GetUsageAsync();
                Equal("Claude Team", snapshot.Plan);
                Equal(21, snapshot.Primary!.UsedPercent);
            }

            var flatCredentials = InvokePrivateStatic<ClaudeCodeUsageClient.ClaudeCredentials>(
                typeof(ClaudeCodeUsageClient),
                "ParseCredentials",
                $$"""
                {
                  "accessToken":"flat-access",
                  "refreshToken":"flat-refresh",
                  "expiresAt":{{long.MaxValue}},
                  "scopes":[" user:profile ",null,17],
                  "rateLimitTier":"enterprise"
                }
                """);
            Equal("flat-access", flatCredentials.AccessToken);
            Equal(DateTimeOffset.MinValue, flatCredentials.ExpiresAt);
            Equal("Claude Enterprise", flatCredentials.Plan);
            Equal(1, flatCredentials.Scopes.Count);
            Throws<ClaudeCodeUsageException>(() =>
                InvokePrivateStatic<ClaudeCodeUsageClient.ClaudeCredentials>(
                    typeof(ClaudeCodeUsageClient),
                    "ParseCredentials",
                    """{"refreshToken":"only-refresh"}"""));

            // An inherited CLAUDE_CONFIG_DIR, relative or naming another login, never moves the main
            // login: it still reads ~\.claude (that other folder is found as an account instead).
            var elsewhere = Path.Combine(AppPaths.DataDirectory, $"claude-elsewhere-{Guid.NewGuid():N}");
            Directory.CreateDirectory(elsewhere);
            File.WriteAllText(Path.Combine(elsewhere, ".credentials.json"), "{invalid");
            foreach (var inherited in new[] { "relative-config", elsewhere })
            {
                Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", inherited);
                using var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                    Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"five_hour":{"utilization":21}}"""))));
                Equal("Claude Team", (await new ClaudeCodeUsageClient(http, () => Array.Empty<string>()).GetUsageAsync()).Plan);
            }

            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", null);
            Directory.Delete(elsewhere, recursive: true);
            File.WriteAllText(Path.Combine(directory, ".credentials.json"), "{invalid");
            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       throw new InvalidOperationException("HTTP should not be reached."))))
            {
                var exception = await ThrowsAsync<ClaudeCodeUsageException>(
                    () => new ClaudeCodeUsageClient(
                        http,
                        () => Array.Empty<string>()).GetUsageAsync());
                True(exception.Message.Contains("could not be read", StringComparison.OrdinalIgnoreCase));
            }

            File.Delete(Path.Combine(directory, ".credentials.json"));
            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       throw new InvalidOperationException("HTTP should not be reached."))))
            {
                var exception = await ThrowsAsync<ClaudeCodeUsageException>(
                    () => new ClaudeCodeUsageClient(
                        http,
                        () => Array.Empty<string>()).GetUsageAsync());
                True(exception.Message.Contains("not signed in", StringComparison.OrdinalIgnoreCase));
            }

            var keyringCredential =
                $$"""
                {
                  "accessToken":"keyring-access",
                  "expiresAt":{{DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds()}},
                  "scopes":["user:profile"],
                  "subscriptionType":"pro"
                }
                """;
            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       Task.FromResult(JsonResponse(
                           HttpStatusCode.OK,
                           """{"five_hour":{"utilization":14}}""")))))
            {
                var snapshot = await new ClaudeCodeUsageClient(
                    http,
                    () => new[] { "{invalid", keyringCredential }).GetUsageAsync();
                Equal("Claude Pro", snapshot.Plan);
                Equal(14, snapshot.Primary!.UsedPercent);
            }

            Equal("Claude Free", ClaudeCodeUsageClient.FormatPlan("free"));
            Equal("Claude Max", ClaudeCodeUsageClient.FormatPlan("max"));
            Equal("Claude Max 5x", ClaudeCodeUsageClient.FormatPlan("claude_max_5x_plan"));
            Equal("Claude Max 20x", ClaudeCodeUsageClient.FormatPlan("claude_max_20x_plan"));

            var tokenFile = Path.Combine(directory, "copilot.json");
            File.WriteAllText(
                tokenFile,
                """
                {
                  "oauth_token":"token-one",
                  "nested":{"copilotTokens":{"first":"token-two","ignored":17}}
                }
                """);
            var tokens = new HashSet<string>(StringComparer.Ordinal);
            InvokePrivateStatic<object?>(
                typeof(GitHubCopilotUsageClient),
                "AddTokensFromFile",
                tokens,
                tokenFile);
            Equal(2, tokens.Count);
            True(tokens.Contains("token-one"));
            True(tokens.Contains("token-two"));

            File.WriteAllText(tokenFile, "{invalid");
            InvokePrivateStatic<object?>(
                typeof(GitHubCopilotUsageClient),
                "AddTokensFromFile",
                tokens,
                tokenFile);
            InvokePrivateStatic<object?>(
                typeof(GitHubCopilotUsageClient),
                "AddTokensFromFile",
                tokens,
                Path.Combine(directory, "missing.json"));

            var copilot = new GitHubCopilotUsageClient(new HttpClient(new StubHttpHandler((_, _, _) =>
                throw new InvalidOperationException("HTTP is not used by this test."))));
            Equal("GitHub Copilot", copilot.DisplayName);
            Equal("copilot login", copilot.SignInCommand);
            SetPrivateField<string?>(copilot, "_workingToken", "token-two");
            var prioritized = InvokePrivate<IReadOnlyList<string>>(
                copilot,
                "PrioritizeTokens",
                (object)CopilotTokenPair);
            Equal("token-two", prioritized[0]);
            InvokePrivate(copilot, "RememberRejectedToken", "token-two");
            Null(GetPrivateFieldValue<string?>(copilot, "_workingToken"));

            var rejected = GetPrivateField<HashSet<string>>(copilot, "_rejectedTokens");
            rejected.Add("token-one");
            rejected.Add("token-two");
            var revived = InvokePrivate<IReadOnlyList<string>>(
                copilot,
                "PrioritizeTokens",
                (object)CopilotTokenPair);
            Equal(2, revived.Count);
            Equal(0, rejected.Count);

            Environment.SetEnvironmentVariable("USAGEAI_ENABLE_GH_TOKEN_FALLBACK", "yes");
            True(InvokePrivateStatic<bool>(
                typeof(GitHubCopilotUsageClient),
                "IsGitHubCliFallbackEnabled"));
            Environment.SetEnvironmentVariable("USAGEAI_ENABLE_GH_TOKEN_FALLBACK", "no");
            False(InvokePrivateStatic<bool>(
                typeof(GitHubCopilotUsageClient),
                "IsGitHubCliFallbackEnabled"));

            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       throw new InvalidOperationException("HTTP should not be reached."))))
            {
                var exception = await ThrowsAsync<GitHubCopilotUsageException>(
                    () => new GitHubCopilotUsageClient(
                        http,
                        _ => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()))
                        .GetUsageAsync());
                True(exception.Message.Contains("not signed in", StringComparison.OrdinalIgnoreCase));
            }

            var deterministicHandler = new StubHttpHandler((_, call, _) =>
                Task.FromResult(call == 1
                    ? JsonResponse(
                        HttpStatusCode.OK,
                        """{"quota_snapshots":{"chat":{"percent_remaining":80}}}""")
                    : new HttpResponseMessage(HttpStatusCode.Unauthorized)));
            using (var http = new HttpClient(deterministicHandler))
            {
                var client = new GitHubCopilotUsageClient(
                    http,
                    _ => Task.FromResult<IReadOnlyList<string>>(CopilotTokenPair));
                _ = await client.GetUsageAsync();
                await ThrowsAsync<GitHubCopilotUsageException>(() => client.GetUsageAsync());
                await ThrowsAsync<GitHubCopilotUsageException>(() => client.GetUsageAsync());
                True(deterministicHandler.CallCount >= 5);
            }

            var candidates = InvokePrivateStatic<IEnumerable<string>>(
                    typeof(GitHubCopilotUsageClient),
                    "GetCredentialFileCandidates")
                .ToArray();
            Equal(4, candidates.Length);

            var cappedTokens = new HashSet<string>(
                Enumerable.Range(0, 32).Select(index => $"token-{index}"),
                StringComparer.Ordinal);
            InvokePrivateStatic<object?>(
                typeof(GitHubCopilotUsageClient),
                "AddToken",
                cappedTokens,
                "one-too-many",
                null);
            Equal(32, cappedTokens.Count);
            var normalTokens = new HashSet<string>(StringComparer.Ordinal);
            InvokePrivateStatic<object?>(
                typeof(GitHubCopilotUsageClient),
                "AddToken",
                normalTokens,
                " invalid token ",
                null);
            Equal(0, normalTokens.Count);

            var ghDirectory = Path.Combine(directory, "fake-gh");
            Directory.CreateDirectory(ghDirectory);
            var fixtureDirectory = Path.GetDirectoryName(
                Environment.ProcessPath
                ?? throw new InvalidOperationException("The test executable is unavailable."))!;
            foreach (var fixtureName in new[]
                     {
                         "UsageAI.Tests.exe",
                         "UsageAI.Tests.dll",
                         "UsageAI.Tests.deps.json",
                         "UsageAI.Tests.runtimeconfig.json",
                         "UsageAI.dll",
                     })
            {
                var source = Path.Combine(fixtureDirectory, fixtureName);
                if (File.Exists(source))
                {
                    File.Copy(
                        source,
                        Path.Combine(
                            ghDirectory,
                            fixtureName == "UsageAI.Tests.exe" ? "gh.exe" : fixtureName));
                }
            }

            var previousPath = Environment.GetEnvironmentVariable("PATH");
            var previousGhConfig = Environment.GetEnvironmentVariable("GH_CONFIG_DIR");
            try
            {
                Environment.SetEnvironmentVariable("PATH", ghDirectory);
                Environment.SetEnvironmentVariable("GH_CONFIG_DIR", "synthetic-gh-token");
                Equal(
                    "synthetic-gh-token",
                    await InvokePrivateStaticTaskResultAsync<string?>(
                        typeof(GitHubCopilotUsageClient),
                        "TryReadGitHubCliTokenAsync",
                        CancellationToken.None));

                Environment.SetEnvironmentVariable("GH_CONFIG_DIR", "usageai-test-gh-failure");
                Null(await InvokePrivateStaticTaskResultAsync<string?>(
                    typeof(GitHubCopilotUsageClient),
                    "TryReadGitHubCliTokenAsync",
                    CancellationToken.None));

                Environment.SetEnvironmentVariable("PATH", directory);
                Null(await InvokePrivateStaticTaskResultAsync<string?>(
                    typeof(GitHubCopilotUsageClient),
                    "TryReadGitHubCliTokenAsync",
                    CancellationToken.None));
            }
            finally
            {
                Environment.SetEnvironmentVariable("PATH", previousPath);
                Environment.SetEnvironmentVariable("GH_CONFIG_DIR", previousGhConfig);
            }
        }
        finally
        {
            RestoreEnvironment(environment);
            Directory.Delete(directory, recursive: true);
        }
    }

    public static async Task TestGeminiDeepBranchesAsync()
    {
        var environment = SaveEnvironment(
            "GEMINI_CONFIG_DIR",
            "GEMINI_CLIENT_ID",
            "GEMINI_CLIENT_SECRET");
        var directory = Path.Combine(AppPaths.DataDirectory, $"gemini-deep-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            Environment.SetEnvironmentVariable("GEMINI_CONFIG_DIR", directory);
            Environment.SetEnvironmentVariable("GEMINI_CLIENT_ID", "test-client");
            Environment.SetEnvironmentVariable("GEMINI_CLIENT_SECRET", "test-secret");
            Equal("agy login", new GeminiUsageClient().SignInCommand);

            var environmentCredentials = InvokePrivateStatic<object>(
                typeof(GeminiUsageClient),
                "ResolveOAuthClientCredentials");
            Equal("test-client", GetProperty<string>(environmentCredentials, "ClientId"));

            Environment.SetEnvironmentVariable("GEMINI_CLIENT_ID", null);
            Environment.SetEnvironmentVariable("GEMINI_CLIENT_SECRET", null);
            File.WriteAllText(
                Path.Combine(directory, "client_config.json"),
                """{"client_id":"config-client","client_secret":"config-secret"}""");
            var configCredentials = InvokePrivateStatic<object>(
                typeof(GeminiUsageClient),
                "ResolveOAuthClientCredentials");
            Equal("config-client", GetProperty<string>(configCredentials, "ClientId"));
            True(InvokePrivateStatic<IEnumerable<string>>(
                    typeof(GeminiUsageClient),
                    "GetJsClientSecretCandidates")
                .Any());
            Environment.SetEnvironmentVariable("GEMINI_CLIENT_ID", "test-client");
            Environment.SetEnvironmentVariable("GEMINI_CLIENT_SECRET", "test-secret");

            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       throw new InvalidOperationException("HTTP should not be reached."))))
            {
                var exception = await ThrowsAsync<GeminiUsageException>(
                    () => new GeminiUsageClient(http, NoLocalGeminiSnapshot).GetUsageAsync());
                True(exception.Message.Contains("not signed in", StringComparison.OrdinalIgnoreCase));
            }

            File.WriteAllText(Path.Combine(directory, "oauth_creds.json"), "{invalid");
            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       throw new InvalidOperationException("HTTP should not be reached."))))
            {
                var exception = await ThrowsAsync<GeminiUsageException>(
                    () => new GeminiUsageClient(http, NoLocalGeminiSnapshot).GetUsageAsync());
                True(exception.Message.Contains("not signed in", StringComparison.OrdinalIgnoreCase));
            }

            WriteGeminiCredentials(directory, "valid-access", null, DateTimeOffset.UtcNow.AddHours(1));
            foreach (var status in new[]
                     {
                         HttpStatusCode.Forbidden,
                         HttpStatusCode.InternalServerError,
                     })
            {
                using var http = new HttpClient(GeminiHandler(status));
                await ThrowsAsync<GeminiUsageException>(
                    () => new GeminiUsageClient(http, NoLocalGeminiSnapshot).GetUsageAsync());
            }

            using (var http = new HttpClient(new StubHttpHandler((request, _, _) =>
                   {
                       if (request.RequestUri!.AbsoluteUri.Contains("loadCodeAssist", StringComparison.Ordinal))
                       {
                           return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                       }

                       return Task.FromResult(JsonResponse(HttpStatusCode.OK, "{invalid"));
                   })))
            {
                var exception = await ThrowsAsync<GeminiUsageException>(
                    () => new GeminiUsageClient(http, NoLocalGeminiSnapshot).GetUsageAsync());
                True(exception.InnerException?.InnerException is JsonException);
            }

            using (var http = new HttpClient(new StubHttpHandler((request, _, _) =>
                   {
                       if (request.RequestUri!.AbsoluteUri.Contains("loadCodeAssist", StringComparison.Ordinal))
                       {
                           return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                       }

                       throw new OperationCanceledException();
                   })))
            {
                var exception = await ThrowsAsync<GeminiUsageException>(
                    () => new GeminiUsageClient(http, NoLocalGeminiSnapshot).GetUsageAsync());
                True(exception.Message.Contains("timed out", StringComparison.OrdinalIgnoreCase));
            }

            var expired = new GeminiUsageClient.GeminiCredentials(
                "expired",
                "refresh",
                null,
                DateTimeOffset.UtcNow.AddHours(-1),
                null);
            foreach (var responseFactory in new Func<HttpResponseMessage>[]
                     {
                         () => new HttpResponseMessage(HttpStatusCode.BadRequest),
                         () => JsonResponse(HttpStatusCode.OK, """{"expires_in":3600}"""),
                         () => JsonResponse(HttpStatusCode.OK, "{invalid"),
                     })
            {
                using var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                    Task.FromResult(responseFactory())));
                await ThrowsAsync<GeminiUsageException>(() =>
                    InvokePrivateTaskResultAsync<GeminiUsageClient.GeminiCredentials>(
                        new GeminiUsageClient(http, NoLocalGeminiSnapshot),
                        "RefreshCredentialsAsync",
                        expired,
                        CancellationToken.None));
            }

            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       throw new OperationCanceledException())))
            {
                var exception = await ThrowsAsync<GeminiUsageException>(() =>
                    InvokePrivateTaskResultAsync<GeminiUsageClient.GeminiCredentials>(
                        new GeminiUsageClient(http, NoLocalGeminiSnapshot),
                        "RefreshCredentialsAsync",
                        expired,
                        CancellationToken.None));
                True(exception.Message.Contains("timed out", StringComparison.OrdinalIgnoreCase));
            }

            var sourcePath = Path.Combine(directory, "oauth_creds.json");
            var freshCredentials = new GeminiUsageClient.GeminiCredentials(
                "still-fresh",
                "refresh-value",
                null,
                DateTimeOffset.UtcNow.AddHours(1),
                sourcePath);
            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       throw new InvalidOperationException("HTTP should not be reached."))))
            {
                var client = new GeminiUsageClient(http, NoLocalGeminiSnapshot);
                Equal(
                    freshCredentials,
                    await InvokePrivateTaskResultAsync<GeminiUsageClient.GeminiCredentials>(
                        client,
                        "EnsureFreshCredentialsAsync",
                        freshCredentials,
                        CancellationToken.None));
                SetPrivateField<GeminiUsageClient.GeminiCredentials?>(
                    client,
                    "_refreshedCredentials",
                    freshCredentials);
                Equal(
                    freshCredentials,
                    await InvokePrivateTaskResultAsync<GeminiUsageClient.GeminiCredentials>(
                        client,
                        "EnsureFreshCredentialsAsync",
                        freshCredentials with { AccessToken = null },
                        CancellationToken.None));
            }

            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       throw new InvalidOperationException("HTTP should not be reached."))))
            {
                var exception = await ThrowsAsync<GeminiUsageException>(() =>
                    InvokePrivateTaskResultAsync<GeminiUsageClient.GeminiCredentials>(
                        new GeminiUsageClient(http, NoLocalGeminiSnapshot),
                        "EnsureFreshCredentialsAsync",
                        freshCredentials with
                        {
                            AccessToken = null,
                            RefreshToken = null,
                            ExpiresAt = DateTimeOffset.UtcNow.AddHours(-1),
                        },
                        CancellationToken.None));
                True(exception.Message.Contains("no refresh token", StringComparison.OrdinalIgnoreCase));
            }

            GeminiUsageClient.TryPersistRefreshedCredentials(
                freshCredentials with { SourcePath = null });
            GeminiUsageClient.TryPersistRefreshedCredentials(
                freshCredentials with { SourcePath = Path.Combine(directory, "missing-oauth.json") });
            File.WriteAllText(sourcePath, "{invalid");
            GeminiUsageClient.TryPersistRefreshedCredentials(freshCredentials);

            WriteGeminiCredentials(
                directory,
                "retry-old-access",
                "retry-refresh",
                DateTimeOffset.UtcNow.AddHours(1));
            var retryHandler = new StubHttpHandler((request, call, _) =>
            {
                if (request.RequestUri!.AbsoluteUri.Contains(
                        "loadCodeAssist",
                        StringComparison.Ordinal))
                {
                    return Task.FromResult(
                        new HttpResponseMessage(HttpStatusCode.NotFound));
                }

                if (request.RequestUri.AbsoluteUri.Contains(
                        "oauth2.googleapis.com",
                        StringComparison.Ordinal))
                {
                    return Task.FromResult(JsonResponse(
                        HttpStatusCode.OK,
                        """{"access_token":"retry-fresh-access","expires_in":3600}"""));
                }

                return Task.FromResult(call < 4
                    ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                    : JsonResponse(
                        HttpStatusCode.OK,
                        """{"buckets":[{"modelId":"gemini-flash","remainingFraction":0.75}]}"""));
            });
            using (var http = new HttpClient(retryHandler))
            {
                var retried = await new GeminiUsageClient(
                    http,
                    NoLocalGeminiSnapshot).GetUsageAsync();
                Equal(25, retried.Primary!.UsedPercent);
                Equal(5, retryHandler.CallCount);
            }

            var userStatusJson =
                """
                {
                  "userStatus":{
                    "email":"local@example.com",
                    "userTier":{"description":"Local Pro"},
                    "cascadeModelConfigData":{
                      "clientModelConfigs":[
                        {"label":"Gemini Pro","quotaInfo":{"remainingFraction":0.8}},
                        {"label":"Gemini Pro duplicate","quotaInfo":{"remainingFraction":0.8}},
                        {"label":"OpenAI model","quotaInfo":{"remainingFraction":0.6}},
                        {"label":"Other model","quotaInfo":{"remainingFraction":0.4}}
                      ]
                    }
                  }
                }
                """;
            var summaryJson =
                """
                {
                  "quotaSummary":{
                    "groups":[
                      {
                        "displayName":"Gemini Models",
                        "buckets":[{"bucketId":"weekly-7d","remainingFraction":0.5}]
                      },
                      {
                        "displayName":"Other Models",
                        "buckets":[{"bucketId":"session-five","remainingFraction":0.7}]
                      }
                    ]
                  }
                }
                """;
            var localHandler = new StubHttpHandler((request, _, _) =>
                Task.FromResult(JsonResponse(
                    HttpStatusCode.OK,
                    request.RequestUri!.AbsolutePath.Contains("GetUserStatus", StringComparison.Ordinal)
                        ? userStatusJson
                        : summaryJson)));
            using (var http = new HttpClient(localHandler))
            {
                var snapshot = await InvokePrivateStaticTaskResultAsync<UsageSnapshot?>(
                    typeof(GeminiUsageClient),
                    "TryQueryAntigravityPortAsync",
                    http,
                    (ushort)51_234,
                    "synthetic-csrf",
                    CancellationToken.None);
                NotNull(snapshot);
                Equal("Local Pro", snapshot!.Plan);
                True(snapshot.Metrics.Count >= 3);
                Equal(2, localHandler.CallCount);
            }

            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)))))
            {
                Null(await InvokePrivateStaticTaskResultAsync<UsageSnapshot?>(
                    typeof(GeminiUsageClient),
                    "TryQueryAntigravityPortAsync",
                    http,
                    (ushort)51_234,
                    "synthetic-csrf",
                    CancellationToken.None));
                Equal(
                    0,
                    (await InvokePrivateStaticTaskResultAsync<IReadOnlyList<UsageMetric>>(
                        typeof(GeminiUsageClient),
                        "TryQueryAntigravityQuotaSummaryPortAsync",
                        http,
                        (ushort)51_234,
                        "synthetic-csrf",
                        CancellationToken.None)).Count);
            }

            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       Task.FromResult(JsonResponse(HttpStatusCode.OK, "{}")))))
            {
                Null(await InvokePrivateStaticTaskResultAsync<UsageSnapshot?>(
                    typeof(GeminiUsageClient),
                    "TryQueryAntigravityPortAsync",
                    http,
                    (ushort)51_234,
                    "synthetic-csrf",
                    CancellationToken.None));
            }

            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       throw new InvalidOperationException("synthetic local failure"))))
            {
                Null(await InvokePrivateStaticTaskResultAsync<UsageSnapshot?>(
                    typeof(GeminiUsageClient),
                    "TryQueryAntigravityPortAsync",
                    http,
                    (ushort)51_234,
                    "synthetic-csrf",
                    CancellationToken.None));
                Equal(
                    0,
                    (await InvokePrivateStaticTaskResultAsync<IReadOnlyList<UsageMetric>>(
                        typeof(GeminiUsageClient),
                        "TryQueryAntigravityQuotaSummaryPortAsync",
                        http,
                        (ushort)51_234,
                        "synthetic-csrf",
                        CancellationToken.None)).Count);
            }

            foreach (var (json, expectedPlan) in new[]
                     {
                         ("""{"currentTier":{"id":"standard-tier"}}""", "Paid"),
                         ("""{"currentTier":{"id":"legacy-tier"}}""", "Legacy"),
                         ("""{"currentTier":{"id":"unknown-tier"}}""", (string?)null),
                     })
            {
                using var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                    Task.FromResult(JsonResponse(HttpStatusCode.OK, json))));
                Equal(
                    expectedPlan,
                    (await InvokePrivateTaskResultAsync<GeminiUsageClient.CodeAssistInfo>(
                        new GeminiUsageClient(http, NoLocalGeminiSnapshot),
                        "LoadCodeAssistAsync",
                        "synthetic-access",
                        null,
                        CancellationToken.None)).Plan);
            }

            using (var http = new HttpClient(new StubHttpHandler((_, _, _) =>
                       throw new InvalidOperationException("synthetic plan failure"))))
            {
                Equal(
                    GeminiUsageClient.CodeAssistInfo.Unknown,
                    await InvokePrivateTaskResultAsync<GeminiUsageClient.CodeAssistInfo>(
                        new GeminiUsageClient(http, NoLocalGeminiSnapshot),
                        "LoadCodeAssistAsync",
                        "synthetic-access",
                        null,
                        CancellationToken.None));
            }

            using (var document = JsonDocument.Parse(
                       """
                       {
                         "userStatus":{
                           "planStatus":{"planInfo":{"planDisplayName":"Workspace Plan"}},
                           "cascadeModelConfigData":{"clientModelConfigs":[
                             null,
                             {"label":""},
                             {"label":"GPT model"},
                             {"label":"Unknown","quotaInfo":{"remainingFraction":0.2}}
                           ]}
                         }
                       }
                       """))
            {
                var snapshot = GeminiUsageClient.ParseAntigravityUserStatus(document.RootElement);
                NotNull(snapshot);
                Equal("Workspace Plan", snapshot!.Plan);
                Equal("Other Models", snapshot.Metrics[0].Name);
            }

            using (var document = JsonDocument.Parse("""{"userStatus":{}}"""))
            {
                Null(GeminiUsageClient.ParseAntigravityUserStatus(document.RootElement));
            }
            Null(GeminiUsageClient.ExtractEmailFromJwt("single-segment"));

            Environment.SetEnvironmentVariable("GEMINI_CONFIG_DIR", "relative-config");
            True(Path.IsPathFullyQualified(InvokePrivateStatic<string>(
                typeof(GeminiUsageClient),
                "GetGeminiConfigDir")));
            Environment.SetEnvironmentVariable("GEMINI_CONFIG_DIR", directory);

            using (var cancellation = new CancellationTokenSource())
            using (var http = new HttpClient(new StubHttpHandler((_, _, token) =>
                       Task.FromCanceled<HttpResponseMessage>(token))))
            {
                cancellation.Cancel();
                await ThrowsAsync<OperationCanceledException>(() =>
                    InvokePrivateStaticTaskResultAsync<IReadOnlyList<UsageMetric>>(
                        typeof(GeminiUsageClient),
                        "TryQueryAntigravityQuotaSummaryPortAsync",
                        http,
                        (ushort)51_234,
                        "synthetic-csrf",
                        cancellation.Token));
            }

            var process = new GeminiUsageClient.ProcessInfo(
                "primary",
                "extension",
                51_234,
                (uint)Environment.ProcessId);
            var boundCandidates = process.GetBoundCandidates(CandidatePorts);
            Equal(4, boundCandidates.Count);
            True(process.IsListeningPortStillOwned(
                boundCandidates[0],
                OwnedCandidatePort));
            False(process.IsListeningPortStillOwned(
                new GeminiUsageClient.BoundAntigravityCandidate(
                    (uint)Environment.ProcessId,
                    1,
                    "primary"),
                OwnedCandidatePort));
            var pidless = process with { Pid = null };
            Equal(0, pidless.GetBoundCandidates(OwnedCandidatePort).Count);
            False(pidless.IsListeningPortStillOwned(
                new GeminiUsageClient.BoundAntigravityCandidate(1, 1, "primary"),
                UnrelatedCandidatePort));

            var reserveArguments = new object?[] { (ushort)0 };
            True(InvokePrivateStatic<bool>(
                typeof(AgyUsageProbe),
                "TryReserveLoopbackPort",
                reserveArguments));
            True((ushort)reserveArguments[0]! > 0);

            Null(await InvokePrivateStaticTaskResultAsync<string?>(
                typeof(AgyUsageProbe),
                "TryReadCompletedOutputAsync",
                new object?[] { null }));
            Equal(
                "completed",
                await InvokePrivateStaticTaskResultAsync<string?>(
                    typeof(AgyUsageProbe),
                    "TryReadCompletedOutputAsync",
                    Task.FromResult("completed")));
            Null(await InvokePrivateStaticTaskResultAsync<string?>(
                typeof(AgyUsageProbe),
                "TryReadCompletedOutputAsync",
                Task.FromException<string>(new InvalidOperationException("synthetic output failure"))));

            var syntheticMetric = new[]
            {
                new UsageMetric("Synthetic", UsageMetricKind.Rolling, 12),
            };
            var defaultAgySnapshot = InvokePrivateStatic<UsageSnapshot>(
                typeof(AgyUsageProbe),
                "CreateSnapshot",
                syntheticMetric,
                " ",
                null);
            Equal("Antigravity", defaultAgySnapshot.Plan);
            Null(defaultAgySnapshot.AccountName);
            var namedAgySnapshot = InvokePrivateStatic<UsageSnapshot>(
                typeof(AgyUsageProbe),
                "CreateSnapshot",
                syntheticMetric,
                "Named Plan",
                "agy@example.com");
            Equal("Named Plan", namedAgySnapshot.Plan);
            Equal("agy@example.com", namedAgySnapshot.AccountName);

            _ = InvokePrivateStatic<object?>(
                typeof(AgyUsageProbe),
                "TryKillOwnedProcesses",
                new[] { int.MaxValue, int.MaxValue, Environment.ProcessId },
                DateTime.UtcNow.AddHours(-1));
            _ = InvokePrivateStatic<object?>(
                typeof(AgyUsageProbe),
                "TryKillOwnedProcesses",
                new[] { Environment.ProcessId },
                DateTime.UtcNow.AddHours(1));

            var portField = typeof(AgyUsageProbe).GetField(
                "_hubPort",
                BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("AgyUsageProbe._hubPort was not found.");
            var tokenField = typeof(AgyUsageProbe).GetField(
                "_hubToken",
                BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("AgyUsageProbe._hubToken was not found.");
            var processField = typeof(AgyUsageProbe).GetField(
                "_hubProcess",
                BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("AgyUsageProbe._hubProcess was not found.");
            var clientField = typeof(AgyUsageProbe).GetField(
                "_hubClient",
                BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("AgyUsageProbe._hubClient was not found.");
            var previousPort = (ushort)portField.GetValue(null)!;
            var previousToken = (string)tokenField.GetValue(null)!;
            var previousProcess = (Process?)processField.GetValue(null);
            var previousClient = (HttpClient?)clientField.GetValue(null);
            try
            {
                portField.SetValue(null, (ushort)51_234);
                tokenField.SetValue(null, "synthetic-token");
                using (var successClient = new HttpClient(new StubHttpHandler((_, _, _) =>
                           Task.FromResult(JsonResponse(HttpStatusCode.OK, "{}")))))
                using (var response = await InvokePrivateStaticTaskResultAsync<JsonDocument?>(
                           typeof(AgyUsageProbe),
                           "TryPostAsync",
                           successClient,
                           "GetUserStatus",
                           "{}",
                           CancellationToken.None))
                {
                    NotNull(response);
                }

                using (var unavailableClient = new HttpClient(new StubHttpHandler((_, _, _) =>
                           Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)))))
                {
                    Null(await InvokePrivateStaticTaskResultAsync<JsonDocument?>(
                        typeof(AgyUsageProbe),
                        "TryPostAsync",
                        unavailableClient,
                        "GetUserStatus",
                        "{}",
                        CancellationToken.None));
                }

                using (var failingClient = new HttpClient(new StubHttpHandler((_, _, _) =>
                           throw new InvalidOperationException("synthetic hub failure"))))
                {
                    Null(await InvokePrivateStaticTaskResultAsync<JsonDocument?>(
                        typeof(AgyUsageProbe),
                        "TryPostAsync",
                        failingClient,
                        "GetUserStatus",
                        "{}",
                        CancellationToken.None));
                }

                using var cancellation = new CancellationTokenSource();
                using var cancelledClient = new HttpClient(new StubHttpHandler((_, _, token) =>
                    Task.FromCanceled<HttpResponseMessage>(token)));
                cancellation.Cancel();
                await ThrowsAsync<OperationCanceledException>(() =>
                    InvokePrivateStaticTaskResultAsync<JsonDocument?>(
                        typeof(AgyUsageProbe),
                        "TryPostAsync",
                        cancelledClient,
                        "GetUserStatus",
                        "{}",
                        cancellation.Token));

                const string quotaSummary =
                    """
                    {"groups":[{"displayName":"Gemini Models","buckets":[{"bucketId":"gemini_5h","remainingFraction":0.8}]}]}
                    """;
                using var currentProcess = Process.GetCurrentProcess();
                processField.SetValue(null, currentProcess);

                // The hub's token goes only to a port its own process listens on. This process
                // does not listen on the synthetic port, so nothing is sent at all.
                False(AgyUsageProbe.DefaultOwnsListeningPort(Environment.ProcessId, 51_234));
                var unownedCalls = 0;
                using (var unownedClient = new HttpClient(new StubHttpHandler((_, _, _) =>
                       {
                           unownedCalls++;
                           return Task.FromResult(JsonResponse(HttpStatusCode.OK, quotaSummary));
                       })))
                {
                    clientField.SetValue(null, unownedClient);
                    Null(await InvokePrivateStaticTaskResultAsync<UsageSnapshot?>(
                        typeof(AgyUsageProbe),
                        "TryFetchFromHubAsync",
                        CancellationToken.None));
                    Equal(0, unownedCalls);
                }

                // Loopback requests never go through a proxy: with HTTP_PROXY set, .NET would send
                // even http://127.0.0.1 there, and the hub's token with it.
                static bool UsesProxy(HttpClient http) =>
                    ((SocketsHttpHandler)typeof(HttpMessageInvoker)
                        .GetField("_handler", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .GetValue(http)!).UseProxy;
                using (var loopback = SecureHttp.CreateLoopbackClient(TimeSpan.FromSeconds(1)))
                using (var remote = SecureHttp.CreateClient(TimeSpan.FromSeconds(1)))
                {
                    False(UsesProxy(loopback));
                    True(UsesProxy(remote));
                }

                False(UsesProxy((HttpClient)typeof(AgyUsageProbe)
                    .GetField("DiscoveredHubClient", BindingFlags.Static | BindingFlags.NonPublic)!
                    .GetValue(null)!));

                // From here the port counts as the hub's own, as a real hub's is.
                AgyUsageProbe.OwnsListeningPort = (processId, port) =>
                    processId == Environment.ProcessId && port == 51_234;

                using (var noSummaryClient = new HttpClient(new StubHttpHandler((_, _, _) =>
                           Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)))))
                {
                    clientField.SetValue(null, noSummaryClient);
                    Null(await InvokePrivateStaticTaskResultAsync<UsageSnapshot?>(
                        typeof(AgyUsageProbe),
                        "TryFetchFromHubAsync",
                        CancellationToken.None));
                }

                using (var emptySummaryClient = new HttpClient(new StubHttpHandler((_, _, _) =>
                           Task.FromResult(JsonResponse(HttpStatusCode.OK, "{}")))))
                {
                    clientField.SetValue(null, emptySummaryClient);
                    Null(await InvokePrivateStaticTaskResultAsync<UsageSnapshot?>(
                        typeof(AgyUsageProbe),
                        "TryFetchFromHubAsync",
                        CancellationToken.None));
                }

                using (var summaryOnlyClient = new HttpClient(new StubHttpHandler((request, _, _) =>
                           Task.FromResult(request.RequestUri!.AbsolutePath.Contains(
                                   "RetrieveUserQuotaSummary",
                                   StringComparison.Ordinal)
                               ? JsonResponse(HttpStatusCode.OK, quotaSummary)
                               : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)))))
                {
                    clientField.SetValue(null, summaryOnlyClient);
                    var summaryOnly = await InvokePrivateStaticTaskResultAsync<UsageSnapshot?>(
                        typeof(AgyUsageProbe),
                        "TryFetchFromHubAsync",
                        CancellationToken.None);
                    NotNull(summaryOnly);
                    Equal("Antigravity", summaryOnly!.Plan);
                    Equal(20, summaryOnly.Primary!.UsedPercent);
                }

                using (var mergedClient = new HttpClient(new StubHttpHandler((request, _, _) =>
                           Task.FromResult(JsonResponse(
                               HttpStatusCode.OK,
                               request.RequestUri!.AbsolutePath.Contains(
                                       "RetrieveUserQuotaSummary",
                                       StringComparison.Ordinal)
                                   ? quotaSummary
                                   : """
                                     {"userStatus":{"userTier":{"name":"Hub Plan"},"cascadeModelConfigData":{"clientModelConfigs":[{"label":"Gemini Models","quotaInfo":{"remainingFraction":0.6}}]}}}
                                     """)))))
                {
                    clientField.SetValue(null, mergedClient);
                    var merged = await InvokePrivateStaticTaskResultAsync<UsageSnapshot?>(
                        typeof(AgyUsageProbe),
                        "TryFetchFromHubAsync",
                        CancellationToken.None);
                    NotNull(merged);
                    Equal("Hub Plan", merged!.Plan);
                    True(merged.Metrics.Any(metric => metric.Kind == UsageMetricKind.Session));
                }
            }
            finally
            {
                AgyUsageProbe.OwnsListeningPort = AgyUsageProbe.DefaultOwnsListeningPort;
                clientField.SetValue(null, previousClient);
                processField.SetValue(null, previousProcess);
                portField.SetValue(null, previousPort);
                tokenField.SetValue(null, previousToken);
            }

            var exceptionWithInner = new GeminiUsageException(
                "synthetic",
                new InvalidOperationException("inner"));
            NotNull(exceptionWithInner.InnerException);
            Equal("Google Gemini", new GeminiUsageClient(
                new HttpClient(new StubHttpHandler((_, _, _) =>
                    throw new InvalidOperationException())),
                NoLocalGeminiSnapshot).DisplayName);
        }
        finally
        {
            RestoreEnvironment(environment);
            Directory.Delete(directory, recursive: true);
        }
    }

    public static async Task TestRemainingUiBranchesAsync()
    {
        var now = DateTimeOffset.Now;
        var disconnected = new ProviderStatus(
            "claude",
            "Claude Code",
            null,
            "Sign in required.",
            false,
            null,
            "claude",
            new Uri("https://example.com/account"));
        using (var table = new UsageLedger(
                   new[] { disconnected },
                   MetricDisplayMode.All,
                   QuotaDisplay.Used,
                   Array.Empty<UsageSample>())
               {
                   Width = 500,
               })
        {
            var actions = new List<ProviderCardAction>();
            table.ActionInvoked += (_, eventArgs) => actions.Add(eventArgs.Action);
            DrawControl(table);
            var copy = table.Actions.Single(action => action.Action == ProviderCardAction.SignIn).Bounds;
            var inside = new MouseEventArgs(MouseButtons.None, 0, copy.Left + 1, copy.Top + 1, 0);
            InvokeProtected(table, "OnMouseMove", inside);
            DrawControl(table);
            InvokeProtected(table, "OnMouseClick", new MouseEventArgs(MouseButtons.Left, 1, copy.Left + 1, copy.Top + 1, 0));
            Equal(ProviderCardAction.SignIn, actions.Single());
            InvokeProtected(table, "OnMouseClick", new MouseEventArgs(MouseButtons.Right, 1, copy.Left + 1, copy.Top + 1, 0));
            InvokeProtected(table, "OnMouseClick", new MouseEventArgs(MouseButtons.Left, 1, 1, 1, 0));
            Equal(1, actions.Count);
            InvokeProtected(table, "OnMouseMove", new MouseEventArgs(MouseButtons.None, 0, 1, 1, 0));
            InvokeProtected(table, "OnMouseLeave", EventArgs.Empty);
            InvokeProtected(table, "OnKeyDown", new KeyEventArgs(Keys.F2));
            False((bool)(InvokePrivate(table, "IsInputKey", Keys.Enter) ?? true));
            InvokeProtected(table, "OnGotFocus", EventArgs.Empty);
            True((bool)(InvokePrivate(table, "IsInputKey", Keys.Enter) ?? false));
            False((bool)(InvokePrivate(table, "IsInputKey", Keys.F2) ?? true));
            DrawControl(table);
            InvokeProtected(table, "OnLostFocus", EventArgs.Empty);
            False((bool)(InvokePrivate(table, "IsInputKey", Keys.Enter) ?? true));
            InvokeProtected(table, "OnDpiChangedAfterParent", EventArgs.Empty);
        }

        using (var tiny = new UsageLedger(
                   new[] { disconnected },
                   MetricDisplayMode.All,
                   QuotaDisplay.Used,
                   Array.Empty<UsageSample>())
               {
                   Size = new Size(30, 10),
               })
        {
            DrawControl(tiny);
        }

        var settings = new AppSettings
        {
            DashboardBounds = new[] { -10_000, -10_000, 650, 480 },
        };
        using var popup = new UsagePopupForm(settings)
        {
            Location = new Point(-10_000, -10_000),
        };
        var balanceSnapshot = new UsageSnapshot(
            "Balance",
            new[] { new UsageMetric("Credits", UsageMetricKind.Balance, null, RemainingText: "$3") },
            now,
            "codex",
            "Codex");
        var connected = new ProviderStatus(
            "codex",
            "Codex",
            balanceSnapshot,
            null,
            false,
            now,
            "codex login",
            new Uri("http://not-https.example"));
        using (var connectedTable = new UsageLedger(
                   new[] { connected, connected with { Error = "stale", LastUpdated = null } },
                   MetricDisplayMode.All,
                   QuotaDisplay.Used,
                   Array.Empty<UsageSample>())
               {
                   Width = 500,
               })
        {
            var actions = new List<ProviderCardAction>();
            connectedTable.ActionInvoked += (_, eventArgs) => actions.Add(eventArgs.Action);
            DrawControl(connectedTable);

            // The provider name links to its account page; a stale provider offers Retry, and
            // without a last-good time says only that it is stale.
            foreach (var target in connectedTable.Actions)
            {
                InvokeProtected(connectedTable, "OnMouseClick", new MouseEventArgs(
                    MouseButtons.Left,
                    1,
                    target.Bounds.Left + 1,
                    target.Bounds.Top + 1,
                    0));
            }

            Equal("OpenAccount|OpenAccount|Refresh", string.Join('|', actions));
            True(connectedTable.AccessibleDescription!.Contains("Codex, Stale", StringComparison.Ordinal));
        }

        popup.SetStates(new[] { connected, disconnected }, false, now, Array.Empty<UsageSample>());
        popup.SetMode(DashboardMode.Full);
        popup.SetMode(DashboardMode.Full);
        InvokePrivate(
            popup,
            "ShowDashboard",
            new Rectangle(-10_000, -10_000, 1_200, 900),
            false);
        Application.DoEvents();
        True(popup.Visible);

        var fitted = InvokePrivateStatic<Rectangle>(
            typeof(UsagePopupForm),
            "FitToWorkingArea",
            new Rectangle(-20_000, -20_000, 50, 50),
            new Rectangle(-10_000, -10_000, 1_000, 800));
        True(fitted.Width >= 460);
        True(fitted.Height >= 360);

        Theme.Apply(ThemeMode.Light, 72, 90);
        Application.DoEvents();
        InvokePrivate(
            popup,
            "OnCardActionInvoked",
            popup,
            new ProviderCardActionEventArgs(connected, ProviderCardAction.OpenAccount));
        InvokePrivate(
            popup,
            "OnCardActionInvoked",
            popup,
            new ProviderCardActionEventArgs(connected, ProviderCardAction.None));

        var loading = disconnected with
        {
            ProviderId = "gemini",
            ProviderName = "Google Gemini",
            IsLoading = true,
        };
        popup.SetStates(new[] { loading }, true, null, Array.Empty<UsageSample>());
        popup.SetMode(DashboardMode.Compact);
        popup.ShowNearTray(DashboardMode.Compact);
        Application.DoEvents();
        // Losing the focus closes the popup once the change of focus is over, not inside it, and
        // not at all when the popup was activated again in between.
        InvokeProtected(popup, "OnDeactivate", EventArgs.Empty);
        True(popup.Visible);
        Application.DoEvents();
        False(popup.Visible);
        popup.ShowNearTray(DashboardMode.Compact);
        Application.DoEvents();
        InvokeProtected(popup, "OnDeactivate", EventArgs.Empty);
        InvokeProtected(popup, "OnActivated", EventArgs.Empty);
        Application.DoEvents();
        True(popup.Visible);
        InvokeProtected(popup, "OnKeyDown", new KeyEventArgs(Keys.Escape));
        False(popup.Visible);

        popup.SetStates(Array.Empty<ProviderStatus>(), true, null, Array.Empty<UsageSample>());
        InvokePrivate(popup, "UpdateStatus");
        popup.SetStates(Array.Empty<ProviderStatus>(), false, null, Array.Empty<UsageSample>());
        InvokePrivate(popup, "UpdateStatus");
        Equal("No connected providers.", UsagePopupForm.HeadlineText(
            Array.Empty<ProviderStatus>(), false, QuotaDisplay.Used, Array.Empty<UsageSample>(), now));
        Equal("Checking your accounts…", UsagePopupForm.HeadlineText(
            Array.Empty<ProviderStatus>(), true, QuotaDisplay.Used, Array.Empty<UsageSample>(), now));
        Equal("No metered limits reported.", UsagePopupForm.HeadlineText(
            new[] { connected with { Snapshot = connected.Snapshot! with { Metrics = Array.Empty<UsageMetric>() } } },
            false,
            QuotaDisplay.Used,
            Array.Empty<UsageSample>(),
            now));

        popup.SetStates(new[] { connected, disconnected }, false, now, Array.Empty<UsageSample>());
        popup.SetMode(DashboardMode.Full);
        popup.ShowNearTray(DashboardMode.Full);
        Application.DoEvents();
        var timer = GetPrivateField<System.Windows.Forms.Timer>(popup, "_uiTickTimer");
        InvokePrivate(timer, "OnTick", EventArgs.Empty);
        popup.Hide();
        popup.SetMode(DashboardMode.Compact);
        popup.ShowNearTray(DashboardMode.Full);
        Application.DoEvents();

        var content = GetPrivateField<FlowLayoutPanel>(popup, "_content");
        var contentSize = content.Size;
        content.Size = new Size(10, Math.Max(10, content.Height));
        InvokePrivate(popup, "UpdateCardWidths");
        content.Size = contentSize;
        SetPrivateField(popup, "_updatingCardWidths", true);
        InvokePrivate(popup, "UpdateCardWidths");
        SetPrivateField(popup, "_updatingCardWidths", false);

        Equal(DashboardMode.Full, popup.Mode);
        popup.WindowState = FormWindowState.Maximized;
        popup.Close();
        False(popup.Visible);
        popup.CloseForExit();

        using (var centered = new UsagePopupForm(new AppSettings()))
        {
            centered.SetMode(DashboardMode.Full);
            centered.WindowState = FormWindowState.Minimized;
            InvokePrivate(
                centered,
                "ShowDashboard",
                new Rectangle(-8_000, -8_000, 1_000, 700),
                false);
            Application.DoEvents();
            Equal(FormWindowState.Normal, centered.WindowState);
            True(centered.Visible);
            centered.Hide();
            centered.WindowState = FormWindowState.Maximized;
            centered.SetMode(DashboardMode.Compact);
            centered.CloseForExit();
        }

        var disposedPopup = new UsagePopupForm(new AppSettings());
        disposedPopup.Dispose();
        InvokePrivate(disposedPopup, "OnThemeChanged", disposedPopup, EventArgs.Empty);

        var providerEntries = new[]
        {
            ("codex", "Codex"),
            ("claude", "Claude Code"),
        };
        var darkSettings = new AppSettings();
        using (var settingsForm = new SettingsForm(darkSettings, providerEntries))
        {
            var providers = GetPrivateField<CheckedListBox>(settingsForm, "_providers");
            providers.SelectedIndex = 0;
            InvokePrivate(settingsForm, "MoveSelected", -1);
            providers.SelectedIndex = 1;
            InvokePrivate(settingsForm, "MoveSelected", -1);
            InvokePrivate(settingsForm, "MoveSelected", 10);

            // Deleting history asks first, with No as the answer Enter gives, and deletes only on yes.
            var prompts = new List<SettingsPrompt>();
            var answer = false;
            settingsForm.Confirm = prompt =>
            {
                prompts.Add(prompt);
                return answer;
            };
            UsageHistoryStore.Append(new[] { new UsageSample(DateTimeOffset.UtcNow, "codex", "5-hour", 10) });
            var deleteHistory = Descendants(settingsForm)
                .OfType<Button>()
                .Single(button => button.Text == "Delete recorded history");
            InvokeProtected(deleteHistory, "OnClick", EventArgs.Empty);
            Equal(1, prompts.Count);
            True(prompts[0].DeclineIsDefault);
            Equal(PromptKind.Warning, prompts[0].Kind);
            True(UsageHistoryStore.Load(TimeSpan.FromDays(1)).Count > 0);
            answer = true;
            InvokeProtected(deleteHistory, "OnClick", EventArgs.Empty);
            Equal(0, UsageHistoryStore.Load(TimeSpan.FromDays(1)).Count);

            GetPrivateField<SegmentedControl>(settingsForm, "_theme").SelectedIndex = 1;
            Equal(ThemeMode.Dark, darkSettings.Theme);
        }

        var lightSettings = new AppSettings();
        using (var settingsForm = new SettingsForm(lightSettings, providerEntries))
        {
            GetPrivateField<SegmentedControl>(settingsForm, "_theme").SelectedIndex = 2;
            Equal(ThemeMode.Light, lightSettings.Theme);
        }

        var offeredRelease = new UpdateRelease(
            "v99.0.0",
            "99.0.0",
            new Uri("https://github.com/VladiKogan/UsageAI/releases/tag/v99.0.0"),
            null,
            null);
        var updateResults = new Queue<UpdateCheckResult>(new[]
        {
            new UpdateCheckResult(true, null),
            new UpdateCheckResult(false, null),
            new UpdateCheckResult(true, offeredRelease),
        });
        UpdateRelease? promptedRelease = null;
        var updateSettings = new AppSettings();
        using (var settingsForm = new SettingsForm(
                   updateSettings,
                   providerEntries,
                   _ => Task.FromResult(updateResults.Dequeue()),
                   release =>
                   {
                       promptedRelease = release;
                       return Task.CompletedTask;
                   }))
        {
            var version = Descendants(settingsForm)
                .OfType<Label>()
                .Single(label => label.Text == $"v{AppIdentity.Version}");
            Equal(Theme.Text, version.ForeColor);

            await InvokePrivateTaskAsync(settingsForm, "CheckForUpdatesAsync");
            var status = GetPrivateField<Label>(settingsForm, "_updateStatus");
            True(status.Text.Contains("up to date", StringComparison.Ordinal));
            Equal(Theme.Success, status.ForeColor);

            await InvokePrivateTaskAsync(settingsForm, "CheckForUpdatesAsync");
            True(status.Text.Contains("Couldn’t check", StringComparison.Ordinal));
            Equal(Theme.WarningText, status.ForeColor);

            await InvokePrivateTaskAsync(settingsForm, "CheckForUpdatesAsync");
            True(status.Text.Contains("99.0.0", StringComparison.Ordinal));
            Equal(offeredRelease, promptedRelease);
            NotNull(updateSettings.LastUpdateCheckUtc);
        }

        Theme.Apply(ThemeMode.Dark, 72, 90);
    }

    public static Task TestStalePresentationEdgesAsync()
    {
        var now = DateTimeOffset.Now;
        var snapshot = Snapshot("fixture", "Fixture", 64, now.AddHours(-3));
        var staleOne = new ProviderStatus(
            "fixture-one",
            "Fixture One",
            snapshot,
            "Temporary failure.",
            IsLoading: false,
            LastUpdated: now.AddHours(-3),
            SignInCommand: "fixture login",
            AccountUrl: new Uri("https://example.com/fixture-one"),
            LastAttemptedAt: now.AddMinutes(-5),
            NextRetryAt: now.AddHours(2));
        var staleTwo = staleOne with
        {
            ProviderId = "fixture-two",
            ProviderName = "Fixture Two",
            LastAttemptedAt = now.AddMinutes(-2),
        };

        Equal(
            "Checking all providers...",
            UsagePopupForm.RefreshSummary(new[] { staleOne }, true, now, now));
        Equal(
            "2 providers stale · checked 2 min ago",
            UsagePopupForm.RefreshSummary(new[] { staleOne, staleTwo }, false, now, now));
        Equal(
            "1 provider stale",
            UsagePopupForm.RefreshSummary(
                new[] { staleOne with { LastAttemptedAt = null } },
                false,
                now,
                now));
        Equal(
            "Checked 3 min ago",
            UsagePopupForm.RefreshSummary(Array.Empty<ProviderStatus>(), false, now.AddMinutes(-3), now));
        Equal(
            "Waiting for first refresh",
            UsagePopupForm.RefreshSummary(Array.Empty<ProviderStatus>(), false, null, now));
        Equal("retry in 1d", UsageFormatting.RetryCountdown(now.AddHours(25), now));
        Equal("retry in 2h", UsageFormatting.RetryCountdown(now.AddHours(2.5), now));

        // The dashboard row and the popup tile both say how old the values are and when the next
        // attempt is due.
        using var table = new UsageLedger(new[] { staleOne }, MetricDisplayMode.All, QuotaDisplay.Used, Array.Empty<UsageSample>());
        True(table.AccessibleDescription?.Contains("Last good", StringComparison.Ordinal) == true);
        True(table.AccessibleDescription?.Contains("retry in ", StringComparison.Ordinal) == true);
        using var tile = new ProviderTile(staleOne);
        True(tile.IndicatorText?.Contains("Next try: retry in ", StringComparison.Ordinal) == true);

        // A status-page incident leads the tile's indicator text (and so its accessible description),
        // with the stale explanation after it, and names it in the dashboard header.
        var reported = staleOne with { IncidentSummary = "Partial outage: Elevated errors", IncidentIsOutage = true };
        using var incidentTile = new ProviderTile(reported);
        True(incidentTile.IndicatorText!.StartsWith("Status page: Partial outage: Elevated errors\n", StringComparison.Ordinal));
        True(incidentTile.IndicatorText.Contains("Next try: retry in ", StringComparison.Ordinal));
        True(incidentTile.AccessibleDescription?.Contains("Status page: Partial outage", StringComparison.Ordinal) == true);
        var healthy = Snapshot("codex", "Codex", 30, now);
        using var healthyTile = new ProviderTile(new ProviderStatus("codex", "Codex", healthy, null, false, now)
        {
            IncidentSummary = "Degraded: Codex tasks are slow",
        });
        Equal("Status page: Degraded: Codex tasks are slow", healthyTile.IndicatorText);
        using var incidentTable = new UsageLedger(new[] { reported }, MetricDisplayMode.All, QuotaDisplay.Used, Array.Empty<UsageSample>());
        True(incidentTable.AccessibleDescription?.Contains("Partial outage: Elevated errors · stale", StringComparison.Ordinal) == true);
        return Task.CompletedTask;
    }

    public static Task TestLimitedReadStreamBranchesAsync()
    {
        var limitedType = typeof(SecureHttp).GetNestedType(
            "LimitedReadStream",
            BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("LimitedReadStream was not found.");
        using (var inner = new MemoryStream(Encoding.UTF8.GetBytes("abcd")))
        using (var limited = (Stream)(Activator.CreateInstance(
                   limitedType,
                   BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                   binder: null,
                   args: new object[] { inner, 8L },
                   culture: null)
               ?? throw new InvalidOperationException("Could not create LimitedReadStream.")))
        {
            True(limited.CanRead);
            False(limited.CanSeek);
            False(limited.CanWrite);
            Throws<NotSupportedException>(() => _ = limited.Length);
            Throws<NotSupportedException>(() => _ = limited.Position);
            Throws<NotSupportedException>(() => limited.Position = 0);
            var bytes = new byte[2];
            Equal(2, limited.Read(bytes, 0, bytes.Length));
            Equal(2, limited.Read(bytes.AsSpan()));
            Throws<NotSupportedException>(limited.Flush);
            Throws<NotSupportedException>(() => limited.Seek(0, SeekOrigin.Begin));
            Throws<NotSupportedException>(() => limited.SetLength(0));
            Throws<NotSupportedException>(() => limited.Write(bytes, 0, bytes.Length));
        }

        using (var inner = new MemoryStream(Encoding.UTF8.GetBytes("abcd")))
        using (var limited = (Stream)(Activator.CreateInstance(
                   limitedType,
                   BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                   binder: null,
                   args: new object[] { inner, 3L },
                   culture: null)
               ?? throw new InvalidOperationException("Could not create LimitedReadStream.")))
        {
            var bytes = new byte[4];
            Throws<InvalidDataException>(() => limited.ReadExactly(bytes));
        }

        return Task.CompletedTask;
    }

    public static Task TestCredentialFileBranchesAsync()
    {
        var directory = Path.Combine(AppPaths.DataDirectory, $"low-level-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var credential = Path.Combine(directory, "credential.json");
            File.WriteAllText(credential, "original");
            Throws<IOException>(() => SecureLocalFile.ReplaceTextPreservingMetadata(
                credential,
                "different",
                "replacement"));
            Equal("original", File.ReadAllText(credential));

            var utf8 = InvokePrivateStatic<string>(
                typeof(WindowsCredentialReader),
                "DecodePassword",
                Encoding.UTF8.GetBytes("plain\0"));
            Equal("plain", utf8);
            var utf16 = InvokePrivateStatic<string>(
                typeof(WindowsCredentialReader),
                "DecodePassword",
                Encoding.Unicode.GetBytes("wide\0"));
            Equal("wide", utf16);
            Equal(
                0,
                WindowsCredentialReader.FindGenericPasswords(
                    $"UsageAI-nonexistent-{Guid.NewGuid():N}").Count);
            Equal(
                0,
                WindowsCredentialReader.FindKeyringPasswords(
                    $"UsageAI-nonexistent-{Guid.NewGuid():N}").Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        return Task.CompletedTask;
    }

    public static async Task TestProcessAndMessageBranchesAsync()
    {
        var commandProcessor = Environment.GetEnvironmentVariable("COMSPEC")
            ?? Path.Combine(Environment.SystemDirectory, "cmd.exe");
        using (var active = Process.Start(new ProcessStartInfo
               {
                   FileName = commandProcessor,
                   UseShellExecute = false,
                   CreateNoWindow = true,
                   ArgumentList = { "/c", "ping", "127.0.0.1", "-n", "30" },
               }) ?? throw new InvalidOperationException("Could not start the kill fixture."))
        {
            ProcessSecurity.TryKill(active);
            await active.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            True(active.HasExited);
        }

        using (var window = new MessageWindow())
        {
            var showCount = 0;
            var hotkeyCount = 0;
            window.ShowRequested += (_, _) => showCount++;
            window.HotkeyPressed += (_, _) => hotkeyCount++;
            window.UnregisterHotkey();
            InvokeWindowMessage(window, SingleInstance.ShowMessage, IntPtr.Zero);
            InvokeWindowMessage(window, 0x0312, new IntPtr(0x0A51));
            Equal(1, showCount);
            Equal(1, hotkeyCount);
        }
    }

    private static UsageSample[] ForecastSamples(
        DateTimeOffset now,
        int first,
        int second,
        int third,
        TimeSpan interval) =>
        new[]
        {
            new UsageSample(now - interval - interval, "codex", "Session:Session", first),
            new UsageSample(now - interval, "codex", "Session:Session", second),
            new UsageSample(now, "codex", "Session:Session", third),
        };

    private static UsageSnapshot Snapshot(
        string providerId,
        string providerName,
        int usedPercent,
        DateTimeOffset fetchedAt) =>
        new(
            "Test",
            new[]
            {
                new UsageMetric(
                    "Session",
                    UsageMetricKind.Session,
                    usedPercent,
                    fetchedAt.AddHours(2),
                    300),
            },
            fetchedAt,
            providerId,
            providerName);

    private static StubHttpHandler GeminiHandler(HttpStatusCode quotaStatus) =>
        new((request, _, _) =>
        {
            if (request.RequestUri!.AbsoluteUri.Contains("loadCodeAssist", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(
                    HttpStatusCode.OK,
                    """{"paidTier":{"name":"Gemini Code Assist Pro"}}"""));
            }

            var response = quotaStatus == HttpStatusCode.OK
                ? JsonResponse(
                    HttpStatusCode.OK,
                    """{"buckets":[{"modelId":"gemini-pro","remainingFraction":0.8}]}""")
                : new HttpResponseMessage(quotaStatus);
            if (quotaStatus == HttpStatusCode.TooManyRequests)
            {
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(29));
            }

            return Task.FromResult(response);
        });

    private static Task<UsageSnapshot?> NoLocalGeminiSnapshot(CancellationToken cancellationToken) =>
        Task.FromResult<UsageSnapshot?>(null);

    private static void WriteGeminiCredentials(
        string directory,
        string accessToken,
        string? refreshToken,
        DateTimeOffset expiresAt)
    {
        var refreshProperty = refreshToken is null
            ? string.Empty
            : $",\"refresh_token\":\"{refreshToken}\"";
        File.WriteAllText(
            Path.Combine(directory, "oauth_creds.json"),
            $$"""{"access_token":"{{accessToken}}"{{refreshProperty}},"expiry_date":{{expiresAt.ToUnixTimeMilliseconds()}}}""");
    }

    private static HttpResponseMessage JsonResponse(
        HttpStatusCode statusCode,
        string json,
        string mediaType = "application/json") =>
        new(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, mediaType),
        };

    private static HttpResponseMessage BinaryResponse(byte[] contents) =>
        new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(contents),
        };

    private static HttpResponseMessage RedirectResponse(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location);
        return response;
    }

    private static Dictionary<string, string?> SaveEnvironment(params string[] names) =>
        names.ToDictionary(name => name, Environment.GetEnvironmentVariable, StringComparer.Ordinal);

    private static void RestoreEnvironment(IReadOnlyDictionary<string, string?> values)
    {
        foreach (var (name, value) in values)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    public static Task TestDashboardMetricModeUiAsync()
    {
        var now = DateTimeOffset.Now;
        var metrics = new UsageMetric[]
        {
            new("Credits", UsageMetricKind.Balance, null, RemainingText: "$7"),
            new("Session lower", UsageMetricKind.Session, 30, now.AddHours(1)),
            new("Rolling", UsageMetricKind.Rolling, 81, now.AddDays(2)),
            new("Session highest", UsageMetricKind.Session, 74, now.AddHours(2)),
            new("Monthly unlimited", UsageMetricKind.Monthly, 100, IsUnlimited: true),
            new("Monthly", UsageMetricKind.Monthly, 62, now.AddDays(8)),
        };
        var snapshot = new UsageSnapshot("Pro", metrics, now, "gemini", "Google Gemini");
        var status = new ProviderStatus("gemini", "Google Gemini", snapshot, null, false);
        var settings = new AppSettings
        {
            MetricDisplayMode = MetricDisplayMode.ImportantOnly,
            GlobalHotkeyEnabled = false,
        };

        using var popup = new UsagePopupForm(settings, 96);
        popup.StartPosition = FormStartPosition.Manual;
        popup.Location = new Point(-10_000, -10_000);
        popup.SetStates(new[] { status }, false, now, Array.Empty<UsageSample>());
        popup.Show();
        Application.DoEvents();
        var modeControl = GetPrivateField<SegmentedControl>(popup, "_metricMode");
        False(modeControl.Visible);
        var content = GetPrivateField<FlowLayoutPanel>(popup, "_content");
        // The popup picks its rings itself — the busiest session, then rolling limit — and the
        // dashboard's row filter never reaches it.
        var compactTile = content.Controls.OfType<ProviderTile>().Single();
        Equal("Session highest|Rolling", string.Join('|', compactTile.Rings!.Rings.Select(metric => metric.Name)));

        // The dashboard's filter is a segmented control in its header; switching it re-filters
        // the table, saves the choice, and never touches the snapshot itself.
        popup.SetMode(DashboardMode.Full);
        True(modeControl.Visible);
        Equal("All|Metered|Important", string.Join('|', modeControl.Options));
        Equal(2, modeControl.SelectedIndex);
        static string Names(FlowLayoutPanel host) => string.Join('|', host.Controls
            .OfType<UsageLedger>()
            .Single()
            .Rows
            .Where(row => row.Kind == UsageLedger.RowKind.Metric)
            .Select(row => row.Metric!.Name));
        Equal("Session highest|Rolling|Monthly", Names(content));
        Equal(6, snapshot.Metrics.Count);
        True(ReferenceEquals(metrics, snapshot.Metrics));

        modeControl.SelectedIndex = 1;
        Equal(MetricDisplayMode.MeteredOnly, settings.MetricDisplayMode);
        Equal("Session lower|Rolling|Session highest|Monthly", Names(content));
        Equal(MetricDisplayMode.MeteredOnly, AppSettings.Load().MetricDisplayMode);

        // Arrow keys, Home and End move the selection; a click picks a segment.
        InvokeProtected(modeControl, "OnKeyDown", new KeyEventArgs(Keys.Right));
        Equal(2, modeControl.SelectedIndex);
        InvokeProtected(modeControl, "OnKeyDown", new KeyEventArgs(Keys.Right));
        Equal(2, modeControl.SelectedIndex);
        InvokeProtected(modeControl, "OnKeyDown", new KeyEventArgs(Keys.Home));
        Equal(0, modeControl.SelectedIndex);
        InvokeProtected(modeControl, "OnKeyDown", new KeyEventArgs(Keys.End));
        Equal(2, modeControl.SelectedIndex);
        InvokeProtected(modeControl, "OnKeyDown", new KeyEventArgs(Keys.Left));
        Equal(1, modeControl.SelectedIndex);
        True((bool)(InvokePrivate(modeControl, "IsInputKey", Keys.Left) ?? false));
        False((bool)(InvokePrivate(modeControl, "IsInputKey", Keys.F2) ?? true));
        var first = modeControl.SegmentBounds(0);
        InvokeProtected(modeControl, "OnMouseMove", new MouseEventArgs(MouseButtons.None, 0, first.Left + 2, first.Top + 2, 0));
        DrawControl(modeControl);
        InvokeProtected(modeControl, "OnMouseDown", new MouseEventArgs(MouseButtons.Right, 1, first.Left + 2, first.Top + 2, 0));
        Equal(1, modeControl.SelectedIndex);
        InvokeProtected(modeControl, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, first.Left + 2, first.Top + 2, 0));
        Equal(0, modeControl.SelectedIndex);
        Equal(MetricDisplayMode.All, settings.MetricDisplayMode);
        InvokeProtected(modeControl, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, -5, -5, 0));
        Equal(0, modeControl.SelectedIndex);
        InvokeProtected(modeControl, "OnMouseLeave", EventArgs.Empty);
        InvokeProtected(modeControl, "OnGotFocus", EventArgs.Empty);
        InvokeProtected(modeControl, "OnLostFocus", EventArgs.Empty);
        InvokeProtected(modeControl, "OnDpiChangedAfterParent", EventArgs.Empty);
        True(modeControl.PreferredWidth > 0);
        True(modeControl.AccessibleDescription!.StartsWith("All selected, 1 of 3", StringComparison.Ordinal));
        modeControl.Enabled = false;
        DrawControl(modeControl);
        modeControl.Enabled = true;
        Theme.SetHighContrastProbe(static () => true);
        try
        {
            Theme.Apply(ThemeMode.Dark, 72, 90);
            DrawControl(modeControl);
        }
        finally
        {
            Theme.SetHighContrastProbe(null);
            Theme.Apply(ThemeMode.Dark, 72, 90);
        }

        using (var single = new SegmentedControl(SingleSegment, 5))
        {
            Equal(0, single.SelectedIndex);
        }

        Throws<ArgumentException>(() =>
        {
            using var none = new SegmentedControl(Array.Empty<string>());
        });

        popup.SetMode(DashboardMode.Compact);
        False(modeControl.Visible);
        Equal("Session highest|Rolling", string.Join('|',
            content.Controls.OfType<ProviderTile>().Single().Rings!.Rings.Select(metric => metric.Name)));

        var balanceSnapshot = snapshot with { Metrics = new[] { metrics[0] } };
        var balanceStatus = status with { Snapshot = balanceSnapshot };
        using var emptyTable = new UsageLedger(
            new[] { balanceStatus },
            MetricDisplayMode.MeteredOnly,
            QuotaDisplay.Used,
            Array.Empty<UsageSample>(),
            96)
        {
            Width = 520,
        };
        Equal(0, emptyTable.Rows.Count(row => row.Kind == UsageLedger.RowKind.Metric));
        True(emptyTable.AccessibleDescription!.Contains("No metered limits reported", StringComparison.Ordinal));
        DrawControl(emptyTable);

        // The themed dropdown Settings uses paints its own field and list items.
        using (var combo = new ThemedComboBox { Width = 160 })
        {
            combo.Items.AddRange(new object[] { "Automatic", "Codex" });
            combo.SelectedIndex = 0;
            Equal(DrawMode.OwnerDrawFixed, combo.DrawMode);
            using (var pickerBitmap = new Bitmap(combo.Width, combo.Height))
            {
                combo.CreateControl();
                combo.DrawToBitmap(pickerBitmap, combo.ClientRectangle);
                False(pickerBitmap.GetPixel(combo.Width - 4, 4).ToArgb() == Color.White.ToArgb());
            }

            InvokeProtected(combo, "OnMouseEnter", EventArgs.Empty);
            InvokeProtected(combo, "OnMouseLeave", EventArgs.Empty);
            InvokeProtected(combo, "OnGotFocus", EventArgs.Empty);
            InvokeProtected(combo, "OnLostFocus", EventArgs.Empty);
            InvokeProtected(combo, "OnDropDown", EventArgs.Empty);
            InvokeProtected(combo, "OnDropDownClosed", EventArgs.Empty);
            InvokeProtected(combo, "OnDpiChangedAfterParent", EventArgs.Empty);
            using var itemBitmap = new Bitmap(180, 30);
            using var itemGraphics = Graphics.FromImage(itemBitmap);
            InvokeProtected(combo, "OnDrawItem", new DrawItemEventArgs(itemGraphics, combo.Font, new Rectangle(0, 0, 180, 30), 0, DrawItemState.Selected | DrawItemState.Focus));
            combo.Enabled = false;
            InvokeProtected(combo, "OnDrawItem", new DrawItemEventArgs(itemGraphics, combo.Font, new Rectangle(0, 0, 180, 30), 0, DrawItemState.ComboBoxEdit));
            InvokeProtected(combo, "OnDrawItem", new DrawItemEventArgs(itemGraphics, combo.Font, Rectangle.Empty, -1, DrawItemState.None));
        }

        var settingsCopy = new AppSettings();
        using var dialog = new SettingsForm(
            settingsCopy,
            new[] { ("gemini", "Google Gemini") },
            _ => Task.FromResult(new UpdateCheckResult(true, null)),
            _ => Task.CompletedTask,
            96);
        var settingsMode = GetPrivateField<SegmentedControl>(dialog, "_metricDisplayMode");
        Equal(0, settingsMode.SelectedIndex);
        settingsMode.SelectedIndex = 2;
        Equal(MetricDisplayMode.ImportantOnly, settingsCopy.MetricDisplayMode);

        AppPaths.WriteAllTextAtomic(
            AppPaths.SettingsFile,
            """{"RefreshIntervalMinutes":12,"MetricDisplayMode":999}""");
        var numericInvalid = AppSettings.Load();
        Equal(12, numericInvalid.RefreshIntervalMinutes);
        Equal(MetricDisplayMode.All, numericInvalid.MetricDisplayMode);
        AppPaths.WriteAllTextAtomic(
            AppPaths.SettingsFile,
            """{"RefreshIntervalMinutes":12,"MetricDisplayMode":"future"}""");
        var stringInvalid = AppSettings.Load();
        Equal(5, stringInvalid.RefreshIntervalMinutes);
        Equal(MetricDisplayMode.All, stringInvalid.MetricDisplayMode);
        popup.Hide();
        return Task.CompletedTask;
    }

    public static Task TestReleaseNotesBoundariesAsync()
    {
        var manyBullets = new StringBuilder("## [2.0.0] - 2026-09-15\n### Added\n");
        for (var index = 0; index < 40; index++)
        {
            manyBullets.AppendLine(CultureInfo.InvariantCulture, $"- Bullet {index}");
        }
        var cappedBullets = ReleaseNotes.Parse(manyBullets.ToString());
        Equal(32, cappedBullets.Single().Sections.Single().Bullets.Count);

        var manyVersions = new StringBuilder();
        for (var index = 0; index < 140; index++)
        {
            manyVersions.AppendLine(CultureInfo.InvariantCulture, $"## [{index + 1}.0.0] - 2026-09-15");
            manyVersions.AppendLine("### Fixed");
            manyVersions.AppendLine("- Bounded entry");
        }
        Equal(128, ReleaseNotes.Parse(manyVersions.ToString()).Count);
        Equal(0, ReleaseNotes.LoadBundled(typeof(string).Assembly).Count);
        Equal(0, ReleaseNotes.Parse("## [not-a-version]\n### Added\n- ignored").Count);
        Equal(0, ReleaseNotes.Parse("## [1.0.0] unexpected\n### Added\n- ignored").Count);

        var longBullet = ReleaseNotes.Parse(
            "## [1.0.0]\n### Added\n- " + new string('x', 2_000));
        Equal(1_000, longBullet.Single().Sections.Single().Bullets.Single().Length);

        var literal = ReleaseNotes.Parse("""
            ## [3.0.0] - 2026-09-15
            ### Security
            - Keep <b>literal HTML</b> and **Markdown** as text.
            """);
        Equal("2026-09-15", literal.Single().Date!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var summary = new WhatsNewSummary(literal, "3.0.0", 0);
        using (var rendered = new WhatsNewForm(summary, 96)
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-10_000, -10_000),
        })
        {
            rendered.Show();
            Application.DoEvents();
            var document = GetPrivateField<RichTextBox>(rendered, "_content").Text;
            // Angle brackets are never markup here, so the HTML survives verbatim.
            True(document.Contains("<b>literal HTML</b>", StringComparison.Ordinal));
            True(document.Contains("Security", StringComparison.Ordinal));
            False(document.Contains("SECURITY", StringComparison.Ordinal));
            True(document.Contains("UsageAI 3.0.0", StringComparison.Ordinal));
            // The strong delimiters become a bold face, so the word is left without them.
            True(document.Contains("and Markdown as text.", StringComparison.Ordinal));
            False(document.Contains("**", StringComparison.Ordinal));
            rendered.Hide();
        }

        Equal(0, ReleaseNotes.SplitInline(string.Empty).Count);
        var spans = ReleaseNotes.SplitInline("run `codex.cmd` then **stop**.");
        Equal(5, spans.Count);
        Equal(ReleaseNoteRunStyle.Normal, spans[0].Style);
        Equal("run ", spans[0].Text);
        Equal(ReleaseNoteRunStyle.Code, spans[1].Style);
        Equal("codex.cmd", spans[1].Text);
        Equal(ReleaseNoteRunStyle.Strong, spans[3].Style);
        Equal("stop", spans[3].Text);
        Equal(".", spans[4].Text);
        foreach (var unmatched in new[] { "unpaired ` tick", "empty `` and ****", "a * b ** c" })
        {
            var literalOnly = ReleaseNotes.SplitInline(unmatched);
            Equal(1, literalOnly.Count);
            Equal(unmatched, literalOnly[0].Text);
            Equal(ReleaseNoteRunStyle.Normal, literalOnly[0].Style);
        }

        var manySkipped = ReleaseNotes.ForUpgrade(
            ReleaseNotes.Parse(string.Join(
                Environment.NewLine,
                Enumerable.Range(1, 6).SelectMany(major => new[]
                {
                    $"## [{major}.0.0] - 2026-09-15",
                    "### Added",
                    $"- Entry {major}",
                }))),
            "6.0.0",
            new Version(1, 0, 0));
        Equal(3, manySkipped.Releases.Count);
        Equal(2, manySkipped.SkippedCount);
        True(manySkipped.HasOlderSkipped);

        var invalidCurrent = ReleaseNotes.ForUpgrade(literal, "invalid", previousVersion: null);
        Equal(0, invalidCurrent.Releases.Count);
        var invalidSettings = new AppSettings { LastRunVersion = "1.0.0" };
        Null(UpgradeNotice.Create(invalidSettings, true, "invalid", literal).Pending);
        Equal("1.0.0", invalidSettings.LastRunVersion);

        var longVersion = new AppSettings { LastRunVersion = new string('1', 64) };
        longVersion.Save();
        Equal(string.Empty, longVersion.LastRunVersion);
        var notice = UpgradeNotice.Create(new AppSettings(), true, "3.0.0", literal);
        NotNull(notice.Pending);
        notice.MarkDisplayed("3.0.0");
        notice.MarkDisplayed("4.0.0");
        Equal("3.0.0", AppSettings.Load().LastRunVersion);
        return Task.CompletedTask;
    }

    /// <summary>
    /// The window shows one sentence per change, so the parser has to find the end of that sentence
    /// without cutting a version number, a file name, an abbreviation, or a code span in half.
    /// </summary>
    public static Task TestReleaseNoteSummariesAsync()
    {
        Equal(string.Empty, ReleaseNotes.Summarize(string.Empty));
        Equal("A headline.", ReleaseNotes.Summarize("A headline. The paragraph behind it explains."));
        Equal("Does it?", ReleaseNotes.Summarize("Does it? Yes, since 0.9.0."));
        Equal("Ends the bullet", ReleaseNotes.Summarize("Ends the bullet"));
        // A version's dot is followed by a digit, and a file name's by a lower-case letter.
        Equal(
            "Upgrading from 0.12.0 rewrites settings.json in place.",
            ReleaseNotes.Summarize("Upgrading from 0.12.0 rewrites settings.json in place. More follows."));
        Equal(
            "Some providers, e.g. Gemini, need a hub.",
            ReleaseNotes.Summarize("Some providers, e.g. Gemini, need a hub. The hub answers over loopback."));
        Equal(
            "Run `codex.cmd -p /usage` first.",
            ReleaseNotes.Summarize("Run `codex.cmd -p /usage` first. Never `codex.ps1`."));
        // Markup closing after the stop stays paired with the text it wraps.
        Equal("**Start with Windows** moved.", ReleaseNotes.Summarize("**Start with Windows** moved. It is saved."));
        Equal("It is **done.**", ReleaseNotes.Summarize("It is **done.** The rest is detail."));
        // An unclosed code span has no end to skip to, so the bullet is left whole.
        Equal("An unclosed ` span. Stays whole.", ReleaseNotes.Summarize("An unclosed ` span. Stays whole."));

        var summarised = ReleaseNotes.Parse("""
            ## [4.0.0] - 2026-09-20
            ### Changed
            - The headline sentence. The paragraph behind it is
              the record, and it is not shown in the window.
            """);
        Equal("The headline sentence.", summarised.Single().Sections.Single().Bullets.Single());

        // Every bullet the window can reach has to read as a headline on its own. Only the three
        // newest releases are ever shown, and entries older than that predate the convention.
        foreach (var bullet in ReleaseNotes.LoadBundled()
            .OrderByDescending(release => release.Version)
            .Take(3)
            .SelectMany(release => release.Sections)
            .SelectMany(section => section.Bullets))
        {
            if (bullet.Length > 220)
            {
                throw new InvalidOperationException(
                    $"Changelog bullet opens with {bullet.Length} characters: {bullet}");
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// A provider update posted to the UI thread just before the context is disposed — the app
    /// exiting mid-refresh — is dropped instead of reaching the disposed tray icon, which threw
    /// a NullReferenceException from NotifyIcon.UpdateIcon.
    /// </summary>
    public static Task TestUpdateAfterDisposeIsDroppedAsync()
    {
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var client = new QueueUsageClient("codex", "Codex");
        client.Enqueue(Snapshot("codex", "Codex", 20, DateTimeOffset.Now));
        var context = new UsageApplicationContext(
            new[] { client },
            new AppSettings { GlobalHotkeyEnabled = false, LastRunVersion = AppIdentity.Version },
            showTrayIcon: false,
            enableAutomaticUpdateChecks: false,
            profileExisted: true);

        // From another thread the update is posted, not run, so it lands after Dispose.
        Task.Run(() => InvokePrivate(context, "OnServiceUpdated", null, EventArgs.Empty)).Wait();
        Task.Run(() => InvokePrivate(context, "OnAlertsRaised", null, new UsageAlertEventArgs(Array.Empty<UsageAlert>()))).Wait();
        context.Dispose();
        Application.DoEvents();
        return Task.CompletedTask;
    }

    public static Task TestWhatsNewLifecycleAsync()
    {
        if (File.Exists(AppPaths.SettingsFile))
        {
            File.Delete(AppPaths.SettingsFile);
        }

        var now = DateTimeOffset.Now;
        var client = new QueueUsageClient("codex", "Codex");
        client.Enqueue(Snapshot("codex", "Codex", 25, now));
        var settings = new AppSettings { GlobalHotkeyEnabled = false };
        using var context = new UsageApplicationContext(
            new[] { client },
            settings,
            showTrayIcon: false,
            enableAutomaticUpdateChecks: false,
            profileExisted: true);
        Equal(0, Application.OpenForms.OfType<WhatsNewForm>().Count());
        Null(settings.LastRunVersion);

        var seen = new HashSet<Form>();
        using var closer = new System.Windows.Forms.Timer { Interval = 10 };
        closer.Tick += (_, _) =>
        {
            foreach (var form in Application.OpenForms.OfType<WhatsNewForm>().ToArray())
            {
                seen.Add(form);
                form.Close();
            }
        };
        closer.Start();
        InvokePrivate(context, "ToggleCompactPopup");
        closer.Stop();
        Equal(1, seen.Count);
        Equal(AppIdentity.Version, settings.LastRunVersion);
        Null(GetPrivateField<UpgradeNotice>(context, "_upgradeNotice").Pending);

        InvokePrivate(context, "ToggleCompactPopup");
        Equal(1, seen.Count);

        using (var dialog = new SettingsForm(settings, new[] { ("codex", "Codex") }))
        {
            dialog.StartPosition = FormStartPosition.Manual;
            dialog.Location = new Point(-10_000, -10_000);
            dialog.Show();
            dialog.ShowSection("About");
            Application.DoEvents();
            var whatsNew = Descendants(dialog).OfType<Button>().Single(button => button.Text == "What's new");
            closer.Start();
            whatsNew.PerformClick();
            closer.Stop();
            Equal(2, seen.Count);
            Equal(AppIdentity.Version, settings.LastRunVersion);
            dialog.Hide();
        }

        var cleanClient = new QueueUsageClient("codex", "Codex");
        cleanClient.Enqueue(Snapshot("codex", "Codex", 20, now));
        var cleanSettings = new AppSettings { GlobalHotkeyEnabled = false };
        using var cleanContext = new UsageApplicationContext(
            new[] { cleanClient },
            cleanSettings,
            showTrayIcon: false,
            enableAutomaticUpdateChecks: false,
            profileExisted: false);
        Null(GetPrivateField<UpgradeNotice>(cleanContext, "_upgradeNotice").Pending);
        Equal(AppIdentity.Version, cleanSettings.LastRunVersion);
        return Task.CompletedTask;
    }

    public static Task TestRuntimeHighContrastAsync()
    {
        var highContrast = false;
        Theme.SetHighContrastProbe(() => highContrast);
        try
        {
            Theme.Apply(ThemeMode.Light, 72, 90);
            var settings = new AppSettings { GlobalHotkeyEnabled = false };
            using var popup = new UsagePopupForm(settings, 96);
            using var dialog = new SettingsForm(settings, new[] { ("codex", "Codex") });
            using var whatsNew = new WhatsNewForm(
                new WhatsNewSummary(Array.Empty<ReleaseNotesVersion>(), AppIdentity.Version, 0),
                96);

            highContrast = true;
            Theme.Reapply(ThemeMode.Light);
            True(Theme.IsHighContrast);
            Equal(SystemColors.Window, popup.BackColor);
            Equal(SystemColors.Window, dialog.BackColor);
            Equal(SystemColors.Window, whatsNew.BackColor);
            Equal(SystemColors.Control, GetPrivateField<ComboBox>(dialog, "_trayProvider").BackColor);
            Equal(SystemColors.Window, GetPrivateField<SegmentedControl>(dialog, "_theme").BackColor);
            Equal(SystemColors.Window, GetPrivateField<RichTextBox>(whatsNew, "_content").BackColor);
            Equal(SystemColors.Highlight, GetPrivateField<Button>(whatsNew, "_close").BackColor);
            Equal(SystemColors.HighlightText, GetPrivateField<Button>(whatsNew, "_close").ForeColor);
            Equal(SystemColors.WindowText, Theme.ForUsage(95));
            Equal(SystemColors.WindowText, Theme.ForProvider("gemini"));
            Equal(Color.Red, Theme.Blend(Color.Red, Color.Blue, 0.5));

            using var icon = TrayIconFactory.Create(92, size: 24, identityColor: Theme.Gemini);
            using var iconBitmap = icon.ToBitmap();
            True(iconBitmap.Width == 24 && iconBitmap.Height == 24);
            DrawControl(popup);
            DrawControl(dialog);
            DrawControl(whatsNew);

            var contextClient = new QueueUsageClient("codex", "Codex");
            contextClient.Enqueue(Snapshot("codex", "Codex", 20, DateTimeOffset.Now));
            using var context = new UsageApplicationContext(
                new[] { contextClient },
                new AppSettings { GlobalHotkeyEnabled = false, LastRunVersion = AppIdentity.Version },
                showTrayIcon: false,
                enableAutomaticUpdateChecks: false,
                profileExisted: true);
            var menu = GetPrivateField<ContextMenuStrip>(context, "_menu");
            True(menu.Renderer is ToolStripSystemRenderer);

            highContrast = false;
            InvokePrivate(
                context,
                "OnUserPreferenceChanged",
                new object(),
                new UserPreferenceChangedEventArgs(UserPreferenceCategory.Accessibility));
            False(Theme.IsHighContrast);
            True(menu.Renderer is ToolStripProfessionalRenderer);
            Equal(Theme.Night, popup.BackColor);
            Equal(Theme.Night, dialog.BackColor);
            Equal(Theme.Night, whatsNew.BackColor);
        }
        finally
        {
            Theme.SetHighContrastProbe(null);
            Theme.Apply(ThemeMode.Dark, 72, 90);
        }
        return Task.CompletedTask;
    }

    public static Task TestExtremeDpiGeometryAsync()
    {
        Equal(96, InvokePrivateStatic<int>(
            typeof(PreviewRenderer),
            "ResolveDpi",
            (object)PreviewDpi96Args));
        Equal(192, InvokePrivateStatic<int>(
            typeof(PreviewRenderer),
            "ResolveDpi",
            (object)PreviewDpi192Args));
        Equal(288, InvokePrivateStatic<int>(
            typeof(PreviewRenderer),
            "ResolveDpi",
            (object)PreviewDpi288Args));
        Equal(192, InvokePrivateStatic<int>(
            typeof(PreviewRenderer),
            "ResolveDpi",
            (object)PreviewDpiInvalidArgs));

        var now = DateTimeOffset.Now;
        var snapshot = new UsageSnapshot(
            "A long representative provider plan",
            new UsageMetric[]
            {
                new("Session limit with a long label", UsageMetricKind.Session, 85, now.AddHours(2)),
                new("Monthly", UsageMetricKind.Monthly, 45, now.AddDays(10)),
            },
            now,
            "codex",
            "Codex");
        var status = new ProviderStatus("codex", "Codex", snapshot, null, false);
        var previousCardHeight = 0;

        foreach (var dpi in new[] { 96, 192, 288 })
        {
            var scale = new LayoutScale(dpi);
            using var table = new UsageLedger(new[] { status }, MetricDisplayMode.All, QuotaDisplay.Used, Array.Empty<UsageSample>(), dpi)
            {
                Width = scale[520],
            };
            Equal(scale[32] + scale[46] + 2 * scale[40], table.NaturalHeight);
            True(table.NaturalHeight > previousCardHeight);
            previousCardHeight = table.NaturalHeight;
            DrawControl(table);

            // The sign-in action lands inside the table at every scale, where a click can reach it.
            var disconnected = new ProviderStatus(
                "claude",
                "Claude Code",
                null,
                "Sign in required",
                false,
                SignInCommand: "claude");
            using var actionTable = new UsageLedger(new[] { disconnected }, MetricDisplayMode.All, QuotaDisplay.Used, Array.Empty<UsageSample>(), dpi)
            {
                Width = scale[520],
            };
            DrawControl(actionTable);
            var actionBounds = actionTable.Actions.Single(action => action.Action == ProviderCardAction.SignIn).Bounds;
            True(actionBounds.Width > 0 && actionBounds.Height > 0);
            True(actionTable.ClientRectangle.Contains(actionBounds));

            using var popup = new UsagePopupForm(new AppSettings(), dpi)
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-10_000, -10_000),
            };
            popup.SetMode(DashboardMode.Full);
            popup.SetStates(new[] { status }, false, now, Array.Empty<UsageSample>());
            var popupArea = new Rectangle(0, 0, 1024, 768);
            InvokePrivate(popup, "ShowDashboard", popupArea, false);
            Application.DoEvents();
            True(popup.Width <= popupArea.Width && popup.Height <= popupArea.Height);
            AssertVisibleActionsInBounds(popup);
            DrawControl(popup);
            popup.Hide();

            using var settings = new SettingsForm(
                new AppSettings(),
                new[] { ("codex", "Codex"), ("gemini", "Google Gemini") },
                _ => Task.FromResult(new UpdateCheckResult(true, null)),
                _ => Task.CompletedTask,
                dpi)
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-10_000, -10_000),
            };
            settings.Show();
            Application.DoEvents();
            var settingsArea = Screen.FromControl(settings).WorkingArea;
            True(settings.Width <= settingsArea.Width && settings.Height <= settingsArea.Height);
            var settingsPage = GetPrivateField<Panel>(settings, "_scrollHost").Controls.OfType<TableLayoutPanel>().Single(page => page.Visible);
            var settingsPadding = settingsPage.Padding;
            var settingsSize = settings.ClientSize;
            InvokePrivate(settings, "ApplyScaledLayout");
            Equal(settingsPadding, settingsPage.Padding);
            Equal(settingsSize, settings.ClientSize);
            AssertVisibleActionsInBounds(settings);
            var scrollHost = GetPrivateField<Panel>(settings, "_scrollHost");
            True(scrollHost.DisplayRectangle.Height >= scrollHost.ClientSize.Height);
            DrawControl(settings);
            settings.Hide();

            using var notes = new WhatsNewForm(
                new WhatsNewSummary(Array.Empty<ReleaseNotesVersion>(), "9.9.9", 0),
                dpi)
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-10_000, -10_000),
            };
            notes.Show();
            Application.DoEvents();
            var notesArea = Screen.FromControl(notes).WorkingArea;
            True(notes.Width <= notesArea.Width && notes.Height <= notesArea.Height);
            var notesPadding = GetPrivateField<TableLayoutPanel>(notes, "_shell").Padding;
            var notesSize = notes.ClientSize;
            InvokePrivate(notes, "ApplyScaledLayout");
            Equal(notesPadding, GetPrivateField<TableLayoutPanel>(notes, "_shell").Padding);
            Equal(notesSize, notes.ClientSize);
            AssertVisibleActionsInBounds(notes);
            DrawControl(notes);
            notes.Hide();
        }

        return Task.CompletedTask;
    }

    private static void AssertVisibleActionsInBounds(Control root)
    {
        foreach (var control in Descendants(root).Where(control => control.Visible && control is Button or ComboBox))
        {
            True(control.Width > 0 && control.Height > 0);
            True(control.Left >= 0 && control.Top >= 0);
            True(control.Right <= control.Parent!.ClientSize.Width + control.Parent.Padding.Right);
            True(control.Bottom <= control.Parent.ClientSize.Height + control.Parent.Padding.Bottom);
        }
    }

    internal static Task TestQuotaDisplayAsync()
    {
        var now = DateTimeOffset.UtcNow;

        // The model flips only the presented number; the used percentage and its clamping stay put.
        var session = new UsageMetric("Session", UsageMetricKind.Session, 72, now.AddHours(2));
        Equal(72, session.DisplayedPercent(QuotaDisplay.Used));
        Equal(28, session.DisplayedPercent(QuotaDisplay.Remaining));
        Equal("72% USED", session.DisplayPrimary(QuotaDisplay.Used));
        Equal("28% LEFT", session.DisplayPrimary(QuotaDisplay.Remaining));
        Equal("28% LEFT", session.DisplaySecondaryFor(QuotaDisplay.Used));
        Equal("72% USED", session.DisplaySecondaryFor(QuotaDisplay.Remaining));
        var detailed = session with { UsageText = "216 of 300 used", RemainingText = "84 requests" };
        Equal("28% LEFT", detailed.DisplayPrimary(QuotaDisplay.Remaining));
        Equal("216 of 300 used", detailed.DisplaySecondaryFor(QuotaDisplay.Remaining));
        var overspent = new UsageMetric("Overspent", UsageMetricKind.Rolling, 130);
        Equal(100, overspent.DisplayedPercent(QuotaDisplay.Used));
        Equal(0, overspent.DisplayedPercent(QuotaDisplay.Remaining));
        Equal("100% USED", overspent.DisplaySecondaryFor(QuotaDisplay.Remaining));
        Equal(0, new UsageMetric("Negative", UsageMetricKind.Rolling, -5).DisplayedPercent(QuotaDisplay.Used));
        var balance = new UsageMetric("Credits", UsageMetricKind.Balance, null, RemainingText: "$9.50", UsageText: "Available balance");
        Equal("$9.50", balance.DisplayPrimary(QuotaDisplay.Remaining));
        Equal("Available balance", balance.DisplaySecondaryFor(QuotaDisplay.Remaining));
        var unlimited = new UsageMetric("Unlimited", UsageMetricKind.Monthly, 40, IsUnlimited: true);
        Equal("UNLIMITED", unlimited.DisplayPrimary(QuotaDisplay.Remaining));

        // The preference defaults to used, persists, and falls back on anything unknown.
        Equal(QuotaDisplay.Used, new AppSettings().QuotaDisplay);
        new AppSettings { QuotaDisplay = QuotaDisplay.Remaining }.Save();
        Equal(QuotaDisplay.Remaining, AppSettings.Load().QuotaDisplay);
        AppPaths.WriteAllTextAtomic(AppPaths.SettingsFile, """{"quotaDisplay":"remaining"}""");
        Equal(QuotaDisplay.Remaining, AppSettings.Load().QuotaDisplay);
        AppPaths.WriteAllTextAtomic(AppPaths.SettingsFile, """{"RefreshIntervalMinutes":12,"QuotaDisplay":7}""");
        var numericInvalid = AppSettings.Load();
        Equal(12, numericInvalid.RefreshIntervalMinutes);
        Equal(QuotaDisplay.Used, numericInvalid.QuotaDisplay);
        AppPaths.WriteAllTextAtomic(AppPaths.SettingsFile, """{"QuotaDisplay":"future"}""");
        Equal(QuotaDisplay.Used, AppSettings.Load().QuotaDisplay);

        // The card's meter fill follows the displayed number while its colour still follows usage:
        // a 95%-used limit keeps its critical colour, but in remaining mode the bar is a sliver.
        var hot = new UsageMetric("Weekly", UsageMetricKind.Rolling, 95, now.AddDays(2));
        var hotSnapshot = new UsageSnapshot("Pro", new[] { hot }, now, "claude", "Claude Code");
        var hotStatus = new ProviderStatus("claude", "Claude Code", hotSnapshot, null, false);
        var critical = Theme.ForUsage(95);
        var usedPixels = CardPixels(hotStatus, QuotaDisplay.Used, critical);
        var remainingPixels = CardPixels(hotStatus, QuotaDisplay.Remaining, critical);
        True(remainingPixels > 0);
        True(remainingPixels * 2 < usedPixels);

        using (var remainingTable = new UsageLedger(
                   new[] { hotStatus },
                   MetricDisplayMode.All,
                   QuotaDisplay.Remaining,
                   Array.Empty<UsageSample>(),
                   96))
        {
            True(remainingTable.AccessibleDescription!.Contains("Weekly: 5% left", StringComparison.Ordinal));
        }

        using (var usedTable = new UsageLedger(
                   new[] { hotStatus },
                   MetricDisplayMode.All,
                   QuotaDisplay.Used,
                   Array.Empty<UsageSample>(),
                   96))
        {
            True(usedTable.AccessibleDescription!.Contains("Weekly: 95% used", StringComparison.Ordinal));
        }

        using (var remainingTile = new ProviderTile(hotStatus, QuotaDisplay.Remaining, dpiOverride: 96) { Width = 180 })
        {
            True(remainingTile.AccessibleDescription!.Contains("Weekly: 5% left", StringComparison.Ordinal));
            DrawControl(remainingTile);
        }

        // The popup header flips with the cards, while the hottest provider is still chosen by usage.
        var cool = new UsageSnapshot(
            "Plus",
            new[] { new UsageMetric("5-hour", UsageMetricKind.Session, 10, now.AddHours(1)) },
            now,
            "codex",
            "Codex");
        var coolStatus = new ProviderStatus("codex", "Codex", cool, null, false);
        var statuses = new[] { coolStatus, hotStatus };
        Equal("claude", UsagePopupForm.SelectHeadlineMetric(statuses)!.Value.Status.ProviderId);
        var settings = new AppSettings { QuotaDisplay = QuotaDisplay.Remaining, GlobalHotkeyEnabled = false };
        using (var popup = new UsagePopupForm(settings, 96))
        {
            popup.StartPosition = FormStartPosition.Manual;
            popup.Location = new Point(-10_000, -10_000);
            popup.SetStates(statuses, false, now, Array.Empty<UsageSample>());
            var summary = GetPrivateField<Label>(popup, "_summaryLabel");
            True(summary.Text.StartsWith("Busiest: Claude Weekly at 5% left", StringComparison.Ordinal));
            var tiles = GetPrivateField<FlowLayoutPanel>(popup, "_content").Controls.OfType<ProviderTile>().ToArray();
            Equal(2, tiles.Length);
            True(tiles.All(tile => GetPrivateField<QuotaDisplay>(tile, "_quotaDisplay") == QuotaDisplay.Remaining));
            popup.SetMode(DashboardMode.Full);
            popup.Show();
            Application.DoEvents();
            var table = GetPrivateField<FlowLayoutPanel>(popup, "_content").Controls.OfType<UsageLedger>().Single();
            Equal(2, table.Rows.Count(row => row.Kind == UsageLedger.RowKind.Provider));
            Equal(QuotaDisplay.Remaining, GetPrivateField<QuotaDisplay>(table, "_quotaDisplay"));
            popup.Hide();
        }

        // The tray keeps selecting by usage; only its tooltip number and ring fill flip.
        Equal("claude", UsageApplicationContext.SelectTrayStatus(statuses, null)!.ProviderId);
        Equal(95, UsageApplicationContext.TrayUsedPercent(hotStatus));
        Equal(95, UsageApplicationContext.TrayDisplayedPercent(hotStatus, QuotaDisplay.Used));
        Equal(5, UsageApplicationContext.TrayDisplayedPercent(hotStatus, QuotaDisplay.Remaining));
        Equal("UsageAI - Claude: 95% used", UsageApplicationContext.TrayTooltip(hotStatus));
        Equal("UsageAI - Claude: 5% left", UsageApplicationContext.TrayTooltip(hotStatus, QuotaDisplay.Remaining));
        var balanceOnly = new ProviderStatus(
            "copilot",
            "GitHub Copilot",
            new UsageSnapshot("Free", new[] { balance }, now, "copilot", "GitHub Copilot"),
            null,
            false);
        Null(UsageApplicationContext.TrayDisplayedPercent(balanceOnly, QuotaDisplay.Remaining));
        Equal("UsageAI - Copilot: no metered limit", UsageApplicationContext.TrayTooltip(balanceOnly, QuotaDisplay.Remaining));
        Equal("UsageAI - Copilot: 0% used", UsageApplicationContext.TrayTooltip(balanceOnly));

        using (var usedRing = TrayIconFactory.Create(95, size: 32, identityColor: Theme.ForProvider("claude")))
        using (var remainingRing = TrayIconFactory.Create(
                   95,
                   size: 32,
                   identityColor: Theme.ForProvider("claude"),
                   fillPercent: 5))
        {
            var usedArc = OpaquePixels(usedRing, critical);
            var remainingArc = OpaquePixels(remainingRing, critical);
            True(remainingArc > 0);
            True(remainingArc * 2 < usedArc);
        }

        // Settings round-trips the choice through its combo box.
        var dialogSettings = new AppSettings();
        using (var dialog = new SettingsForm(
                   dialogSettings,
                   new[] { ("claude", "Claude Code") },
                   _ => Task.FromResult(new UpdateCheckResult(true, null)),
                   _ => Task.CompletedTask,
                   96))
        {
            var combo = GetPrivateField<SegmentedControl>(dialog, "_quotaDisplay");
            Equal(0, combo.SelectedIndex);
            var changes = new List<SettingsChanges>();
            dialog.SettingsChanged += (_, eventArgs) => changes.Add(eventArgs.Changes);
            combo.SelectedIndex = 1;
            Equal(QuotaDisplay.Remaining, dialogSettings.QuotaDisplay);
            // Presentation only: the app redraws from its cached readings and polls nothing.
            Equal(SettingsChanges.Display, changes.Single());
        }

        using (var reopened = new SettingsForm(
                   dialogSettings,
                   new[] { ("claude", "Claude Code") },
                   _ => Task.FromResult(new UpdateCheckResult(true, null)),
                   _ => Task.CompletedTask,
                   96))
        {
            Equal(1, GetPrivateField<SegmentedControl>(reopened, "_quotaDisplay").SelectedIndex);
        }

        // Alerts still fire on the used threshold in both modes; only their wording flips.
        var usedAlerts = QuotaAlerts(QuotaDisplay.Used, now);
        var remainingAlerts = QuotaAlerts(QuotaDisplay.Remaining, now);
        Equal(1, usedAlerts.Count);
        Equal(1, remainingAlerts.Count);
        Equal(usedAlerts[0].Level, remainingAlerts[0].Level);
        Equal(AlertLevel.Critical, remainingAlerts[0].Level);
        Equal("Claude Code: Weekly 95% used", usedAlerts[0].Title);
        Equal("4% LEFT", usedAlerts[0].Message);
        Equal("Claude Code: Weekly 5% left", remainingAlerts[0].Title);
        Equal("96% USED", remainingAlerts[0].Message);

        // Edges: a full and an empty quota, and a metric without a percentage keeps its text path.
        var fresh = new UsageMetric("Fresh", UsageMetricKind.Session, 0);
        Equal("100% LEFT", fresh.DisplayPrimary(QuotaDisplay.Remaining));
        Equal(100, fresh.DisplayedPercent(QuotaDisplay.Remaining));
        var spent = new UsageMetric("Spent", UsageMetricKind.Session, 100);
        Equal("0% LEFT", spent.DisplayPrimary(QuotaDisplay.Remaining));
        Equal(0, spent.DisplayedPercent(QuotaDisplay.Remaining));
        var unreported = new UsageMetric("Unreported", UsageMetricKind.Monthly, null, RemainingText: "12 left");
        Equal(unreported.DisplayUsed, unreported.DisplayPrimary(QuotaDisplay.Remaining));
        Equal(unreported.DisplaySecondary, unreported.DisplaySecondaryFor(QuotaDisplay.Remaining));

        // A missing settings file loads the default.
        File.Delete(AppPaths.SettingsFile);
        Equal(QuotaDisplay.Used, AppSettings.Load().QuotaDisplay);

        // An empty remaining quota draws an empty ring, not the minimum-sweep sliver; a full one
        // draws more ring than a half-full one. 16px has no glyph, so only the ring is counted.
        using (var emptyRing = TrayIconFactory.Create(100, size: 16, identityColor: Theme.ForProvider("claude"), fillPercent: 0))
        {
            Equal(0, OpaquePixels(emptyRing, Theme.ForUsage(100)));
        }

        var success = Theme.ForUsage(0);
        using (var fullRing = TrayIconFactory.Create(0, size: 16, identityColor: Theme.ForProvider("claude"), fillPercent: 100))
        using (var halfRing = TrayIconFactory.Create(0, size: 16, identityColor: Theme.ForProvider("claude"), fillPercent: 50))
        {
            True(OpaquePixels(halfRing, success) > 0);
            True(OpaquePixels(fullRing, success) > OpaquePixels(halfRing, success));
        }

        // Only a change to what is polled, or how often, re-polls after Settings is saved.
        var polling = new AppSettings { HiddenProviders = new[] { "gemini", "Codex" } };
        var pollingBefore = UsageApplicationContext.PollingInputs(polling);
        polling.QuotaDisplay = QuotaDisplay.Remaining;
        polling.Theme = ThemeMode.Light;
        polling.MetricDisplayMode = MetricDisplayMode.ImportantOnly;
        polling.WarningPercent = 60;
        polling.HiddenProviders = new[] { "CODEX", "gemini" };
        Equal(pollingBefore, UsageApplicationContext.PollingInputs(polling));
        polling.RefreshIntervalMinutes = 15;
        False(pollingBefore == UsageApplicationContext.PollingInputs(polling));
        polling.RefreshIntervalMinutes = new AppSettings().RefreshIntervalMinutes;
        polling.SlowRefreshWhenHidden = false;
        False(pollingBefore == UsageApplicationContext.PollingInputs(polling));
        polling.SlowRefreshWhenHidden = true;
        polling.HiddenProviders = new[] { "gemini" };
        False(pollingBefore == UsageApplicationContext.PollingInputs(polling));

        // Switching the display re-renders the popup from the states it already holds — the popup
        // owns no provider client — and the header keeps its severity colour in both modes.
        var switching = new AppSettings { GlobalHotkeyEnabled = false };
        using (var popup = new UsagePopupForm(switching, 96))
        {
            popup.StartPosition = FormStartPosition.Manual;
            popup.Location = new Point(-10_000, -10_000);
            popup.SetStates(statuses, false, now, Array.Empty<UsageSample>());
            var summary = GetPrivateField<Label>(popup, "_summaryLabel");
            True(summary.Text.StartsWith("Busiest: Claude Weekly at 95% used", StringComparison.Ordinal));
            var usedColour = summary.ForeColor;
            switching.QuotaDisplay = QuotaDisplay.Remaining;
            popup.SetStates(statuses, false, now, Array.Empty<UsageSample>());
            True(summary.Text.StartsWith("Busiest: Claude Weekly at 5% left", StringComparison.Ordinal));
            Equal(usedColour, summary.ForeColor);
        }

        // Every DPI the app ships for, in both modes, with and without High Contrast.
        var highContrast = false;
        Theme.SetHighContrastProbe(() => highContrast);
        try
        {
            foreach (var contrast in new[] { false, true })
            {
                highContrast = contrast;
                Theme.Apply(ThemeMode.Dark, 72, 90);
                foreach (var dpi in new[] { 96, 192, 288 })
                {
                    foreach (var display in new[] { QuotaDisplay.Used, QuotaDisplay.Remaining })
                    {
                        using (var tile = new ProviderTile(hotStatus, display, dpiOverride: dpi) { Width = new LayoutScale(dpi)[180] })
                        {
                            DrawControl(tile);
                        }

                        using (var table = new UsageLedger(new[] { hotStatus }, MetricDisplayMode.All, display, Array.Empty<UsageSample>(), dpi)
                        {
                            Width = new LayoutScale(dpi)[620],
                        })
                        {
                            DrawControl(table);
                        }

                        using var popup = new UsagePopupForm(
                            new AppSettings { QuotaDisplay = display, GlobalHotkeyEnabled = false },
                            dpi);
                        popup.StartPosition = FormStartPosition.Manual;
                        popup.Location = new Point(-10_000, -10_000);
                        popup.SetStates(statuses, false, now, Array.Empty<UsageSample>());
                        popup.SetMode(DashboardMode.Full);
                        popup.Show();
                        Application.DoEvents();
                        DrawControl(popup);
                        popup.Hide();
                    }
                }
            }
        }
        finally
        {
            Theme.SetHighContrastProbe(null);
            Theme.Apply(ThemeMode.Dark, 72, 90);
        }

        // The README preview can show the remaining view.
        var previewDirectory = Path.Combine(AppPaths.DataDirectory, $"quota-preview-{Guid.NewGuid():N}");
        Directory.CreateDirectory(previewDirectory);
        try
        {
            var previewPath = Path.Combine(previewDirectory, "remaining.png");
            PreviewRenderer.Render(new[] { "--render-preview", previewPath, "--full", "--dpi", "96", "--quota-display", "remaining" });
            True(new FileInfo(previewPath).Length > 1_000);
        }
        finally
        {
            Directory.Delete(previewDirectory, recursive: true);
        }

        return Task.CompletedTask;
    }

    private static int CardPixels(ProviderStatus status, QuotaDisplay display, Color color)
    {
        using var card = new UsageLedger(new[] { status }, MetricDisplayMode.All, display, Array.Empty<UsageSample>(), 96)
        {
            Width = 520,
        };
        card.CreateControl();
        using var bitmap = new Bitmap(card.Width, card.Height);
        card.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
        return CountPixels(bitmap, color);
    }

    private static int OpaquePixels(Icon icon, Color color)
    {
        using var bitmap = icon.ToBitmap();
        return CountPixels(bitmap, color);
    }

    private static int CountPixels(Bitmap bitmap, Color color)
    {
        var count = 0;
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.A == 255 && pixel.R == color.R && pixel.G == color.G && pixel.B == color.B)
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static IReadOnlyList<UsageAlert> QuotaAlerts(QuotaDisplay display, DateTimeOffset at)
    {
        var coordinator = new NotificationCoordinator();
        var settings = new AppSettings { QuotaDisplay = display };
        var before = new UsageSnapshot(
            "Pro",
            new[] { new UsageMetric("Weekly", UsageMetricKind.Rolling, 70) },
            at,
            "claude",
            "Claude Code");
        coordinator.Evaluate(before, settings, at);
        var after = before with { Metrics = new[] { new UsageMetric("Weekly", UsageMetricKind.Rolling, 96) } };
        return coordinator.Evaluate(after, settings, at.AddMinutes(5));
    }

    private static void DrawControl(Control control)
    {
        if (control.Width <= 0)
        {
            control.Width = 300;
        }

        if (control.Height <= 0)
        {
            control.Height = 200;
        }

        control.CreateControl();
        using var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    private static void InvokeProtected(Control control, string name, EventArgs eventArgs)
    {
        var method = control.GetType().GetMethod(
            name,
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Missing method {name}.");
        method.Invoke(control, new object[] { eventArgs });
    }

    private static object? InvokePrivate(object target, string name, params object?[] arguments)
    {
        var methods = target.GetType()
            .GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
            .Where(method => method.Name == name && method.GetParameters().Length == arguments.Length)
            .ToArray();
        var method = methods.Length == 1
            ? methods[0]
            : throw new InvalidOperationException(
                $"Expected one {name} overload with {arguments.Length} parameters, found {methods.Length}.");
        try
        {
            return method.Invoke(target, arguments);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            throw exception.InnerException;
        }
    }

    private static T InvokePrivate<T>(object target, string name, params object?[] arguments) =>
        (T)(InvokePrivate(target, name, arguments)
            ?? throw new InvalidOperationException($"{name} returned null."));

    private static T InvokePrivateStatic<T>(
        Type type,
        string name,
        params object?[] arguments)
    {
        var methods = type
            .GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Where(method => method.Name == name && method.GetParameters().Length == arguments.Length)
            .ToArray();
        var method = methods.Length == 1
            ? methods[0]
            : throw new InvalidOperationException(
                $"Expected one static {name} overload with {arguments.Length} parameters, found {methods.Length}.");
        try
        {
            var result = method.Invoke(null, arguments);
            return result is null ? default! : (T)result;
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            throw exception.InnerException;
        }
    }

    private static async Task InvokePrivateTaskAsync(
        object target,
        string name,
        params object?[] arguments)
    {
        var result = InvokePrivate(target, name, arguments);
        if (result is not Task task)
        {
            throw new InvalidOperationException($"{name} did not return a Task.");
        }

        await task;
    }

    private static async Task<T> InvokePrivateTaskResultAsync<T>(
        object target,
        string name,
        params object?[] arguments)
    {
        var result = InvokePrivate(target, name, arguments);
        if (result is not Task task)
        {
            throw new InvalidOperationException($"{name} did not return a Task.");
        }

        await task;
        var resultProperty = task.GetType().GetProperty("Result")
            ?? throw new InvalidOperationException($"{name} returned no result.");
        return (T)resultProperty.GetValue(task)!;
    }

    private static async Task<T> InvokePrivateStaticTaskResultAsync<T>(
        Type type,
        string name,
        params object?[] arguments)
    {
        var result = InvokePrivateStatic<object?>(type, name, arguments);
        if (result is not Task task)
        {
            throw new InvalidOperationException($"{name} did not return a Task.");
        }

        await task;
        var resultProperty = task.GetType().GetProperty("Result")
            ?? throw new InvalidOperationException($"{name} returned no result.");
        return (T)resultProperty.GetValue(task)!;
    }

    private static void SetPrivateField(object target, string name, object value) =>
        target.GetType()
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(target, value);

    private static T GetPrivateField<T>(object target, string name)
    {
        var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Missing field {name}.");
        return (T)(field.GetValue(target)
            ?? throw new InvalidOperationException($"Field {name} is null."));
    }

    private static T GetPrivateFieldValue<T>(object target, string name)
    {
        var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Missing field {name}.");
        return (T)field.GetValue(target)!;
    }

    private static T GetProperty<T>(object target, string name)
    {
        var property = target.GetType().GetProperty(
            name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Missing property {name}.");
        return (T)(property.GetValue(target)
            ?? throw new InvalidOperationException($"Property {name} is null."));
    }

    private static void SetPrivateField<T>(object target, string name, T value)
    {
        var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Missing field {name}.");
        field.SetValue(target, value);
    }

    private static void InvokeWindowMessage(MessageWindow window, int messageId, IntPtr wParam)
    {
        var message = Message.Create(window.Handle, messageId, wParam, IntPtr.Zero);
        var method = typeof(MessageWindow).GetMethod(
            "WndProc",
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("MessageWindow.WndProc was not found.");
        var arguments = new object[] { message };
        method.Invoke(window, arguments);
    }

    private static async Task<(int ExitCode, string StandardOutput, string StandardError)> RunProcessAsync(
        string executable,
        params string[] arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Could not start {executable}.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        return (process.ExitCode, await output, await error);
    }

    /// <summary>A provider that stays in flight until the test lets it finish.</summary>
    private sealed class GatedUsageClient : IUsageClient
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly UsageSnapshot _snapshot;

        public GatedUsageClient(string id, string displayName, UsageSnapshot snapshot)
        {
            Id = id;
            DisplayName = displayName;
            _snapshot = snapshot;
        }

        public string Id { get; }

        public string DisplayName { get; }

        public string SignInCommand => $"{Id} login";

        public Uri AccountUrl { get; } = new("https://example.com/account");

        public void Release() => _release.TrySetResult();

        public async Task<UsageSnapshot> GetUsageAsync(CancellationToken cancellationToken = default)
        {
            await _release.Task.WaitAsync(cancellationToken);
            return _snapshot;
        }
    }

    private sealed class QueueUsageClient : IUsageClient
    {
        private readonly Queue<object> _results = new();

        public QueueUsageClient(string id, string displayName)
        {
            Id = id;
            DisplayName = displayName;
        }

        public string Id { get; }

        public string DisplayName { get; }

        public string SignInCommand => $"{Id} login";

        public Uri AccountUrl { get; } = new("https://example.com/account");

        public int CallCount { get; private set; }

        public void Enqueue(UsageSnapshot snapshot) => _results.Enqueue(snapshot);

        public void Enqueue(Exception exception) => _results.Enqueue(exception);

        public Task<UsageSnapshot> GetUsageAsync(CancellationToken cancellationToken = default)
        {
            CallCount++;
            cancellationToken.ThrowIfCancellationRequested();
            if (_results.Count == 0)
            {
                throw new InvalidOperationException($"No queued result for {Id}.");
            }

            var result = _results.Dequeue();
            return result is Exception exception
                ? Task.FromException<UsageSnapshot>(exception)
                : Task.FromResult((UsageSnapshot)result);
        }
    }

    private sealed class BlockingUsageClient : IUsageClient
    {
        private readonly TaskCompletionSource<UsageSnapshot> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public BlockingUsageClient(string id, string displayName)
        {
            Id = id;
            DisplayName = displayName;
        }

        public string Id { get; }

        public string DisplayName { get; }

        public string SignInCommand => "blocking login";

        public Uri AccountUrl { get; } = new("https://example.com/blocking");

        public TaskCompletionSource<bool> Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int CallCount { get; private set; }

        public Task<UsageSnapshot> GetUsageAsync(CancellationToken cancellationToken = default)
        {
            CallCount++;
            Started.TrySetResult(true);
            cancellationToken.Register(() => _completion.TrySetCanceled(cancellationToken));
            return _completion.Task;
        }

        public void Complete(UsageSnapshot snapshot) => _completion.TrySetResult(snapshot);
    }

    private sealed class CancellingUsageClient : IUsageClient
    {
        public string Id => "cancelling";

        public string DisplayName => "Cancelling";

        public string SignInCommand => "cancel login";

        public Uri AccountUrl { get; } = new("https://example.com/cancel");

        public TaskCompletionSource<bool> Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int CallCount { get; private set; }

        public async Task<UsageSnapshot> GetUsageAsync(CancellationToken cancellationToken = default)
        {
            CallCount++;
            Started.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The cancellation should end the delay.");
        }
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage>> _send;

        public StubHttpHandler(
            Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage>> send) =>
            _send = send;

        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return _send(request, CallCount, cancellationToken);
        }
    }

    private sealed class InlineSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) =>
            callback(state);
    }

    private static async Task WaitForConditionAsync(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException("The expected UI condition was not reached.");
            }

            Application.DoEvents();
            await Task.Delay(10);
        }
    }

    private static async Task<TException> ThrowsAsync<TException>(Func<Task> action)
        where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException exception)
        {
            return exception;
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
            throw new InvalidOperationException("Expected a value.");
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
