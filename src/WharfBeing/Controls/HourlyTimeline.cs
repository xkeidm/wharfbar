using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WharfBeing.Models;
using WharfBeing.Services;

namespace WharfBeing.Controls;

/// <summary>
/// 24-hour stacked timeline: one bar per hour, split by category, with a highlighted "now" column,
/// hairline grid and per-hour hover tooltip. This is the centrepiece of the dashboard.
/// </summary>
public sealed class HourlyTimeline : ThemedChart
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points), typeof(IReadOnlyList<HourlyPoint>), typeof(HourlyTimeline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TotalsProperty = DependencyProperty.Register(
        nameof(Totals), typeof(IReadOnlyList<double>), typeof(HourlyTimeline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HighlightHourProperty = DependencyProperty.Register(
        nameof(HighlightHour), typeof(int), typeof(HourlyTimeline),
        new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowAxisProperty = DependencyProperty.Register(
        nameof(ShowAxis), typeof(bool), typeof(HourlyTimeline),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly double[] _hourLefts = new double[24];
    private double _slotWidth;
    private int _hoveredHour = -1;

    public HourlyTimeline()
    {
        MouseMove += OnMouseMove;
        MouseLeave += OnMouseLeave;
    }

    public IReadOnlyList<HourlyPoint>? Points
    {
        get => (IReadOnlyList<HourlyPoint>?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public IReadOnlyList<double>? Totals
    {
        get => (IReadOnlyList<double>?)GetValue(TotalsProperty);
        set => SetValue(TotalsProperty, value);
    }

    public int HighlightHour
    {
        get => (int)GetValue(HighlightHourProperty);
        set => SetValue(HighlightHourProperty, value);
    }

    public bool ShowAxis
    {
        get => (bool)GetValue(ShowAxisProperty);
        set => SetValue(ShowAxisProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        if (ActualWidth < 40 || ActualHeight < 40)
        {
            return;
        }

        double axisHeight = ShowAxis ? 18 : 4;
        var plot = new Rect(2, 8, Math.Max(1, ActualWidth - 4), Math.Max(1, ActualHeight - axisHeight - 10));
        IReadOnlyList<double> totals = Totals ?? new double[24];
        IReadOnlyList<HourlyPoint> points = Points ?? [];
        double max = Math.Max(60, totals.Count > 0 ? totals.Max() : 0);
        _slotWidth = plot.Width / 24d;
        double gap = Math.Clamp(_slotWidth * 0.16, 1.5, 5);

        // Hairline grid at 25/50/75/100 %.
        Pen pen = HairlinePen(0.55);
        for (int i = 1; i <= 4; i++)
        {
            double y = plot.Bottom - plot.Height * (i / 4d);
            dc.DrawLine(pen, new Point(plot.Left, y), new Point(plot.Right, y));
        }

        if (HighlightHour is >= 0 and < 24)
        {
            var highlightFill = new SolidColorBrush(((SolidColorBrush)Accent).Color) { Opacity = 0.09 };
            highlightFill.Freeze();
            double x = plot.Left + HighlightHour * _slotWidth;
            DrawRoundedRect(dc, new Rect(x + 1, plot.Top - 4, Math.Max(4, _slotWidth - 2), plot.Height + 4), highlightFill, 4);
        }

        var byHour = points.GroupBy(point => point.Hour).ToDictionary(group => group.Key, group => group.OrderBy(p => (int)p.Category).ToList());

        for (int hour = 0; hour < 24; hour++)
        {
            double x = plot.Left + hour * _slotWidth;
            double barWidth = Math.Max(2.5, _slotWidth - gap);
            _hourLefts[hour] = x;
            double total = hour < totals.Count ? totals[hour] : 0;

            if (total <= 0.5)
            {
                var marker = new SolidColorBrush(IsDark ? Color.FromRgb(0x45, 0x4A, 0x52) : Color.FromRgb(0xC8, 0xCD, 0xD4));
                marker.Freeze();
                DrawRoundedRect(dc, new Rect(x + 1, plot.Bottom - 2.5, barWidth, 2.5), marker, 1.25);
                continue;
            }

            double barHeight = Math.Max(3, plot.Height * (total / max));
            var barRect = new Rect(x + 1, plot.Bottom - barHeight, barWidth, barHeight);

            dc.PushClip(TopRoundedClip(barRect, Math.Min(3, barWidth / 2)));
            double stacked = 0;
            foreach (HourlyPoint segment in byHour.GetValueOrDefault(hour) ?? [])
            {
                double segmentHeight = plot.Height * (segment.Seconds / max);
                var segmentRect = new Rect(barRect.Left, barRect.Bottom - stacked - segmentHeight - 0.4, barRect.Width, segmentHeight + 0.8);
                dc.DrawRectangle(CategoryInfo.Brush(segment.Category), null, segmentRect);
                stacked += segmentHeight;
            }

            dc.Pop();
        }

        if (ShowAxis)
        {
            for (int hour = 0; hour < 24; hour += 6)
            {
                FormattedText label = MakeText(TextFormat.HourLabel(hour), 10.5, TextTertiary);
                double x = plot.Left + hour * _slotWidth + _slotWidth / 2 - label.Width / 2;
                dc.DrawText(label, new Point(Math.Clamp(x, plot.Left, plot.Right - label.Width), plot.Bottom + 4));
            }
        }

        if (_hoveredHour >= 0)
        {
            var hoverPen = new Pen(Subtle, 1);
            hoverPen.Freeze();
            double x = plot.Left + _hoveredHour * _slotWidth + _slotWidth / 2;
            dc.DrawLine(hoverPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
        }
    }

    private static Geometry TopRoundedClip(Rect rect, double radius)
    {
        radius = Math.Max(0.5, Math.Min(radius, Math.Min(rect.Width / 2, rect.Height / 2)));
        var geometry = new StreamGeometry();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(new Point(rect.Left, rect.Bottom), true, true);
            context.LineTo(new Point(rect.Left, rect.Top + radius), false, false);
            context.ArcTo(new Point(rect.Left + radius, rect.Top), new Size(radius, radius), 0, false, SweepDirection.Clockwise, false, false);
            context.LineTo(new Point(rect.Right - radius, rect.Top), false, false);
            context.ArcTo(new Point(rect.Right, rect.Top + radius), new Size(radius, radius), 0, false, SweepDirection.Clockwise, false, false);
            context.LineTo(new Point(rect.Right, rect.Bottom), false, false);
        }

        geometry.Freeze();
        return geometry;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_slotWidth <= 0)
        {
            return;
        }

        Point position = e.GetPosition(this);
        int hour = (int)Math.Floor((position.X - 2) / _slotWidth);
        hour = Math.Clamp(hour, 0, 23);
        IReadOnlyList<HourlyPoint> points = Points ?? [];
        double total = hour < (Totals?.Count ?? 0) ? Totals![hour] : 0;
        if (total <= 0.5)
        {
            ToolTip = $"{TextFormat.HourLabel(hour)} · veri yok";
        }
        else
        {
            string breakdown = string.Join(
                " · ",
                points.Where(point => point.Hour == hour)
                    .OrderByDescending(point => point.Seconds)
                    .Take(3)
                    .Select(point => $"{CategoryInfo.Name(point.Category)} {TextFormat.DurationCompact(point.Seconds)}"));
            ToolTip = $"{TextFormat.HourLabel(hour)}–{TextFormat.HourLabel((hour + 1) % 24)} · {TextFormat.Duration(total)}\n{breakdown}";
        }

        if (hour != _hoveredHour)
        {
            _hoveredHour = hour;
            InvalidateVisual();
        }
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (_hoveredHour != -1)
        {
            _hoveredHour = -1;
            ToolTip = null;
            InvalidateVisual();
        }
    }
}
