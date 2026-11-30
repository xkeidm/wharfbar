using System.IO;
using System.Text;
using System.Text.Json;
using WharfBeing.Models;

namespace WharfBeing.Services;

/// <summary>
/// Data export for the user's own records: a per-app CSV and a JSON summary. Files land in
/// Documents\WharfBeing and nothing leaves the machine.
/// </summary>
internal sealed class ExportService
{
    private readonly UsageAggregator _aggregator;
    private readonly SettingsService _settings;

    internal ExportService(UsageAggregator aggregator, SettingsService settings)
    {
        _aggregator = aggregator;
        _settings = settings;
    }

    internal static string ExportDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "WharfBeing");

    internal string ExportCsv(int days = 30)
    {
        DateOnly to = DateOnly.FromDateTime(DateTime.Now);
        DateOnly from = to.AddDays(-(Math.Clamp(days, 1, 365) - 1));
        IReadOnlyList<AppUsageItem> apps = _aggregator.GetApps(from, to);

        Directory.CreateDirectory(ExportDirectory);
        string path = Path.Combine(ExportDirectory, $"wharfbeing-uygulamalar-{DateTime.Now:yyyyMMdd-HHmm}.csv");
        var sb = new StringBuilder();
        sb.AppendLine("tarih;uygulama;kategori;sure_dk;sure_sn;yuzde");
        for (int i = 0; i < apps.Count; i++)
        {
            AppUsageItem app = apps[i];
            for (int d = 0; d < app.DailySeconds.Count; d++)
            {
                double seconds = app.DailySeconds[d];
                if (seconds < 1)
                {
                    continue;
                }

                DateOnly day = from.AddDays(d);
                sb.Append(day.ToString("yyyy-MM-dd")).Append(';')
                    .Append(Escape(app.DisplayName)).Append(';')
                    .Append(CategoryInfo.Name(app.Category)).Append(';')
                    .Append((seconds / 60d).ToString("0.0", TextFormat.Tr)).Append(';')
                    .Append((long)Math.Round(seconds)).Append(';')
                    .Append(app.SharePercent.ToString("0.0", TextFormat.Tr)).AppendLine();
            }
        }

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return path;
    }

    internal string ExportSummaryJson()
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        TodaySnapshot snapshot = _aggregator.GetToday();
        WeekReport week = _aggregator.GetWeek(today);

        var payload = new
        {
            exportedAtUtc = DateTime.UtcNow,
            app = "WharfBeing",
            version = AppInfo.Version,
            today = new
            {
                date = today.ToString("yyyy-MM-dd"),
                totalMinutes = Math.Round(snapshot.TotalSeconds / 60d, 1),
                unlocks = snapshot.UnlockCount,
                goalMinutes = snapshot.GoalMinutes,
                focusMinutes = snapshot.FocusMinutesToday,
                apps = snapshot.TopApps.Take(25).Select(app => new
                {
                    name = app.DisplayName,
                    category = CategoryInfo.Name(app.Category),
                    minutes = Math.Round(app.Seconds / 60d, 1),
                    sharePercent = Math.Round(app.SharePercent, 1),
                }),
                categories = snapshot.Categories.Select(category => new
                {
                    name = CategoryInfo.Name(category.Category),
                    minutes = Math.Round(category.Seconds / 60d, 1),
                    sharePercent = Math.Round(category.SharePercent, 1),
                }),
            },
            week = new
            {
                start = week.Start.ToString("yyyy-MM-dd"),
                end = week.End.ToString("yyyy-MM-dd"),
                totalMinutes = Math.Round(week.TotalSeconds / 60d, 1),
                dailyAverageMinutes = Math.Round(week.DailyAverageSeconds / 60d, 1),
                previousTotalMinutes = Math.Round(week.PreviousTotalSeconds / 60d, 1),
                unlocks = week.UnlockCount,
                goalMetDays = week.GoalMetDays,
                days = week.Days.Select(day => new
                {
                    date = day.Day.ToString("yyyy-MM-dd"),
                    minutes = Math.Round(day.TotalSeconds / 60d, 1),
                    unlocks = day.UnlockCount,
                }),
            },
            settings = new
            {
                dailyGoalMinutes = _settings.Current.DailyGoalMinutes,
                limitCount = _settings.Current.Limits.Count,
            },
        };

        Directory.CreateDirectory(ExportDirectory);
        string path = Path.Combine(ExportDirectory, $"wharfbeing-ozet-{DateTime.Now:yyyyMMdd-HHmm}.json");
        File.WriteAllText(
            path,
            JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(false));
        return path;
    }

    internal static void RevealInExplorer(string path)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            CrashLog.Write("export-reveal", ex);
        }
    }

    private static string Escape(string value) => value.Replace(';', ',').Replace('\n', ' ').Replace('\r', ' ');
}

/// <summary>Assembly metadata for the About page / exports.</summary>
internal static class AppInfo
{
    internal static string Version { get; } = typeof(AppInfo).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";

    internal static string DisplayVersion
    {
        get
        {
            string? informational = typeof(AppInfo).Assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
                .FirstOrDefault()?.InformationalVersion;
            return string.IsNullOrWhiteSpace(informational) ? Version : informational;
        }
    }
}
