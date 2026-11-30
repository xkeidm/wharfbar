using WharfBar.Services;
using Xunit;

namespace WharfBar.Tests;

public class DockTipClampTests
{
    // A bottom dock: the tile sits at the bottom edge of a 1920x1080 monitor, so a card that is
    // too wide slides sideways instead of hanging off the screen.
    private const double TileLeft = 900;
    private const double TileTop = 1040;
    private const double ViewLeft = 0;
    private const double ViewTop = 0;
    private const double ViewRight = 1920;
    private const double ViewBottom = 1080;

    [Fact]
    public void ClampWithin_KeepsAnAlreadyFittingPlacement()
    {
        (double x, double y) = DockTipPlacement.ClampWithin(
            -120, -160, 260, 150, TileLeft, TileTop, ViewLeft, ViewTop, ViewRight, ViewBottom, 1);

        Assert.Equal(-120, x, 6);
        Assert.Equal(-160, y, 6);
    }

    [Fact]
    public void ClampWithin_SlidesTheCardBackInsideTheLeftEdge()
    {
        (double x, _) = DockTipPlacement.ClampWithin(
            -3000, -160, 260, 150, TileLeft, TileTop, ViewLeft, ViewTop, ViewRight, ViewBottom, 1);

        // Popup left edge = tile left + x must be >= viewport left.
        Assert.Equal(-TileLeft, x, 6);
    }

    [Fact]
    public void ClampWithin_SlidesTheCardBackInsideTheRightEdge()
    {
        (double x, _) = DockTipPlacement.ClampWithin(
            3000, -160, 260, 150, TileLeft, TileTop, ViewLeft, ViewTop, ViewRight, ViewBottom, 1);

        // Popup right edge = tile left + x + width must be <= viewport right.
        Assert.Equal(ViewRight - TileLeft - 260, x, 6);
    }

    [Fact]
    public void ClampWithin_PushesTheCardBelowTheTopEdge()
    {
        (double _, double y) = DockTipPlacement.ClampWithin(
            -120, -4000, 260, 150, TileLeft, TileTop, ViewLeft, ViewTop, ViewRight, ViewBottom, 1);

        Assert.Equal(-TileTop, y, 6);
    }

    [Fact]
    public void ClampWithin_UsesThePlacementUnitScale()
    {
        // Two device pixels per callback unit: the same screen math in callback units.
        (double x, double y) = DockTipPlacement.ClampWithin(
            -3000, -4000, 260, 150, TileLeft, TileTop, ViewLeft, ViewTop, ViewRight, ViewBottom, 2);

        Assert.Equal(-TileLeft / 2, x, 6);
        Assert.Equal(-TileTop / 2, y, 6);
    }

    [Fact]
    public void ClampWithin_ACardWiderThanTheViewportIsPinnedToTheStartEdge()
    {
        (double x, _) = DockTipPlacement.ClampWithin(
            0, 0, 4000, 150, TileLeft, TileTop, ViewLeft, ViewTop, ViewRight, ViewBottom, 1);

        Assert.Equal(-TileLeft, x, 6);
    }

    [Fact]
    public void ClampWithin_NonPositiveUnit_FallsBackToOne()
    {
        (double x, _) = DockTipPlacement.ClampWithin(
            -3000, -160, 260, 150, TileLeft, TileTop, ViewLeft, ViewTop, ViewRight, ViewBottom, 0);

        Assert.Equal(-TileLeft, x, 6);
    }

    [Fact]
    public void CenterAbove_CardGap_IsShorterThanTheTooltipGap()
    {
        (double _, double tooltipY) = DockTipPlacement.CenterAbove(200, 100, 40, dpiScale: 1);
        (double _, double cardY) = DockTipPlacement.CenterAbove(
            200, 100, 40, dpiScale: 1, DockTipPlacement.CardGapDip);

        Assert.Equal(-125, tooltipY, 6);
        Assert.Equal(-110, cardY, 6);
    }

    [Fact]
    public void DevicePixelsPerUnit_DerivesTheConversionFromTheMeasuredWidth()
    {
        // 40 DIP measured as 60 device pixels: one callback unit is 1.5 device pixels.
        Assert.Equal(1.5d, DockTipPlacement.DevicePixelsPerUnit(60, 40), 6);

        // Already device pixels: the ratio is 1 whatever the DPI is.
        Assert.Equal(1d, DockTipPlacement.DevicePixelsPerUnit(60, 60), 6);
    }

    [Fact]
    public void DevicePixelsPerUnit_UnmeasurableInputsFallBackToOne()
    {
        Assert.Equal(1d, DockTipPlacement.DevicePixelsPerUnit(0, 40), 6);
        Assert.Equal(1d, DockTipPlacement.DevicePixelsPerUnit(60, 0), 6);
    }
}
