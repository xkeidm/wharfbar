using System.Windows;
using System.Windows.Controls;
using WharfBeing.Services;
using WharfBeing.ViewModels;

namespace WharfBeing.Views.Pages;

public partial class DashboardPage : Page
{
    private readonly DashboardViewModel _viewModel = new();
    private bool _subscribed;

    public DashboardPage()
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

    private void OnUnloaded(object sender, RoutedEventArgs e) => Unsubscribe();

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
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => OnDataChanged();

    private void OnDataChanged()
    {
        if (!IsVisible)
        {
            return;
        }

        Dispatcher.BeginInvoke(new Action(_viewModel.Refresh));
    }
}
