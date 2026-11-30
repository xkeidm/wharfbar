using System.Windows.Media;
using WharfBeing.Models;

namespace WharfBeing.ViewModels;

/// <summary>The period selector at the top of the applications page.</summary>
public enum AppsPeriod
{
    Today = 0,
    Week = 1,
    ThirtyDays = 2,
}

/// <summary>
/// One row of the applications list. Wraps the shared, sealed <see cref="AppRowViewModel"/> (so every
/// app list formats the same way) and adds the selection flag this page's master/detail layout needs.
/// </summary>
public sealed class AppsRowItem : ObservableObject
{
    private bool _isSelected;

    public AppsRowItem(AppRowViewModel row) => Row = row;

    public AppRowViewModel Row { get; }

    public string AppKey => Row.AppKey;

    public string DisplayName => Row.DisplayName;

    public string? ExePath => Row.ExePath;

    public AppCategory Category => Row.Category;

    public string CategoryName => Row.CategoryName;

    public ImageSource? Icon => Row.Icon;

    public string DurationText => Row.DurationText;

    public double SharePercent => Row.SharePercent;

    public string ShareText => Row.ShareText;

    public double BarPercent => Row.BarPercent;

    public bool HasLimit => Row.HasLimit;

    public bool IsOverLimit => Row.IsOverLimit;

    public string LimitText => Row.LimitText;

    public double LimitPercent => Row.LimitPercent;

    public bool IsExcluded => Row.IsExcluded;

    /// <summary>True while this row is the one whose detail is shown in the right-hand panel.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
