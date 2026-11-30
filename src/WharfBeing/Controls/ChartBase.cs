using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WharfBeing.Services;
using Wpf.Ui.Appearance;

namespace WharfBeing.Controls;

/// <summary>
/// Base for the hand-drawn Fluent charts. Drawing in <see cref="OnRender"/> keeps the controls a few
/// hundred bytes each (no chart library, no template overhead), and re-reading theme brushes on
/// every theme change keeps light/dark correct.
/// </summary>
public abstract class ThemedChart : FrameworkElement
{
    private static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI Variable, Segoe UI");

    protected ThemedChart()
    {
        Loaded += (_, _) =>
        {
            ThemeService.Applied += OnThemeApplied;
            InvalidateVisual();
        };
        Unloaded += (_, _) => ThemeService.Applied -= OnThemeApplied;
        SnapsToDevicePixels = true;
    }

    private void OnThemeApplied(object? sender, EventArgs e) => InvalidateVisual();

    protected bool IsDark => ApplicationThemeManager.GetAppTheme() == ApplicationTheme.Dark;

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? 240 : availableSize.Width;
        double height = double.IsInfinity(availableSize.Height) ? 160 : availableSize.Height;
        return new Size(width, height);
    }

    private double PixelsPerDip => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    protected static Brush ResourceBrush(string key, Color fallback)
    {
        if (Application.Current?.TryFindResource(key) is Brush brush)
        {
            return brush;
        }

        var frozen = new SolidColorBrush(fallback);
        frozen.Freeze();
        return frozen;
    }

    protected SolidColorBrush TextSecondary => new(IsDark ? Color.FromRgb(0xAC, 0xB1, 0xB8) : Color.FromRgb(0x4C, 0x51, 0x57));
    protected SolidColorBrush TextTertiary => new(IsDark ? Color.FromRgb(0x93, 0x9A, 0xA2) : Color.FromRgb(0x6A, 0x70, 0x77));

    protected Brush Hairline => ResourceBrush("CardStrokeColorDefaultBrush", IsDark ? Color.FromRgb(0x2C, 0x30, 0x36) : Color.FromRgb(0xE4, 0xE6, 0xE9));
    /// <summary>Neutral track/rail colour: primary text at low alpha so it works on both themes.</summary>
    protected Brush Track
    {
        get
        {
            Color text = (ResourceBrush("TextFillColorPrimaryBrush", IsDark ? Colors.White : Colors.Black) as SolidColorBrush)?.Color
                         ?? (IsDark ? Colors.White : Colors.Black);
            var brush = new SolidColorBrush(Color.FromArgb(IsDark ? (byte)0x3A : (byte)0x28, text.R, text.G, text.B));
            brush.Freeze();
            return brush;
        }
    }
    protected Brush Accent => ResourceBrush("SystemAccentBrush", Color.FromRgb(0x4D, 0x7D, 0xFF));
    protected Brush Subtle => ResourceBrush("SubtleFillColorSecondaryBrush", IsDark ? Color.FromRgb(0x33, 0x38, 0x3F) : Color.FromRgb(0xE8, 0xEA, 0xED));
    protected Brush Critical => ResourceBrush("SystemFillColorCriticalBrush", Color.FromRgb(0xD1, 0x34, 0x38));
    protected Brush Caution => ResourceBrush("SystemFillColorCautionBrush", Color.FromRgb(0xF2, 0x8C, 0x28));
    protected Brush Success => ResourceBrush("SystemFillColorSuccessBrush", Color.FromRgb(0x2F, 0xB3, 0x7A));

    protected FormattedText MakeText(string text, double fontSize, Brush brush, FontWeight? weight = null, double maxWidth = 1000)
        => new(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(UiFont, FontStyles.Normal, weight ?? FontWeights.Normal, FontStretches.Normal),
            fontSize,
            brush,
            PixelsPerDip)
        {
            MaxTextWidth = maxWidth,
            MaxLineCount = 1,
        };

    /// <summary>Bar with rounded top corners only (baseline stays square).</summary>
    protected static void DrawTopRoundedRect(DrawingContext dc, Rect rect, Brush brush, double radius)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        radius = Math.Min(radius, Math.Min(rect.Width / 2, rect.Height));
        if (radius <= 0.5)
        {
            dc.DrawRectangle(brush, null, rect);
            return;
        }

        var geometry = new StreamGeometry();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(new Point(rect.Left, rect.Bottom), isFilled: true, isClosed: true);
            context.LineTo(new Point(rect.Left, rect.Top + radius), isStroked: false, isSmoothJoin: false);
            context.ArcTo(
                new Point(rect.Left + radius, rect.Top),
                new Size(radius, radius),
                0,
                isLargeArc: false,
                SweepDirection.Clockwise,
                isStroked: false,
                isSmoothJoin: false);
            context.LineTo(new Point(rect.Right - radius, rect.Top), isStroked: false, isSmoothJoin: false);
            context.ArcTo(
                new Point(rect.Right, rect.Top + radius),
                new Size(radius, radius),
                0,
                isLargeArc: false,
                SweepDirection.Clockwise,
                isStroked: false,
                isSmoothJoin: false);
            context.LineTo(new Point(rect.Right, rect.Bottom), isStroked: false, isSmoothJoin: false);
        }

        geometry.Freeze();
        dc.DrawGeometry(brush, null, geometry);
    }

    protected static void DrawRoundedRect(DrawingContext dc, Rect rect, Brush brush, double radius)
    {
        if (rect.Width <= 0.02 || rect.Height <= 0.02)
        {
            return;
        }

        radius = Math.Min(radius, Math.Min(rect.Width / 2, rect.Height / 2));
        dc.DrawRoundedRectangle(brush, null, rect, radius, radius);
    }

    protected void DrawDashedLine(DrawingContext dc, Point start, Point end, Brush brush, double thickness = 1)
    {
        var pen = new Pen(brush, thickness)
        {
            DashStyle = new DashStyle([3, 3], 0),
            DashCap = PenLineCap.Flat,
        };
        pen.Freeze();
        dc.DrawLine(pen, start, end);
    }

    /// <summary>Semi-transparent 1 px hairline pen (WPF Pen has no opacity, so the brush carries it).</summary>
    protected Pen HairlinePen(double opacity = 0.55, double thickness = 1)
    {
        Color color = Hairline is SolidColorBrush solid ? solid.Color : (IsDark ? Color.FromRgb(0x2C, 0x30, 0x36) : Color.FromRgb(0xE4, 0xE6, 0xE9));
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(opacity * 255, 0, 255), color.R, color.G, color.B));
        brush.Freeze();
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }

    protected Pen SolidPen(Brush brush, double thickness = 1, double opacity = 1)
    {
        Color color = brush is SolidColorBrush solid ? solid.Color : Colors.Gray;
        var lineBrush = new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(opacity * 255, 0, 255), color.R, color.G, color.B));
        lineBrush.Freeze();
        var pen = new Pen(lineBrush, thickness);
        pen.Freeze();
        return pen;
    }
}
