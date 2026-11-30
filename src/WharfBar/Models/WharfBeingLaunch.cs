using System.IO;

namespace WharfBar.Models;

/// <summary>What the "Open WharfBeing" action does for the tracker state found right now.</summary>
internal enum WharfBeingLaunchAction
{
    /// <summary>Nothing can be done: no running window to raise and no executable to start.</summary>
    None,

    /// <summary>
    /// The tracker is running with a main window: raise that window (restore it if minimized)
    /// instead of starting a second process.
    /// </summary>
    BringToFront,

    /// <summary>
    /// Start the resolved executable. Also used while the tracker runs without a window: the
    /// tracker's own single-instance guard shows the existing shell for the second call.
    /// </summary>
    Start,
}

/// <summary>Result of the pure launch/open decision: the action plus what it needs to run.</summary>
internal readonly record struct WharfBeingLaunchPlan(
    WharfBeingLaunchAction Action,
    string? ExecutablePath,
    IntPtr MainWindowHandle)
{
    internal bool CanExecute => Action != WharfBeingLaunchAction.None;
}

/// <summary>
/// Pure launch/open path precedence and action policy for the WharfBeing app that ships beside
/// WharfBar. No file system, process or Win32 access here: the caller supplies the candidates and
/// the existence predicate, so the precedence and the "open vs start" rule are unit-testable.
/// </summary>
internal static class WharfBeingLaunchPolicy
{
    internal const string ProcessName = "WharfBeing";

    internal const string ExeName = "WharfBeing.exe";

    /// <summary>Folder the co-located app ships in (<c>AppContext.BaseDirectory\WharfBeing\</c>).</summary>
    internal const string AppFolderName = "WharfBeing";

    /// <summary>
    /// Ordered executable candidates for the tracker:
    /// <list type="number">
    ///   <item>the explicit soft <c>topBar.wharfBeingPath</c> override (an intentional choice wins),</item>
    ///   <item>the app shipped beside WharfBar (<c>BaseDirectory\WharfBeing\WharfBeing.exe</c>),</item>
    ///   <item>a development copy directly beside WharfBar.exe (<c>BaseDirectory\WharfBeing.exe</c>),</item>
    ///   <item>the executable path observed from a running tracker (a repo build is in no install location),</item>
    ///   <item>the standard per-user / machine install locations.</item>
    /// </list>
    /// Blank candidates are skipped; the first candidate that exists wins. The co-located order puts
    /// the app that ships with WharfBar before any observed/install path, so a stray copy on the
    /// machine cannot shadow the bundled one; an explicit path override still wins over both.
    /// </summary>
    internal static IReadOnlyList<string> CandidatePaths(
        string? configuredPath,
        string? baseDirectory,
        string? observedExePath,
        string? localAppData,
        string? programFiles,
        string? programFilesX86)
    {
        var candidates = new List<string>(8);

        Add(candidates, configuredPath);

        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            Add(candidates, Path.Combine(baseDirectory, AppFolderName, ExeName));
            Add(candidates, Path.Combine(baseDirectory, ExeName));
        }

        Add(candidates, observedExePath);

        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            Add(candidates, Path.Combine(localAppData, AppFolderName, ExeName));
            Add(candidates, Path.Combine(localAppData, "Programs", AppFolderName, ExeName));
        }

        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            Add(candidates, Path.Combine(programFiles, AppFolderName, ExeName));
        }

        if (!string.IsNullOrWhiteSpace(programFilesX86))
        {
            Add(candidates, Path.Combine(programFilesX86, AppFolderName, ExeName));
        }

        return candidates;
    }

    /// <summary>First candidate that exists, in the given order; <c>null</c> when none does.</summary>
    internal static string? ResolveFirstExisting(
        IEnumerable<string> candidates,
        Func<string, bool> fileExists)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(fileExists);

        foreach (string candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && fileExists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// Action decision. A running tracker with a window is raised; otherwise the resolved
    /// executable is started (a running tracker without a window is started too: its own
    /// single-instance guard shows the shell). No path and no window means "nothing to do".
    /// </summary>
    internal static WharfBeingLaunchPlan Decide(
        bool isRunning,
        IntPtr windowHandle,
        string? resolvedExecutablePath)
    {
        if (isRunning && windowHandle != IntPtr.Zero)
        {
            return new WharfBeingLaunchPlan(WharfBeingLaunchAction.BringToFront, null, windowHandle);
        }

        return string.IsNullOrWhiteSpace(resolvedExecutablePath)
            ? new WharfBeingLaunchPlan(WharfBeingLaunchAction.None, null, IntPtr.Zero)
            : new WharfBeingLaunchPlan(WharfBeingLaunchAction.Start, resolvedExecutablePath, IntPtr.Zero);
    }

    /// <summary>
    /// True when the Open/Start action can do something: there is either a window to raise or an
    /// executable to start.
    /// </summary>
    internal static bool CanOpen(bool isRunning, IntPtr windowHandle, string? resolvedExecutablePath)
        => Decide(isRunning, windowHandle, resolvedExecutablePath).CanExecute;

    /// <summary>
    /// Auto-start with the shell: only when the soft setting is on, the tracker is not already
    /// running and an executable resolves. Never force-starts an independent tracker that is
    /// already up, and never opens a second instance.
    /// </summary>
    internal static bool ShouldAutoStart(
        bool enabled,
        bool isRunning,
        string? resolvedExecutablePath)
        => enabled && !isRunning && !string.IsNullOrWhiteSpace(resolvedExecutablePath);

    /// <summary>
    /// Arguments for the shell's own (non-interactive) start. WharfBeing understands
    /// <c>--minimized</c> (it then stays in the tray with the tracker running), so a shell boot does
    /// not pop a second window over the desktop every time. A user-initiated "Open WharfBeing" passes
    /// no arguments — the user asked to see it.
    /// </summary>
    internal static IReadOnlyList<string> AutoStartArguments { get; } = ["--minimized"];

    private static void Add(List<string> candidates, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        string trimmed = path.Trim();
        if (trimmed.Length > 0)
        {
            candidates.Add(trimmed);
        }
    }
}
