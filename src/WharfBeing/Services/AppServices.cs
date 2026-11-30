using System.Windows.Threading;

namespace WharfBeing.Services;

/// <summary>
/// Composition root. A static locator is deliberate: pages are created by WPF-UI's navigation
/// (parameterless constructors) and there is exactly one instance of each service per process.
/// Initialized once in <see cref="App"/> before the first window is shown.
/// </summary>
internal static class AppServices
{
    internal static SettingsService Settings { get; private set; } = null!;

    internal static UsageRepository Repository { get; private set; } = null!;

    internal static UsageAggregator Aggregator { get; private set; } = null!;

    internal static CategoryCatalog Catalog { get; private set; } = null!;

    internal static AppIconService Icons { get; private set; } = null!;

    internal static TrackingEngine Tracking { get; private set; } = null!;

    internal static LimitEngine Limits { get; private set; } = null!;

    internal static FocusService Focus { get; private set; } = null!;

    internal static AlertService Alerts { get; private set; } = null!;

    internal static ExportService Export { get; private set; } = null!;

    internal static ThemeService Theme { get; private set; } = null!;

    internal static NavigationService Navigation { get; private set; } = null!;

    internal static AutostartService Autostart { get; private set; } = null!;

    internal static TrayIconService? Tray { get; private set; }

    /// <summary>Raised when the shell should refresh everything (data changed, settings saved).</summary>
    internal static event Action? DataChanged;

    /// <summary>Raised when a page wants the main window shown.</summary>
    internal static event Action? ShowWindowRequested;

    internal static void Initialize(Dispatcher dispatcher)
    {
        Settings = new SettingsService();
        Repository = new UsageRepository(AppPaths.DatabasePath);
        Catalog = new CategoryCatalog(Settings);
        Icons = new AppIconService();
        Aggregator = new UsageAggregator(Repository, Settings, Icons, Catalog);
        Alerts = new AlertService();
        Tracking = new TrackingEngine(Repository, Settings, Catalog, dispatcher);
        Limits = new LimitEngine(Settings, Aggregator, Repository, Alerts);
        Focus = new FocusService(Repository, Settings, Alerts, dispatcher);
        Theme = new ThemeService(Settings);
        Navigation = new NavigationService();
        Autostart = new AutostartService();
        Export = new ExportService(Aggregator, Settings);
    }

    internal static void AttachTray(TrayIconService tray) => Tray = tray;

    internal static void RaiseDataChanged() => DataChanged?.Invoke();

    internal static void RequestShowWindow() => ShowWindowRequested?.Invoke();
}
