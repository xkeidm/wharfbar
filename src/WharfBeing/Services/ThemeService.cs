using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WharfBeing.Models;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace WharfBeing.Services;

/// <summary>
/// Applies light / dark / system theme plus the accent colour to the whole application, and tells
/// the custom-drawn charts to re-read their theme brushes.
/// </summary>
internal sealed class ThemeService
{
    private readonly SettingsService _settings;
    private bool _watchingSystem;

    internal ThemeService(SettingsService settings)
    {
        _settings = settings;
    }

    /// <summary>Raised after the theme dictionaries changed; chart controls invalidate themselves.</summary>
    internal static event EventHandler? Applied;

    internal ApplicationTheme Current { get; private set; } = ApplicationTheme.Dark;

    internal void ApplyFromSettings()
    {
        SettingsModel settings = _settings.Current;
        ApplicationTheme theme = settings.Theme switch
        {
            "light" => ApplicationTheme.Light,
            "dark" => ApplicationTheme.Dark,
            _ => ToApplicationTheme(ApplicationThemeManager.GetSystemTheme()),
        };

        Apply(theme);
        WatchSystemTheme();
    }

    /// <summary>Applies a theme without persisting it (dev-only <c>--theme=light|dark</c> visual QA).</summary>
    internal void ApplyForced(string theme)
    {
        Apply(string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase)
            ? ApplicationTheme.Light
            : ApplicationTheme.Dark);
    }

    private void Apply(ApplicationTheme theme)
    {
        SettingsModel settings = _settings.Current;
        try
        {
            ApplicationThemeManager.Apply(theme, WindowBackdropType.Mica, false);
            if (settings.UseSystemAccent)
            {
                ApplicationAccentColorManager.ApplySystemAccent();
            }
            else if (TryParseColor(settings.AccentColor, out Color accent))
            {
                ApplicationAccentColorManager.Apply(accent, theme, false, false);
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write("theme", ex);
        }

        Current = theme;
        Applied?.Invoke(this, EventArgs.Empty);
    }

    private static ApplicationTheme ToApplicationTheme(SystemTheme theme) => theme switch
    {
        SystemTheme.Light => ApplicationTheme.Light,
        SystemTheme.Dark => ApplicationTheme.Dark,
        _ => ApplicationTheme.Dark,
    };

    private void WatchSystemTheme()
    {
        if (_watchingSystem)
        {
            return;
        }

        _watchingSystem = true;
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category != UserPreferenceCategory.General)
            {
                return;
            }

            if (!string.Equals(_settings.Current.Theme, "system", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Dispatcher? dispatcher = Application.Current?.Dispatcher;
            dispatcher?.BeginInvoke(new Action(() => ApplyFromSettings()), DispatcherPriority.Normal);
        };
    }

    internal static bool TryParseColor(string? text, out Color color)
    {
        color = Colors.Transparent;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            object? converted = ColorConverter.ConvertFromString(text);
            if (converted is Color parsed)
            {
                color = parsed;
                return true;
            }
        }
        catch
        {
            // Ignore malformed custom colours.
        }

        return false;
    }
}
