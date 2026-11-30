using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WharfBar.Native;
using WharfBar.Resources;
using WharfBar.Services;
using WharfBar.Views.Controls;

namespace WharfBar.Views;

/// <summary>
/// The dock's one flyout: the window card (hover or click-opened list) and the folder stack.
/// <para>
/// A running app shows an app header (icon + name). Two or more windows add a compact vertical
/// list of titled rows — the user picks the window instead of the dock activating an arbitrary
/// one; the list is built from the live window table every time the card opens, so a renamed or
/// closed window never shows a stale title. Single-window apps keep just the header, which is
/// still a click target. A single-window card opens on hover; a multi-window card opens on click
/// and stays open (light dismiss) until a row is picked, Escape, or a click elsewhere.
/// </para>
/// <para>
/// No screen previews: the old static <c>PrintWindow</c> frame per window is gone, so the card
/// carries no capture work and no image cache. The minimize/restore snapshot cache stays where it
/// belongs — the restore cue — and is not read here.
/// </para>
/// </summary>
internal sealed class DockSurfaceFlyout : IDisposable
{
    private const double HeaderIconDip = 20d;
    private const double RowIconDip = 18d;
    private const double CardMaxWidthDip = 288d;
    private const double TitleMaxWidthDip = 216d;

    private readonly Popup _popup;
    private readonly Border _card;
    private readonly StackPanel _body;
    private readonly Action<IntPtr> _activate;
    private readonly Func<RECT> _viewport;
    private readonly List<string> _folderStack = [];
    private readonly DispatcherTimer _closeTimer;
    private bool _disposed;
    private bool _wasOpen;

    /// <summary>Raised when the popup closes; the argument says whether it was the sticky list.</summary>
    internal event Action<bool>? Closed;

    internal DockSurfaceFlyout(
        Popup popup,
        Border card,
        StackPanel body,
        Action<IntPtr> activate,
        Func<RECT> viewport)
    {
        _popup = popup;
        _card = card;
        _body = body;
        _activate = activate;
        _viewport = viewport;
        _popup.Closed += OnPopupClosed;
        _closeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _closeTimer.Tick += (_, _) => Close();
        _card.MouseEnter += (_, _) => CancelClose();
        _card.MouseLeave += (_, _) => ScheduleClose();

        // Focus can move into the card (a row button), and then the dock window's key handler never
        // sees the key: Escape closes the card from inside it too.
        _card.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape)
            {
                return;
            }

            Close();
            e.Handled = true;
        };
    }

    internal bool IsOpen => _popup.IsOpen;

    /// <summary>True while the click-opened list is showing: it must survive the pointer leaving.</summary>
    internal bool IsSticky { get; private set; }

    internal DockItemCell? Anchor { get; private set; }

    /// <summary>True for the left-wall dock: cards open beside the plate instead of above it.</summary>
    internal bool Vertical { get; set; }

    internal bool ShowingFolder { get; private set; }

    /// <summary>Hover card never auto-closes while the sticky list owns the card.</summary>
    internal void CancelClose() => _closeTimer.Stop();

    internal void ScheduleClose()
    {
        if (IsSticky)
        {
            return;
        }

        _closeTimer.Stop();
        _closeTimer.Start();
    }

    /// <summary>
    /// Shows the window card for <paramref name="model"/>. Hover cards close on their own timer;
    /// <paramref name="sticky"/> is the click path and stays open until the user dismisses it.
    /// </summary>
    internal void ShowWindows(
        DockItemCell anchor,
        DockHoverCardModel model,
        ImageSource? appIcon,
        bool sticky = false)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(model);
        ResetForNewContent(sticky);
        CloseFolderState();
        _body.Children.Clear();
        Anchor = anchor;

        if (model.Rows.Count == 0 && !sticky)
        {
            Close();
            return;
        }

        if (model.ShowsWindowList)
        {
            _body.Children.Add(BuildHeader(model.AppTitle, appIcon, click: null));
            var list = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };
            foreach (DockHoverCardRow row in model.Rows)
            {
                list.Children.Add(BuildWindowRow(row, appIcon));
            }

            _body.Children.Add(list);
        }
        else
        {
            IntPtr handle = model.SingleWindow;
            _body.Children.Add(BuildHeader(
                model.AppTitle,
                appIcon,
                handle == IntPtr.Zero ? null : () => ActivateAndClose(handle)));
        }

        Open(anchor, sticky);
    }

    /// <summary>Opens the folder stack in the same card. Folder browsing is not the sticky list.</summary>
    internal void ShowFolder(DockItemCell anchor, string directory)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ResetForNewContent(sticky: false);
        _body.Children.Clear();
        ShowingFolder = true;
        Anchor = anchor;
        _folderStack.Clear();
        _folderStack.Add(directory);
        if (!ShowFolderPage())
        {
            Close();
        }
    }

    /// <summary>Takes the card down. Idempotent, and safe while the popup is closing.</summary>
    internal void Close()
    {
        _closeTimer.Stop();
        if (_popup.IsOpen)
        {
            // The popup's own Closed event releases the state, including a light-dismiss close we
            // did not ask for. A close that arrives after a newer open is ignored there.
            _popup.IsOpen = false;
            return;
        }

        Cleanup();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _popup.Closed -= OnPopupClosed;
        Close();
        _closeTimer.Stop();
    }

    private void OnPopupClosed(object? sender, EventArgs e)
    {
        // A stale close event for a popup that was already reopened for a newer card must not
        // clear the content that replaced it.
        if (_popup.IsOpen)
        {
            return;
        }

        Cleanup();
    }

    /// <summary>Releases the card's state and tells the dock the card closed (sticky or hover).</summary>
    private void Cleanup()
    {
        if (_disposed)
        {
            return;
        }

        _closeTimer.Stop();
        bool wasOpen = _wasOpen;
        _wasOpen = false;
        bool wasSticky = IsSticky;
        IsSticky = false;
        _body.Children.Clear();
        _folderStack.Clear();
        ShowingFolder = false;
        Anchor = null;
        if (wasOpen)
        {
            Closed?.Invoke(wasSticky);
        }
    }

    /// <summary>
    /// A hover card that becomes the click-opened list (or the other way round) has to reopen:
    /// WPF decides the popup's light-dismiss capture from <see cref="Popup.StaysOpen"/> when the
    /// popup opens, not when the property changes. The close below clears the body, so it runs
    /// before the new content is built.
    /// </summary>
    private void ResetForNewContent(bool sticky)
    {
        if (!_popup.IsOpen || IsSticky == sticky)
        {
            return;
        }

        _popup.IsOpen = false;
    }

    private void CloseFolderState()
    {
        _folderStack.Clear();
        ShowingFolder = false;
    }

    private bool ShowFolderPage()
    {
        if (_folderStack.Count == 0)
        {
            return false;
        }

        string directory = _folderStack[^1];
        if (!DockFolderListing.TryRead(directory, out DockFolderPage page))
        {
            Debug.WriteLine($"WharfBar folder stack rejected: {directory}");
            return false;
        }

        _body.Children.Clear();
        var stack = new StackPanel();
        if (_folderStack.Count > 1)
        {
            stack.Children.Add(MakeRow(Strings.Qs_Back, () =>
            {
                _folderStack.RemoveAt(_folderStack.Count - 1);
                _ = ShowFolderPage();
            }));
        }

        foreach (DockFolderEntry entry in page.Entries)
        {
            DockFolderEntry captured = entry;
            stack.Children.Add(MakeRow(
                captured.IsDirectory ? captured.Name + " \\" : captured.Name,
                () => OpenEntry(captured)));
        }

        if (page.Truncated)
        {
            stack.Children.Add(Note(string.Format(
                System.Globalization.CultureInfo.CurrentUICulture,
                Strings.Dock_FolderFirstItems,
                DockFolderListing.MaxVisibleRows)));
        }

        if (page.Entries.Count == 0)
        {
            stack.Children.Add(Note(Strings.Dock_FolderEmpty));
        }

        stack.Children.Add(MakeRow(Strings.Dock_OpenInExplorer, () => DockShellOpen.TryOpen(directory)));
        _body.Children.Add(stack);
        if (Anchor is not null)
        {
            Open(Anchor, sticky: false);
        }

        return true;
    }

    private void OpenEntry(DockFolderEntry entry)
    {
        if (!entry.IsDirectory)
        {
            _ = DockShellOpen.TryOpen(entry.FullPath);
            return;
        }

        _folderStack.Add(entry.FullPath);
        if (!ShowFolderPage())
        {
            _folderStack.RemoveAt(_folderStack.Count - 1);
            Debug.WriteLine($"WharfBar folder stack did not enter {entry.FullPath}");
        }
    }

    private static TextBlock Note(string text)
    {
        var block = new TextBlock
        {
            Text = text,
            Margin = new Thickness(8, 6, 8, 2),
            Opacity = 0.7,
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        return block;
    }

    private Button MakeRow(string text, Action click, bool center = false)
    {
        var button = new Button
        {
            Content = text,
            HorizontalContentAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Left,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 4, 8, 4),
            Cursor = Cursors.Hand,
            MaxWidth = 280,
        };
        button.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>
    /// App icon + name. With a click target it becomes a button (the single-window card); without
    /// one it is the plain header above the list.
    /// </summary>
    private UIElement BuildHeader(string appTitle, ImageSource? appIcon, Action? click)
    {
        var stack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (appIcon is not null)
        {
            stack.Children.Add(BuildIcon(appIcon, HeaderIconDip));
        }

        var label = new TextBlock
        {
            Text = appTitle,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = TitleMaxWidthDip,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        stack.Children.Add(label);

        if (click is null)
        {
            return new Border
            {
                Padding = new Thickness(6, 4, 8, 4),
                Child = stack,
            };
        }

        var button = new Button
        {
            Content = stack,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 4, 8, 4),
            Cursor = Cursors.Hand,
            MaxWidth = CardMaxWidthDip,
            ToolTip = appTitle,
        };
        button.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>One window of the list: small app icon + the window title, trimmed with a full tooltip.</summary>
    private Button BuildWindowRow(DockHoverCardRow row, ImageSource? appIcon)
    {
        var stack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (appIcon is not null)
        {
            stack.Children.Add(BuildIcon(appIcon, RowIconDip));
        }

        var title = new TextBlock
        {
            Text = row.Title,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = TitleMaxWidthDip,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        stack.Children.Add(title);

        var button = new Button
        {
            Content = stack,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 4, 8, 4),
            Cursor = Cursors.Hand,
            MaxWidth = CardMaxWidthDip,
            ToolTip = row.Title,
        };
        button.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        AutomationProperties.SetName(button, row.Title);

        // The caption is trimmed; the balloon only carries the full title after a longer rest,
        // so moving across the rows does not pop text over the list.
        ToolTipService.SetInitialShowDelay(button, 600);

        IntPtr handle = row.Handle;
        button.Click += (_, _) => ActivateAndClose(handle);
        return button;
    }

    private static Image BuildIcon(ImageSource icon, double sizeDip)
    {
        var image = new Image
        {
            Width = sizeDip,
            Height = sizeDip,
            Source = icon,
            Stretch = Stretch.Uniform,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        return image;
    }

    private void ActivateAndClose(IntPtr hwnd)
    {
        Close();
        if (hwnd != IntPtr.Zero)
        {
            _activate(hwnd);
        }
    }

    /// <summary>
    /// Opens the popup at the dock's own anchor: above the bottom plate, beside the left-wall
    /// plate, and clamped into the monitor so it can never be clipped by a screen edge.
    /// </summary>
    private void Open(DockItemCell anchor, bool sticky)
    {
        IsSticky = sticky;
        _popup.StaysOpen = !sticky;
        _popup.PlacementTarget = anchor;
        _popup.Placement = PlacementMode.Custom;
        _popup.CustomPopupPlacementCallback = (popupSize, targetSize, _) =>
        {
            double scale = VisualTreeHelper.GetDpi(anchor).DpiScaleX;
            double dpi = scale > 0 ? scale : 1d;

            (double x, double y) = DockTipPlacement.ForDock(
                Vertical,
                popupSize.Width,
                popupSize.Height,
                targetSize.Width,
                targetSize.Height,
                dpi,
                DockTipPlacement.CardGapDip);

            if (TryGetScreenBounds(anchor, out Point origin, out double devicePixelsPerUnit))
            {
                RECT view = _viewport();
                (x, y) = DockTipPlacement.ClampWithin(
                    x,
                    y,
                    popupSize.Width,
                    popupSize.Height,
                    origin.X,
                    origin.Y,
                    view.Left,
                    view.Top,
                    view.Right,
                    view.Bottom,
                    devicePixelsPerUnit);
            }

            return
            [
                new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Horizontal),
            ];
        };

        _popup.IsOpen = true;
        _wasOpen = true;
        CancelClose();
    }

    /// <summary>
    /// The anchor's screen origin (device pixels) and how many device pixels one placement-callback
    /// unit is. The conversion is derived from the target's own measured width, so it holds whether
    /// the runtime hands the callback DIPs or device pixels.
    /// </summary>
    private static bool TryGetScreenBounds(DockItemCell anchor, out Point origin, out double devicePixelsPerUnit)
    {
        origin = default;
        devicePixelsPerUnit = 1d;
        if (PresentationSource.FromVisual(anchor) is null)
        {
            return false;
        }

        origin = anchor.PointToScreen(new Point(0, 0));
        Point far = anchor.PointToScreen(new Point(anchor.ActualWidth, 0));
        double deviceWidth = far.X - origin.X;
        if (deviceWidth <= 0d || anchor.ActualWidth <= 0d)
        {
            double dpi = VisualTreeHelper.GetDpi(anchor).DpiScaleX;
            devicePixelsPerUnit = dpi > 0 ? dpi : 1d;
            return true;
        }

        devicePixelsPerUnit = DockTipPlacement.DevicePixelsPerUnit(deviceWidth, anchor.ActualWidth);
        return true;
    }
}
