using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WharfBeing.Models;
using WharfBeing.Services;

namespace WharfBeing.Controls;

/// <summary>
/// 7 × 24 activity heatmap for the weekly page: each cell is one hour of one day, tinted with the
/// accent colour by intensity. Rows are days, columns are hours.
/// </summary>
public sealed class HeatmapChart : ThemedChart
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double>), typeof(HeatmapChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaxProperty = DependencyProperty.Register(
        nameof(Max), typeof(double), typeof(HeatmapChart),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RowLabelsProperty = DependencyProperty.Register(
        nameof(RowLabels), typeof(IReadOnlyList<string>), typeof(HeatmapChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CellGapProperty = DependencyProperty.Register(
        nameof(CellGap), typeof(double), typeof(HeatmapChart),
        new FrameworkPropertyMetadata(2.5d, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly List<(Rect Rect, int Day, int Hour)> _cells = [];
    private int _hoverDay = -1;

    public HeatmapChart()
    {
        MouseMove += OnMouseMove;
        MouseLeave += OnMouseLeave;
    }

    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public double Max
    {
        get => (double)GetValue(MaxProperty);
        set => SetValue(MaxProperty, value);
    }

    public IReadOnlyList<string>? RowLabels
    {
        get => (IReadOnlyList<string>?)GetValue(RowLabelsProperty);
        set => SetValue(RowLabelsProperty, value);
    }

    public double CellGap
    {
        get => (double)GetValue(CellGapProperty);
        set => SetValue(CellGapProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        IReadOnlyList<double> values = Values ?? [];
        if (values.Count < 7 * 24 || ActualWidth < 80 || ActualHeight < 60)
        {
            return;
        }

        _cells.Clear();
        const double labelWidth = 30;
        const double axisHeight = 16;
        var plot = new Rect(labelWidth, 2, Math.Max(1, ActualWidth - labelWidth - 2), Math.Max(1, ActualHeight - axisHeight - 4));
        double cellWidth = plot.Width / 24d;
        double cellHeight = plot.Height / 7d;
        double gap = CellGap;
        double max = Max > 0 ? Max : Math.Max(60, values.Max());
        var accentColor = ((SolidColorBrush)Accent).Color;
        var zeroBrush = new SolidColorBrush(IsDark ? Color.FromRgb(0x3A, 0x3F, 0x46) : Color.FromRgb(0xDE, 0xE2, 0xE7));
        zeroBrush.Freeze();

        for (int day = 0; day < 7; day++)
        {
            FormattedText label = MakeText(
                RowLabels is { Count: 7 } labels ? labels[day] : string.Empty,
                10.5,
                TextTertiary);
            dc.DrawText(label, new Point(0, plot.Top + day * cellHeight + cellHeight / 2 - label.Height / 2));

            for (int hour = 0; hour < 24; hour++)
            {
                double value = values[day * 24 + hour];
                var rect = new Rect(
                    plot.Left + hour * cellWidth + gap / 2,
                    plot.Top + day * cellHeight + gap / 2,
                    Math.Max(1, cellWidth - gap),
                    Math.Max(1, cellHeight - gap));

                Brush brush;
                if (value <= 0.5)
                {
                    brush = zeroBrush;
                }
                else
                {
                    double strength = Math.Clamp(value / max, 0, 1);
                    double alpha = 0.20 + strength * 0.78;
                    var cell = new SolidColorBrush(Color.FromArgb((byte)(alpha * 255), accentColor.R, accentColor.G, accentColor.B));
                    cell.Freeze();
                    brush = cell;
                }

                DrawRoundedRect(dc, rect, brush, 2.5);
                _cells.Add((rect, day, hour));
            }
        }

        for (int hour = 0; hour < 24; hour += 6)
        {
            FormattedText label = MakeText(TextFormat.HourLabel(hour), 10, TextTertiary);
            double x = plot.Left + hour * cellWidth + cellWidth / 2 - label.Width / 2;
            dc.DrawText(label, new Point(x, plot.Bottom + 3));
        }

        if (_hoverDay >= 0)
        {
            Pen pen = SolidPen(ResourceBrush("TextFillColorPrimaryBrush", Colors.White), 1, 0.55);
            var rect = new Rect(plot.Left, plot.Top + _hoverDay * cellHeight, plot.Width, cellHeight);
            dc.DrawRectangle(null, pen, rect);
        }
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        Point position = e.GetPosition(this);
        (Rect Rect, int Day, int Hour) hit = default;
        bool found = false;
        foreach ((Rect rect, int day, int hour) in _cells)
        {
            if (rect.Contains(position))
            {
                hit = (rect, day, hour);
                found = true;
                break;
            }
        }

        if (!found)
        {
            ToolTip = null;
            _hoverDay = -1;
            InvalidateVisual();
            return;
        }

        double value = Values is { } values && hit.Day * 24 + hit.Hour < values.Count ? values[hit.Day * 24 + hit.Hour] : 0;
        ToolTip = $"{hit.Hour:00}:00–{(hit.Hour + 1) % 24:00}:00 · {TextFormat.Duration(value)}";
        if (hit.Day != _hoverDay)
        {
            _hoverDay = hit.Day;
            InvalidateVisual();
        }
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        _hoverDay = -1;
        ToolTip = null;
        InvalidateVisual();
    }
}
