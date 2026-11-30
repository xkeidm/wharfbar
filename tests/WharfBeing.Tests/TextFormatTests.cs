using WharfBeing.Models;
using WharfBeing.Services;
using Xunit;

namespace WharfBeing.Tests;

/// <summary>Turkish display formatting rules that every page relies on.</summary>
public sealed class TextFormatTests
{
    [Theory]
    [InlineData(0, "0 dk")]
    [InlineData(45, "45 sn")]
    [InlineData(59.4, "59 sn")]
    [InlineData(60, "1 dk")]
    [InlineData(90, "1 dk")]
    [InlineData(3599, "59 dk")]
    [InlineData(3600, "1 sa")]
    [InlineData(3660, "1 sa 01 dk")]
    [InlineData(7500, "2 sa 05 dk")]
    [InlineData(43200, "12 sa")]
    public void Duration_uses_turkish_short_units(double seconds, string expected)
        => Assert.Equal(expected, TextFormat.Duration(seconds));

    [Fact]
    public void Duration_zero_dash_option()
        => Assert.Equal("—", TextFormat.Duration(0, zeroDash: true));

    [Theory]
    [InlineData(42, "42", "sn")]
    [InlineData(2400, "40", "dk")]
    [InlineData(7200, "2 sa", "00 dk")]
    [InlineData(7500, "2 sa", "05 dk")]
    public void HeroDuration_splits_value_and_unit(double seconds, string value, string unit)
    {
        (string actualValue, string actualUnit) = TextFormat.HeroDuration(seconds);
        Assert.Equal(value, actualValue);
        Assert.Equal(unit, actualUnit);
    }

    [Theory]
    [InlineData(2026, 11, 16, "Pazartesi", "Pzt")]
    [InlineData(2026, 11, 19, "Perşembe", "Per")]
    [InlineData(2026, 11, 21, "Cumartesi", "Cmt")]
    [InlineData(2026, 11, 22, "Pazar", "Paz")]
    public void Day_names_are_correct(int year, int month, int day, string longName, string shortName)
    {
        var date = new DateOnly(year, month, day);
        Assert.Equal(longName, TextFormat.DayName(date));
        Assert.Equal(shortName, TextFormat.DayShort(date));
    }

    [Fact]
    public void DateLong_formats_turkish()
        => Assert.Equal("22 Kasım 2026, Pazar", TextFormat.DateLong(new DateOnly(2026, 11, 22)));

    [Theory]
    [InlineData(16, 22, "16–22 Kasım 2026")]
    [InlineData(30, 6, "30 Kasım – 6 Aralık 2026")]
    public void Range_formats_same_and_cross_month(int startDay, int endDay, string expected)
    {
        var start = new DateOnly(2026, 11, startDay);
        var end = startDay > endDay ? new DateOnly(2026, 12, endDay) : new DateOnly(2026, 11, endDay);
        Assert.Equal(expected, TextFormat.Range(start, end));
    }

    [Theory]
    [InlineData(0, "≈ sabit")]
    [InlineData(12.4, "↑ %12")]
    [InlineData(-8.6, "↓ %9")]
    public void TrendWithArrow(double percent, string expected)
        => Assert.Equal(expected, TextFormat.TrendWithArrow(percent));

    [Fact]
    public void Compact_duration_for_chart_labels()
    {
        Assert.Equal("0d", TextFormat.DurationCompact(0));
        Assert.Equal("45s", TextFormat.DurationCompact(45));
        Assert.Equal("12d", TextFormat.DurationCompact(720));
        Assert.Equal("2s 05d", TextFormat.DurationCompact(7500));
    }

    [Fact]
    public void Friendly_name_strips_paths_and_specials()
    {
        Assert.Equal("discord", UsageAggregator.FriendlyName(@"exe:c:\users\me\appdata\local\discord\discord.exe"));
        Assert.Equal("Masaüstü", UsageAggregator.FriendlyName(SpecialApps.Desktop));
        Assert.Equal("Windows", UsageAggregator.FriendlyName(SpecialApps.Shell));
        Assert.Equal("Bilinmeyen uygulama", UsageAggregator.FriendlyName("exe:"));
    }
}
