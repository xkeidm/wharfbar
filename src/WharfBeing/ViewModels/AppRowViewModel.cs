using System.Windows.Media;
using WharfBeing.Models;
using WharfBeing.Services;

namespace WharfBeing.ViewModels;

/// <summary>
/// Presentation wrapper for one app row (dashboard "en çok kullanılanlar", apps list, weekly top).
/// Keeps formatting and bar widths out of XAML so every list looks the same.
/// </summary>
public sealed class AppRowViewModel : ObservableObject
{
    public AppRowViewModel(AppUsageItem item, double maxSeconds = 0, int rangeDays = 1)
    {
        Item = item;
        AppKey = item.AppKey;
        DisplayName = string.IsNullOrWhiteSpace(item.DisplayName) ? "Bilinmeyen uygulama" : item.DisplayName;
        Category = item.Category;
        CategoryName = CategoryInfo.Name(item.Category);
        Icon = item.Icon ?? AppServices.Icons.GetIcon(item.ExePath, item.Category);
        ExePath = item.ExePath;
        Seconds = item.Seconds;
        DurationText = TextFormat.Duration(item.Seconds);
        DurationCompact = TextFormat.DurationCompact(item.Seconds);
        SharePercent = item.SharePercent;
        ShareText = $"%{item.SharePercent:0}";
        DailySeconds = item.DailySeconds;
        RangeDays = rangeDays;

        double max = maxSeconds > 0 ? maxSeconds : item.Seconds;
        BarPercent = max <= 0 ? 0 : Math.Clamp(item.Seconds / max * 100d, item.Seconds > 0 ? 2 : 0, 100);

        HasLimit = item.HasLimit;
        IsOverLimit = item.IsOverLimit;
        LimitMinutes = item.LimitMinutes;
        LimitText = item.LimitMinutes is { } minutes ? $"{minutes} dk sınır" : string.Empty;
        LimitPercent = item.LimitMinutes is { } limit && limit > 0
            ? Math.Clamp(item.Seconds / (limit * 60d) * 100d, 0, 100)
            : 0;

        ShowTrend = item.PreviousSeconds > 60;
        TrendPercent = item.TrendPercent;
        TrendText = TextFormat.TrendWithArrow(item.TrendPercent);
        TrendCaption = rangeDays > 1 ? "önceki döneme göre" : "düne göre";
        IsExcluded = item.IsExcluded;
    }

    public AppUsageItem Item { get; }

    public string AppKey { get; }

    public string DisplayName { get; }

    public string? ExePath { get; }

    public AppCategory Category { get; }

    public string CategoryName { get; }

    public ImageSource? Icon { get; }

    public double Seconds { get; }

    public string DurationText { get; }

    public string DurationCompact { get; }

    public double SharePercent { get; }

    public string ShareText { get; }

    public IReadOnlyList<double> DailySeconds { get; }

    public int RangeDays { get; }

    public double BarPercent { get; }

    public bool HasLimit { get; }

    public bool IsOverLimit { get; }

    public int? LimitMinutes { get; }

    public string LimitText { get; }

    public double LimitPercent { get; }

    public bool IsExcluded { get; }

    public bool ShowTrend { get; }

    public double TrendPercent { get; }

    public string TrendText { get; }

    public string TrendCaption { get; }

    /// <summary>True when this row is inside the compact dashboard list.</summary>
    public bool IsCompact => RangeDays <= 1;
}
