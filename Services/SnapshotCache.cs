using System.Text.Json;
using System.Text.Json.Serialization;
using UsageAI.Models;

namespace UsageAI.Services;

/// <summary>
/// Remembers the last reading for each provider so the popup shows real numbers immediately
/// at start-up instead of an empty shell. Cached values are always presented as stale until
/// the first live refresh completes.
/// </summary>
internal static class SnapshotCache
{
    private static readonly TimeSpan MaximumAge = TimeSpan.FromDays(2);

    private static readonly JsonSerializerOptions CacheOptions = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
        PropertyNameCaseInsensitive = true,
    };

    public static IReadOnlyList<UsageSnapshot> Load()
    {
        try
        {
            var path = AppPaths.SnapshotCacheFile;
            if (!File.Exists(path))
            {
                return Array.Empty<UsageSnapshot>();
            }

            var json = SecureLocalFile.ReadAllText(path, maxCharacters: 262_144);
            var snapshots = JsonSerializer.Deserialize<UsageSnapshot[]>(json, CacheOptions);
            if (snapshots is null)
            {
                return Array.Empty<UsageSnapshot>();
            }

            var cutoff = DateTimeOffset.Now - MaximumAge;
            return snapshots
                .Where(snapshot => IsComplete(snapshot) && snapshot.FetchedAt >= cutoff)
                .ToArray();
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or InvalidDataException
                                              or JsonException
                                              or NotSupportedException)
        {
            // A stale-data convenience is never worth an error path.
            return Array.Empty<UsageSnapshot>();
        }
    }

    /// <summary>
    /// A reading with everything the windows read from it. The file is plain JSON, where any of
    /// these can be null or missing whatever the types say, and a reading without them failed
    /// later, in the code that draws it, on every start.
    /// </summary>
    private static bool IsComplete(UsageSnapshot? snapshot) =>
        snapshot is { ProviderId.Length: > 0, ProviderName: not null, Plan: not null, Metrics: not null } &&
        snapshot.Metrics.All(metric => metric is { Name: not null } && Enum.IsDefined(metric.Kind));

    public static void Save(IReadOnlyList<UsageSnapshot> snapshots)
    {
        try
        {
            AppPaths.WriteAllTextAtomic(
                AppPaths.SnapshotCacheFile,
                JsonSerializer.Serialize(snapshots, CacheOptions));
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or NotSupportedException)
        {
            // The next refresh will try again.
        }
    }

    /// <summary>
    /// Files one provider key's cached reading under another key, or drops it when
    /// <paramref name="newProviderId"/> is null.
    /// </summary>
    public static void RenameProvider(string providerId, string? newProviderId)
    {
        var snapshots = Load();
        if (!snapshots.Any(snapshot => snapshot.ProviderId.Equals(providerId, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        // The moved reading replaces any the new key already had, so the key keeps one snapshot.
        Save(snapshots
            .Where(snapshot => newProviderId is null
                ? !snapshot.ProviderId.Equals(providerId, StringComparison.OrdinalIgnoreCase)
                : !snapshot.ProviderId.Equals(newProviderId, StringComparison.OrdinalIgnoreCase))
            .Select(snapshot => snapshot.ProviderId.Equals(providerId, StringComparison.OrdinalIgnoreCase)
                ? snapshot with { ProviderId = newProviderId! }
                : snapshot)
            .ToArray());
    }

    public static void Clear()
    {
        try
        {
            File.Delete(AppPaths.SnapshotCacheFile);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Nothing further to do.
        }
    }
}
