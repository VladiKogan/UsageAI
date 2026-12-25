using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UsageAI.Models;

namespace UsageAI.Services;

/// <summary>
/// Reads quota through Google's official Antigravity CLI without owning its credentials.
/// A single long-lived <c>--hub</c> server answers every refresh over loopback, so a running app
/// spawns no child process per poll; short-lived <c>agy -p /usage</c> reads remain the fallback for
/// CLI builds without a hub. A hub that never becomes ready is negatively cached, because that
/// fallback starts a child process per refresh and is exactly what the hub exists to avoid.
/// Output is bounded and only processes created here are cleaned up.
/// </summary>
internal static class AgyUsageProbe
{
    /// <summary>
    /// Keeps an `agy` UsageAI starts from updating itself: the long-lived hub would otherwise run the
    /// CLI's background updater for as long as UsageAI runs. The user's own `agy` sessions still
    /// update it. The CLI accepts only the lowercase value.
    /// </summary>
    internal const string DisableAutoUpdateVariable = "AGY_CLI_DISABLE_AUTO_UPDATE";

    internal const string DisableAutoUpdateValue = "true";

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan HubReadyTimeout = TimeSpan.FromSeconds(20);
    private const int MaxOutputCharacters = 262_144;
    private const int MaxErrorCharacters = 16_384;

    /// <summary>How long a hub that failed to start is left alone before it is tried again.</summary>
    internal static readonly TimeSpan HubRetryInterval = TimeSpan.FromMinutes(30);

    private static readonly SemaphoreSlim HubGate = new(1, 1);
    private static DateTimeOffset _hubRetryAfterUtc;
    private static Process? _hubProcess;
    private static HttpClient? _hubClient;
    private static ushort _hubPort;
    private static string _hubToken = string.Empty;

    /// <summary>
    /// A hub fetches the quota summary from Google on its first request and caches it: against an
    /// editor extension's cold hub that first call took 1.4 s once and passed 5 s once, then 1-2 ms.
    /// </summary>
    internal static readonly TimeSpan DiscoveredHubSummaryTimeout = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan DiscoveredHubStatusTimeout = TimeSpan.FromSeconds(5);

    /// <summary>For hubs other processes run; the per-call timeouts above bound each request.</summary>
    private static readonly HttpClient DiscoveredHubClient = SecureHttp.CreateLoopbackClient(TimeSpan.FromSeconds(20));

    /// <summary>
    /// True while the process still listens on the port. Asked before UsageAI's own hub is sent its
    /// token, exactly as a discovered hub is: the port is picked by binding and releasing it before
    /// the child starts, so until the child has bound it, and again if it ever lets go, whoever
    /// else binds that loopback port (any account on this machine can) would be handed the token.
    /// Checks replace it.
    /// </summary>
    internal static Func<int, ushort, bool> OwnsListeningPort { get; set; } = DefaultOwnsListeningPort;

    internal static bool DefaultOwnsListeningPort(int processId, ushort port) =>
        ListeningPortTable.ForProcess((uint)processId).Contains(port);

    private static bool HubOwnsPort(Process? process, ushort port)
    {
        try
        {
            return process is { HasExited: false } && port != 0 && OwnsListeningPort(process.Id, port);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// UsageAI's own hub child, which the serving-hub short cut already asks. The Antigravity probe
    /// never treats it as a discovered hub.
    /// </summary>
    internal static int? OwnHubProcessId
    {
        get
        {
            var process = _hubProcess;
            try
            {
                return process is { HasExited: false } ? process.Id : null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// An editor extension's <c>agy --hub</c>, found by the Antigravity probe. Unlike UsageAI's own hub
    /// it may be cold, so this follows the IDE probe: the fast <c>GetUserStatus</c> is required, and the
    /// quota summary gets a longer wait and is merged when it answers. Without it this refresh still
    /// returns the status reading rather than falling through to starting a second hub.
    /// </summary>
    internal static async Task<UsageSnapshot?> TryQueryDiscoveredHubAsync(
        ushort port,
        string token,
        CancellationToken cancellationToken,
        Func<ushort, string, string, TimeSpan, CancellationToken, Task<JsonDocument?>>? post = null)
    {
        post ??= (hubPort, hubToken, method, timeout, token2) =>
            TryPostAsync(DiscoveredHubClient, hubPort, hubToken, method, "{}", timeout, token2);
        try
        {
            using var status = await post(port, token, "GetUserStatus", DiscoveredHubStatusTimeout, cancellationToken);
            var snapshot = status is null ? null : GeminiUsageClient.ParseAntigravityUserStatus(status.RootElement);
            if (snapshot is null)
            {
                return null;
            }

            using var summary = await post(port, token, "RetrieveUserQuotaSummary", DiscoveredHubSummaryTimeout, cancellationToken);
            var metrics = summary is null
                ? Array.Empty<UsageMetric>()
                : GeminiUsageClient.ParseQuotaSummaryResponse(summary.RootElement);
            return metrics.Count == 0
                ? snapshot
                : snapshot with { Metrics = GeminiUsageClient.MergeAntigravityQuotaSummaryMetrics(snapshot.Metrics, metrics) };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is InvalidOperationException or JsonException or FormatException or InvalidDataException or KeyNotFoundException)
        {
            // A hub answering in an unexpected shape must not end the probe: the next candidate may work.
            return null;
        }
    }

    public static async Task<UsageSnapshot?> TryFetchAsync(CancellationToken cancellationToken)
    {
        var snapshot = await TryFetchFromHubAsync(cancellationToken);
        if (snapshot is not null)
        {
            return snapshot;
        }

        return await TryFetchFromPrintAsync(cancellationToken);
    }

    /// <summary>
    /// Asks only the serving hub, never the short-lived <c>agy -p /usage</c> read behind it.
    /// Callers that take the hub short cut use this: falling through to a child process there
    /// would reintroduce the per-refresh spawn the hub exists to avoid, and would do it ahead of
    /// the backoff that is supposed to suppress exactly that.
    /// </summary>
    public static Task<UsageSnapshot?> TryFetchFromServingHubAsync(CancellationToken cancellationToken) =>
        TryFetchFromHubAsync(cancellationToken);

    /// <summary>Stops the shared hub. Called when the application shuts down.</summary>
    public static void DisposeHub()
    {
        HubGate.Wait();
        try
        {
            ProcessSecurity.TryKill(_hubProcess);
            _hubProcess?.Dispose();
            _hubProcess = null;
            _hubClient?.Dispose();
            _hubClient = null;
            _hubPort = 0;
            _hubToken = string.Empty;
            _hubRetryAfterUtc = default;
        }
        finally
        {
            HubGate.Release();
        }
    }

    /// <summary>True while a hub start that just failed should not be attempted again.</summary>
    internal static bool ShouldSkipHubStart(DateTimeOffset utcNow) => utcNow < _hubRetryAfterUtc;

    /// <summary>
    /// True once a hub is serving this session. Callers use it to skip the Antigravity IDE
    /// probe, which still costs a PowerShell child process to read command lines and reports
    /// the same quota buckets the hub already answers over loopback.
    /// </summary>
    public static bool HasActiveHub()
    {
        // Read once: DisposeHub can dispose the process and null the field between these two
        // reads, and HasExited throws on a disposed instance. A shutdown racing a refresh must
        // report "no hub", not surface an exception on the provider card.
        var process = _hubProcess;
        var client = _hubClient;
        try
        {
            return client is not null && process is { HasExited: false };
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Holds off further hub starts after one failed to become ready.</summary>
    internal static void RecordHubStartFailure(DateTimeOffset utcNow) =>
        _hubRetryAfterUtc = utcNow + HubRetryInterval;

    /// <summary>Clears the hub start backoff. Called once a hub answers.</summary>
    internal static void ClearHubStartBackoff() => _hubRetryAfterUtc = default;

    private static async Task<UsageSnapshot?> TryFetchFromHubAsync(CancellationToken cancellationToken)
    {
        var client = await EnsureHubAsync(cancellationToken);
        if (client is null)
        {
            return null;
        }

        // Re-read on every refresh, immediately before the token is sent: a hub that no longer
        // owns its port is treated like one that stopped answering.
        if (!HubOwnsPort(_hubProcess, _hubPort))
        {
            return null;
        }

        // This build of the service rejects unknown request fields, and both calls take no arguments.
        using var summary = await TryPostAsync(client, "RetrieveUserQuotaSummary", "{}", cancellationToken);
        if (summary is null)
        {
            return null;
        }

        var metrics = GeminiUsageClient.ParseQuotaSummaryResponse(summary.RootElement);
        if (metrics.Count == 0)
        {
            return null;
        }

        using var status = await TryPostAsync(client, "GetUserStatus", "{}", cancellationToken);
        var snapshot = status is null
            ? null
            : GeminiUsageClient.ParseAntigravityUserStatus(status.RootElement);
        return snapshot is null
            ? CreateSnapshot(metrics, null, null) with { Source = "usageai-hub" }
            : snapshot with
            {
                Metrics = GeminiUsageClient.MergeAntigravityQuotaSummaryMetrics(snapshot.Metrics, metrics),
                Source = "usageai-hub",
            };
    }

    private static async Task<HttpClient?> EnsureHubAsync(CancellationToken cancellationToken)
    {
        await HubGate.WaitAsync(cancellationToken);
        try
        {
            if (_hubClient is not null && _hubProcess is { HasExited: false })
            {
                return _hubClient;
            }

            if (ShouldSkipHubStart(DateTimeOffset.UtcNow))
            {
                return null;
            }

            ProcessSecurity.TryKill(_hubProcess);
            _hubProcess?.Dispose();
            _hubProcess = null;
            _hubClient?.Dispose();
            _hubClient = null;

            var executable = FindExecutable();
            if (executable is null || !TryReserveLoopbackPort(out var port))
            {
                RecordHubStartFailure(DateTimeOffset.UtcNow);
                return null;
            }

            // The hub authenticates callers with a token supplied when it starts, so minting one here
            // keeps the socket usable by this process alone.
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            var process = Process.Start(CreateHubStartInfo(executable, port, token));
            if (process is null)
            {
                RecordHubStartFailure(DateTimeOffset.UtcNow);
                return null;
            }

            process.StandardInput.Close();
            _ = ProcessSecurity.DrainTextAsync(process.StandardOutput, MaxErrorCharacters, CancellationToken.None);
            _ = ProcessSecurity.DrainTextAsync(process.StandardError, MaxErrorCharacters, CancellationToken.None);

            var client = SecureHttp.CreateLoopbackClient(TimeSpan.FromSeconds(5));
            _hubPort = port;
            _hubToken = token;
            using var ready = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            ready.CancelAfter(HubReadyTimeout);
            try
            {
                while (!ready.IsCancellationRequested && !process.HasExited)
                {
                    // Nothing is sent until the child itself listens on the port: before that,
                    // anything answering there is another process.
                    using var probe = HubOwnsPort(process, port)
                        ? await TryPostAsync(client, "RetrieveUserQuotaSummary", "{}", ready.Token)
                        : null;
                    if (probe is not null)
                    {
                        _hubProcess = process;
                        _hubClient = client;
                        ClearHubStartBackoff();
                        return client;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(400), ready.Token);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Fall through to cleanup: the hub never became ready in time.
            }

            ProcessSecurity.TryKill(process);
            process.Dispose();
            client.Dispose();
            _hubPort = 0;
            _hubToken = string.Empty;
            RecordHubStartFailure(DateTimeOffset.UtcNow);
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Windows refused to start the CLI at all. Retrying that on every poll only pays the
            // failure again, so the same backoff applies.
            RecordHubStartFailure(DateTimeOffset.UtcNow);
            return null;
        }
        finally
        {
            HubGate.Release();
        }
    }

    internal static ProcessStartInfo CreateHubStartInfo(string executable, ushort port, string token)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        ProcessSecurity.ApplyMinimalEnvironment(
            startInfo,
            "ANTIGRAVITY_CLI_PATH",
            "GOOGLE_CLOUD_PROJECT",
            "NODE_EXTRA_CA_CERTS",
            "SSL_CERT_DIR",
            "SSL_CERT_FILE");
        startInfo.Environment["CI"] = "1";
        startInfo.Environment[DisableAutoUpdateVariable] = DisableAutoUpdateValue;
        // Older CLI builds read the token from their own environment; builds from 2026-09 onwards mint
        // their own unless `--csrf_token` supplies one, which is how the Antigravity IDE provisions the
        // language server it starts. Both forms are sent so either build authenticates this process.
        startInfo.Environment["ANTIGRAVITY_CSRF_TOKEN"] = token;
        startInfo.ArgumentList.Add("--hub");
        // `--app_data_dir` is deliberately omitted: the CLI's default data directory holds the sign-in.
        startInfo.ArgumentList.Add(
            string.Create(CultureInfo.InvariantCulture, $"--hub-port={port}"));
        startInfo.ArgumentList.Add(
            string.Create(CultureInfo.InvariantCulture, $"--csrf_token={token}"));
        return startInfo;
    }

    private static bool TryReserveLoopbackPort(out ushort port)
    {
        port = 0;
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port != 0;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static async Task<UsageSnapshot?> TryFetchFromPrintAsync(CancellationToken cancellationToken)
    {
        var executable = FindExecutable();
        if (executable is null)
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeTimeout);

        Process? process = null;
        Task<string>? stdoutTask = null;
        Task<string>? stderrTask = null;
        var ownedProcessIds = new HashSet<int>();
        var startedAtUtc = DateTime.UtcNow;

        try
        {
            process = Start(executable);
            ownedProcessIds.Add(process.Id);
            process.StandardInput.Close();
            stdoutTask = ProcessSecurity.DrainTextAsync(
                process.StandardOutput,
                MaxOutputCharacters,
                CancellationToken.None);
            stderrTask = ProcessSecurity.DrainTextAsync(
                process.StandardError,
                MaxErrorCharacters,
                CancellationToken.None);

            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // The official CLI is a best-effort source; Gemini CLI compatibility remains available.
        }
        finally
        {
            ProcessSecurity.TryKill(process);
            TryKillOwnedProcesses(ownedProcessIds, startedAtUtc);
        }

        var output = await TryReadCompletedOutputAsync(stdoutTask);
        await TryReadCompletedOutputAsync(stderrTask);
        return ParseOutput(output);
    }

    internal static UsageSnapshot? ParseOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        JsonDocument? document = null;
        try
        {
            document = JsonDocument.Parse(output, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException)
        {
            var start = output.IndexOf('{');
            var end = output.LastIndexOf('}');
            if (start < 0 || end <= start)
            {
                return null;
            }

            try
            {
                document = JsonDocument.Parse(
                    output.Substring(start, end - start + 1),
                    new JsonDocumentOptions { MaxDepth = 64 });
            }
            catch (JsonException)
            {
                return null;
            }
        }

        using (document)
        {
            if (!TryFindQuotaContainer(document.RootElement, 0, out var quotaContainer))
            {
                return null;
            }

            var metrics = GeminiUsageClient.ParseQuotaSummaryResponse(quotaContainer);
            if (metrics.Count == 0)
            {
                return null;
            }

            return CreateSnapshot(metrics, FindString(document.RootElement, "plan", "planName", "tier"),
                FindString(document.RootElement, "email", "accountEmail")) with { Source = "agy-print" };
        }
    }

    private static Process Start(string executable)
    {
        return Process.Start(CreateStartInfo(executable))
            ?? throw new InvalidOperationException("Windows could not start the Antigravity CLI.");
    }

    internal static ProcessStartInfo CreateStartInfo(string executable)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        ProcessSecurity.ApplyMinimalEnvironment(
            startInfo,
            "ANTIGRAVITY_CLI_PATH",
            "GOOGLE_CLOUD_PROJECT",
            "NODE_EXTRA_CA_CERTS",
            "SSL_CERT_DIR",
            "SSL_CERT_FILE");
        startInfo.Environment["CI"] = "1";
        startInfo.Environment[DisableAutoUpdateVariable] = DisableAutoUpdateValue;
        startInfo.Environment["AGY_CLI_HIDE_ACCOUNT_INFO"] = "1";
        startInfo.ArgumentList.Add("-p");
        startInfo.ArgumentList.Add("/usage");
        startInfo.ArgumentList.Add("--output-format");
        startInfo.ArgumentList.Add("json");
        startInfo.ArgumentList.Add("--print-timeout=12s");

        return startInfo;
    }

    /// <summary>The first <c>agy</c> with a <c>login</c> command, by its own changelog.</summary>
    private static readonly Version FirstVersionWithLogin = new(1, 5, 28);

    /// <summary>
    /// The official login, <c>agy login</c>, which signs in through the browser and exits. A version
    /// before it opens plain, since its terminal UI asks for the sign-in. Null when agy is not installed.
    /// </summary>
    internal static ProcessStartInfo? CreateLoginStartInfo()
    {
        if (FindExecutable() is not { } executable)
        {
            return null;
        }

        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        ProcessSecurity.ApplyMinimalEnvironment(
            startInfo,
            "ANTIGRAVITY_CLI_PATH",
            "GOOGLE_CLOUD_PROJECT",
            "NODE_EXTRA_CA_CERTS",
            "SSL_CERT_DIR",
            "SSL_CERT_FILE");
        if (HasLoginCommand(ReadVersion(executable)))
        {
            startInfo.ArgumentList.Add("login");
        }

        return startInfo;
    }

    /// <summary>False only for a version known to be older; one that cannot be read counts as current.</summary>
    internal static bool HasLoginCommand(string? version) =>
        !Version.TryParse(version?.Trim(), out var parsed) || parsed >= FirstVersionWithLogin;

    /// <summary>
    /// What <c>agy --version</c> prints (its file carries no version), or null. It takes about 0.4 s
    /// and is asked only when the user presses Sign in, never on a refresh.
    /// </summary>
    internal static string? ReadVersion(string executable)
    {
        var startInfo = new ProcessStartInfo(executable, ["--version"])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        ProcessSecurity.ApplyMinimalEnvironment(startInfo);
        startInfo.Environment["CI"] = "1";
        startInfo.Environment[DisableAutoUpdateVariable] = DisableAutoUpdateValue;
        Process? process = null;
        try
        {
            process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            process.StandardInput.Close();
            // On the pool: this waits on the UI thread, where the read's continuations would never run.
            var reader = process.StandardOutput;
            var output = Task.Run(() => ProcessSecurity.DrainTextAsync(reader, 256, CancellationToken.None));
            return process.WaitForExit(3_000) && output.Wait(500) ? output.Result : null;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or AggregateException)
        {
            return null;
        }
        finally
        {
            ProcessSecurity.TryKill(process);
            process?.Dispose();
        }
    }

    /// <summary>Whether the official CLI is present, for the error shown once every Gemini path failed.</summary>
    internal static bool IsInstalled() => FindExecutable() is not null;

    private static string? FindExecutable()
    {
        var configured = Environment.GetEnvironmentVariable("ANTIGRAVITY_CLI_PATH")?.Trim().Trim('"');
        if (!string.IsNullOrWhiteSpace(configured) &&
            Path.IsPathFullyQualified(configured) &&
            File.Exists(configured))
        {
            return Path.GetFullPath(configured);
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var wellKnown = GetWellKnownExecutablePaths(userProfile, localAppData);
        if (wellKnown[0] is { } extensionBackend &&
            Path.IsPathFullyQualified(extensionBackend) &&
            File.Exists(extensionBackend))
        {
            return extensionBackend;
        }

        var fromPath = ProcessSecurity.FindAbsoluteExecutableOnPath("agy.exe");
        if (fromPath is not null)
        {
            return fromPath;
        }

        return wellKnown
            .Skip(1)
            .FirstOrDefault(path => Path.IsPathFullyQualified(path) && File.Exists(path));
    }

    internal static IReadOnlyList<string> GetWellKnownExecutablePaths(
        string userProfile,
        string localAppData) =>
        new[]
        {
            Path.Combine(userProfile, ".gemini", "bin", "agy.exe"),
            Path.Combine(localAppData, "agy", "bin", "agy.exe"),
        };

    private static Task<JsonDocument?> TryPostAsync(
        HttpClient client,
        string method,
        string body,
        CancellationToken cancellationToken) =>
        TryPostAsync(client, _hubPort, _hubToken, method, body, null, cancellationToken);

    private static async Task<JsonDocument?> TryPostAsync(
        HttpClient client,
        ushort port,
        string token,
        string method,
        string body,
        TimeSpan? timeout,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (timeout is { } limit)
        {
            deadline.CancelAfter(limit);
        }

        try
        {
            // A hub listens on loopback without TLS. It is reachable only from this machine and is
            // gated by its CSRF token: the one minted for UsageAI's own hub, or the one a discovered
            // hub's command line carries, sent only to the port that process owns.
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"http://127.0.0.1:{port}/exa.language_server_pb.LanguageServerService/{method}"));
            request.Headers.Add("Connect-Protocol-Version", "1");
            request.Headers.Add("X-Codeium-Csrf-Token", token);
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                deadline.Token);
            return response.IsSuccessStatusCode
                ? await SecureHttp.ReadJsonDocumentAsync(response, deadline.Token)
                : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static UsageSnapshot CreateSnapshot(
        IReadOnlyList<UsageMetric> metrics,
        string? plan,
        string? accountEmail) =>
        new(
            string.IsNullOrWhiteSpace(plan) ? "Antigravity" : plan,
            metrics,
            DateTimeOffset.Now,
            "gemini",
            "Google Gemini",
            accountEmail);

    private static bool TryFindQuotaContainer(
        JsonElement element,
        int depth,
        out JsonElement container)
    {
        if (depth > 12)
        {
            container = default;
            return false;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            if (GeminiUsageClient.ParseQuotaSummaryResponse(element).Count > 0)
            {
                container = element;
                return true;
            }

            foreach (var property in element.EnumerateObject())
            {
                if (TryFindQuotaContainer(property.Value, depth + 1, out container))
                {
                    return true;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                if (TryFindQuotaContainer(item, depth + 1, out container))
                {
                    return true;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.String &&
                 element.GetString() is { } nested &&
                 nested.Length <= MaxOutputCharacters)
        {
            try
            {
                using var nestedDocument = JsonDocument.Parse(nested);
                if (TryFindQuotaContainer(nestedDocument.RootElement, depth + 1, out var nestedContainer))
                {
                    container = nestedContainer.Clone();
                    return true;
                }
            }
            catch (JsonException)
            {
            }
        }

        container = default;
        return false;
    }

    private static string? FindString(JsonElement element, params string[] names)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (names.Contains(property.Name, StringComparer.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.String)
                {
                    return property.Value.GetString();
                }

                var nested = FindString(property.Value, names);
                if (!string.IsNullOrWhiteSpace(nested))
                {
                    return nested;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var nested = FindString(item, names);
                if (!string.IsNullOrWhiteSpace(nested))
                {
                    return nested;
                }
            }
        }

        return null;
    }

    private static void TryKillOwnedProcesses(IEnumerable<int> processIds, DateTime startedAtUtc)
    {
        foreach (var processId in processIds.Distinct())
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                var name = process.ProcessName;
                if (process.StartTime.ToUniversalTime() >= startedAtUtc.AddSeconds(-2) &&
                    IsOwnedProcessName(name))
                {
                    ProcessSecurity.TryKill(process);
                }
            }
            catch (ArgumentException)
            {
            }
            catch (InvalidOperationException)
            {
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
        }
    }

    internal static bool IsOwnedProcessName(string name) =>
        name.Equals("agy", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("antigravity", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("language_server", StringComparison.OrdinalIgnoreCase);

    private static async Task<string?> TryReadCompletedOutputAsync(Task<string>? task)
    {
        if (task is null)
        {
            return null;
        }

        try
        {
            return await task.WaitAsync(TimeSpan.FromSeconds(1));
        }
        catch
        {
            return null;
        }
    }

    private sealed record OwnedPort(int Pid, ushort Port);
}
