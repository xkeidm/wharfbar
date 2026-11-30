using WharfBar.Models;
using WharfBar.Native;

namespace WharfBar.Services;

internal sealed class WindowActivationService
{
    /// <summary>
    /// Foreground window captured on dock icon mouse-down, before the dock may steal focus.
    /// </summary>
    private IntPtr _foregroundAtClick;

    /// <summary>
    /// Last hwnd we activated from the dock — used when WharfBar already held focus at click.
    /// </summary>
    private IntPtr _lastActivatedHwnd;

    private static readonly uint CurrentProcessId = (uint)Environment.ProcessId;

    internal void CaptureForegroundHint()
    {
        _foregroundAtClick = NativeMethods.GetForegroundWindow();
    }

    /// <summary>Keeps toggle-minimize state coherent after a cued restore activated the window.</summary>
    internal void NoteDockActivated(IntPtr hwnd) => _lastActivatedHwnd = hwnd;

    /// <summary>
    /// A drag is a reorder, not a window switch: OLE drag activates the borderless dock window, so
    /// after the gesture the focus captured at mouse-down is handed back. Only runs while the dock
    /// itself holds the foreground (a real click on another app is left alone).
    /// </summary>
    internal void RestoreForegroundAfterInteraction()
    {
        IntPtr foreground = NativeMethods.GetForegroundWindow();
        if (!IsCurrentProcessWindow(foreground)
            || _foregroundAtClick == IntPtr.Zero
            || IsCurrentProcessWindow(_foregroundAtClick))
        {
            return;
        }

        // Our own borderless window owns the foreground; the foreground lock still refuses a bare
        // SetForegroundWindow from a freshly activated overlay, so attach like the Settings path.
        _ = ForegroundHelper.TryActivate(_foregroundAtClick);
    }

    internal bool TryActivate(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        if (NativeMethods.IsIconic(hwnd))
        {
            RestoreMinimized(hwnd);
        }

        return NativeMethods.SetForegroundWindow(hwnd);
    }

    /// <summary>
    /// Brings a minimized window back. A window that was maximized when it was minimized must come
    /// back maximized: <c>SW_RESTORE</c> can return it to its floating size (the "opens big then
    /// shrinks" report), so the saved placement decides between <c>SW_SHOWMAXIMIZED</c> and
    /// <c>SW_RESTORE</c>. Shared by every restore path (dock click, preview card, restore cue).
    /// </summary>
    internal static void RestoreMinimized(IntPtr hwnd)
    {
        bool probe = WindowPlacement.TryGet(hwnd, out int flags, out int showCommand);
        bool maximized = WindowRestorePolicy.ShouldRestoreMaximized(
            probe,
            flags,
            showCommand,
            NativeMethods.IsZoomed(hwnd));

        if (maximized)
        {
            _ = NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOWMAXIMIZED);
            // Task Manager (and some other apps) manage window state via WM_SYSCOMMAND only;
            // ShowWindow alone is ignored there.
            _ = NativeMethods.PostMessage(hwnd, NativeMethods.WM_SYSCOMMAND, NativeMethods.SC_MAXIMIZE, IntPtr.Zero);
            return;
        }

        _ = NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
        _ = NativeMethods.PostMessage(hwnd, NativeMethods.WM_SYSCOMMAND, NativeMethods.SC_RESTORE, IntPtr.Zero);
    }

    internal bool TryMinimize(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        _ = NativeMethods.ShowWindow(hwnd, NativeMethods.SW_MINIMIZE);
        _ = NativeMethods.PostMessage(hwnd, NativeMethods.WM_SYSCOMMAND, NativeMethods.SC_MINIMIZE, IntPtr.Zero);
        return true;
    }

    /// <summary>
    /// Launch if not running; restore/activate if minimized or in background;
    /// minimize if the app was already the foreground app (taskbar-style toggle).
    /// </summary>
    internal void LaunchOrActivate(DockAppItem item, ProcessLauncherService launcher)
    {
        if (item.IsRunning && item.MainWindowHandle != IntPtr.Zero)
        {
            IntPtr hwnd = item.MainWindowHandle;

            if (NativeMethods.IsIconic(hwnd))
            {
                if (TryActivate(hwnd))
                {
                    _lastActivatedHwnd = hwnd;
                }

                return;
            }

            if (ShouldMinimize(hwnd))
            {
                if (TryMinimize(hwnd))
                {
                    _lastActivatedHwnd = IntPtr.Zero;
                }

                return;
            }

            if (TryActivate(hwnd))
            {
                _lastActivatedHwnd = hwnd;
                return;
            }
        }

        if (!string.IsNullOrWhiteSpace(item.Path))
        {
            launcher.Launch(item.Path, item.Args);
        }
    }

    private bool ShouldMinimize(IntPtr appHwnd)
    {
        IntPtr fg = _foregroundAtClick != IntPtr.Zero
            ? _foregroundAtClick
            : NativeMethods.GetForegroundWindow();

        if (BelongsToSameProcess(appHwnd, fg))
        {
            return true;
        }

        // Dock already held focus: mouse-down hint is WharfBar, not the app.
        // Toggle minimize if this is the window we last brought forward.
        return IsCurrentProcessWindow(fg) && _lastActivatedHwnd == appHwnd;
    }

    private static bool BelongsToSameProcess(IntPtr appHwnd, IntPtr other)
    {
        if (appHwnd == IntPtr.Zero || other == IntPtr.Zero)
        {
            return false;
        }

        if (appHwnd == other)
        {
            return true;
        }

        NativeMethods.GetWindowThreadProcessId(appHwnd, out uint appPid);
        NativeMethods.GetWindowThreadProcessId(other, out uint otherPid);
        return appPid != 0 && appPid == otherPid;
    }

    private static bool IsCurrentProcessWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == CurrentProcessId;
    }
}
