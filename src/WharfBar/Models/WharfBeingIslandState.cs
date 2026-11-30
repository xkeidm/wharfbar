namespace WharfBar.Models;

/// <summary>Status line of the island WharfBeing card.</summary>
internal enum WharfBeingIslandStatus
{
    /// <summary>No valid summary: the card shows the gentle empty text instead of a payload.</summary>
    NoData,

    /// <summary>A fresh summary from a running tracker.</summary>
    Running,

    /// <summary>A summary that is at least <see cref="WharfBeingSummaryParser.StaleAfter"/> old.</summary>
    Stale,

    /// <summary>Data exists but no tracker process is running.</summary>
    NotRunning,

    /// <summary>The tracker runs but its tracking switch is off.</summary>
    TrackingOff,
}

/// <summary>One top-app row of the island card: name, today's seconds and its share of the total.</summary>
internal readonly record struct WharfBeingIslandAppUsage(string Name, int Seconds, double Share);

/// <summary>
/// Pure, WPF-free view state for the island hub's WharfBeing body. Keeps the "what is shown" rules
/// (no data / running / stale / off / tracking off, goal visibility, top-app shares) out of the
/// control so they can be unit-tested without a dispatcher.
/// </summary>
internal sealed record WharfBeingIslandState
{
    internal static readonly WharfBeingIslandState Empty = new();

    /// <summary>True when a usable summary exists (the payload is rendered).</summary>
    internal bool HasData { get; init; }

    internal WharfBeingIslandStatus Status { get; init; } = WharfBeingIslandStatus.NoData;

    internal int TodaySeconds { get; init; }

    internal int GoalMinutes { get; init; }

    internal int GoalPercent { get; init; }

    internal int FocusMinutesToday { get; init; }

    internal int LimitHitCount { get; init; }

    internal IReadOnlyList<WharfBeingIslandAppUsage> TopApps { get; init; } = [];

    /// <summary>Stale data keeps its payload but is dimmed and says so.</summary>
    internal bool IsStale => Status == WharfBeingIslandStatus.Stale;

    /// <summary>The goal row is hidden when the summary has no goal (<c>goalMinutes == 0</c>).</summary>
    internal bool ShowGoal => HasData && GoalMinutes > 0;

    internal bool ShowTopApps => HasData && TopApps.Count > 0;

    /// <summary>Maps a normalized summary into the card state (pure; never throws on data).</summary>
    internal static WharfBeingIslandState From(WharfBeingSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        bool hasData = snapshot.HasData;
        WharfBeingIslandStatus status;
        if (!hasData || !snapshot.IsRunning)
        {
            // The flyout has always called this "WharfBeing is off": data may still be shown,
            // but the tracker is not running.
            status = WharfBeingIslandStatus.NotRunning;
        }
        else if (!snapshot.TrackingEnabled)
        {
            status = WharfBeingIslandStatus.TrackingOff;
        }
        else
        {
            status = snapshot.IsStale ? WharfBeingIslandStatus.Stale : WharfBeingIslandStatus.Running;
        }

        if (!hasData)
        {
            return Empty with { Status = WharfBeingIslandStatus.NoData };
        }

        return new WharfBeingIslandState
        {
            HasData = true,
            Status = status,
            TodaySeconds = snapshot.TodaySeconds,
            GoalMinutes = snapshot.GoalMinutes,
            GoalPercent = snapshot.GoalPercent,
            FocusMinutesToday = snapshot.FocusMinutesToday,
            LimitHitCount = snapshot.LimitHitCount,
            TopApps = BuildTopApps(snapshot),
        };
    }

    private static IReadOnlyList<WharfBeingIslandAppUsage> BuildTopApps(WharfBeingSnapshot snapshot)
    {
        if (snapshot.TopApps.Count == 0)
        {
            return [];
        }

        int totalSeconds = Math.Max(snapshot.TodaySeconds, 0);
        var rows = new List<WharfBeingIslandAppUsage>(snapshot.TopApps.Count);
        foreach (WharfBeingAppUsage app in snapshot.TopApps)
        {
            double share = totalSeconds > 0
                ? Math.Clamp(app.Seconds / (double)totalSeconds, 0, 1)
                : 0;
            rows.Add(new WharfBeingIslandAppUsage(app.Name, app.Seconds, share));
        }

        return rows;
    }
}
