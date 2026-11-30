using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using WharfBeing.Models;
using WharfBeing.Services;
using Wpf.Ui.Controls;

namespace WharfBeing.ViewModels;

/// <summary>Dashboard ("Genel Bakış") logic: today's hero numbers, timeline, categories, top apps, goal and insights.</summary>
public sealed class DashboardViewModel : ObservableObject
{
    private string _greeting = "İyi günler";
    private string _dateText = string.Empty;
    private string _heroValue = "0";
    private string _heroUnit = "dk";
    private string _compareText = "bugün henüz veri yok";
    private SymbolRegular _trendSymbol = SymbolRegular.ArrowTrending24;
    private Brush _trendBrush = Brushes.Gray;
    private bool _hasTrend;
    private string _goalCaption = "Günlük hedef";
    private string _goalPercentText = "%0";
    private string _goalRemainingText = string.Empty;
    private double _goalPercent;
    private bool _goalMet;
    private string _goalStatusText = "Hedef belirlenmedi";
    private int _unlockCount;
    private string _unlockCaption = "kez ekran başına döndün";
    private string _unlockCompare = string.Empty;
    private ImageSource? _topAppIcon;
    private string _topAppName = "Henüz veri yok";
    private string _topAppCategoryName = string.Empty;
    private AppCategory _topAppCategory = AppCategory.Other;
    private string _topAppDuration = "—";
    private string _topAppShareText = string.Empty;
    private double _topAppSharePercent;
    private bool _hasTopApp;
    private IReadOnlyList<double> _hourlyTotals = new double[24];
    private IReadOnlyList<HourlyPoint> _hourlyPoints = [];
    private int _highlightHour = DateTime.Now.Hour;
    private string _donutCenter = "0 dk";
    private string _donutSub = "bugün";
    private bool _isEmpty = true;
    private string _emptyText = "Bugün henüz kayıt yok. Biraz çalış, sonra buraya dön.";
    private int _streakDays;
    private string _streakText = string.Empty;
    private bool _showStreak;
    private string _weekAverageText = string.Empty;
    private int _todayCategoryCount;
    private IReadOnlyList<double> _unlockSparkline = [];
    private DateTime _lastRefresh = DateTime.MinValue;

    public DashboardViewModel()
    {
        GoAppsCommand = new RelayCommand(() => AppServices.Navigation.Navigate("apps"));
        GoWeeklyCommand = new RelayCommand(() => AppServices.Navigation.Navigate("weekly"));
        GoLimitsCommand = new RelayCommand(() => AppServices.Navigation.Navigate("limits"));
        GoFocusCommand = new RelayCommand(() => AppServices.Navigation.Navigate("focus"));
        StartFocusCommand = new RelayCommand(() => (System.Windows.Application.Current as App)?.StartQuickFocus());
        Refresh();
    }

    public string Greeting
    {
        get => _greeting;
        private set => SetProperty(ref _greeting, value);
    }

    public string DateText
    {
        get => _dateText;
        private set => SetProperty(ref _dateText, value);
    }

    public string HeroValue
    {
        get => _heroValue;
        private set => SetProperty(ref _heroValue, value);
    }

    public string HeroUnit
    {
        get => _heroUnit;
        private set => SetProperty(ref _heroUnit, value);
    }

    public string CompareText
    {
        get => _compareText;
        private set => SetProperty(ref _compareText, value);
    }

    public SymbolRegular TrendSymbol
    {
        get => _trendSymbol;
        private set => SetProperty(ref _trendSymbol, value);
    }

    public Brush TrendBrush
    {
        get => _trendBrush;
        private set => SetProperty(ref _trendBrush, value);
    }

    public bool HasTrend
    {
        get => _hasTrend;
        private set => SetProperty(ref _hasTrend, value);
    }

    public string GoalCaption
    {
        get => _goalCaption;
        private set => SetProperty(ref _goalCaption, value);
    }

    public string GoalPercentText
    {
        get => _goalPercentText;
        private set => SetProperty(ref _goalPercentText, value);
    }

    public string GoalRemainingText
    {
        get => _goalRemainingText;
        private set => SetProperty(ref _goalRemainingText, value);
    }

    public double GoalPercent
    {
        get => _goalPercent;
        private set => SetProperty(ref _goalPercent, value);
    }

    public bool GoalMet
    {
        get => _goalMet;
        private set => SetProperty(ref _goalMet, value);
    }

    public string GoalStatusText
    {
        get => _goalStatusText;
        private set => SetProperty(ref _goalStatusText, value);
    }

    public int UnlockCount
    {
        get => _unlockCount;
        private set => SetProperty(ref _unlockCount, value);
    }

    public string UnlockCaption
    {
        get => _unlockCaption;
        private set => SetProperty(ref _unlockCaption, value);
    }

    public string UnlockCompare
    {
        get => _unlockCompare;
        private set => SetProperty(ref _unlockCompare, value);
    }

    public ImageSource? TopAppIcon
    {
        get => _topAppIcon;
        private set => SetProperty(ref _topAppIcon, value);
    }

    public string TopAppName
    {
        get => _topAppName;
        private set => SetProperty(ref _topAppName, value);
    }

    public string TopAppCategoryName
    {
        get => _topAppCategoryName;
        private set => SetProperty(ref _topAppCategoryName, value);
    }

    public AppCategory TopAppCategory
    {
        get => _topAppCategory;
        private set => SetProperty(ref _topAppCategory, value);
    }

    public string TopAppDuration
    {
        get => _topAppDuration;
        private set => SetProperty(ref _topAppDuration, value);
    }

    public string TopAppShareText
    {
        get => _topAppShareText;
        private set => SetProperty(ref _topAppShareText, value);
    }

    public double TopAppSharePercent
    {
        get => _topAppSharePercent;
        private set => SetProperty(ref _topAppSharePercent, value);
    }

    public bool HasTopApp
    {
        get => _hasTopApp;
        private set => SetProperty(ref _hasTopApp, value);
    }

    public IReadOnlyList<double> HourlyTotals
    {
        get => _hourlyTotals;
        private set => SetProperty(ref _hourlyTotals, value);
    }

    public IReadOnlyList<HourlyPoint> HourlyPoints
    {
        get => _hourlyPoints;
        private set => SetProperty(ref _hourlyPoints, value);
    }

    public int HighlightHour
    {
        get => _highlightHour;
        private set => SetProperty(ref _highlightHour, value);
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

    public int StreakDays
    {
        get => _streakDays;
        private set => SetProperty(ref _streakDays, value);
    }

    public string StreakText
    {
        get => _streakText;
        private set => SetProperty(ref _streakText, value);
    }

    public bool ShowStreak
    {
        get => _showStreak;
        private set => SetProperty(ref _showStreak, value);
    }

    public string WeekAverageText
    {
        get => _weekAverageText;
        private set => SetProperty(ref _weekAverageText, value);
    }

    public int TodayCategoryCount
    {
        get => _todayCategoryCount;
        private set => SetProperty(ref _todayCategoryCount, value);
    }

    /// <summary>Unlock counts for the last seven days (oldest first) — the "geri dönüş" sparkline.</summary>
    public IReadOnlyList<double> UnlockSparkline
    {
        get => _unlockSparkline;
        private set => SetProperty(ref _unlockSparkline, value);
    }

    /// <summary>Top five categories only; the timeline legend must stay readable.</summary>
    public ObservableCollection<CategoryTotal> TimelineLegend { get; } = [];

    public ObservableCollection<AppRowViewModel> TopApps { get; } = [];

    public ObservableCollection<CategoryTotal> Categories { get; } = [];

    public ObservableCollection<InsightItem> Insights { get; } = [];

    public ICommand GoAppsCommand { get; }

    public ICommand GoWeeklyCommand { get; }

    public ICommand GoLimitsCommand { get; }

    public ICommand GoFocusCommand { get; }

    public ICommand StartFocusCommand { get; }

    /// <summary>Re-reads today's snapshot. Cheap enough to run every few seconds.</summary>
    internal void Refresh()
    {
        try
        {
            TodaySnapshot today = AppServices.Aggregator.GetToday();
            SettingsModel settings = AppServices.Settings.Current;
            DateTime now = DateTime.Now;

            Greeting = now.Hour switch
            {
                >= 5 and < 12 => "İyi sabahlar",
                >= 12 and < 18 => "İyi günler",
                >= 18 and < 23 => "İyi akşamlar",
                _ => "İyi geceler",
            };
            DateText = TextFormat.DateLong(today.Day);

            (string value, string unit) = TextFormat.HeroDuration(today.TotalSeconds);
            HeroValue = value;
            HeroUnit = unit;

            IsEmpty = today.TotalSeconds < 5;

            if (today.YesterdaySeconds > 60)
            {
                double trend = today.TrendPercentVsYesterday;
                HasTrend = true;
                TrendSymbol = trend switch
                {
                    > 3 => SymbolRegular.ArrowTrending24,
                    < -3 => SymbolRegular.ArrowTrendingDown24,
                    _ => SymbolRegular.Subtract24,
                };
                TrendBrush = trend switch
                {
                    > 3 => Brush("SystemFillColorCautionBrush", Color.FromRgb(0xF2, 0x8C, 0x28)),
                    < -3 => Brush("SystemFillColorSuccessBrush", Color.FromRgb(0x2F, 0xB3, 0x7A)),
                    _ => Brush("TextFillColorSecondaryBrush", Color.FromRgb(0x9E, 0xA2, 0xA8)),
                };
                CompareText = Math.Abs(trend) < 3
                    ? $"düne göre sabit ({TextFormat.Duration(today.YesterdaySeconds)})"
                    : $"düne göre %{Math.Abs(trend):0} {(trend > 0 ? "fazla" : "az")} ({TextFormat.Duration(today.YesterdaySeconds)})";
            }
            else
            {
                HasTrend = false;
                CompareText = "karşılaştırmak için dünün verisi yok";
            }

            WeekAverageText = today.WeekAverageSeconds > 60
                ? $"haftalık ortalama {TextFormat.Duration(today.WeekAverageSeconds)}"
                : string.Empty;

            UnlockCount = today.UnlockCount;
            UnlockCaption = today.UnlockCount == 0 ? "bugün kilit açılmadı" : "ekran başına döndün";
            IReadOnlyList<DaySummary> lastWeek = AppServices.Aggregator.GetDays(today.Day.AddDays(-6), today.Day);
            UnlockSparkline = lastWeek.Select(day => (double)day.UnlockCount).ToList();
            int yesterdayUnlocks = lastWeek.Count >= 2 ? lastWeek[^2].UnlockCount : 0;
            UnlockCompare = yesterdayUnlocks > 0 ? $"dün {yesterdayUnlocks} kez" : string.Empty;

            HourlyTotals = today.HourlyTotals;
            HourlyPoints = today.HourlyByCategory;
            HighlightHour = now.Hour;

            DonutCenter = TextFormat.Duration(today.TotalSeconds);
            DonutSub = "bugün toplam";
            Categories.Clear();
            foreach (CategoryTotal category in today.Categories)
            {
                Categories.Add(category);
            }

            TimelineLegend.Clear();
            foreach (CategoryTotal category in today.Categories.Take(5))
            {
                TimelineLegend.Add(category);
            }

            TodayCategoryCount = today.Categories.Count;

            if (today.GoalMinutes > 0)
            {
                GoalCaption = $"Günlük hedef {TextFormat.Minutes(today.GoalMinutes)}";
                GoalPercent = today.GoalPercent;
                GoalPercentText = $"%{today.GoalPercent:0}";
                GoalMet = today.GoalMet;
                double remaining = today.GoalMinutes * 60d - today.TotalSeconds;
                GoalRemainingText = remaining >= 0
                    ? $"{TextFormat.Duration(remaining)} kaldı"
                    : $"{TextFormat.Duration(-remaining)} aştın";
                GoalStatusText = today.GoalMet ? "Hedef içindesin" : "Hedefi aştın";
            }
            else
            {
                GoalCaption = "Günlük hedef belirlenmedi";
                GoalPercent = 0;
                GoalPercentText = "%0";
                GoalMet = false;
                GoalRemainingText = string.Empty;
                GoalStatusText = "Sınırlar sayfasından hedef ekleyebilirsin";
            }

            StreakDays = today.GoalStreakDays;
            ShowStreak = today.GoalStreakDays >= 2 && today.GoalMinutes > 0;
            StreakText = ShowStreak ? $"{today.GoalStreakDays} günlük seri" : string.Empty;

            TopApps.Clear();
            double maxSeconds = today.TopApps.Count > 0 ? today.TopApps[0].Seconds : 0;
            foreach (AppUsageItem app in today.TopApps.Take(6))
            {
                TopApps.Add(new AppRowViewModel(app, maxSeconds));
            }

            AppUsageItem? top = today.TopApps.FirstOrDefault();
            HasTopApp = top is not null && top.Seconds >= 60;
            if (top is not null)
            {
                TopAppIcon = top.Icon;
                TopAppName = top.DisplayName;
                TopAppCategory = top.Category;
                TopAppCategoryName = CategoryInfo.Name(top.Category);
                TopAppDuration = TextFormat.Duration(top.Seconds);
                TopAppSharePercent = Math.Clamp(top.SharePercent, 0, 100);
                TopAppShareText = $"günün %{top.SharePercent:0}'i";
            }

            Insights.Clear();
            foreach (InsightItem insight in today.Insights.Take(4))
            {
                Insights.Add(insight);
            }

            EmptyText = settings.TrackingEnabled
                ? "Bugün henüz kayıt yok. WharfBeing arka planda çalışırken uygulamalarını izliyor."
                : "Takip duraklatıldı. Sürdürmek için üst çubuktaki duraklat simgesine dokun.";

            _lastRefresh = DateTime.Now;
            OnPropertyChanged(nameof(HasData));
        }
        catch (Exception ex)
        {
            CrashLog.Write("dashboard-refresh", ex);
        }
    }

    public bool HasData => !IsEmpty;

    private static Brush Brush(string key, Color fallback)
        => System.Windows.Application.Current?.TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
}
