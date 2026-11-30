using System.Windows.Media;

namespace WharfBeing.Models;

/// <summary>A row in the app lists (dashboard "most used", apps page, week report).</summary>
public sealed class AppUsageItem
{
    public string AppKey { get; init; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string? ExePath { get; init; }

    public AppCategory Category { get; set; }

    public double Seconds { get; set; }

    public double SharePercent { get; set; }

    public int? LimitMinutes { get; set; }

    public bool IsExcluded { get; set; }

    public ImageSource? Icon { get; set; }

    /// <summary>Per-day seconds for the requested range, oldest first (sparkline).</summary>
    public IReadOnlyList<double> DailySeconds { get; set; } = [];

    /// <summary>Seconds in the equally long period before the requested range, for trend text.</summary>
    public double PreviousSeconds { get; set; }

    /// <summary>Percent change against <see cref="PreviousSeconds"/>; 0 when there is no baseline.</summary>
    public double TrendPercent => PreviousSeconds <= 0.5
        ? 0
        : (Seconds - PreviousSeconds) / PreviousSeconds * 100d;

    public bool HasLimit => LimitMinutes is > 0;

    public bool IsOverLimit => LimitMinutes is > 0 && Seconds > LimitMinutes.Value * 60d;
}

public sealed record CategoryTotal(AppCategory Category, double Seconds, double SharePercent);

/// <summary>One stacked segment of the hourly timeline: seconds of a category inside an hour.</summary>
public sealed record HourlyPoint(int Hour, AppCategory Category, double Seconds);

public sealed class DaySummary
{
    public DateOnly Day { get; init; }

    public double TotalSeconds { get; set; }

    public double IdleSeconds { get; set; }

    public int UnlockCount { get; set; }

    public int GoalMinutes { get; set; }

    public bool GoalMet => GoalMinutes > 0 && TotalSeconds <= GoalMinutes * 60d;

    public IReadOnlyList<AppUsageItem> TopApps { get; set; } = [];

    public IReadOnlyList<CategoryTotal> Categories { get; set; } = [];

    /// <summary>Total seconds per hour of day (24 entries).</summary>
    public IReadOnlyList<double> HourlyTotals { get; set; } = new double[24];

    public IReadOnlyList<HourlyPoint> HourlyByCategory { get; set; } = [];
}

public enum InsightTone
{
    Neutral,
    Positive,
    Warning,
    Critical,
}

/// <summary>A generated sentence for the dashboard / weekly insights rail.</summary>
public sealed record InsightItem(string Title, string Body, string Symbol, InsightTone Tone, string? Badge = null);

/// <summary>Everything the dashboard needs for "today" in one read.</summary>
public sealed class TodaySnapshot
{
    public DateOnly Day { get; init; }

    public double TotalSeconds { get; set; }

    public double IdleSeconds { get; set; }

    public int UnlockCount { get; set; }

    public int GoalMinutes { get; set; }

    public double GoalPercent => GoalMinutes <= 0 ? 0 : Math.Clamp(TotalSeconds / (GoalMinutes * 60d) * 100d, 0, 100);

    public bool GoalMet => GoalMinutes > 0 && TotalSeconds <= GoalMinutes * 60d;

    public double YesterdaySeconds { get; set; }

    public double WeekAverageSeconds { get; set; }

    public double TrendPercentVsYesterday => YesterdaySeconds <= 0.5
        ? 0
        : (TotalSeconds - YesterdaySeconds) / YesterdaySeconds * 100d;

    public double TrendPercentVsWeekAverage => WeekAverageSeconds <= 0.5
        ? 0
        : (TotalSeconds - WeekAverageSeconds) / WeekAverageSeconds * 100d;

    public IReadOnlyList<AppUsageItem> TopApps { get; set; } = [];

    public IReadOnlyList<CategoryTotal> Categories { get; set; } = [];

    public IReadOnlyList<HourlyPoint> HourlyByCategory { get; set; } = [];

    public IReadOnlyList<double> HourlyTotals { get; set; } = new double[24];

    public int FocusMinutesToday { get; set; }

    public int LimitHitCount { get; set; }

    public int GoalStreakDays { get; set; }

    public IReadOnlyList<InsightItem> Insights { get; set; } = [];
}

/// <summary>The weekly report page model.</summary>
public sealed class WeekReport
{
    public DateOnly Start { get; init; }

    public DateOnly End { get; init; }

    public IReadOnlyList<DaySummary> Days { get; set; } = [];

    public double TotalSeconds { get; set; }

    public double PreviousTotalSeconds { get; set; }

    /// <summary>Average over the days of the week that have any data.</summary>
    public double ActiveDayAverageSeconds { get; set; }

    /// <summary>Total divided by seven.</summary>
    public double DailyAverageSeconds { get; set; }

    public int UnlockCount { get; set; }

    public int PreviousUnlockCount { get; set; }

    public double TrendPercent => PreviousTotalSeconds <= 0.5
        ? 0
        : (TotalSeconds - PreviousTotalSeconds) / PreviousTotalSeconds * 100d;

    public IReadOnlyList<CategoryTotal> Categories { get; set; } = [];

    public IReadOnlyList<CategoryTotal> PreviousCategories { get; set; } = [];

    public IReadOnlyList<AppUsageItem> TopApps { get; set; } = [];

    /// <summary>7 × 24 grid, row 0 = <see cref="Start"/>, in seconds.</summary>
    public double[] Heatmap { get; set; } = new double[7 * 24];

    public double HeatmapMax { get; set; }

    public int BusiestHour { get; set; }

    public double BusiestHourSeconds { get; set; }

    public DateOnly BusiestDay { get; set; }

    public double BusiestDaySeconds { get; set; }

    public DateOnly BestDay { get; set; }

    public double BestDaySeconds { get; set; }

    public int GoalMetDays { get; set; }

    public int FocusMinutes { get; set; }

    public IReadOnlyList<InsightItem> Insights { get; set; } = [];
}

/// <summary>App detail panel data.</summary>
public sealed class AppDetail
{
    public string AppKey { get; init; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string? ExePath { get; set; }

    public AppCategory Category { get; set; }

    public ImageSource? Icon { get; set; }

    public bool IsExcluded { get; set; }

    public int? LimitMinutes { get; set; }

    public double TodaySeconds { get; set; }

    public double WeekSeconds { get; set; }

    public double TotalSeconds { get; set; }

    public double AveragePerActiveDaySeconds { get; set; }

    public DateOnly PeakDay { get; set; }

    public double PeakDaySeconds { get; set; }

    public IReadOnlyList<double> DailySeconds { get; set; } = [];

    public IReadOnlyList<DateOnly> Days { get; set; } = [];

    public double FirstUsedTodaySeconds { get; set; }
}

/// <summary>Live state shown in the title bar / tray.</summary>
public enum TrackingState
{
    Active,
    Idle,
    Locked,
    Paused,
}

public sealed class TrackingSnapshot
{
    public TrackingState State { get; init; }

    public string? ActiveAppName { get; init; }

    public string? ActiveAppKey { get; init; }

    public string? ActiveExePath { get; init; }

    /// <summary>Seconds accumulated today (live, includes the not-yet-flushed buffer).</summary>
    public double TodaySeconds { get; init; }

    public bool TrackingEnabled { get; init; }
}

public sealed class FocusSession
{
    public long Id { get; set; }

    public DateTime StartUtc { get; set; }

    public DateTime? EndUtc { get; set; }

    public int PlannedMinutes { get; set; }

    public bool Completed { get; set; }

    public string? Label { get; set; }

    public double ActualMinutes => EndUtc is { } end ? (end - StartUtc).TotalMinutes : 0;
}
