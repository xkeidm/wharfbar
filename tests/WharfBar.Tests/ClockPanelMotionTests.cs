using WharfBar.Services;
using Xunit;

namespace WharfBar.Tests;

/// <summary>
/// Motion rules of the in-shell clock panel: month slide direction/offset, staggered row entrances
/// and the reduced-motion gate. The panel itself is WPF, but these rules are pure so a regression in
/// timing/direction (e.g. a month jump sliding the wrong way, or an animation running with reduced
/// motion on) is caught without rendering.
/// </summary>
public class ClockPanelMotionTests
{
    [Fact]
    public void MonthDirection_NextMonth_ComesFromTheRight()
    {
        Assert.Equal(1, ClockPanelMotion.MonthDirection(12, 13));
    }

    [Fact]
    public void MonthDirection_PreviousMonth_ComesFromTheLeft()
    {
        Assert.Equal(-1, ClockPanelMotion.MonthDirection(13, 12));
    }

    [Fact]
    public void MonthDirection_YearCrossing_UsesTheMonthIndexOrder()
    {
        // 2026-12 (24324) -> 2027-01 (24325): the grid still slides in from the right.
        Assert.Equal(1, ClockPanelMotion.MonthDirection((2026 * 12) + 12, (2027 * 12) + 1));
        Assert.Equal(-1, ClockPanelMotion.MonthDirection((2027 * 12) + 1, (2026 * 12) + 12));
    }

    [Fact]
    public void MonthSlideFrom_FollowsTheDirection_AndIsZeroWithoutAnimation()
    {
        Assert.Equal(ClockPanelMotion.MonthSlideOffsetDip, ClockPanelMotion.MonthSlideFrom(1, animated: true));
        Assert.Equal(-ClockPanelMotion.MonthSlideOffsetDip, ClockPanelMotion.MonthSlideFrom(-1, animated: true));
        Assert.Equal(0, ClockPanelMotion.MonthSlideFrom(1, animated: false));
    }

    [Fact]
    public void Durations_AreZeroWhenAnimationsAreOff()
    {
        Assert.Equal(TimeSpan.Zero, ClockPanelMotion.MonthDuration(false));
        Assert.Equal(TimeSpan.Zero, ClockPanelMotion.TitleDuration(false));
        Assert.Equal(TimeSpan.Zero, ClockPanelMotion.HoverDuration(false));
        Assert.Equal(TimeSpan.Zero, ClockPanelMotion.PressDuration(false));
        Assert.True(ClockPanelMotion.MonthDuration(true) > TimeSpan.Zero);
    }

    [Fact]
    public void RowDelay_StaggersTheFirstRows_AndStopsAtTheCap()
    {
        Assert.Equal(TimeSpan.Zero, ClockPanelMotion.RowDelay(0, animated: true));
        Assert.Equal(
            TimeSpan.FromMilliseconds(ClockPanelMotion.RowStaggerMs * 2),
            ClockPanelMotion.RowDelay(2, animated: true));
        Assert.Equal(
            TimeSpan.Zero,
            ClockPanelMotion.RowDelay(ClockPanelMotion.MaxStaggeredRows, animated: true));
        Assert.Equal(TimeSpan.Zero, ClockPanelMotion.RowDelay(3, animated: false));
    }

    [Fact]
    public void DayHoverTarget_ScalesOnlyWhenAnimated()
    {
        Assert.Equal(ClockPanelMotion.DayHoverScale, ClockPanelMotion.DayHoverTarget(true));
        Assert.Equal(1.0, ClockPanelMotion.DayHoverTarget(false));
        Assert.True(ClockPanelMotion.DayHoverScale > 1.0);
    }
}
