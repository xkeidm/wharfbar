using System;
using WharfBar.Models;
using WharfBar.Resources;
using WharfBar.Services;
using Xunit;

namespace WharfBar.Tests;

public class IslandHubTests
{
    [Theory]
    [InlineData(null, IslandConfig.HubTabClipboard)]
    [InlineData("", IslandConfig.HubTabClipboard)]
    [InlineData("garbage", IslandConfig.HubTabClipboard)]
    [InlineData("clipboard", IslandConfig.HubTabClipboard)]
    [InlineData("Wallpaper", IslandConfig.HubTabWallpaper)]
    [InlineData("MUSIC", IslandConfig.HubTabMusic)]
    public void Normalize_MapsKnownOrFallsBack(string? input, string expected)
        => Assert.Equal(expected, IslandHub.ToConfig(IslandHub.Normalize(input)));

    [Theory]
    [InlineData("music", true, IslandConfig.HubTabMusic)]
    [InlineData("music", false, IslandConfig.HubTabClipboard)]
    [InlineData("wallpaper", false, IslandConfig.HubTabWallpaper)]
    [InlineData("clipboard", true, IslandConfig.HubTabClipboard)]
    public void Resolve_HidesMusicWhenUnavailable(string saved, bool music, string expected)
        => Assert.Equal(expected, IslandHub.ToConfig(IslandHub.Resolve(saved, music)));

    [Fact]
    public void ToConfig_RoundTrips()
    {
        Assert.Equal(IslandConfig.HubTabWallpaper, IslandHub.ToConfig(IslandHubTab.Wallpaper));
        Assert.Equal(IslandHubTab.Wallpaper, IslandHub.Normalize(IslandHub.ToConfig(IslandHubTab.Wallpaper)));
    }

    [Theory]
    [InlineData(null, IslandConfig.HubLayoutSegmented)]
    [InlineData("", IslandConfig.HubLayoutSegmented)]
    [InlineData("garbage", IslandConfig.HubLayoutSegmented)]
    [InlineData("segmented", IslandConfig.HubLayoutSegmented)]
    [InlineData("Rail", IslandConfig.HubLayoutRail)]
    [InlineData(" RAIL ", IslandConfig.HubLayoutRail)]
    public void NormalizeLayout_MapsRailOrFallsBackToSegmented(string? input, string expected)
        => Assert.Equal(expected, IslandHub.ToConfig(IslandHub.NormalizeLayout(input)));

    [Fact]
    public void NormalizeLayout_RoundTripsThroughTheConfigValue()
    {
        Assert.Equal(IslandConfig.HubLayoutRail, IslandHub.ToConfig(IslandHubLayout.Rail));
        Assert.Equal(IslandConfig.HubLayoutSegmented, IslandHub.ToConfig(IslandHubLayout.Segmented));
        Assert.Equal(IslandHubLayout.Rail, IslandHub.NormalizeLayout(IslandConfig.HubLayoutRail));
        Assert.Equal(IslandHubLayout.Segmented, IslandHub.NormalizeLayout(IslandConfig.HubLayoutSegmented));
    }

    [Fact]
    public void IsRail_OnlyTrueForTheRailLayout()
    {
        Assert.True(IslandHub.IsRail(IslandHubLayout.Rail));
        Assert.False(IslandHub.IsRail(IslandHubLayout.Segmented));
    }

    [Fact]
    public void Normalize_Self_ReturnsShelfTab()
    {
        Assert.Equal(IslandHubTab.Shelf, IslandHub.Normalize("shelf"));
    }
    [Fact]
    public void Normalize_ColorPicker_ReturnsColorPickerTab()
    {
        Assert.Equal(IslandHubTab.ColorPicker, IslandHub.Normalize("colorpicker"));
    }
    [Fact]
    public void ToConfig_Shelf_WritesShelfId()
    {
        Assert.Equal("shelf", IslandHub.ToConfig(IslandHubTab.Shelf));
    }
    [Fact]
    public void Resolve_UnknownSavedString_FallsBackToClipboardTab()
    {
        Assert.Equal(IslandHubTab.Clipboard, IslandHub.Resolve("nope", musicAvailable: false));
    }

    [Theory]
    [InlineData("prompter", IslandHubTab.Prompter)]
    [InlineData(" PROMPTER ", IslandHubTab.Prompter)]
    [InlineData("prompterX", IslandHubTab.Clipboard)]
    [InlineData("camera", IslandHubTab.Camera)]
    [InlineData(" CAMERA ", IslandHubTab.Camera)]
    [InlineData("cameraX", IslandHubTab.Clipboard)]
    internal void Normalize_StringValue_ReturnsExpectedTab(string value, IslandHubTab expected)
    {
        Assert.Equal(expected, IslandHub.Normalize(value));
    }

    [Fact]
    public void Resolve_SavedPrompter_MusicAvailable_Resolves()
    {
        Assert.Equal(IslandHubTab.Prompter, IslandHub.Resolve("prompter", musicAvailable: true));
    }

    [Fact]
    public void ToConfig_Camera_WritesCameraId()
    {
        Assert.Equal("camera", IslandHub.ToConfig(IslandHubTab.Camera));
    }

    [Fact]
    public void Resolve_SavedCamera_MusicAvailable_Resolves()
    {
        Assert.Equal(IslandHubTab.Camera, IslandHub.Resolve("camera", musicAvailable: true));
    }

    [Theory]
    [InlineData("being", IslandHubTab.WharfBeing)]
    [InlineData(" BEING ", IslandHubTab.WharfBeing)]
    [InlineData("beingX", IslandHubTab.Clipboard)]
    internal void Normalize_Being_ReturnsTheWharfBeingTab(string value, IslandHubTab expected)
        => Assert.Equal(expected, IslandHub.Normalize(value));

    [Fact]
    public void ToConfig_WharfBeing_WritesTheBeingId()
        => Assert.Equal("being", IslandHub.ToConfig(IslandHubTab.WharfBeing));

    [Fact]
    public void ToConfig_WharfBeing_RoundTrips()
        => Assert.Equal(
            IslandHubTab.WharfBeing,
            IslandHub.Normalize(IslandHub.ToConfig(IslandHubTab.WharfBeing)));

    [Fact]
    public void Resolve_SavedBeing_WithTheTabOn_Resolves()
        => Assert.Equal(
            IslandHubTab.WharfBeing,
            IslandHub.Resolve("being", musicAvailable: true, wharfBeingAvailable: true));

    [Fact]
    public void Resolve_SavedBeing_WithTheTabOff_FallsBackToClipboard()
        => Assert.Equal(
            IslandHubTab.Clipboard,
            IslandHub.Resolve("being", musicAvailable: true, wharfBeingAvailable: false));

    [Fact]
    public void Resolve_TwoArgumentOverload_StillTreatsBeingAsAvailable()
        => Assert.Equal(IslandHubTab.WharfBeing, IslandHub.Resolve("being", musicAvailable: false));

    [Fact]
    public void EightTabs_Visibility_ConsidersTheSurfaceAndEverySoftFlag()
    {
        // Primary surface, session active, every optional tab on: all eight tabs are visible.
        var all = new IslandHubTabFlags(
            PrimarySurface: true,
            MusicAvailable: true,
            ShelfTab: true,
            PrompterTab: true,
            CameraTab: true,
            ColorPickerTab: true,
            WharfBeingTab: true);

        foreach (IslandHubTab tab in Enum.GetValues<IslandHubTab>())
        {
            Assert.True(IslandHub.IsTabVisible(tab, all), $"tab {tab} should be visible");
        }

        // WharfBeing off: only that tab drops out.
        var beingOff = all with { WharfBeingTab = false };
        Assert.False(IslandHub.IsTabVisible(IslandHubTab.WharfBeing, beingOff));
        Assert.True(IslandHub.IsTabVisible(IslandHubTab.Clipboard, beingOff));

        // Secondary surface with a session: Music only, every body tab hidden.
        var secondary = all with { PrimarySurface = false };
        Assert.True(IslandHub.IsTabVisible(IslandHubTab.Music, secondary));
        Assert.False(IslandHub.IsTabVisible(IslandHubTab.WharfBeing, secondary));
        Assert.False(IslandHub.IsTabVisible(IslandHubTab.Clipboard, secondary));

        // No session: no Music tab either.
        Assert.False(IslandHub.IsTabVisible(IslandHubTab.Music, all with { MusicAvailable = false }));
    }
    [Fact]
    public void EveryTab_HasAnIconAndALocalizedName()
    {
        var glyphs = new HashSet<string>(StringComparer.Ordinal);
        foreach (IslandHubTab tab in Enum.GetValues<IslandHubTab>())
        {
            string glyph = IslandHub.Glyph(tab);
            string name = IslandHub.DisplayName(tab);

            Assert.False(string.IsNullOrWhiteSpace(glyph), $"tab {tab} needs a glyph");
            Assert.False(string.IsNullOrWhiteSpace(name), $"tab {tab} needs a name");
            Assert.True(glyphs.Add(glyph), $"tab {tab} reuses glyph U+{(int)glyph[0]:X4}");
        }
    }

    [Fact]
    public void Glyph_And_DisplayName_FollowTheTab()
    {
        // The open pill mirrors the panel's tab; the XAML strip uses the same glyphs.
        Assert.Equal("\uE91B", IslandHub.Glyph(IslandHubTab.Wallpaper));
        Assert.Equal("\uE8C8", IslandHub.Glyph(IslandHubTab.Clipboard));
        Assert.Equal("\uE81C", IslandHub.Glyph(IslandHubTab.WharfBeing));
        Assert.Equal(Strings.IslandHub_Being, IslandHub.DisplayName(IslandHubTab.WharfBeing));
    }
}
