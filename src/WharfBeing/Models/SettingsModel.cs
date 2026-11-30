namespace WharfBeing.Models;

/// <summary>
/// Persisted user preferences (JSON next to the database). Unknown fields are preserved by
/// round-tripping through the model; new fields must keep a sensible default so older files load.
/// </summary>
public sealed class SettingsModel
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>system | light | dark</summary>
    public string Theme { get; set; } = "system";

    /// <summary>Use the Windows accent. Off by default so the app keeps its own indigo identity.</summary>
    public bool UseSystemAccent { get; set; }

    public string AccentColor { get; set; } = "#4D7DFF";

    public bool StartWithWindows { get; set; }

    public bool StartMinimized { get; set; }

    /// <summary>Master switch for the sampler; the UI "duraklat" chip flips this.</summary>
    public bool TrackingEnabled { get; set; } = true;

    public bool ShowTrayIcon { get; set; } = true;

    /// <summary>Seconds without input before time stops counting as screen time.</summary>
    public int IdleThresholdSeconds { get; set; } = 60;

    /// <summary>Usage slices older than this are pruned on start.</summary>
    public int RetentionDays { get; set; } = 365;

    /// <summary>Daily screen-time goal in minutes; 0 disables the goal.</summary>
    public int DailyGoalMinutes { get; set; } = 480;

    public bool LimitNotificationsEnabled { get; set; } = true;

    /// <summary>Full-screen gentle block when a limit is exceeded.</summary>
    public bool ShieldEnabled { get; set; } = true;

    public bool BreakReminderEnabled { get; set; }

    public int BreakIntervalMinutes { get; set; } = 45;

    public bool WeeklySummaryEnabled { get; set; } = true;

    /// <summary>Wind-down reminder window (local minutes from midnight).</summary>
    public bool BedtimeEnabled { get; set; }

    public int BedtimeStartMinutes { get; set; } = 23 * 60;

    public int BedtimeEndMinutes { get; set; } = 7 * 60;

    /// <summary>1 = Monday … 7 = Sunday (ISO-8601, Turkish default).</summary>
    public int FirstDayOfWeek { get; set; } = 1;

    /// <summary>App keys that are never recorded.</summary>
    public List<string> ExcludedApps { get; set; } = [];

    /// <summary>user-chosen category per app key, overriding auto-detection.</summary>
    public Dictionary<string, AppCategory> CategoryOverrides { get; set; } = [];

    public List<LimitRule> Limits { get; set; } = [];

    public bool OnboardingCompleted { get; set; }

    public string LastSeenVersion { get; set; } = string.Empty;

    public DateTime? LastWeeklyReportUtc { get; set; }
}
