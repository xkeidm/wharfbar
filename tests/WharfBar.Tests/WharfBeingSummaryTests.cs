using System;
using System.Linq;
using WharfBar.Models;
using Xunit;

namespace WharfBar.Tests;

/// <summary>
/// Pure parser/normalizer tests for the WharfBeing summary contract
/// (<c>%LOCALAPPDATA%\WharfBeing\summary.json</c>). The reader is tolerant by design: a missing
/// file, invalid JSON, a wrong <c>schemaVersion</c> or an older-than-24 h summary is "no data",
/// never an exception, and a missing field falls back to a sane default.
/// </summary>
public class WharfBeingSummaryTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 20, 30, 0, TimeSpan.Zero);

    private static string BuildJson(
        int schemaVersion = 1,
        string updatedUtc = "2026-11-26T20:29:00Z",
        int? todaySeconds = 8172,
        int? goalMinutes = 480,
        int? focusMinutesToday = 25,
        int? limitHitCount = 0,
        bool? trackingEnabled = true,
        string topApps = """[{"name":"Visual Studio Code","seconds":3601},{"name":"Zen","seconds":902}]""")
    {
        string optional = string.Join(
            ",",
            new[]
            {
                todaySeconds is int today ? $"\"todaySeconds\": {today}" : null,
                goalMinutes is int goal ? $"\"goalMinutes\": {goal}" : null,
                focusMinutesToday is int focus ? $"\"focusMinutesToday\": {focus}" : null,
                limitHitCount is int limit ? $"\"limitHitCount\": {limit}" : null,
                trackingEnabled is bool tracking
                    ? $"\"trackingEnabled\": {(tracking ? "true" : "false")}"
                    : null,
                topApps.Length == 0 ? null : $"\"topApps\": {topApps}",
            }.Where(static part => part is not null));

        return $$"""
            {
              "schemaVersion": {{schemaVersion}},
              "updatedUtc": "{{updatedUtc}}"
              {{(optional.Length == 0 ? string.Empty : ", " + optional)}}
            }
            """;
    }

    [Fact]
    public void ValidSummary_IsParsedAndFresh()
    {
        WharfBeingSnapshot snapshot = WharfBeingSummaryParser.Parse(BuildJson(), Now);

        Assert.True(snapshot.HasData);
        Assert.False(snapshot.IsStale);
        Assert.Equal(8172, snapshot.TodaySeconds);
        Assert.Equal(480, snapshot.GoalMinutes);
        Assert.Equal(25, snapshot.FocusMinutesToday);
        Assert.Equal(0, snapshot.LimitHitCount);
        Assert.True(snapshot.TrackingEnabled);
        Assert.Equal(new DateTimeOffset(2026, 11, 26, 20, 29, 0, TimeSpan.Zero), snapshot.UpdatedUtc);
        Assert.Collection(
            snapshot.TopApps,
            first =>
            {
                Assert.Equal("Visual Studio Code", first.Name);
                Assert.Equal(3601, first.Seconds);
            },
            second =>
            {
                Assert.Equal("Zen", second.Name);
                Assert.Equal(902, second.Seconds);
            });
        Assert.Equal(28, snapshot.GoalPercent);
    }

    [Fact]
    public void ValidSummary_CarriesTheRunningFlagFromTheProbe()
    {
        WharfBeingSnapshot snapshot = WharfBeingSummaryParser.Parse(BuildJson(), Now, isRunning: true);
        Assert.True(snapshot.IsRunning);
        Assert.True(snapshot.HasData);
    }

    [Fact]
    public void MissingOptionalFields_FallBackToDefaults()
    {
        string json = """
            {"schemaVersion":1,"updatedUtc":"2026-11-26T20:29:00Z"}
            """;

        WharfBeingSnapshot snapshot = WharfBeingSummaryParser.Parse(json, Now);

        Assert.True(snapshot.HasData);
        Assert.False(snapshot.IsStale);
        Assert.Equal(0, snapshot.TodaySeconds);
        Assert.Equal(0, snapshot.GoalMinutes);
        Assert.Equal(0, snapshot.FocusMinutesToday);
        Assert.Equal(0, snapshot.LimitHitCount);
        // An absent flag must not read as "tracking is off".
        Assert.True(snapshot.TrackingEnabled);
        Assert.Empty(snapshot.TopApps);
        Assert.Equal(0, snapshot.GoalPercent);
    }

    [Fact]
    public void ExtraFields_AreIgnored()
    {
        string json = BuildJson().Replace(
            "\"schemaVersion\": 1",
            "\"schemaVersion\": 1, \"futureField\": {\"nested\": [1,2,3]}, \"another\": null");

        WharfBeingSnapshot snapshot = WharfBeingSummaryParser.Parse(json, Now);
        Assert.True(snapshot.HasData);
        Assert.Equal(8172, snapshot.TodaySeconds);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("""{"schemaVersion":1}""")]
    [InlineData("""{"schemaVersion":1,"updatedUtc":"not-a-date"}""")]
    [InlineData("""{"updatedUtc":"2026-11-26T20:29:00Z"}""")]
    public void UnusableInput_MeansNoData(string json)
    {
        WharfBeingSnapshot snapshot = WharfBeingSummaryParser.Parse(json, Now, isRunning: true);

        Assert.False(snapshot.HasData);
        Assert.False(snapshot.IsStale);
        Assert.True(snapshot.IsRunning);
        Assert.Null(snapshot.UpdatedUtc);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(0)]
    [InlineData(-1)]
    public void WrongSchemaVersion_IsIgnored(int schemaVersion)
    {
        WharfBeingSnapshot snapshot = WharfBeingSummaryParser.Parse(BuildJson(schemaVersion: schemaVersion), Now);
        Assert.False(snapshot.HasData);
    }

    [Fact]
    public void FreshBoundary_TwoMinutesOldIsNotStale()
    {
        WharfBeingSnapshot snapshot = WharfBeingSummaryParser.Parse(
            BuildJson(updatedUtc: "2026-11-26T20:28:00Z"),
            Now);
        Assert.True(snapshot.HasData);
        Assert.False(snapshot.IsStale);
    }

    [Fact]
    public void StaleBoundary_ThreeMinutesOldIsStale()
    {
        WharfBeingSnapshot snapshot = WharfBeingSummaryParser.Parse(
            BuildJson(updatedUtc: "2026-11-26T20:27:00Z"),
            Now);
        Assert.True(snapshot.HasData);
        Assert.True(snapshot.IsStale);
    }

    [Fact]
    public void OlderThanTwentyFourHours_IsAbsent()
    {
        WharfBeingSnapshot snapshot = WharfBeingSummaryParser.Parse(
            BuildJson(updatedUtc: "2026-11-25T20:00:00Z"),
            Now);
        Assert.False(snapshot.HasData);
    }

    [Fact]
    public void FutureTimestamp_CountsAsFresh_NotInvalid()
    {
        WharfBeingSnapshot snapshot = WharfBeingSummaryParser.Parse(
            BuildJson(updatedUtc: "2026-11-26T20:35:00Z"),
            Now);
        Assert.True(snapshot.HasData);
        Assert.False(snapshot.IsStale);
    }

    [Fact]
    public void TopApps_AreCappedAtThree_NamesTrimmed_EmptyAndMalformedSkipped()
    {
        string apps = """
            [
              {"name":"  Visual Studio Code  ","seconds":3601},
              {"name":"","seconds":5},
              {"name":"Zen","seconds":902},
              {"seconds":10},
              {"name":"Terminal","seconds":120},
              {"name":"Fourth","seconds":1}
            ]
            """;

        WharfBeingSnapshot snapshot = WharfBeingSummaryParser.Parse(BuildJson(topApps: apps), Now);

        Assert.Equal(3, snapshot.TopApps.Count);
        Assert.Equal("Visual Studio Code", snapshot.TopApps[0].Name);
        Assert.Equal("Zen", snapshot.TopApps[1].Name);
        Assert.Equal("Terminal", snapshot.TopApps[2].Name);
    }

    [Fact]
    public void TopApps_KeepWriterOrder_AndClampNegativeSeconds()
    {
        string apps = """[{"name":"Small","seconds":-30},{"name":"Large","seconds":900}]""";
        WharfBeingSnapshot snapshot = WharfBeingSummaryParser.Parse(BuildJson(topApps: apps), Now);

        Assert.Equal(2, snapshot.TopApps.Count);
        Assert.Equal("Small", snapshot.TopApps[0].Name);
        Assert.Equal(0, snapshot.TopApps[0].Seconds);
        Assert.Equal("Large", snapshot.TopApps[1].Name);
    }

    [Fact]
    public void TopApps_NonArray_BecomesEmpty()
    {
        WharfBeingSnapshot snapshot = WharfBeingSummaryParser.Parse(
            BuildJson(topApps: "\"nope\""),
            Now);
        Assert.True(snapshot.HasData);
        Assert.Empty(snapshot.TopApps);
    }

    [Fact]
    public void NegativeNumbers_AreClampedToZero()
    {
        WharfBeingSnapshot snapshot = WharfBeingSummaryParser.Parse(
            BuildJson(todaySeconds: -5, goalMinutes: -1, focusMinutesToday: -8, limitHitCount: -2),
            Now);

        Assert.Equal(0, snapshot.TodaySeconds);
        Assert.Equal(0, snapshot.GoalMinutes);
        Assert.Equal(0, snapshot.FocusMinutesToday);
        Assert.Equal(0, snapshot.LimitHitCount);
    }

    [Fact]
    public void GoalPercent_IsClampedTo100()
    {
        WharfBeingSnapshot snapshot = WharfBeingSummaryParser.Parse(
            BuildJson(todaySeconds: 60_000, goalMinutes: 60),
            Now);
        Assert.Equal(100, snapshot.GoalPercent);
    }

    [Fact]
    public void TrackingDisabled_IsParsed()
    {
        WharfBeingSnapshot snapshot = WharfBeingSummaryParser.Parse(
            BuildJson(trackingEnabled: false),
            Now);
        Assert.True(snapshot.HasData);
        Assert.False(snapshot.TrackingEnabled);
    }

    [Fact]
    public void Rebase_UpdatesFreshnessWithoutAFileRead()
    {
        WharfBeingSnapshot snapshot = WharfBeingSummaryParser.Parse(BuildJson(), Now);

        WharfBeingSnapshot fresh = WharfBeingSummaryParser.Rebase(
            snapshot,
            Now + TimeSpan.FromMinutes(1),
            isRunning: false);
        Assert.True(fresh.HasData);
        Assert.False(fresh.IsStale);
        Assert.False(fresh.IsRunning);

        WharfBeingSnapshot stale = WharfBeingSummaryParser.Rebase(
            snapshot,
            Now + TimeSpan.FromMinutes(10),
            isRunning: false);
        Assert.True(stale.HasData);
        Assert.True(stale.IsStale);

        Assert.Equal(8172, stale.TodaySeconds);
    }

    [Fact]
    public void Rebase_PastTwentyFourHours_BecomesAbsent()
    {
        WharfBeingSnapshot snapshot = WharfBeingSummaryParser.Parse(BuildJson(), Now);
        WharfBeingSnapshot absent = WharfBeingSummaryParser.Rebase(
            snapshot,
            Now + TimeSpan.FromHours(25),
            isRunning: true);

        Assert.False(absent.HasData);
        Assert.True(absent.IsRunning);
    }

    [Fact]
    public void SameAs_ComparesTopAppsByValue()
    {
        WharfBeingSnapshot first = WharfBeingSummaryParser.Parse(BuildJson(), Now);
        WharfBeingSnapshot second = WharfBeingSummaryParser.Parse(BuildJson(), Now + TimeSpan.FromSeconds(5));

        Assert.True(first.SameAs(second));
        Assert.False(first.SameAs(WharfBeingSummaryParser.Parse(BuildJson(todaySeconds: 8173), Now)));
        Assert.False(first.SameAs(WharfBeingSummaryParser.Parse(BuildJson(), Now, isRunning: true)));
    }

    [Theory]
    [InlineData(0, "h", "m", "0m")]
    [InlineData(45, "h", "m", "0m")]
    [InlineData(60, "h", "m", "1m")]
    [InlineData(2700, "h", "m", "45m")]
    [InlineData(6300, "h", "m", "1h 45m")]
    [InlineData(7200, "h", "m", "2h")]
    [InlineData(-5, "h", "m", "0m")]
    public void FormatDuration_EnglishSuffixes(int seconds, string hours, string minutes, string expected)
    {
        Assert.Equal(expected, WharfBeingSummaryParser.FormatDuration(seconds, hours, minutes));
    }

    [Fact]
    public void FormatDuration_UsesTheGivenLocalizedSuffixes()
    {
        Assert.Equal("1s 45dk", WharfBeingSummaryParser.FormatDuration(6300, "s", "dk"));
        Assert.Equal("45dk", WharfBeingSummaryParser.FormatDuration(2700, "s", "dk"));
        Assert.Equal("2s", WharfBeingSummaryParser.FormatDuration(7200, "s", "dk"));
    }
}
