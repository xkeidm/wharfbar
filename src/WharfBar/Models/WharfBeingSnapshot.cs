using System.Globalization;
using System.Text.Json;

namespace WharfBar.Models;

/// <summary>One application entry in the WharfBeing summary's <c>topApps</c> list.</summary>
internal readonly record struct WharfBeingAppUsage(string Name, int Seconds);

/// <summary>
/// Normalized WharfBeing digital-wellbeing summary (<c>%LOCALAPPDATA%\WharfBeing\summary.json</c>).
/// WharfBeing stays a separate tracker process and this file is its only integration point
/// (ADR-017 is untouched: no assembly is loaded and no plugin record starts it).
/// </summary>
internal sealed record WharfBeingSnapshot
{
    /// <summary>No usable summary (missing file, invalid JSON, wrong schema, or older than 24 h).</summary>
    internal static readonly WharfBeingSnapshot Empty = new();

    /// <summary>More than 3 minutes old: the text is dimmed and the tooltip says so.</summary>
    internal bool IsStale { get; init; }

    /// <summary>WharfBeing is currently absent from the summary (nothing to show).</summary>
    internal bool HasData => UpdatedUtc is not null;

    /// <summary>A <c>WharfBeing</c> process exists (a cheap process-name probe on the poll tick).</summary>
    internal bool IsRunning { get; init; }

    internal int TodaySeconds { get; init; }

    internal int GoalMinutes { get; init; }

    internal int FocusMinutesToday { get; init; }

    internal int LimitHitCount { get; init; }

    internal bool TrackingEnabled { get; init; }

    internal IReadOnlyList<WharfBeingAppUsage> TopApps { get; init; } = [];

    internal DateTimeOffset? UpdatedUtc { get; init; }

    /// <summary>Today's goal progress, clamped to 0–100; 0 when the summary has no goal.</summary>
    internal int GoalPercent => GoalMinutes <= 0 || TodaySeconds <= 0
        ? 0
        : Math.Clamp((int)Math.Round(TodaySeconds * 100d / (GoalMinutes * 60d)), 0, 100);

    internal static WharfBeingSnapshot Absent(bool isRunning) => Empty with { IsRunning = isRunning };

    /// <summary>
    /// Value comparison for the poll loop. The record's generated equality compares the apps list
    /// by reference, so an unchanged file would otherwise look "changed" on every read.
    /// </summary>
    internal bool SameAs(WharfBeingSnapshot other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (HasData != other.HasData
            || IsRunning != other.IsRunning
            || IsStale != other.IsStale
            || UpdatedUtc != other.UpdatedUtc
            || (HasData
                && (TodaySeconds != other.TodaySeconds
                    || GoalMinutes != other.GoalMinutes
                    || FocusMinutesToday != other.FocusMinutesToday
                    || LimitHitCount != other.LimitHitCount
                    || TrackingEnabled != other.TrackingEnabled)))
        {
            return false;
        }

        if (!HasData)
        {
            return true;
        }

        if (TopApps.Count != other.TopApps.Count)
        {
            return false;
        }

        for (int i = 0; i < TopApps.Count; i++)
        {
            if (TopApps[i] != other.TopApps[i])
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// The pure WharfBeing summary reader. Every input is handled as data: a missing field falls back
/// to a default, and anything unusable (wrong <c>schemaVersion</c>, invalid JSON, no usable
/// <c>updatedUtc</c>) becomes <see cref="WharfBeingSnapshot.Absent"/> instead of an exception.
/// </summary>
internal static class WharfBeingSummaryParser
{
    internal const int SchemaVersion = 1;

    internal const int MaxTopApps = 3;

    /// <summary>Contract cap is 4 KB; a much larger file is not ours and is treated as invalid.</summary>
    internal const int MaxJsonBytes = 64 * 1024;

    /// <summary>Data older than this is stale: it renders dimmed with a tooltip.</summary>
    internal static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(3);

    /// <summary>Data older than this (or a missing file) means "no data": the item hides.</summary>
    internal static readonly TimeSpan AbsentAfter = TimeSpan.FromHours(24);

    /// <summary>
    /// Parses the summary JSON. Never throws. <paramref name="now"/> is explicit so freshness
    /// decisions are deterministic in tests.
    /// </summary>
    internal static WharfBeingSnapshot Parse(string? json, DateTimeOffset now, bool isRunning = false)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxJsonBytes)
        {
            return WharfBeingSnapshot.Absent(isRunning);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return WharfBeingSnapshot.Absent(isRunning);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return WharfBeingSnapshot.Absent(isRunning);
            }

            // The contract is exact on the version: anything but 1 is another writer's format.
            if (!TryReadInt(root, "schemaVersion", out int schemaVersion) || schemaVersion != SchemaVersion)
            {
                return WharfBeingSnapshot.Absent(isRunning);
            }

            if (!TryReadUtc(root, "updatedUtc", out DateTimeOffset updatedUtc))
            {
                return WharfBeingSnapshot.Absent(isRunning);
            }

            // A future timestamp (clock skew) counts as fresh, not as an invalid file.
            TimeSpan age = now - updatedUtc;
            if (age < TimeSpan.Zero)
            {
                age = TimeSpan.Zero;
            }

            if (age > AbsentAfter)
            {
                return WharfBeingSnapshot.Absent(isRunning);
            }

            return new WharfBeingSnapshot
            {
                IsRunning = isRunning,
                IsStale = age >= StaleAfter,
                UpdatedUtc = updatedUtc,
                TodaySeconds = ReadNonNegative(root, "todaySeconds"),
                GoalMinutes = ReadNonNegative(root, "goalMinutes"),
                FocusMinutesToday = ReadNonNegative(root, "focusMinutesToday"),
                LimitHitCount = ReadNonNegative(root, "limitHitCount"),
                TrackingEnabled = ReadBool(root, "trackingEnabled", fallback: true),
                TopApps = ReadTopApps(root),
            };
        }
    }

    /// <summary>
    /// Recomputes the freshness flags of an existing snapshot at <paramref name="now"/> (the file
    /// did not change, but 3 min / 24 h may have passed since the last read).
    /// </summary>
    internal static WharfBeingSnapshot Rebase(WharfBeingSnapshot snapshot, DateTimeOffset now, bool isRunning)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (snapshot.UpdatedUtc is not DateTimeOffset updatedUtc)
        {
            return WharfBeingSnapshot.Absent(isRunning);
        }

        TimeSpan age = now - updatedUtc;
        if (age < TimeSpan.Zero)
        {
            age = TimeSpan.Zero;
        }

        if (age > AbsentAfter)
        {
            return WharfBeingSnapshot.Absent(isRunning);
        }

        return snapshot with
        {
            IsRunning = isRunning,
            IsStale = age >= StaleAfter,
        };
    }

    /// <summary>
    /// Compact localized duration: <c>2h 16m</c> when the caller passes <c>h</c>/<c>m</c>,
    /// <c>2s 16dk</c> with <c>s</c>/<c>dk</c>. Hours drop the minute part when it is 0.
    /// </summary>
    internal static string FormatDuration(int totalSeconds, string hourSuffix, string minuteSuffix)
    {
        ArgumentNullException.ThrowIfNull(hourSuffix);
        ArgumentNullException.ThrowIfNull(minuteSuffix);

        int seconds = Math.Max(0, totalSeconds);
        int hours = seconds / 3600;
        int minutes = (seconds % 3600) / 60;
        if (hours > 0)
        {
            return minutes > 0
                ? $"{hours}{hourSuffix} {minutes}{minuteSuffix}"
                : $"{hours}{hourSuffix}";
        }

        return $"{minutes}{minuteSuffix}";
    }

    private static IReadOnlyList<WharfBeingAppUsage> ReadTopApps(JsonElement root)
    {
        if (!root.TryGetProperty("topApps", out JsonElement apps) || apps.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<WharfBeingAppUsage>(MaxTopApps);
        foreach (JsonElement entry in apps.EnumerateArray())
        {
            if (result.Count >= MaxTopApps)
            {
                break;
            }

            if (entry.ValueKind != JsonValueKind.Object
                || !entry.TryGetProperty("name", out JsonElement nameElement)
                || nameElement.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            string? name = nameElement.GetString()?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            // The writer already sorts; keep its order (do not re-sort) but drop malformed entries.
            int seconds = ReadNonNegative(entry, "seconds");
            result.Add(new WharfBeingAppUsage(name, seconds));
        }

        return result;
    }

    private static int ReadNonNegative(JsonElement root, string propertyName)
    {
        if (!TryReadInt(root, propertyName, out int value))
        {
            return 0;
        }

        return Math.Clamp(value, 0, int.MaxValue);
    }

    private static bool ReadBool(JsonElement root, string propertyName, bool fallback)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement element))
        {
            return fallback;
        }

        return element.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(element.GetString(), out bool parsed) => parsed,
            _ => fallback,
        };
    }

    private static bool TryReadUtc(JsonElement root, string propertyName, out DateTimeOffset value)
    {
        value = default;
        if (!root.TryGetProperty(propertyName, out JsonElement element)
            || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? text = element.GetString();
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        // The contract is UTC with a trailing Z; accept any parseable offset and normalize to UTC
        // so a hand-written or differently formatted timestamp cannot hide the data.
        return DateTimeOffset.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out value);
    }

    private static bool TryReadInt(JsonElement root, string propertyName, out int value)
    {
        value = 0;
        if (!root.TryGetProperty(propertyName, out JsonElement element))
        {
            return false;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                if (element.TryGetInt64(out long number))
                {
                    value = (int)Math.Clamp(number, int.MinValue, int.MaxValue);
                    return true;
                }

                if (element.TryGetDouble(out double real))
                {
                    value = (int)Math.Clamp(Math.Round(real), int.MinValue, int.MaxValue);
                    return true;
                }

                return false;

            case JsonValueKind.String:
                return int.TryParse(
                    element.GetString(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out value);

            default:
                return false;
        }
    }
}
