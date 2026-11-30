using System.Diagnostics;
using Microsoft.Win32;
using System.IO;
using WharfBeing.Models;
using WharfBeing.Native;

namespace WharfBeing.Services;

/// <summary>
/// The sampler: one 1 s timer reads the foreground window + idle time and accumulates seconds into
/// (day, minute, app) buckets. No hooks, no injection, no per-process scanning — measured well under
/// 1% CPU. Also tracks session lock / sleep so locked time is never counted, and raises unlock
/// events for the "kaç kez döndün" metric.
/// </summary>
internal sealed class TrackingEngine : IDisposable
{
    private const string OwnProcessName = "WharfBeing";

    private readonly UsageRepository _repository;
    private readonly SettingsService _settings;
    private readonly CategoryCatalog _catalog;
    private readonly System.Threading.Timer _timer;
    private readonly object _gate = new();

    private readonly Dictionary<(DateOnly Day, int Minute, string AppKey), double> _pending = [];
    private readonly Dictionary<string, AppRecord> _appCache = new(StringComparer.Ordinal);
    private readonly System.Windows.Threading.Dispatcher _dispatcher;

    private DateTime _lastTickUtc = DateTime.UtcNow;
    private DateTime _lastFlushUtc = DateTime.UtcNow;
    private DateTime _lastPublishUtc = DateTime.MinValue;
    private DateTime _lastSnapshotPersistUtc = DateTime.MinValue;
    private DateTime _idleSinceUtc = DateTime.MinValue;
    private bool _wasLocked;
    private bool _started;
    private bool _disposed;
    private double _todaySeconds;
    private DateOnly _todayKey;

    private string? _activeAppKey;
    private string _activeName = string.Empty;
    private string? _activeExe;

    internal TrackingEngine(
        UsageRepository repository,
        SettingsService settings,
        CategoryCatalog catalog,
        System.Windows.Threading.Dispatcher dispatcher)
    {
        _repository = repository;
        _settings = settings;
        _catalog = catalog;
        _dispatcher = dispatcher;

        if (_settings.Current.TrackingEnabled)
        {
            _state = TrackingState.Active;
        }
        else
        {
            _state = TrackingState.Paused;
        }

        _todayKey = DateOnly.FromDateTime(DateTime.Now);
        _todaySeconds = _repository.SecondsPerDay(_todayKey, _todayKey).Sum();
        _timer = new System.Threading.Timer(_ => Pump(), null, Timeout.Infinite, Timeout.Infinite);
    }

    private TrackingState _state = TrackingState.Active;

    /// <summary>Raised on the UI thread roughly every two seconds (and on state changes).</summary>
    internal event EventHandler<TrackingSnapshot>? Updated;

    /// <summary>Raised when the foreground application changes (limits evaluation hook).</summary>
    internal event Action<string?>? ActiveAppChanged;

    /// <summary>Raised when the session is unlocked or the user returns after a long idle gap.</summary>
    internal event Action? Returned;

    internal TrackingSnapshot Snapshot { get; private set; } = new() { State = TrackingState.Active };

    internal TrackingState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    internal string? ActiveAppName
    {
        get
        {
            lock (_gate)
            {
                return _activeName;
            }
        }
    }

    internal double TodaySecondsLive
    {
        get
        {
            lock (_gate)
            {
                return _todaySeconds + _pending.Values.Sum();
            }
        }
    }

    /// <summary>
    /// Re-reads today's total and drops buffered samples. Used after the demo seeder rewrites the
    /// database, so the shell's live counter matches the pages instead of showing the pre-seed total.
    /// </summary>
    internal void ReloadToday()
    {
        lock (_gate)
        {
            _todayKey = DateOnly.FromDateTime(DateTime.Now);
            _todaySeconds = _repository.SecondsPerDay(_todayKey, _todayKey).Sum();
            _pending.Clear();
        }
    }

    internal string? ActiveAppKey
    {
        get
        {
            lock (_gate)
            {
                return _activeAppKey;
            }
        }
    }

    internal void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        _lastTickUtc = DateTime.UtcNow;
        _lastFlushUtc = DateTime.UtcNow;

        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _timer.Change(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        Publish(true);
    }

    internal void SetTrackingEnabled(bool enabled)
    {
        lock (_gate)
        {
            _state = enabled ? TrackingState.Active : TrackingState.Paused;
            if (!enabled)
            {
                FlushLocked(DateTime.Now);
            }
        }

        Publish(true);
    }

    /// <summary>Forces pending slices to disk (exit, pause, session lock).</summary>
    internal void Flush()
    {
        lock (_gate)
        {
            FlushLocked(DateTime.Now);
        }
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        switch (e.Reason)
        {
            case SessionSwitchReason.SessionLock:
                lock (_gate)
                {
                    _wasLocked = true;
                    _state = TrackingState.Locked;
                    FlushLocked(DateTime.Now);
                    _repository.RecordEvent(UsageEventKind.Lock, DateTime.Now);
                }

                Publish(true);
                break;

            case SessionSwitchReason.SessionUnlock:
                lock (_gate)
                {
                    bool wasLocked = _wasLocked;
                    _wasLocked = false;
                    _state = _settings.Current.TrackingEnabled ? TrackingState.Active : TrackingState.Paused;
                    _lastTickUtc = DateTime.UtcNow;
                    if (wasLocked)
                    {
                        _repository.RecordEvent(UsageEventKind.Unlock, DateTime.Now);
                    }
                }

                Returned?.Invoke();
                Publish(true);
                break;
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            lock (_gate)
            {
                FlushLocked(DateTime.Now);
                _repository.RecordEvent(UsageEventKind.Sleep, DateTime.Now);
            }
        }
        else if (e.Mode == PowerModes.Resume)
        {
            lock (_gate)
            {
                _repository.RecordEvent(UsageEventKind.Resume, DateTime.Now);
                _lastTickUtc = DateTime.UtcNow;
            }
        }
    }

    private void Pump()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            PumpCore();
        }
        catch (Exception ex)
        {
            CrashLog.Write("tracker", ex);
        }
    }

    private void PumpCore()
    {
        DateTime now = DateTime.Now;
        string? appKey;
        string name;
        string? exe;

        lock (_gate)
        {
            double delta = Math.Clamp((now - _lastTickUtc).TotalSeconds, 0, 3);
            _lastTickUtc = now;

            SettingsModel settings = _settings.Current;
            if (!settings.TrackingEnabled)
            {
                _state = TrackingState.Paused;
                FlushLocked(now);
                PublishIfDue(now);
                return;
            }

            if (_wasLocked)
            {
                _state = TrackingState.Locked;
                PublishIfDue(now);
                return;
            }

            ForegroundInfo info = ForegroundReader.Read();
            double idleSeconds = IdleTime.GetSeconds();
            bool idle = idleSeconds >= Math.Max(15, settings.IdleThresholdSeconds);

            if (info.IsEmpty)
            {
                _state = TrackingState.Idle;
                _idleSinceUtc = _idleSinceUtc == DateTime.MinValue ? now : _idleSinceUtc;
                FlushIfDue(now);
                PublishIfDue(now);
                return;
            }

            if (idle)
            {
                // A long idle gap that turns into input again is a "return" (phone-like pickup).
                if (_idleSinceUtc == DateTime.MinValue)
                {
                    _idleSinceUtc = now.AddSeconds(-idleSeconds);
                }

                if ((now - _idleSinceUtc).TotalMinutes >= 5 && _state == TrackingState.Active)
                {
                    _repository.RecordEvent(UsageEventKind.Unlock, now);
                }

                _state = TrackingState.Idle;
                FlushIfDue(now);
                PublishIfDue(now);
                return;
            }

            if (_idleSinceUtc != DateTime.MinValue)
            {
                _idleSinceUtc = DateTime.MinValue;
            }

            _state = TrackingState.Active;

            // The app that is recording right now; null = do not record (own window, excluded, shell).
            (appKey, name, exe) = ResolveForeground(info, settings);
            if (appKey is not null)
            {
                DateOnly day = DateOnly.FromDateTime(now);
                if (day != _todayKey)
                {
                    _todayKey = day;
                    _todaySeconds = 0;
                }

                int minute = now.Hour * 60 + now.Minute;
                var bucket = (day, minute, appKey);
                _pending[bucket] = _pending.GetValueOrDefault(bucket) + delta;
                _todaySeconds += delta;
            }

            if (!string.Equals(_activeAppKey, appKey, StringComparison.Ordinal))
            {
                _activeAppKey = appKey;
                _activeName = name;
                _activeExe = exe;
                ActiveAppChanged?.Invoke(appKey);
            }

            FlushIfDue(now);
            PublishIfDue(now);
        }
    }

    private (string? AppKey, string Name, string? Exe) ResolveForeground(ForegroundInfo info, SettingsModel settings)
    {
        if (info.IsDesktop)
        {
            return (SpecialApps.Desktop, "Masaüstü", null);
        }

        if (info.IsShellSurface)
        {
            return (SpecialApps.Shell, "Windows", null);
        }

        if (string.Equals(info.ProcessName, OwnProcessName, StringComparison.OrdinalIgnoreCase))
        {
            return (null, "WharfBeing", null);
        }

        if (info.IsWharfBarShell)
        {
            // The WharfBar shell's own bars/dock/island/settings: chrome, not application time.
            return (null, "WharfBar", null);
        }

        string appKey;
        string displayName;

        if (string.Equals(info.ProcessName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
        {
            string title = string.IsNullOrWhiteSpace(info.WindowTitle) ? "Windows uygulaması" : info.WindowTitle.Trim();
            appKey = "uwp:" + title.ToLowerInvariant();
            displayName = title;
        }
        else if (!string.IsNullOrEmpty(info.ExePath))
        {
            appKey = "exe:" + info.ExePath.ToLowerInvariant();
            displayName = _appCache.TryGetValue(appKey, out AppRecord? cached)
                ? cached.DisplayName
                : BuildDisplayName(info.ExePath, info.ProcessName);
        }
        else
        {
            appKey = "name:" + info.ProcessName.ToLowerInvariant();
            displayName = UsageAggregator.CleanDisplayName(info.ProcessName) ?? info.ProcessName;
        }

        if (settings.ExcludedApps.Contains(appKey))
        {
            return (null, displayName, info.ExePath);
        }

        if (!_appCache.TryGetValue(appKey, out AppRecord? record))
        {
            record = new AppRecord
            {
                AppKey = appKey,
                DisplayName = displayName,
                ExePath = info.ExePath,
                AutoCategory = CategoryCatalog.AutoDetect(info.ExePath, info.ProcessName),
                FirstSeenUtc = DateTime.UtcNow,
                LastSeenUtc = DateTime.UtcNow,
            };
            _appCache[appKey] = record;
            _repository.UpsertApp(record);
        }
        else if ((DateTime.UtcNow - record.LastSeenUtc).TotalMinutes >= 10)
        {
            record.LastSeenUtc = DateTime.UtcNow;
            _repository.UpsertApp(record);
        }

        return (appKey, displayName, info.ExePath);
    }

    private static string BuildDisplayName(string exePath, string processName)
    {
        try
        {
            if (string.Equals(processName, "explorer", StringComparison.OrdinalIgnoreCase))
            {
                return "Dosya Gezgini";
            }

            FileVersionInfo info = FileVersionInfo.GetVersionInfo(exePath);
            string? description = info.FileDescription;
            if (!string.IsNullOrWhiteSpace(description) && description.Length <= 64 && !description.Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
            {
                return description.Trim();
            }

            if (!string.IsNullOrWhiteSpace(description) && description.Length <= 64)
            {
                return description.Trim();
            }
        }
        catch
        {
            // Fall back to the process name.
        }

        return UsageAggregator.CleanDisplayName(processName) ?? processName;
    }

    private void FlushIfDue(DateTime now)
    {
        if ((now - _lastFlushUtc).TotalSeconds >= 5 || _pending.Count >= 120)
        {
            FlushLocked(now);
        }
    }

    private void FlushLocked(DateTime now)
    {
        if (_pending.Count == 0)
        {
            _lastFlushUtc = now;
            return;
        }

        var slices = new List<UsageSlice>(_pending.Count);
        foreach (((DateOnly day, int minute, string appKey), double seconds) in _pending)
        {
            if (seconds > 0.2)
            {
                slices.Add(new UsageSlice(day, minute, appKey, seconds));
            }
        }

        _pending.Clear();
        _lastFlushUtc = now;
        if (slices.Count > 0)
        {
            _repository.AddSlices(slices);
        }
    }

    private void PublishIfDue(DateTime now)
    {
        if ((now - _lastPublishUtc).TotalMilliseconds >= 1500)
        {
            Publish(false);
        }
    }

    private void Publish(bool force)
    {
        TrackingSnapshot snapshot;
        lock (_gate)
        {
            _lastPublishUtc = DateTime.Now;
            snapshot = new TrackingSnapshot
            {
                State = _state,
                ActiveAppName = _activeAppKey is null ? null : _activeName,
                ActiveAppKey = _activeAppKey,
                ActiveExePath = _activeExe,
                TodaySeconds = _todaySeconds + _pending.Values.Sum(),
                TrackingEnabled = _settings.Current.TrackingEnabled,
            };
            Snapshot = snapshot;
        }

        if (!force && _dispatcher.HasShutdownStarted)
        {
            return;
        }

        _ = _dispatcher.BeginInvoke(() => Updated?.Invoke(this, snapshot), System.Windows.Threading.DispatcherPriority.Background);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _timer.Dispose();

        try
        {
            Flush();
        }
        catch (Exception ex)
        {
            CrashLog.Write("tracker-flush", ex);
        }
    }
}
