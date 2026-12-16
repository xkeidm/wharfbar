using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;
using WharfBar.Resources;
using WharfBar.Services;

namespace WharfBar.Views;

/// <summary>
/// The in-shell clock panel: a large live clock + date, the recent-notification digest and a month
/// calendar. One popup, no nested popup, and it never opens the Windows notification center (that
/// pulls the hidden taskbar back on screen).
///
/// <para>
/// Motion (all reduced-motion gated through <see cref="ClockPanelMotion"/>): the three sections rise
/// and fade in staggered when the panel opens, the day grid slides in from the month-change
/// direction with the title crossfading, day cells lift under the pointer and dip on press, and the
/// notification rows fade in one after another as the read completes. With
/// <c>SystemParameters.ClientAreaAnimation</c> off every duration/offset is zero and the panel snaps.
/// </para>
/// </summary>
public partial class ClockPanelFlyout : UserControl
{
    private static CultureInfo Culture => CultureInfo.CurrentCulture;

    private static bool AnimationsEnabled => SystemParameters.ClientAreaAnimation;

    private DateTime _today = DateTime.Now;
    private DateTime _month;
    private int _notificationLoad;
    private DispatcherTimer? _liveClock;

    public ClockPanelFlyout()
    {
        InitializeComponent();

        // The panel can stay open while the minute/date rolls over: keep the big time live and move
        // the accent "today" pill at midnight. The timer only runs while the popup is visible.
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
            {
                _liveClock?.Stop();
            }
        };
    }

    internal void OnFlyoutOpened()
    {
        FlyoutRoot.Background = FlyoutSurface.Create();
        _today = DateTime.Now;
        UpdateClockHeader();
        ShowMonth(new DateTime(_today.Year, _today.Month, 1), animate: false);
        AnimateSectionsIn();
        StartLiveClock();
        _ = LoadNotificationsAsync();

        // Keyboard: Left/Right walk the months, so the panel itself must own the focus while open
        // (its chrome buttons are pointer-only). Esc still bubbles to the flyout host, which closes it.
        Focusable = true;
        _ = Keyboard.Focus(this);
    }

    private void StartLiveClock()
    {
        if (_liveClock is null)
        {
            _liveClock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _liveClock.Tick += (_, _) => OnLiveClockTick();
        }

        _liveClock.Stop();
        _liveClock.Start();
    }

    private void OnLiveClockTick()
    {
        DateTime now = DateTime.Now;
        bool dayChanged = now.Date != _today.Date;
        _today = now;
        UpdateClockHeader();
        if (!dayChanged)
        {
            return;
        }

        // Midnight rollover: refresh "today" when the current month is the one on screen.
        DateTime currentMonth = new(now.Year, now.Month, 1);
        if (_month == currentMonth)
        {
            BuildMonthGrid();
        }
    }

    private void UpdateClockHeader()
    {
        ClockTime.Text = _today.ToString("t", Culture);
        ClockDate.Text = _today.ToString(Culture.DateTimeFormat.LongDatePattern, Culture);
    }

    /// <summary>Staggered rise + fade for the header, notifications and calendar sections.</summary>
    private void AnimateSectionsIn()
    {
        bool animated = AnimationsEnabled;
        AnimateIn(ClockHeader, animated, delayMs: 0);
        AnimateIn(NotificationsSection, animated, delayMs: 30);
        AnimateIn(CalendarSection, animated, delayMs: 60);
    }

    private static void AnimateIn(FrameworkElement element, bool animated, int delayMs)
    {
        if (!animated)
        {
            element.Opacity = 1;
            return;
        }

        Fade(element, from: 0, to: 1, ClockPanelMotion.HoverDuration(true), delayMs);
        Slide(element, fromX: 0, fromY: ClockPanelMotion.RiseDip, ClockPanelMotion.MonthDuration(true), delayMs);
    }

    private void OnPreviousMonthClick(object sender, RoutedEventArgs e) => ShowMonth(_month.AddMonths(-1), animate: true);

    private void OnNextMonthClick(object sender, RoutedEventArgs e) => ShowMonth(_month.AddMonths(1), animate: true);

    /// <summary>Back to the current month, animated like any other month change.</summary>
    private void OnTodayClick(object sender, RoutedEventArgs e)
    {
        DateTime todayMonth = new(_today.Year, _today.Month, 1);
        if (todayMonth != _month)
        {
            ShowMonth(todayMonth, animate: true);
        }
    }

    /// <summary>
    /// Left/Right walk the months (the panel is keyboard reachable through the clock slot); the
    /// month buttons are pointer-only chrome, so the arrows are the keyboard counterpart.
    /// </summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Left:
                e.Handled = true;
                ShowMonth(_month.AddMonths(-1), animate: true);
                break;
            case Key.Right:
                e.Handled = true;
                ShowMonth(_month.AddMonths(1), animate: true);
                break;
        }
    }

    private void ShowMonth(DateTime month, bool animate)
    {
        DateTime next = new(month.Year, month.Month, 1);
        int direction = ClockPanelMotion.MonthDirection(MonthNumber(_month), MonthNumber(next));

        _month = next;
        MonthTitle.Text = _month.ToString("MMMM yyyy", Culture);
        BuildWeekHeader();
        BuildMonthGrid();
        UpdateTodayButton(animate);

        if (!animate || !AnimationsEnabled)
        {
            return;
        }

        TimeSpan duration = ClockPanelMotion.MonthDuration(true);
        Fade(CalendarDays, from: 0, to: 1, duration);
        Slide(
            CalendarDays,
            fromX: ClockPanelMotion.MonthSlideFrom(direction, true),
            fromY: 0,
            duration);
        Fade(MonthTitle, from: 0.25, to: 1, ClockPanelMotion.TitleDuration(true));
    }

    /// <summary>Months since year 0: a year-crossing change still yields the right slide direction.</summary>
    private static int MonthNumber(DateTime month) => (month.Year * 12) + month.Month;

    private void BuildWeekHeader()
    {
        WeekHeader.Children.Clear();
        string[] names = Culture.DateTimeFormat.AbbreviatedDayNames;
        DayOfWeek first = Culture.DateTimeFormat.FirstDayOfWeek;
        for (int i = 0; i < 7; i++)
        {
            int index = ((int)first + i) % 7;
            WeekHeader.Children.Add(new TextBlock
            {
                Text = names[index],
                FontSize = 10.5,
                Opacity = 0.55,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 2),
            });
        }
    }

    private void BuildMonthGrid()
    {
        CalendarDays.Children.Clear();

        DayOfWeek first = Culture.DateTimeFormat.FirstDayOfWeek;
        int lead = ((int)_month.DayOfWeek - (int)first + 7) % 7;
        for (int i = 0; i < lead; i++)
        {
            CalendarDays.Children.Add(new Border { Height = 30 });
        }

        int days = DateTime.DaysInMonth(_month.Year, _month.Month);
        for (int day = 1; day <= days; day++)
        {
            bool today = _today.Year == _month.Year && _today.Month == _month.Month && _today.Day == day;
            CalendarDays.Children.Add(DayCell(day, today));
        }
    }

    /// <summary>
    /// A day is not an action; the cell is a focus-less button so it still animates like one (hover
    /// lift, press dip) without pretending to schedule anything.
    /// </summary>
    private Button DayCell(int day, bool today)
    {
        var label = new TextBlock
        {
            Text = day.ToString(Culture),
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var cell = new Button
        {
            Style = (Style)FindResource("ClockDayCell"),
            Content = label,
        };
        System.Windows.Automation.AutomationProperties.SetName(cell, day.ToString(Culture));

        if (today)
        {
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextOnAccentFillColorPrimaryBrush");
            label.FontWeight = FontWeights.SemiBold;
        }

        cell.Loaded += (_, _) => ApplyTodayPlate(cell, today);

        var scale = new ScaleTransform(1, 1);
        cell.RenderTransform = scale;
        cell.RenderTransformOrigin = new Point(0.5, 0.5);
        cell.MouseEnter += (_, _) => AnimateDayHover(cell, hovered: true);
        cell.MouseLeave += (_, _) => AnimateDayHover(cell, hovered: false);
        cell.PreviewMouseLeftButtonDown += (_, _) => AnimateDayPress(cell);
        return cell;
    }

    /// <summary>Paints the accent "today" plate through live resources (theme/accent swaps follow).</summary>
    private static void ApplyTodayPlate(Button cell, bool today)
    {
        if (cell.Template?.FindName("TodayPlate", cell) is Border plate)
        {
            if (today)
            {
                plate.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
            }
            else
            {
                plate.ClearValue(Border.BackgroundProperty);
            }
        }
    }

    private static void AnimateDayHover(Button cell, bool hovered)
    {
        bool animated = AnimationsEnabled;
        TimeSpan duration = ClockPanelMotion.HoverDuration(animated);

        if (cell.RenderTransform is ScaleTransform scale)
        {
            double target = hovered ? ClockPanelMotion.DayHoverTarget(animated) : 1.0;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = target;
            scale.ScaleY = target;
            if (animated)
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                scale.BeginAnimation(
                    ScaleTransform.ScaleXProperty,
                    new DoubleAnimation(target == 1.0 ? 1.06 : 1.0, target, duration)
                    {
                        EasingFunction = ease,
                        FillBehavior = FillBehavior.Stop,
                    });
                scale.BeginAnimation(
                    ScaleTransform.ScaleYProperty,
                    new DoubleAnimation(target == 1.0 ? 1.06 : 1.0, target, duration)
                    {
                        EasingFunction = ease,
                        FillBehavior = FillBehavior.Stop,
                    });
            }
        }

        if (cell.Template?.FindName("HoverPlate", cell) is UIElement hoverPlate)
        {
            Fade(hoverPlate, hovered ? 0 : 1, hovered ? 1 : 0, duration);
        }
    }

    private static void AnimateDayPress(Button cell)
    {
        if (cell.RenderTransform is not ScaleTransform scale || !AnimationsEnabled)
        {
            return;
        }

        double from = scale.ScaleX;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        scale.ScaleX = from;
        scale.ScaleY = from;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var press = new DoubleAnimation(from, 0.92, ClockPanelMotion.PressDuration(true))
        {
            EasingFunction = ease,
            FillBehavior = FillBehavior.Stop,
            AutoReverse = true,
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, press);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, press.Clone());
    }

    /// <summary>The "today" chip fades/slides in only while another month is on screen.</summary>
    private void UpdateTodayButton(bool animate)
    {
        bool browsing = _month != new DateTime(_today.Year, _today.Month, 1);
        bool animated = animate && AnimationsEnabled;
        if (browsing)
        {
            TodayButton.Visibility = Visibility.Visible;
            Fade(TodayButton, from: 0, to: 1, ClockPanelMotion.HoverDuration(animated));
            Slide(TodayButton, fromX: 6, fromY: 0, ClockPanelMotion.HoverDuration(animated));
            return;
        }

        if (!animated)
        {
            TodayButton.Visibility = Visibility.Collapsed;
            TodayButton.Opacity = 0;
            return;
        }

        Fade(TodayButton, from: 1, to: 0, ClockPanelMotion.HoverDuration(true));
        var collapse = new DispatcherTimer { Interval = ClockPanelMotion.HoverDuration(true) };
        collapse.Tick += (_, _) =>
        {
            collapse.Stop();
            if (_month == new DateTime(_today.Year, _today.Month, 1))
            {
                TodayButton.Visibility = Visibility.Collapsed;
            }
        };
        collapse.Start();
    }

    private async Task LoadNotificationsAsync()
    {
        int generation = ++_notificationLoad;
        NotificationList.Children.Clear();
        NotificationCount.Text = string.Empty;
        NotificationScroll.Visibility = Visibility.Collapsed;
        ShowNotificationMessage(Strings.Clock_ReadingNotifications);
        try
        {
            UserNotificationListener listener = UserNotificationListener.Current;
            UserNotificationListenerAccessStatus access = listener.GetAccessStatus();
            if (access != UserNotificationListenerAccessStatus.Allowed)
            {
                access = await listener.RequestAccessAsync();
            }

            if (generation != _notificationLoad)
            {
                return;
            }

            if (access != UserNotificationListenerAccessStatus.Allowed)
            {
                ShowNotificationMessage(Strings.Clock_AccessDenied);
                return;
            }

            var notifications = await listener.GetNotificationsAsync(NotificationKinds.Toast);
            if (generation != _notificationLoad)
            {
                return;
            }

            var rows = new List<NotificationText>();
            foreach (UserNotification notification in notifications)
            {
                if (TryReadToast(notification, out NotificationText text))
                {
                    rows.Add(text);
                }
            }

            IReadOnlyList<NotificationText> recent = NotificationDigest.TakeRecent(rows);
            if (recent.Count == 0)
            {
                ShowNotificationMessage(Strings.Clock_NoNotifications);
                return;
            }

            NotificationStatus.Visibility = Visibility.Collapsed;
            NotificationScroll.Visibility = Visibility.Visible;
            NotificationCount.Text = recent.Count.ToString(Culture);

            bool animated = AnimationsEnabled;
            for (int i = 0; i < recent.Count; i++)
            {
                Border row = NotificationRow(recent[i]);
                NotificationList.Children.Add(row);
                AnimateRowIn(row, animated, i);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[WharfBar] notifications failed: {ex.Message}");
            if (generation == _notificationLoad)
            {
                ShowNotificationMessage(Strings.Clock_ReadFailed);
            }
        }
    }

    private void ShowNotificationMessage(string message)
    {
        NotificationList.Children.Clear();
        NotificationStatus.Text = message;
        NotificationStatus.Visibility = Visibility.Visible;
    }

    /// <summary>Notification card: title + body over a rounded hover wash, faded in one by one.</summary>
    private Border NotificationRow(NotificationText item)
    {
        var title = new TextBlock
        {
            Text = item.Title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var body = new TextBlock
        {
            Text = item.Body,
            FontSize = 11.5,
            Opacity = 0.7,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0),
            Visibility = string.IsNullOrWhiteSpace(item.Body) ? Visibility.Collapsed : Visibility.Visible,
        };

        var content = new StackPanel { Children = { title, body } };
        var hover = new Border
        {
            CornerRadius = new CornerRadius(8),
            Opacity = 0,
            IsHitTestVisible = false,
        };
        hover.SetResourceReference(Border.BackgroundProperty, "ControlFillColorSecondaryBrush");

        var layer = new Grid { Children = { hover, content } };
        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 10, 8),
            Margin = new Thickness(0, 0, 0, 4),
            Background = Brushes.Transparent,
            Child = layer,
        };

        card.MouseEnter += (_, _) => Fade(hover, 0, 1, ClockPanelMotion.HoverDuration(AnimationsEnabled));
        card.MouseLeave += (_, _) => Fade(hover, 1, 0, ClockPanelMotion.HoverDuration(AnimationsEnabled));
        return card;
    }

    /// <summary>Rows rise + fade in staggered so a fresh read reads as a short reveal, not a jump.</summary>
    private static void AnimateRowIn(FrameworkElement row, bool animated, int index)
    {
        if (!animated)
        {
            row.Opacity = 1;
            return;
        }

        int delay = (int)ClockPanelMotion.RowDelay(index, animated: true).TotalMilliseconds;
        Fade(row, from: 0, to: 1, ClockPanelMotion.MonthDuration(true), delay);
        Slide(row, fromX: 0, fromY: ClockPanelMotion.RiseDip, ClockPanelMotion.MonthDuration(true), delay);
    }

    private static bool TryReadToast(UserNotification notification, out NotificationText text)
    {
        text = default;
        try
        {
            foreach (NotificationBinding binding in notification.Notification.Visual.Bindings)
            {
                var parts = binding.GetTextElements();
                if (parts.Count == 0)
                {
                    continue;
                }

                string title = parts[0].Text ?? string.Empty;
                string body = parts.Count > 1
                    ? string.Join(" ", parts.Skip(1).Select(part => part.Text).Where(part => !string.IsNullOrWhiteSpace(part)))
                    : string.Empty;
                if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body))
                {
                    continue;
                }

                text = new NotificationText(title.Trim(), body.Trim());
                return true;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[WharfBar] notification text skipped: {ex.Message}");
        }

        return false;
    }

    /// <summary>
    /// Fades to <paramref name="to"/>. The base value is the destination so a stopped animation
    /// lands exactly there; the animation only paints the transition.
    /// </summary>
    private static void Fade(UIElement element, double from, double to, TimeSpan duration, int delayMs = 0)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = to;
        if (duration <= TimeSpan.Zero)
        {
            return;
        }

        element.BeginAnimation(
            UIElement.OpacityProperty,
            new DoubleAnimation(from, to, duration)
            {
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop,
            });
    }

    private static void Slide(UIElement element, double fromX, double fromY, TimeSpan duration, int delayMs = 0)
    {
        if (element.RenderTransform is not TranslateTransform transform)
        {
            transform = new TranslateTransform();
            element.RenderTransform = transform;
        }

        transform.BeginAnimation(TranslateTransform.XProperty, null);
        transform.BeginAnimation(TranslateTransform.YProperty, null);
        transform.X = 0;
        transform.Y = 0;
        if (duration <= TimeSpan.Zero)
        {
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        if (fromX != 0)
        {
            transform.BeginAnimation(
                TranslateTransform.XProperty,
                new DoubleAnimation(fromX, 0, duration)
                {
                    BeginTime = TimeSpan.FromMilliseconds(delayMs),
                    EasingFunction = ease,
                    FillBehavior = FillBehavior.Stop,
                });
        }

        if (fromY != 0)
        {
            transform.BeginAnimation(
                TranslateTransform.YProperty,
                new DoubleAnimation(fromY, 0, duration)
                {
                    BeginTime = TimeSpan.FromMilliseconds(delayMs),
                    EasingFunction = ease,
                    FillBehavior = FillBehavior.Stop,
                });
        }
    }
}
