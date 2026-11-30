using WharfBeing.Models;

namespace WharfBeing.Services;

/// <summary>
/// Turns raw slices into the read models every page binds to: today, day summaries, weekly report,
/// app lists and detail, category totals, streaks and generated insights. All aggregation happens
/// here so the UI and the limits engine see exactly the same numbers.
/// </summary>
internal sealed class UsageAggregator
{
    private readonly UsageRepository _repository;
    private readonly SettingsService _settings;
    private readonly AppIconService _icons;
    private readonly CategoryCatalog _catalog;

    internal UsageAggregator(
        UsageRepository repository,
        SettingsService settings,
        AppIconService icons,
        CategoryCatalog catalog)
    {
        _repository = repository;
        _settings = settings;
        _icons = icons;
        _catalog = catalog;
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    // ---------------------------------------------------------------- today

    internal TodaySnapshot GetToday()
    {
        SettingsModel settings = _settings.Current;
        DateOnly today = Today;
        Dictionary<string, AppRecord> registry = _repository.LoadApps();
        Dictionary<string, double> secondsByApp = _repository.SecondsByApp(today, today);
        List<(int Hour, string AppKey, double Seconds)> hourly = _repository.HourlyByApp(today);
        double total = secondsByApp.Values.Sum();

        DateOnly yesterday = today.AddDays(-1);
        double yesterdayTotal = _repository.SecondsPerDay(yesterday, yesterday).Sum();

        DateOnly weekStart = today.AddDays(-7);
        double[] lastWeek = _repository.SecondsPerDay(weekStart, yesterday);
        double weekAverage = lastWeek.Length == 0 ? 0 : lastWeek.Where(v => v > 0.5).DefaultIfEmpty(0).Average();

        IReadOnlyList<AppUsageItem> apps = Materialize(secondsByApp, registry, today, today, previousRangeLength: 1, previousByApp: _repository.SecondsByApp(yesterday, yesterday));
        List<CategoryTotal> categories = BuildCategoryTotals(secondsByApp, registry, total);

        var snapshot = new TodaySnapshot
        {
            Day = today,
            TotalSeconds = total,
            UnlockCount = _repository.UnlockCount(today),
            GoalMinutes = settings.DailyGoalMinutes,
            YesterdaySeconds = yesterdayTotal,
            WeekAverageSeconds = double.IsNaN(weekAverage) ? 0 : weekAverage,
            TopApps = apps,
            Categories = categories,
            HourlyByCategory = BuildHourlyPoints(hourly, registry),
            HourlyTotals = BuildHourlyTotals(hourly),
            FocusMinutesToday = (int)Math.Round(_repository.FocusMinutes(today, today)),
            LimitHitCount = _repository.EventCount(today, today, UsageEventKind.LimitHit),
            GoalStreakDays = ComputeGoalStreak(settings.DailyGoalMinutes),
        };

        snapshot.Insights = BuildTodayInsights(snapshot, settings);
        return snapshot;
    }

    // ---------------------------------------------------------------- ranges

    /// <summary>All apps recorded in [from, to], sorted by seconds, with sparkline and trend.</summary>
    internal IReadOnlyList<AppUsageItem> GetApps(DateOnly from, DateOnly to, string? search = null, AppCategory? categoryFilter = null)
    {
        Dictionary<string, AppRecord> registry = _repository.LoadApps();
        Dictionary<string, double> secondsByApp = _repository.SecondsByApp(from, to);
        double total = secondsByApp.Values.Sum();
        int length = to.DayNumber - from.DayNumber + 1;
        DateOnly previousTo = from.AddDays(-1);
        DateOnly previousFrom = previousTo.AddDays(-(length - 1));
        Dictionary<string, double> previousByApp = _repository.SecondsByApp(previousFrom, previousTo);

        IReadOnlyList<AppUsageItem> items = Materialize(secondsByApp, registry, from, to, length, previousByApp);

        IEnumerable<AppUsageItem> filtered = items;
        if (!string.IsNullOrWhiteSpace(search))
        {
            string needle = search.Trim();
            filtered = filtered.Where(item =>
                item.DisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                (item.ExePath?.Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        if (categoryFilter is { } category)
        {
            filtered = filtered.Where(item => item.Category == category);
        }

        List<AppUsageItem> result = filtered.ToList();
        foreach (AppUsageItem item in result)
        {
            item.SharePercent = total <= 0 ? 0 : item.Seconds / total * 100d;
        }

        return result;
    }

    internal IReadOnlyList<AppUsageItem> GetTopApps(DateOnly from, DateOnly to, int count)
        => GetApps(from, to).Take(count).ToList();

    /// <summary>App picker source: everything ever recorded, best-known display name first.</summary>
    internal IReadOnlyList<AppRecord> GetKnownApps()
    {
        Dictionary<string, AppRecord> registry = _repository.LoadApps();
        Dictionary<string, double> last30 = _repository.SecondsByApp(Today.AddDays(-29), Today);
        return registry.Values
            .Where(record => record.AppKey != SpecialApps.None)
            .OrderByDescending(record => last30.GetValueOrDefault(record.AppKey))
            .ThenBy(record => record.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    internal AppDetail? GetAppDetail(string appKey, int days = 30)
    {
        SettingsModel settings = _settings.Current;
        DateOnly to = Today;
        DateOnly from = to.AddDays(-(Math.Clamp(days, 1, 365) - 1));
        Dictionary<string, AppRecord> registry = _repository.LoadApps();
        Dictionary<(DateOnly Day, string AppKey), double> byDayApp = _repository.SecondsByDayApp(from, to);

        var daily = new double[to.DayNumber - from.DayNumber + 1];
        double total = 0;
        int activeDays = 0;
        DateOnly peakDay = from;
        double peak = 0;
        for (int i = 0; i < daily.Length; i++)
        {
            DateOnly day = from.AddDays(i);
            double seconds = byDayApp.GetValueOrDefault((day, appKey));
            daily[i] = seconds;
            total += seconds;
            if (seconds > 0.5)
            {
                activeDays++;
                if (seconds > peak)
                {
                    peak = seconds;
                    peakDay = day;
                }
            }
        }

        if (!registry.TryGetValue(appKey, out AppRecord? record))
        {
            return null;
        }

        AppCategory category = _catalog.Resolve(appKey, record.DisplayName, record.ExePath, record.AutoCategory);
        var detail = new AppDetail
        {
            AppKey = appKey,
            DisplayName = record.DisplayName,
            ExePath = record.ExePath,
            Category = category,
            Icon = string.IsNullOrEmpty(record.ExePath) ? _icons.GetSpecialIcon(appKey) : _icons.GetIcon(record.ExePath, category),
            IsExcluded = settings.ExcludedApps.Contains(appKey),
            LimitMinutes = FindAppLimitMinutes(settings, appKey),
            TodaySeconds = byDayApp.GetValueOrDefault((Today, appKey)),
            WeekSeconds = byDayApp
                .Where(pair => pair.Key.AppKey == appKey && pair.Key.Day >= Today.AddDays(-6))
                .Sum(pair => pair.Value),
            TotalSeconds = total,
            AveragePerActiveDaySeconds = activeDays == 0 ? 0 : total / activeDays,
            PeakDay = peakDay,
            PeakDaySeconds = peak,
            DailySeconds = daily,
            Days = Enumerable.Range(0, daily.Length).Select(from.AddDays).ToList(),
        };

        return detail;
    }

    internal IReadOnlyList<DaySummary> GetDays(DateOnly from, DateOnly to)
    {
        SettingsModel settings = _settings.Current;
        int length = to.DayNumber - from.DayNumber + 1;
        Dictionary<string, AppRecord> registry = _repository.LoadApps();
        Dictionary<(DateOnly Day, string AppKey), double> byDayApp = _repository.SecondsByDayApp(from, to);
        Dictionary<(DateOnly Day, int Hour), double> byDayHour = _repository.HourlyByDay(from, to);
        int[] unlocks = _repository.UnlockCountsPerDay(from, to);

        var result = new List<DaySummary>(Math.Max(length, 0));
        for (int i = 0; i < length; i++)
        {
            DateOnly day = from.AddDays(i);
            Dictionary<string, double> apps = [];
            foreach (((DateOnly d, string appKey), double seconds) in byDayApp)
            {
                if (d == day)
                {
                    apps[appKey] = seconds;
                }
            }

            double total = apps.Values.Sum();
            var item = new DaySummary
            {
                Day = day,
                TotalSeconds = total,
                UnlockCount = i < unlocks.Length ? unlocks[i] : 0,
                GoalMinutes = settings.DailyGoalMinutes,
                TopApps = Materialize(apps, registry, day, day, 1, new Dictionary<string, double>()).Take(3).ToList(),
                Categories = BuildCategoryTotals(apps, registry, total),
                HourlyTotals = BuildHourlyTotalsFromDay(byDayHour, day),
            };
            result.Add(item);
        }

        return result;
    }

    internal DaySummary GetDay(DateOnly day) => GetDays(day, day)[0];

    // ---------------------------------------------------------------- weekly

    internal WeekReport GetWeek(DateOnly anyDay)
    {
        SettingsModel settings = _settings.Current;
        DateOnly start = StartOfWeek(anyDay, settings.FirstDayOfWeek);
        DateOnly end = start.AddDays(6);
        IReadOnlyList<DaySummary> days = GetDays(start, end);
        Dictionary<string, AppRecord> registry = _repository.LoadApps();

        DateOnly prevStart = start.AddDays(-7);
        DateOnly prevEnd = start.AddDays(-1);
        Dictionary<string, double> weekByApp = _repository.SecondsByApp(start, end);
        Dictionary<string, double> prevByApp = _repository.SecondsByApp(prevStart, prevEnd);
        double total = weekByApp.Values.Sum();
        double prevTotal = prevByApp.Values.Sum();

        var report = new WeekReport
        {
            Start = start,
            End = end,
            Days = days,
            TotalSeconds = total,
            PreviousTotalSeconds = prevTotal,
            DailyAverageSeconds = total / 7d,
            ActiveDayAverageSeconds = days.Count(d => d.TotalSeconds > 0.5) == 0
                ? 0
                : days.Where(d => d.TotalSeconds > 0.5).Average(d => d.TotalSeconds),
            UnlockCount = days.Sum(d => d.UnlockCount),
            PreviousUnlockCount = _repository.UnlockCountsPerDay(prevStart, prevEnd).Sum(),
            Categories = BuildCategoryTotals(weekByApp, registry, total),
            PreviousCategories = BuildCategoryTotals(prevByApp, registry, prevTotal),
            TopApps = GetTopApps(start, end, 8),
            FocusMinutes = (int)Math.Round(_repository.FocusMinutes(start, end)),
            GoalMetDays = days.Count(d => d.TotalSeconds > 0.5 && d.GoalMet),
        };

        FillWeekHeatmap(report);
        report.Insights = BuildWeekInsights(report, settings);
        return report;
    }

    internal static DateOnly StartOfWeek(DateOnly day, int firstDayOfWeek)
    {
        // TimeOnly-free ISO week math: .NET DayOfWeek is Sunday=0; normalise to Monday=0.
        int iso = ((int)day.DayOfWeek + 6) % 7;
        int offset = firstDayOfWeek == 7 ? (iso + 1) % 7 : iso;
        return day.AddDays(-offset);
    }

    private void FillWeekHeatmap(WeekReport report)
    {
        Dictionary<(DateOnly Day, int Hour), double> byDayHour = _repository.HourlyByDay(report.Start, report.End);
        var heatmap = new double[7 * 24];
        double max = 0;
        var hourTotals = new double[24];
        for (int d = 0; d < 7; d++)
        {
            DateOnly day = report.Start.AddDays(d);
            for (int h = 0; h < 24; h++)
            {
                double seconds = byDayHour.GetValueOrDefault((day, h));
                heatmap[d * 24 + h] = seconds;
                hourTotals[h] += seconds;
                if (seconds > max)
                {
                    max = seconds;
                }
            }
        }

        report.Heatmap = heatmap;
        report.HeatmapMax = max;

        int busiestHour = 0;
        for (int h = 1; h < 24; h++)
        {
            if (hourTotals[h] > hourTotals[busiestHour])
            {
                busiestHour = h;
            }
        }

        report.BusiestHour = busiestHour;
        report.BusiestHourSeconds = hourTotals[busiestHour];

        DaySummary? busiest = report.Days.OrderByDescending(d => d.TotalSeconds).FirstOrDefault();
        DaySummary? best = report.Days.Where(d => d.TotalSeconds > 0.5).OrderBy(d => d.TotalSeconds).FirstOrDefault();
        if (busiest is not null)
        {
            report.BusiestDay = busiest.Day;
            report.BusiestDaySeconds = busiest.TotalSeconds;
        }

        if (best is not null)
        {
            report.BestDay = best.Day;
            report.BestDaySeconds = best.TotalSeconds;
        }
    }

    // ---------------------------------------------------------------- helpers

    private IReadOnlyList<AppUsageItem> Materialize(
        Dictionary<string, double> secondsByApp,
        Dictionary<string, AppRecord> registry,
        DateOnly from,
        DateOnly to,
        int previousRangeLength,
        Dictionary<string, double> previousByApp)
    {
        SettingsModel settings = _settings.Current;
        int length = Math.Max(1, to.DayNumber - from.DayNumber + 1);
        Dictionary<(DateOnly Day, string AppKey), double> byDay = length is > 1 and <= 31
            ? _repository.SecondsByDayApp(from, to)
            : [];

        double total = secondsByApp.Values.Sum();
        var items = new List<AppUsageItem>(secondsByApp.Count);
        foreach ((string appKey, double seconds) in secondsByApp.OrderByDescending(pair => pair.Value))
        {
            registry.TryGetValue(appKey, out AppRecord? record);
            string displayName = CleanDisplayName(record?.DisplayName) ?? FriendlyName(appKey);
            AppCategory category = record is null
                ? (IsSystemPseudo(appKey) ? AppCategory.System : CategoryCatalog.AutoDetect(null, displayName))
                : _catalog.Resolve(appKey, record.DisplayName, record.ExePath, record.AutoCategory);

            var daily = new double[length];
            for (int i = 0; i < length; i++)
            {
                daily[i] = byDay.GetValueOrDefault((from.AddDays(i), appKey));
            }

            items.Add(new AppUsageItem
            {
                AppKey = appKey,
                DisplayName = displayName,
                ExePath = record?.ExePath,
                Category = category,
                Seconds = seconds,
                SharePercent = total <= 0 ? 0 : seconds / total * 100d,
                LimitMinutes = FindAppLimitMinutes(settings, appKey),
                IsExcluded = settings.ExcludedApps.Contains(appKey),
                Icon = string.IsNullOrEmpty(record?.ExePath) ? _icons.GetSpecialIcon(appKey) : _icons.GetIcon(record.ExePath, category),
                DailySeconds = daily,
                PreviousSeconds = previousByApp.GetValueOrDefault(appKey),
            });
        }

        return items;
    }

    private int? FindAppLimitMinutes(SettingsModel settings, string appKey)
    {
        foreach (LimitRule rule in settings.Limits)
        {
            if (rule.Enabled && rule.Scope == LimitScope.App && string.Equals(rule.AppKey, appKey, StringComparison.Ordinal))
            {
                return rule.DailyMinutes;
            }
        }

        return null;
    }

    private List<CategoryTotal> BuildCategoryTotals(
        Dictionary<string, double> secondsByApp,
        Dictionary<string, AppRecord> registry,
        double total)
    {
        var buckets = new Dictionary<AppCategory, double>();
        foreach ((string appKey, double seconds) in secondsByApp)
        {
            registry.TryGetValue(appKey, out AppRecord? record);
            AppCategory category = record is null
                ? (IsSystemPseudo(appKey) ? AppCategory.System : CategoryCatalog.AutoDetect(null, appKey))
                : _catalog.Resolve(appKey, record.DisplayName, record.ExePath, record.AutoCategory);

            buckets[category] = buckets.GetValueOrDefault(category) + seconds;
        }

        return buckets
            .Where(pair => pair.Value > 0.5)
            .OrderByDescending(pair => pair.Value)
            .Select(pair => new CategoryTotal(pair.Key, pair.Value, total <= 0 ? 0 : pair.Value / total * 100d))
            .ToList();
    }

    private List<HourlyPoint> BuildHourlyPoints(
        List<(int Hour, string AppKey, double Seconds)> hourly,
        Dictionary<string, AppRecord> registry)
    {
        SettingsModel settings = _settings.Current;
        var buckets = new Dictionary<(int Hour, AppCategory Category), double>();
        foreach ((int hour, string appKey, double seconds) in hourly)
        {
            registry.TryGetValue(appKey, out AppRecord? record);
            AppCategory category = record is null
                ? (IsSystemPseudo(appKey) ? AppCategory.System : CategoryCatalog.AutoDetect(null, appKey))
                : _catalog.Resolve(appKey, record.DisplayName, record.ExePath, record.AutoCategory);
            _ = settings;
            var key = (hour, category);
            buckets[key] = buckets.GetValueOrDefault(key) + seconds;
        }

        return buckets
            .Where(pair => pair.Value > 0.5)
            .OrderBy(pair => pair.Key.Hour)
            .ThenBy(pair => pair.Key.Category)
            .Select(pair => new HourlyPoint(pair.Key.Hour, pair.Key.Category, pair.Value))
            .ToList();
    }

    private static double[] BuildHourlyTotals(List<(int Hour, string AppKey, double Seconds)> hourly)
    {
        var totals = new double[24];
        foreach ((int hour, _, double seconds) in hourly)
        {
            if (hour is >= 0 and < 24)
            {
                totals[hour] += seconds;
            }
        }

        return totals;
    }

    private static double[] BuildHourlyTotalsFromDay(Dictionary<(DateOnly Day, int Hour), double> byDayHour, DateOnly day)
    {
        var totals = new double[24];
        foreach (((DateOnly d, int hour), double seconds) in byDayHour)
        {
            if (d == day && hour is >= 0 and < 24)
            {
                totals[hour] += seconds;
            }
        }

        return totals;
    }

    private static readonly Dictionary<string, string> KnownAppNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mspaint"] = "Paint",
        ["notepad"] = "Notepad",
        ["calc"] = "Hesap Makinesi",
        ["taskmgr"] = "Görev Yöneticisi",
        ["snippingtool"] = "Ekran Alıntısı Aracı",
        ["systemsettings"] = "Ayarlar",
        ["control"] = "Denetim Masası",
        ["explorer"] = "Dosya Gezgini",
    };

    /// <summary>Trims ".exe" and maps the most common Windows processes to readable names.</summary>
    internal static string? CleanDisplayName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return name;
        }

        string value = name.Trim();
        if (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            value = value[..^4];
        }

        return KnownAppNames.TryGetValue(value, out string? known) ? known : value;
    }

    private static bool IsSystemPseudo(string appKey)
        => appKey is SpecialApps.Desktop or SpecialApps.Shell;

    internal static string FriendlyName(string appKey)
    {
        if (appKey == SpecialApps.Desktop)
        {
            return "Masaüstü";
        }

        if (appKey == SpecialApps.Shell)
        {
            return "Windows";
        }

        string value = appKey.StartsWith("exe:", StringComparison.Ordinal) ? appKey[4..] : appKey;
        value = value.Replace("name:", string.Empty, StringComparison.Ordinal);
        int slash = value.LastIndexOfAny(['\\', '/']);
        if (slash >= 0 && slash < value.Length - 1)
        {
            value = value[(slash + 1)..];
        }

        if (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            value = value[..^4];
        }

        return string.IsNullOrWhiteSpace(value) ? "Bilinmeyen uygulama" : value;
    }

    private int ComputeGoalStreak(int goalMinutes)
    {
        if (goalMinutes <= 0)
        {
            return 0;
        }

        DateOnly today = Today;
        double[] lastSixty = _repository.SecondsPerDay(today.AddDays(-60), today);

        // Today only breaks the streak once it is already over the goal; before that it is pending.
        double todaySeconds = lastSixty.Length > 0 ? lastSixty[^1] : 0;
        if (todaySeconds > goalMinutes * 60d)
        {
            return 0;
        }

        int streak = 0;
        for (int i = lastSixty.Length - 2; i >= 0; i--)
        {
            double seconds = lastSixty[i];
            if (seconds <= 0.5)
            {
                break;
            }

            if (seconds <= goalMinutes * 60d)
            {
                streak++;
            }
            else
            {
                break;
            }
        }

        return streak + (todaySeconds > 0.5 ? 1 : 0);
    }

    // ---------------------------------------------------------------- insights

    private static IReadOnlyList<InsightItem> BuildTodayInsights(TodaySnapshot snapshot, SettingsModel settings)
    {
        var insights = new List<InsightItem>();
        if (snapshot.TotalSeconds < 60)
        {
            insights.Add(new InsightItem(
                "Gün daha yeni başladı",
                "Bugünün ilk dakikaları kaydediliyor. Biraz kullandıktan sonra burada kişisel içgörüler göreceksin.",
                "Sparkle24",
                InsightTone.Neutral));
            return insights;
        }

        // Goal progress is the headline number.
        if (settings.DailyGoalMinutes > 0)
        {
            double goalSeconds = settings.DailyGoalMinutes * 60d;
            double remaining = goalSeconds - snapshot.TotalSeconds;
            if (remaining >= 0)
            {
                insights.Add(new InsightItem(
                    "Hedefe doğru",
                    $"Günlük hedefinin %{Math.Min(100, (int)(snapshot.TotalSeconds / goalSeconds * 100))} kadarını kullandın. Kalan süre: {TextFormat.Duration(remaining)}.",
                    "Target24",
                    remaining < goalSeconds * 0.15 ? InsightTone.Warning : InsightTone.Positive,
                    TextFormat.Duration(remaining)));
            }
            else
            {
                insights.Add(new InsightItem(
                    "Hedef aşıldı",
                    $"Bugün hedefini {TextFormat.Duration(-remaining)} aştın. Kısa bir mola iyi gelebilir.",
                    "Warning24",
                    InsightTone.Critical,
                    "+" + TextFormat.Duration(-remaining)));
            }
        }

        if (snapshot.YesterdaySeconds > 60 && Math.Abs(snapshot.TrendPercentVsYesterday) >= 3)
        {
            bool more = snapshot.TrendPercentVsYesterday > 0;
            insights.Add(new InsightItem(
                more ? "Dünden fazla" : "Dünden az",
                more
                    ? $"Düne göre %{Math.Abs(snapshot.TrendPercentVsYesterday):0} daha fazla ekran süresi biriktirdin ({TextFormat.Duration(snapshot.YesterdaySeconds)} → {TextFormat.Duration(snapshot.TotalSeconds)})."
                    : $"Düne göre %{Math.Abs(snapshot.TrendPercentVsYesterday):0} daha az ekran süresi. Bu gidişatı koru.",
                more ? "ArrowTrending24" : "ArrowTrendingDown24",
                more ? InsightTone.Warning : InsightTone.Positive,
                TextFormat.TrendWithArrow(snapshot.TrendPercentVsYesterday)));
        }

        AppUsageItem? top = snapshot.TopApps.FirstOrDefault();
        if (top is not null && top.SharePercent >= 25)
        {
            insights.Add(new InsightItem(
                "Zamanın çoğu tek uygulamada",
                $"{top.DisplayName}, bugünün %{top.SharePercent:0} kadarını aldı ({TextFormat.Duration(top.Seconds)}). Sınır koymak isteyebilirsin.",
                "DataPie24",
                top.SharePercent >= 50 ? InsightTone.Warning : InsightTone.Neutral,
                TextFormat.Duration(top.Seconds)));
        }

        if (snapshot.GoalStreakDays >= 2)
        {
            insights.Add(new InsightItem(
                "Seri devam ediyor",
                $"{snapshot.GoalStreakDays} gündür günlük hedefinin altında kalıyorsun. Bu seriyi bozmamaya çalış.",
                "Fire24",
                InsightTone.Positive,
                $"{snapshot.GoalStreakDays} gün"));
        }

        if (snapshot.LimitHitCount > 0)
        {
            insights.Add(new InsightItem(
                "Sınırına takıldın",
                $"Bugün {snapshot.LimitHitCount} kez günlük sınıra ulaştın. Sınırları ya da molaları gözden geçirebilirsin.",
                "Shield24",
                InsightTone.Warning));
        }

        return insights;
    }

    private static IReadOnlyList<InsightItem> BuildWeekInsights(WeekReport report, SettingsModel settings)
    {
        var insights = new List<InsightItem>();
        if (report.TotalSeconds < 60)
        {
            insights.Add(new InsightItem(
                "Bu hafta kayıt yok",
                "Hafta ilerledikçe günlük karşılaştırmalar burada görünecek.",
                "CalendarLtr24",
                InsightTone.Neutral));
            return insights;
        }

        if (report.PreviousTotalSeconds > 60)
        {
            bool more = report.TrendPercent > 0;
            insights.Add(new InsightItem(
                more ? "Geçen haftadan yoğun" : "Geçen haftadan sakin",
                $"Bu hafta geçen haftaya göre %{Math.Abs(report.TrendPercent):0} {(more ? "daha fazla" : "daha az")} ekran süresi. Toplam {TextFormat.Duration(report.TotalSeconds)}.",
                more ? "ArrowTrending24" : "ArrowTrendingDown24",
                more ? (Math.Abs(report.TrendPercent) > 20 ? InsightTone.Warning : InsightTone.Neutral) : InsightTone.Positive,
                TextFormat.TrendWithArrow(report.TrendPercent)));
        }

        if (report.BusiestDaySeconds > 0)
        {
            insights.Add(new InsightItem(
                "En yoğun gün",
                $"{TextFormat.DayName(report.BusiestDay)} en çok ekran başında kaldığın gün oldu: {TextFormat.Duration(report.BusiestDaySeconds)}.",
                "CalendarLtr24",
                InsightTone.Neutral,
                TextFormat.Duration(report.BusiestDaySeconds)));
        }

        if (report.BusiestHourSeconds > 60)
        {
            insights.Add(new InsightItem(
                "Yoğun saat aralığı",
                $"En çok {TextFormat.HourLabel(report.BusiestHour)} civarında aktifsin. {TextFormat.HourLabel((report.BusiestHour + 2) % 24)} sonrası mola planlayabilirsin.",
                "Clock24",
                InsightTone.Neutral));
        }

        if (settings.DailyGoalMinutes > 0)
        {
            insights.Add(new InsightItem(
                "Hedef tutan günler",
                $"Haftanın {report.GoalMetDays} gününde günlük hedefin altında kaldın ({settings.DailyGoalMinutes} dk).",
                "Target24",
                report.GoalMetDays >= 4 ? InsightTone.Positive : InsightTone.Neutral,
                $"{report.GoalMetDays}/7"));
        }

        CategoryTotal? topCategory = report.Categories.FirstOrDefault();
        if (topCategory is not null && report.TotalSeconds > 0)
        {
            insights.Add(new InsightItem(
                "Baskın kategori",
                $"Haftanın %{topCategory.SharePercent:0}'i {CategoryInfo.Name(topCategory.Category).ToLower(TextFormat.Tr)} kategorisinde geçti.",
                CategoryInfo.Symbol(topCategory.Category),
                topCategory.SharePercent >= 50 ? InsightTone.Warning : InsightTone.Neutral,
                $"%{topCategory.SharePercent:0}"));
        }

        if (report.FocusMinutes > 0)
        {
            insights.Add(new InsightItem(
                "Odak süresi",
                $"Bu hafta {TextFormat.Duration(report.FocusMinutes * 60d)} odak seansı tamamladın.",
                "Timer24",
                InsightTone.Positive));
        }

        return insights;
    }
}
