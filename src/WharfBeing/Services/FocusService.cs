using System.Windows.Threading;
using WharfBeing.Models;

namespace WharfBeing.Services;

/// <summary>
/// Focus sessions (a pomodoro-style timer with tracking), break reminders and the bedtime wind-down
/// reminder. One timer, all three features, so nothing extra runs while idle.
/// </summary>
internal sealed class FocusService : IDisposable
{
    private readonly UsageRepository _repository;
    private readonly SettingsService _settings;
    private readonly AlertService _alerts;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer;

    private DateTime _startedAt;
    private DateTime? _pausedAt;
    private TimeSpan _pausedAccumulated;
    private DateTime _lastBreakAt = DateTime.Now;
    private DateTime _lastBedtimeNotified = DateTime.MinValue;

    internal FocusService(
        UsageRepository repository,
        SettingsService settings,
        AlertService alerts,
        Dispatcher dispatcher)
    {
        _repository = repository;
        _settings = settings;
        _alerts = alerts;
        _dispatcher = dispatcher;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, OnTick, dispatcher);
        // Always running: the countdown only needs a tick while a session runs, but break and
        // bedtime reminders must also fire when no session is active.
        _timer.Start();
    }

    internal event Action? StateChanged;

    /// <summary>Supplies "user is actually at the machine" for break reminders (null = always allow).</summary>
    internal Func<bool>? IsUserActive { get; set; }

    internal bool IsRunning { get; private set; }

    internal bool IsPaused => _pausedAt is not null;

    internal int PlannedMinutes { get; private set; }

    internal string Label { get; private set; } = "Odak seansı";

    internal TimeSpan Elapsed
    {
        get
        {
            if (!IsRunning)
            {
                return TimeSpan.Zero;
            }

            DateTime reference = _pausedAt ?? DateTime.Now;
            return reference - _startedAt - _pausedAccumulated;
        }
    }

    internal TimeSpan Remaining => TimeSpan.FromMinutes(PlannedMinutes > 0 ? PlannedMinutes : 25) - Elapsed;

    internal double ProgressPercent => PlannedMinutes <= 0
        ? 0
        : Math.Clamp(Elapsed.TotalMinutes / PlannedMinutes * 100d, 0, 100);

    internal long TodayFocusSessionCount => _repository.RecentFocusSessions(32)
        .Count(session => session.StartUtc.ToLocalTime().Date == DateTime.Today);

    internal void Start(int minutes, string? label)
    {
        minutes = Math.Clamp(minutes, 5, 180);
        PlannedMinutes = minutes;
        Label = string.IsNullOrWhiteSpace(label) ? "Odak seansı" : label.Trim();
        _startedAt = DateTime.Now;
        _pausedAt = null;
        _pausedAccumulated = TimeSpan.Zero;
        IsRunning = true;
        _lastBreakAt = DateTime.Now;

        _repository.RecordEvent(UsageEventKind.FocusStart, DateTime.Now);
        NotifyState();
    }

    internal void TogglePause()
    {
        if (!IsRunning)
        {
            return;
        }

        if (_pausedAt is { } paused)
        {
            _pausedAccumulated += DateTime.Now - paused;
            _pausedAt = null;

        }
        else
        {
            _pausedAt = DateTime.Now;
        }

        NotifyState();
    }

    /// <summary>Stops a session; completed sessions keep their planned time, early stops keep elapsed.</summary>
    internal void Stop(bool completed)
    {
        if (!IsRunning)
        {
            return;
        }

        TimeSpan elapsed = Elapsed;
        IsRunning = false;

        _pausedAt = null;

        var session = new FocusSession
        {
            StartUtc = _startedAt.ToUniversalTime(),
            EndUtc = DateTime.UtcNow,
            PlannedMinutes = PlannedMinutes,
            Completed = completed,
            Label = Label,
        };
        _repository.AddFocusSession(session);
        _repository.RecordEvent(UsageEventKind.FocusEnd, DateTime.Now);

        if (completed)
        {
            _alerts.Notify(
                "Odak seansı tamamlandı",
                $"{PlannedMinutes} dakikalık {Label.ToLower(TextFormat.Tr)} bitti. Kısa bir mola hak ettin.",
                NotificationKind.Success);
        }

        _lastBreakAt = DateTime.Now;
        NotifyState();
    }

    private void NotifyState()
    {
        if (_dispatcher.CheckAccess())
        {
            StateChanged?.Invoke();
        }
        else
        {
            _ = _dispatcher.BeginInvoke(() => StateChanged?.Invoke());
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        CheckBreakReminder();
        CheckBedtime();

        if (!IsRunning)
        {
            return;
        }

        if (Remaining <= TimeSpan.Zero)
        {
            Stop(completed: true);
            return;
        }

        NotifyState();
    }

    internal string RemainingText()
    {
        TimeSpan remaining = Remaining;
        if (remaining < TimeSpan.Zero)
        {
            remaining = TimeSpan.Zero;
        }

        return remaining.TotalHours >= 1
            ? $"{(int)remaining.TotalHours}:{remaining.Minutes:00}:{remaining.Seconds:00}"
            : $"{remaining.Minutes:00}:{remaining.Seconds:00}";
    }

    private void CheckBreakReminder()
    {
        SettingsModel settings = _settings.Current;
        if (!settings.BreakReminderEnabled || IsRunning)
        {
            return;
        }

        if (IsUserActive is not null && !IsUserActive())
        {
            return;
        }

        if ((DateTime.Now - _lastBreakAt).TotalMinutes < Math.Max(10, settings.BreakIntervalMinutes))
        {
            return;
        }

        int waited = (int)(DateTime.Now - _lastBreakAt).TotalMinutes;
        _lastBreakAt = DateTime.Now;
        _alerts.Notify(
            "Mola zamanı",
            $"{waited} dakikadır oturuyorsun. 20 saniye uzağa bak, gözlerini dinlendir.",
            NotificationKind.Info);
    }

    private void CheckBedtime()
    {
        SettingsModel settings = _settings.Current;
        if (!settings.BedtimeEnabled)
        {
            return;
        }

        DateTime now = DateTime.Now;
        int nowMinutes = now.Hour * 60 + now.Minute;
        bool inside = IsInsideWindow(nowMinutes, settings.BedtimeStartMinutes, settings.BedtimeEndMinutes);
        if (!inside)
        {
            return;
        }

        if (_lastBedtimeNotified.Date == now.Date)
        {
            return;
        }

        _lastBedtimeNotified = now;
        _alerts.Notify(
            "Uyku vakti",
            $"Uyku penceresi başladı ({MinutesText(settings.BedtimeStartMinutes)} – {MinutesText(settings.BedtimeEndMinutes)}). Bugün yeterince ekran kullandın, dinlenme zamanı.",
            NotificationKind.Info);
    }

    internal static bool IsInsideWindow(int minuteOfDay, int startMinutes, int endMinutes)
    {
        if (startMinutes == endMinutes)
        {
            return false;
        }

        return startMinutes < endMinutes
            ? minuteOfDay >= startMinutes && minuteOfDay < endMinutes
            : minuteOfDay >= startMinutes || minuteOfDay < endMinutes;
    }

    private static string MinutesText(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";

    public void Dispose()
    {
        _timer.Stop();
        if (IsRunning)
        {
            Stop(completed: false);
        }
    }
}
