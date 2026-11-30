using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using WharfBeing.Models;
using WharfBeing.Services;

namespace WharfBeing.ViewModels;

/// <summary>
/// Applications page ("Uygulamalar"): per-app browsing with period switch, search, category filter,
/// a master/detail layout, per-app limits, tracking exclusion and CSV export. Every number comes from
/// <see cref="UsageAggregator"/> so this page agrees with the dashboard and the limits engine.
/// </summary>
public sealed class AppsViewModel : ObservableObject
{
    private const int DetailDayCount = 30;
    private const int LimitStep = 15;
    private const int LimitMinimum = 15;
    private const int LimitMaximum = 240;

    private AppsPeriod _period = AppsPeriod.Week;
    private string _searchText = string.Empty;
    private AppCategory? _categoryFilter;
    private string? _selectedAppKey;
    private bool _syncing;

    private string _summaryTotalText = "0 dk";
    private string _summaryAppCountText = "0";
    private string _summaryTopAppName = "Henüz yok";
    private string _summaryTopAppDuration = string.Empty;
    private string _summaryAverageText = "0 dk";
    private string _summaryPeriodText = string.Empty;

    private string _listCountText = "0 uygulama";
    private bool _hasApps;
    private bool _isListEmpty = true;
    private string _emptyTitle = "Bu dönemde kayıt yok";
    private string _emptyBody = "WharfBeing arka planda çalışırken uygulamalarını izliyor. Biraz kullandıktan sonra burada göreceksin.";

    private bool _hasDetail;
    private string _detailName = string.Empty;
    private string _detailPathText = string.Empty;
    private AppCategory _detailCategory = AppCategory.Other;
    private ImageSource? _detailIcon;
    private string _detailTodayText = "—";
    private string _detailWeekText = "—";
    private string _detailTotalText = "—";
    private string _detailAverageText = "—";
    private string _detailLimitText = string.Empty;
    private IReadOnlyList<double> _detailValues = [];
    private IReadOnlyList<string> _detailLabels = [];
    private AppCategory _selectedCategory = AppCategory.Other;
    private bool _isLimitEnabled;
    private double _limitMinutes = 60;
    private bool _isExcluded;
    private string _limitSavedText = string.Empty;
    private string _exportStatusText = string.Empty;

    public AppsViewModel()
    {
        SelectAppCommand = new RelayCommand(parameter =>
        {
            if (parameter is AppsRowItem row)
            {
                SelectApp(row);
            }
        });
        SaveLimitCommand = new RelayCommand(SaveLimit);
        ExportCommand = new RelayCommand(ExportCsv);
        Refresh();
    }

    // ------------------------------------------------------------------ header / period

    /// <summary>Active period; set through <see cref="SetPeriod"/> so the list refreshes exactly once.</summary>
    public AppsPeriod Period => _period;

    public string SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value ?? string.Empty);
    }

    public AppCategory? CategoryFilter => _categoryFilter;

    // ------------------------------------------------------------------ summary strip

    public string SummaryTotalText
    {
        get => _summaryTotalText;
        private set => SetProperty(ref _summaryTotalText, value);
    }

    public string SummaryAppCountText
    {
        get => _summaryAppCountText;
        private set => SetProperty(ref _summaryAppCountText, value);
    }

    public string SummaryTopAppName
    {
        get => _summaryTopAppName;
        private set => SetProperty(ref _summaryTopAppName, value);
    }

    public string SummaryTopAppDuration
    {
        get => _summaryTopAppDuration;
        private set => SetProperty(ref _summaryTopAppDuration, value);
    }

    public string SummaryAverageText
    {
        get => _summaryAverageText;
        private set => SetProperty(ref _summaryAverageText, value);
    }

    public string SummaryPeriodText
    {
        get => _summaryPeriodText;
        private set => SetProperty(ref _summaryPeriodText, value);
    }

    // ------------------------------------------------------------------ list

    public ObservableCollection<AppsRowItem> Apps { get; } = [];

    public string ListCountText
    {
        get => _listCountText;
        private set => SetProperty(ref _listCountText, value);
    }

    public bool HasApps
    {
        get => _hasApps;
        private set => SetProperty(ref _hasApps, value);
    }

    public bool IsListEmpty
    {
        get => _isListEmpty;
        private set => SetProperty(ref _isListEmpty, value);
    }

    public string EmptyTitle
    {
        get => _emptyTitle;
        private set => SetProperty(ref _emptyTitle, value);
    }

    public string EmptyBody
    {
        get => _emptyBody;
        private set => SetProperty(ref _emptyBody, value);
    }

    // ------------------------------------------------------------------ detail

    public bool HasDetail
    {
        get => _hasDetail;
        private set => SetProperty(ref _hasDetail, value);
    }

    public string DetailName
    {
        get => _detailName;
        private set => SetProperty(ref _detailName, value);
    }

    public string DetailPathText
    {
        get => _detailPathText;
        private set => SetProperty(ref _detailPathText, value);
    }

    public AppCategory DetailCategory
    {
        get => _detailCategory;
        private set => SetProperty(ref _detailCategory, value);
    }

    public ImageSource? DetailIcon
    {
        get => _detailIcon;
        private set => SetProperty(ref _detailIcon, value);
    }

    public string DetailTodayText
    {
        get => _detailTodayText;
        private set => SetProperty(ref _detailTodayText, value);
    }

    public string DetailWeekText
    {
        get => _detailWeekText;
        private set => SetProperty(ref _detailWeekText, value);
    }

    public string DetailTotalText
    {
        get => _detailTotalText;
        private set => SetProperty(ref _detailTotalText, value);
    }

    public string DetailAverageText
    {
        get => _detailAverageText;
        private set => SetProperty(ref _detailAverageText, value);
    }

    public string DetailLimitText
    {
        get => _detailLimitText;
        private set => SetProperty(ref _detailLimitText, value);
    }

    /// <summary>Seconds per day for the last 30 days, oldest first (BarChart source).</summary>
    public IReadOnlyList<double> DetailValues
    {
        get => _detailValues;
        private set => SetProperty(ref _detailValues, value);
    }

    /// <summary>Date labels for the 30-day chart (used by the chart tooltip).</summary>
    public IReadOnlyList<string> DetailLabels
    {
        get => _detailLabels;
        private set => SetProperty(ref _detailLabels, value);
    }

    // ------------------------------------------------------------------ detail editors

    public IReadOnlyList<AppCategory> CategoryOptions => CategoryInfo.All;

    public AppCategory SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (!SetProperty(ref _selectedCategory, value) || _syncing || _selectedAppKey is null)
            {
                return;
            }

            try
            {
                AppServices.Catalog.SetOverride(_selectedAppKey, value);
                Refresh();
            }
            catch (Exception ex)
            {
                CrashLog.Write("apps-category", ex);
            }
        }
    }

    public bool IsLimitEnabled
    {
        get => _isLimitEnabled;
        set
        {
            if (!SetProperty(ref _isLimitEnabled, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsLimitEditorEnabled));
        }
    }

    public bool IsLimitEditorEnabled => _isLimitEnabled;

    public double LimitMinutes
    {
        get => _limitMinutes;
        set
        {
            double normalized = NormalizeLimitMinutes(value);
            if (SetProperty(ref _limitMinutes, normalized))
            {
                OnPropertyChanged(nameof(LimitMinutesText));
            }
        }
    }

    public string LimitMinutesText => $"{_limitMinutes:0} dk";

    public bool IsExcluded
    {
        get => _isExcluded;
        set
        {
            if (!SetProperty(ref _isExcluded, value) || _syncing || _selectedAppKey is null)
            {
                return;
            }

            try
            {
                string appKey = _selectedAppKey;
                AppServices.Settings.Update(settings =>
                {
                    if (value)
                    {
                        if (!settings.ExcludedApps.Contains(appKey, StringComparer.Ordinal))
                        {
                            settings.ExcludedApps.Add(appKey);
                        }
                    }
                    else
                    {
                        settings.ExcludedApps.RemoveAll(key => string.Equals(key, appKey, StringComparison.Ordinal));
                    }
                });
                Refresh();
            }
            catch (Exception ex)
            {
                CrashLog.Write("apps-exclude", ex);
            }
        }
    }

    public string LimitSavedText
    {
        get => _limitSavedText;
        private set => SetProperty(ref _limitSavedText, value);
    }

    public string ExportStatusText
    {
        get => _exportStatusText;
        private set => SetProperty(ref _exportStatusText, value);
    }

    // ------------------------------------------------------------------ commands

    public ICommand SelectAppCommand { get; }

    public ICommand SaveLimitCommand { get; }

    public ICommand ExportCommand { get; }

    // ------------------------------------------------------------------ page actions

    internal void SetPeriod(AppsPeriod period)
    {
        if (_period == period)
        {
            return;
        }

        _period = period;
        OnPropertyChanged(nameof(Period));
        LimitSavedText = string.Empty;
        ExportStatusText = string.Empty;
        Refresh();
    }

    internal void SetCategoryFilter(AppCategory? category)
    {
        if (_categoryFilter == category)
        {
            return;
        }

        _categoryFilter = category;
        OnPropertyChanged(nameof(CategoryFilter));
        Refresh();
    }

    // ------------------------------------------------------------------ refresh

    /// <summary>Re-reads everything from the services for the active period and filters.</summary>
    internal void Refresh()
    {
        try
        {
            (DateOnly from, DateOnly to, int days) = Range();
            IReadOnlyList<AppUsageItem> all = AppServices.Aggregator.GetApps(from, to);
            double totalSeconds = all.Sum(app => app.Seconds);
            double maxSeconds = all.Count > 0 ? all[0].Seconds : 0;
            AppUsageItem? top = all.Count > 0 ? all[0] : null;

            SummaryTotalText = TextFormat.Duration(totalSeconds);
            SummaryAppCountText = all.Count.ToString(TextFormat.Tr);
            SummaryTopAppName = top?.DisplayName ?? "Henüz yok";
            SummaryTopAppDuration = top is not null ? TextFormat.Duration(top.Seconds) : string.Empty;
            SummaryAverageText = TextFormat.Duration(totalSeconds / days);
            SummaryPeriodText = PeriodDescription(from, to);

            IEnumerable<AppUsageItem> filtered = all;
            string search = SearchText.Trim();
            if (search.Length > 0)
            {
                filtered = filtered.Where(item =>
                    item.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || (item.ExePath?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false));
            }

            if (_categoryFilter is { } category)
            {
                filtered = filtered.Where(item => item.Category == category);
            }

            Apps.Clear();
            AppsRowItem? selectedRow = null;
            foreach (AppUsageItem item in filtered)
            {
                var row = new AppsRowItem(new AppRowViewModel(item, maxSeconds, days));
                if (_selectedAppKey is not null && string.Equals(item.AppKey, _selectedAppKey, StringComparison.Ordinal))
                {
                    row.IsSelected = true;
                    selectedRow = row;
                }

                Apps.Add(row);
            }

            HasApps = Apps.Count > 0;
            IsListEmpty = !HasApps;
            ListCountText = Apps.Count == 1 ? "1 uygulama" : $"{Apps.Count} uygulama";
            UpdateEmptyState(all.Count);

            if (_selectedAppKey is null)
            {
                ClearDetail();
            }
            else if (selectedRow is not null)
            {
                LoadDetail();
            }
            else
            {
                ClearDetail();
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write("apps-refresh", ex);
        }
    }

    private void UpdateEmptyState(int allCount)
    {
        if (allCount == 0)
        {
            EmptyTitle = "Bu dönemde kayıt yok";
            EmptyBody = AppServices.Settings.Current.TrackingEnabled
                ? "WharfBeing arka planda çalışırken uygulamalarını izliyor. Biraz kullandıktan sonra burada göreceksin."
                : "Takip duraklatıldı. Sürdürmek için üst çubuktaki duraklat simgesine dokun.";
            return;
        }

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            EmptyTitle = "Aramanla eşleşen uygulama yok";
            EmptyBody = $"“{SearchText.Trim()}” için bu dönemde sonuç bulunamadı. Farklı bir ad dene ya da filtreleri temizle.";
            return;
        }

        if (_categoryFilter is { } category)
        {
            EmptyTitle = "Bu kategoride kullanım yok";
            EmptyBody = $"{CategoryInfo.Name(category)} kategorisinde bu dönemde kayıt yok. “Tümü” filtresiyle tüm uygulamaları görebilirsin.";
            return;
        }

        EmptyTitle = "Liste boş";
        EmptyBody = "Filtreleri değiştirip yeniden dene.";
    }

    private void SelectApp(AppsRowItem row)
    {
        _selectedAppKey = row.AppKey;
        foreach (AppsRowItem item in Apps)
        {
            item.IsSelected = string.Equals(item.AppKey, row.AppKey, StringComparison.Ordinal);
        }

        LimitSavedText = string.Empty;
        ExportStatusText = string.Empty;
        LoadDetail();
    }

    private void LoadDetail()
    {
        if (_selectedAppKey is null)
        {
            ClearDetail();
            return;
        }

        try
        {
            AppDetail? detail = AppServices.Aggregator.GetAppDetail(_selectedAppKey, DetailDayCount);
            if (detail is null)
            {
                foreach (AppsRowItem row in Apps)
                {
                    row.IsSelected = false;
                }

                ClearDetail();
                return;
            }

            _syncing = true;
            try
            {
                HasDetail = true;
                DetailName = string.IsNullOrWhiteSpace(detail.DisplayName) ? "Bilinmeyen uygulama" : detail.DisplayName;
                DetailPathText = string.IsNullOrWhiteSpace(detail.ExePath) ? "Uygulama yolu bulunamadı" : detail.ExePath;
                DetailCategory = detail.Category;
                DetailIcon = detail.Icon;
                DetailTodayText = TextFormat.Duration(detail.TodaySeconds);
                // AppDetail.WeekSeconds currently aggregates every app in the window (shared service bug),
                // so derive the selected app's week from its own 30-day series instead.
                double weekSeconds = detail.DailySeconds.Count == 0
                    ? 0
                    : detail.DailySeconds.Skip(Math.Max(0, detail.DailySeconds.Count - 7)).Sum();
                DetailWeekText = TextFormat.Duration(weekSeconds);
                DetailTotalText = TextFormat.Duration(detail.TotalSeconds);
                DetailAverageText = TextFormat.Duration(detail.AveragePerActiveDaySeconds);
                DetailLimitText = detail.LimitMinutes is { } limitMinutes
                    ? $"Şu an günlük {limitMinutes} dakikalık sınır var."
                    : "Bu uygulama için günlük sınır yok.";
                DetailValues = detail.DailySeconds;
                DetailLabels = detail.Days.Select(day => TextFormat.DateShort(day)).ToList();
                SelectedCategory = detail.Category;
                LimitMinutes = detail.LimitMinutes is > 0 ? detail.LimitMinutes.Value : 60;
                IsLimitEnabled = detail.LimitMinutes is > 0;
                IsExcluded = detail.IsExcluded;
            }
            finally
            {
                _syncing = false;
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write("apps-detail", ex);
        }
    }

    private void ClearDetail()
    {
        _selectedAppKey = null;
        _syncing = true;
        try
        {
            HasDetail = false;
            DetailName = string.Empty;
            DetailPathText = string.Empty;
            DetailCategory = AppCategory.Other;
            DetailIcon = null;
            DetailTodayText = "—";
            DetailWeekText = "—";
            DetailTotalText = "—";
            DetailAverageText = "—";
            DetailLimitText = string.Empty;
            DetailValues = [];
            DetailLabels = [];
            SelectedCategory = AppCategory.Other;
            LimitMinutes = 60;
            IsLimitEnabled = false;
            IsExcluded = false;
        }
        finally
        {
            _syncing = false;
        }
    }

    // ------------------------------------------------------------------ limit / export actions

    private void SaveLimit()
    {
        if (_selectedAppKey is null)
        {
            return;
        }

        string appKey = _selectedAppKey;
        bool enabled = IsLimitEnabled;
        int minutes = (int)NormalizeLimitMinutes(LimitMinutes);
        try
        {
            AppServices.Settings.Update(settings =>
            {
                LimitRule? existing = settings.Limits.FirstOrDefault(rule =>
                    rule.Scope == LimitScope.App && string.Equals(rule.AppKey, appKey, StringComparison.Ordinal));

                if (!enabled)
                {
                    if (existing is not null)
                    {
                        settings.Limits.Remove(existing);
                    }

                    return;
                }

                if (existing is null)
                {
                    settings.Limits.Add(new LimitRule
                    {
                        Scope = LimitScope.App,
                        AppKey = appKey,
                        DailyMinutes = minutes,
                        WarnPercent = 80,
                        Action = LimitAction.NotifyAndShield,
                        Enabled = true,
                    });
                }
                else
                {
                    existing.DailyMinutes = minutes;
                    existing.WarnPercent = 80;
                    existing.Action = LimitAction.NotifyAndShield;
                    existing.Enabled = true;
                }
            });

            Refresh();
            LimitSavedText = enabled
                ? $"Günlük {minutes} dakikalık sınır kaydedildi."
                : "Günlük sınır kaldırıldı.";
        }
        catch (Exception ex)
        {
            CrashLog.Write("apps-save-limit", ex);
        }
    }

    private void ExportCsv()
    {
        try
        {
            string path = AppServices.Export.ExportCsv(DetailDayCount);
            ExportService.RevealInExplorer(path);
            ExportStatusText = "CSV dosyası Belgeler\\WharfBeing klasörüne kaydedildi.";
        }
        catch (Exception ex)
        {
            CrashLog.Write("apps-export", ex);
            ExportStatusText = "Dışa aktarma tamamlanamadı. Lütfen tekrar dene.";
        }
    }

    // ------------------------------------------------------------------ helpers

    private (DateOnly From, DateOnly To, int Days) Range()
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        return _period switch
        {
            AppsPeriod.Today => (today, today, 1),
            AppsPeriod.ThirtyDays => (today.AddDays(-29), today, 30),
            _ => (today.AddDays(-6), today, 7),
        };
    }

    private string PeriodDescription(DateOnly from, DateOnly to) => _period switch
    {
        AppsPeriod.Today => TextFormat.DateLong(from),
        AppsPeriod.Week => $"Bu hafta · {TextFormat.Range(from, to)}",
        _ => $"Son 30 gün · {TextFormat.Range(from, to)}",
    };

    private static double NormalizeLimitMinutes(double minutes)
    {
        if (double.IsNaN(minutes) || double.IsInfinity(minutes))
        {
            return 60;
        }

        double snapped = Math.Round(minutes / LimitStep) * LimitStep;
        return Math.Clamp(snapped, LimitMinimum, LimitMaximum);
    }
}
