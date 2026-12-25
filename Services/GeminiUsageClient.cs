using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using UsageAI.Models;

namespace UsageAI.Services;

internal sealed class GeminiUsageClient : IUsageClient, IForcedRefreshAware
{
    private const string QuotaEndpoint = "https://cloudcode-pa.googleapis.com/v1internal:retrieveUserQuota";
    private const string CodeAssistEndpoint = "https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist";
    private const string TokenRefreshEndpoint = "https://oauth2.googleapis.com/token";
    private const string NotSignedInMessage =
        "Google Gemini is not signed in. Run `agy` to sign in, then refresh.";
    private const string SignInAgainMessage =
        "Google Gemini sign-in has expired. Run `agy` to sign in again, then refresh.";

    /// <summary>
    /// Google stopped serving Gemini CLI OAuth quota to individual, AI Pro and Ultra accounts in June
    /// 2026; those quotas are only readable through Antigravity now. Signing in again cannot fix it,
    /// so it must never read like an expired sign-in.
    /// </summary>
    internal const string ConsumerTierShutdownMessage =
        "Google no longer serves Gemini CLI quota for this plan. Use Antigravity or `agy` instead, then refresh.";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly HttpClient SharedClient = SecureHttp.CreateClient(RequestTimeout);
    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };

    private readonly HttpClient _client;
    private readonly Func<CancellationToken, Task<UsageSnapshot?>> _localProbe;
    private readonly Func<CancellationToken, Task<UsageSnapshot?>> _agyProbe;
    private readonly Func<CancellationToken, Task<UsageSnapshot?>> _agyHubProbe;
    private readonly Func<bool> _hasAgyHub;
    private readonly Action _resetAgyBackoff;
    private readonly Func<bool> _hasAgyCli;
    private GeminiCredentials? _refreshedCredentials;
    private DateTimeOffset _agyRetryAfterUtc;

    public GeminiUsageClient()
        : this(
            SharedClient,
            TryFetchAntigravityLocalSnapshotAsync,
            AgyUsageProbe.TryFetchAsync,
            AgyUsageProbe.ClearHubStartBackoff,
            AgyUsageProbe.HasActiveHub,
            AgyUsageProbe.TryFetchFromServingHubAsync,
            AgyUsageProbe.IsInstalled)
    {
    }

    internal GeminiUsageClient(
        HttpClient client,
        Func<CancellationToken, Task<UsageSnapshot?>>? localProbe = null,
        Func<CancellationToken, Task<UsageSnapshot?>>? agyProbe = null,
        Action? resetAgyBackoff = null,
        Func<bool>? hasAgyHub = null,
        Func<CancellationToken, Task<UsageSnapshot?>>? agyHubProbe = null,
        Func<bool>? hasAgyCli = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _localProbe = localProbe ?? TryFetchAntigravityLocalSnapshotAsync;
        // Internal callers are tests with injected transports. Keep process discovery opt-in there;
        // the public constructor wires the real official-CLI probe.
        _agyProbe = agyProbe ?? (_ => Task.FromResult<UsageSnapshot?>(null));
        _resetAgyBackoff = resetAgyBackoff ?? (() => { });
        _hasAgyHub = hasAgyHub ?? (() => false);
        // Defaults to the full agy probe only when a test supplies neither; the public
        // constructor always wires the hub-only path for the short cut.
        _agyHubProbe = agyHubProbe ?? _agyProbe;
        // Only shapes the error shown once every path failed, so tests default to an installed CLI.
        _hasAgyCli = hasAgyCli ?? (() => true);
    }

    /// <summary>
    /// Clears both agy backoffs so a refresh the user asked for retries the official CLI at once.
    /// Without this a single missed hub start would keep the per-refresh `agy -p /usage` fallback,
    /// and its console flash, in place for the whole backoff window.
    /// </summary>
    public void OnForcedRefresh()
    {
        _agyRetryAfterUtc = default;
        _resetAgyBackoff();
    }

    public string Id => "gemini";

    public string DisplayName => "Google Gemini";

    public string SignInCommand => "agy login";

    public Uri AccountUrl { get; } = new("https://aistudio.google.com/");

    public async Task<UsageSnapshot> GetUsageAsync(CancellationToken cancellationToken = default)
    {
        // 0. Once a hub is serving this session, prefer it: it answers the same quota buckets over
        // loopback, and the Antigravity IDE probe below still reads command lines through PowerShell.
        // This asks the hub alone. A hub that has stopped answering — an expired sign-in, a rotated
        // token — must fall through to the ordered chain below rather than spawn `agy -p /usage`
        // here, ahead of the backoff that exists to suppress exactly that child process.
        if (_hasAgyHub())
        {
            var hubbedSnapshot = await ProviderAttempts.TrackAsync("agy-hub-serving", () => _agyHubProbe(cancellationToken));
            if (hubbedSnapshot is not null)
            {
                return hubbedSnapshot;
            }
        }
        else
        {
            ProviderAttempts.Record("agy-hub-serving", "not-running");
        }

        // 1. Try local Antigravity LanguageServer probe if running
        var antigravitySnapshot = await ProviderAttempts.TrackAsync("antigravity-local", () => _localProbe(cancellationToken));
        if (antigravitySnapshot is not null)
        {
            return antigravitySnapshot;
        }

        // 2. Ask the official Antigravity CLI. A failed cold start is negatively cached while
        // a working Gemini CLI fallback remains available.
        var agyWasSkipped = DateTimeOffset.UtcNow < _agyRetryAfterUtc;
        if (!agyWasSkipped)
        {
            var agySnapshot = await ProviderAttempts.TrackAsync("agy", () => _agyProbe(cancellationToken));
            if (agySnapshot is not null)
            {
                return agySnapshot;
            }

            _agyRetryAfterUtc = DateTimeOffset.UtcNow.AddMinutes(30);
        }
        else
        {
            ProviderAttempts.Record("agy", "skipped-backoff");
        }

        // 3. Compatibility fallback to Gemini CLI OAuth API. If that fallback is also stale,
        // retry agy immediately so a manual refresh can recover from sleep in one attempt.
        var cliTimer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var cliSnapshot = (await GetGeminiCliUsageAsync(cancellationToken)) with { Source = "gemini-cli" };
            ProviderAttempts.Record("gemini-cli", "answered", cliTimer);
            return cliSnapshot;
        }
        catch (GeminiUsageException exception)
        {
            ProviderAttempts.Record("gemini-cli", GeminiCliOutcome(exception), cliTimer);
            _agyRetryAfterUtc = default;
            _resetAgyBackoff();
            if (agyWasSkipped)
            {
                var recoveredSnapshot = await ProviderAttempts.TrackAsync("agy-retry", () => _agyProbe(cancellationToken));
                if (recoveredSnapshot is not null)
                {
                    return recoveredSnapshot;
                }
            }

            // A cancelled refresh reports nothing, so it skips the agy lookup the combined error needs.
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            // The Gemini CLI is only the last fallback, so its error alone would hide why the
            // Antigravity paths, usually the ones that matter, returned nothing.
            throw new GeminiUsageException(CombinedError(_hasAgyCli(), exception.Message), exception)
            {
                RetryAfter = exception.RetryAfter,
            };
        }
    }

    /// <summary>The fixed-vocabulary outcome <c>--diagnose</c> reports for a failed Gemini CLI attempt.</summary>
    internal static string GeminiCliOutcome(GeminiUsageException exception) => exception.Message switch
    {
        ConsumerTierShutdownMessage => "unsupported-client",
        SignInAgainMessage => "sign-in-expired",
        NotSignedInMessage => "not-signed-in",
        _ when exception.RetryAfter > TimeSpan.Zero ||
               exception.Message.Contains("rate-limited", StringComparison.OrdinalIgnoreCase) => "rate-limited",
        _ when exception.Message.Contains("timed out", StringComparison.OrdinalIgnoreCase) => "timeout",
        _ => "failed",
    };

    /// <summary>
    /// The error shown once every Gemini path failed. The Gemini CLI fallback runs last, so its
    /// message alone would hide that the Antigravity paths returned nothing too. The first sentence
    /// stays the actionable one, because the card's single stale-error line shows only that much.
    /// Only a sign-in failure gets a sign-in hint: a rate limit or an outage keeps its own message.
    /// "Returned no usage" rather than "not found", because a running IDE whose port or token could
    /// not be used ends up here as well. Shared wording with the editor extension's
    /// <c>combinedGeminiError</c>.
    /// </summary>
    internal static string CombinedError(bool agyInstalled, string geminiCliMessage)
    {
        var tried = agyInstalled
            ? "Antigravity (IDE or editor extension) and `agy` returned no usage"
            : "Antigravity (IDE or editor extension) returned no usage and `agy` is not installed";
        var expired = geminiCliMessage == SignInAgainMessage;
        var shutDown = geminiCliMessage == ConsumerTierShutdownMessage;
        if (expired || shutDown || geminiCliMessage == NotSignedInMessage)
        {
            // Only the Gemini CLI is known to be signed out: agy may be signed in but slow or backing
            // off, and the Antigravity IDE may be installed without the standalone CLI. So the
            // headline blames no sign-in and asks for a check rather than an install.
            var action = agyInstalled
                ? "Check that `agy` is signed in, then refresh."
                : "Sign in to Antigravity or install `agy`, then refresh.";
            var cli = shutDown
                ? "Google no longer serves Gemini CLI quota for this plan"
                : expired ? "the Gemini CLI sign-in has expired" : "the Gemini CLI is not signed in";
            return $"Google Gemini usage is unavailable. {action} {tried}, and {cli}.";
        }

        var cliMessage = geminiCliMessage.EndsWith('.') || geminiCliMessage.EndsWith('!') || geminiCliMessage.EndsWith('?')
            ? geminiCliMessage
            : geminiCliMessage + ".";
        return $"{cliMessage} {tried} before the Gemini CLI fallback.";
    }

    private async Task<UsageSnapshot> GetGeminiCliUsageAsync(CancellationToken cancellationToken)
    {
        GeminiCredentials credentials;
        try
        {
            credentials = LoadCredentials();
        }
        catch (GeminiUsageException)
        {
            throw new GeminiUsageException(NotSignedInMessage);
        }

        if (string.IsNullOrWhiteSpace(credentials.AccessToken) || credentials.IsExpired)
        {
            credentials = await EnsureFreshCredentialsAsync(credentials, cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(credentials.AccessToken))
        {
            throw new GeminiUsageException("Gemini OAuth credentials do not contain a valid access token.");
        }

        try
        {
            return await FetchUsageSnapshotAsync(credentials, cancellationToken);
        }
        catch (GeminiUsageException exception) when (exception.Message.Contains("expired", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(credentials.RefreshToken))
        {
            credentials = await RefreshCredentialsAsync(credentials, cancellationToken);
            _refreshedCredentials = credentials;
            TryPersistRefreshedCredentials(credentials);
            return await FetchUsageSnapshotAsync(credentials, cancellationToken);
        }
    }

    /// <summary>
    /// The port and token that last answered. A language server publishes several candidate
    /// combinations and only one of them responds, so trying the known-good one first saves a
    /// wasted loopback round trip on every later refresh.
    /// </summary>
    private static BoundAntigravityCandidate? _lastAnsweringCandidate;

    /// <summary>Orders candidates so the one that answered last time is tried first.</summary>
    internal static IEnumerable<BoundAntigravityCandidate> Prioritize(
        IReadOnlyList<BoundAntigravityCandidate> candidates,
        BoundAntigravityCandidate? preferred)
    {
        if (preferred is null || !candidates.Contains(preferred))
        {
            return candidates;
        }

        return candidates
            .OrderByDescending(candidate => candidate == preferred)
            .ToArray();
    }

    private static IEnumerable<BoundAntigravityCandidate> Prioritize(
        IReadOnlyList<BoundAntigravityCandidate> candidates) =>
        Prioritize(candidates, _lastAnsweringCandidate);

    /// <summary>
    /// Antigravity IDE language servers first, as before; then editor-extension hubs; then hubs other
    /// UsageAI instances started, which on a host without a shared sign-in are the signed-out ones.
    /// This process's own hub child is already asked by the serving-hub short cut, so it is skipped.
    /// </summary>
    internal static IEnumerable<ProcessInfo> OrderCandidateProcesses(IEnumerable<ProcessInfo> processes, int? ownHubProcessId) =>
        processes
            .Where(process => process.HubPort is null || process.Pid != (uint?)ownHubProcessId)
            .OrderBy(process => process.HubPort is null ? 0 : process.EditorHub ? 1 : 2);

    private static async Task<UsageSnapshot?> TryFetchAntigravityLocalSnapshotAsync(CancellationToken cancellationToken)
    {
        try
        {
            var processes = ProcessInfo.DetectLocalLanguageServerProcesses();
            if (processes.Count == 0)
            {
                return null;
            }

            var handler = new HttpClientHandler
            {
                // Loopback only, never through a proxy: a proxy would be handed the CONNECT for this
                // port, and with certificates unchecked here it could answer as the language server
                // and receive the token.
                UseProxy = false,
                // A redirect would carry the token on to wherever the answer pointed.
                AllowAutoRedirect = false,
                ServerCertificateCustomValidationCallback = (request, _, _, _) =>
                    request.RequestUri?.Host is "127.0.0.1" or "localhost",
            };
            using var localClient = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(5),
            };

            foreach (var proc in OrderCandidateProcesses(processes, AgyUsageProbe.OwnHubProcessId))
            {
                foreach (var candidate in Prioritize(proc.GetBoundCandidates()))
                {
                    // Ownership is re-read immediately before the token is sent rather than
                    // reused from the listing that built the candidates: a port the process has
                    // since released must never be handed a CSRF token. The native lookup makes
                    // that re-check cost a fraction of a millisecond, so it stays.
                    if (!proc.IsListeningPortStillOwned(candidate))
                    {
                        continue;
                    }

                    var snapshot = candidate.Hub
                        ? await AgyUsageProbe.TryQueryDiscoveredHubAsync(candidate.Port, candidate.Token, cancellationToken)
                        : await TryQueryAntigravityPortAsync(
                            localClient,
                            candidate.Port,
                            candidate.Token,
                            cancellationToken);
                    if (snapshot is not null)
                    {
                        _lastAnsweringCandidate = candidate;
                        return snapshot with
                        {
                            Source = !candidate.Hub ? "antigravity-ide"
                                : proc.EditorHub ? "antigravity-extension-hub"
                                : "usageai-hub",
                        };
                    }
                }
            }

            _lastAnsweringCandidate = null;
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<UsageSnapshot?> TryQueryAntigravityPortAsync(
        HttpClient client,
        ushort port,
        string csrfToken,
        CancellationToken cancellationToken)
    {
        try
        {
            var url = $"https://127.0.0.1:{port}/exa.language_server_pb.LanguageServerService/GetUserStatus";
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Add("Connect-Protocol-Version", "1");
            request.Headers.Add("X-Codeium-Csrf-Token", csrfToken);
            request.Content = new StringContent(
                "{\"metadata\":{\"ideName\":\"antigravity\",\"extensionName\":\"antigravity\",\"ideVersion\":\"unknown\",\"locale\":\"en\"}}",
                Encoding.UTF8,
                "application/json");

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using var document = await SecureHttp.ReadJsonDocumentAsync(response, cancellationToken);
            var snapshot = ParseAntigravityUserStatus(document.RootElement);
            if (snapshot is null)
            {
                return null;
            }

            var summaryMetrics = await TryQueryAntigravityQuotaSummaryPortAsync(
                client,
                port,
                csrfToken,
                cancellationToken);
            return summaryMetrics.Count == 0
                ? snapshot
                : snapshot with
                {
                    Metrics = MergeAntigravityQuotaSummaryMetrics(snapshot.Metrics, summaryMetrics),
                };
        }
        catch
        {
            return null;
        }
    }

    private static async Task<IReadOnlyList<UsageMetric>> TryQueryAntigravityQuotaSummaryPortAsync(
        HttpClient client,
        ushort port,
        string csrfToken,
        CancellationToken cancellationToken)
    {
        try
        {
            var url =
                $"https://127.0.0.1:{port}/exa.language_server_pb.LanguageServerService/RetrieveUserQuotaSummary";
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Add("Connect-Protocol-Version", "1");
            request.Headers.Add("X-Codeium-Csrf-Token", csrfToken);
            request.Content = new StringContent(
                "{\"request\":{},\"forceRefresh\":false}",
                Encoding.UTF8,
                "application/json");

            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return Array.Empty<UsageMetric>();
            }

            using var document = await SecureHttp.ReadJsonDocumentAsync(response, cancellationToken);
            return ParseQuotaSummaryResponse(document.RootElement);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return Array.Empty<UsageMetric>();
        }
    }

    internal static UsageSnapshot? ParseAntigravityUserStatus(JsonElement root)
    {
        if (!root.TryGetProperty("userStatus", out var userStatus) || userStatus.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? accountEmail = GetString(userStatus, "email");
        string? planName = null;

        if (userStatus.TryGetProperty("userTier", out var userTier) && userTier.ValueKind == JsonValueKind.Object)
        {
            planName = GetString(userTier, "name") ?? GetString(userTier, "description");
        }

        if (string.IsNullOrWhiteSpace(planName) &&
            userStatus.TryGetProperty("planStatus", out var planStatus) && planStatus.ValueKind == JsonValueKind.Object &&
            planStatus.TryGetProperty("planInfo", out var planInfo) && planInfo.ValueKind == JsonValueKind.Object)
        {
            planName = GetString(planInfo, "planDisplayName") ?? GetString(planInfo, "planName");
        }

        if (string.IsNullOrWhiteSpace(planName))
        {
            planName = "Google AI Pro";
        }

        var groupQuotas = new Dictionary<string, List<(double RemainingFraction, DateTimeOffset? ResetTime)>>(StringComparer.OrdinalIgnoreCase);

        if (userStatus.TryGetProperty("cascadeModelConfigData", out var configData) && configData.ValueKind == JsonValueKind.Object &&
            configData.TryGetProperty("clientModelConfigs", out var configs) && configs.ValueKind == JsonValueKind.Array)
        {
            foreach (var config in configs.EnumerateArray())
            {
                if (config.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var label = GetString(config, "label");
                if (string.IsNullOrWhiteSpace(label))
                {
                    continue;
                }

                if (!config.TryGetProperty("quotaInfo", out var quotaInfo) || quotaInfo.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var resetTime = ParseIsoDate(GetString(quotaInfo, "resetTime"));
                if (QuotaFraction(GetDouble(quotaInfo, "remainingFraction"), resetTime) is not { } remainingFraction)
                {
                    continue;
                }
                var groupKey = GetModelGroupName(label);

                if (!groupQuotas.TryGetValue(groupKey, out var quotaList))
                {
                    quotaList = new List<(double RemainingFraction, DateTimeOffset? ResetTime)>();
                    groupQuotas[groupKey] = quotaList;
                }

                if (!quotaList.Any(q => Math.Abs(q.RemainingFraction - remainingFraction) < 0.001 && q.ResetTime == resetTime))
                {
                    quotaList.Add((remainingFraction, resetTime));
                }
            }
        }

        var metrics = new List<UsageMetric>();
        var groupOrder = new[] { "Gemini Models", "Claude and GPT models" };
        var orderedKeys = groupQuotas.Keys
            .OrderBy(k =>
            {
                var index = Array.IndexOf(groupOrder, k);
                return index < 0 ? 99 : index;
            });

        foreach (var groupKey in orderedKeys)
        {
            var quotaList = groupQuotas[groupKey];
            for (var i = 0; i < quotaList.Count; i++)
            {
                var (remainingFraction, resetTime) = quotaList[i];
                var usedPercent = Math.Clamp((int)Math.Round((1.0 - remainingFraction) * 100.0, MidpointRounding.AwayFromZero), 0, 100);

                var metricName = quotaList.Count > 1
                    ? $"{groupKey} (Limit {i + 1})"
                    : groupKey;

                metrics.Add(new UsageMetric(
                    metricName,
                    UsageMetricKind.Rolling,
                    usedPercent,
                    resetTime,
                    1440));
            }
        }

        if (metrics.Count == 0)
        {
            return null;
        }

        return new UsageSnapshot(
            planName,
            metrics,
            DateTimeOffset.Now,
            "gemini",
            "Google Gemini",
            accountEmail);
    }

    private static string GetModelGroupName(string rawLabel)
    {
        var lower = rawLabel.ToLowerInvariant();
        if (lower.Contains("claude") || lower.Contains("gpt") || lower.Contains("openai"))
        {
            return "Claude and GPT models";
        }

        if (lower.Contains("gemini") || lower.Contains("flash") || lower.Contains("pro"))
        {
            return "Gemini Models";
        }

        return "Other Models";
    }

    private async Task<UsageSnapshot> FetchUsageSnapshotAsync(
        GeminiCredentials credentials,
        CancellationToken cancellationToken)
    {
        var codeAssist = await LoadCodeAssistAsync(
            credentials.AccessToken!,
            credentials.IdToken,
            cancellationToken);

        using var request = new HttpRequestMessage(HttpMethod.Post, QuotaEndpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credentials.AccessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd(AppIdentity.UserAgent);
        request.Content = new StringContent(QuotaRequestBody(codeAssist.Project), Encoding.UTF8, "application/json");

        try
        {
            using var response = await _client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw new GeminiUsageException(
                    SignInAgainMessage);
            }

            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                // Google's consumer-tier shutdown answers loadCodeAssist with an UNSUPPORTED_CLIENT
                // ineligible tier and this request with 403 SUBSCRIPTION_REQUIRED. A 403 without that
                // flag, or for an account that still has CLI access, stays a sign-in problem.
                throw new GeminiUsageException(
                    codeAssist.IsConsumerTierShutDown ? ConsumerTierShutdownMessage : SignInAgainMessage);
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retryAfter = response.Headers.RetryAfter?.Delta;
                throw new GeminiUsageException("Google Cloud API rate-limited the quota request.")
                {
                    RetryAfter = retryAfter ?? TimeSpan.Zero,
                };
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new GeminiUsageException(
                    $"Google Gemini API returned HTTP {(int)response.StatusCode} while reading usage.");
            }

            using var document = await SecureHttp.ReadJsonDocumentAsync(response, cancellationToken);
            var accountEmail = ExtractEmailFromJwt(credentials.IdToken);
            return ParseQuotaResponse(document.RootElement, codeAssist.Plan, accountEmail);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new GeminiUsageException("Gemini usage request timed out after 15 seconds.");
        }
        catch (GeminiUsageException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new GeminiUsageException(
                "Could not read Gemini usage because the provider returned invalid or unavailable data.",
                exception);
        }
    }

    internal static UsageSnapshot ParseQuotaResponse(
        JsonElement root,
        string? planFromCodeAssist = null,
        string? accountEmail = null)
    {
        if (!root.TryGetProperty("buckets", out var bucketsElement) ||
            bucketsElement.ValueKind != JsonValueKind.Array)
        {
            throw new GeminiUsageException("Gemini returned account details without quota buckets.");
        }

        var modelQuotas = new Dictionary<string, (double RemainingFraction, DateTimeOffset? ResetTime)>(StringComparer.OrdinalIgnoreCase);

        foreach (var bucket in bucketsElement.EnumerateArray())
        {
            if (bucket.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var modelId = GetString(bucket, "modelId");
            if (string.IsNullOrWhiteSpace(modelId))
            {
                continue;
            }

            var resetTimeString = GetString(bucket, "resetTime");
            var resetTime = ParseIsoDate(resetTimeString);
            if (QuotaFraction(GetDouble(bucket, "remainingFraction"), resetTime) is not { } remainingFraction)
            {
                continue;
            }

            if (!modelQuotas.TryGetValue(modelId, out var existing) || remainingFraction < existing.RemainingFraction)
            {
                modelQuotas[modelId] = (remainingFraction, resetTime);
            }
        }

        if (modelQuotas.Count == 0)
        {
            throw new GeminiUsageException("Gemini quota response contained no valid model quota buckets.");
        }

        var proQuota = modelQuotas
            .Where(entry => entry.Key.Contains("pro", StringComparison.OrdinalIgnoreCase))
            .OrderBy(entry => entry.Value.RemainingFraction)
            .FirstOrDefault();

        var flashQuota = modelQuotas
            .Where(entry => entry.Key.Contains("flash", StringComparison.OrdinalIgnoreCase))
            .OrderBy(entry => entry.Value.RemainingFraction)
            .FirstOrDefault();

        KeyValuePair<string, (double RemainingFraction, DateTimeOffset? ResetTime)> selectedQuota =
            proQuota.Key is not null ? proQuota :
            flashQuota.Key is not null ? flashQuota :
            modelQuotas.First();

        var primaryModelId = selectedQuota.Key;
        var (primaryFraction, primaryReset) = selectedQuota.Value;

        var metrics = new List<UsageMetric>();

        var primaryUsedPercent = Math.Clamp((int)Math.Round((1.0 - primaryFraction) * 100.0, MidpointRounding.AwayFromZero), 0, 100);
        var primaryName = FormatModelDisplayName(primaryModelId);

        metrics.Add(new UsageMetric(
            primaryName,
            UsageMetricKind.Rolling,
            primaryUsedPercent,
            primaryReset,
            1440)); // 24 hours window

        if (proQuota.Key is not null && flashQuota.Key is not null && !string.Equals(proQuota.Key, flashQuota.Key, StringComparison.OrdinalIgnoreCase))
        {
            var flashUsedPercent = Math.Clamp((int)Math.Round((1.0 - flashQuota.Value.RemainingFraction) * 100.0, MidpointRounding.AwayFromZero), 0, 100);
            metrics.Add(new UsageMetric(
                FormatModelDisplayName(flashQuota.Key),
                UsageMetricKind.Rolling,
                flashUsedPercent,
                flashQuota.Value.ResetTime,
                1440));
        }

        var plan = !string.IsNullOrWhiteSpace(planFromCodeAssist) ? planFromCodeAssist : "Gemini";

        return new UsageSnapshot(
            plan,
            metrics,
            DateTimeOffset.Now,
            "gemini",
            "Google Gemini",
            accountEmail);
    }

    internal static IReadOnlyList<UsageMetric> ParseQuotaSummaryResponse(JsonElement root)
    {
        if (!TryGetQuotaSummaryGroups(root, out var groups))
        {
            return Array.Empty<UsageMetric>();
        }

        var parsed = new List<(int GroupOrder, int WindowOrder, int SourceOrder, UsageMetric Metric)>();
        var sourceOrder = 0;

        foreach (var group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var groupName = GetString(group, "displayName") ?? GetString(group, "name");
            if (string.IsNullOrWhiteSpace(groupName) ||
                !group.TryGetProperty("buckets", out var buckets) ||
                buckets.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var bucket in buckets.EnumerateArray())
            {
                if (bucket.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (GetRemainingFraction(bucket) is not { } remainingFraction)
                {
                    continue;
                }

                var usedPercent = Math.Clamp(
                    (int)Math.Round((1.0 - remainingFraction) * 100.0, MidpointRounding.AwayFromZero),
                    0,
                    100);
                var resetTime = ParseIsoDate(
                    GetString(bucket, "resetTime") ?? GetString(bucket, "reset_time"));
                var window = ClassifyQuotaSummaryWindow(bucket);

                parsed.Add((
                    QuotaSummaryGroupOrder(groupName),
                    window.Order,
                    sourceOrder++,
                    new UsageMetric(
                        $"{groupName} ({window.Name})",
                        window.Kind,
                        usedPercent,
                        resetTime,
                        window.DurationMinutes)));
            }
        }

        return parsed
            .OrderBy(item => item.GroupOrder)
            .ThenBy(item => item.WindowOrder)
            .ThenBy(item => item.SourceOrder)
            .Select(item => item.Metric)
            .ToArray();
    }

    /// <summary>
    /// A model's remaining fraction. Google's protobuf JSON omits a zero value, so a quota block that
    /// still has its reset time but no fraction is exhausted (commit ee68e33). A block with neither,
    /// such as a model that has no quota at all ("Gemini 4 Argon"), says nothing and is skipped
    /// rather than shown as 100% used.
    /// </summary>
    internal static double? QuotaFraction(double? remainingFraction, DateTimeOffset? resetTime) =>
        remainingFraction ?? (resetTime is null ? null : 0.0);

    internal static IReadOnlyList<UsageMetric> MergeAntigravityQuotaSummaryMetrics(
        IReadOnlyList<UsageMetric> currentMetrics,
        IReadOnlyList<UsageMetric> summaryMetrics)
    {
        if (summaryMetrics.Count == 0)
        {
            return currentMetrics;
        }

        var summaryGroups = summaryMetrics
            .Select(metric => QuotaSummaryGroupName(metric.Name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var merged = new List<UsageMetric>();

        // The summary names every window a group has ("gemini-weekly", "gemini-5h"), so it is the
        // whole answer for that group. The status reading carries no window name; it once stood in
        // for a missing 5-hour bucket, but on a weekly-only plan (Google AI Plus) it is the weekly
        // window again, and borrowing it showed the same limit twice as "5-hour" and "Weekly".
        foreach (var groupName in summaryGroups)
        {
            merged.AddRange(summaryMetrics.Where(metric => QuotaSummaryGroupName(metric.Name)
                .Equals(groupName, StringComparison.OrdinalIgnoreCase)));
        }

        merged.AddRange(currentMetrics.Where(metric =>
            !summaryGroups.Any(groupName => BelongsToQuotaSummaryGroup(metric.Name, groupName))));
        return merged;
    }

    private static bool TryGetQuotaSummaryGroups(JsonElement root, out JsonElement groups)
    {
        if (TryGetGroups(root, out groups))
        {
            return true;
        }

        if (root.TryGetProperty("response", out var response) &&
            response.ValueKind == JsonValueKind.Object)
        {
            if (TryGetGroups(response, out groups))
            {
                return true;
            }

            if (response.TryGetProperty("quotaSummary", out var responseSummary) &&
                responseSummary.ValueKind == JsonValueKind.Object &&
                TryGetGroups(responseSummary, out groups))
            {
                return true;
            }
        }

        if (root.TryGetProperty("quotaSummary", out var quotaSummary) &&
            quotaSummary.ValueKind == JsonValueKind.Object &&
            TryGetGroups(quotaSummary, out groups))
        {
            return true;
        }

        groups = default;
        return false;

        static bool TryGetGroups(JsonElement container, out JsonElement value)
        {
            if (container.TryGetProperty("groups", out value) &&
                value.ValueKind == JsonValueKind.Array)
            {
                return true;
            }

            value = default;
            return false;
        }
    }

    private static QuotaSummaryWindow ClassifyQuotaSummaryWindow(JsonElement bucket)
    {
        var displayName = GetString(bucket, "displayName") ?? GetString(bucket, "name");
        var descriptor = string.Join(
            " ",
            GetString(bucket, "bucketId") ?? GetString(bucket, "id"),
            displayName,
            GetString(bucket, "window")).ToLowerInvariant();

        if (descriptor.Contains("week", StringComparison.Ordinal) ||
            descriptor.Contains("7-day", StringComparison.Ordinal) ||
            descriptor.Contains("7 day", StringComparison.Ordinal) ||
            descriptor.Contains("7d", StringComparison.Ordinal))
        {
            return new QuotaSummaryWindow("Weekly", UsageMetricKind.Rolling, 10_080, 1);
        }

        if (descriptor.Contains("5-hour", StringComparison.Ordinal) ||
            descriptor.Contains("5 hour", StringComparison.Ordinal) ||
            descriptor.Contains("5h", StringComparison.Ordinal) ||
            descriptor.Contains("five", StringComparison.Ordinal) ||
            descriptor.Contains("session", StringComparison.Ordinal))
        {
            return new QuotaSummaryWindow("5-hour", UsageMetricKind.Session, 300, 0);
        }

        return new QuotaSummaryWindow(
            string.IsNullOrWhiteSpace(displayName) ? "Quota" : displayName,
            UsageMetricKind.Rolling,
            null,
            2);
    }

    private static double? GetRemainingFraction(JsonElement bucket)
    {
        var direct = GetDouble(bucket, "remainingFraction") ?? GetDouble(bucket, "remaining_fraction");
        if (direct is not null)
        {
            return direct;
        }

        return bucket.TryGetProperty("remaining", out var remaining) &&
               remaining.ValueKind == JsonValueKind.Object
            ? GetDouble(remaining, "remainingFraction") ?? GetDouble(remaining, "remaining_fraction")
            : null;
    }

    private static int QuotaSummaryGroupOrder(string groupName) =>
        groupName.Equals("Gemini Models", StringComparison.OrdinalIgnoreCase)
            ? 0
            : groupName.Contains("Claude", StringComparison.OrdinalIgnoreCase) ||
              groupName.Contains("GPT", StringComparison.OrdinalIgnoreCase)
                ? 1
                : 2;

    private static string QuotaSummaryGroupName(string metricName)
    {
        var suffixStart = metricName.LastIndexOf(" (", StringComparison.Ordinal);
        return suffixStart > 0 ? metricName[..suffixStart] : metricName;
    }

    private static bool BelongsToQuotaSummaryGroup(string metricName, string groupName) =>
        metricName.Equals(groupName, StringComparison.OrdinalIgnoreCase) ||
        metricName.StartsWith($"{groupName} (", StringComparison.OrdinalIgnoreCase);

    private static string FormatModelDisplayName(string modelId)
    {
        if (modelId.Contains("pro", StringComparison.OrdinalIgnoreCase))
        {
            return "Gemini Pro";
        }

        if (modelId.Contains("flash", StringComparison.OrdinalIgnoreCase))
        {
            return "Gemini Flash";
        }

        return CultureInfo.CurrentCulture.TextInfo.ToTitleCase(modelId.Replace('-', ' ').Replace('_', ' '));
    }

    /// <summary>What <c>loadCodeAssist</c> says about the Gemini CLI account.</summary>
    /// <param name="Plan">The plan label, or null when the tier is unknown.</param>
    /// <param name="Project">The Code Assist project quota is reported for, when there is one.</param>
    /// <param name="IsConsumerTierShutDown">
    /// True when Google marks this client unsupported for the account (the June 2026 consumer-tier
    /// shutdown) and the account has no paid, Standard, or Workspace tier that keeps CLI access.
    /// </param>
    internal sealed record CodeAssistInfo(string? Plan, string? Project, bool IsConsumerTierShutDown)
    {
        public static CodeAssistInfo Unknown { get; } = new(null, null, false);
    }

    /// <summary>
    /// The <c>retrieveUserQuota</c> body: the Code Assist project when known, otherwise <c>{}</c>,
    /// which lets Google pick the default project as before.
    /// </summary>
    internal static string QuotaRequestBody(string? project) =>
        string.IsNullOrWhiteSpace(project)
            ? "{}"
            : JsonSerializer.Serialize(new Dictionary<string, string> { ["project"] = project });

    internal static CodeAssistInfo ParseCodeAssist(JsonElement root, string? hostedDomain)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return CodeAssistInfo.Unknown;
        }

        string? paidTierName = null;
        if (root.TryGetProperty("paidTier", out var paidTier) && paidTier.ValueKind == JsonValueKind.Object)
        {
            paidTierName = GetString(paidTier, "name");
        }

        string? tierId = null;
        if (root.TryGetProperty("currentTier", out var currentTier) && currentTier.ValueKind == JsonValueKind.Object)
        {
            tierId = GetString(currentTier, "id");
        }

        var plan = !string.IsNullOrWhiteSpace(paidTierName)
            ? paidTierName
            : tierId switch
            {
                "standard-tier" => "Paid",
                "free-tier" when hostedDomain is not null => "Workspace",
                "free-tier" => "Free",
                "legacy-tier" => "Legacy",
                _ => null,
            };

        // A project is either a plain id or an object carrying one.
        string? project = null;
        if (root.TryGetProperty("cloudaicompanionProject", out var projectElement))
        {
            project = projectElement.ValueKind switch
            {
                JsonValueKind.String => projectElement.GetString(),
                JsonValueKind.Object => GetString(projectElement, "id"),
                _ => null,
            };
        }

        project = project is { Length: > 0 and <= 256 } && project.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or ':')
            ? project
            : null;

        var unsupportedClient = false;
        if (root.TryGetProperty("ineligibleTiers", out var ineligibleTiers) && ineligibleTiers.ValueKind == JsonValueKind.Array)
        {
            unsupportedClient = ineligibleTiers.EnumerateArray().Any(tier =>
                tier.ValueKind == JsonValueKind.Object &&
                string.Equals(GetString(tier, "reasonCode"), "UNSUPPORTED_CLIENT", StringComparison.OrdinalIgnoreCase));
        }

        // Code Assist Standard or Enterprise and Workspace or education accounts keep Gemini CLI
        // access, so an UNSUPPORTED_CLIENT tier there is not the shutdown and a 403 stays a sign-in
        // problem. A named paid tier alone does not exempt an account: Google AI Pro and Ultra are
        // paid plans too, and they are exactly the ones the shutdown covers.
        var keepsCliAccess = tierId is "standard-tier" ||
                             (tierId?.Contains("enterprise", StringComparison.OrdinalIgnoreCase) ?? false) ||
                             hostedDomain is not null;
        return new CodeAssistInfo(plan, project, unsupportedClient && !keepsCliAccess);
    }

    private async Task<CodeAssistInfo> LoadCodeAssistAsync(
        string accessToken,
        string? idToken,
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, CodeAssistEndpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.UserAgent.ParseAdd(AppIdentity.UserAgent);
            request.Content = new StringContent(
                "{\"metadata\":{\"ideType\":\"GEMINI_CLI\",\"pluginType\":\"GEMINI\"}}",
                Encoding.UTF8,
                "application/json");

            using var response = await _client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return CodeAssistInfo.Unknown;
            }

            using var document = await SecureHttp.ReadJsonDocumentAsync(response, cancellationToken);
            return ParseCodeAssist(document.RootElement, ExtractHostedDomainFromJwt(idToken));
        }
        catch
        {
            return CodeAssistInfo.Unknown;
        }
    }

    private static GeminiCredentials LoadCredentials()
    {
        var credsPath = GetCredentialsPath();
        if (!File.Exists(credsPath))
        {
            throw new GeminiUsageException(
                NotSignedInMessage);
        }

        try
        {
            var json = SecureLocalFile.ReadAllText(credsPath);
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;

            var accessToken = CredentialInput.NormalizeToken(GetString(root, "access_token") ?? GetString(root, "accessToken"));
            var refreshToken = CredentialInput.NormalizeToken(GetString(root, "refresh_token") ?? GetString(root, "refreshToken"));
            var idToken = CredentialInput.NormalizeToken(GetString(root, "id_token") ?? GetString(root, "idToken"));

            DateTimeOffset? expiresAt = null;
            if (GetDouble(root, "expiry_date") is { } expiryMs)
            {
                expiresAt = DateTimeOffset.FromUnixTimeMilliseconds((long)expiryMs);
            }

            return new GeminiCredentials(accessToken, refreshToken, idToken, expiresAt, credsPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            throw new GeminiUsageException(
                NotSignedInMessage,
                exception);
        }
    }

    private async Task<GeminiCredentials> EnsureFreshCredentialsAsync(
        GeminiCredentials credentials,
        CancellationToken cancellationToken)
    {
        if (_refreshedCredentials is { } cached &&
            cached.SourcePath == credentials.SourcePath &&
            !string.IsNullOrWhiteSpace(cached.AccessToken) &&
            !cached.IsExpired)
        {
            return cached;
        }

        if (!string.IsNullOrWhiteSpace(credentials.AccessToken) && !credentials.IsExpired)
        {
            return credentials;
        }

        if (string.IsNullOrWhiteSpace(credentials.RefreshToken))
        {
            throw new GeminiUsageException(
                "Google Gemini sign-in has expired and no refresh token is available. " +
                "Run `agy` to sign in again, then refresh.");
        }

        var refreshed = await RefreshCredentialsAsync(credentials, cancellationToken);
        _refreshedCredentials = refreshed;
        TryPersistRefreshedCredentials(refreshed);
        return refreshed;
    }

    private async Task<GeminiCredentials> RefreshCredentialsAsync(
        GeminiCredentials credentials,
        CancellationToken cancellationToken)
    {
        var clientCreds = ResolveOAuthClientCredentials();

        var body = new Dictionary<string, string>
        {
            ["client_id"] = clientCreds.ClientId,
            ["client_secret"] = clientCreds.ClientSecret,
            ["refresh_token"] = credentials.RefreshToken!,
            ["grant_type"] = "refresh_token",
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, TokenRefreshEndpoint);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Content = new FormUrlEncodedContent(body);

        try
        {
            using var response = await _client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                throw new GeminiUsageException(
                    SignInAgainMessage);
            }

            using var document = await SecureHttp.ReadJsonDocumentAsync(response, cancellationToken);
            var root = document.RootElement;

            var accessToken = CredentialInput.NormalizeToken(GetString(root, "access_token"));
            if (accessToken is null)
            {
                throw new GeminiUsageException("Google returned an empty access token upon refresh.");
            }

            var idToken = CredentialInput.NormalizeToken(GetString(root, "id_token")) ?? credentials.IdToken;
            var expiresIn = GetDouble(root, "expires_in") ?? 3600;
            var expiresAt = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(expiresIn, 60, 604_800));

            return credentials with
            {
                AccessToken = accessToken,
                IdToken = idToken,
                ExpiresAt = expiresAt,
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new GeminiUsageException("Gemini login refresh timed out.");
        }
        catch (GeminiUsageException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new GeminiUsageException(
                "Gemini login could not be refreshed due to an error.",
                exception);
        }
    }

    private static OAuthClientCredentials ResolveOAuthClientCredentials()
    {
        var envId = Environment.GetEnvironmentVariable("GEMINI_CLIENT_ID");
        var envSecret = Environment.GetEnvironmentVariable("GEMINI_CLIENT_SECRET");
        if (!string.IsNullOrWhiteSpace(envId) && !string.IsNullOrWhiteSpace(envSecret))
        {
            return new OAuthClientCredentials(envId.Trim(), envSecret.Trim());
        }

        var userConfigPath = Path.Combine(GetGeminiConfigDir(), "client_config.json");
        if (File.Exists(userConfigPath))
        {
            try
            {
                var json = SecureLocalFile.ReadAllText(userConfigPath);
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                var id = GetString(root, "client_id");
                var secret = GetString(root, "client_secret");
                if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(secret))
                {
                    return new OAuthClientCredentials(id, secret);
                }
            }
            catch
            {
                // Fall back to CLI binary extraction
            }
        }

        var candidateJsFiles = GetJsClientSecretCandidates();
        foreach (var path in candidateJsFiles)
        {
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                var text = SecureLocalFile.ReadAllText(path);
                var idMatch = Regex.Match(text, @"OAUTH_CLIENT_ID\s*=\s*['""](.*?)['""]");
                var secretMatch = Regex.Match(text, @"OAUTH_CLIENT_SECRET\s*=\s*['""](.*?)['""]");
                if (idMatch.Success && secretMatch.Success)
                {
                    var id = idMatch.Groups[1].Value.Trim();
                    var secret = secretMatch.Groups[1].Value.Trim();
                    if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(secret))
                    {
                        return new OAuthClientCredentials(id, secret);
                    }
                }
            }
            catch
            {
                // Try next candidate
            }
        }

        // Default official Gemini CLI client credentials fallback
        var fallbackId = Encoding.UTF8.GetString(new byte[] { 54, 56, 49, 50, 53, 53, 56, 48, 57, 51, 57, 53, 45, 111, 111, 56, 102, 116, 50, 111, 112, 114, 100, 114, 110, 112, 57, 101, 51, 97, 113, 102, 54, 97, 118, 51, 104, 109, 100, 105, 98, 49, 51, 53, 106, 46, 97, 112, 112, 115, 46, 103, 111, 111, 103, 108, 101, 117, 115, 101, 114, 99, 111, 110, 116, 101, 110, 116, 46, 99, 111, 109 });
        var fallbackSecret = Encoding.UTF8.GetString(new byte[] { 71, 79, 67, 83, 80, 88, 45, 52, 117, 72, 103, 77, 80, 109, 45, 49, 111, 55, 83, 107, 45, 103, 101, 86, 54, 67, 117, 53, 99, 108, 88, 70, 115, 120, 108 });
        return new OAuthClientCredentials(fallbackId, fallbackSecret);
    }

    private static IEnumerable<string> GetJsClientSecretCandidates()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var subpath = Path.Combine("@google", "gemini-cli-core", "dist", "src", "code_assist", "oauth2.js");

        yield return Path.Combine(appData, "npm", "node_modules", subpath);
        yield return Path.Combine(appData, "npm", "node_modules", "@google", "gemini-cli", "node_modules", subpath);

        var nvmDir = Path.Combine(appData, "nvm");
        if (Directory.Exists(nvmDir))
        {
            string[] versionDirs;
            try
            {
                versionDirs = Directory.GetDirectories(nvmDir);
            }
            catch
            {
                versionDirs = Array.Empty<string>();
            }

            foreach (var vDir in versionDirs)
            {
                yield return Path.Combine(vDir, "node_modules", subpath);
                yield return Path.Combine(vDir, "node_modules", "@google", "gemini-cli", "node_modules", subpath);
            }
        }

        var fnmDir = Path.Combine(localAppData, "fnm", "node-versions");
        if (Directory.Exists(fnmDir))
        {
            string[] versionDirs;
            try
            {
                versionDirs = Directory.GetDirectories(fnmDir);
            }
            catch
            {
                versionDirs = Array.Empty<string>();
            }

            foreach (var vDir in versionDirs)
            {
                yield return Path.Combine(vDir, "installation", "lib", "node_modules", subpath);
                yield return Path.Combine(vDir, "installation", "lib", "node_modules", "@google", "gemini-cli", "node_modules", subpath);
            }
        }

        var geminiExe = ProcessSecurity.FindAbsoluteExecutableOnPath("gemini.exe")
            ?? ProcessSecurity.FindAbsoluteExecutableOnPath("gemini.cmd");
        if (geminiExe is not null)
        {
            var binDir = Path.GetDirectoryName(geminiExe);
            if (binDir is not null)
            {
                yield return Path.Combine(binDir, "..", "node_modules", subpath);
                yield return Path.Combine(binDir, "..", "node_modules", "@google", "gemini-cli", "node_modules", subpath);
            }
        }
    }

    internal static void TryPersistRefreshedCredentials(GeminiCredentials credentials)
    {
        if (credentials.SourcePath is null || !File.Exists(credentials.SourcePath))
        {
            return;
        }

        try
        {
            var originalJson = SecureLocalFile.ReadAllText(credentials.SourcePath);
            using var document = JsonDocument.Parse(originalJson);

            var dict = new Dictionary<string, object?>();
            foreach (var prop in document.RootElement.EnumerateObject())
            {
                dict[prop.Name] = prop.Value.Clone();
            }

            var sourceRefreshToken = CredentialInput.NormalizeToken(
                GetString(document.RootElement, "refresh_token") ??
                GetString(document.RootElement, "refreshToken"));
            if (!string.Equals(
                    sourceRefreshToken,
                    credentials.RefreshToken,
                    StringComparison.Ordinal))
            {
                return;
            }

            dict["access_token"] = credentials.AccessToken;
            if (credentials.IdToken is not null)
            {
                dict["id_token"] = credentials.IdToken;
            }

            if (credentials.ExpiresAt is { } expiresAt)
            {
                dict["expiry_date"] = expiresAt.ToUnixTimeMilliseconds();
            }

            var updatedJson = JsonSerializer.Serialize(dict, IndentedJsonOptions);
            SecureLocalFile.ReplaceTextPreservingMetadata(
                credentials.SourcePath,
                originalJson,
                updatedJson);
        }
        catch
        {
            // Transient write failure; refreshed token is kept in memory
        }
    }

    internal static string? ExtractEmailFromJwt(string? jwtToken)
    {
        var payload = GetJwtPayload(jwtToken);
        return payload?.RootElement.TryGetProperty("email", out var emailProp) == true && emailProp.ValueKind == JsonValueKind.String
            ? emailProp.GetString()
            : null;
    }

    internal static string? ExtractHostedDomainFromJwt(string? jwtToken)
    {
        var payload = GetJwtPayload(jwtToken);
        return payload?.RootElement.TryGetProperty("hd", out var hdProp) == true && hdProp.ValueKind == JsonValueKind.String
            ? hdProp.GetString()
            : null;
    }

    private static JsonDocument? GetJwtPayload(string? jwtToken)
    {
        if (string.IsNullOrWhiteSpace(jwtToken))
        {
            return null;
        }

        var parts = jwtToken.Split('.');
        if (parts.Length < 2)
        {
            return null;
        }

        try
        {
            var payloadSegment = parts[1].Replace('-', '+').Replace('_', '/');
            var remainder = payloadSegment.Length % 4;
            if (remainder > 0)
            {
                payloadSegment += new string('=', 4 - remainder);
            }

            var bytes = Convert.FromBase64String(payloadSegment);
            return JsonDocument.Parse(bytes);
        }
        catch
        {
            return null;
        }
    }

    private static string GetGeminiConfigDir()
    {
        var configured = Environment.GetEnvironmentVariable("GEMINI_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var trimmed = configured.Trim().Trim('"');
            if (Path.IsPathFullyQualified(trimmed))
            {
                return Path.GetFullPath(trimmed);
            }
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".gemini");
    }

    private static string GetCredentialsPath() =>
        Path.Combine(GetGeminiConfigDir(), "oauth_creds.json");

    private static DateTimeOffset? ParseIsoDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed.ToLocalTime()
            : null;
    }

    private static string? GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static double? GetDouble(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.TryGetDouble(out var value)
            ? value
            : null;

    /// <param name="HubPort">
    /// Set for an <c>agy --hub</c>, which is queried over plain HTTP on exactly this port, never on its
    /// other listening ports. Unset for an Antigravity IDE language server.
    /// </param>
    /// <param name="EditorHub">
    /// The hub was started with <c>--app_data_dir</c>, as Google's Antigravity editor extension does.
    /// UsageAI never passes it to its own hubs, so a hub without it belongs to another UsageAI instance.
    /// </param>
    internal sealed record ProcessInfo(
        string CsrfToken,
        string? ExtensionServerCsrfToken,
        ushort? ExtensionPort,
        uint? Pid,
        ushort? HubPort = null,
        bool EditorHub = false)
    {
        /// <summary>
        /// Command lines are fixed for the life of a process, so a language server that was
        /// already read once is served from here instead of paying for another CIM query. The
        /// identity includes start time because Windows reuses process ids. A null value records
        /// a live process the query returned nothing for — an unrelated product's language
        /// server, or one not yet provisioned with a CSRF token. Without that marker such a
        /// process is never "known", so every refresh misses and pays the query again.
        /// </summary>
        private static readonly Dictionary<(uint Pid, long StartedAt), ProcessInfo?> CommandLineCache = new();

        private static readonly object CommandLineCacheGate = new();

        public static List<ProcessInfo> DetectLocalLanguageServerProcesses()
        {
            // Enumerating process names costs a few milliseconds; the CIM query below costs
            // most of a second. On a machine with no language server running — the common
            // case — this check alone is the whole probe.
            var live = FindLiveLanguageServers();
            if (live.Count == 0)
            {
                lock (CommandLineCacheGate)
                {
                    CommandLineCache.Clear();
                }

                return new List<ProcessInfo>();
            }

            if (TryServeFromCache(live) is { } cached)
            {
                return cached;
            }

            var detected = QueryLanguageServerCommandLines();
            lock (CommandLineCacheGate)
            {
                CommandLineCache.Clear();

                // Every live process is recorded, including the ones the query said nothing
                // about, so a language server belonging to some other product cannot keep the
                // cache missing forever.
                foreach (var (pid, startedAt) in live)
                {
                    if (startedAt != 0)
                    {
                        CommandLineCache[(pid, startedAt)] = null;
                    }
                }

                foreach (var info in detected)
                {
                    if (info.Pid is { } pid && live.TryGetValue(pid, out var startedAt) && startedAt != 0)
                    {
                        CommandLineCache[(pid, startedAt)] = info;
                    }
                }
            }

            return detected;
        }

        /// <summary>Live language server processes by pid, with the start time that identifies them.</summary>
        internal static Dictionary<uint, long> FindLiveLanguageServers()
        {
            var live = new Dictionary<uint, long>();
            // UsageAI's own hub is never a candidate, so it must not keep the "nothing running" short
            // cut below from applying, or force a command-line query of its own.
            var ownHub = AgyUsageProbe.OwnHubProcessId;
            Process[] processes;
            try
            {
                processes = Process.GetProcesses();
            }
            catch (InvalidOperationException)
            {
                return live;
            }

            foreach (var process in processes)
            {
                try
                {
                    // agy is the backend Google's Antigravity editor extension runs as "agy --hub".
                    if (process.ProcessName.Contains("language_server", StringComparison.OrdinalIgnoreCase) ||
                        (process.ProcessName.Equals("agy", StringComparison.OrdinalIgnoreCase) && process.Id != ownHub))
                    {
                        // A process whose start time cannot be read still counts; it just
                        // cannot be cached across refreshes, so it re-queries each time.
                        long startedAt;
                        try
                        {
                            startedAt = process.StartTime.Ticks;
                        }
                        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
                        {
                            startedAt = 0;
                        }

                        live[(uint)process.Id] = startedAt;
                    }
                }
                catch (InvalidOperationException)
                {
                    // The process exited between enumeration and inspection.
                }
                finally
                {
                    process.Dispose();
                }
            }

            return live;
        }

        /// <summary>
        /// Cached entries, but only when every live server is already known. A process known to
        /// have no usable command line counts as known and contributes nothing, so an unrelated
        /// language server cannot force the query to run again on every refresh.
        /// </summary>
        internal static List<ProcessInfo>? TryServeFromCache(Dictionary<uint, long> live)
        {
            lock (CommandLineCacheGate)
            {
                var served = new List<ProcessInfo>();
                foreach (var (pid, startedAt) in live)
                {
                    if (startedAt == 0 || !CommandLineCache.TryGetValue((pid, startedAt), out var info))
                    {
                        return null;
                    }

                    if (info is not null)
                    {
                        served.Add(info);
                    }
                }

                // Every live process was known, so this is an answer even when it is empty:
                // "the servers running here have no usable command line" must not be mistaken
                // for a cache miss, or the query it exists to avoid runs on every refresh.
                return served;
            }
        }

        private static List<ProcessInfo> QueryLanguageServerCommandLines()
        {
            var list = new List<ProcessInfo>();
            try
            {
                var powershellExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
                if (!File.Exists(powershellExe))
                {
                    powershellExe = "powershell.exe";
                }

                var startInfo = new ProcessStartInfo
                {
                    FileName = powershellExe,
                    // The WQL filter is evaluated by the provider: about 390 ms against about 700 ms for
                    // listing every process and filtering it with Where-Object.
                    Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command " + CommandLineQuery,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                };
                ProcessSecurity.ApplyMinimalEnvironment(startInfo);

                using var process = Process.Start(startInfo);
                if (process is null)
                {
                    return list;
                }

                var stdout = process.StandardOutput.ReadToEnd();
                process.WaitForExit(3000);

                list = ParseCommandLines(stdout);
            }
            catch
            {
                // Fallback to empty list
            }

            return list;
        }

        /// <summary>
        /// The PowerShell command, as one quoted argument: Antigravity IDE language servers and the
        /// <c>agy</c> processes editor extensions run, as <c>pid`tcommand line</c> rows. Another user's
        /// process comes back without a command line, so it can never become a candidate.
        /// </summary>
        internal const string CommandLineQuery =
            "\"Get-CimInstance Win32_Process -Filter \\\"Name LIKE '%language_server%' OR Name = 'agy.exe'\\\" | ForEach-Object { \\\"$($_.ProcessId)`t$($_.CommandLine)\\\" }\"";

        private static readonly Regex HubFlag = new(@"(?:^|\s)""?--hub(?:""|\s|$)", RegexOptions.CultureInvariant);

        internal static List<ProcessInfo> ParseCommandLines(string stdout)
        {
            var list = new List<ProcessInfo>();
            foreach (var line in stdout.Split('\n'))
            {
                if (!line.Contains("--csrf_token", StringComparison.Ordinal))
                {
                    continue;
                }

                var parts = line.TrimEnd('\r').Split('\t', 2);
                uint? pid = parts.Length == 2 && uint.TryParse(parts[0].Trim(), out var p) ? p : null;
                var commandLine = parts.Length == 2 ? parts[1] : line;
                if (FlagValue(commandLine, "csrf_token") is not { } csrfToken)
                {
                    continue;
                }

                if (HubFlag.IsMatch(commandLine))
                {
                    // An editor extension's "agy --hub": usable only with the port it serves on. An agy
                    // without --hub is a one-off run, an updater or an interactive session.
                    if (ushort.TryParse(FlagValue(commandLine, "hub-port"), out var hubPort) && hubPort != 0)
                    {
                        list.Add(new ProcessInfo(csrfToken, null, null, pid, hubPort, FlagValue(commandLine, "app_data_dir") is not null));
                    }

                    continue;
                }

                if (!commandLine.Contains("language_server", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var extCsrfToken = FlagValue(commandLine, "extension_server_csrf_token");
                ushort? extPort = ushort.TryParse(FlagValue(commandLine, "extension_server_port"), out var portVal) ? portVal : null;
                list.Add(new ProcessInfo(csrfToken, extCsrfToken, extPort, pid));
            }

            return list;
        }

        private static string? FlagValue(string commandLine, string flag)
        {
            var match = Regex.Match(
                commandLine,
                @"(?:^|\s)""?--" + Regex.Escape(flag) + @"(?:\s+|\s*=\s*)""?([^\s""]+)",
                RegexOptions.CultureInvariant);
            return match.Success ? match.Groups[1].Value : null;
        }

        public IReadOnlyList<BoundAntigravityCandidate> GetBoundCandidates() =>
            GetBoundCandidates(OwnedListeningPorts());

        /// <summary>The listening ports this process owns right now.</summary>
        public IReadOnlyList<ushort> OwnedListeningPorts() =>
            Pid is { } pid ? GetListeningPortsForPid(pid) : Array.Empty<ushort>();

        internal IReadOnlyList<BoundAntigravityCandidate> GetBoundCandidates(
            IEnumerable<ushort> pidOwnedPorts)
        {
            if (Pid is not { } pid)
            {
                return Array.Empty<BoundAntigravityCandidate>();
            }

            var tokens = GetCandidateTokens();
            // A hub serves only on the port its command line names; its other sockets are not the API.
            return pidOwnedPorts
                .Distinct()
                .Where(port => HubPort is not { } hubPort || port == hubPort)
                .SelectMany(port => tokens.Select(token =>
                    new BoundAntigravityCandidate(pid, port, token, HubPort is not null)))
                .ToArray();
        }

        public bool IsListeningPortStillOwned(BoundAntigravityCandidate candidate)
        {
            if (Pid is not { } pid)
            {
                return false;
            }

            return IsListeningPortStillOwned(candidate, GetListeningPortsForPid(pid));
        }

        internal bool IsListeningPortStillOwned(
            BoundAntigravityCandidate candidate,
            IEnumerable<ushort> pidOwnedPorts) =>
            Pid is { } pid &&
            candidate.Pid == pid &&
            pidOwnedPorts.Contains(candidate.Port);

        public List<string> GetCandidateTokens()
        {
            var tokens = new List<string>();
            if (!string.IsNullOrWhiteSpace(ExtensionServerCsrfToken))
            {
                tokens.Add(ExtensionServerCsrfToken);
            }

            if (!string.IsNullOrWhiteSpace(CsrfToken) && !tokens.Contains(CsrfToken))
            {
                tokens.Add(CsrfToken);
            }

            return tokens;
        }

        /// <summary>
        /// Reads the ports on which <c>127.0.0.1</c> reaches the process from the IP Helper API.
        /// This used to shell out to <c>Get-NetTCPConnection</c>, which cost over a second per call
        /// and ran more than once per refresh.
        /// </summary>
        internal static IReadOnlyList<ushort> GetListeningPortsForPid(uint pid) =>
            ListeningPortTable.ForProcess(pid);
    }

    internal sealed record BoundAntigravityCandidate(uint Pid, ushort Port, string Token, bool Hub = false);

    private sealed record OAuthClientCredentials(string ClientId, string ClientSecret);

    private sealed record QuotaSummaryWindow(
        string Name,
        UsageMetricKind Kind,
        long? DurationMinutes,
        int Order);

    internal sealed record GeminiCredentials(
        string? AccessToken,
        string? RefreshToken,
        string? IdToken,
        DateTimeOffset? ExpiresAt,
        string? SourcePath)
    {
        public bool IsExpired => ExpiresAt is { } expiresAt && expiresAt <= DateTimeOffset.UtcNow.AddMinutes(5);
    }
}

internal sealed class GeminiUsageException : Exception, IThrottledUsageException
{
    public GeminiUsageException(string message)
        : base(message)
    {
    }

    public GeminiUsageException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    public TimeSpan RetryAfter { get; init; }
}
