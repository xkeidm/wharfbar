using System.Windows;
using System.Windows.Controls;
using WharfBeing.Services;
using WharfBeing.ViewModels;

namespace WharfBeing.Views.Pages;

/// <summary>Limits page host: binds <see cref="LimitsViewModel"/> and re-reads services on change.</summary>
public partial class LimitsPage : Page
{
    private readonly LimitsViewModel _viewModel = new();
    private bool _subscribed;

    public LimitsPage()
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

        Dispatcher.BeginInvoke(new Action(() => _viewModel.Refresh()));
    }
}
