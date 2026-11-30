using System.Windows;
using System.Windows.Media;
using WharfBeing.Models;
using WharfBeing.Services;
using Wpf.Ui.Controls;

namespace WharfBeing.Views;

/// <summary>
/// Gentle full-screen block shown when a daily limit is exceeded. Two exits: a five-minute snooze or
/// closing for the day. Auto-closes after a minute so it can never trap the user.
/// </summary>
public partial class ShieldWindow : Window
{
    private readonly ShieldRequest _request;
    private readonly System.Windows.Threading.DispatcherTimer _autoClose;

    internal ShieldWindow(ShieldRequest request)
    {
        _request = request;
        InitializeComponent();
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = SystemParameters.WorkArea.Left;
        Top = SystemParameters.WorkArea.Top;
        Width = SystemParameters.WorkArea.Width;
        Height = SystemParameters.WorkArea.Height;

        TargetName.Text = request.TargetName;
        LimitText.Text = $"Günlük sınırın {request.LimitMinutes} dakika";
        UsedText.Text = $"Bugün bu hedefe {TextFormat.Duration(request.UsedSeconds)} harcadın.";
        SymbolIcon.Symbol = Enum.TryParse(request.Symbol, out SymbolRegular symbol) ? symbol : SymbolRegular.Shield24;
        RemainingText.Text = request.Category is { } category
            ? $"{CategoryInfo.Name(category)} kategorisinde günlük sınırına ulaştın."
            : "Bugünlük bu kadar. Yarın kaldığın yerden devam edebilirsin.";

        _autoClose = new System.Windows.Threading.DispatcherTimer(
            TimeSpan.FromSeconds(60),
            System.Windows.Threading.DispatcherPriority.Normal,
            (_, _) => Close(),
            Dispatcher);
        _autoClose.Start();

        Loaded += (_, _) => Activate();
        MouseDown += (_, _) => DragMove();
    }

    private void OnSnooze(object sender, RoutedEventArgs e)
    {
        AppServices.Limits.Snooze(_request.RuleId, 5);
        Close();
    }

    private void OnDismiss(object sender, RoutedEventArgs e) => Close();

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        Close();
        (Application.Current as App)?.ShowShell();
        AppServices.Navigation.Navigate("limits");
    }

    internal void ForceClose()
    {
        _autoClose.Stop();
        Close();
    }
}
