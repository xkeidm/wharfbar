using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using WharfBeing.Models;
using WharfBeing.Services;
using Wpf.Ui.Controls;

namespace WharfBeing.Converters;

/// <summary>AppCategory -> frozen category brush / soft tint / glyph.</summary>
public sealed class CategoryBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is AppCategory category ? CategoryInfo.Brush(category) : CategoryInfo.Brush(AppCategory.Other);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class CategorySoftBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is AppCategory category ? CategoryInfo.SoftBrush(category) : CategoryInfo.SoftBrush(AppCategory.Other);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class CategoryNameConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is AppCategory category ? CategoryInfo.Name(category) : CategoryInfo.Name(AppCategory.Other);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>AppCategory -> WPF-UI SymbolRegular for ui:SymbolIcon Symbol="{Binding ..., Converter=...}".</summary>
public sealed class CategorySymbolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        AppCategory category = value is AppCategory parsed ? parsed : AppCategory.Other;
        return Enum.TryParse(CategoryInfo.Symbol(category), out SymbolRegular symbol) ? symbol : SymbolRegular.Apps24;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>True -> Visible, False -> Collapsed. ConverterParameter=invert flips.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        if (parameter is string text && text.Equals("invert", StringComparison.OrdinalIgnoreCase))
        {
            flag = !flag;
        }

        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is Visibility visible && visible == Visibility.Visible;
}

/// <summary>Value != null -> Visible (ConverterParameter=invert flips).</summary>
public sealed class NotNullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool present = value is not null;
        if (parameter is string text && text.Equals("invert", StringComparison.OrdinalIgnoreCase))
        {
            present = !present;
        }

        return present ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Non-empty string -> Visible (ConverterParameter=invert flips).</summary>
public sealed class TextToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool present = value is string text && !string.IsNullOrWhiteSpace(text);
        if (parameter is string mode && mode.Equals("invert", StringComparison.OrdinalIgnoreCase))
        {
            present = !present;
        }

        return present ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Seconds -> "2 sa 14 dk". Parameter "compact" -> "2s 14d".</summary>
public sealed class DurationConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double seconds = value switch
        {
            double d => d,
            float f => f,
            int i => i,
            long l => l,
            _ => 0,
        };

        return parameter switch
        {
            "compact" => TextFormat.DurationCompact(seconds),
            "minutes" => TextFormat.Minutes((int)Math.Round(seconds / 60d)),
            _ => TextFormat.Duration(seconds),
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>0-100 percent -> width inside a fixed-width track (parameter = track width).</summary>
public sealed class PercentToWidthConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double percent = value is double d ? d : 0;
        double track = 100;
        if (parameter is string text && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
        {
            track = parsed;
        }

        return Math.Clamp(percent, 0, 100) / 100d * track;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Trend percent -> brush: up (more usage) is a caution colour, down is positive.</summary>
public sealed class TrendBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double percent = value is double d ? d : 0;
        string key = Math.Abs(percent) < 1
            ? "TextFillColorSecondaryBrush"
            : percent > 0
                ? "SystemFillColorCautionBrush"
                : "SystemFillColorSuccessBrush";
        return Application.Current?.TryFindResource(key) as Brush
               ?? new SolidColorBrush(percent > 0 ? Color.FromRgb(0xF2, 0x8C, 0x28) : Color.FromRgb(0x2F, 0xB3, 0x7A));
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>InsightTone -> accent brush for the insight card glyph.</summary>
public sealed class InsightToneBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        InsightTone tone = value is InsightTone parsed ? parsed : InsightTone.Neutral;
        string key = tone switch
        {
            InsightTone.Positive => "SystemFillColorSuccessBrush",
            InsightTone.Warning => "SystemFillColorCautionBrush",
            InsightTone.Critical => "SystemFillColorCriticalBrush",
            _ => "SystemAccentBrush",
        };
        return Application.Current?.TryFindResource(key) as Brush ?? CategoryInfo.Brush(AppCategory.Productivity);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Limit usage percent -> normal / near / exceeded brush.</summary>
public sealed class LimitBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double usedPercent = value is double d ? d : 0;
        string key = usedPercent >= 100
            ? "SystemFillColorCriticalBrush"
            : usedPercent >= 80
                ? "SystemFillColorCautionBrush"
                : "SystemAccentBrush";
        return Application.Current?.TryFindResource(key) as Brush ?? CategoryInfo.Brush(AppCategory.Development);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>0-100 -> percentage label "68%".</summary>
public sealed class PercentTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double percent = value switch
        {
            double d => d,
            int i => i,
            _ => 0,
        };
        return $"%{Math.Clamp(percent, 0, 999):0}";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Boolean -> accent / secondary brush.</summary>
public sealed class BoolBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        return Application.Current?.TryFindResource(flag ? "SystemAccentBrush" : "TextFillColorSecondaryBrush") as Brush
               ?? Brushes.Gray;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Fluent symbol name ("Sparkle24") -> SymbolRegular for insight cards.</summary>
public sealed class SymbolNameConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is string name && Enum.TryParse(name, out SymbolRegular symbol) ? symbol : SymbolRegular.Sparkle24;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>0-100 percent -> GridLength star (fill) or complement star (ConverterParameter=rest).</summary>
public sealed class PercentStarConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double percent = value is double d ? Math.Clamp(d, 0, 100) : 0;
        bool remainder = parameter is string text && text.Equals("rest", StringComparison.OrdinalIgnoreCase);
        if (remainder)
        {
            percent = 100 - percent;
        }

        return new GridLength(Math.Max(percent, 0.0001), GridUnitType.Star);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
