using System.Windows;
using System.Windows.Media;
using WharfBeing.Services;

namespace WharfBeing.Controls;

/// <summary>Compact trend sparkline: smoothed line + gradient area fill, optional end-point dot.</summary>
public sealed class Sparkline : ThemedChart
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double>), typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(
        nameof(LineBrush), typeof(Brush), typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness), typeof(double), typeof(Sparkline),
        new FrameworkPropertyMetadata(1.6d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowFillProperty = DependencyProperty.Register(
        nameof(ShowFill), typeof(bool), typeof(Sparkline),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowEndDotProperty = DependencyProperty.Register(
        nameof(ShowEndDot), typeof(bool), typeof(Sparkline),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public Brush? LineBrush
    {
        get => (Brush?)GetValue(LineBrushProperty);
        set => SetValue(LineBrushProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public bool ShowFill
    {
        get => (bool)GetValue(ShowFillProperty);
        set => SetValue(ShowFillProperty, value);
    }

    public bool ShowEndDot
    {
        get => (bool)GetValue(ShowEndDotProperty);
        set => SetValue(ShowEndDotProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        IReadOnlyList<double> values = Values ?? [];
        if (values.Count < 2 || ActualWidth < 8 || ActualHeight < 8)
        {
            return;
        }

        // Nothing measured yet: drawing the flat baseline reads as a stray accent line.
        if (values.All(value => value <= 0.5))
        {
            return;
        }

        Brush line = LineBrush ?? Accent;
        double padding = StrokeThickness + 1.5;
        double width = Math.Max(1, ActualWidth - padding * 2);
        double height = Math.Max(1, ActualHeight - padding * 2);
        double max = Math.Max(1, values.Max());
        var points = new Point[values.Count];
        double step = width / (values.Count - 1);
        for (int i = 0; i < values.Count; i++)
        {
            double normalized = Math.Clamp(values[i] / max, 0, 1);
            points[i] = new Point(padding + i * step, padding + height - normalized * height);
        }

        var figure = new PathFigure { StartPoint = points[0], IsClosed = false, IsFilled = false };
        for (int i = 1; i < points.Length; i++)
        {
            if (i < points.Length - 1)
            {
                Point mid = new((points[i].X + points[i + 1].X) / 2, (points[i].Y + points[i + 1].Y) / 2);
                figure.Segments.Add(new QuadraticBezierSegment(points[i], mid, true));
            }
            else
            {
                figure.Segments.Add(new LineSegment(points[i], true));
            }
        }

        var lineGeometry = new PathGeometry();
        lineGeometry.Figures.Add(figure);
        lineGeometry.Freeze();

        if (ShowFill)
        {
            var areaFigure = new PathFigure
            {
                StartPoint = new Point(points[0].X, padding + height),
                IsClosed = true,
                IsFilled = true,
            };
            foreach (Point point in points)
            {
                areaFigure.Segments.Add(new LineSegment(point, true));
            }

            areaFigure.Segments.Add(new LineSegment(new Point(points[^1].X, padding + height), true));
            var areaGeometry = new PathGeometry();
            areaGeometry.Figures.Add(areaFigure);
            areaGeometry.Freeze();

            Color baseColor = line is SolidColorBrush solid ? solid.Color : ((SolidColorBrush)Accent).Color;
            var fill = new LinearGradientBrush(
                Color.FromArgb(64, baseColor.R, baseColor.G, baseColor.B),
                Color.FromArgb(0, baseColor.R, baseColor.G, baseColor.B),
                new Point(0, 0),
                new Point(0, 1));
            fill.Freeze();
            dc.DrawGeometry(fill, null, areaGeometry);
        }

        var pen = new Pen(line, StrokeThickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, lineGeometry);

        if (ShowEndDot)
        {
            var dotBrush = new SolidColorBrush(line is SolidColorBrush brush ? brush.Color : Colors.DodgerBlue);
            dotBrush.Freeze();
            dc.DrawEllipse(dotBrush, null, points[^1], StrokeThickness + 1.2, StrokeThickness + 1.2);
        }
    }
}
