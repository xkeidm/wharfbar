using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WharfBeing.Models;
using WharfBeing.Native;
using Wpf.Ui.Controls;

namespace WharfBeing.Services;

/// <summary>
/// App icons for the lists: real shell icons when the exe exists, otherwise a category-tinted tile
/// with the category glyph so every row still reads at a glance.
/// </summary>
internal sealed class AppIconService
{
    private const int DefaultSize = 40;

    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly ConcurrentDictionary<string, ImageSource> _cache = new(StringComparer.OrdinalIgnoreCase);

    internal ImageSource GetIcon(string? exePath, AppCategory category, int size = DefaultSize)
    {
        string key = $"{(string.IsNullOrWhiteSpace(exePath) ? "?" : exePath.ToLowerInvariant())}|{(int)category}|{size}";
        return _cache.GetOrAdd(key, _ => Load(exePath, category, size));
    }

    private ImageSource Load(string? exePath, AppCategory category, int size)
    {
        if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath)
            && ShellIcon.TryExtract(exePath, size, out IntPtr hIcon))
        {
            try
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(
                    hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromWidthAndHeight(size, size));
                source.Freeze();
                return source;
            }
            catch
            {
                // Fall through to the generated tile.
            }
            finally
            {
                _ = Win32.DestroyIcon(hIcon);
            }
        }

        return BuildTile(category, size);
    }

    /// <summary>Category-tinted rounded tile with the category glyph (frozen, cached per key).</summary>
    internal ImageSource BuildTile(AppCategory category, int size = DefaultSize)
    {
        string key = $"tile|{(int)category}|{size}";
        return _cache.GetOrAdd(key, _ =>
        {
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                double radius = size * 0.28;
                var background = new SolidColorBrush(Color.FromArgb(0x26, CategoryInfo.PaletteColor(category).R, CategoryInfo.PaletteColor(category).G, CategoryInfo.PaletteColor(category).B));
                background.Freeze();
                dc.DrawRoundedRectangle(background, null, new Rect(0.5, 0.5, size - 1, size - 1), radius, radius);

                string glyph = GlyphFor(category);
                var brush = CategoryInfo.Brush(category);
                var formatted = new FormattedText(
                    glyph,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(GlyphFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                    size * 0.46,
                    brush,
                    1.0);
                dc.DrawText(formatted, new Point((size - formatted.Width) / 2, (size - formatted.Height) / 2));
            }

            var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        });
    }

    private static string GlyphFor(AppCategory category)
    {
        if (Enum.TryParse(CategoryInfo.Symbol(category), out SymbolRegular symbol))
        {
            int code = (int)symbol;
            return code <= 0xFFFF ? ((char)code).ToString() : char.ConvertFromUtf32(code);
        }

        return "\uE8FD";
    }

    /// <summary>Icon for a reserved key such as the desktop pseudo-app.</summary>
    internal ImageSource GetSpecialIcon(string appKey)
        => appKey switch
        {
            SpecialApps.Desktop => BuildTile(AppCategory.System),
            SpecialApps.Shell => BuildTile(AppCategory.System),
            _ => BuildTile(AppCategory.Other),
        };
}
