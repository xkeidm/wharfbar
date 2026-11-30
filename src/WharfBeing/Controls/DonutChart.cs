using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WharfBeing.Models;
using WharfBeing.Services;

namespace WharfBeing.Controls;

/// <summary>
/// Category donut. Draws the ring with a small gap between segments, supports hover highlight +
/// tooltip, and centres an optional total ("3 sa 24 dk / bugün") inside the hole.
/// </summary>
public sealed class DonutChart : ThemedChart
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IReadOnlyList<CategoryTotal>), typeof(DonutChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RingThicknessProperty = DependencyProperty.Register(
        nameof(RingThickness), typeof(double), typeof(DonutChart),
        new FrameworkPropertyMetadata(20d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SegmentGapProperty = DependencyProperty.Register(
        nameof(SegmentGap), typeof(double), typeof(DonutChart),
        new FrameworkPropertyMetadata(2.2d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CenterTextProperty = DependencyProperty.Register(
        nameof(CenterText), typeof(string), typeof(DonutChart),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CenterSubTextProperty = DependencyProperty.Register(
        nameof(CenterSubText), typeof(string), typeof(DonutChart),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UseCategoryColorsProperty = DependencyProperty.Register(
        nameof(UseCategoryColors), typeof(bool), typeof(DonutChart),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly List<(double Start, double End, CategoryTotal Item)> _segments = [];
    private int _hovered = -1;

    public DonutChart()
    {
        MouseMove += OnMouseMove;
        MouseLeave += OnMouseLeave;
    }

    public IReadOnlyList<CategoryTotal>? ItemsSource
    {
        get => (IReadOnlyList<CategoryTotal>?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public double RingThickness
    {
        get => (double)GetValue(RingThicknessProperty);
        set => SetValue(RingThicknessProperty, value);
    }

    public double SegmentGap
    {
        get => (double)GetValue(SegmentGapProperty);
        set => SetValue(SegmentGapProperty, value);
    }

    public string CenterText
    {
        get => (string)GetValue(CenterTextProperty);
        set => SetValue(CenterTextProperty, value);
    }

    public string CenterSubText
    {
        get => (string)GetValue(CenterSubTextProperty);
        set => SetValue(CenterSubTextProperty, value);
    }

    public bool UseCategoryColors
    {
        get => (bool)GetValue(UseCategoryColorsProperty);
        set => SetValue(UseCategoryColorsProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double size = Math.Min(ActualWidth, ActualHeight);
        if (size < 12)
        {
            return;
        }

        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        double thickness = Math.Min(RingThickness, size * 0.32);
        double radius = (size - thickness) / 2 - 2;
        if (radius <= 1)
        {
            return;
        }

        _segments.Clear();
        IReadOnlyList<CategoryTotal> items = ItemsSource ?? [];
        double total = items.Sum(item => item.Seconds);

        // Track behind the ring (also the whole visual when there is no data).
        var ringPen = new Pen(Track, thickness) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
        ringPen.Freeze();
        dc.DrawEllipse(null, ringPen, center, radius, radius);

        if (total <= 0.5)
        {
            DrawCenterText(dc, center, string.Empty, "Henüz veri yok");
            return;
        }

        double angle = -90;
        for (int i = 0; i < items.Count; i++)
        {
            CategoryTotal item = items[i];
            double sweep = item.Seconds / total * 360d;
            if (sweep <= 0.01)
            {
                continue;
            }

            double gap = Math.Min(SegmentGap, sweep * 0.4);
            double start = angle + gap / 2;
            double end = angle + sweep - gap / 2;
            bool hovered = i == _hovered;
            double drawThickness = hovered ? thickness + 4 : thickness;
            Color color = UseCategoryColors ? CategoryInfo.PaletteColor(item.Category) : ((SolidColorBrush)Accent).Color;
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            var pen = new Pen(brush, drawThickness) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
            pen.Freeze();

            if (sweep >= 359.5)
            {
                dc.DrawEllipse(null, pen, center, radius, radius);
            }
            else
            {
                dc.DrawGeometry(null, pen, ArcGeometry(center, radius, start, end));
            }

            _segments.Add((start, end, item));
            angle += sweep;
        }

        string centerText = string.IsNullOrWhiteSpace(CenterText) ? TextFormat.Duration(total) : CenterText;
        DrawCenterText(dc, center, centerText, string.IsNullOrWhiteSpace(CenterSubText) ? "toplam" : CenterSubText);
    }

    private void DrawCenterText(DrawingContext dc, Point center, string value, string caption)
    {
        if (!string.IsNullOrEmpty(value))
        {
            FormattedText valueText = MakeText(value, Math.Max(15, Math.Min(24, ActualWidth * 0.10)), ResourceBrush("TextFillColorPrimaryBrush", Colors.White), FontWeights.SemiBold);
            dc.DrawText(valueText, new Point(center.X - valueText.Width / 2, center.Y - valueText.Height - 1));
        }

        FormattedText captionText = MakeText(caption, 11, TextSecondary);
        dc.DrawText(captionText, new Point(center.X - captionText.Width / 2, center.Y + 2));
    }

    private static Geometry ArcGeometry(Point center, double radius, double startAngle, double endAngle)
    {
        Point start = Polar(center, radius, startAngle);
        Point end = Polar(center, radius, endAngle);
        var figure = new PathFigure { StartPoint = start, IsClosed = false, IsFilled = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = end,
            Size = new Size(radius, radius),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = endAngle - startAngle > 180,
        });

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        geometry.Freeze();
        return geometry;
    }

    private static Point Polar(Point center, double radius, double angleDegrees)
    {
        double radians = angleDegrees * Math.PI / 180d;
        return new Point(center.X + radius * Math.Cos(radians), center.Y + radius * Math.Sin(radians));
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        Point position = e.GetPosition(this);
        double size = Math.Min(ActualWidth, ActualHeight);
        double thickness = Math.Min(RingThickness, size * 0.32);
        double radius = (size - thickness) / 2 - 2;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        double dx = position.X - center.X;
        double dy = position.Y - center.Y;
        double distance = Math.Sqrt(dx * dx + dy * dy);

        int hit = -1;
        if (distance >= radius - thickness / 2 - 2 && distance <= radius + thickness / 2 + 6)
        {
            double angle = Math.Atan2(dy, dx) * 180d / Math.PI;
            while (angle < -90)
            {
                angle += 360;
            }

            while (angle >= 270)
            {
                angle -= 360;
            }

            for (int i = 0; i < _segments.Count; i++)
            {
                (double start, double end, CategoryTotal item) = _segments[i];
                if (angle >= start && angle <= end)
                {
                    hit = i;
                    ToolTip = $"{CategoryInfo.Name(item.Category)} · {TextFormat.Duration(item.Seconds)} (%{item.SharePercent:0})";
                    break;
                }
            }
        }

        if (hit < 0)
        {
            ToolTip = null;
        }

        if (hit != _hovered)
        {
            _hovered = hit;
            Cursor = hit >= 0 ? Cursors.Hand : null;
            InvalidateVisual();
        }
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (_hovered >= 0)
        {
            _hovered = -1;
            ToolTip = null;
            Cursor = null;
            InvalidateVisual();
        }
    }
}
