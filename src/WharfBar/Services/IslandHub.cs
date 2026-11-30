using WharfBar.Models;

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
