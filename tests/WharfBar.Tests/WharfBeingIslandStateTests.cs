using System;
using WharfBar.Models;
using Xunit;

namespace WharfBar.Tests;

/// <summary>
/// Pure view-state mapping for the island hub's WharfBeing card (no WPF dependency): the
/// no-data / running / stale / not-running / tracking-off rules, goal visibility and the
/// top-app shares the body renders.
/// </summary>
public class WharfBeingIslandStateTests
{
    private static WharfBeingSnapshot Snapshot(
        bool hasData = true,
        bool running = true,
        bool stale = false,
        bool tracking = true,
        int todaySeconds = 6300,
        int goalMinutes = 480,
        int focusMinutes = 25,
        int limitHits = 2,
        params WharfBeingAppUsage[] apps)
    {
        if (!hasData)
        {
            return WharfBeingSnapshot.Absent(running);
        }

        return new WharfBeingSnapshot
        {
            IsRunning = running,
            IsStale = stale,
            UpdatedUtc = DateTimeOffset.UtcNow.AddMinutes(stale ? -10 : -1),
            TodaySeconds = todaySeconds,
            GoalMinutes = goalMinutes,
            FocusMinutesToday = focusMinutes,
            LimitHitCount = limitHits,
            TrackingEnabled = tracking,
            TopApps = apps,
        };
    }

    [Fact]
    public void NoData_HidesThePayload_AndIsNeverAnError()
    {
        WharfBeingIslandState state = WharfBeingIslandState.From(Snapshot(hasData: false));

        Assert.False(state.HasData);
        Assert.Equal(WharfBeingIslandStatus.NoData, state.Status);
        Assert.False(state.ShowGoal);
        Assert.False(state.ShowTopApps);
        Assert.Empty(state.TopApps);
    }

    [Fact]
    public void NotRunning_KeepsTheData_ButSaysOff()
    {
        WharfBeingIslandState state = WharfBeingIslandState.From(Snapshot(running: false));

        Assert.True(state.HasData);
        Assert.Equal(WharfBeingIslandStatus.NotRunning, state.Status);
        Assert.Equal(6300, state.TodaySeconds);
    }

    [Fact]
    public void TrackingOff_WinsOverRunningAndStaleness()
    {
        WharfBeingIslandState state = WharfBeingIslandState.From(
            Snapshot(tracking: false, stale: true));

        Assert.Equal(WharfBeingIslandStatus.TrackingOff, state.Status);
        Assert.False(state.IsStale);
    }

    [Fact]
    public void StaleData_KeepsThePayload_AndIsMarkedStale()
    {
        WharfBeingIslandState state = WharfBeingIslandState.From(Snapshot(stale: true));

        Assert.Equal(WharfBeingIslandStatus.Stale, state.Status);
        Assert.True(state.IsStale);
        Assert.True(state.HasData);
    }

    [Fact]
    public void FreshRunningData_MapsGoalAndCounters()
    {
        WharfBeingIslandState state = WharfBeingIslandState.From(Snapshot());

        Assert.Equal(WharfBeingIslandStatus.Running, state.Status);
        Assert.True(state.ShowGoal);
        Assert.Equal(480, state.GoalMinutes);
        Assert.Equal(22, state.GoalPercent); // 6300 s of 8 h
        Assert.Equal(25, state.FocusMinutesToday);
        Assert.Equal(2, state.LimitHitCount);
    }

    [Fact]
    public void GoalRow_IsHidden_WhenTheSummaryHasNoGoal()
    {
        WharfBeingIslandState state = WharfBeingIslandState.From(Snapshot(goalMinutes: 0));

        Assert.False(state.ShowGoal);
        Assert.Equal(0, state.GoalPercent);
        Assert.True(state.HasData);
    }

    [Fact]
    public void TopApps_CarryTheirShareOfTodaysTotal()
    {
        WharfBeingIslandState state = WharfBeingIslandState.From(Snapshot(
            todaySeconds: 3600,
            apps:
            [
                new WharfBeingAppUsage("Visual Studio Code", 1800),
                new WharfBeingAppUsage("Zen", 900),
            ]));

        Assert.True(state.ShowTopApps);
        Assert.Equal(2, state.TopApps.Count);
        Assert.Equal("Visual Studio Code", state.TopApps[0].Name);
        Assert.Equal(0.5, state.TopApps[0].Share, precision: 6);
        Assert.Equal(0.25, state.TopApps[1].Share, precision: 6);
    }

    [Fact]
    public void TopApps_ShareNeverExceedsOne_WhenAppSecondsOutgrowTheTotal()
    {
        WharfBeingIslandState state = WharfBeingIslandState.From(Snapshot(
            todaySeconds: 100,
            apps: [new WharfBeingAppUsage("Zen", 5000)]));

        Assert.Equal(1.0, state.TopApps[0].Share);
    }

    [Fact]
    public void TopApps_WithNoTotal_UsesZeroShare()
    {
        WharfBeingIslandState state = WharfBeingIslandState.From(Snapshot(
            todaySeconds: 0,
            apps: [new WharfBeingAppUsage("Zen", 10)]));

        Assert.Equal(0.0, state.TopApps[0].Share);
    }

    [Fact]
    public void NoTopApps_HidesTheRow()
    {
        WharfBeingIslandState state = WharfBeingIslandState.From(Snapshot(apps: []));

        Assert.False(state.ShowTopApps);
        Assert.Empty(state.TopApps);
    }
}
