using System.Runtime.InteropServices;

namespace WharfBar.Native;

/// <summary>
/// Thin <c>GetWindowPlacement</c> wrapper (documented user32 API). Used when a minimized window is
/// restored so its saved maximize state is honored (<see cref="WindowRestorePolicy"/>); no window
/// is ever moved or shown here.
/// </summary>
internal static class WindowPlacement
{
    /// <summary>
    /// Reads the window's placement flags and <c>showCmd</c>. Returns false (and zeroes both) when
    /// the window is gone or the call fails; callers fall back to <c>IsZoomed</c>.
    /// </summary>
    internal static bool TryGet(IntPtr hwnd, out int flags, out int showCommand)
    {
        flags = 0;
        showCommand = 0;
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        var placement = new WINDOWPLACEMENT
        {
            length = Marshal.SizeOf<WINDOWPLACEMENT>(),
        };
        if (!NativeMethods.GetWindowPlacement(hwnd, ref placement))
        {
            System.Diagnostics.Debug.WriteLine(
                $"WharfBar GetWindowPlacement failed: hwnd={hwnd} win32error={Marshal.GetLastWin32Error()}");
            return false;
        }

        flags = placement.flags;
        showCommand = placement.showCmd;
        return true;
    }
}
