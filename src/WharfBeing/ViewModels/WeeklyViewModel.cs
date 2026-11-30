using System.Collections.ObjectModel;
using System.Windows.Input;
using WharfBeing.Models;
using WharfBeing.Services;

namespace WharfBeing.ViewModels;

/// <summary>
/// Weekly report ("Haftalık rapor") logic: week navigation, KPI comparison with the previous week,
/// seven-day chart + table, category comparison, heatmap and weekly insights.
/// The selected week is kept across refreshes; when the shown week is the current one the view
/// follows "today" again on the next refresh.
/// </summary>
public sealed class WeeklyViewModel : ObservableObject
{
    private DateOnly? _selectedWeekStart;
    private DateOnly _shownStart = DateOnly.FromDateTime(DateTime.Now);

    private string _subtitleText = string.Empty;
    private string _rangeText = string.Empty;
    private string _relativeLabel = string.Empty;
    private bool _isCurrentWeek = true;
    private bool _canGoNext;
    private bool _isEmpty = true;
    private string _emptyText = string.Empty;

    private string _totalDurationText = "0 dk";
    private bool _hasTotalTrend;
    private string _totalTrendText = "≈ sabit";
    private double _totalTrendPercent;
    private string _previousTotalText = string.Empty;

    private string _activeAverageText = "0 dk";
    private string _weeklyAverageText = string.Empty;

    private int _unlockCount;
    private bool _hasUnlockCompare;
    private string _unlockDeltaText = string.Empty;
    private double _unlockDeltaPercent;
    private string _unlockCompareText = string.Empty;

    private string _goalMetDaysText = "0/7";
    private string _goalCaptionText = string.Empty;
    private string _focusText = string.Empty;
    private string _goalChartText = string.Empty;

    private IReadOnlyList<double> _dayValues = new double[7];
    private IReadOnlyList<string> _dayLabels = [];
    private double _goalSeconds;
    private int _highlightIndex = -1;

    private string _donutCenter = "0 dk";
    private string _donutSub = "hafta toplam";
    private bool _hasCategories;

    private IReadOnlyList<double> _heatmapValues = new double[7 * 24];
    private double _heatmapMax;
    private IReadOnlyList<string> _heatRowLabels = [];
    private string _busiestHourText = string.Empty;
    private string _busiestDayText = string.Empty;

    private bool _hasTopApps;
    private string _topAppsEmptyText = string.Empty;

    public WeeklyViewModel()
    {
        PrevWeekCommand = new RelayCommand(() => GoToWeek(_shownStart.AddDays(-7)));
        NextWeekCommand = new RelayCommand(() => GoToWeek(_shownStart.AddDays(7)), () => CanGoNext);
        ThisWeekCommand = new RelayCommand(() => { _selectedWeekStart = null; Refresh(); });
        GoAppsCommand = new RelayCommand(() => AppServices.Navigation.Navigate("apps"));
        Refresh();
    }

    public string SubtitleText
    {
        get => _subtitleText;
        private set => SetProperty(ref _subtitleText, value);
    }

    public string RangeText
    {
        get => _rangeText;
        private set => SetProperty(ref _rangeText, value);
    }

    public string RelativeLabel
    {
        get => _relativeLabel;
        private set => SetProperty(ref _relativeLabel, value);
    }

    public bool IsCurrentWeek
    {
        get => _isCurrentWeek;
        private set => SetProperty(ref _isCurrentWeek, value);
    }

    public bool CanGoNext
    {
        get => _canGoNext;
        private set => SetProperty(ref _canGoNext, value);
    }

    public bool IsEmpty
    {
        get => _isEmpty;
        private set => SetProperty(ref _isEmpty, value);
    }

    public string EmptyText
    {
        get => _emptyText;
        private set => SetProperty(ref _emptyText, value);
    }

    public string TotalDurationText
    {
        get => _totalDurationText;
        private set => SetProperty(ref _totalDurationText, value);
    }

    public bool HasTotalTrend
    {
        get => _hasTotalTrend;
        private set => SetProperty(ref _hasTotalTrend, value);
    }

    public string TotalTrendText
    {
        get => _totalTrendText;
        private set => SetProperty(ref _totalTrendText, value);
    }

    public double TotalTrendPercent
    {
        get => _totalTrendPercent;
        private set => SetProperty(ref _totalTrendPercent, value);
    }

    public string PreviousTotalText
    {
        get => _previousTotalText;
        private set => SetProperty(ref _previousTotalText, value);
    }

    public string ActiveAverageText
    {
        get => _activeAverageText;
        private set => SetProperty(ref _activeAverageText, value);
    }

    public string WeeklyAverageText
    {
        get => _weeklyAverageText;
        private set => SetProperty(ref _weeklyAverageText, value);
    }

    public int UnlockCount
    {
        get => _unlockCount;
        private set => SetProperty(ref _unlockCount, value);
    }

    public bool HasUnlockCompare
    {
        get => _hasUnlockCompare;
        private set => SetProperty(ref _hasUnlockCompare, value);
    }

    public string UnlockDeltaText
    {
        get => _unlockDeltaText;
        private set => SetProperty(ref _unlockDeltaText, value);
    }

    public double UnlockDeltaPercent
    {
        get => _unlockDeltaPercent;
        private set => SetProperty(ref _unlockDeltaPercent, value);
    }

    public string UnlockCompareText
    {
        get => _unlockCompareText;
        private set => SetProperty(ref _unlockCompareText, value);
    }

    public string GoalMetDaysText
    {
        get => _goalMetDaysText;
        private set => SetProperty(ref _goalMetDaysText, value);
    }

    public string GoalCaptionText
    {
        get => _goalCaptionText;
        private set => SetProperty(ref _goalCaptionText, value);
    }

    public string FocusText
    {
        get => _focusText;
        private set => SetProperty(ref _focusText, value);
    }

    public string GoalChartText
    {
        get => _goalChartText;
        private set => SetProperty(ref _goalChartText, value);
    }

    public IReadOnlyList<double> DayValues
    {
        get => _dayValues;
        private set => SetProperty(ref _dayValues, value);
    }

    public IReadOnlyList<string> DayLabels
    {
        get => _dayLabels;
        private set => SetProperty(ref _dayLabels, value);
    }

    public double GoalSeconds
    {
        get => _goalSeconds;
        private set => SetProperty(ref _goalSeconds, value);
    }

    public int HighlightIndex
    {
        get => _highlightIndex;
        private set => SetProperty(ref _highlightIndex, value);
    }

    public string DonutCenter
    {
        get => _donutCenter;
        private set => SetProperty(ref _donutCenter, value);
    }

    public string DonutSub
    {
        get => _donutSub;
        private set => SetProperty(ref _donutSub, value);
    }

    public bool HasCategories
    {
        get => _hasCategories;
        private set => SetProperty(ref _hasCategories, value);
    }

    public IReadOnlyList<double> HeatmapValues
    {
        get => _heatmapValues;
        private set => SetProperty(ref _heatmapValues, value);
    }

    public double HeatmapMax
    {
        get => _heatmapMax;
        private set => SetProperty(ref _heatmapMax, value);
    }

    public IReadOnlyList<string> HeatRowLabels
    {
        get => _heatRowLabels;
        private set => SetProperty(ref _heatRowLabels, value);
    }

    public string BusiestHourText
    {
        get => _busiestHourText;
        private set => SetProperty(ref _busiestHourText, value);
    }

    public string BusiestDayText
    {
        get => _busiestDayText;
        private set => SetProperty(ref _busiestDayText, value);
    }

    public bool HasTopApps
    {
        get => _hasTopApps;
        private set => SetProperty(ref _hasTopApps, value);
    }

    public string TopAppsEmptyText
    {
        get => _topAppsEmptyText;
        private set => SetProperty(ref _topAppsEmptyText, value);
    }

    public ObservableCollection<WeekDayRow> Days { get; } = [];

    public ObservableCollection<CategoryTotal> Categories { get; } = [];

    public ObservableCollection<WeekCategoryRow> CategoryRows { get; } = [];

    public ObservableCollection<InsightItem> Insights { get; } = [];

    public ObservableCollection<AppRowViewModel> TopApps { get; } = [];

    public ICommand PrevWeekCommand { get; }

    public ICommand NextWeekCommand { get; }

    public ICommand ThisWeekCommand { get; }

    public ICommand GoAppsCommand { get; }

    /// <summary>Re-reads the shown week. Keeps the selected week so navigation survives refreshes.</summary>
    internal void Refresh()
    {
        try
        {
            SettingsModel settings = AppServices.Settings.Current;
            DateOnly today = DateOnly.FromDateTime(DateTime.Now);
            DateOnly currentStart = UsageAggregator.StartOfWeek(today, settings.FirstDayOfWeek);
            WeekReport week = AppServices.Aggregator.GetWeek(_selectedWeekStart ?? currentStart);

            // "Current week" stays anchored to today; any other selection stays pinned.
            _selectedWeekStart = week.Start == currentStart ? null : week.Start;
            _shownStart = week.Start;

            bool isCurrentWeek = week.Start == currentStart;
            IsCurrentWeek = isCurrentWeek;
            CanGoNext = week.Start < currentStart;

            RangeText = TextFormat.Range(week.Start, week.End);
            RelativeLabel = RelativeLabelFor(week.Start, currentStart);
            SubtitleText = string.IsNullOrEmpty(RelativeLabel) ? RangeText : $"{RangeText} · {RelativeLabel}";

            // ------------------------------------------------ empty state
            IsEmpty = week.TotalSeconds < 60;
            EmptyText = settings.TrackingEnabled
                ? "WharfBeing arka planda çalışırken ekran süresini izliyor. Birkaç gün kullandıktan sonra burada haftalık özetini göreceksin."
                : "Takip duraklatılmış görünüyor. Sürdürmek için üst çubuktaki duraklat simgesine dokun, sonra bu sayfaya dön.";

            // ------------------------------------------------ KPI 1: total
            TotalDurationText = TextFormat.Duration(week.TotalSeconds);
            HasTotalTrend = week.PreviousTotalSeconds > 60;
            TotalTrendPercent = week.TrendPercent;
            TotalTrendText = TextFormat.TrendWithArrow(week.TrendPercent);
            PreviousTotalText = HasTotalTrend
                ? $"geçen hafta {TextFormat.Duration(week.PreviousTotalSeconds)}"
                : "karşılaştırmak için geçen hafta verisi yok";

            // ------------------------------------------------ KPI 2: daily average
            ActiveAverageText = TextFormat.Duration(week.ActiveDayAverageSeconds);
            WeeklyAverageText = $"7 güne göre: {TextFormat.Duration(week.DailyAverageSeconds)}";

            // ------------------------------------------------ KPI 3: returns / unlocks
            UnlockCount = week.UnlockCount;
            HasUnlockCompare = week.PreviousUnlockCount > 0;
            int unlockDelta = week.UnlockCount - week.PreviousUnlockCount;
            UnlockDeltaPercent = HasUnlockCompare
                ? unlockDelta / (double)week.PreviousUnlockCount * 100d
                : 0;
            UnlockDeltaText = HasUnlockCompare
                ? unlockDelta switch
                {
                    0 => "geçen haftayla aynı",
                    > 0 => $"+{unlockDelta} kez",
                    _ => $"-{Math.Abs(unlockDelta)} kez",
                }
                : string.Empty;
            UnlockCompareText = HasUnlockCompare
                ? $"geçen hafta {week.PreviousUnlockCount} kez"
                : "geçen hafta verisi yok";

            // ------------------------------------------------ KPI 4: goal + focus
            if (settings.DailyGoalMinutes > 0)
            {
                GoalMetDaysText = $"{week.GoalMetDays}/7";
                GoalCaptionText = $"günlük hedef {TextFormat.Minutes(settings.DailyGoalMinutes)} altında";
                GoalChartText = $"günlük hedef {TextFormat.Minutes(settings.DailyGoalMinutes)}";
                GoalSeconds = settings.DailyGoalMinutes * 60d;
            }
            else
            {
                GoalMetDaysText = "—";
                GoalCaptionText = "günlük hedef belirlenmedi";
                GoalChartText = string.Empty;
                GoalSeconds = 0;
            }

            FocusText = week.FocusMinutes > 0
                ? $"odak {TextFormat.Duration(week.FocusMinutes * 60d)}"
                : "odak seansı yok";

            // ------------------------------------------------ daily bar chart + table
            var dayValues = new double[week.Days.Count];
            var dayLabels = new string[week.Days.Count];
            HighlightIndex = -1;
            Days.Clear();
            for (int i = 0; i < week.Days.Count; i++)
            {
                DaySummary day = week.Days[i];
                dayValues[i] = day.TotalSeconds;
                dayLabels[i] = TextFormat.DayShort(day.Day);
                if (day.Day == today)
                {
                    HighlightIndex = i;
                }

                AppUsageItem? topApp = day.TopApps.FirstOrDefault();
                Days.Add(new WeekDayRow
                {
                    DayShort = TextFormat.DayShort(day.Day),
                    DateText = TextFormat.DateShort(day.Day),
                    DurationText = TextFormat.Duration(day.TotalSeconds, zeroDash: true),
                    UnlockText = $"{day.UnlockCount} kez",
                    TopAppText = topApp is null || topApp.Seconds < 1 ? "—" : topApp.DisplayName,
                    IsToday = day.Day == today,
                });
            }

            DayValues = dayValues;
            DayLabels = dayLabels;

            // ------------------------------------------------ categories + week-over-week points
            Categories.Clear();
            CategoryRows.Clear();
            foreach (CategoryTotal category in week.Categories)
            {
                Categories.Add(category);
                CategoryTotal? previous = week.PreviousCategories
                    .FirstOrDefault(previousCategory => previousCategory.Category == category.Category);
                double previousShare = previous?.SharePercent ?? 0;
                double deltaPoints = category.SharePercent - previousShare;
                string deltaText = previous is null
                    ? "yeni"
                    : Math.Abs(deltaPoints) < 0.5
                        ? "sabit"
                        : $"{(deltaPoints > 0 ? "+" : "-")}{Math.Abs(deltaPoints):0} puan";

                CategoryRows.Add(new WeekCategoryRow
                {
                    Category = category.Category,
                    DurationText = TextFormat.Duration(category.Seconds),
                    ShareText = $"%{category.SharePercent:0}",
                    PreviousText = previous is null
                        ? "geçen hafta yok"
                        : $"geçen hafta %{previousShare:0}",
                    DeltaText = deltaText,
                    DeltaPoints = previous is null ? 0 : deltaPoints,
                });
            }

            DonutCenter = TextFormat.Duration(week.TotalSeconds);
            DonutSub = isCurrentWeek ? "bu hafta" : "hafta toplam";
            HasCategories = CategoryRows.Count > 0;

            // ------------------------------------------------ heatmap + busiest captions
            HeatmapValues = week.Heatmap;
            HeatmapMax = week.HeatmapMax;
            var hourLabels = new string[week.Days.Count];
            for (int i = 0; i < week.Days.Count; i++)
            {
                hourLabels[i] = TextFormat.DayShort(week.Days[i].Day);
            }

            HeatRowLabels = hourLabels;
            BusiestHourText = week.BusiestHourSeconds > 60
                ? $"En yoğun saat: {TextFormat.HourLabel(week.BusiestHour)} · {TextFormat.Duration(week.BusiestHourSeconds)}"
                : "Saatlik veri henüz yok";
            BusiestDayText = week.BusiestDaySeconds > 60
                ? $"En yoğun gün: {TextFormat.DayName(week.BusiestDay)} · {TextFormat.Duration(week.BusiestDaySeconds)}"
                : "Günlük veri henüz yok";

            // ------------------------------------------------ insights
            Insights.Clear();
            foreach (InsightItem insight in week.Insights.Take(5))
            {
                Insights.Add(insight);
            }

            // ------------------------------------------------ top apps (7-day sparkline + share bar)
            TopApps.Clear();
            double maxSeconds = week.TopApps.Count > 0 ? week.TopApps[0].Seconds : 0;
            foreach (AppUsageItem app in week.TopApps.Take(6))
            {
                TopApps.Add(new AppRowViewModel(app, maxSeconds, rangeDays: 7));
            }

            HasTopApps = TopApps.Count > 0;
            TopAppsEmptyText = IsEmpty
                ? "Bu hafta için henüz uygulama kaydı yok. Hafta ilerledikçe en çok kullandığın uygulamalar burada listelenecek."
                : "Seçili haftada 1 dakikadan uzun kullanılan uygulama bulunamadı.";
        }
        catch (Exception ex)
        {
            CrashLog.Write("weekly-refresh", ex);
        }
    }

    private void GoToWeek(DateOnly targetStart)
    {
        SettingsModel settings = AppServices.Settings.Current;
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        DateOnly currentStart = UsageAggregator.StartOfWeek(today, settings.FirstDayOfWeek);
        if (targetStart > currentStart)
        {
            return;
        }

        _selectedWeekStart = targetStart == currentStart ? null : targetStart;
        Refresh();
    }

    private static string RelativeLabelFor(DateOnly weekStart, DateOnly currentWeekStart)
    {
        int weeksAgo = (currentWeekStart.DayNumber - weekStart.DayNumber) / 7;
        return weeksAgo switch
        {
            0 => "Bu hafta",
            1 => "Geçen hafta",
            > 1 => $"{weeksAgo} hafta önce",
            _ => string.Empty,
        };
    }
}

/// <summary>One static row of the seven-day table under the weekly bar chart.</summary>
public sealed class WeekDayRow
{
    public string DayShort { get; init; } = string.Empty;

    public string DateText { get; init; } = string.Empty;

    public string DurationText { get; init; } = string.Empty;

    public string UnlockText { get; init; } = string.Empty;

    public string TopAppText { get; init; } = string.Empty;

    public bool IsToday { get; init; }
}

/// <summary>One legend row of the weekly category donut with week-over-week share change.</summary>
public sealed class WeekCategoryRow
{
    public AppCategory Category { get; init; } = AppCategory.Other;

    public string DurationText { get; init; } = string.Empty;

    public string ShareText { get; init; } = string.Empty;

    public string PreviousText { get; init; } = string.Empty;

    public string DeltaText { get; init; } = string.Empty;

    /// <summary>Share change in percentage points; drives the trend colour.</summary>
    public double DeltaPoints { get; init; }
}
