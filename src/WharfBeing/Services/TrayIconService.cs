using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using WharfBeing.Models;
using WharfBeing.Native;
using Wpf.Ui.Controls;
using UiMenuItem = Wpf.Ui.Controls.MenuItem;
using WpfMenuItem = System.Windows.Controls.MenuItem;

namespace WharfBeing.Services;

/// <summary>
/// The tray presence: icon, tooltip with today's total, and a Fluent context menu with the quick
/// actions (open, focus session, pause tracking, settings, exit).
/// </summary>
internal sealed class TrayIconService : IDisposable
{
    private readonly TrayIconHost _host;
    private readonly SettingsService _settings;
    private readonly Window _menuAnchor;
    private readonly ContextMenu _menu;
    private readonly Action _openAction;
    private readonly Action _settingsAction;
    private readonly Action _focusAction;
    private readonly Action _togglePauseAction;
    private readonly Action _exitAction;
    private readonly Action? _summaryAction;

    private DateTime _lastTooltipUpdate = DateTime.MinValue;
    private string _lastTooltip = string.Empty;
    private UiMenuItem? _pauseItem;
    private UiMenuItem? _statusItem;

    internal TrayIconService(
        SettingsService settings,
        Action openAction,
        Action settingsAction,
        Action focusAction,
        Action togglePauseAction,
        Action exitAction,
        Action? summaryAction = null)
    {
        _settings = settings;
        _openAction = openAction;
        _settingsAction = settingsAction;
        _focusAction = focusAction;
        _togglePauseAction = togglePauseAction;
        _exitAction = exitAction;
        _summaryAction = summaryAction;

        _menuAnchor = new Window
        {
            Width = 1,
            Height = 1,
            Left = -32000,
            Top = -32000,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            Content = null,
        };

        _menu = BuildMenu();
        _menu.Closed += (_, _) => _menuAnchor.Hide();

        _host = new TrayIconHost("WharfBeing · Dijital denge");
        _host.LeftClick += () => _openAction();
        _host.DoubleClick += () => _openAction();
        _host.RightClick += point => ShowMenu(point);
    }

    internal bool IsVisible => true;

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu
        {
            Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint,
            StaysOpen = false,
        };

        _statusItem = new UiMenuItem
        {
            Header = "Bugün henüz veri yok",
            IsEnabled = false,
            Icon = new SymbolIcon { Symbol = SymbolRegular.Clock24 },
        };
        _ = menu.Items.Add(_statusItem);
        _ = menu.Items.Add(new SeparatorMenuItem());

        var open = new UiMenuItem { Header = "WharfBeing'i aç", Icon = new SymbolIcon { Symbol = SymbolRegular.Home24 } };
        open.Click += (_, _) => Run(_openAction);
        _ = menu.Items.Add(open);

        var summary = new UiMenuItem { Header = "Bugünün özeti", Icon = new SymbolIcon { Symbol = SymbolRegular.DataPie24 } };
        summary.Click += (_, _) => Run(_summaryAction ?? _openAction);
        _ = menu.Items.Add(summary);

        var focus = new UiMenuItem { Header = "Odak seansı (25 dk)", Icon = new SymbolIcon { Symbol = SymbolRegular.Timer24 } };
        focus.Click += (_, _) => Run(_focusAction);
        _ = menu.Items.Add(focus);

        _pauseItem = new UiMenuItem
        {
            Header = _settings.Current.TrackingEnabled ? "Takibi duraklat" : "Takibi sürdür",
            Icon = new SymbolIcon { Symbol = _settings.Current.TrackingEnabled ? SymbolRegular.Pause24 : SymbolRegular.Play24 },
        };
        _pauseItem.Click += (_, _) => Run(_togglePauseAction);
        _ = menu.Items.Add(_pauseItem);

        _ = menu.Items.Add(new SeparatorMenuItem());

        var settingsItem = new UiMenuItem { Header = "Ayarlar", Icon = new SymbolIcon { Symbol = SymbolRegular.Settings24 } };
        settingsItem.Click += (_, _) => Run(_settingsAction);
        _ = menu.Items.Add(settingsItem);

        var exit = new UiMenuItem { Header = "Çıkış", Icon = new SymbolIcon { Symbol = SymbolRegular.Power24 } };
        exit.Click += (_, _) => Run(_exitAction);
        _ = menu.Items.Add(exit);

        return menu;
    }

    private void Run(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            CrashLog.Write("tray-action", ex);
        }
    }

    private void ShowMenu(TrayIconHost.CursorPoint point)
    {
        _ = point;
        try
        {
            if (_menu is null)
            {
                return;
            }

            _menuAnchor.Show();
            _menuAnchor.Activate();
            IntPtr hwnd = new WindowInteropHelper(_menuAnchor).EnsureHandle();
            _ = Win32.SetForegroundWindow(hwnd);

            if (_pauseItem is not null)
            {
                bool enabled = _settings.Current.TrackingEnabled;
                _pauseItem.Header = enabled ? "Takibi duraklat" : "Takibi sürdür";
                _pauseItem.Icon = new SymbolIcon { Symbol = enabled ? SymbolRegular.Pause24 : SymbolRegular.Play24 };
            }

            _menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            _menu.PlacementTarget = _menuAnchor;
            _menu.IsOpen = true;
        }
        catch (Exception ex)
        {
            CrashLog.Write("tray-menu", ex);
            _menuAnchor.Hide();
        }
    }

    /// <summary>Updates tooltip + the "today" line in the menu, at most every 20 s.</summary>
    internal void UpdateStatus(double todaySeconds, string? activeApp)
    {
        if ((DateTime.UtcNow - _lastTooltipUpdate).TotalSeconds < 20)
        {
            return;
        }

        _lastTooltipUpdate = DateTime.UtcNow;
        string tooltip = $"WharfBeing · Bugün {TextFormat.Duration(todaySeconds)}";
        if (!string.IsNullOrEmpty(activeApp))
        {
            tooltip += $" · {activeApp}";
        }

        if (!string.Equals(tooltip, _lastTooltip, StringComparison.Ordinal))
        {
            _lastTooltip = tooltip;
            _host.SetTooltip(tooltip.Length > 120 ? tooltip[..120] : tooltip);
        }

        if (_statusItem is not null)
        {
            _statusItem.Header = $"Bugün {TextFormat.Duration(todaySeconds)}";
        }
    }

    internal void ShowBalloon(string title, string body, bool warning)
    {
        try
        {
            _host.ShowBalloon(title, body, warning);
        }
        catch (Exception ex)
        {
            CrashLog.Write("tray-balloon", ex);
        }
    }

    public void Dispose()
    {
        _menu.IsOpen = false;
        _host.Dispose();
        _menuAnchor.Close();
    }
}

/// <summary>A separator with the Fluent menu look; WPF-UI exposes <see cref="SymbolIcon"/> but not a menu separator item.</summary>
internal sealed class SeparatorMenuItem : WpfMenuItem
{
    internal SeparatorMenuItem()
    {
        IsEnabled = false;
        Height = 9;
        Focusable = false;
        Template = BuildTemplate();
    }

    private static ControlTemplate BuildTemplate()
    {
        var template = new ControlTemplate(typeof(SeparatorMenuItem));
        var factory = new FrameworkElementFactory(typeof(System.Windows.Controls.Border));
        factory.SetValue(Border.MarginProperty, new Thickness(10, 4, 10, 4));
        factory.SetValue(Border.HeightProperty, 1d);
        factory.SetValue(Border.BackgroundProperty, new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x28, 0x88, 0x88, 0x88)));
        template.VisualTree = factory;
        return template;
    }
}
