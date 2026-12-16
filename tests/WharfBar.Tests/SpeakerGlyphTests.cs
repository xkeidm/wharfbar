using WharfBar.Services;
using Xunit;

namespace WharfBar.Tests;

public class SpeakerGlyphTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(32)]
    public void LowLevelsUseOneWave(int percent)
        => Assert.Equal(SpeakerGlyph.Level1, SpeakerGlyph.For(percent, muted: false));

    [Theory]
    [InlineData(33)]
    [InlineData(50)]
    [InlineData(66)]
    public void MidLevelsUseTwoWaves(int percent)
        => Assert.Equal(SpeakerGlyph.Level2, SpeakerGlyph.For(percent, muted: false));

    [Theory]
    [InlineData(67)]
    [InlineData(85)]
    [InlineData(100)]
    public void HighLevelsUseThreeWaves(int percent)
        => Assert.Equal(SpeakerGlyph.Level3, SpeakerGlyph.For(percent, muted: false));

    [Fact]
    public void ZeroPercent_IsTheEmptySpeaker_NotTheMuteGlyph()
        => Assert.Equal(SpeakerGlyph.Level0, SpeakerGlyph.For(0, muted: false));

    [Theory]
    [InlineData(0)]
    [InlineData(45)]
    [InlineData(100)]
    public void MuteWinsOverTheLevel(int percent)
        => Assert.Equal(SpeakerGlyph.Muted, SpeakerGlyph.For(percent, muted: true));

    [Theory]
    [InlineData(-20)]
    [InlineData(140)]
    public void OutOfRangeLevelsAreClamped(int percent)
    {
        string expected = percent < 0 ? SpeakerGlyph.Level0 : SpeakerGlyph.Level3;
        Assert.Equal(expected, SpeakerGlyph.For(percent, muted: false));
    }

    [Fact]
    public void EveryLevelIsADistinctGlyph()
    {
        string[] glyphs =
        [
            SpeakerGlyph.Muted,
            SpeakerGlyph.Level0,
            SpeakerGlyph.Level1,
            SpeakerGlyph.Level2,
            SpeakerGlyph.Level3,
        ];
        Assert.Equal(glyphs.Length, glyphs.Distinct(StringComparer.Ordinal).Count());
    }
}
