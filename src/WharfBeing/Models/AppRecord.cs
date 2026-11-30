namespace WharfBeing.Models;

/// <summary>A tracked application as stored in the registry table.</summary>
public sealed class AppRecord
{
    /// <summary>Stable identity: <c>exe:&lt;lowercased full path&gt;</c>, or <c>name:&lt;process&gt;</c> when the path is unavailable.</summary>
    public string AppKey { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string? ExePath { get; set; }

    public AppCategory AutoCategory { get; set; } = AppCategory.Other;

    public DateTime FirstSeenUtc { get; set; }

    public DateTime LastSeenUtc { get; set; }
}

/// <summary>Reserved keys for time that belongs to the desktop or to no recognizable process.</summary>
public static class SpecialApps
{
    /// <summary>Desktop / wallpaper has focus: time is real screen time but has no application.</summary>
    public const string Desktop = "__desktop";

    /// <summary>Windows shell surface has focus (Start menu, taskbar, search): system time.</summary>
    public const string Shell = "shell:windows";

    /// <summary>No foreground window at all.</summary>
    public const string None = "__none";
}
