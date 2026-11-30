using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WharfBar.Models;
using WharfBar.Resources;
using WharfBar.Services;

namespace WharfBar.Views;

/// <summary>
/// WharfBeing flyout: today's screen time, goal progress, focus minutes, limit hits, the top 3
/// apps with localized durations and share bars, a status line, and the launch/refresh actions.
/// Follows the existing flyout pattern (opaque themed root painted on open, the bar animates it).
/// </summary>
public partial class WharfBeingFlyout : UserControl
{
    private WharfBeingService? _service;

    public WharfBeingFlyout()
    {
        InitializeComponent();
    }

    internal void Attach(WharfBeingService service)
    {
        if (_service is not null)
        {
            _service.Changed -= OnChanged;
        }

        _service = service;
        if (_service is not null)
        {
            _service.Changed += OnChanged;
            Apply(_service.Snapshot);
        }
    }

    internal void Detach()
    {
        if (_service is not null)
        {
            _service.Changed -= OnChanged;
            _service = null;
        }
    }

    /// <summary>
    /// A flyout open is an on-demand read point: the 30 s poll is cheap, but the user expects the
    /// panel to be current the moment it opens.
    /// </summary>
    internal void OnFlyoutOpened()
    {
        FlyoutRoot.Background = FlyoutSurface.Create();
        _service?.Refresh();
        Apply(_service?.Snapshot ?? WharfBeingSnapshot.Absent(isRunning: false));
    }

    private void OnChanged(object? sender, EventArgs e)
        => Apply(_service?.Snapshot ?? WharfBeingSnapshot.Absent(isRunning: false));

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        _service?.Refresh();
        Apply(_service?.Snapshot ?? WharfBeingSnapshot.Absent(isRunning: false));
    }

    private void OnOpenClick(object sender, RoutedEventArgs e)
    {
        _service?.OpenWharfBeing();
        Apply(_service?.Snapshot ?? WharfBeingSnapshot.Absent(isRunning: false));
    }

    private void Apply(WharfBeingSnapshot snapshot)
    {
        StatusText.Text = ResolveStatusText(snapshot);

        bool hasData = snapshot.HasData;
        DataPanel.Visibility = hasData ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = hasData ? Visibility.Collapsed : Visibility.Visible;

        // "Open" while the tracker is running (raise its window), "Start" otherwise. The launch
        // action is enabled when a window can be raised or an executable resolves; otherwise the
        // button explains why (the settings page is where the user points WharfBar at a build).
        (bool running, bool canOpen) = _service?.GetOpenState() ?? (false, false);
        OpenButton.Content = running ? Strings.WharfBeing_Open : Strings.WharfBeing_Start;
        OpenButton.IsEnabled = canOpen;
        OpenButton.ToolTip = CreateTooltip(
            canOpen
                ? (running ? Strings.WharfBeing_Open : Strings.WharfBeing_Start)
                : Strings.WharfBeing_LaunchUnavailable);

        if (!hasData)
        {
            return;
        }

        TodayText.Text = FormatDuration(snapshot.TodaySeconds);

        GoalPanel.Visibility = snapshot.GoalMinutes > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (snapshot.GoalMinutes > 0)
        {
            int goalSeconds = (int)Math.Min(snapshot.GoalMinutes * 60L, int.MaxValue);
            GoalLabel.Text = string.Format(
                CultureInfo.CurrentCulture,
                Strings.WharfBeing_GoalFormat,
                FormatDuration(goalSeconds));
            GoalPercentText.Text = $"{snapshot.GoalPercent}%";

            // Star weights keep the fill a pure layout concern (no measure round-trip, no captured
            // background brush); 0-allowed because the two weights always sum to 100.
            GoalFillColumn.Width = new GridLength(snapshot.GoalPercent, GridUnitType.Star);
            GoalRestColumn.Width = new GridLength(100 - snapshot.GoalPercent, GridUnitType.Star);
        }

        FocusText.Text = string.Format(
            CultureInfo.CurrentCulture,
            Strings.WharfBeing_FocusMinutesFormat,
            snapshot.FocusMinutesToday);
        LimitText.Text = snapshot.LimitHitCount.ToString(CultureInfo.CurrentCulture);

        RebuildTopApps(snapshot);
    }

    private static string ResolveStatusText(WharfBeingSnapshot snapshot)
    {
        if (!snapshot.HasData || !snapshot.IsRunning)
        {
            return Strings.WharfBeing_Status_Closed;
        }

        if (!snapshot.TrackingEnabled)
        {
            return Strings.WharfBeing_Status_TrackingOff;
        }

        return snapshot.IsStale ? Strings.WharfBeing_Status_Stale : Strings.WharfBeing_Status_Running;
    }

    private void RebuildTopApps(WharfBeingSnapshot snapshot)
    {
        TopAppsPanel.Children.Clear();

        int totalSeconds = Math.Max(snapshot.TodaySeconds, 0);
        foreach (WharfBeingAppUsage app in snapshot.TopApps)
        {
            double share = totalSeconds > 0
                ? Math.Clamp(app.Seconds / (double)totalSeconds, 0, 1)
                : 0;
            TopAppsPanel.Children.Add(CreateAppRow(app, share));
        }

        NoAppsText.Visibility = snapshot.TopApps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>One top-app row: name + localized duration, then a share bar of today's total.</summary>
    private static FrameworkElement CreateAppRow(WharfBeingAppUsage app, double share)
    {
        var row = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };

        var line = new Grid();
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var name = new TextBlock
        {
            Text = app.Name,
            FontFamily = SystemVersion.TextFontFamily,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        // Live theme reference: the flyout is long-lived and follows a light/dark swap.
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Grid.SetColumn(name, 0);
        line.Children.Add(name);

        var duration = new TextBlock
        {
            Text = FormatDuration(app.Seconds),
            FontFamily = SystemVersion.TextFontFamily,
            FontSize = 12,
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        duration.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        Grid.SetColumn(duration, 1);
        line.Children.Add(duration);

        row.Children.Add(line);
        row.Children.Add(CreateShareBar(share));
        return row;
    }

    /// <summary>A 4 DIP share bar built entirely from live theme resource references.</summary>
    private static FrameworkElement CreateShareBar(double share)
    {
        var track = new Grid
        {
            Height = 4,
            Margin = new Thickness(0, 5, 0, 0),
            ClipToBounds = true,
        };

        var plate = new Border { CornerRadius = new CornerRadius(2) };
        plate.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
        track.Children.Add(plate);

        var fill = new Grid();
        fill.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(Math.Clamp(share, 0, 1), GridUnitType.Star),
        });
        fill.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(Math.Clamp(1 - share, 0, 1), GridUnitType.Star),
        });

        var bar = new Border { CornerRadius = new CornerRadius(2) };
        bar.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
        Grid.SetColumn(bar, 0);
        fill.Children.Add(bar);
        track.Children.Add(fill);

        return track;
    }

    /// <summary>Localized compact duration (<c>1h 45m</c> / <c>1s 45dk</c>).</summary>
    private static string FormatDuration(int totalSeconds) => WharfBeingSummaryParser.FormatDuration(
        totalSeconds,
        Strings.WharfBeing_HourShort,
        Strings.WharfBeing_MinuteShort);

    private static ToolTip CreateTooltip(string text) => new()
    {
        Content = text,
        FontFamily = SystemVersion.TextFontFamily,
        FontSize = 12,
    };
}
