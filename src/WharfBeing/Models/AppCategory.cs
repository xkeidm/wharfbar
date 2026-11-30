using System.Windows.Media;

namespace WharfBeing.Models;

/// <summary>Usage buckets the user sees in the donut, timeline and reports.</summary>
public enum AppCategory
{
    Productivity = 0,
    Development = 1,
    Social = 2,
    Entertainment = 3,
    Gaming = 4,
    Browser = 5,
    Reading = 6,
    Education = 7,
    System = 8,
    Other = 9,
}

/// <summary>
/// Fixed category presentation: Turkish labels, Fluent symbol names (WPF-UI <c>SymbolRegular</c>)
/// and chart colours. Colours are frozen brushes: they are deliberately theme-independent so a
/// chart keeps the same category identity in light and dark mode.
/// </summary>
public static class CategoryInfo
{
    public static IReadOnlyList<AppCategory> All { get; } =
    [
        AppCategory.Productivity,
        AppCategory.Development,
        AppCategory.Social,
        AppCategory.Entertainment,
        AppCategory.Gaming,
        AppCategory.Browser,
        AppCategory.Reading,
        AppCategory.Education,
        AppCategory.System,
        AppCategory.Other,
    ];

    public static string Name(AppCategory category) => category switch
    {
        AppCategory.Productivity => "Üretkenlik",
        AppCategory.Development => "Geliştirme",
        AppCategory.Social => "Sosyal",
        AppCategory.Entertainment => "Eğlence",
        AppCategory.Gaming => "Oyun",
        AppCategory.Browser => "Tarayıcı",
        AppCategory.Reading => "Okuma",
        AppCategory.Education => "Eğitim",
        AppCategory.System => "Sistem",
        _ => "Diğer",
    };

    /// <summary>WPF-UI symbol name; usable as <c>&lt;ui:SymbolIcon Symbol="{x:Static ...}" /&gt;</c>.</summary>
    public static string Symbol(AppCategory category) => category switch
    {
        AppCategory.Productivity => "Briefcase24",
        AppCategory.Development => "Code24",
        AppCategory.Social => "Chat24",
        AppCategory.Entertainment => "MoviesAndTv24",
        AppCategory.Gaming => "XboxController24",
        AppCategory.Browser => "Globe24",
        AppCategory.Reading => "BookOpen24",
        AppCategory.Education => "Certificate24",
        AppCategory.System => "Desktop24",
        _ => "Apps24",
    };

    public static Color PaletteColor(AppCategory category) => category switch
    {
        AppCategory.Productivity => Color.FromRgb(0x3B, 0x82, 0xF6),
        AppCategory.Development => Color.FromRgb(0x8B, 0x5C, 0xF6),
        AppCategory.Social => Color.FromRgb(0xEC, 0x48, 0x99),
        AppCategory.Entertainment => Color.FromRgb(0xF2, 0x8C, 0x28),
        AppCategory.Gaming => Color.FromRgb(0x2F, 0xB3, 0x7A),
        AppCategory.Browser => Color.FromRgb(0x22, 0xA5, 0xC9),
        AppCategory.Reading => Color.FromRgb(0xD6, 0x5A, 0x4A),
        AppCategory.Education => Color.FromRgb(0x63, 0x8D, 0xD9),
        AppCategory.System => Color.FromRgb(0x7A, 0x83, 0x94),
        _ => Color.FromRgb(0x98, 0xA0, 0xAB),
    };

    private static readonly Dictionary<AppCategory, SolidColorBrush> BrushCache = [];
    private static readonly Dictionary<AppCategory, SolidColorBrush> SoftBrushCache = [];

    public static SolidColorBrush Brush(AppCategory category)
    {
        if (!BrushCache.TryGetValue(category, out SolidColorBrush? brush))
        {
            brush = new SolidColorBrush(PaletteColor(category));
            brush.Freeze();
            BrushCache[category] = brush;
        }

        return brush;
    }

    /// <summary>12% tint used behind category icons.</summary>
    public static SolidColorBrush SoftBrush(AppCategory category)
    {
        if (!SoftBrushCache.TryGetValue(category, out SolidColorBrush? brush))
        {
            Color c = PaletteColor(category);
            brush = new SolidColorBrush(Color.FromArgb(0x24, c.R, c.G, c.B));
            brush.Freeze();
            SoftBrushCache[category] = brush;
        }

        return brush;
    }

    public static string Hex(AppCategory category) => $"#{PaletteColor(category).R:X2}{PaletteColor(category).G:X2}{PaletteColor(category).B:X2}";
}
