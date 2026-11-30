using System.IO;
using WharfBeing.Models;
using WharfBeing.Services;
using Xunit;

namespace WharfBeing.Tests;

/// <summary>
/// SQLite persistence: minute-bucket accumulation, day/app rollups, unlock counting and retention.
/// Each test gets its own temp database.
/// </summary>
public sealed class UsageRepositoryTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"wharfbeing-db-{Guid.NewGuid():N}.db");
    private readonly UsageRepository _repository;

    public UsageRepositoryTests()
    {
        _repository = new UsageRepository(_dbPath, pooling: false);
    }

    public void Dispose()
    {
        _repository.Dispose();
        foreach (string suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            string path = _dbPath + suffix;
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
                // Best effort: a lingering handle must not fail the test result.
            }
        }
    }

    private static readonly DateOnly Day1 = new(2026, 11, 20);
    private static readonly DateOnly Day2 = new(2026, 11, 21);

    [Fact]
    public void Slices_accumulate_into_the_same_minute_bucket()
    {
        _repository.AddSlices(
        [
            new UsageSlice(Day1, 540, "exe:a", 1.5),
            new UsageSlice(Day1, 540, "exe:a", 2.5),
            new UsageSlice(Day1, 540, "exe:b", 4),
        ]);

        Assert.Equal(4, _repository.SecondsByApp(Day1, Day1)["exe:a"], 3);
        Assert.Equal(4, _repository.SecondsByApp(Day1, Day1)["exe:b"], 3);
        Assert.Equal(8, _repository.SecondsPerDay(Day1, Day1)[0], 3);
    }

    [Fact]
    public void Day_and_app_rollups_group_correctly()
    {
        _repository.AddSlices(
        [
            new UsageSlice(Day1, 600, "exe:a", 60),
            new UsageSlice(Day1, 601, "exe:b", 30),
            new UsageSlice(Day2, 600, "exe:a", 120),
        ]);

        Assert.Equal(210, _repository.SecondsPerDay(Day1, Day2).Sum(), 3);
        Assert.Equal(60, _repository.SecondsByApp(Day1, Day1)["exe:a"], 3);
        Assert.DoesNotContain("exe:b", _repository.SecondsByApp(Day2, Day2).Keys);

        Dictionary<(DateOnly Day, string AppKey), double> byDayApp = _repository.SecondsByDayApp(Day1, Day2);
        Assert.Equal(120, byDayApp[(Day2, "exe:a")], 3);
        Assert.Equal(30, byDayApp[(Day1, "exe:b")], 3);
    }

    [Fact]
    public void Hourly_by_app_keeps_the_minute_of_day_bucket()
    {
        _repository.AddSlices(
        [
            new UsageSlice(Day1, 9 * 60 + 5, "exe:a", 45),
            new UsageSlice(Day1, 9 * 60 + 40, "exe:a", 15),
            new UsageSlice(Day1, 14 * 60 + 2, "exe:b", 10),
        ]);

        List<(int Hour, string AppKey, double Seconds)> rows = _repository.HourlyByApp(Day1);
        Assert.Equal(60, rows.Where(row => row.Hour == 9 && row.AppKey == "exe:a").Sum(row => row.Seconds), 3);
        Assert.Equal(10, rows.Where(row => row.Hour == 14 && row.AppKey == "exe:b").Sum(row => row.Seconds), 3);
        Assert.Equal(70, rows.Sum(row => row.Seconds), 3);
    }

    [Fact]
    public void Unlock_events_count_per_day()
    {
        var unlockAt = new DateTime(2026, 11, 20, 9, 0, 0);
        _repository.RecordEvent(UsageEventKind.Unlock, unlockAt);
        _repository.RecordEvent(UsageEventKind.Unlock, unlockAt.AddHours(1));
        _repository.RecordEvent(UsageEventKind.Unlock, unlockAt.AddDays(1));
        _repository.RecordEvent(UsageEventKind.LimitHit, unlockAt);

        Assert.Equal(2, _repository.UnlockCount(Day1));
        Assert.Equal(1, _repository.UnlockCount(Day2));
        int[] perDay = _repository.UnlockCountsPerDay(Day1, Day2);
        Assert.Equal(new[] { 2, 1 }, perDay);
        Assert.Equal(1, _repository.EventCount(Day1, Day1, UsageEventKind.LimitHit));
    }

    [Fact]
    public void App_registry_upsert_keeps_identity_and_updates_name()
    {
        _repository.UpsertApp(new AppRecord
        {
            AppKey = "exe:a",
            DisplayName = "Old Name",
            ExePath = @"C:\a.exe",
            AutoCategory = AppCategory.Other,
            FirstSeenUtc = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
            LastSeenUtc = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
        });

        _repository.UpsertApp(new AppRecord
        {
            AppKey = "exe:a",
            DisplayName = "New Name",
            ExePath = @"C:\a.exe",
            AutoCategory = AppCategory.Development,
            FirstSeenUtc = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc),
            LastSeenUtc = new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc),
        });

        AppRecord record = _repository.LoadApps()["exe:a"];
        Assert.Equal("New Name", record.DisplayName);
        Assert.Equal(AppCategory.Development, record.AutoCategory);
        Assert.Equal(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), record.FirstSeenUtc.ToUniversalTime());
    }

    [Fact]
    public void Prune_removes_only_older_days()
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        _repository.AddSlices(
        [
            new UsageSlice(today, 600, "exe:a", 60),
            new UsageSlice(today.AddDays(-400), 600, "exe:a", 60),
        ]);

        _repository.PruneOlderThan(90);

        Assert.Equal(60, _repository.SecondsPerDay(today, today)[0], 3);
        Assert.Null(_repository.FirstDayWithUsage() is { } first && first < today.AddDays(-90) ? first : null);
    }

    [Fact]
    public void ClearAllData_empties_every_table()
    {
        _repository.AddSlices([new UsageSlice(Day1, 600, "exe:a", 60)]);
        _repository.RecordEvent(UsageEventKind.Unlock, DateTime.Now);
        _repository.UpsertApp(new AppRecord
        {
            AppKey = "exe:a",
            DisplayName = "A",
            AutoCategory = AppCategory.Other,
            FirstSeenUtc = DateTime.UtcNow,
            LastSeenUtc = DateTime.UtcNow,
        });

        _repository.ClearAllData();

        Assert.Empty(_repository.LoadApps());
        Assert.Equal(0, _repository.SecondsPerDay(Day1, Day1).Sum());
        Assert.Null(_repository.FirstDayWithUsage());
    }

    [Fact]
    public void Focus_sessions_are_summed_per_day()
    {
        _repository.AddFocusSession(new FocusSession
        {
            StartUtc = new DateTime(2026, 11, 20, 9, 0, 0, DateTimeKind.Local).ToUniversalTime(),
            EndUtc = new DateTime(2026, 11, 20, 9, 25, 0, DateTimeKind.Local).ToUniversalTime(),
            PlannedMinutes = 25,
            Completed = true,
            Label = "Test",
        });

        Assert.Equal(25, _repository.FocusMinutes(Day1, Day1), 3);
        Assert.Equal(0, _repository.FocusMinutes(Day1.AddDays(-1), Day1.AddDays(-1)), 3);
        FocusSession session = Assert.Single(_repository.RecentFocusSessions(5));
        Assert.True(session.Completed);
    }
}
