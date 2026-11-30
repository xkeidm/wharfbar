namespace WharfBar.Native;

/// <summary>
/// Pure decision for restoring a minimized window: a window that was maximized when the user
/// minimized it must come back maximized.
///
/// <para>Calling <c>ShowWindow(SW_RESTORE)</c> on a minimized window always returns it to its
/// <b>normal</b> size — Windows honors the restore-to-maximized bit only through the saved
/// placement (or <c>SW_SHOWMAXIMIZED</c>/<c>SC_MAXIMIZE</c>). The old restore path used
/// <c>SW_RESTORE</c> unconditionally, so a maximized browser/tool restored from the dock visibly
/// appeared large and then shrank to its floating size. <see cref="WINDOWPLACEMENT"/> is the
/// documented source of the bit: <c>showCmd == SW_SHOWMINIMIZED</c> plus the
/// <c>WPF_RESTORETOMAXIMIZED</c> flag.</para>
/// </summary>
internal static class WindowRestorePolicy
{
    /// <summary><c>SW_SHOWMINIMIZED</c> — the placement <c>showCmd</c> while the window is minimized.</summary>
    internal const int ShowMinimized = 2;

    /// <summary><c>WPF_RESTORETOMAXIMIZED</c>: the minimized window will be maximized when restored.</summary>
    internal const int RestoreToMaximizedFlag = 0x0002;

    /// <summary>
    /// True when the window's saved placement says it must come back maximized. A placement whose
    /// <c>showCmd</c> is already <c>SW_SHOWMAXIMIZED</c> (some applications keep it while iconic)
    /// counts too; the flag is the primary signal.
    /// </summary>
    internal static bool ShouldRestoreMaximized(int placementFlags, int showCommand)
        => (placementFlags & RestoreToMaximizedFlag) != 0
           || showCommand == NativeMethods.SW_SHOWMAXIMIZED;

    /// <summary>
    /// Best-effort decision when <c>GetWindowPlacement</c> is unavailable: a window minimized from
    /// a maximized state keeps the maximized style on some applications, so <c>IsZoomed</c> is used
    /// as the fallback rather than the primary signal.
    /// </summary>
    internal static bool ShouldRestoreMaximized(bool placementProbeSucceeded, int placementFlags, int showCommand, bool isZoomed)
        => placementProbeSucceeded ? ShouldRestoreMaximized(placementFlags, showCommand) : isZoomed;
}
