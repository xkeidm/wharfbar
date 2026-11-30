using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WharfBeing.Services;
using WharfBeing.ViewModels;

namespace WharfBeing.Views.Pages;

/// <summary>
/// Focus page host: wires the shared services to <see cref="FocusViewModel"/> and owns the one-second
/// timer that keeps the ring and the remaining time moving while a session runs.
/// </summary>
public partial class FocusPage : Page
{
    private readonly FocusViewModel _viewModel = new();
    private readonly DispatcherTimer _timer;
    private bool _subscribed;
    private bool _wasRunning;

    public FocusPage()
    {
        InitializeComponent();
        DataContext = _viewModel;

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _timer.Tick += OnTimerTick;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Subscribe();
        _wasRunning = AppServices.Focus.IsRunning;
        _viewModel.Refresh();
        SyncTimer();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Unsubscribe();
        _timer.Stop();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            _wasRunning = AppServices.Focus.IsRunning;
            _viewModel.Refresh();
            SyncTimer();
        }
        else
        {
            _timer.Stop();
        }
    }

    private void Subscribe()
    {
        if (_subscribed)
        {
            return;
        }

        _subscribed = true;
        AppServices.DataChanged += OnDataChanged;
        AppServices.Settings.Changed += OnSettingsChanged;
        AppServices.Focus.StateChanged += OnFocusStateChanged;
    }

    private void Unsubscribe()
    {
        if (!_subscribed)
        {
            return;
        }

        _subscribed = false;
        AppServices.DataChanged -= OnDataChanged;
        AppServices.Settings.Changed -= OnSettingsChanged;
        AppServices.Focus.StateChanged -= OnFocusStateChanged;
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => OnDataChanged();

    private void OnDataChanged()
    {
        if (!IsVisible)
        {
            return;
        }

        Dispatcher.BeginInvoke(new Action(() => _viewModel.Refresh()));
    }

    /// <summary>
    /// Raised once per second while a session runs, plus on start / pause / stop. A full refresh only
    /// happens when the session started or stopped; per-second ticks stay cheap (no database reads).
    /// </summary>
    private void OnFocusStateChanged()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _viewModel.Tick();

            bool running = AppServices.Focus.IsRunning;
            if (running != _wasRunning)
            {
                _wasRunning = running;
                _viewModel.Refresh();
            }

            SyncTimer();
        }));
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        _viewModel.Tick();
        SyncTimer();
    }

    private void SyncTimer()
    {
        bool shouldRun = IsVisible && AppServices.Focus.IsRunning;
        if (shouldRun && !_timer.IsEnabled)
        {
            _timer.Start();
        }
        else if (!shouldRun && _timer.IsEnabled)
        {
            _timer.Stop();
        }
    }
}
