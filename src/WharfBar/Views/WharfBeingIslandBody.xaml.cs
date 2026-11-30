using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WharfBar.Models;
using WharfBar.Resources;
using WharfBar.Services;

namespace WharfBar.Views;

/// <summary>
/// Compact WharfBeing card shown as the island hub's <c>being</c> body: today's screen time,
/// goal progress, focus minutes, limit hits, the top-3 apps and a status line, plus
/// "Open WharfBeing" (or "Start WharfBeing") and "Refresh".
///
/// The view is a plain body inside the single <c>IslandPopup</c> (no nested popup). It follows the
/// Prompter/Camera body pattern: the host attaches the service, the body reads fresh data when the
/// tab opens and re-renders on <see cref="WharfBeingService.Changed"/>. All "what to show" rules
/// live in the pure <see cref="WharfBeingIslandState"/> so they are unit-testable.
/// </summary>
public partial class WharfBeingIslandBody : UserControl
{
    private WharfBeingService? _service;

    public WharfBeingIslandBody()
    {
        InitializeComponent();
    }

    internal void Attach(WharfBeingService service)
    {
        Detach();
        _service = service;
        service.Changed += OnChanged;
        Apply(service.Snapshot);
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
    /// The tab was presented. The 30 s poll is cheap, but the user expects the card to be current
    /// the moment it opens, so this is an on-demand read point.
    /// </summary>
    internal void OnBodyShown()
    {
        _service?.Refresh();
        Apply(_service?.Snapshot ?? WharfBeingSnapshot.Empty);
    }

    /// <summary>Raised from the service (already on the UI dispatcher).</summary>
    private void OnChanged(object? sender, EventArgs e)
        => Apply(_service?.Snapshot ?? WharfBeingSnapshot.Empty);

    private void OnRefreshClick(object sender, RoutedEventArgs e) => OnBodyShown();

    private void OnOpenClick(object sender, RoutedEventArgs e)
    {
        _service?.OpenWharfBeing();
        RefreshOpenButton();
    }

    private void Apply(WharfBeingSnapshot snapshot)
    {
        WharfBeingIslandState state = WharfBeingIslandState.From(snapshot);

        StatusText.Text = ResolveStatusText(state.Status);
        StatusText.Visibility = state.HasData ? Visibility.Visible : Visibility.Collapsed;
        DataPanel.Visibility = state.HasData ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = state.HasData ? Visibility.Collapsed : Visibility.Visible;

        // Stale data keeps its payload but reads as old (same rule as the top-bar status item).
        DataPanel.Opacity = state.IsStale ? 0.6 : 1.0;

        if (state.HasData)
        {
            TodayText.Text = FormatDuration(state.TodaySeconds);
            GoalPanel.Visibility = state.ShowGoal ? Visibility.Visible : Visibility.Collapsed;
            GoalPercentText.Text = state.ShowGoal ? $"{state.GoalPercent}%" : string.Empty;
            if (state.ShowGoal)
            {
                int goalSeconds = (int)Math.Min(state.GoalMinutes * 60L, int.MaxValue);
                GoalLabel.Text = string.Format(
                    CultureInfo.CurrentCulture,
                    Strings.WharfBeing_GoalFormat,
                    FormatDuration(goalSeconds));
                // Star weights keep the fill a pure layout concern; the two always sum to 100.
                GoalFillColumn.Width = new GridLength(state.GoalPercent, GridUnitType.Star);
                GoalRestColumn.Width = new GridLength(100 - state.GoalPercent, GridUnitType.Star);
            }

            FocusText.Text = string.Format(
                CultureInfo.CurrentCulture,
                Strings.WharfBeing_FocusMinutesFormat,
                state.FocusMinutesToday);
            LimitText.Text = state.LimitHitCount.ToString(CultureInfo.CurrentCulture);
            RebuildTopApps(state);
        }

        RefreshOpenButton();
    }

    private void RefreshOpenButton()
    {
        WharfBeingService? service = _service;
        (bool running, bool canOpen) = service?.GetOpenState() ?? (false, false);
        OpenButton.Content = running ? Strings.WharfBeing_Open : Strings.WharfBeing_Start;
        OpenButton.IsEnabled = canOpen;
        OpenButton.ToolTip = canOpen
            ? CreateTooltip(running ? Strings.WharfBeing_Open : Strings.WharfBeing_Start)
            : CreateTooltip(Strings.WharfBeing_LaunchUnavailable);
    }

    private static string ResolveStatusText(WharfBeingIslandStatus status) => status switch
    {
        WharfBeingIslandStatus.Running => Strings.WharfBeing_Status_Running,
        WharfBeingIslandStatus.Stale => Strings.WharfBeing_Status_Stale,
        WharfBeingIslandStatus.TrackingOff => Strings.WharfBeing_Status_TrackingOff,
        WharfBeingIslandStatus.NotRunning => Strings.WharfBeing_Status_Closed,
        _ => string.Empty,
    };

    private void RebuildTopApps(WharfBeingIslandState state)
    {
        TopAppsPanel.Children.Clear();
        foreach (WharfBeingIslandAppUsage app in state.TopApps)
        {
            TopAppsPanel.Children.Add(CreateAppRow(app));
        }

        NoAppsText.Visibility = state.ShowTopApps ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>One top-app row: name + localized duration above a 3 DIP share bar.</summary>
    private static FrameworkElement CreateAppRow(WharfBeingIslandAppUsage app)
    {
        var row = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };

        var line = new Grid();
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var name = new TextBlock
        {
            Text = app.Name,
            FontFamily = SystemVersion.TextFontFamily,
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        // Live theme reference: the panel is long-lived and follows a light/dark swap.
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Grid.SetColumn(name, 0);
        line.Children.Add(name);

        var duration = new TextBlock
        {
            Text = FormatDuration(app.Seconds),
            FontFamily = SystemVersion.TextFontFamily,
            FontSize = 11,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        duration.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        Grid.SetColumn(duration, 1);
        line.Children.Add(duration);

        row.Children.Add(line);
        row.Children.Add(CreateShareBar(app.Share));
        return row;
    }

    /// <summary>A 3 DIP share bar built entirely from live theme resource references.</summary>
    private static FrameworkElement CreateShareBar(double share)
    {
        var track = new Grid
        {
            Height = 3,
            Margin = new Thickness(0, 4, 0, 0),
            ClipToBounds = true,
        };

        var plate = new Border { CornerRadius = new CornerRadius(1.5) };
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

        var bar = new Border { CornerRadius = new CornerRadius(1.5) };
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
