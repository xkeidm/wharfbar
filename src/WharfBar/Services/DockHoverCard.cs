namespace WharfBar.Services;

/// <summary>One titled row of the dock's window card: a live window handle and its title.</summary>
internal readonly record struct DockHoverCardRow(IntPtr Handle, string Title);

/// <summary>
/// Composition of the dock's hover/sticky window card: the app header plus one titled row per
/// window. Pure so the hover card, the click-opened list, and the tests all share one rule.
/// <para>
/// A single-window app shows only the app icon and name (there is nothing to pick), two or more
/// windows show the list. The caller supplies the current window table — the model never caches
/// one, so a list built when the card opens always carries live titles.
/// </para>
/// </summary>
internal sealed class DockHoverCardModel
{
    private DockHoverCardModel(string appTitle, IReadOnlyList<DockHoverCardRow> rows)
    {
        AppTitle = appTitle;
        Rows = rows;
    }

    /// <summary>App name in the header; never empty (falls back to the untitled label).</summary>
    internal string AppTitle { get; }

    /// <summary>Every listed window, in picker order (open windows first, minimized last).</summary>
    internal IReadOnlyList<DockHoverCardRow> Rows { get; }

    /// <summary>True when there is something to pick: the card then draws the vertical list.</summary>
    internal bool ShowsWindowList => Rows.Count > 1;

    /// <summary>
    /// The one window of a single-window app, or <see cref="IntPtr.Zero"/>. The header itself is
    /// the click target in that case, so a hover card is still directly actionable.
    /// </summary>
    internal IntPtr SingleWindow => Rows.Count == 1 ? Rows[0].Handle : IntPtr.Zero;

    /// <summary>
    /// Builds the card for <paramref name="windows"/>. The list is capped at
    /// <see cref="DockWindowPicker.MaxWindows"/> rows; an empty window title becomes
    /// <paramref name="untitledTitle"/> (the localized "Untitled window" copy).
    /// </summary>
    internal static DockHoverCardModel Compose(
        string? appTitle,
        IReadOnlyList<AppWindowInfo> windows,
        string? untitledTitle)
    {
        ArgumentNullException.ThrowIfNull(windows);

        string fallback = untitledTitle?.Trim() ?? string.Empty;
        string header = string.IsNullOrWhiteSpace(appTitle) ? fallback : appTitle.Trim();
        int count = Math.Min(windows.Count, DockWindowPicker.MaxWindows);
        var rows = new List<DockHoverCardRow>(count);
        for (int i = 0; i < count; i++)
        {
            AppWindowInfo window = windows[i];
            string title = window.Title?.Trim() ?? string.Empty;
            rows.Add(new DockHoverCardRow(
                window.Handle,
                title.Length == 0 ? fallback : title));
        }

        return new DockHoverCardModel(header, rows);
    }
}
