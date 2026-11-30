namespace WharfBar.Services;

/// <summary>
/// Places a dock popup (tooltip or window card) next to its target. WPF passes device pixels into
/// the custom placement callback; the gap is design DIP and must be scaled or the bubble sits at the
/// wrong height on a high-DPI monitor.
/// </summary>
internal static class DockTipPlacement
{
    /// <summary>Tooltip gap above/beside the tile (DIP).</summary>
    internal const double GapDip = 25;

    /// <summary>
    /// Window-card gap (DIP): closer than the tooltip so the pointer barely travels from the tile
    /// into the list, which is what keeps a fast pointer from flickering the hover card.
    /// </summary>
    internal const double CardGapDip = 10;

    /// <summary>Horizontal bottom dock: the bubble is centered above the target.</summary>
    internal static (double X, double Y) CenterAbove(
        double tipWidthPx,
        double tipHeightPx,
        double targetWidthPx,
        double dpiScale,
        double gapDip = GapDip)
    {
        double scale = dpiScale > 0 ? dpiScale : 1;
        double x = (targetWidthPx - tipWidthPx) / 2d;
        double y = -tipHeightPx - (gapDip * scale);
        return (x, y);
    }

    /// <summary>
    /// Vertical left dock: the bubble opens to the right of the target, vertically centered on it, so
    /// it stays clear of the screen edge the plate is anchored to.
    /// </summary>
    internal static (double X, double Y) BesideRight(
        double tipWidthPx,
        double tipHeightPx,
        double targetWidthPx,
        double targetHeightPx,
        double dpiScale,
        double gapDip = GapDip)
    {
        double scale = dpiScale > 0 ? dpiScale : 1;
        double x = targetWidthPx + (gapDip * scale);
        double y = (targetHeightPx - tipHeightPx) / 2d;
        return (x, y);
    }

    /// <summary>Orientation-aware entry point: above for the bottom dock, beside-right for the left dock.</summary>
    internal static (double X, double Y) ForDock(
        bool vertical,
        double tipWidthPx,
        double tipHeightPx,
        double targetWidthPx,
        double targetHeightPx,
        double dpiScale,
        double gapDip = GapDip) =>
        vertical
            ? BesideRight(tipWidthPx, tipHeightPx, targetWidthPx, targetHeightPx, dpiScale, gapDip)
            : CenterAbove(tipWidthPx, tipHeightPx, targetWidthPx, dpiScale, gapDip);

    /// <summary>
    /// How many device pixels one unit of the custom-placement callback is. WPF has delivered the
    /// callback size in DIPs on some runtimes and in device pixels on others, so the conversion is
    /// derived from the target's real measured pixel width instead of assumed: the ratio cannot be
    /// wrong for either contract.
    /// </summary>
    internal static double DevicePixelsPerUnit(double targetDeviceWidthPx, double targetSizeWidth)
    {
        if (targetDeviceWidthPx > 0d && targetSizeWidth > 0d)
        {
            return targetDeviceWidthPx / targetSizeWidth;
        }

        return 1d;
    }

    /// <summary>
    /// Clamps a preferred placement so the whole popup stays inside the viewport it must not be
    /// clipped by. Rectangles are device pixels; the returned offsets are in the placement
    /// callback's own unit (<paramref name="devicePixelsPerUnit"/> device pixels per unit).
    /// <para>
    /// A popup wider/taller than the viewport is pinned to the viewport's start edge, so it loses
    /// the far end instead of hanging off the near end.
    /// </para>
    /// </summary>
    internal static (double X, double Y) ClampWithin(
        double x,
        double y,
        double width,
        double height,
        double targetScreenLeftPx,
        double targetScreenTopPx,
        double viewportLeftPx,
        double viewportTopPx,
        double viewportRightPx,
        double viewportBottomPx,
        double devicePixelsPerUnit)
    {
        double unit = devicePixelsPerUnit > 0 ? devicePixelsPerUnit : 1;
        double popupWidth = Math.Max(0d, width);
        double popupHeight = Math.Max(0d, height);

        double minX = (viewportLeftPx - targetScreenLeftPx) / unit;
        double maxX = ((viewportRightPx - targetScreenLeftPx) / unit) - popupWidth;
        x = maxX < minX ? minX : Math.Clamp(x, minX, maxX);

        double minY = (viewportTopPx - targetScreenTopPx) / unit;
        double maxY = ((viewportBottomPx - targetScreenTopPx) / unit) - popupHeight;
        y = maxY < minY ? minY : Math.Clamp(y, minY, maxY);

        return (x, y);
    }
}
