using System.Windows;
using System.Windows.Controls;
using WharfBeing.Models;
using WharfBeing.Services;
using WharfBeing.ViewModels;

namespace WharfBeing.Views.Pages;

public partial class AppsPage : Page
{
    private readonly AppsViewModel _viewModel = new();
    private bool _subscribed;

    public AppsPage()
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

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox box)
        {
            _viewModel.SearchText = box.Text;
        }

        _viewModel.Refresh();
    }

    private void OnPeriodChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag } && Enum.TryParse(tag, out AppsPeriod period))
        {
            _viewModel.SetPeriod(period);
        }
    }

    private void OnCategoryFilterChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: AppCategory category })
        {
            _viewModel.SetCategoryFilter(category);
        }
        else
        {
            _viewModel.SetCategoryFilter(null);
        }
    }
}
