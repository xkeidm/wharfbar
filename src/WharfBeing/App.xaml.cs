using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using WharfBeing.Models;
using WharfBeing.Services;
using WharfBeing.ViewModels;
using WharfBeing.Views;
using WharfBeing.Views.Pages;

namespace WharfBeing;

/// <summary>
/// Application lifetime: single instance, theme first (no flash), tracker start, tray, main window,
/// maintenance timers. The window may be hidden while the tracker keeps recording.
/// </summary>
public partial class App : Application
{
    private SingleInstanceGuard? _instance;
    private DispatcherTimer? _maintenanceTimer;
    private LiveSummaryWriter? _summaryWriter;
    private MainWindow? _shell;
    private ShieldWindow? _shield;
    private DateTime _lastDataChanged = DateTime.MinValue;

    internal bool IsExiting { get; private set; }

    internal MainWindow? Shell => _shell;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        CrashLog.Install();

        _instance = SingleInstanceGuard.TryAcquire(() =>
            Dispatcher.BeginInvoke(new Action(ShowShell), DispatcherPriority.Normal));
        if (_instance is null)
        {
            Shutdown();
            return;
        }

        try
        {
            AppPaths.EnsureCreated();
            AppServices.Initialize(Dispatcher);
            StartLiveSummary();
            AppServices.Focus.IsUserActive = () => AppServices.Tracking.State == TrackingState.Active;
            AppServices.Theme.ApplyFromSettings();
            string? forcedTheme = GetArgumentValue(e.Args, "--theme");
            if (forcedTheme is not null)
            {
                AppServices.Theme.ApplyForced(forcedTheme);
            }

            SettingsModel settings = AppServices.Settings.Current;
            new AutostartService().Apply(settings.StartWithWindows);

            if (e.Args.Any(arg => string.Equals(arg, "--seed-demo", StringComparison.OrdinalIgnoreCase)))
            {
                DemoData.Seed(AppServices.Repository, AppServices.Settings);
                AppServices.Tracking.ReloadToday();
            }

            RegisterPages();

            // Dev-only: render every page off-screen and exit (visual QA, no focus stealing). Toasts
            // and the shield are suppressed so the captured pages show the page content itself.
            string? screenshotDir = GetArgumentValue(e.Args, "--screenshot", Path.Combine(AppContext.BaseDirectory, "screens"));
            bool screenshotMode = screenshotDir is not null;

            if (!screenshotMode)
            {
                CreateTray();
            }

            AppServices.Tracking.Updated += OnTrackingUpdated;
            if (!screenshotMode)
            {
                AppServices.Limits.ShieldRequested += OnShieldRequested;
                AppServices.Alerts.Raised += OnAlertRaised;
            }

            AppServices.Tracking.Start();

            // Prune old slices off the UI thread; retention is user-configurable.
            _ = Task.Run(() => AppServices.Repository.PruneOlderThan(AppServices.Settings.Current.RetentionDays));

            _shell = new MainWindow();
            MainWindow = _shell;

            if (screenshotMode)
            {
                _ = ScreenshotHarness.RunAsync(_shell, screenshotDir!);
                return;
            }

            bool minimized = settings.StartMinimized
                             || e.Args.Any(arg => string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase));
            if (!minimized)
            {
                ShowShell();
            }

            if (!settings.OnboardingCompleted)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    AppServices.Alerts.Notify(
                        "WharfBeing takibe başladı",
                        "Uygulama kullanımın yalnızca bu bilgisayarda kaydedilir. Takibi duraklatmak veya verileri silmek için Ayarlar'a bakabilirsin.",
                        NotificationKind.Info);
                    AppServices.Settings.Update(s => s.OnboardingCompleted = true);
                }), DispatcherPriority.ApplicationIdle);
            }

            _maintenanceTimer = new DispatcherTimer(TimeSpan.FromMinutes(10), DispatcherPriority.Background, OnMaintenance, Dispatcher);
            _maintenanceTimer.Start();
        }
        catch (Exception ex)
        {
            // Never interrupt the desktop with a startup dialog: this is a tray app and a modal box
            // would cover whatever the user was doing. Log it and leave a readable note instead.
            CrashLog.Write("startup", ex);
            WriteStartupError(ex);
            Shutdown();
        }
    }

    private static void WriteStartupError(Exception exception)
    {
        try
        {
            AppPaths.EnsureCreated();
            System.IO.File.WriteAllText(
                System.IO.Path.Combine(AppPaths.DataDirectory, "startup-error.txt"),
                $"{DateTime.Now:O}{Environment.NewLine}{exception}");
        }
        catch
        {
            // Diagnostics are best-effort; the crash log already has the stack.
        }
    }

    private static void RegisterPages()
    {
        NavigationService navigation = AppServices.Navigation;
        navigation.Register("dashboard", typeof(DashboardPage));
        navigation.Register("apps", typeof(AppsPage));
        navigation.Register("weekly", typeof(WeeklyPage));
        navigation.Register("focus", typeof(FocusPage));
        navigation.Register("limits", typeof(LimitsPage));
        navigation.Register("settings", typeof(SettingsPage));
    }

    /// <summary>
    /// Reads a <c>--name=value</c> argument; a bare <c>--name</c> gets <paramref name="defaultValue"/>.
    /// </summary>
    private static string? GetArgumentValue(string[] args, string name, string? defaultValue = null)
    {
        foreach (string arg in args)
        {
            if (arg.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
            {
                string value = arg[(name.Length + 1)..];
                return string.IsNullOrWhiteSpace(value) ? defaultValue : value;
            }

            if (string.Equals(arg, name, StringComparison.OrdinalIgnoreCase))
            {
                return defaultValue;
            }
        }

        return null;
    }

    private void CreateTray()
    {
        SettingsModel settings = AppServices.Settings.Current;
        if (!settings.ShowTrayIcon)
        {
            return;
        }

        try
        {
            var tray = new TrayIconService(
                AppServices.Settings,
                ShowShell,
                () => { ShowShell(); AppServices.Navigation.NavigateToSettings(); },
                StartQuickFocus,
                TogglePause,
                RequestExit,
                () => { ShowShell(); AppServices.Navigation.Navigate("dashboard"); });
            AppServices.AttachTray(tray);
            AppServices.Alerts.Tray = tray;
        }
        catch (Exception ex)
        {
            CrashLog.Write("tray-init", ex);
        }
    }

    internal void ShowShell()
    {
        if (IsExiting)
        {
            return;
        }

        if (_shell is null)
        {
            _shell = new MainWindow();
            MainWindow = _shell;
        }

        if (!_shell.IsVisible)
        {
            _shell.Show();
        }

        if (_shell.WindowState == WindowState.Minimized)
        {
            _shell.WindowState = WindowState.Normal;
        }

        _shell.ShowInTaskbar = true;
        _ = _shell.Activate();
    }

    internal void HideShell() => _shell?.Hide();

    internal void StartQuickFocus()
    {
        if (AppServices.Focus.IsRunning)
        {
            ShowShell();
            AppServices.Navigation.Navigate("focus");
            return;
        }

        AppServices.Focus.Start(25, "Hızlı odak");
        ShowShell();
        AppServices.Navigation.Navigate("focus");
    }

    internal void TogglePause()
    {
        SettingsModel current = AppServices.Settings.Current;
        bool next = !current.TrackingEnabled;
        AppServices.Settings.Update(settings => settings.TrackingEnabled = next);
        AppServices.Tracking.SetTrackingEnabled(next);
        (_shell?.DataContext as ShellViewModel)?.Refresh();
        if (!next)
        {
            AppServices.Alerts.Notify("Takip duraklatıldı", "WharfBeing şu an hiçbir uygulamayı kaydetmiyor.", NotificationKind.Info);
        }
    }

    internal void RequestExit()
    {
        IsExiting = true;
        Shutdown();
    }

    /// <summary>
    /// Publishes summary.json for WharfBar's top-bar indicator. Best effort: a failure here must
    /// never stop the tracker or the shell from starting.
    /// </summary>
    private void StartLiveSummary()
    {
        try
        {
            _summaryWriter = new LiveSummaryWriter(
                AppPaths.SummaryPath,
                () => AppServices.Aggregator.GetToday(),
                () => AppServices.Settings.Current);
            _summaryWriter.Start();
        }
        catch (Exception ex)
        {
            CrashLog.Write("summary-init", ex);
            _summaryWriter = null;
        }
    }

    /// <summary>Stops the cadence and does one final write, before the repository is disposed.</summary>
    private void StopLiveSummary()
    {
        LiveSummaryWriter? writer = _summaryWriter;
        _summaryWriter = null;
        if (writer is null)
        {
            return;
        }

        try
        {
            writer.Dispose();
            writer.Flush();
        }
        catch (Exception ex)
        {
            CrashLog.Write("summary-exit", ex);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _maintenanceTimer?.Stop();
        if (_shell is not null)
        {
            _shell.AllowClose();
            _shell.Close();
            _shell = null;
        }

        _shield?.ForceClose();
        _shield = null;

        try
        {
            AppServices.Tracking.Updated -= OnTrackingUpdated;
            AppServices.Tracking.Dispose();
            // Final summary goes out after the tracker flushes its last seconds, but while the
            // repository is still open (GetToday reads it).
            StopLiveSummary();
            AppServices.Focus.Dispose();
            AppServices.Tray?.Dispose();
            AppServices.Repository.Dispose();
        }
        catch (Exception ex)
        {
            CrashLog.Write("shutdown", ex);
        }

        _instance?.Dispose();
        _instance = null;
        base.OnExit(e);
    }

    private void OnTrackingUpdated(object? sender, TrackingSnapshot snapshot)
    {
        if (_shell?.DataContext is ShellViewModel shell)
        {
            shell.ApplyTrackedState(snapshot, AppServices.Focus);
        }

        AppServices.Tray?.UpdateStatus(snapshot.TodaySeconds, snapshot.ActiveAppName);

        // Limit checks follow the foreground app; the engine caches today's snapshot internally.
        if (snapshot.State == TrackingState.Active)
        {
            AppServices.Limits.Evaluate();
        }

        if ((DateTime.UtcNow - _lastDataChanged).TotalSeconds >= 5)
        {
            _lastDataChanged = DateTime.UtcNow;
            AppServices.RaiseDataChanged();
        }
    }

    private void OnAlertRaised(AppNotification notification) => _shell?.ShowToast(notification);

    private void OnShieldRequested(ShieldRequest request)
    {
        if (IsExiting)
        {
            return;
        }

        if (_shield is not null)
        {
            return;
        }

        try
        {
            _shield = new ShieldWindow(request);
            _shield.Closed += (_, _) => _shield = null;
            _shield.Show();
        }
        catch (Exception ex)
        {
            CrashLog.Write("shield", ex);
            _shield = null;
        }
    }

    private void OnMaintenance(object? sender, EventArgs e)
    {
        try
        {
            SettingsModel settings = AppServices.Settings.Current;

            // Weekly summary: the last day of the week (Sunday for TR) after 20:00.
            if (settings.WeeklySummaryEnabled)
            {
                DateOnly today = DateOnly.FromDateTime(DateTime.Now);
                int lastDayIso = settings.FirstDayOfWeek == 7 ? 6 : (settings.FirstDayOfWeek + 5) % 7;
                bool isLastDay = ((int)today.DayOfWeek + 6) % 7 == lastDayIso;
                bool afterEvening = DateTime.Now.Hour >= 20;
                bool alreadySent = settings.LastWeeklyReportUtc is { } last
                                   && DateOnly.FromDateTime(last.ToLocalTime()) == today;

                if (isLastDay && afterEvening && !alreadySent)
                {
                    WeekReport week = AppServices.Aggregator.GetWeek(today);
                    AppServices.Alerts.Notify(
                        "Haftalık özet hazır",
                        $"Bu hafta toplam {TextFormat.Duration(week.TotalSeconds)} ekran süresi, {week.UnlockCount} dönüş. Raporu görmek için Haftalık sayfasını aç.",
                        NotificationKind.Info);
                    AppServices.Settings.Update(s => s.LastWeeklyReportUtc = DateTime.UtcNow);
                }
            }

            // Keep the DB tidy even for a long-running instance.
            AppServices.Repository.PruneOlderThan(settings.RetentionDays);
            AppServices.Limits.Evaluate();
        }
        catch (Exception ex)
        {
            CrashLog.Write("maintenance", ex);
        }
    }
}
