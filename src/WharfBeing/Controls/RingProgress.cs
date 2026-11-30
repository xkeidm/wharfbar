using System.Windows;
using System.Windows.Media;

namespace WharfBeing.Controls;

/// <summary>
/// Circular progress ring (goal progress, limit usage). XAML overlays the centre text so the
/// typography stays declarative.
/// </summary>
public sealed class RingProgress : ThemedChart
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(RingProgress),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
        nameof(Thickness), typeof(double), typeof(RingProgress),
        new FrameworkPropertyMetadata(9d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StartAngleProperty = DependencyProperty.Register(
        nameof(StartAngle), typeof(double), typeof(RingProgress),
        new FrameworkPropertyMetadata(-90d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ValueBrushProperty = DependencyProperty.Register(
        nameof(ValueBrush), typeof(Brush), typeof(RingProgress),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RoundedCapsProperty = DependencyProperty.Register(
        nameof(RoundedCaps), typeof(bool), typeof(RingProgress),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Thickness
    {
        get => (double)GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    public double StartAngle
    {
        get => (double)GetValue(StartAngleProperty);
        set => SetValue(StartAngleProperty, value);
    }

    public Brush? ValueBrush
    {
        get => (Brush?)GetValue(ValueBrushProperty);
        set => SetValue(ValueBrushProperty, value);
    }

    public bool RoundedCaps
    {
        get => (bool)GetValue(RoundedCapsProperty);
        set => SetValue(RoundedCapsProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double size = Math.Min(ActualWidth, ActualHeight);
        if (size < 10)
        {
            return;
        }

        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        double thickness = Math.Min(Thickness, size * 0.3);
        double radius = (size - thickness) / 2 - 1;
        var trackPen = new Pen(Track, thickness);
        trackPen.Freeze();
        dc.DrawEllipse(null, trackPen, center, radius, radius);

        double percent = Math.Clamp(Value, 0, 100);
        if (percent <= 0.2)
        {
            return;
        }

        Brush valueBrush = ValueBrush ?? Accent;
        var pen = new Pen(valueBrush, thickness)
        {
            StartLineCap = RoundedCaps ? PenLineCap.Round : PenLineCap.Flat,
            EndLineCap = RoundedCaps ? PenLineCap.Round : PenLineCap.Flat,
        };
        pen.Freeze();

        if (percent >= 99.8)
        {
            dc.DrawEllipse(null, pen, center, radius, radius);
            return;
        }

        double start = StartAngle;
        double end = start + percent / 100d * 360d;
        Point startPoint = Polar(center, radius, start);
        Point endPoint = Polar(center, radius, end);
        var figure = new PathFigure { StartPoint = startPoint, IsClosed = false, IsFilled = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = endPoint,
            Size = new Size(radius, radius),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = end - start > 180,
        });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private static Point Polar(Point center, double radius, double angleDegrees)
    {
        double radians = angleDegrees * Math.PI / 180d;
        return new Point(center.X + radius * Math.Cos(radians), center.Y + radius * Math.Sin(radians));
    }
}
