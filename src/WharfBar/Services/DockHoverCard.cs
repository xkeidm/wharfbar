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
    /// <paramref name="untitledTitle"/> (the localized "Untitled window" copy). A title that only
    /// repeats the app name after Windows' " - " separator ("Belgeler - Dosya Gezgini") is
    /// reduced to the document/folder part, because the header already names the app.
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
                title.Length == 0 ? fallback : ShortenWindowTitle(title, header)));
        }

        return new DockHoverCardModel(header, rows);
    }

    /// <summary>
    /// Drops the " - AppName" suffix Windows appends to a window title when the app name is
    /// already the card's header: "Belgeler - Dosya Gezgini" (header "Dosya Gezgini") becomes
    /// "Belgeler". The comparison is case-insensitive, the separator is the last " - " in the
    /// title, and a title that would become empty (the window is only the app name) is kept whole
    /// so a row is never blank.
    /// </summary>
    internal static string ShortenWindowTitle(string title, string appTitle)
    {
        string full = title?.Trim() ?? string.Empty;
        string app = appTitle?.Trim() ?? string.Empty;
        if (full.Length == 0 || app.Length == 0)
        {
            return full;
        }

        if (full.Length <= app.Length + 3)
        {
            return full;
        }

        int separator = full.LastIndexOf(" - ", StringComparison.Ordinal);
        if (separator <= 0)
        {
            return full;
        }

        string suffix = full[(separator + 3)..].Trim();
        if (!string.Equals(suffix, app, StringComparison.OrdinalIgnoreCase))
        {
            return full;
        }

        string document = full[..separator].Trim();
        return document.Length == 0 ? full : document;
    }
}
