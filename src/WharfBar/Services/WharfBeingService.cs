using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using WharfBar.Models;
using WharfBar.Native;

namespace WharfBar.Services;

/// <summary>
/// WharfBeing integration. WharfBeing is an independent digital-wellbeing tracker that ships beside
/// WharfBar (<c>AppContext.BaseDirectory\WharfBeing\WharfBeing.exe</c>, with a development copy
/// possibly directly beside WharfBar.exe) and can also be installed on its own. Its UI is never
/// embedded and no assembly is loaded (ADR-017 untouched): WharfBar
/// <list type="bullet">
///   <item>reads the documented atomic summary at <c>%LOCALAPPDATA%\WharfBeing\summary.json</c>, and</item>
///   <item>starts the exe (or raises the running tracker's window) as a separate process.</item>
/// </list>
///
/// The poll is a cheap stat every 30 s, a full read only when the file stamp changed, plus a
/// process-name probe on the same tick (never a second, faster timer). Opening the flyout / island
/// card calls <see cref="Refresh"/> for an on-demand read. Everything is best-effort: a missing,
/// unreadable or invalid summary is "no data" and never throws into the UI.
/// </summary>
internal sealed class WharfBeingService : IDisposable
{
    /// <summary>Process name probed for the "running" state (the tracker's exe name).</summary>
    internal const string ProcessName = WharfBeingLaunchPolicy.ProcessName;

    internal const string ExeName = WharfBeingLaunchPolicy.ExeName;

    private const string SummaryFileName = "summary.json";

    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    private readonly Dispatcher _dispatcher;

    private readonly ConfigService _config;

    private readonly string _summaryPath;

    private readonly string _localAppData;

    private readonly Timer _timer;

    private WharfBeingSnapshot _snapshot = WharfBeingSnapshot.Empty;

    private FileStamp _stamp;

    private int _polling;

    /// <summary>Path of a running tracker copy, captured on the 30 s probe (may be null).</summary>
    private volatile string? _observedExePath;

    /// <param name="dispatcher">UI dispatcher the <see cref="Changed"/> event is raised on.</param>
    /// <param name="config">Source of the soft <c>topBar.wharfBeingPath</c> / auto-start settings.</param>
    /// <param name="localAppData">
    /// Test/diagnostic override for the summary directory root. Product code passes <c>null</c>.
    /// </param>
    internal WharfBeingService(Dispatcher dispatcher, ConfigService config, string? localAppData = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _config = config ?? throw new ArgumentNullException(nameof(config));

        string root = localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _localAppData = root;
        _summaryPath = Path.Combine(root, ProcessName, SummaryFileName);

        // Seed the snapshot before any window subscribes, so the first paint is already correct.
        // A poll must never take the shell down with it (missing profile, weird path, locked file).
        try
        {
            _snapshot = Poll(forceRead: true);
        }
        catch (Exception)
        {
            _snapshot = WharfBeingSnapshot.Empty;
        }

        _timer = new Timer(_ => OnTick(), null, PollInterval, PollInterval);
    }

    /// <summary>Raised on the UI dispatcher when the summary, its freshness or the process state changed.</summary>
    internal event EventHandler? Changed;

    /// <summary>Latest normalized summary. Never null; <see cref="WharfBeingSnapshot.HasData"/> is false when absent.</summary>
    internal WharfBeingSnapshot Snapshot => Volatile.Read(ref _snapshot);

    /// <summary>Path the summary is read from (diagnostics/tests).</summary>
    internal string SummaryPath => _summaryPath;

    /// <summary>Re-reads the summary now (called when the flyout / island card opens). Runs on the caller's thread.</summary>
    internal void Refresh() => PublishIfChanged(Poll(forceRead: true));

    /// <summary>Executable path observed from the running tracker, if it could be read. Diagnostics/tests.</summary>
    internal string? ObservedExePath => _observedExePath;

    /// <summary>
    /// Resolves the WharfBeing executable. The co-located app that ships beside WharfBar
    /// (<c>BaseDirectory\WharfBeing\WharfBeing.exe</c>, then a development copy directly beside
    /// WharfBar.exe) comes before the observed/standard locations, so the bundled tracker wins over
    /// a stray install; the explicit soft <c>topBar.wharfBeingPath</c> override still wins over both.
    /// Returns <c>null</c> when none exists.
    /// </summary>
    internal string? ResolveLaunchPath()
        => WharfBeingLaunchPolicy.ResolveFirstExisting(CandidatePaths(), File.Exists);

    internal bool LaunchPathAvailable => ResolveLaunchPath() is not null;

    /// <summary>
    /// Live state of the Open/Start affordance: <c>IsRunning</c> picks the label (Open vs Start),
    /// <c>CanOpen</c> enables it (a window to raise or an executable to start). One process probe.
    /// </summary>
    internal (bool IsRunning, bool CanOpen) GetOpenState()
    {
        RunningProbe probe = ProbeRunning();
        string? path = ResolveLaunchPath();
        return (probe.IsRunning, WharfBeingLaunchPolicy.CanOpen(probe.IsRunning, probe.MainWindowHandle, path));
    }

    /// <summary>
    /// The single "Open WharfBeing" action. A running tracker with a main window is restored and
    /// brought to the foreground (never a second process); a running tracker without a window and a
    /// stopped tracker start the resolved exe (a running tracker's own single-instance guard shows
    /// its shell). Returns false when no executable resolves or the call fails.
    /// </summary>
    internal bool OpenWharfBeing()
    {
        RunningProbe probe = ProbeRunning();
        string? path = ResolveLaunchPath();
        WharfBeingLaunchPlan plan = WharfBeingLaunchPolicy.Decide(probe.IsRunning, probe.MainWindowHandle, path);
        return Execute(plan);
    }

    /// <summary>
    /// Starts the tracker when a launch path resolves. Returns false when no executable exists or
    /// the start fails; a failed launch is not an error path (the UI shows the reason). Kept as the
    /// start-only primitive; user-facing actions go through <see cref="OpenWharfBeing"/>.
    /// </summary>
    internal bool TryLaunch()
    {
        string? path = ResolveLaunchPath();
        return path is not null && StartProcess(path);
    }

    /// <summary>
    /// Shell-startup auto-start (soft <c>topBar.wharfBeingAutoStart</c>, default on). Best-effort and
    /// never throws: called from an <c>ApplicationIdle</c> dispatch after the shell is up, so a slow
    /// or missing tracker can not delay the bar/dock. A tracker that is already running is left
    /// alone. The shell starts it **minimized** (<c>--minimized</c>) so a WharfBar boot does not pop
    /// the tracker window over the desktop; the user opens it from the top bar / island. WharfBeing
    /// is independent: WharfBar deliberately does NOT stop it on exit (the user's tracker keeps
    /// recording when the shell closes).
    /// </summary>
    internal bool AutoStartIfEnabled()
    {
        try
        {
            bool enabled = _config.Current.TopBar?.WharfBeingAutoStart
                ?? TopBarConfig.DefaultWharfBeingAutoStart;
            RunningProbe probe = ProbeRunning();
            string? path = ResolveLaunchPath();
            if (!WharfBeingLaunchPolicy.ShouldAutoStart(enabled, probe.IsRunning, path))
            {
                return false;
            }

            if (StartProcess(path!, WharfBeingLaunchPolicy.AutoStartArguments))
            {
                return true;
            }

            Debug.WriteLine("WharfBar: WharfBeing auto-start failed");
            return false;
        }
        catch (Exception ex)
        {
            // Startup must never depend on the optional tracker.
            Debug.WriteLine($"WharfBar: WharfBeing auto-start skipped — {ex.Message}");
            return false;
        }
    }

    private bool Execute(WharfBeingLaunchPlan plan)
    {
        switch (plan.Action)
        {
            case WharfBeingLaunchAction.BringToFront:
                // A tracker parked in the tray / minimized: restore the main window first, then
                // raise it (ForegroundHelper attaches to the foreground thread so Windows' focus
                // lock does not refuse the activation).
                _ = NativeMethods.ShowWindow(plan.MainWindowHandle, NativeMethods.SW_RESTORE);
                bool raised = ForegroundHelper.TryActivate(plan.MainWindowHandle);
                if (!raised)
                {
                    Debug.WriteLine("WharfBar: WharfBeing window could not be focused");
                }

                return true;

            case WharfBeingLaunchAction.Start:
                return plan.ExecutablePath is not null && StartProcess(plan.ExecutablePath);

            default:
                return false;
        }
    }

    private static bool StartProcess(string path, IReadOnlyList<string>? arguments = null)
    {
        try
        {
            var startInfo = new ProcessStartInfo(path)
            {
                // The tracker is a plain executable; no shell verb or document association is needed.
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty,
            };

            if (arguments is not null)
            {
                foreach (string argument in arguments)
                {
                    startInfo.ArgumentList.Add(argument);
                }
            }

            using Process? process = Process.Start(startInfo);
            return process is not null;
        }
        catch (Exception ex) when (ex is InvalidOperationException
            or System.ComponentModel.Win32Exception
            or IOException
            or UnauthorizedAccessException)
        {
            Debug.WriteLine($"WharfBar: WharfBeing launch failed — {ex.Message}");
            return false;
        }
    }

    private IEnumerable<string> CandidatePaths()
    {
        string configured = _config.Current.TopBar?.WharfBeingPath ?? string.Empty;
        string expanded = string.IsNullOrWhiteSpace(configured)
            ? string.Empty
            : Environment.ExpandEnvironmentVariables(configured.Trim());

        return WharfBeingLaunchPolicy.CandidatePaths(
            expanded,
            AppContext.BaseDirectory,
            _observedExePath,
            _localAppData,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
    }

    private void OnTick()
    {
        // System.Threading.Timer can overlap a slow tick; one poll at a time is enough.
        if (Interlocked.Exchange(ref _polling, 1) == 1)
        {
            return;
        }

        try
        {
            PublishIfChanged(Poll(forceRead: false));
        }
        catch (Exception)
        {
            // A background poll must never crash the shell; the next tick retries.
        }
        finally
        {
            Volatile.Write(ref _polling, 0);
        }
    }

    private void PublishIfChanged(WharfBeingSnapshot next)
    {
        WharfBeingSnapshot previous = Volatile.Read(ref _snapshot);
        if (previous.SameAs(next))
        {
            return;
        }

        Volatile.Write(ref _snapshot, next);

        if (_dispatcher.CheckAccess())
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            _ = _dispatcher.BeginInvoke(new Action(() => Changed?.Invoke(this, EventArgs.Empty)));
        }
    }

    private WharfBeingSnapshot Poll(bool forceRead)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        bool isRunning = DetectRunning();
        WharfBeingSnapshot previous = Volatile.Read(ref _snapshot);

        FileStamp stamp;
        try
        {
            stamp = ReadStamp();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return WharfBeingSummaryParser.Rebase(previous, now, isRunning);
        }

        if (!stamp.Exists)
        {
            _stamp = stamp;
            return WharfBeingSnapshot.Absent(isRunning);
        }

        // Cheap path: the file did not change, only freshness/process state can differ.
        if (!forceRead && stamp == _stamp)
        {
            return WharfBeingSummaryParser.Rebase(previous, now, isRunning);
        }

        string json;
        try
        {
            json = File.ReadAllText(_summaryPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file being replaced mid-read or a transient sharing violation: keep the last
            // snapshot instead of hiding the item for one tick. The stamp is not advanced, so the
            // next tick retries.
            return WharfBeingSummaryParser.Rebase(previous, now, isRunning);
        }

        _stamp = stamp;
        return WharfBeingSummaryParser.Parse(json, now, isRunning);
    }

    private FileStamp ReadStamp()
    {
        var info = new FileInfo(_summaryPath);
        return info.Exists
            ? new FileStamp(true, info.Length, info.LastWriteTimeUtc.Ticks)
            : default;
    }

    /// <summary>
    /// One cheap process probe. Prefers a process that has a main window (the actionable one when
    /// the app is already running) and records that process's own executable path, so a build-folder
    /// copy that is not in any install location can be started again.
    /// </summary>
    private RunningProbe ProbeRunning()
    {
        try
        {
            Process[] processes = Process.GetProcessesByName(ProcessName);
            try
            {
                if (processes.Length == 0)
                {
                    return default;
                }

                Process? withWindow = null;
                foreach (Process process in processes)
                {
                    if (HasMainWindow(process))
                    {
                        withWindow = process;
                        break;
                    }
                }

                Process chosen = withWindow ?? processes[0];
                RecordObservedPath(chosen);
                return new RunningProbe(
                    IsRunning: true,
                    withWindow is not null ? MainWindowHandleOf(withWindow) : IntPtr.Zero);
            }
            finally
            {
                // Process objects own native handles; the probe runs every 30 s, so they are released.
                foreach (Process process in processes)
                {
                    process.Dispose();
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException
            or System.ComponentModel.Win32Exception
            or UnauthorizedAccessException)
        {
            return default;
        }
    }

    private static bool HasMainWindow(Process process)
        => MainWindowHandleOf(process) != IntPtr.Zero;

    private static IntPtr MainWindowHandleOf(Process process)
    {
        try
        {
            return process.MainWindowHandle;
        }
        catch (InvalidOperationException)
        {
            // The process exited between the name probe and the handle read.
            return IntPtr.Zero;
        }
    }

    private bool DetectRunning() => ProbeRunning().IsRunning;

    /// <summary>
    /// Remembers the running tracker's own executable path. A copy started from a build folder
    /// (the usual case for the user's own WharfBeing checkout) is not in any standard install
    /// location, so after the first time it is seen running the "Open WharfBeing" action can start
    /// it again. Best-effort: reading another process's module needs matching bitness/permissions,
    /// and a refusal is not an error (the configured/candidate paths still apply).
    /// </summary>
    private void RecordObservedPath(Process process)
    {
        try
        {
            string? path = process.MainModule?.FileName;
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                _observedExePath = path;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException
            or System.ComponentModel.Win32Exception
            or NotSupportedException)
        {
            Debug.WriteLine($"WharfBar: WharfBeing exe path probe skipped — {ex.Message}");
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
        Changed = null;
    }

    private readonly record struct FileStamp(bool Exists, long Length, long LastWriteUtcTicks);

    private readonly record struct RunningProbe(bool IsRunning, IntPtr MainWindowHandle);
}
