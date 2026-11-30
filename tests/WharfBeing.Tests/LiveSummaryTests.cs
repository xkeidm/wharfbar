using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using WharfBeing.Models;
using WharfBeing.Services;
using Xunit;

namespace WharfBeing.Tests;

/// <summary>
/// The WharfBar bridge (summary.json, schema v1): documented field names and types, rounding /
/// clamping, top-app ordering + truncation, the UTC timestamp shape and the atomic file write.
/// The builder and serializer are pure, so no AppServices static is needed here.
/// </summary>
public sealed class LiveSummaryTests : IDisposable
{
    private static readonly DateTime FixedUtc = new(2026, 11, 26, 20, 12, 0, DateTimeKind.Utc);

    private readonly string _tempDirectory =
        Path.Combine(Path.GetTempPath(), "wharfbeing-summary-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDirectory))
            {
                Directory.Delete(_tempDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort: a lingering handle must not fail the test result.
        }
    }

    [Fact]
    public void Json_uses_the_documented_field_names_and_values()
    {
        LiveSummary summary = BuildSummary(
            totalSeconds: 8172,
            goalMinutes: 480,
            focusMinutesToday: 25,
            limitHitCount: 0,
            trackingEnabled: true,
            apps: [("Visual Studio Code", 3601), ("Zen", 902)]);

        string json = LiveSummaryJson.Serialize(summary);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        string[] expectedNames =
        [
            "schemaVersion", "updatedUtc", "todaySeconds", "goalMinutes",
            "focusMinutesToday", "limitHitCount", "trackingEnabled", "topApps",
        ];
        Assert.Equal(expectedNames.Length, root.EnumerateObject().Count());
        Assert.Equal(
            expectedNames.OrderBy(name => name, StringComparer.Ordinal),
            root.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));

        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("2026-11-26T20:12:00Z", root.GetProperty("updatedUtc").GetString());
        Assert.Equal(8172, root.GetProperty("todaySeconds").GetInt32());
        Assert.Equal(480, root.GetProperty("goalMinutes").GetInt32());
        Assert.Equal(25, root.GetProperty("focusMinutesToday").GetInt32());
        Assert.Equal(0, root.GetProperty("limitHitCount").GetInt32());
        Assert.True(root.GetProperty("trackingEnabled").GetBoolean());

        JsonElement topApps = root.GetProperty("topApps");
        Assert.Equal(JsonValueKind.Array, topApps.ValueKind);
        Assert.Equal(2, topApps.GetArrayLength());

        JsonElement first = topApps[0];
        Assert.Equal(
            new[] { "name", "seconds" }.OrderBy(name => name, StringComparer.Ordinal),
            first.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal("Visual Studio Code", first.GetProperty("name").GetString());
        Assert.Equal(3601, first.GetProperty("seconds").GetInt32());
        Assert.Equal("Zen", topApps[1].GetProperty("name").GetString());
        Assert.Equal(902, topApps[1].GetProperty("seconds").GetInt32());
    }

    [Theory]
    [InlineData(8171.6, 8172)]
    [InlineData(0.4, 0)]
    [InlineData(-12, 0)]
    [InlineData(0.5, 1)]
    [InlineData(2.5, 3)]
    [InlineData(59.49, 59)]
    public void Seconds_are_rounded_to_the_nearest_whole_second(double source, int expected)
    {
        LiveSummary summary = BuildSummary(totalSeconds: source);
        Assert.Equal(expected, summary.TodaySeconds);
    }

    [Fact]
    public void Seconds_are_clamped_at_zero_and_capped_at_seven_days()
    {
        Assert.Equal(0, LiveSummary.ToWholeSeconds(double.NaN));
        Assert.Equal(0, LiveSummary.ToWholeSeconds(double.NegativeInfinity));
        Assert.Equal(0, LiveSummary.ToWholeSeconds(double.PositiveInfinity));
        Assert.Equal(LiveSummary.MaxSeconds, LiveSummary.ToWholeSeconds(LiveSummary.MaxSeconds));
        Assert.Equal(LiveSummary.MaxSeconds, LiveSummary.ToWholeSeconds(LiveSummary.MaxSeconds + 12_345));
    }

    [Fact]
    public void Top_apps_are_sorted_limited_truncated_and_skip_empty_names()
    {
        string longName = new('x', 70);
        LiveSummary summary = BuildSummary(apps:
        [
            ("  Visual Studio Code  ", 3601),
            ("Zen", 902),
            ("   ", 9000), // empty after trimming: skipped, never takes a slot
            (longName, 1200),
            ("Slack", 500),
            ("Terminal", 400),
        ]);

        Assert.Equal(LiveSummary.MaxTopApps, summary.TopApps.Count);
        Assert.Equal("Visual Studio Code", summary.TopApps[0].Name);
        Assert.Equal(3601, summary.TopApps[0].Seconds);
        Assert.Equal(longName[..LiveSummary.MaxAppNameLength], summary.TopApps[1].Name);
        Assert.Equal(1200, summary.TopApps[1].Seconds);
        Assert.Equal("Zen", summary.TopApps[2].Name);

        Assert.All(summary.TopApps, app => Assert.True(app.Name.Length is > 0 and <= LiveSummary.MaxAppNameLength));
        Assert.DoesNotContain(summary.TopApps, app => app.Name != app.Name.Trim());
    }

    [Fact]
    public void Empty_app_list_serializes_as_an_empty_array()
    {
        LiveSummary summary = BuildSummary(apps: []);

        Assert.Empty(summary.TopApps);
        using JsonDocument document = JsonDocument.Parse(LiveSummaryJson.Serialize(summary));
        Assert.Equal(JsonValueKind.Array, document.RootElement.GetProperty("topApps").ValueKind);
        Assert.Equal(0, document.RootElement.GetProperty("topApps").GetArrayLength());
    }

    [Fact]
    public void Updated_utc_is_iso_8601_with_a_trailing_z()
    {
        LiveSummary summary = BuildSummary();
        Assert.Equal("2026-11-26T20:12:00Z", summary.UpdatedUtc);
        Assert.EndsWith("Z", summary.UpdatedUtc, StringComparison.Ordinal);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$", summary.UpdatedUtc);
    }

    [Fact]
    public void Default_timestamp_is_utc_with_a_trailing_z()
    {
        LiveSummary summary = LiveSummary.From(Snapshot(totalSeconds: 1), new SettingsModel { TrackingEnabled = true });

        Assert.EndsWith("Z", summary.UpdatedUtc, StringComparison.Ordinal);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$", summary.UpdatedUtc);
        DateTime parsed = DateTime.Parse(summary.UpdatedUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        Assert.Equal(DateTimeKind.Utc, parsed.Kind);
        Assert.True((DateTime.UtcNow - parsed).Duration() < TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void Minutes_and_counts_are_ints_from_the_snapshot_and_clamped_at_zero()
    {
        LiveSummary summary = BuildSummary(goalMinutes: 480, focusMinutesToday: 25, limitHitCount: 2, trackingEnabled: false);
        Assert.Equal(480, summary.GoalMinutes);
        Assert.Equal(25, summary.FocusMinutesToday);
        Assert.Equal(2, summary.LimitHitCount);
        Assert.False(summary.TrackingEnabled);

        LiveSummary clamped = BuildSummary(goalMinutes: -5, focusMinutesToday: -3, limitHitCount: -2);
        Assert.Equal(0, clamped.GoalMinutes);
        Assert.Equal(0, clamped.FocusMinutesToday);
        Assert.Equal(0, clamped.LimitHitCount);
    }

    [Fact]
    public void Writer_writes_shortly_after_start_and_on_flush()
    {
        string path = Path.Combine(_tempDirectory, "summary.json");
        TodaySnapshot current = Snapshot(totalSeconds: 42, apps: [("Zen", 30)]);
        using var writer = new LiveSummaryWriter(
            path,
            () => current,
            () => new SettingsModel { TrackingEnabled = true });

        writer.Start();

        DateTime deadline = DateTime.UtcNow.AddSeconds(15);
        while (!File.Exists(path) && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(50);
        }

        Assert.True(File.Exists(path), "summary.json was not written shortly after Start()");
        using (JsonDocument started = JsonDocument.Parse(File.ReadAllText(path)))
        {
            Assert.Equal(42, started.RootElement.GetProperty("todaySeconds").GetInt32());
            Assert.Equal("Zen", started.RootElement.GetProperty("topApps")[0].GetProperty("name").GetString());
        }

        // The exit path stops scheduling first, then does one forced final write.
        current = Snapshot(totalSeconds: 99);
        writer.Dispose();
        writer.Flush();

        using JsonDocument flushed = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(99, flushed.RootElement.GetProperty("todaySeconds").GetInt32());
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public async Task Aggregator_get_today_is_safe_off_the_ui_thread()
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        _ = Directory.CreateDirectory(_tempDirectory);
        string databasePath = Path.Combine(_tempDirectory, "usage.db");
        string settingsPath = Path.Combine(_tempDirectory, "settings.json");
        using var repository = new UsageRepository(databasePath, pooling: false);
        var settings = new SettingsService(settingsPath);
        var aggregator = new UsageAggregator(repository, settings, new AppIconService(), new CategoryCatalog(settings));
        repository.AddSlices([new UsageSlice(today, 600, "exe:test-app", 120.5)]);

        TodaySnapshot snapshot = await Task.Run(aggregator.GetToday);

        Assert.Equal(120.5, snapshot.TotalSeconds, 3);
        Assert.Contains(snapshot.TopApps, app => app.DisplayName.Contains("test-app", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Atomic_write_roundtrips_from_a_temp_directory_without_bom()
    {        string path = Path.Combine(_tempDirectory, "nested", "summary.json");
        LiveSummary summary = BuildSummary(apps: [("Visual Studio Code", 3601), ("Zen", 902)]);
        string json = LiveSummaryJson.Serialize(summary);

        Assert.True(LiveSummaryWriter.TryWriteAtomic(path, json));
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".tmp"));

        byte[] bytes = File.ReadAllBytes(path);
        Assert.NotEmpty(bytes);
        Assert.NotEqual(0xEF, bytes[0]); // no UTF-8 BOM
        Assert.Equal((byte)'{', bytes[0]);
        Assert.True(bytes.Length <= 4096);

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = document.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("2026-11-26T20:12:00Z", root.GetProperty("updatedUtc").GetString());
        Assert.Equal(summary.TodaySeconds, root.GetProperty("todaySeconds").GetInt32());
        Assert.Equal(2, root.GetProperty("topApps").GetArrayLength());

        // A second write replaces the file in place (still no temp file left behind).
        LiveSummary updated = BuildSummary(totalSeconds: 99);
        Assert.True(LiveSummaryWriter.TryWriteAtomic(path, LiveSummaryJson.Serialize(updated)));
        Assert.False(File.Exists(path + ".tmp"));
        using JsonDocument second = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(99, second.RootElement.GetProperty("todaySeconds").GetInt32());
    }

    private static TodaySnapshot Snapshot(
        double totalSeconds = 0,
        int goalMinutes = 480,
        int focusMinutesToday = 0,
        int limitHitCount = 0,
        (string Name, double Seconds)[]? apps = null)
        => new()
        {
            Day = new DateOnly(2026, 11, 26),
            TotalSeconds = totalSeconds,
            GoalMinutes = goalMinutes,
            FocusMinutesToday = focusMinutesToday,
            LimitHitCount = limitHitCount,
            TopApps = (apps ?? [])
                .Select(app => new AppUsageItem
                {
                    AppKey = "exe:" + app.Name.Trim().ToLowerInvariant(),
                    DisplayName = app.Name,
                    Seconds = app.Seconds,
                })
                .ToList(),
        };

    private static LiveSummary BuildSummary(
        double totalSeconds = 8172,
        int goalMinutes = 480,
        int focusMinutesToday = 25,
        int limitHitCount = 0,
        bool trackingEnabled = true,
        (string Name, double Seconds)[]? apps = null,
        DateTime? updatedUtc = null)
        => LiveSummary.From(
            Snapshot(totalSeconds, goalMinutes, focusMinutesToday, limitHitCount, apps),
            new SettingsModel { TrackingEnabled = trackingEnabled },
            updatedUtc ?? FixedUtc);
}
