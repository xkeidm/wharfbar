using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WharfBeing.Services;
using WharfBeing.ViewModels;

namespace WharfBeing.Views.Pages;

public partial class SettingsPage : Page
{
    private readonly SettingsViewModel _viewModel = new();
    private bool _subscribed;
    private bool _refreshQueued;

    public SettingsPage()
    {
        InitializeComponent();
        DataContext = _viewModel;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Subscribe();
        _viewModel.Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Unsubscribe();
        _viewModel.OnPageHidden();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            _viewModel.Refresh();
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
        ThemeService.Applied += OnThemeApplied;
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
        ThemeService.Applied -= OnThemeApplied;
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => QueueRefresh();

    private void OnThemeApplied(object? sender, EventArgs e) => QueueRefresh();

    private void OnDataChanged() => QueueRefresh();

    /// <summary>Coalesces bursts of change events (a settings save also raises a theme event) into one refresh.</summary>
    private void QueueRefresh()
    {
        if (!IsVisible || _refreshQueued)
        {
            return;
        }

        _refreshQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _refreshQueued = false;
            if (IsVisible)
            {
                _viewModel.Refresh();
            }
        }));
    }

    private void OnAccentSwatchMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SettingsViewModel.AccentPreset preset })
        {
            _viewModel.SelectAccent(preset);
            e.Handled = true;
        }
    }
}
