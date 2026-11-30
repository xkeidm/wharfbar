using System.Diagnostics;
using System.IO;
using System.Text;

namespace WharfBeing.Native;

/// <summary>Snapshot of the window that currently owns the foreground.</summary>
internal readonly record struct ForegroundInfo(
    IntPtr Hwnd,
    uint ProcessId,
    string ProcessName,
    string? ExePath,
    string WindowTitle,
    string ClassName)
{
    internal bool IsEmpty => Hwnd == IntPtr.Zero || ProcessId == 0;

    /// <summary>Desktop / wallpaper owns the input, so there is screen time but no application.</summary>
    internal bool IsDesktop => ClassName is "Progman" or "WorkerW" or "Shell_TrayWnd";

    /// <summary>
    /// Windows shell UI (Start menu, search, task view, notification centre). Counted as
    /// "Windows" system time instead of being attributed to a bogus host process.
    /// </summary>
    internal bool IsShellSurface => ClassName is
        "Windows.UI.Core.CoreWindow" or
        "XamlExplorerHostIslandWindow" or
        "TopLevelWindowForOverflowXamlIsland" or
        "MultitaskingViewFrame" or
        "TaskSwitcherWnd" or
        "NotifyIconOverflowWindow" or
        "Shell_SecondaryTrayWnd" or
        "ForegroundStaging";

    internal string DisplayTitle => string.IsNullOrWhiteSpace(WindowTitle) ? ProcessName : WindowTitle;

    /// <summary>
    /// WharfBar (the desktop shell this app ships with) is chrome, not an application the user works
    /// in: its top bar, dock, island panel and settings window own the foreground whenever the user
    /// interacts with the shell, and counting that as "WharfBar time" would dominate the usage
    /// report. The tracker skips it exactly like its own window.
    /// </summary>
    internal bool IsWharfBarShell =>
        string.Equals(ProcessName, "WharfBar", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Reads the foreground window and resolves its process identity (no hooks, no injection).</summary>
internal static class ForegroundReader
{
    internal static ForegroundInfo Read()
    {
        IntPtr hwnd = Win32.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return default;
        }

        // Do not attribute a minimized or cloaked window (another virtual desktop) as active.
        if (Win32.IsIconic(hwnd))
        {
            return default;
        }

        if (Win32.DwmGetWindowAttribute(hwnd, Win32.DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
        {
            return default;
        }

        _ = Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0)
        {
            return default;
        }

        var title = new StringBuilder(512);
        _ = Win32.GetWindowTextW(hwnd, title, title.Capacity);
        var cls = new StringBuilder(256);
        _ = Win32.GetClassNameW(hwnd, cls, cls.Capacity);

        (string processName, string? exePath) = ResolveProcess(pid);
        return new ForegroundInfo(hwnd, pid, processName, exePath, title.ToString(), cls.ToString());
    }

    private static readonly Dictionary<uint, (string Name, string? Path, DateTime At)> ProcessCache = [];
    private static readonly object CacheGate = new();

    /// <summary>
    /// Resolves process name + image path with PROCESS_QUERY_LIMITED_INFORMATION, which also works for
    /// elevated windows. Cached briefly: the tracker calls this once per second with the same pid.
    /// </summary>
    internal static (string Name, string? Path) ResolveProcess(uint pid)
    {
        lock (CacheGate)
        {
            if (ProcessCache.TryGetValue(pid, out var cached) && (DateTime.UtcNow - cached.At).TotalSeconds < 5)
            {
                return (cached.Name, cached.Path);
            }
        }

        (string name, string? path) = QueryProcess(pid);

        lock (CacheGate)
        {
            if (ProcessCache.Count > 256)
            {
                ProcessCache.Clear();
            }

            ProcessCache[pid] = (name, path, DateTime.UtcNow);
        }

        return (name, path);
    }

    private static (string Name, string? Path) QueryProcess(uint pid)
    {
        IntPtr handle = Win32.OpenProcess(Win32.ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero)
        {
            return (FallbackName(pid), null);
        }

        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            if (Win32.QueryFullProcessImageNameW(handle, 0, sb, ref size) && size > 0)
            {
                string exe = sb.ToString(0, size);
                return (System.IO.Path.GetFileNameWithoutExtension(exe), exe);
            }
        }
        finally
        {
            _ = Win32.CloseHandle(handle);
        }

        return (FallbackName(pid), null);
    }

    private static string FallbackName(uint pid)
    {
        try
        {
            using Process process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch
        {
            return "unknown";
        }
    }

    /// <summary>True when the path lives under Windows system directories (shell/host processes).</summary>
    internal static bool IsSystemPath(string? exePath)
    {
        if (string.IsNullOrEmpty(exePath))
        {
            return false;
        }

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return exePath.StartsWith(windows, StringComparison.OrdinalIgnoreCase)
            && !exePath.Contains(Path.Combine("Windows", "SystemApps"), StringComparison.OrdinalIgnoreCase);
    }
}
