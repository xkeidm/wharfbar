using System.IO;
using WharfBeing.Models;

namespace WharfBeing.Services;

/// <summary>
/// Development/demo data generator (<c>WharfBeing.exe --seed-demo</c>). Produces three weeks of
/// plausible usage so charts, reports and limits can be reviewed without waiting for real history.
/// Never runs unless the flag is passed.
/// </summary>
internal static class DemoData
{
    private sealed record DemoApp(string Key, string Name, string? Path, AppCategory Category);

    internal static void Seed(UsageRepository repository, SettingsService settings)
    {
        var apps = new List<DemoApp>
        {
            new("exe:c:\\program files\\google\\chrome\\application\\chrome.exe", "Google Chrome",
                @"C:\Program Files\Google\Chrome\Application\chrome.exe", AppCategory.Browser),
            new("exe:c:\\users\\xkeidm\\appdata\\local\\programs\\microsoft vs code\\code.exe", "Visual Studio Code",
                Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\Programs\Microsoft VS Code\Code.exe"), AppCategory.Development),
            new("exe:c:\\users\\xkeidm\\appdata\\local\\discord\\update.exe", "Discord",
                Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\Discord\Update.exe"), AppCategory.Social),
            new("exe:c:\\users\\xkeidm\\appdata\\roaming\\spotify\\spotify.exe", "Spotify",
                Environment.ExpandEnvironmentVariables(@"%APPDATA%\Spotify\Spotify.exe"), AppCategory.Entertainment),
            new("exe:c:\\program files (x86)\\steam\\steam.exe", "Steam",
                @"C:\Program Files (x86)\Steam\steam.exe", AppCategory.Gaming),
            new("exe:c:\\program files\\microsoft office\\root\\office16\\winword.exe", "Microsoft Word",
                @"C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE", AppCategory.Productivity),
            new("exe:c:\\windows\\explorer.exe", "Dosya Gezgini",
                @"C:\WINDOWS\explorer.exe", AppCategory.System),
            new("exe:c:\\users\\xkeidm\\appdata\\local\\programs\\antigravity\\antigravity.exe", "Antigravity",
                Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\Programs\Antigravity\Antigravity.exe"), AppCategory.Development),
            new("exe:c:\\users\\xkeidm\\appdata\\local\\programs\\lm studio\\lm studio.exe", "LM Studio",
                Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\Programs\LM Studio\LM Studio.exe"), AppCategory.Development),
            new("exe:c:\\users\\xkeidm\\appdata\\local\\programs\\youtube-music\\youtube-music.exe", "YouTube Music",
                Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\Programs\youtube-music\youtube-music.exe"), AppCategory.Entertainment),
            new("exe:c:\\windows\\system32\\notepad.exe", "Notepad",
                @"C:\WINDOWS\System32\notepad.exe", AppCategory.Productivity),
        };

        repository.ClearAllData();

        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        var random = new Random(20261122);
        var slices = new List<UsageSlice>(6000);

        for (int offset = -20; offset <= 0; offset++)
        {
            DateOnly day = today.AddDays(offset);
            bool weekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            int startMinute = weekend ? 10 * 60 : 8 * 60 + 30;
            int endMinute = weekend ? 24 * 60 + 45 : 23 * 60 + 30;

            // Today only has data up to now, so the dashboard looks like a live partial day.
            if (offset == 0)
            {
                DateTime clock = DateTime.Now;
                endMinute = Math.Min(endMinute, clock.Hour * 60 + clock.Minute);
            }

            double density = weekend ? 0.82 : 0.74;
            for (int minute = startMinute; minute < endMinute; minute += 5)
            {
                if (random.NextDouble() > density)
                {
                    continue;
                }

                int hour = minute / 60;
                int index = PickApp(random, apps, hour, weekend);
                if (index < 0)
                {
                    continue;
                }

                // 5-minute block with a small variance so the timeline is not perfectly blocky.
                double seconds = 300 * (0.86 + random.NextDouble() * 0.14);
                slices.Add(new UsageSlice(day, minute, apps[index].Key, seconds));
            }

            int unlocks = weekend ? 10 + random.Next(12) : 6 + random.Next(9);
            if (offset == 0)
            {
                unlocks = Math.Max(2, unlocks / 2);
            }

            for (int i = 0; i < unlocks; i++)
            {
                DateTime stamp = DateTime.Today.AddDays(offset).AddMinutes(startMinute + random.Next(Math.Max(60, endMinute - startMinute)));
                repository.RecordEvent(UsageEventKind.Unlock, stamp);
            }

            if (day.DayOfWeek is DayOfWeek.Tuesday or DayOfWeek.Thursday or DayOfWeek.Saturday)
            {
                var session = new FocusSession
                {
                    StartUtc = DateTime.Today.AddDays(offset).AddHours(10).ToUniversalTime(),
                    EndUtc = DateTime.Today.AddDays(offset).AddHours(10).AddMinutes(25).ToUniversalTime(),
                    PlannedMinutes = 25,
                    Completed = true,
                    Label = "Sabah odağı",
                };
                repository.AddFocusSession(session);
            }

            if (offset is -3 or -6 or -11)
            {
                repository.RecordEvent(UsageEventKind.LimitHit, DateTime.Today.AddDays(offset).AddHours(19));
            }
        }

        repository.AddSlices(slices);

        DateTime now = DateTime.UtcNow;
        foreach (DemoApp app in apps)
        {
            repository.UpsertApp(new AppRecord
            {
                AppKey = app.Key,
                DisplayName = app.Name,
                ExePath = File.Exists(app.Path ?? string.Empty) ? app.Path : null,
                AutoCategory = app.Category,
                FirstSeenUtc = now.AddDays(-21),
                LastSeenUtc = now,
            });
        }

        settings.Update(s =>
        {
            s.TrackingEnabled = true;
            s.DailyGoalMinutes = 420;
            s.BreakReminderEnabled = true;
            if (s.Limits.Count == 0)
            {
                s.Limits.Add(new LimitRule
                {
                    Scope = LimitScope.App,
                    AppKey = apps.First(app => app.Category == AppCategory.Social).Key,
                    DailyMinutes = 60,
                    WarnPercent = 80,
                    Action = LimitAction.NotifyAndShield,
                });
                s.Limits.Add(new LimitRule
                {
                    Scope = LimitScope.Category,
                    Category = AppCategory.Gaming,
                    DailyMinutes = 90,
                    WarnPercent = 80,
                    Action = LimitAction.Notify,
                });
            }
        });
    }

    private static int PickApp(Random random, List<DemoApp> apps, int hour, bool weekend)
    {
        // Weighted pick per day part; indices reference the demo app list above.
        (int Index, double Weight)[] weights = hour switch
        {
            >= 9 and < 12 => [(1, 0.46), (0, 0.26), (5, 0.12), (7, 0.10), (6, 0.06)],
            >= 12 and < 14 => [(0, 0.36), (2, 0.22), (3, 0.18), (1, 0.14), (10, 0.10)],
            >= 14 and < 18 => [(1, 0.42), (0, 0.20), (2, 0.16), (7, 0.12), (8, 0.10)],
            >= 18 and < 21 => weekend
                ? [(4, 0.34), (3, 0.22), (2, 0.18), (0, 0.14), (9, 0.12)]
                : [(3, 0.26), (2, 0.22), (4, 0.20), (0, 0.18), (9, 0.14)],
            >= 21 => weekend
                ? [(4, 0.32), (9, 0.24), (3, 0.22), (0, 0.12), (2, 0.10)]
                : [(3, 0.28), (4, 0.26), (0, 0.20), (9, 0.16), (2, 0.10)],
            _ => [(0, 0.4), (6, 0.2), (10, 0.2), (1, 0.2)],
        };

        double total = weights.Sum(pair => pair.Weight);
        double roll = random.NextDouble() * total;
        foreach ((int index, double weight) in weights)
        {
            roll -= weight;
            if (roll <= 0)
            {
                return index < apps.Count ? index : 0;
            }
        }

        return 0;
    }
}
