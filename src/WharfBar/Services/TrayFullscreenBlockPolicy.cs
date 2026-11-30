using WharfBar.Native;

namespace WharfBar.Services;

/// <summary>
/// Pure decision for the one check that can stop a tray read outright: a fullscreen foreground
/// window on the primary monitor. The buttons only exist inside a gated state blip (a parked
/// auto-hide tray virtualizes them), and a blip taken under a fullscreen app both flaps the work
/// area and reads nothing — measured 2026-11-09 under WharfBar's own fullscreen colour picker — so
/// no blip runs there.
///
/// <para>
/// The shell's own desktop is the exception that matters in practice. <c>Progman</c> (or the
/// <c>WorkerW</c> that hosts the desktop) covers its whole monitor, so a plain rectangle test calls
/// it "fullscreen", and it is the foreground window whenever no application has focus — the normal
/// state right after a tray menu closes, which is exactly the moment a VPN/network event asks for a
/// fresh read. Counting it silently dropped every event-driven refresh (2026-11-27 field report:
/// Tailscale was disconnected from its own tray menu, the log repeated
/// <c>state-blip skipped: fullscreen foreground on primary (class='Progman' title='Program
/// Manager')</c>, and the mirrored icon kept saying "Connected" for the whole session). The desktop
/// never virtualizes the tray, so it must not block the read.
/// </para>
/// </summary>
internal static class TrayFullscreenBlockPolicy
{
    /// <summary>DWM stretches a maximized frame a couple of pixels past its monitor.</summary>
    private const int EdgeTolerancePx = 2;

    /// <summary>Window classes of the shell's desktop hosts — never a fullscreen application.</summary>
    private static readonly HashSet<string> ShellDesktopClasses = new(StringComparer.Ordinal)
    {
        "Progman",
        "WorkerW",
    };

    /// <summary>
    /// True for the desktop host classes. The caller also compares the HWND against
    /// <c>GetShellWindow</c> / <c>GetDesktopWindow</c>: a shell replacement can host the desktop
    /// under its own class.
    /// </summary>
    internal static bool IsShellDesktop(string? className) =>
        className is not null && ShellDesktopClasses.Contains(className);

    /// <summary>True when the window covers its whole monitor (a fullscreen app, not a normal window).</summary>
    internal static bool CoversMonitor(RECT window, RECT monitor) =>
        window.Left <= monitor.Left + EdgeTolerancePx
        && window.Top <= monitor.Top + EdgeTolerancePx
        && window.Right >= monitor.Right - EdgeTolerancePx
        && window.Bottom >= monitor.Bottom - EdgeTolerancePx;

    /// <summary>
    /// True when this foreground window must keep the state blip from running. Only a real
    /// application covering the primary monitor qualifies: a maximized frame is <c>IsZoomed</c> (DWM
    /// stretches it past the monitor), a minimized one is not a fullscreen app, and the desktop is
    /// never one.
    /// </summary>
    internal static bool BlocksStateBlip(bool shellDesktop, bool iconic, bool zoomed, bool coversMonitor) =>
        !shellDesktop && !iconic && !zoomed && coversMonitor;
}
