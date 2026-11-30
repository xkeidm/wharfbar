using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using WharfBeing.Models;

namespace WharfBeing.Services;

/// <summary>One row of the <c>topApps</c> array in summary.json.</summary>
internal sealed class LiveSummaryApp
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("seconds")]
    public int Seconds { get; init; }
}

/// <summary>
/// The live summary file WharfBar's top-bar indicator reads from
/// <c>%LOCALAPPDATA%\WharfBeing\summary.json</c>. WharfBeing stays the single owner of the data:
/// the file is a small, read-only projection (no IPC, no shared assembly).
/// <para>
/// Schema version 1 contract:
/// integer seconds only (rounded to the nearest second, clamped at 0 and capped at seven days),
/// <see cref="UpdatedUtc"/> in ISO-8601 UTC with a trailing <c>Z</c>, and at most three
/// <see cref="TopApps"/> entries with non-empty, trimmed names (max 64 chars) sorted by seconds
/// descending.
/// </para>
/// Pure builder: it reads no files, no services and no clock of its own, so it is unit-testable.
/// </summary>
internal sealed class LiveSummary
{
    internal const int CurrentSchemaVersion = 1;

    internal const int MaxTopApps = 3;

    internal const int MaxAppNameLength = 64;

    /// <summary>Seven days of seconds; the upper bound for every seconds field.</summary>
    internal const int MaxSeconds = 7 * 24 * 60 * 60;

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    [JsonPropertyName("updatedUtc")]
    public string UpdatedUtc { get; init; } = string.Empty;

    [JsonPropertyName("todaySeconds")]
    public int TodaySeconds { get; init; }

    [JsonPropertyName("goalMinutes")]
    public int GoalMinutes { get; init; }

    [JsonPropertyName("focusMinutesToday")]
    public int FocusMinutesToday { get; init; }

    [JsonPropertyName("limitHitCount")]
    public int LimitHitCount { get; init; }

    [JsonPropertyName("trackingEnabled")]
    public bool TrackingEnabled { get; init; }

    [JsonPropertyName("topApps")]
    public IReadOnlyList<LiveSummaryApp> TopApps { get; init; } = [];

    /// <summary>Builds the model for the current moment.</summary>
    internal static LiveSummary From(TodaySnapshot snapshot, SettingsModel settings)
        => From(snapshot, settings, DateTime.UtcNow);

    /// <summary>
    /// Builds the model from one <see cref="TodaySnapshot"/> plus the tracking switch.
    /// <paramref name="updatedUtc"/> must already be UTC (it is formatted as-is).
    /// </summary>
    internal static LiveSummary From(TodaySnapshot snapshot, SettingsModel settings, DateTime updatedUtc)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(settings);

        return new LiveSummary
        {
            SchemaVersion = CurrentSchemaVersion,
            UpdatedUtc = FormatUtc(updatedUtc),
            TodaySeconds = ToWholeSeconds(snapshot.TotalSeconds),
            GoalMinutes = Math.Max(0, snapshot.GoalMinutes),
            FocusMinutesToday = Math.Max(0, snapshot.FocusMinutesToday),
            LimitHitCount = Math.Max(0, snapshot.LimitHitCount),
            TrackingEnabled = settings.TrackingEnabled,
            TopApps = BuildTopApps(snapshot.TopApps),
        };
    }

    /// <summary>ISO-8601 UTC, seconds precision, trailing <c>Z</c> (e.g. 2026-11-26T20:12:00Z).</summary>
    internal static string FormatUtc(DateTime utc)
        => utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>Rounds to the nearest whole second (halves away from zero), clamps to [0, <see cref="MaxSeconds"/>].</summary>
    internal static int ToWholeSeconds(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0d)
        {
            return 0;
        }

        double rounded = Math.Round(seconds, MidpointRounding.AwayFromZero);
        return rounded >= MaxSeconds ? MaxSeconds : (int)rounded;
    }

    private static IReadOnlyList<LiveSummaryApp> BuildTopApps(IReadOnlyList<AppUsageItem> apps)
    {
        if (apps is null)
        {
            return [];
        }

        var result = new List<LiveSummaryApp>(MaxTopApps);
        foreach (AppUsageItem item in apps.Where(item => item is not null).OrderByDescending(item => item.Seconds))
        {
            if (result.Count >= MaxTopApps)
            {
                break;
            }

            string name = (item.DisplayName ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                continue;
            }

            if (name.Length > MaxAppNameLength)
            {
                name = name[..MaxAppNameLength].TrimEnd();
            }

            result.Add(new LiveSummaryApp
            {
                Name = name,
                Seconds = ToWholeSeconds(item.Seconds),
            });
        }

        return result;
    }
}

/// <summary>Serializes <see cref="LiveSummary"/> with the exact field names the contract promises.</summary>
internal static class LiveSummaryJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        // Every field is always present, including 0 / false / []; readers never need defaults.
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    internal static string Serialize(LiveSummary summary) => JsonSerializer.Serialize(summary, Options);
}
