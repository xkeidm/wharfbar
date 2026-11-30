using System.IO;
using System.Text;
using WharfBeing.Models;

namespace WharfBeing.Services;

/// <summary>
/// Publishes <see cref="AppPaths.SummaryPath"/> for WharfBar's top-bar indicator. WharfBeing keeps
/// owning the data; the file is a small read-only projection refreshed:
/// <list type="bullet">
/// <item>shortly after startup (so the file exists quickly),</item>
/// <item>every 60 s,</item>
/// <item>after <see cref="AppServices.DataChanged"/>, coalesced to at most one write per 5 s,</item>
/// <item>and once best-effort on exit.</item>
/// </list>
/// The snapshot read and the file write both run on the thread pool, so the UI thread is never
/// blocked (the repository serialises every query behind one lock and the settings reader is locked
/// too, so both are safe to read from a background thread). Every failure is logged and swallowed:
/// this service must never crash or stall the app. Writes are atomic (temp file in the same folder
/// then replace) and UTF-8 without BOM.
/// </summary>
internal sealed class LiveSummaryWriter : IDisposable
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan WriteInterval = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan MinimumWriteGap = TimeSpan.FromSeconds(5);

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _path;
    private readonly Func<TodaySnapshot> _readToday;
    private readonly Func<SettingsModel> _readSettings;
    private readonly object _gate = new();
    private readonly object _ioGate = new();
    private readonly System.Threading.Timer _timer;

    private DateTime _lastWriteAttemptUtc = DateTime.MinValue;
    private bool _writeRunning;
    private bool _started;
    private bool _stopped;

    /// <param name="path">Target file; the containing directory is created if needed.</param>
    /// <param name="readToday">Snapshot source (normally <c>AppServices.Aggregator.GetToday</c>).</param>
    /// <param name="readSettings">Settings source (normally <c>AppServices.Settings.Current</c>).</param>
    internal LiveSummaryWriter(string path, Func<TodaySnapshot> readToday, Func<SettingsModel> readSettings)
    {
        _path = path;
        _readToday = readToday;
        _readSettings = readSettings;
        _timer = new System.Threading.Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Starts the startup write + 60 s cadence and the <see cref="AppServices.DataChanged"/> hook.</summary>
    internal void Start()
    {
        lock (_gate)
        {
            if (_started || _stopped)
            {
                return;
            }

            _started = true;
        }

        AppServices.DataChanged += OnDataChanged;
        _timer.Change(StartupDelay, WriteInterval);
    }

    /// <summary>
    /// Final best-effort write on exit. Call <see cref="Dispose"/> first (stops scheduling) and call
    /// both before the repository is disposed.
    /// </summary>
    internal void Flush()
    {
        try
        {
            _ = WriteOnce(force: true);
        }
        catch (Exception ex)
        {
            CrashLog.Write("summary-exit", ex);
        }
    }

    /// <summary>Reads the snapshot, serializes and atomically writes it. Never throws. Returns whether the file was written.</summary>
    internal bool WriteOnce(bool force)
    {
        lock (_ioGate)
        {
            lock (_gate)
            {
                if (!force && _stopped)
                {
                    return false;
                }
            }

            try
            {
                TodaySnapshot today = _readToday();
                SettingsModel settings = _readSettings();
                LiveSummary summary = LiveSummary.From(today, settings, DateTime.UtcNow);
                bool written = TryWriteAtomic(_path, LiveSummaryJson.Serialize(summary));
                lock (_gate)
                {
                    _lastWriteAttemptUtc = DateTime.UtcNow;
                }

                return written;
            }
            catch (Exception ex)
            {
                CrashLog.Write("summary", ex);
                return false;
            }
        }
    }

    /// <summary>
    /// Writes <paramref name="json"/> atomically: a temp file next to the target, then a replace.
    /// Retries once on <see cref="IOException"/> (a reader may hold the file for a moment); any other
    /// failure is logged and reported as <c>false</c>.
    /// </summary>
    internal static bool TryWriteAtomic(string path, string json)
    {
        string directory = Path.GetDirectoryName(path) ?? AppPaths.DataDirectory;
        string temp = path + ".tmp";
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                _ = Directory.CreateDirectory(directory);
                File.WriteAllText(temp, json, Utf8NoBom);
                File.Move(temp, path, overwrite: true);
                return true;
            }
            catch (IOException) when (attempt == 0)
            {
                // Transient sharing violation: retry exactly once.
            }
            catch (Exception ex)
            {
                CrashLog.Write("summary-write", ex);
                TryDelete(temp);
                return false;
            }
        }
    }

    private void Tick() => QueueWrite(throttle: false);

    private void OnDataChanged() => QueueWrite(throttle: true);

    private void QueueWrite(bool throttle)
    {
        lock (_gate)
        {
            if (_stopped || _writeRunning)
            {
                return;
            }

            if (throttle && DateTime.UtcNow - _lastWriteAttemptUtc < MinimumWriteGap)
            {
                return;
            }

            _writeRunning = true;
        }

        _ = Task.Run(WriteOnThreadPool);
    }

    private void WriteOnThreadPool()
    {
        try
        {
            _ = WriteOnce(force: false);
        }
        finally
        {
            lock (_gate)
            {
                _writeRunning = false;
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Cleanup is best effort; a leftover .tmp is harmless and overwritten next time.
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
        }

        _timer.Dispose();
        if (_started)
        {
            AppServices.DataChanged -= OnDataChanged;
        }
    }
}
