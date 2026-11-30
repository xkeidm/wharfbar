using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using WharfBeing.Models;
using WharfBeing.Services;

namespace WharfBeing.ViewModels;

/// <summary>
/// Limits page ("Sınırlar") logic: the daily screen-time goal, today's limit statuses with snooze,
/// the "add a limit" form and the configured rule list with inline delete confirmation.
///
/// Every toggle / slider / picker writes straight through <see cref="SettingsService.Update"/> and
/// the UI re-reads the saved settings afterwards. <see cref="Refresh"/> never saves, so there is no
/// feedback loop between a property change and the refresh it triggers.
/// </summary>
public sealed class LimitsViewModel : ObservableObject
{
    private static readonly TimeSpan DeleteConfirmWindow = TimeSpan.FromSeconds(3);

    private readonly DispatcherTimer _disarmTimer;

    private bool _suppress;

    // ---------------------------------------------------------------- goal
    private bool _goalEnabled;
    private int _goalMinutes = 480;
    private double _goalPercent;
    private string _goalPercentText = "%0";
    private string _goalUsageText = string.Empty;
    private string _goalStatusText = string.Empty;
    private string _goalHintText = "Toplam ekran süresi hedefi; aştığında Bugünkü durum kartında uyarı görürsün.";

    // ---------------------------------------------------------------- today
    private string _todayTotalText = "Toplam 0 dk";
    private string _goalChipText = "Hedef belirlenmedi";
    private string _limitSummaryText = "Etkin sınır yok";
    private bool _hasStatusRows;

    // ---------------------------------------------------------------- add form
    private LimitScope _draftScope = LimitScope.App;
    private string? _selectedAppKey;
    private AppCategory _selectedCategory = AppCategory.Social;
    private int _newLimitMinutes = 60;
    private int _warnPercent = 80;
    private LimitAction _newLimitAction = LimitAction.NotifyAndShield;
    private string _validationText = string.Empty;
    private bool _hasAppOptions;

    // ---------------------------------------------------------------- rule list
    private bool _hasRules;
    private string? _armedRuleId;
    private DateTime _armedAt;

    public LimitsViewModel()
    {
        Dispatcher dispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _disarmTimer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, OnDisarmTick, dispatcher);
        _disarmTimer.Stop();

        foreach (AppCategory category in CategoryInfo.All)
        {
            CategoryOptions.Add(new LimitCategoryOption(category, CategoryInfo.Name(category)));
        }

        foreach (int percent in new[] { 50, 75, 80, 90 })
        {
            WarnOptions.Add(new LimitWarnOption(percent, $"%{percent}"));
        }

        ActionOptions.Add(new LimitActionOption(LimitAction.Notify, "Bildir"));
        ActionOptions.Add(new LimitActionOption(LimitAction.Shield, "Nazik engel"));
        ActionOptions.Add(new LimitActionOption(LimitAction.NotifyAndShield, "Bildirim + engel"));

        AddLimitCommand = new RelayCommand(AddLimit);
        SnoozeCommand = new RelayCommand(parameter => Snooze(parameter as string));
        ArmDeleteCommand = new RelayCommand(parameter => ArmDelete(parameter as LimitRuleRow));
        DeleteRuleCommand = new RelayCommand(parameter => DeleteRule(parameter as LimitRuleRow));
    }

    // ---------------------------------------------------------------- commands

    public ICommand AddLimitCommand { get; }

    public ICommand SnoozeCommand { get; }

    public ICommand ArmDeleteCommand { get; }

    public ICommand DeleteRuleCommand { get; }

    // ---------------------------------------------------------------- goal

    /// <summary>Daily goal switch. Off means <see cref="SettingsModel.DailyGoalMinutes"/> = 0.</summary>
    public bool GoalEnabled
    {
        get => _goalEnabled;
        set
        {
            if (!SetProperty(ref _goalEnabled, value))
            {
                return;
            }

            if (_suppress)
            {
                return;
            }

            int minutes = value ? Math.Clamp(_goalMinutes, 30, 720) : 0;
            UpdateSettings(settings => settings.DailyGoalMinutes = minutes);
        }
    }

    public int GoalMinutes
    {
        get => _goalMinutes;
        set
        {
            if (!SetProperty(ref _goalMinutes, value))
            {
                return;
            }

            OnPropertyChanged(nameof(GoalMinutesText));
            if (_suppress || !_goalEnabled)
            {
                return;
            }

            int minutes = Math.Clamp(value, 30, 720);
            UpdateSettings(settings => settings.DailyGoalMinutes = minutes);
        }
    }

    public string GoalMinutesText => TextFormat.Duration(_goalMinutes * 60d);

    public double GoalPercent
    {
        get => _goalPercent;
        private set => SetProperty(ref _goalPercent, value);
    }

    public string GoalPercentText
    {
        get => _goalPercentText;
        private set => SetProperty(ref _goalPercentText, value);
    }

    public string GoalUsageText
    {
        get => _goalUsageText;
        private set => SetProperty(ref _goalUsageText, value);
    }

    public string GoalStatusText
    {
        get => _goalStatusText;
        private set => SetProperty(ref _goalStatusText, value);
    }

    /// <summary>Short explanation under the goal slider; changes when the goal is switched off.</summary>
    public string GoalHintText
    {
        get => _goalHintText;
        private set => SetProperty(ref _goalHintText, value);
    }

    // ---------------------------------------------------------------- today's status

    public string TodayTotalText
    {
        get => _todayTotalText;
        private set => SetProperty(ref _todayTotalText, value);
    }

    public string GoalChipText
    {
        get => _goalChipText;
        private set => SetProperty(ref _goalChipText, value);
    }

    public string LimitSummaryText
    {
        get => _limitSummaryText;
        private set => SetProperty(ref _limitSummaryText, value);
    }

    public bool HasStatusRows
    {
        get => _hasStatusRows;
        private set => SetProperty(ref _hasStatusRows, value);
    }

    public ObservableCollection<LimitStatusRow> StatusRows { get; } = [];

    // ---------------------------------------------------------------- add form

    public bool IsAppScope
    {
        get => _draftScope == LimitScope.App;
        set
        {
            if (value)
            {
                SetDraftScope(LimitScope.App);
            }
        }
    }

    public bool IsCategoryScope
    {
        get => _draftScope == LimitScope.Category;
        set
        {
            if (value)
            {
                SetDraftScope(LimitScope.Category);
            }
        }
    }

    public bool IsTotalScope
    {
        get => _draftScope == LimitScope.Total;
        set
        {
            if (value)
            {
                SetDraftScope(LimitScope.Total);
            }
        }
    }

    public bool ShowAppPicker => _draftScope == LimitScope.App;

    public bool ShowCategoryPicker => _draftScope == LimitScope.Category;

    public ObservableCollection<LimitAppOption> AppOptions { get; } = [];

    public ObservableCollection<LimitCategoryOption> CategoryOptions { get; } = [];

    public ObservableCollection<LimitWarnOption> WarnOptions { get; } = [];

    public ObservableCollection<LimitActionOption> ActionOptions { get; } = [];

    public bool HasAppOptions
    {
        get => _hasAppOptions;
        private set
        {
            if (SetProperty(ref _hasAppOptions, value))
            {
                OnPropertyChanged(nameof(CanAddLimit));
            }
        }
    }

    public string? SelectedAppKey
    {
        get => _selectedAppKey;
        set
        {
            if (!SetProperty(ref _selectedAppKey, value))
            {
                return;
            }

            OnPropertyChanged(nameof(CanAddLimit));
            if (_validationText.Length > 0)
            {
                ValidationText = string.Empty;
            }
        }
    }

    public AppCategory SelectedCategory
    {
        get => _selectedCategory;
        set => SetProperty(ref _selectedCategory, value);
    }

    public int NewLimitMinutes
    {
        get => _newLimitMinutes;
        set
        {
            if (SetProperty(ref _newLimitMinutes, value))
            {
                OnPropertyChanged(nameof(NewLimitMinutesText));
            }
        }
    }

    public string NewLimitMinutesText => TextFormat.Duration(Math.Clamp(_newLimitMinutes, 15, 240) * 60d);

    public int WarnPercent
    {
        get => _warnPercent;
        set => SetProperty(ref _warnPercent, value);
    }

    public LimitAction NewLimitAction
    {
        get => _newLimitAction;
        set => SetProperty(ref _newLimitAction, value);
    }

    public string ValidationText
    {
        get => _validationText;
        private set => SetProperty(ref _validationText, value);
    }

    public bool CanAddLimit => _draftScope != LimitScope.App || !string.IsNullOrEmpty(_selectedAppKey);

    // ---------------------------------------------------------------- rule list

    public ObservableCollection<LimitRuleRow> Rules { get; } = [];

    public bool HasRules
    {
        get => _hasRules;
        private set => SetProperty(ref _hasRules, value);
    }

    // ---------------------------------------------------------------- refresh

    /// <summary>Re-reads settings and today's usage; never writes anything back.</summary>
    internal void Refresh()
    {
        try
        {
            _suppress = true;
            try
            {
                SettingsModel settings = AppServices.Settings.Current;
                TodaySnapshot today = AppServices.Aggregator.GetToday();
                IReadOnlyList<LimitStatus> statuses = AppServices.Limits.CurrentStatuses();

                LoadGoal(settings, today);
                LoadStatusRows(statuses);
                RefreshAppOptions();
                LoadRules(settings);
            }
            finally
            {
                _suppress = false;
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write("limits-refresh", ex);
        }
    }

    private void LoadGoal(SettingsModel settings, TodaySnapshot today)
    {
        GoalEnabled = settings.DailyGoalMinutes > 0;
        if (settings.DailyGoalMinutes > 0)
        {
            GoalMinutes = settings.DailyGoalMinutes;
        }

        int goalMinutes = settings.DailyGoalMinutes;
        double goalSeconds = goalMinutes * 60d;
        double percent = goalSeconds > 0 ? Math.Clamp(today.TotalSeconds / goalSeconds * 100d, 0, 100) : 0;

        GoalPercent = percent;
        GoalPercentText = $"%{percent:0}";
        TodayTotalText = $"Toplam {TextFormat.Duration(today.TotalSeconds)}";

        if (goalMinutes <= 0)
        {
            GoalChipText = "Hedef belirlenmedi";
            GoalUsageText = $"Bugün {TextFormat.Duration(today.TotalSeconds)} · günlük hedef kapalı";
            GoalStatusText = "Hedefi açtığında günlük ilerleme burada görünür.";
            GoalHintText = "Hedef kapalı. Açtığında günlük toplam süre bu sınıra göre izlenir.";
            return;
        }

        GoalChipText = $"Hedef %{percent:0}";
        GoalUsageText = $"%{percent:0} · {TextFormat.Duration(today.TotalSeconds)} / {TextFormat.Minutes(goalMinutes)}";
        GoalStatusText = today.TotalSeconds <= goalSeconds
            ? $"{TextFormat.Duration(goalSeconds - today.TotalSeconds)} kaldı"
            : $"Hedefi {TextFormat.Duration(today.TotalSeconds - goalSeconds)} aştın";
        GoalHintText = "Toplam ekran süresi hedefi; aştığında Bugünkü durum kartında uyarı görürsün.";
    }

    private void LoadStatusRows(IReadOnlyList<LimitStatus> statuses)
    {
        StatusRows.Clear();
        DateTime now = DateTime.Now;
        foreach (LimitStatus status in statuses)
        {
            bool snoozed = status.IsSnoozed;
            StatusRows.Add(new LimitStatusRow
            {
                RuleId = status.Rule.Id,
                TargetName = AppServices.Limits.DescribeTarget(status.Rule),
                UsedText = $"{TextFormat.Duration(status.UsedSeconds)} / {TextFormat.Minutes(status.Rule.DailyMinutes)}",
                UsedPercent = status.UsedPercent,
                StatusText = status.Exceeded ? "Aşıldı" : status.NearLimit ? "Sınıra yakın" : "Normal",
                IsSnoozed = snoozed,
                ShowSnooze = status.Exceeded && !snoozed,
                SnoozeText = snoozed && status.SnoozedUntilLocal is { } until
                    ? $"{(int)Math.Ceiling(Math.Max(0, (until - now).TotalMinutes))} dk ertelendi"
                    : string.Empty,
            });
        }

        HasStatusRows = StatusRows.Count > 0;
        int exceeded = statuses.Count(status => status.Exceeded);
        LimitSummaryText = statuses.Count == 0
            ? "Etkin sınır yok"
            : exceeded == 0
                ? "Sınır aşılmadı"
                : $"{exceeded} sınır aşıldı";
    }

    private void RefreshAppOptions()
    {
        IReadOnlyList<AppRecord> known = AppServices.Aggregator.GetKnownApps();
        bool same = known.Count == AppOptions.Count
                    && known.Select(record => record.AppKey)
                        .SequenceEqual(AppOptions.Select(option => option.AppKey), StringComparer.Ordinal);

        if (!same)
        {
            AppOptions.Clear();
            foreach (AppRecord record in known)
            {
                AppOptions.Add(new LimitAppOption(record.AppKey, record.DisplayName));
            }
        }

        HasAppOptions = AppOptions.Count > 0;
        if (string.IsNullOrEmpty(_selectedAppKey)
            || AppOptions.All(option => !string.Equals(option.AppKey, _selectedAppKey, StringComparison.Ordinal)))
        {
            SelectedAppKey = AppOptions.FirstOrDefault()?.AppKey;
        }
    }

    private void LoadRules(SettingsModel settings)
    {
        Rules.Clear();
        foreach (LimitRule rule in settings.Limits)
        {
            var row = new LimitRuleRow(
                rule.Id,
                AppServices.Limits.DescribeTarget(rule),
                TextFormat.Minutes(rule.DailyMinutes),
                $"{DescribeAction(rule.Action)} · {DescribeScope(rule.Scope)} · %{rule.WarnPercent} uyarı",
                rule.Enabled,
                OnRuleEnabledChanged);

            row.DeleteArmed = string.Equals(_armedRuleId, rule.Id, StringComparison.Ordinal)
                              && DateTime.UtcNow - _armedAt < DeleteConfirmWindow;
            Rules.Add(row);
        }

        HasRules = Rules.Count > 0;
    }

    // ---------------------------------------------------------------- add / delete / snooze

    private void AddLimit()
    {
        try
        {
            SettingsModel settings = AppServices.Settings.Current;
            LimitScope scope = _draftScope;
            string? appKey = scope == LimitScope.App ? _selectedAppKey : null;

            if (scope == LimitScope.App && string.IsNullOrWhiteSpace(appKey))
            {
                ValidationText = AppOptions.Count == 0
                    ? "Henüz kayıtlı uygulama yok. WharfBeing birkaç dakika çalıştıktan sonra tekrar dene."
                    : "Sınır eklemek için önce bir uygulama seç.";
                return;
            }

            bool duplicate = settings.Limits.Any(rule => rule.Scope == scope && scope switch
            {
                LimitScope.App => string.Equals(rule.AppKey, appKey, StringComparison.Ordinal),
                LimitScope.Category => rule.Category == _selectedCategory,
                _ => true,
            });

            if (duplicate)
            {
                ValidationText = scope switch
                {
                    LimitScope.App => "Bu uygulama için zaten bir sınır var. Mevcut sınırı sağdaki listeden kapatabilirsin.",
                    LimitScope.Category => "Bu kategori için zaten bir sınır var. Mevcut sınırı sağdaki listeden kapatabilirsin.",
                    _ => "Toplam ekran süresi için zaten bir sınır var. Mevcut sınırı sağdaki listeden kapatabilirsin.",
                };
                return;
            }

            int minutes = Math.Clamp(_newLimitMinutes, 15, 240);
            int warnPercent = Math.Clamp(_warnPercent, 10, 100);
            LimitAction action = _newLimitAction;
            AppCategory category = _selectedCategory;

            AppServices.Settings.Update(s => s.Limits.Add(new LimitRule
            {
                Scope = scope,
                AppKey = appKey,
                Category = category,
                DailyMinutes = minutes,
                WarnPercent = warnPercent,
                Action = action,
                Enabled = true,
            }));

            ValidationText = string.Empty;
            Refresh();
        }
        catch (Exception ex)
        {
            CrashLog.Write("limits-add", ex);
        }
    }

    private void Snooze(string? ruleId)
    {
        if (string.IsNullOrEmpty(ruleId))
        {
            return;
        }

        try
        {
            AppServices.Limits.Snooze(ruleId, 5);
            Refresh();
        }
        catch (Exception ex)
        {
            CrashLog.Write("limits-snooze", ex);
        }
    }

    /// <summary>First click arms the delete; the second click within three seconds really deletes.</summary>
    private void ArmDelete(LimitRuleRow? row)
    {
        if (row is null)
        {
            return;
        }

        foreach (LimitRuleRow other in Rules)
        {
            other.DeleteArmed = false;
        }

        _armedRuleId = row.RuleId;
        _armedAt = DateTime.UtcNow;
        row.DeleteArmed = true;

        _disarmTimer.Stop();
        _disarmTimer.Start();
    }

    private void DeleteRule(LimitRuleRow? row)
    {
        if (row is null)
        {
            return;
        }

        try
        {
            _armedRuleId = null;
            _disarmTimer.Stop();
            AppServices.Settings.Update(settings =>
                settings.Limits.RemoveAll(rule => string.Equals(rule.Id, row.RuleId, StringComparison.Ordinal)));
            ValidationText = string.Empty;
            Refresh();
        }
        catch (Exception ex)
        {
            CrashLog.Write("limits-delete", ex);
        }
    }

    private void OnRuleEnabledChanged(LimitRuleRow row, bool enabled)
    {
        try
        {
            AppServices.Settings.Update(settings =>
            {
                LimitRule? rule = settings.Limits.Find(candidate => string.Equals(candidate.Id, row.RuleId, StringComparison.Ordinal));
                if (rule is not null)
                {
                    rule.Enabled = enabled;
                }
            });
        }
        catch (Exception ex)
        {
            CrashLog.Write("limits-enable", ex);
        }
    }

    // ---------------------------------------------------------------- helpers

    private void OnDisarmTick(object? sender, EventArgs e)
    {
        _disarmTimer.Stop();
        _armedRuleId = null;
        foreach (LimitRuleRow row in Rules)
        {
            row.DeleteArmed = false;
        }
    }

    private void SetDraftScope(LimitScope scope)
    {
        if (_draftScope == scope)
        {
            return;
        }

        _draftScope = scope;
        ValidationText = string.Empty;
        OnPropertyChanged(
            nameof(IsAppScope),
            nameof(IsCategoryScope),
            nameof(IsTotalScope),
            nameof(ShowAppPicker),
            nameof(ShowCategoryPicker),
            nameof(CanAddLimit));
    }

    private void UpdateSettings(Action<SettingsModel> mutate)
    {
        try
        {
            AppServices.Settings.Update(mutate);
        }
        catch (Exception ex)
        {
            CrashLog.Write("limits-settings", ex);
        }
    }

    private static string DescribeAction(LimitAction action) => action switch
    {
        LimitAction.Notify => "Bildirim",
        LimitAction.Shield => "Nazik engel",
        _ => "Bildirim + engel",
    };

    private static string DescribeScope(LimitScope scope) => scope switch
    {
        LimitScope.App => "Uygulama",
        LimitScope.Category => "Kategori",
        _ => "Toplam",
    };
}

/// <summary>One row in "Bugünkü durum": a limit rule against today's usage.</summary>
public sealed class LimitStatusRow
{
    public required string RuleId { get; init; }

    public required string TargetName { get; init; }

    public required string UsedText { get; init; }

    /// <summary>Used / limit as a percentage; can exceed 100 when the limit is crossed.</summary>
    public required double UsedPercent { get; init; }

    public required string StatusText { get; init; }

    public required bool IsSnoozed { get; init; }

    public required bool ShowSnooze { get; init; }

    public required string SnoozeText { get; init; }
}

/// <summary>One configured rule in the "Sınırlarım" list, with inline delete confirmation state.</summary>
public sealed class LimitRuleRow : ObservableObject
{
    private readonly Action<LimitRuleRow, bool> _enabledChanged;
    private bool _enabled;
    private bool _deleteArmed;

    public LimitRuleRow(
        string ruleId,
        string targetName,
        string minutesText,
        string detailText,
        bool enabled,
        Action<LimitRuleRow, bool> enabledChanged)
    {
        RuleId = ruleId;
        TargetName = targetName;
        MinutesText = minutesText;
        DetailText = detailText;
        _enabled = enabled;
        _enabledChanged = enabledChanged;
    }

    public string RuleId { get; }

    public string TargetName { get; }

    public string MinutesText { get; }

    /// <summary>Action and scope summary, e.g. "Nazik engel · Uygulama · %80 uyarı".</summary>
    public string DetailText { get; }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (SetProperty(ref _enabled, value))
            {
                _enabledChanged(this, value);
            }
        }
    }

    public bool DeleteArmed
    {
        get => _deleteArmed;
        set => SetProperty(ref _deleteArmed, value);
    }
}

/// <summary>Application choice for the "Sınır ekle" picker.</summary>
public sealed class LimitAppOption
{
    public LimitAppOption(string appKey, string displayName)
    {
        AppKey = appKey;
        DisplayName = displayName;
    }

    public string AppKey { get; }

    public string DisplayName { get; }
}

/// <summary>Category choice for the "Sınır ekle" picker.</summary>
public sealed class LimitCategoryOption
{
    public LimitCategoryOption(AppCategory category, string displayName)
    {
        Category = category;
        DisplayName = displayName;
    }

    public AppCategory Category { get; }

    public string DisplayName { get; }
}

/// <summary>Warning-threshold choice for the "Sınır ekle" form.</summary>
public sealed class LimitWarnOption
{
    public LimitWarnOption(int percent, string display)
    {
        Percent = percent;
        Display = display;
    }

    public int Percent { get; }

    public string Display { get; }
}

/// <summary>Action choice for the "Sınır ekle" form.</summary>
public sealed class LimitActionOption
{
    public LimitActionOption(LimitAction action, string display)
    {
        Action = action;
        Display = display;
    }

    public LimitAction Action { get; }

    public string Display { get; }
}
