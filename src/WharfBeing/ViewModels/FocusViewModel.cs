using System.Collections.ObjectModel;
using System.Windows.Input;
using WharfBeing.Models;
using WharfBeing.Services;
using Wpf.Ui.Controls;

namespace WharfBeing.ViewModels;

/// <summary>
/// Focus page ("Odaklanma") logic: the pomodoro-style session timer, today's focus totals, the last
/// seven days chart, the recent session list and the break / bedtime reminder preferences.
///
/// Settings are written through <see cref="SettingsService.Update"/> as soon as the user changes
/// them; <see cref="Refresh"/> only reads, so a refresh can never bounce back into a save.
/// </summary>
public sealed class FocusViewModel : ObservableObject
{
    private const string DefaultSessionLabel = "Odak seansı";
    private const int DefaultDurationMinutes = 25;

    private bool _suppressSave;

    // ---------------------------------------------------------------- live session
    private int _selectedMinutes = DefaultDurationMinutes;
    private bool _isRunning;
    private bool _isPaused;
    private string _remainingText = "25:00";
    private string _remainingCaption = "hazır";
    private double _progressPercent;
    private string _sessionLabel = DefaultSessionLabel;
    private string _pauseButtonText = "Duraklat";

    // ---------------------------------------------------------------- today / chart / list
    private string _todayFocusText = "0 dk";
    private string _sessionCountText = "0 seans";
    private string _weekFocusText = "0 dk";
    private bool _hasFocusHistory;
    private bool _hasSessions;
    private IReadOnlyList<double> _chartValues = new double[7];
    private IReadOnlyList<string> _chartLabels = [];

    // ---------------------------------------------------------------- reminders
    private bool _breakReminderEnabled;
    private int _breakIntervalMinutes = 45;
    private bool _bedtimeEnabled;
    private int _bedtimeStartMinutes = 23 * 60;
    private int _bedtimeEndMinutes = 7 * 60;
    private string _bedtimeStatusText = "Uyku modu kapalı";
    private string _bedtimeWindowText = "23:00 – 07:00";
    private bool _isInsideBedtimeWindow;
    private bool _isTrackingPaused;
    private string _trackingNote = "Hatırlatıcılar yalnızca WharfBeing arka planda çalışırken gönderilir.";

    public FocusViewModel()
    {
        StartCommand = new RelayCommand(StartSession, () => !IsRunning);
        TogglePauseCommand = new RelayCommand(TogglePause, () => IsRunning);
        StopCommand = new RelayCommand(StopSession, () => IsRunning);

        foreach (int minutes in new[] { 20, 30, 45, 60, 90 })
        {
            BreakOptions.Add(new FocusMinutesOption(minutes, $"{minutes} dk"));
        }

        for (int minute = 0; minute < 24 * 60; minute += 30)
        {
            TimeOptions.Add(new FocusMinutesOption(minute, $"{minute / 60:00}:{minute % 60:00}"));
        }

        Tips.Add(new FocusTip(
            "Timer24",
            "Tek seferde tek iş",
            "Seans boyunca bildirimleri kapat; bitince kısa bir mola ver."));
        Tips.Add(new FocusTip(
            "EyeOff24",
            "Gözlerini dinlendir",
            "20 dakikada bir 20 saniye boyunca ekrandan uzağa bak."));
        Tips.Add(new FocusTip(
            "Target24",
            "Küçük hedefle başla",
            "25 dakikalık bir seans, uzun bir oturumdan daha sürdürülebilir."));

        UpdateLiveState();
    }

    // ---------------------------------------------------------------- commands

    public ICommand StartCommand { get; }

    public ICommand TogglePauseCommand { get; }

    public ICommand StopCommand { get; }

    // ---------------------------------------------------------------- session state

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                OnPropertyChanged(nameof(CanStart));
            }
        }
    }

    public bool IsPaused
    {
        get => _isPaused;
        private set => SetProperty(ref _isPaused, value);
    }

    /// <summary>False while a session runs; the duration picker is disabled then.</summary>
    public bool CanStart => !_isRunning;

    public string RemainingText
    {
        get => _remainingText;
        private set => SetProperty(ref _remainingText, value);
    }

    public string RemainingCaption
    {
        get => _remainingCaption;
        private set => SetProperty(ref _remainingCaption, value);
    }

    public double ProgressPercent
    {
        get => _progressPercent;
        private set => SetProperty(ref _progressPercent, value);
    }

    public string SessionLabel
    {
        get => _sessionLabel;
        private set => SetProperty(ref _sessionLabel, value);
    }

    public string PauseButtonText
    {
        get => _pauseButtonText;
        private set => SetProperty(ref _pauseButtonText, value);
    }

    // ---------------------------------------------------------------- duration picker

    public bool IsDuration25
    {
        get => _selectedMinutes == 25;
        set
        {
            if (value)
            {
                SelectDuration(25);
            }
        }
    }

    public bool IsDuration45
    {
        get => _selectedMinutes == 45;
        set
        {
            if (value)
            {
                SelectDuration(45);
            }
        }
    }

    public bool IsDuration60
    {
        get => _selectedMinutes == 60;
        set
        {
            if (value)
            {
                SelectDuration(60);
            }
        }
    }

    // ---------------------------------------------------------------- today / chart / list

    public string TodayFocusText
    {
        get => _todayFocusText;
        private set => SetProperty(ref _todayFocusText, value);
    }

    public string SessionCountText
    {
        get => _sessionCountText;
        private set => SetProperty(ref _sessionCountText, value);
    }

    public string WeekFocusText
    {
        get => _weekFocusText;
        private set => SetProperty(ref _weekFocusText, value);
    }

    /// <summary>Last seven days of focus minutes, oldest first — the chart's values.</summary>
    public IReadOnlyList<double> FocusChartValues
    {
        get => _chartValues;
        private set => SetProperty(ref _chartValues, value);
    }

    public IReadOnlyList<string> FocusChartLabels
    {
        get => _chartLabels;
        private set => SetProperty(ref _chartLabels, value);
    }

    public bool HasFocusHistory
    {
        get => _hasFocusHistory;
        private set => SetProperty(ref _hasFocusHistory, value);
    }

    public bool HasSessions
    {
        get => _hasSessions;
        private set => SetProperty(ref _hasSessions, value);
    }

    public ObservableCollection<FocusSessionRow> RecentSessions { get; } = [];

    public ObservableCollection<FocusTip> Tips { get; } = [];

    public ObservableCollection<FocusMinutesOption> BreakOptions { get; } = [];

    public ObservableCollection<FocusMinutesOption> TimeOptions { get; } = [];

    // ---------------------------------------------------------------- break reminder

    public bool BreakReminderEnabled
    {
        get => _breakReminderEnabled;
        set
        {
            if (!SetProperty(ref _breakReminderEnabled, value))
            {
                return;
            }

            if (_suppressSave)
            {
                return;
            }

            UpdateSettings(settings => settings.BreakReminderEnabled = value);
        }
    }

    public int BreakIntervalMinutes
    {
        get => _breakIntervalMinutes;
        set
        {
            if (!SetProperty(ref _breakIntervalMinutes, value))
            {
                return;
            }

            if (_suppressSave)
            {
                return;
            }

            UpdateSettings(settings => settings.BreakIntervalMinutes = Math.Clamp(value, 10, 240));
        }
    }

    public bool IsTrackingPaused
    {
        get => _isTrackingPaused;
        private set => SetProperty(ref _isTrackingPaused, value);
    }

    public string TrackingNote
    {
        get => _trackingNote;
        private set => SetProperty(ref _trackingNote, value);
    }

    // ---------------------------------------------------------------- bedtime

    public bool BedtimeEnabled
    {
        get => _bedtimeEnabled;
        set
        {
            if (!SetProperty(ref _bedtimeEnabled, value))
            {
                return;
            }

            UpdateBedtimeStatus();
            if (_suppressSave)
            {
                return;
            }

            UpdateSettings(settings => settings.BedtimeEnabled = value);
        }
    }

    public int BedtimeStartMinutes
    {
        get => _bedtimeStartMinutes;
        set
        {
            if (!SetProperty(ref _bedtimeStartMinutes, value))
            {
                return;
            }

            UpdateBedtimeStatus();
            if (_suppressSave)
            {
                return;
            }

            UpdateSettings(settings => settings.BedtimeStartMinutes = value);
        }
    }

    public int BedtimeEndMinutes
    {
        get => _bedtimeEndMinutes;
        set
        {
            if (!SetProperty(ref _bedtimeEndMinutes, value))
            {
                return;
            }

            UpdateBedtimeStatus();
            if (_suppressSave)
            {
                return;
            }

            UpdateSettings(settings => settings.BedtimeEndMinutes = value);
        }
    }

    public string BedtimeStatusText
    {
        get => _bedtimeStatusText;
        private set => SetProperty(ref _bedtimeStatusText, value);
    }

    public string BedtimeWindowText
    {
        get => _bedtimeWindowText;
        private set => SetProperty(ref _bedtimeWindowText, value);
    }

    public bool IsInsideBedtimeWindow
    {
        get => _isInsideBedtimeWindow;
        private set => SetProperty(ref _isInsideBedtimeWindow, value);
    }

    // ---------------------------------------------------------------- refresh

    /// <summary>Re-reads session state, today's totals and the reminder settings.</summary>
    internal void Refresh()
    {
        try
        {
            _suppressSave = true;
            try
            {
                LoadSettings();
                LoadTotals();
                LoadRecentSessions();
                UpdateLiveState();
            }
            finally
            {
                _suppressSave = false;
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write("focus-refresh", ex);
        }
    }

    /// <summary>Cheap per-second update used by the page timer; never touches the database.</summary>
    internal void Tick()
    {
        try
        {
            UpdateLiveState();
        }
        catch (Exception ex)
        {
            CrashLog.Write("focus-tick", ex);
        }
    }

    private void LoadSettings()
    {
        SettingsModel settings = AppServices.Settings.Current;

        BreakReminderEnabled = settings.BreakReminderEnabled;
        BreakIntervalMinutes = settings.BreakIntervalMinutes;
        BedtimeEnabled = settings.BedtimeEnabled;
        BedtimeWindowText = $"{FormatMinuteOfDay(settings.BedtimeStartMinutes)} – {FormatMinuteOfDay(settings.BedtimeEndMinutes)}";
        BedtimeStartMinutes = settings.BedtimeStartMinutes;
        BedtimeEndMinutes = settings.BedtimeEndMinutes;
        UpdateBedtimeStatus();

        IsTrackingPaused = !settings.TrackingEnabled;
        TrackingNote = settings.TrackingEnabled
            ? "Hatırlatıcılar yalnızca WharfBeing arka planda çalışırken gönderilir."
            : "Takip şu an duraklatıldı; hatırlatıcılar gönderilmez. Sürdürmek için üst çubuktaki duraklat simgesini kullan.";
    }

    private void LoadTotals()
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        SettingsModel settings = AppServices.Settings.Current;

        double todayMinutes = AppServices.Repository.FocusMinutes(today, today);
        TodayFocusText = TextFormat.Duration(todayMinutes * 60d);
        SessionCountText = $"{AppServices.Focus.TodayFocusSessionCount} seans";

        DateOnly weekStart = UsageAggregator.StartOfWeek(today, settings.FirstDayOfWeek);
        double weekMinutes = AppServices.Repository.FocusMinutes(weekStart, today);
        WeekFocusText = TextFormat.Duration(weekMinutes * 60d);

        var values = new double[7];
        var labels = new string[7];
        for (int i = 0; i < 7; i++)
        {
            DateOnly day = today.AddDays(i - 6);
            values[i] = AppServices.Repository.FocusMinutes(day, day);
            labels[i] = TextFormat.DayShort(day);
        }

        FocusChartValues = values;
        FocusChartLabels = labels;
        HasFocusHistory = values.Any(value => value > 0.5);
    }

    private void LoadRecentSessions()
    {
        RecentSessions.Clear();
        foreach (FocusSession session in AppServices.Repository.RecentFocusSessions(6))
        {
            DateTime localStart = session.StartUtc.ToLocalTime();
            string label = string.IsNullOrWhiteSpace(session.Label) ? DefaultSessionLabel : session.Label!;
            string when = localStart.Date == DateTime.Today
                ? TextFormat.Ago(session.StartUtc)
                : TextFormat.RelativeDay(DateOnly.FromDateTime(localStart));
            string status = session.Completed ? "tamamlandı" : "yarıda kaldı";
            string duration = session.ActualMinutes > 0.5
                ? TextFormat.Duration(session.ActualMinutes * 60d)
                : "—";

            RecentSessions.Add(new FocusSessionRow
            {
                Completed = session.Completed,
                Label = label,
                WhenText = $"{when} · {status}",
                PlannedText = $"{session.PlannedMinutes} dk plan",
                DurationText = duration,
            });
        }

        HasSessions = RecentSessions.Count > 0;
    }

    /// <summary>Copies the live service state into bindable properties (cheap, timer-safe).</summary>
    private void UpdateLiveState()
    {
        FocusService focus = AppServices.Focus;
        bool running = focus.IsRunning;
        bool paused = running && focus.IsPaused;

        IsRunning = running;
        IsPaused = paused;
        PauseButtonText = paused ? "Sürdür" : "Duraklat";
        SessionLabel = focus.Label;

        if (!running)
        {
            RemainingText = $"{_selectedMinutes:00}:00";
            RemainingCaption = "hazır";
            ProgressPercent = 0;
            return;
        }

        RemainingCaption = paused ? "duraklatıldı" : "kalan";
        ProgressPercent = focus.ProgressPercent;

        // FocusService.RemainingText() formats as mm:ss; a 60-minute session would read "00:00" for
        // its first second because TimeSpan.Minutes wraps, so hours are rendered here instead.
        TimeSpan remaining = focus.Remaining;
        if (remaining < TimeSpan.Zero)
        {
            remaining = TimeSpan.Zero;
        }

        RemainingText = remaining.TotalHours >= 1
            ? $"{(int)remaining.TotalHours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}"
            : focus.RemainingText();
    }

    private void UpdateBedtimeStatus()
    {
        int nowMinutes = DateTime.Now.Hour * 60 + DateTime.Now.Minute;
        bool inside = _bedtimeEnabled
                      && FocusService.IsInsideWindow(nowMinutes, _bedtimeStartMinutes, _bedtimeEndMinutes);

        IsInsideBedtimeWindow = inside;
        BedtimeStatusText = !_bedtimeEnabled
            ? "Uyku modu kapalı"
            : inside
                ? "Şu an uyku penceresi içindesin"
                : "Uyku penceresi dışında";
        BedtimeWindowText = $"Pencere {FormatMinuteOfDay(_bedtimeStartMinutes)} – {FormatMinuteOfDay(_bedtimeEndMinutes)}";
    }

    // ---------------------------------------------------------------- commands

    private void StartSession()
    {
        try
        {
            AppServices.Focus.Start(_selectedMinutes, DefaultSessionLabel);
            UpdateLiveState();
        }
        catch (Exception ex)
        {
            CrashLog.Write("focus-start", ex);
        }
    }

    private void TogglePause()
    {
        try
        {
            AppServices.Focus.TogglePause();
            UpdateLiveState();
        }
        catch (Exception ex)
        {
            CrashLog.Write("focus-pause", ex);
        }
    }

    private void StopSession()
    {
        try
        {
            // "Bitir" is a one-click stop: the elapsed time is kept, no confirmation dialog.
            AppServices.Focus.Stop(completed: false);
            UpdateLiveState();
            Refresh();
        }
        catch (Exception ex)
        {
            CrashLog.Write("focus-stop", ex);
        }
    }

    private void SelectDuration(int minutes)
    {
        if (_selectedMinutes == minutes)
        {
            return;
        }

        _selectedMinutes = minutes;
        OnPropertyChanged(nameof(IsDuration25), nameof(IsDuration45), nameof(IsDuration60));
        UpdateLiveState();
    }

    private void UpdateSettings(Action<SettingsModel> mutate)
    {
        try
        {
            AppServices.Settings.Update(mutate);
        }
        catch (Exception ex)
        {
            CrashLog.Write("focus-settings", ex);
        }
    }

    private static string FormatMinuteOfDay(int minutes)
    {
        int clamped = Math.Clamp(minutes, 0, 24 * 60 - 1);
        return $"{clamped / 60:00}:{clamped % 60:00}";
    }
}

/// <summary>One recent focus session row on the focus page.</summary>
public sealed class FocusSessionRow
{
    public required bool Completed { get; init; }

    public SymbolRegular Symbol => Completed ? SymbolRegular.CheckmarkCircle24 : SymbolRegular.DismissCircle24;

    public required string Label { get; init; }

    public required string WhenText { get; init; }

    public required string PlannedText { get; init; }

    public required string DurationText { get; init; }
}

/// <summary>A short actionable tip in the focus page's tips card.</summary>
public sealed class FocusTip
{
    public FocusTip(string symbol, string title, string body)
    {
        Symbol = symbol;
        Title = title;
        Body = body;
    }

    public string Symbol { get; }

    public string Title { get; }

    public string Body { get; }
}

/// <summary>Minute-of-day / interval option for the focus page's combo boxes.</summary>
public sealed class FocusMinutesOption
{
    public FocusMinutesOption(int minutes, string display)
    {
        Minutes = minutes;
        Display = display;
    }

    public int Minutes { get; }

    public string Display { get; }
}
