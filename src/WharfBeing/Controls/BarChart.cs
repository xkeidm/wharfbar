using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WharfBeing.Services;

namespace WharfBeing.Controls;

/// <summary>
/// Rounded bar chart used by the weekly report (7 days) and the app detail (30-day history).
/// Accepts a goal line, per-bar labels, a highlighted bar and hover tooltips.
/// </summary>
public sealed class BarChart : ThemedChart
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double>), typeof(BarChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LabelsProperty = DependencyProperty.Register(
        nameof(Labels), typeof(IReadOnlyList<string>), typeof(BarChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GoalSecondsProperty = DependencyProperty.Register(
        nameof(GoalSeconds), typeof(double), typeof(BarChart),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HighlightIndexProperty = DependencyProperty.Register(
        nameof(HighlightIndex), typeof(int), typeof(BarChart),
        new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowValueLabelsProperty = DependencyProperty.Register(
        nameof(ShowValueLabels), typeof(bool), typeof(BarChart),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowAxisProperty = DependencyProperty.Register(
        nameof(ShowAxis), typeof(bool), typeof(BarChart),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaxBarWidthProperty = DependencyProperty.Register(
        nameof(MaxBarWidth), typeof(double), typeof(BarChart),
        new FrameworkPropertyMetadata(30d, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>
    /// Optional unit suffix (" dk"). When set, values are treated as already-scaled numbers and
    /// labelled "25 dk"; when empty (default) values are seconds and formatted as a duration.
    /// </summary>
    public static readonly DependencyProperty UnitSuffixProperty = DependencyProperty.Register(
        nameof(UnitSuffix), typeof(string), typeof(BarChart),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly List<Rect> _barRects = [];
    private int _hovered = -1;

    public BarChart()
    {
        MouseMove += OnMouseMove;
        MouseLeave += OnMouseLeave;
    }

    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public IReadOnlyList<string>? Labels
    {
        get => (IReadOnlyList<string>?)GetValue(LabelsProperty);
        set => SetValue(LabelsProperty, value);
    }

    public double GoalSeconds
    {
        get => (double)GetValue(GoalSecondsProperty);
        set => SetValue(GoalSecondsProperty, value);
    }

    public int HighlightIndex
    {
        get => (int)GetValue(HighlightIndexProperty);
        set => SetValue(HighlightIndexProperty, value);
    }

    public bool ShowValueLabels
    {
        get => (bool)GetValue(ShowValueLabelsProperty);
        set => SetValue(ShowValueLabelsProperty, value);
    }

    public bool ShowAxis
    {
        get => (bool)GetValue(ShowAxisProperty);
        set => SetValue(ShowAxisProperty, value);
    }

    public double MaxBarWidth
    {
        get => (double)GetValue(MaxBarWidthProperty);
        set => SetValue(MaxBarWidthProperty, value);
    }

    public string UnitSuffix
    {
        get => (string)GetValue(UnitSuffixProperty);
        set => SetValue(UnitSuffixProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        IReadOnlyList<double> values = Values ?? [];
        if (values.Count == 0 || ActualWidth < 40 || ActualHeight < 40)
        {
            return;
        }

        _barRects.Clear();
        double axisHeight = ShowAxis ? 20 : 6;
        double valueLabelHeight = ShowValueLabels ? 22 : 6;
        var plot = new Rect(2, valueLabelHeight, Math.Max(1, ActualWidth - 4), Math.Max(1, ActualHeight - axisHeight - valueLabelHeight));
        double max = Math.Max(60, values.Max());
        if (GoalSeconds > 0)
        {
            max = Math.Max(max, GoalSeconds * 1.12);
        }

        Pen gridPen = HairlinePen(0.5);
        for (int i = 1; i <= 3; i++)
        {
            double y = plot.Bottom - plot.Height * (i / 3d);
            dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
        }

        double slot = plot.Width / values.Count;
        double barWidth = Math.Min(MaxBarWidth, Math.Max(4, slot * 0.62));
        var accentColor = ((SolidColorBrush)Accent).Color;
        bool showValues = ShowValueLabels && slot >= 24;

        for (int i = 0; i < values.Count; i++)
        {
            double value = values[i];
            double centerX = plot.Left + slot * i + slot / 2;
            var barRect = new Rect(centerX - barWidth / 2, plot.Bottom, barWidth, 0);
            _barRects.Add(new Rect(centerX - slot / 2, plot.Top, slot, plot.Height));

            bool highlighted = i == HighlightIndex;
            Brush brush;
            if (value <= 0.5)
            {
                brush = Track;
            }
            else if (highlighted)
            {
                brush = Accent;
            }
            else
            {
                var faded = new SolidColorBrush(accentColor) { Opacity = 0.55 };
                faded.Freeze();
                brush = faded;
            }

            double height = Math.Max(value <= 0.5 ? 3 : 6, plot.Height * (value / max));
            barRect.Y = plot.Bottom - height;
            barRect.Height = height;
            DrawTopRoundedRect(dc, barRect, brush, Math.Min(4, barWidth / 2));

            if (showValues && value > 0.5)
            {
                FormattedText text = MakeText(
                    FormatValue(value),
                    10.5,
                    highlighted ? ResourceBrush("TextFillColorPrimaryBrush", Colors.White) : TextTertiary,
                    highlighted ? FontWeights.SemiBold : null);
                dc.DrawText(text, new Point(centerX - text.Width / 2, barRect.Top - text.Height - 3));
            }

            if (ShowAxis && Labels is { Count: > 0 } labels && i < labels.Count)
            {
                FormattedText label = MakeText(labels[i], 10.5, highlighted ? ResourceBrush("TextFillColorPrimaryBrush", Colors.White) : TextTertiary, highlighted ? FontWeights.SemiBold : null);
                dc.DrawText(label, new Point(centerX - label.Width / 2, plot.Bottom + 5));
            }
        }

        if (GoalSeconds > 0)
        {
            double y = plot.Bottom - plot.Height * (GoalSeconds / max);
            DrawDashedLine(dc, new Point(plot.Left, y), new Point(plot.Right, y), Caution, 1);

            // Left-aligned label with a small backing plate: right alignment collided with the last bar.
            FormattedText goal = MakeText($"hedef {TextFormat.DurationCompact(GoalSeconds)}", 10, Caution);
            var plate = new Rect(plot.Left, y - goal.Height - 4, goal.Width + 8, goal.Height + 2);
            DrawRoundedRect(dc, plate, ResourceBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(0xEE, 0x1E, 0x1E, 0x1E)), 3);
            dc.DrawText(goal, new Point(plot.Left + 4, y - goal.Height - 3));
        }
    }

    private string FormatValue(double value)
        => string.IsNullOrWhiteSpace(UnitSuffix)
            ? TextFormat.DurationCompact(value)
            : $"{value:0}{UnitSuffix}";

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        Point position = e.GetPosition(this);
        int hit = -1;
        for (int i = 0; i < _barRects.Count; i++)
        {
            if (_barRects[i].Contains(position))
            {
                hit = i;
                break;
            }
        }

        if (hit >= 0 && Values is { } values && hit < values.Count)
        {
            string label = Labels is { } labels && hit < labels.Count ? labels[hit] : string.Empty;
            string formatted = FormatValue(values[hit]);
            ToolTip = string.IsNullOrEmpty(label) ? formatted : $"{label} · {formatted}";
        }
        else
        {
            ToolTip = null;
        }

        if (hit != _hovered)
        {
            _hovered = hit;
            InvalidateVisual();
        }
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (_hovered != -1)
        {
            _hovered = -1;
            ToolTip = null;
            InvalidateVisual();
        }
    }
}
