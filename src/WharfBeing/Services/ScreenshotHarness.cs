using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using WharfBeing.Models;
using Wpf.Ui.Appearance;

namespace WharfBeing.Services;

/// <summary>
/// Dev-only visual QA harness (<c>--screenshot[=&lt;dir&gt;]</c>): shows the shell off-screen, renders
/// every page to PNG and exits. Nothing appears on the user's desktop, so screenshots can be taken
/// while the machine is in use. The Mica backdrop is simulated with the current desktop wallpaper
/// (blurred + tinted) because RenderTargetBitmap cannot read the DWM backdrop.
/// </summary>
internal static class ScreenshotHarness
{
    private static readonly string[] Pages =
    [
        "dashboard", "apps", "weekly", "focus", "limits", "settings",
    ];

    internal static async Task RunAsync(Window shell, string outDirectory)
    {
        Directory.CreateDirectory(outDirectory);
        shell.ShowActivated = false;
        shell.Left = -6000;
        shell.Top = -6000;
        shell.Width = 1200;
        shell.Height = 800;
        shell.Show();
        await Task.Delay(800);

        ImageSource? wallpaper = LoadWallpaper();

        // Screenshots should look like the real Mica backdrop for the active theme.
        bool dark = AppServices.Theme.Current == ApplicationTheme.Dark;

        // Windows clamps a window to the monitor work area, so ask for the tallest size that fits and
        // keep both passes at a deterministic height.
        double tallHeight = Math.Max(720, Math.Min(1500, SystemParameters.WorkArea.Height));

        // Pass 1: the real shell size. Pass 2: the tallest window that fits so more content is visible.
        foreach ((string suffix, double width, double height) in new[]
                 {
                     (string.Empty, 1200d, 800d),
                     ("-full", 1240d, tallHeight),
                 })
        {
            shell.Width = width;
            shell.Height = height;

            // The OS may clamp or animate the window on a multi-monitor/DPI setup; wait until the
            // client area settles so every page is captured at exactly the same size.
            for (int i = 0; i < 40; i++)
            {
                await Task.Delay(50);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (shell.Content is FrameworkElement content
                    && Math.Abs(content.ActualWidth - width) < 1
                    && Math.Abs(content.ActualHeight - height) < 1)
                {
                    break;
                }
            }

            await Task.Delay(400);

            foreach (string key in Pages)
            {
                AppServices.Navigation.Navigate(key);
                await Task.Delay(900);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await Task.Delay(250);

                string file = Path.Combine(outDirectory, $"{key}{suffix}.png");
                TryRender(shell, wallpaper, file, dark);
            }
        }

        // The gentle block window is only shown when a limit is exceeded; render it here so the
        // "nazik engel" design is verifiable without actually triggering a limit.
        try
        {
            var request = new ShieldRequest(
                "demo-rule",
                "Discord",
                60,
                79 * 60,
                "Chat24",
                AppCategory.Social,
                "exe:discord");
            var shield = new WharfBeing.Views.ShieldWindow(request)
            {
                ShowActivated = false,
                Left = -6000,
                Top = -6000,
                Width = 1200,
                Height = 800,
            };
            shield.Show();
            await Task.Delay(600);
            TryRender(shield, wallpaper, Path.Combine(outDirectory, "shield.png"), dark: true);
            shield.ForceClose();
        }
        catch (Exception ex)
        {
            CrashLog.Write("screenshot-shield", ex);
        }

        Application.Current.Shutdown();
    }

    private static void TryRender(Window shell, ImageSource? wallpaper, string file, bool dark)
    {
        try
        {
            if (shell.Content is not FrameworkElement root || root.ActualWidth < 10)
            {
                CrashLog.WriteLine($"screenshot: no layout for {file}");
                return;
            }

            DpiScale dpi = VisualTreeHelper.GetDpi(root);
            int width = (int)Math.Round(root.ActualWidth * dpi.DpiScaleX);
            int height = (int)Math.Round(root.ActualHeight * dpi.DpiScaleY);

            var content = new RenderTargetBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
            content.Render(root);

            var composed = new RenderTargetBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                Color baseColor = dark ? Color.FromRgb(0x1A, 0x1D, 0x22) : Color.FromRgb(0xEC, 0xED, 0xEF);
                dc.DrawRectangle(new SolidColorBrush(baseColor), null, new Rect(0, 0, width, height));
                if (wallpaper is not null)
                {
                    // Downscaled + stretched wallpaper reads as the Mica blur.
                    var small = new RenderTargetBitmap(Math.Max(8, width / 10), Math.Max(8, height / 10), 96, 96, PixelFormats.Pbgra32);
                    var wallpaperVisual = new DrawingVisual();
                    using (DrawingContext wdc = wallpaperVisual.RenderOpen())
                    {
                        wdc.DrawImage(wallpaper, new Rect(0, 0, width / 10d, height / 10d));
                        Color tint = dark ? Color.FromRgb(0x10, 0x12, 0x16) : Color.FromRgb(0xF4, 0xF5, 0xF7);
                        byte alpha = dark ? (byte)0xB8 : (byte)0xDC;
                        wdc.DrawRectangle(new SolidColorBrush(Color.FromArgb(alpha, tint.R, tint.G, tint.B)), null, new Rect(0, 0, width / 10d, height / 10d));
                    }

                    small.Render(wallpaperVisual);
                    dc.DrawImage(small, new Rect(0, 0, width, height));
                }

                dc.DrawImage(content, new Rect(0, 0, width, height));
            }

            composed.Render(visual);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(composed));
            using FileStream stream = File.Create(file);
            encoder.Save(stream);
            CrashLog.WriteLine($"screenshot: wrote {Path.GetFileName(file)} ({width}x{height}, root {root.ActualWidth:0}x{root.ActualHeight:0})");
        }
        catch (Exception ex)
        {
            CrashLog.Write($"screenshot-render:{file}", ex);
        }
    }

    private static ImageSource? LoadWallpaper()
    {
        try
        {
            object? value = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallPaper", null);
            if (value is string path && File.Exists(path))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.UriSource = new Uri(path, UriKind.Absolute);
                image.EndInit();
                image.Freeze();
                return image;
            }
        }
        catch
        {
            // Fall back to the plain colour.
        }

        return null;
    }
}
