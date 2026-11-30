using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using WharfBar.Models;
using WharfBar.Native;
using WharfBar.Resources;
using WharfBar.Services;

namespace WharfBar.Views;

public partial class TopBarWindow
{
    private bool _trayOverflowClosePending;
    private bool _haveTraySnapshot;
    private bool _trayOverflowDragActive;
    private bool _trayOverflowUiStale;
    private IReadOnlyList<TrayMirrorItem> _trayMirrorSnapshot = [];
    private Point _trayPressOrigin;
    private Border? _trayPressHost;
    private bool _trayDragMoved;
    private bool _trayDragFromBox;
    private string? _trayDragKey;

    // Strip-reorder drag state (top bar → top bar). No OLE drag: the same captured-mouse drag that
    // already parks icons in the pill also moves them among themselves.
    private int _trayReorderInsertAt = -1;
    private List<TrayMirrorOrder.TrayStripSlot>? _trayReorderSlots;
    private Border? _trayReorderVisualHost;

    /// <summary>Last chevron tooltip text, so the 4 s poll does not churn the tooltip object.</summary>
    private string? _trayOverflowTooltip;

    private void AttachTrayOverflowBox()
    {
        TrayOverflowHost.DragStarted += OnTrayBoxDragStarted;
        TrayOverflowHost.DragHover += UpdateTrayPointerHover;
        TrayOverflowHost.DragCommit += (source, args) => FinishTrayPointerDrag(commit: true, source, args);
        TrayOverflowHost.DragLost += OnTrayBoxDragLost;
        TrayOverflowHost.IconInvoked += OnTrayOverflowIconInvoked;
        TrayOverflowHost.IconHovered += OnTrayOverflowIconHovered;
        TrayOverflowHost.NativeOverflowRequested += OnTrayOverflowNativeRequested;
        TrayOverflowHost.KeyDown += OnFlyoutHostKeyDown;
        TrayOverflowButton.MouseEnter += OnTrayOverflowChevronPointerEntered;
    }

    /// <summary>
    /// Pre-hover refresh: a tray icon is exactly what the user is looking at, so a bounded,
    /// coalesced read is scheduled here. Never from the click path — that path has its own
    /// bounded repair blip and must not add a work-area flip of its own.
    /// </summary>
    private void OnTrayIconPointerEntered(Border host)
    {
        host.SetResourceReference(Border.BackgroundProperty, TopBarContrastPalette.HitFillKey);
        _engine.TrayMirror.RequestRefresh("pointer-enter-mirror", userInitiated: true);
    }

    private void OnTrayOverflowChevronPointerEntered(object sender, MouseEventArgs e) =>
        _engine.TrayMirror.RequestRefresh("pointer-enter-chevron", userInitiated: true);

    private void OnTrayOverflowIconHovered() =>
        _engine.TrayMirror.RequestRefresh("pointer-enter-overflow", userInitiated: true);

    private void OnTrayMirrorItemMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { Tag: TrayMirrorItem } host)
        {
            return;
        }

        e.Handled = true;
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        _trayPressHost = host;
        _trayPressOrigin = e.GetPosition(null);
        _trayDragMoved = false;
        host.CaptureMouse();
        host.LostMouseCapture -= OnTrayMirrorItemLostCapture;
        host.LostMouseCapture += OnTrayMirrorItemLostCapture;
    }

    private void OnTrayMirrorItemMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not Border { Tag: TrayMirrorItem item } host
            || !ReferenceEquals(_trayPressHost, host)
            || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        if (!_trayDragMoved)
        {
            Point now = e.GetPosition(null);
            if (!TrayOverflowMembership.ExceedsDragThreshold(
                    now.X - _trayPressOrigin.X,
                    now.Y - _trayPressOrigin.Y,
                    SystemParameters.MinimumHorizontalDragDistance,
                    SystemParameters.MinimumVerticalDragDistance))
            {
                return;
            }

            _trayDragMoved = true;
            BeginTrayPointerDrag(item.Key, fromBox: false);
        }

        UpdateTrayPointerHover(host, e);
    }

    private void OnTrayMirrorItemMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { Tag: TrayMirrorItem item } host || !ReferenceEquals(_trayPressHost, host))
        {
            return;
        }

        bool dragged = _trayDragMoved;
        _trayPressHost = null;
        _trayDragMoved = false;
        e.Handled = true;
        if (dragged)
        {
            FinishTrayPointerDrag(commit: true, host, e);
            if (host.IsMouseCaptured)
            {
                host.ReleaseMouseCapture();
            }

            return;
        }

        if (host.IsMouseCaptured)
        {
            host.ReleaseMouseCapture();
        }

        TrayClick kind = e.ClickCount >= 2 ? TrayClick.DoubleLeft : TrayClick.Left;
        ForwardTrayClick(item, kind, host);
    }

    private void OnTrayMirrorItemLostCapture(object sender, MouseEventArgs e)
    {
        if (!_trayDragMoved || _trayPressHost is null)
        {
            return;
        }

        Border host = _trayPressHost;
        _trayPressHost = null;
        _trayDragMoved = false;
        bool commit = sender is FrameworkElement source
            && (TryPointerOverBox(source, e) || (_trayDragFromBox && TryPointerOver(source, e, StatusStrip)));
        FinishTrayPointerDrag(commit, host, e);
    }

    private void OnTrayBoxDragLost(FrameworkElement source, MouseEventArgs e)
    {
        bool commit = TryPointerOverBox(source, e)
            || (_trayDragFromBox && TryPointerOver(source, e, StatusStrip));
        FinishTrayPointerDrag(commit, source, e);
    }

    private void OnTrayBoxDragStarted(string key) => BeginTrayPointerDrag(key, fromBox: true);

    private void BeginTrayPointerDrag(string key, bool fromBox)
    {
        _trayOverflowDragActive = true;
        _trayDragFromBox = fromBox;
        _trayDragKey = key;
        _trayReorderInsertAt = -1;
        _trayReorderSlots = fromBox ? null : CaptureTraySlots();
        _trayReorderVisualHost = null;
        if (!fromBox && _trayMirrorImages.TryGetValue(key, out Border? dragged))
        {
            // The dragged icon stays visible (no OLE drag image): dim it in place instead.
            dragged.Opacity = 0.55;
            _trayReorderVisualHost = dragged;
        }
    }

    private void UpdateTrayPointerHover(FrameworkElement source, MouseEventArgs e)
    {
        if (_trayDragKey is null)
        {
            return;
        }

        if (TryPointerOverBox(source, e))
        {
            // Drop-target plate through the live bar palette (the old fixed #33FFFFFF was a
            // dark-theme-only wash); ClearValue below restores the style's plain rest state.
            TrayOverflowButton.SetResourceReference(Border.BackgroundProperty, TopBarContrastPalette.HitFillKey);
            HideTrayDropCue();
            if (!_trayDragFromBox)
            {
                OpenTrayOverflowBox();
            }
        }
        else
        {
            TrayOverflowButton.ClearValue(Border.BackgroundProperty);
            if (!_trayDragFromBox)
            {
                UpdateTrayReorderCue(e);
            }
        }
    }

    /// <summary>
    /// Slot geometry in the ItemsControl's coordinate space, captured when the drag begins so the
    /// insertion line does not chase a moving layout.
    /// </summary>
    private List<TrayMirrorOrder.TrayStripSlot> CaptureTraySlots()
    {
        var slots = new List<TrayMirrorOrder.TrayStripSlot>();
        foreach (object child in TrayMirrorItems.Items)
        {
            if (child is not Border host || host.Tag is not TrayMirrorItem item)
            {
                continue;
            }

            try
            {
                Point left = host.TranslatePoint(new Point(0, 0), TrayMirrorItems);
                slots.Add(new TrayMirrorOrder.TrayStripSlot(item.Key, left.X, host.ActualWidth));
            }
            catch (InvalidOperationException)
            {
                // Not connected to the visual tree any more (window recreating): skip the slot.
            }
        }

        return slots;
    }

    /// <summary>Resolves the reorder insertion gap under the pointer; false when it is off the strip.</summary>
    private bool TryResolveTrayInsertAt(MouseEventArgs e, out int insertAt)
    {
        insertAt = -1;
        if (_trayDragKey is null || _trayReorderSlots is not { Count: > 0 })
        {
            return false;
        }

        Point pointer;
        try
        {
            // Works under mouse capture: relative to the ItemsControl even outside its bounds.
            pointer = e.GetPosition(TrayMirrorItems);
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        if (pointer.X < -12
            || pointer.X > TrayMirrorItems.ActualWidth + 12
            || pointer.Y < -14
            || pointer.Y > TrayMirrorItems.ActualHeight + 14)
        {
            return false;
        }

        int resolved = TrayMirrorOrder.ResolveInsertionIndex(_trayReorderSlots, _trayDragKey, pointer.X);
        if (resolved < 0)
        {
            return false;
        }

        insertAt = resolved;
        return true;
    }

    private void UpdateTrayReorderCue(MouseEventArgs e)
    {
        if (_trayDragKey is null || _trayReorderSlots is null
            || !TryResolveTrayInsertAt(e, out int insertAt))
        {
            HideTrayDropCue();
            _trayReorderInsertAt = -1;
            return;
        }

        _trayReorderInsertAt = insertAt;
        try
        {
            double edge = TrayMirrorOrder.InsertionEdge(_trayReorderSlots, _trayDragKey, insertAt);
            Point onBar = TrayMirrorItems.TranslatePoint(new Point(edge, 0), BarGrid);
            TrayDropCue.Margin = new Thickness(onBar.X - 1, 0, 0, 0);
            TrayDropCue.Visibility = Visibility.Visible;
        }
        catch (InvalidOperationException)
        {
            HideTrayDropCue();
        }
    }

    private void HideTrayDropCue() => TrayDropCue.Visibility = Visibility.Collapsed;

    private void ResetTrayDragVisuals()
    {
        _trayReorderInsertAt = -1;
        _trayReorderSlots = null;
        if (_trayReorderVisualHost is not null)
        {
            _trayReorderVisualHost.Opacity = 1;
            _trayReorderVisualHost = null;
        }

        HideTrayDropCue();
    }

    private void FinishTrayPointerDrag(bool commit, FrameworkElement? source, MouseEventArgs? e)
    {
        string? key = _trayDragKey;
        bool fromBox = _trayDragFromBox;

        // Resolve the reorder gap while the drag key and slot geometry are still available.
        int reorderInsertAt = -1;
        bool overTrayStrip = false;
        if (commit && !fromBox && e is not null && TryResolveTrayInsertAt(e, out int resolved))
        {
            reorderInsertAt = resolved;
            overTrayStrip = true;
        }

        _trayDragKey = null;
        _trayDragFromBox = false;
        _trayOverflowDragActive = false;
        TrayOverflowButton.ClearValue(Border.BackgroundProperty);
        ResetTrayDragVisuals();

        bool overBox = false;
        bool overStrip = false;
        if (commit && source is not null && e is not null)
        {
            overBox = TryPointerOverBox(source, e);
            overStrip = TryPointerOver(source, e, StatusStrip);
        }

        if (key is null)
        {
            FlushTrayOverflowUi();
            return;
        }

        if (overBox)
        {
            ParkTrayIcon(key);
        }
        else if (fromBox && overStrip)
        {
            RestoreTrayIcon(key);
        }
        else if (overTrayStrip)
        {
            PersistTrayReorder(key, reorderInsertAt);
        }
        else
        {
            FlushTrayOverflowUi();
        }
    }

    /// <summary>
    /// Persists the dragged icon's new slot as the full strip order (<c>topBar.trayOrder</c>) and
    /// re-applies the held snapshot. A reorder is a pure list change: it must not re-read the tray
    /// (no state blip) and it must not forward a click (the mouse-up was a drag).
    /// </summary>
    private void PersistTrayReorder(string draggedKey, int insertAt)
    {
        IReadOnlyList<string>? box = _config.Current.TopBar?.TrayOverflowIcons;
        IReadOnlyList<TrayMirrorItem> unique = TrayMirrorOrder.UniqueByKey(
            _trayMirrorSnapshot.Where(item => !TrayOverflowMembership.IsInBox(box, item.Key)).ToList());
        IReadOnlyList<string> displayed = TrayMirrorOrder.MergeSavedOrder(
            unique.Select(static item => item.Key).ToList(),
            _config.Current.TopBar?.TrayOrder,
            box);
        var next = displayed.ToList();
        if (!TrayMirrorOrder.MoveToInsertion(next, draggedKey, insertAt))
        {
            FlushTrayOverflowUi();
            return;
        }

        TopBarConfig? top = _config.Current.TopBar;
        if (top is null)
        {
            FlushTrayOverflowUi();
            return;
        }

        top.TrayOrder = next;
        _config.Save(_config.Current);

        // After the mouse handler returns, so the dragged host is not replaced under the pointer.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_haveTraySnapshot && !_trayOverflowDragActive)
            {
                ApplyTrayMirror(_trayMirrorSnapshot);
            }
        });
    }

    private bool TryPointerOverBox(FrameworkElement source, MouseEventArgs e) =>
        TryPointerOver(source, e, TrayOverflowButton)
        || (TrayOverflowPopup.IsOpen && TryPointerOver(source, e, TrayOverflowHost));

    private static bool TryPointerOver(FrameworkElement source, MouseEventArgs e, FrameworkElement target)
    {
        if (!target.IsVisible || target.ActualWidth <= 0 || target.ActualHeight <= 0)
        {
            return false;
        }

        try
        {
            Point screen = source.PointToScreen(e.GetPosition(source));
            Point local = target.PointFromScreen(screen);
            return local.X >= 0 && local.Y >= 0 && local.X <= target.ActualWidth && local.Y <= target.ActualHeight;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void FlushTrayOverflowUi()
    {
        if (!_trayOverflowUiStale || !_haveTraySnapshot || _trayOverflowDragActive)
        {
            return;
        }

        _trayOverflowUiStale = false;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_haveTraySnapshot && !_trayOverflowDragActive)
            {
                ApplyTrayMirror(_trayMirrorSnapshot);
            }
        });
    }

    private void ToggleTrayOverflowBox()
    {
        if (TrayOverflowPopup.IsOpen)
        {
            CloseTrayOverflowBox();
            return;
        }

        OpenTrayOverflowBox();
    }

    private void OpenTrayOverflowBox()
    {
        if (!Monitor.IsPrimary || TrayOverflowPopup.IsOpen)
        {
            return;
        }

        CloseIsland();
        CloseQuickSettings();
        CloseBrightness();
        CloseMedia();
        CloseClockPanel();
        CancelPendingClose(TrayOverflowHost, ref _trayOverflowClosePending);
        if (_haveTraySnapshot)
        {
            TrayOverflowHost.SetItems(ParkedTrayIcons(
                _trayMirrorSnapshot,
                _config.Current.TopBar?.TrayOverflowIcons));
        }

        TrayOverflowPopup.PlacementTarget = TrayOverflowButton;
        TrayOverflowPopup.IsOpen = true;
    }

    private void OnTrayOverflowPopupOpened(object sender, EventArgs e)
    {
        CancelPendingClose(TrayOverflowHost, ref _trayOverflowClosePending);
        TrayOverflowHost.OnFlyoutOpened();
        AnimateFlyoutOpen(TrayOverflowHost);
    }

    private void CloseTrayOverflowBox(bool animate = true)
    {
        if (!TrayOverflowPopup.IsOpen)
        {
            _trayOverflowClosePending = false;
            return;
        }

        if (animate && !_trayOverflowClosePending)
        {
            _trayOverflowClosePending = true;
            AnimateFlyoutClose(TrayOverflowHost, () =>
            {
                _trayOverflowClosePending = false;
                TrayOverflowPopup.IsOpen = false;
            });
        }
        else
        {
            CancelPendingClose(TrayOverflowHost, ref _trayOverflowClosePending);
            TrayOverflowPopup.IsOpen = false;
        }
    }

    private void OnTrayOverflowIconInvoked(TrayOverflowInvokeRequest request) =>
        ForwardTrayClick(request.Item, request.Kind, request.Source);

    private void OnTrayOverflowNativeRequested(object? sender, EventArgs e)
    {
        CloseTrayOverflowBox(animate: false);
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            new Action(() => _engine.TrayOverflow.TryOpen()));
    }

    private void ParkTrayIcon(string key) => CommitTrayOverflow(TrayOverflowMembership.MoveIn(
        _config.Current.TopBar?.TrayOverflowIcons,
        key));

    private void RestoreTrayIcon(string key) => CommitTrayOverflow(TrayOverflowMembership.MoveOut(
        _config.Current.TopBar?.TrayOverflowIcons,
        key));

    private void CommitTrayOverflow(List<string> next)
    {
        TopBarConfig top = _config.Current.TopBar;
        IReadOnlyList<string> current = TrayOverflowMembership.Normalize(top.TrayOverflowIcons);
        if (current.SequenceEqual(next, StringComparer.Ordinal))
        {
            return;
        }

        top.TrayOverflowIcons = next;
        _config.Save(_config.Current);
        if (!_haveTraySnapshot)
        {
            return;
        }

        if (_trayOverflowDragActive)
        {
            _trayOverflowUiStale = true;
            return;
        }

        // After the mouse handler returns, so the dragged icon is not removed under the pointer.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_haveTraySnapshot && !_trayOverflowDragActive)
            {
                ApplyTrayMirror(_trayMirrorSnapshot);
            }
        });
    }

    private List<TrayMirrorItem> ParkedTrayIcons(
        IReadOnlyList<TrayMirrorItem> items,
        IEnumerable<string>? box)
    {
        var byKey = new Dictionary<string, TrayMirrorItem>(StringComparer.Ordinal);
        foreach (TrayMirrorItem item in items)
        {
            byKey[item.Key] = item;
        }

        var parked = new List<TrayMirrorItem>();
        foreach (string key in TrayOverflowMembership.BoxedKeys(byKey.Keys, box))
        {
            if (byKey.TryGetValue(key, out TrayMirrorItem? item))
            {
                parked.Add(item);
            }
        }

        // The mirror host collapses when nothing is left on the bar; the chevron then has to say
        // why instead of showing an unexplained gap (ADR-009 keeps hidden icons in Win+B).
        UpdateTrayOverflowTooltip(visibleIconCount: items.Count - parked.Count, mirrorItemCount: items.Count);
        return parked;
    }

    /// <summary>
    /// Keeps the chevron tooltip honest for an empty mirror: "still reading" vs "the tray really has
    /// no app icons — open Windows' hidden icons (Win+B)". Only a <b>verified</b> empty tray
    /// (<see cref="TrayMirrorState.TrayConfirmedEmpty"/>) claims the latter; an unread or
    /// inconclusive read never pretends to be a fact. No layout/style change, tooltip text only.
    /// </summary>
    private void UpdateTrayOverflowTooltip(int visibleIconCount, int mirrorItemCount)
    {
        TrayOverflowTooltip tooltip = TrayMirrorStates.TooltipFor(
            visibleIconCount,
            mirrorItemCount,
            _engine.TrayMirror.State);

        string text = tooltip switch
        {
            TrayOverflowTooltip.NoVisibleIcons => Strings.TrayOverflow_NoVisibleIcons,
            TrayOverflowTooltip.Unread => Strings.TrayOverflow_Unread,
            _ => Strings.TopBar_TrayOverflow,
        };

        if (string.Equals(_trayOverflowTooltip, text, StringComparison.Ordinal))
        {
            return;
        }

        _trayOverflowTooltip = text;
        SetPlainToolTip(TrayOverflowButton, text);
    }
}
