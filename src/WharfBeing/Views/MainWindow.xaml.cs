using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WharfBeing.Services;
using WharfBeing.ViewModels;
using Wpf.Ui.Controls;

namespace WharfBeing.Views;

/// <summary>
/// Shell window. Closing hides to the tray (the tracker keeps running); the tray menu or the
/// settings page exits for real. Hosts the toasts the services raise.
/// </summary>
public partial class MainWindow : FluentWindow
{
    private readonly ShellViewModel _viewModel = new();
    private readonly DispatcherTimer _chipTimer;
    private readonly Queue<AppNotification> _toastQueue = new();
    private DispatcherTimer? _toastTimer;
    private bool _allowClose;
    private bool _toastVisible;
    private bool _hideHintShown;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/WharfBeing.png"));

        AppServices.Navigation.Attach(NavView);
        AppServices.Focus.StateChanged += OnFocusStateChanged;
        AppServices.Settings.Changed += OnSettingsChanged;
        AppServices.DataChanged += OnDataChanged;
        AppServices.ShowWindowRequested += () => (Application.Current as App)?.ShowShell();

        _chipTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            if (AppServices.Focus.IsRunning)
            {
                _viewModel.ApplyFocusState();
            }
        }, Dispatcher);
        _chipTimer.Start();

        Loaded += OnLoaded;
        Closing += OnWindowClosing;
        PreviewKeyDown += OnPreviewKeyDown;
        StateChanged += OnWindowStateChanged;
    }

    internal void AllowClose() => _allowClose = true;

    private void OnTogglePane(object sender, RoutedEventArgs e) => TogglePane();

    /// <summary>Collapses or expands the left navigation pane (Windows-style hamburger in the title bar).</summary>
    private void TogglePane() => NavView.IsPaneOpen = !NavView.IsPaneOpen;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        HidePaneTopSeparator();

        if (AppServices.Navigation.CurrentKey is { Length: > 0 } key)
        {
            AppServices.Navigation.Navigate(key);
        }
        else
        {
            AppServices.Navigation.Navigate("dashboard");
        }
    }

    /// <summary>
    /// Windows 11's navigation pane has no divider under the pane header; WPF-UI always renders one,
    /// so hide the template part instead of letting it break the native look.
    /// </summary>
    private void HidePaneTopSeparator()
    {
        if (NavView.Template?.FindName("PART_TopSeparator", NavView) is FrameworkElement separator)
        {
            separator.Opacity = 0;
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && AppServices.Settings.Current.ShowTrayIcon)
        {
            Hide();
            ShowTrayHint();
        }
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowClose || Application.Current is not App app || app.IsExiting)
        {
            return;
        }

        if (!AppServices.Settings.Current.ShowTrayIcon)
        {
            // No tray icon: hiding would strand the app. Treat close as exit.
            e.Cancel = true;
            app.RequestExit();
            return;
        }

        e.Cancel = true;
        Hide();
        ShowTrayHint();
    }

    private void ShowTrayHint()
    {
        if (_hideHintShown)
        {
            return;
        }

        _hideHintShown = true;
        ShowToast(new AppNotification(
            "Arka planda çalışıyor",
            "WharfBeing kullanımını kaydetmeye devam ediyor. Ayarlara tepsi simgesinden de ulaşabilirsin.",
            NotificationKind.Info,
            DateTime.UtcNow));
    }

    private void OnFocusStateChanged() => _viewModel.ApplyFocusState();

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            AppServices.Theme.ApplyFromSettings();
            HidePaneTopSeparator();
            _viewModel.Refresh();
        }));
    }

    private void OnDataChanged() => _viewModel.Refresh();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            string? key = e.Key switch
            {
                Key.D1 or Key.NumPad1 => "dashboard",
                Key.D2 or Key.NumPad2 => "apps",
                Key.D3 or Key.NumPad3 => "weekly",
                Key.D4 or Key.NumPad4 => "focus",
                Key.D5 or Key.NumPad5 => "limits",
                Key.D6 or Key.NumPad6 => "settings",
                _ => null,
            };

            if (key is not null)
            {
                AppServices.Navigation.Navigate(key);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.P)
            {
                (Application.Current as App)?.TogglePause();
                e.Handled = true;
            }
            else if (e.Key == Key.B)
            {
                TogglePane();
                e.Handled = true;
            }
        }
        else if (e.Key == Key.F5)
        {
            AppServices.RaiseDataChanged();
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ toasts

    internal void ShowToast(AppNotification notification)
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => ShowToast(notification));
            return;
        }

        _toastQueue.Enqueue(notification);
        if (!_toastVisible)
        {
            ShowNextToast();
        }
    }

    private void ShowNextToast()
    {
        if (_toastQueue.Count == 0)
        {
            HideToast();
            return;
        }

        AppNotification notification = _toastQueue.Dequeue();
        ToastTitle.Text = notification.Title;
        ToastBody.Text = notification.Body;
        ToastIcon.Symbol = notification.Kind switch
        {
            NotificationKind.Success => SymbolRegular.CheckmarkCircle24,
            NotificationKind.Warning => SymbolRegular.Warning24,
            NotificationKind.Critical => SymbolRegular.DismissCircle24,
            _ => SymbolRegular.Info24,
        };
        ToastIcon.Foreground = notification.Kind switch
        {
            NotificationKind.Success => Resource("SystemFillColorSuccessBrush", Color.FromRgb(0x2F, 0xB3, 0x7A)),
            NotificationKind.Warning => Resource("SystemFillColorCautionBrush", Color.FromRgb(0xF2, 0x8C, 0x28)),
            NotificationKind.Critical => Resource("SystemFillColorCriticalBrush", Color.FromRgb(0xD1, 0x34, 0x38)),
            _ => Resource("AccentFillColorDefaultBrush", Color.FromRgb(0x4D, 0x7D, 0xFF)),
        };

        _toastVisible = true;
        ToastBorder.IsHitTestVisible = true;
        var transform = new TranslateTransform(0, 10);
        ToastBorder.RenderTransform = transform;
        ToastBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
        transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });

        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer(TimeSpan.FromSeconds(7), DispatcherPriority.Background, (_, _) =>
        {
            _toastTimer?.Stop();
            ShowNextToast();
        }, Dispatcher);
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastVisible = false;
        var animation = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160));
        animation.Completed += (_, _) => ToastBorder.IsHitTestVisible = false;
        ToastBorder.BeginAnimation(OpacityProperty, animation);
    }

    private void OnToastClose(object sender, RoutedEventArgs e)
    {
        _toastTimer?.Stop();
        _toastQueue.Clear();
        HideToast();
    }

    private static Brush Resource(string key, Color fallback)
        => Application.Current?.TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
}
