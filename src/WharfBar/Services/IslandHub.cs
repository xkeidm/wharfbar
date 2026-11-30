using WharfBar.Models;
using WharfBar.Resources;

namespace WharfBar.Services;

internal enum IslandHubTab
{
    Clipboard,
    Wallpaper,
    Music,
    Shelf,
    Prompter,
    Camera,
    ColorPicker,
    WharfBeing,
}

/// <summary>
/// Which hub tabs the current surface/settings allow. The control uses this to set the tab-strip
/// visibility, and the rules stay unit-testable without a dispatcher (the strip's label folding is
/// only a layout effect on top of a visible button).
/// </summary>
internal readonly record struct IslandHubTabFlags(
    bool PrimarySurface,
    bool MusicAvailable,
    bool ShelfTab,
    bool PrompterTab,
    bool CameraTab,
    bool ColorPickerTab,
    bool WharfBeingTab);

/// <summary>How the hub's tab strip is presented while the panel is open.</summary>
internal enum IslandHubLayout
{
    /// <summary>Icon-only segmented row above the body (default).</summary>
    Segmented,

    /// <summary>Vertical icon rail on the left of the body.</summary>
    Rail,
}

internal static class IslandHub
{
    internal static IslandHubTab Normalize(string? value)
        => value?.Trim().ToLowerInvariant() switch
        {
            IslandConfig.HubTabWallpaper => IslandHubTab.Wallpaper,
            IslandConfig.HubTabMusic => IslandHubTab.Music,
            IslandConfig.HubTabShelf => IslandHubTab.Shelf,
            IslandConfig.HubTabPrompter => IslandHubTab.Prompter,
            IslandConfig.HubTabCamera => IslandHubTab.Camera,
            IslandConfig.HubTabColorPicker => IslandHubTab.ColorPicker,
            IslandConfig.HubTabBeing => IslandHubTab.WharfBeing,
            _ => IslandHubTab.Clipboard,
        };

    internal static string ToConfig(IslandHubTab tab) => tab switch
    {
        IslandHubTab.Wallpaper => IslandConfig.HubTabWallpaper,
        IslandHubTab.Music => IslandConfig.HubTabMusic,
        IslandHubTab.Shelf => IslandConfig.HubTabShelf,
        IslandHubTab.Prompter => IslandConfig.HubTabPrompter,
        IslandHubTab.Camera => IslandConfig.HubTabCamera,
        IslandHubTab.ColorPicker => IslandConfig.HubTabColorPicker,
        IslandHubTab.WharfBeing => IslandConfig.HubTabBeing,
        _ => IslandConfig.HubTabClipboard,
    };

    /// <summary>
    /// Saved/loaded tab presentation → layout enum. Only <c>rail</c> is special; every other value
    /// (including null/garbage) is the segmented default, so the schema never changes.
    /// </summary>
    internal static IslandHubLayout NormalizeLayout(string? value)
        => string.Equals(value?.Trim(), IslandConfig.HubLayoutRail, StringComparison.OrdinalIgnoreCase)
            ? IslandHubLayout.Rail
            : IslandHubLayout.Segmented;

    /// <summary>Layout enum → the config value.</summary>
    internal static string ToConfig(IslandHubLayout layout)
        => layout == IslandHubLayout.Rail ? IslandConfig.HubLayoutRail : IslandConfig.HubLayoutSegmented;

    /// <summary>True when <paramref name="layout"/> puts the tabs in a vertical rail.</summary>
    internal static bool IsRail(IslandHubLayout layout) => layout == IslandHubLayout.Rail;

    /// <summary>
    /// Segoe Fluent Icons glyph the joined pill shows for <paramref name="tab"/> while the panel is
    /// open: the open pill is icon-only (the panel's own tab strip names the tabs), so the pill
    /// mirrors the tab the user is on. Kept in sync with the tab-strip glyphs in IslandFlyout.xaml.
    /// </summary>
    internal static string Glyph(IslandHubTab tab) => tab switch
    {
        IslandHubTab.Wallpaper => "\uE91B",
        IslandHubTab.Music => "\uE90C",
        IslandHubTab.Shelf => "\uE8B7",
        IslandHubTab.Prompter => "\uE720",
        IslandHubTab.Camera => "\uE722",
        IslandHubTab.ColorPicker => "\uE790",
        IslandHubTab.WharfBeing => "\uE81C",
        _ => "\uE8C8",
    };

    /// <summary>Localized tab name: the open pill's automation name and tooltip (never a caption).</summary>
    internal static string DisplayName(IslandHubTab tab) => tab switch
    {
        IslandHubTab.Wallpaper => Strings.IslandHub_Wallpaper,
        IslandHubTab.Music => Strings.Island_Music,
        IslandHubTab.Shelf => Strings.IslandHub_Shelf,
        IslandHubTab.Prompter => Strings.IslandHub_Prompter,
        IslandHubTab.Camera => Strings.Island_Camera,
        IslandHubTab.ColorPicker => Strings.IslandHub_Color,
        IslandHubTab.WharfBeing => Strings.IslandHub_Being,
        _ => Strings.Island_Clipboard,
    };

    /// <summary>
    /// Saved tab → tab to present. A tab that cannot be shown falls back to Clipboard exactly like
    /// the other optional tabs: Music without an SMTC session, WharfBeing when the soft
    /// <c>island.wharfBeingTab</c> flag is off. Shelf/Prompter/Camera/ColorPicker keep their own
    /// per-surface gating in the bar (the two-argument call keeps the original behavior).
    /// </summary>
    internal static IslandHubTab Resolve(string? saved, bool musicAvailable, bool wharfBeingAvailable = true)
    {
        IslandHubTab tab = Normalize(saved);
        if (tab == IslandHubTab.Music && !musicAvailable)
        {
            return IslandHubTab.Clipboard;
        }

        if (tab == IslandHubTab.WharfBeing && !wharfBeingAvailable)
        {
            return IslandHubTab.Clipboard;
        }

        return tab;
    }

    /// <summary>
    /// Tab-strip visibility. The secondary bar keeps Music only; every body tab lives on the
    /// primary surface (clipboard/wallpaper list, screen sampling, drop service, the WharfBeing
    /// card's actions) and the optional ones are additionally gated by their soft settings.
    /// </summary>
    internal static bool IsTabVisible(IslandHubTab tab, IslandHubTabFlags flags) => tab switch
    {
        IslandHubTab.Clipboard or IslandHubTab.Wallpaper => flags.PrimarySurface,
        IslandHubTab.Music => flags.MusicAvailable,
        IslandHubTab.Shelf => flags.PrimarySurface && flags.ShelfTab,
        IslandHubTab.Prompter => flags.PrimarySurface && flags.PrompterTab,
        IslandHubTab.Camera => flags.PrimarySurface && flags.CameraTab,
        IslandHubTab.ColorPicker => flags.PrimarySurface && flags.ColorPickerTab,
        IslandHubTab.WharfBeing => flags.PrimarySurface && flags.WharfBeingTab,
        _ => false,
    };
}
