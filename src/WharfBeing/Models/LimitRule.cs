namespace WharfBeing.Models;

public enum LimitScope
{
    App = 0,
    Category = 1,
    Total = 2,
}

public enum LimitAction
{
    Notify = 0,
    Shield = 1,
    NotifyAndShield = 2,
}

/// <summary>A daily limit: per application, per category or for total screen time.</summary>
public sealed class LimitRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public LimitScope Scope { get; set; } = LimitScope.App;

    /// <summary>App key when <see cref="Scope"/> is <see cref="LimitScope.App"/>.</summary>
    public string? AppKey { get; set; }

    /// <summary>Category when <see cref="Scope"/> is <see cref="LimitScope.Category"/>.</summary>
    public AppCategory Category { get; set; } = AppCategory.Other;

    public int DailyMinutes { get; set; } = 60;

    /// <summary>Percent of the limit at which the gentle warning fires.</summary>
    public int WarnPercent { get; set; } = 80;

    public LimitAction Action { get; set; } = LimitAction.NotifyAndShield;

    public bool Enabled { get; set; } = true;

    public string Describe()
    {
        string target = Scope switch
        {
            LimitScope.App => AppKey ?? "?",
            LimitScope.Category => CategoryInfo.Name(Category),
            _ => "Toplam ekran süresi",
        };
        return $"{target} · {DailyMinutes} dk";
    }
}
