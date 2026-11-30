using WharfBeing.Services;
using Xunit;

namespace WharfBeing.Tests;

public sealed class WeekAndBedtimeTests
{
    [Theory]
    [InlineData(2026, 11, 16, 1, 2026, 11, 16)] // Monday stays the start
    [InlineData(2026, 11, 22, 1, 2026, 11, 16)] // Sunday belongs to the Monday-start week
    [InlineData(2026, 11, 18, 1, 2026, 11, 16)] // Wednesday
    [InlineData(2026, 11, 22, 7, 2026, 11, 22)] // Sunday-start weeks
    [InlineData(2026, 11, 16, 7, 2026, 11, 15)] // Monday belongs to previous Sunday
    public void StartOfWeek_respects_first_day_of_week(
        int year, int month, int day, int firstDayOfWeek,
        int expectedYear, int expectedMonth, int expectedDay)
    {
        DateOnly actual = UsageAggregator.StartOfWeek(new DateOnly(year, month, day), firstDayOfWeek);
        Assert.Equal(new DateOnly(expectedYear, expectedMonth, expectedDay), actual);
    }

    [Theory]
    [InlineData(8 * 60, 9 * 60, 17 * 60, false)]
    [InlineData(9 * 60, 9 * 60, 17 * 60, true)]
    [InlineData(16 * 60 + 59, 9 * 60, 17 * 60, true)]
    [InlineData(22 * 60, 9 * 60, 17 * 60, false)]
    public void Bedtime_window_same_day(int minute, int start, int end, bool expected)
        => Assert.Equal(expected, FocusService.IsInsideWindow(minute, start, end));

    [Theory]
    [InlineData(23 * 60 + 30, 23 * 60, 7 * 60, true)]
    [InlineData(3 * 60, 23 * 60, 7 * 60, true)]
    [InlineData(7 * 60, 23 * 60, 7 * 60, false)]
    [InlineData(12 * 60, 23 * 60, 7 * 60, false)]
    [InlineData(23 * 60, 23 * 60, 7 * 60, true)]
    public void Bedtime_window_crosses_midnight(int minute, int start, int end, bool expected)
        => Assert.Equal(expected, FocusService.IsInsideWindow(minute, start, end));

    [Fact]
    public void Zero_length_bedtime_window_never_matches()
        => Assert.False(FocusService.IsInsideWindow(600, 600, 600));
}
