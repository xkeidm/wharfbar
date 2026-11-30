using System.Text;

namespace WharfBar.Native;

/// <summary>
/// Re-anchors the popup window (Win32 context menu or app-owned flyout) that a tray app opens in
/// response to a mirrored synthetic click. The physical click lands on the stealth real taskbar
/// at the screen bottom edge, so each app anchors its menu by its own strategy — icon rect at the
/// bottom, restored cursor, screen corner — anywhere but next to the icon the user actually
/// clicked in the top bar. After the click, this watcher watches for a newly created popup near
/// the clicked button and moves it below the mirror icon. Documented APIs only.
/// <para>
/// Matching is style-based, never pid-based: the 25H2 XAML tray buttons all report explorer's pid,
/// so process identity cannot distinguish the target popup from unrelated shell windows. A pure
/// geometric test is not enough either — the 2026-11-09 diag log had app flyouts and ordinary
/// framed app windows in the same bottom-edge rect band (a flyout was moved to y=33 and a normal
/// app frame could follow it). The Win32 menu class <c>#32768</c> is always the clicked app's own
/// menu; any other class must be a real popup (WS_POPUP set, no WS_CAPTION/WS_THICKFRAME frame)
/// that overlaps the click zone, so a normal framed window is never moved.
/// </para>
/// <para>
/// One watch at a time: a process-wide gate serializes the discovery watches, and every moved
/// window is claimed by the watch that moved it, so a newer watch supersedes an older reassert
/// loop instead of both moving the same popup. The diag log showed two watchers moving the same
/// <c>#32768</c> menu to 1375,33 and 1345,33 in turns (30–60 ms apart) until both move budgets
/// ran out.
/// </para>
/// </summary>
internal static class TrayMenuReanchor
{
    /// <summary>Win32 standard popup-menu window class (TrackPopupMenu).</summary>
    internal const string MenuClassName = "#32768";

    /// <summary>GWL_STYLE index for <see cref="NativeMethods.GetWindowLong"/>.</summary>
    internal const int WindowStyleIndex = -16;

    /// <summary>WS_CAPTION = WS_BORDER | WS_DLGFRAME: a titled window is never a bare popup.</summary>
    internal const int WindowCaptionStyle = 0x00C00000;

    /// <summary>WS_THICKFRAME: a resizable frame is the signature of a normal app window.</summary>
    internal const int WindowThickFrameStyle = 0x00040000;

    private const int GapPx = 4;
    private const int MinCandidateWidth = 100;
    private const int MinCandidateHeight = 60;

    /// <summary>
    /// App flyouts anchor near the clicked tray button's real slot on the parked taskbar; the
    /// zone is that slot expanded sideways/upward. A window elsewhere belongs to the app's
    /// normal UI or an unrelated shell popup, not to this click.
    /// </summary>
    private const int ZoneSideMarginPx = 320;
    private const int ZoneBottomBandPx = 460;

    /// <summary>Full-screen overlays (IME hosts, vendor overlays) are never popups.</summary>
    private const double FullScreenAreaFraction = 0.9;

    /// <summary>
    /// How long a click watches for its popup. Cold owners (Phone Link, first click after
    /// start) open theirs well past 1 s; the old caller passed a 1 s budget and timed out.
    /// </summary>
    internal const int WatchTimeoutMs = 2500;
    internal const int WatchPollMs = 40;

    /// <summary>
    /// After the first move the watch keeps discovering and re-anchoring for this long: an owner
    /// that creates its flyout asynchronously, or positions it and then moves it again, must still
    /// be caught. The watcher no longer stops at the first <c>SetWindowPos</c>.
    /// </summary>
    internal const int PostMoveWatchMs = 1000;

    /// <summary>Move elapsed time at which the diag log marks the re-anchor as "late".</summary>
    internal const int LateMoveMs = 500;

    /// <summary>
    /// How long the caller waits for the watcher thread to acknowledge it is armed. The discovery
    /// slot and the click zone are claimed synchronously before this, so a popup created inside
    /// the gesture is already "new"; the wait just guarantees the loop is really running before
    /// the Menu key / mouse message goes out.
    /// </summary>
    internal const int ArmTimeoutMs = 250;

    /// <summary>
    /// After the move, some owners (EarTrumpet, XAML flyouts) re-position their own window once
    /// their show animation or layout pass finishes. Watch that long and put it back.
    /// </summary>
    internal const int ReassertWindowMs = 1500;
    internal const int ReassertMaxMoves = 4;
    internal const int ReassertTolerancePx = 8;

    /// <summary>
    /// The process-wide single-watcher gate: at most one discovery watch is active at a time and a
    /// moved window has exactly one owning watch. A newer click supersedes the older discovery (the
    /// newest click's anchor wins) instead of being rejected — rejecting it left the second click's
    /// menu at the bottom edge, which is the "sometimes it opens below" report. Static on purpose —
    /// overlapping clicks all come through the same entry points.
    /// </summary>
    internal static readonly ReanchorWatchGate WatchGate = new();

    /// <summary>
    /// Pure: did the owner move the popup away from where it was re-anchored? A few pixels of
    /// drift (DPI rounding, shadow frame) is not worth a fight.
    /// </summary>
    internal static bool ShouldReassert(RECT current, POINT target, int tolerancePx) =>
        current.Width > 0
        && (Math.Abs(current.Left - target.X) > tolerancePx || Math.Abs(current.Top - target.Y) > tolerancePx);

    /// <summary>
    /// Pure: may the bounded reassert loop keep running? It stops as soon as the window closed,
    /// as soon as another (newer) watch has claimed the same hwnd — never fight another watcher
    /// for one popup — or when the move/time budget is spent.
    /// </summary>
    internal static bool ShouldContinueReassert(bool windowAlive, bool ownsWindow, int moves, long elapsedMs) =>
        windowAlive
        && ownsWindow
        && moves < ReassertMaxMoves
        && elapsedMs < ReassertWindowMs;

    /// <summary>True when the two screen rectangles intersect (edges touching do not count).</summary>
    internal static bool Overlaps(RECT rect, RECT other) =>
        rect.Left < other.Right
        && rect.Right > other.Left
        && rect.Top < other.Bottom
        && rect.Bottom > other.Top;

    /// <summary>
    /// The screen region a click-triggered popup can plausibly appear in: the clicked button's
    /// real rect expanded sideways and upward from the monitor's bottom edge.
    /// </summary>
    internal static RECT ComputeClickZone(RECT buttonRect, RECT monitorBounds)
    {
        return new RECT
        {
            Left = buttonRect.Left - ZoneSideMarginPx,
            Right = buttonRect.Right + ZoneSideMarginPx,
            Top = monitorBounds.Bottom - ZoneBottomBandPx,
            Bottom = monitorBounds.Bottom,
        };
    }

    /// <summary>
    /// Pure: is this pair of window styles a real popup rather than a normal app window? A bare
    /// popup menu/flyout has WS_POPUP and no caption or resizable frame; WS_EX_APPWINDOW marks a
    /// taskbar window, which a click-triggered popup never is.
    /// </summary>
    internal static bool IsRealPopupStyle(int style, int exStyle) =>
        (style & NativeMethods.WS_POPUP) != 0
        && (style & WindowCaptionStyle) != WindowCaptionStyle
        && (style & WindowThickFrameStyle) == 0
        && (exStyle & NativeMethods.WS_EX_APPWINDOW) == 0;

    /// <summary>
    /// Pure: may this newly appeared window be the popup to re-anchor? Read everything from
    /// <see cref="CandidateWindow"/> so the rule is unit-testable without Win32.
    /// <list type="bullet">
    /// <item>Cloaked, hung, invisible and own-process windows are never the clicked popup.</item>
    /// <item>Full-screen overlays (IME hosts, vendor overlays, borderless games) are rejected.</item>
    /// <item>
    /// The Win32 menu class <c>#32768</c> is accepted regardless of style and position: the owner
    /// anchors its own TrackPopupMenu anywhere on the screen.
    /// </item>
    /// <item>
    /// Any other class must be a real popup (<see cref="IsRealPopupStyle"/>), big enough for a
    /// flyout, and intersect the click zone. A normal framed app window is rejected even when it
    /// happens to overlap the zone — the 2026-11-09 diag log moved such a window to y=33.
    /// </item>
    /// </list>
    /// </summary>
    internal static bool IsReanchorCandidate(
        CandidateWindow window,
        uint ownPid,
        RECT monitorBounds,
        RECT clickZone)
    {
        if (!window.Visible || window.Hung || window.Cloaked || window.ProcessId == ownPid)
        {
            return false;
        }

        long monitorArea = (long)monitorBounds.Width * monitorBounds.Height;
        if (monitorArea > 0
            && (long)window.Rect.Width * window.Rect.Height >= monitorArea * FullScreenAreaFraction)
        {
            return false;
        }

        if (string.Equals(window.ClassName, MenuClassName, StringComparison.Ordinal))
        {
            return true;
        }

        if (window.Rect.Width < MinCandidateWidth || window.Rect.Height < MinCandidateHeight)
        {
            return false;
        }

        return IsRealPopupStyle(window.Style, window.ExStyle) && Overlaps(window.Rect, clickZone);
    }

    /// <summary>
    /// Position that centers <paramref name="menuRect"/> horizontally under the anchor (mirror
    /// icon rect) and places its top just below, clamped into the work area.
    /// </summary>
    internal static POINT ComputeAnchoredPosition(RECT menuRect, RECT anchor, RECT workArea)
    {
        int menuWidth = menuRect.Width;
        int menuHeight = menuRect.Height;
        int x = ((anchor.Left + anchor.Right) / 2) - (menuWidth / 2);
        int y = anchor.Bottom + GapPx;
        x = Math.Clamp(x, workArea.Left, Math.Max(workArea.Left, workArea.Right - menuWidth));
        y = Math.Clamp(y, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - menuHeight));
        return new POINT { X = x, Y = y };
    }

    /// <summary>
    /// Hwnds visible right now. Call this before the synthetic click so a menu that the
    /// owner creates synchronously is not already in the "existing" set when the watch starts.
    /// Cloaked windows are left out: XAML/UWP flyouts are often pre-created visible-but-cloaked
    /// and only uncloak on the click, so snapshotting them hid the very popup to move.
    /// </summary>
    internal static HashSet<IntPtr> CaptureVisibleWindows()
    {
        var existing = new HashSet<IntPtr>();
        NativeMethods.EnumWindows((hwnd, lParam) =>
        {
            if (NativeMethods.IsWindowVisible(hwnd) && !IsCloaked(hwnd))
            {
                existing.Add(hwnd);
            }

            return true;
        }, IntPtr.Zero);
        return existing;
    }

    /// <summary>
    /// Arms the popup watcher <b>before</b> the synthetic gesture is sent. Everything that decides
    /// whether a popup can be matched — the primary frame/work area, the click zone and the
    /// process-wide discovery slot — is resolved synchronously here; the returned watch then runs
    /// its discovery/re-anchor loop on a dedicated background thread for up to
    /// <see cref="WatchTimeoutMs"/> (or <see cref="ReassertWindowMs"/> after a move), and the
    /// caller waits until the loop is actually running before it posts the Menu key / mouse
    /// message. Pass a pre-click <see cref="CaptureVisibleWindows"/> snapshot so a menu created by
    /// the gesture is not treated as already open.
    /// </summary>
    /// <returns>
    /// The armed watch (owned by the caller until the loop ends), or null with a diag line when it
    /// cannot be armed — never a silent drop.
    /// </returns>
    internal static TrayReanchorWatch? Arm(RECT buttonRect, RECT anchor, HashSet<IntPtr> existing)
    {
        if (buttonRect.Width <= 0 || anchor.Width <= 0)
        {
            TrayPeekDiagnostics.LogNote(
                $"reanchor skipped: empty rect button={buttonRect.Width}x{buttonRect.Height} anchor={anchor.Width}x{anchor.Height}");
            return null;
        }

        if (existing is null)
        {
            TrayPeekDiagnostics.LogNote("reanchor skipped: no pre-click window snapshot");
            return null;
        }

        if (!TryGetPrimaryFrame(out RECT monitorBounds, out RECT workArea))
        {
            TrayPeekDiagnostics.LogNote("reanchor skipped: primary frame unavailable");
            return null;
        }

        RECT clickZone = ComputeClickZone(buttonRect, monitorBounds);
        var watch = new TrayReanchorWatch(WatchGate, monitorBounds, workArea, clickZone, anchor, existing);
        if (!watch.Start())
        {
            TrayPeekDiagnostics.LogNote($"reanchor skipped: watcher did not arm (watch={watch.Id})");
            watch.Cancel();
            return null;
        }

        TrayPeekDiagnostics.LogNote(
            $"reanchor armed watch={watch.Id} button={buttonRect.Left},{buttonRect.Top} anchor={anchor.Left},{anchor.Top} zone={clickZone.Left},{clickZone.Top},{clickZone.Right},{clickZone.Bottom}");
        return watch;
    }

    /// <summary>Snapshot of one window's matching fields; shared with the armed watch loop.</summary>
    internal static bool TryDescribeWindow(IntPtr hwnd, bool visible, out CandidateWindow window)
    {
        window = default;
        if (!NativeMethods.GetWindowRect(hwnd, out RECT rect))
        {
            return false;
        }

        _ = NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        var className = new StringBuilder(256);
        _ = NativeMethods.GetClassName(hwnd, className, className.Capacity);
        window = new CandidateWindow(
            ClassName: className.ToString(),
            Style: NativeMethods.GetWindowLong(hwnd, WindowStyleIndex),
            ExStyle: NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE),
            ProcessId: pid,
            Visible: visible,
            Cloaked: IsCloaked(hwnd),
            Hung: false,
            Rect: rect);
        return true;
    }

    internal static bool IsCloaked(IntPtr hwnd) =>
        NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out int value, sizeof(int)) == 0
        && value != 0;

    private static bool TryGetPrimaryFrame(out RECT monitorBounds, out RECT workArea)
    {
        monitorBounds = default;
        workArea = default;
        IntPtr tray = TaskbarNative.FindTrayHwnd();
        if (tray == IntPtr.Zero)
        {
            return false;
        }

        IntPtr monitor = NativeMethods.MonitorFromWindow(tray, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
        var info = new MONITORINFO
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>(),
        };
        if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            return false;
        }

        monitorBounds = info.rcMonitor;
        workArea = TaskbarNative.TryGetPrimaryWorkArea(out RECT work) ? work : info.rcWork;
        return true;
    }
}

/// <summary>
/// Pure snapshot of one top-level window: everything <see cref="TrayMenuReanchor.IsReanchorCandidate"/>
/// needs, so the rule can be exercised without Win32. <see cref="Rect"/> is in physical screen pixels.
/// </summary>
internal readonly record struct CandidateWindow(
    string ClassName,
    int Style,
    int ExStyle,
    uint ProcessId,
    bool Visible,
    bool Cloaked,
    bool Hung,
    RECT Rect);

/// <summary>
/// Process-wide single-watcher gate for the tray popup re-anchor.
/// <list type="bullet">
/// <item>At most one discovery watch is active at a time. A newer click <b>supersedes</b> the
/// older discovery instead of being rejected: a rejected second watch left its menu at the bottom
/// edge, which is exactly the intermittent "sometimes it opens below" report. The older loop sees
/// <see cref="IsWatching"/> false and stops without moving anything.</item>
/// <item>A moved hwnd belongs to exactly one watch. A newer watch supersedes the claim (the
/// newest click's anchor wins), and the older watch's re-anchor loop stops on its next check.
/// </item>
/// </list>
/// The class is pure in-memory state (no Win32), so the concurrency rules are directly testable;
/// the app keeps one static instance for the process lifetime.
/// </summary>
internal sealed class ReanchorWatchGate
{
    private readonly object _sync = new();
    private readonly Dictionary<IntPtr, long> _windowOwners = new();
    private long _activeWatchId;
    private long _lastWatchId;

    /// <summary>
    /// Takes the discovery slot. Always returns a fresh non-zero watch id; an older watch id is
    /// superseded and its <see cref="IsWatching"/> turns false, which makes its loop stop.
    /// </summary>
    internal long TryBeginWatch()
    {
        lock (_sync)
        {
            // A superseded watcher must never be able to EndWatch the active one: EndWatch only
            // clears the slot when the id still matches, so replacing the id here is enough.
            _activeWatchId = ++_lastWatchId;
            return _activeWatchId;
        }
    }

    /// <summary>True while <paramref name="watchId"/> owns the discovery slot.</summary>
    internal bool IsWatching(long watchId)
    {
        lock (_sync)
        {
            return watchId != 0 && _activeWatchId == watchId;
        }
    }

    /// <summary>
    /// Frees the discovery slot. A stale (superseded) watch id never frees the slot of the watch
    /// that replaced it — the click session and its watch are not strictly nested.
    /// </summary>
    internal void EndWatch(long watchId)
    {
        lock (_sync)
        {
            if (watchId != 0 && _activeWatchId == watchId)
            {
                _activeWatchId = 0;
            }
        }
    }

    /// <summary>
    /// Claims a window for <paramref name="watchId"/> before moving it. A newer watch supersedes
    /// an older claim; an older watch never takes a window from a newer one. Re-claiming your own
    /// window is a no-op success.
    /// </summary>
    internal bool TryClaimWindow(IntPtr hwnd, long watchId)
    {
        lock (_sync)
        {
            if (watchId == 0)
            {
                return false;
            }

            if (_windowOwners.TryGetValue(hwnd, out long owner))
            {
                if (owner == watchId)
                {
                    return true;
                }

                if (owner > watchId)
                {
                    return false;
                }
            }

            _windowOwners[hwnd] = watchId;
            return true;
        }
    }

    /// <summary>True when this watch still owns the window and may move/reassert it.</summary>
    internal bool OwnsWindow(IntPtr hwnd, long watchId)
    {
        lock (_sync)
        {
            return watchId != 0
                && _windowOwners.TryGetValue(hwnd, out long owner)
                && owner == watchId;
        }
    }

    /// <summary>
    /// Releases a window claim. Only the owning watch can release it: an older reassert loop that
    /// finishes late must not hand the window to another watch's logic.
    /// </summary>
    internal void ReleaseWindow(IntPtr hwnd, long watchId)
    {
        lock (_sync)
        {
            if (_windowOwners.TryGetValue(hwnd, out long owner) && owner == watchId)
            {
                _windowOwners.Remove(hwnd);
            }
        }
    }

    /// <summary>Number of window claims still held (0 once every watch and reassert loop ended).</summary>
    internal int HeldWindowCount
    {
        get
        {
            lock (_sync)
            {
                return _windowOwners.Count;
            }
        }
    }
}

/// <summary>
/// One armed popup watch. The watch claims the process-wide discovery slot synchronously in its
/// constructor (before the gesture that opens the popup) and then runs a bounded background loop:
/// <list type="bullet">
/// <item>discover a newly appeared popup in the click zone and move it under the clicked mirror
/// icon; keep discovering for <see cref="TrayMenuReanchor.PostMoveWatchMs"/> after the first move
/// (owners that create their flyout asynchronously, or create more than one popup window);</item>
/// <item>re-anchor a moved popup that its owner moves again, bounded by
/// <see cref="TrayMenuReanchor.ReassertWindowMs"/> / <see cref="TrayMenuReanchor.ReassertMaxMoves"/>
/// and by the per-hwnd ownership claim;</item>
/// <item>give up after <see cref="TrayMenuReanchor.WatchTimeoutMs"/> with no candidate and say so
/// in the diag log, and stop the moment a newer click supersedes the discovery slot.</item>
/// </list>
/// Each outcome is logged (<c>armed</c> / <c>moved</c> / <c>late</c> / <c>not found</c> /
/// <c>superseded</c> / <c>skipped</c>) so a live session can be diagnosed. Documented
/// <c>EnumWindows</c> / <c>SetWindowPos</c> only.
/// </summary>
internal sealed class TrayReanchorWatch
{
    /// <summary>Follow-up window after the first move: keep discovering and re-anchoring for this long.</summary>
    private static readonly int FollowUpMs = Math.Max(TrayMenuReanchor.PostMoveWatchMs, TrayMenuReanchor.ReassertWindowMs);

    private readonly ReanchorWatchGate _gate;
    private readonly long _id;
    private readonly RECT _monitorBounds;
    private readonly RECT _workArea;
    private readonly RECT _clickZone;
    private readonly RECT _anchor;
    private readonly HashSet<IntPtr> _existing;
    private readonly HashSet<IntPtr> _claimedByOthers = [];
    private readonly Dictionary<IntPtr, MovedPopup> _moved = [];
    private readonly ManualResetEventSlim _armed = new(false);
    private readonly TaskCompletionSource<bool> _discovery =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private int _ended;
    private int _cleaned;

    internal TrayReanchorWatch(
        ReanchorWatchGate gate,
        RECT monitorBounds,
        RECT workArea,
        RECT clickZone,
        RECT anchor,
        HashSet<IntPtr> existing)
    {
        _gate = gate;
        _monitorBounds = monitorBounds;
        _workArea = workArea;
        _clickZone = clickZone;
        _anchor = anchor;
        _existing = existing;

        // Claim the discovery slot here, synchronously, before the caller posts the gesture: the
        // watch is conceptually armed at this point even if the worker thread starts a moment later.
        _id = gate.TryBeginWatch();
    }

    internal long Id => _id;

    /// <summary>
    /// Starts the worker and waits (bounded) until its loop is running, so the caller can post the
    /// Menu key / mouse message knowing the watcher is already watching.
    /// </summary>
    internal bool Start()
    {
        var thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "WharfBar.TrayReanchor",
        };
        thread.Start();
        return _armed.Wait(TrayMenuReanchor.ArmTimeoutMs);
    }

    /// <summary>
    /// Waits a bounded time for the first popup move so the caller can decide whether a fallback
    /// keyboard gesture is worth trying. Returns true when a popup was moved or the watch is still
    /// looking; false only when the watch has already finished without any candidate.
    /// </summary>
    internal bool WaitForDiscovery(int timeoutMs)
    {
        Task<bool> task = _discovery.Task;
        try
        {
            return task.Wait(timeoutMs) ? task.Result : true;
        }
        catch (AggregateException)
        {
            return true;
        }
    }

    /// <summary>
    /// Stops the watch early (the gesture was refused, so no popup will appear). Cleanup happens on
    /// the worker thread; the window claims and the discovery slot are released there.
    /// </summary>
    internal void Cancel()
    {
        Interlocked.Exchange(ref _ended, 1);
        if (!_discovery.Task.IsCompleted)
        {
            _discovery.TrySetResult(false);
        }
    }

    private void Run()
    {
        _armed.Set();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long firstMoveAt = -1;
        try
        {
            while (Volatile.Read(ref _ended) == 0)
            {
                if (!_gate.IsWatching(_id))
                {
                    TrayPeekDiagnostics.LogNote($"reanchor superseded watch={_id}");
                    break;
                }

                long elapsed = sw.ElapsedMilliseconds;
                if (firstMoveAt < 0 && elapsed >= TrayMenuReanchor.WatchTimeoutMs)
                {
                    TrayPeekDiagnostics.LogNote(
                        $"reanchor not found watch={_id} elapsed={(int)elapsed}ms (no popup in the click zone)");
                    break;
                }

                if (firstMoveAt >= 0 && elapsed - firstMoveAt >= FollowUpMs)
                {
                    TrayPeekDiagnostics.LogNote(
                        $"reanchor watch done watch={_id} moved={_moved.Count} elapsed={(int)elapsed}ms");
                    break;
                }

                long sinceFirstMove = firstMoveAt < 0 ? -1 : elapsed - firstMoveAt;
                bool discoveryOpen = sinceFirstMove < 0
                    || sinceFirstMove < TrayMenuReanchor.PostMoveWatchMs;
                if (discoveryOpen)
                {
                    TryDiscoverAndMove(elapsed, ref firstMoveAt);
                }

                ReassertMoved(sw);
                Thread.Sleep(TrayMenuReanchor.WatchPollMs);
            }
        }
        catch (Exception ex)
        {
            TrayPeekDiagnostics.LogNote($"reanchor watch error watch={_id}: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            Cleanup();
        }
    }

    /// <summary>
    /// One discovery pass: find a new candidate in the click zone, claim it and move it under the
    /// mirror icon. Keeps looking after the first move (owner-created flyouts arrive late).
    /// </summary>
    private void TryDiscoverAndMove(long elapsedMs, ref long firstMoveAt)
    {
        IntPtr found = IntPtr.Zero;
        CandidateWindow foundWindow = default;
        NativeMethods.EnumWindows((hwnd, lParam) =>
        {
            if (_existing.Contains(hwnd) || _claimedByOthers.Contains(hwnd) || _moved.ContainsKey(hwnd))
            {
                return true;
            }

            // Cheap filters before crossing the Win32 boundary for class/style data; the pure
            // classifier below repeats them so the matching rules stay unit-testable.
            bool visible = NativeMethods.IsWindowVisible(hwnd);
            if (!visible || NativeMethods.IsHungAppWindow(hwnd))
            {
                return true;
            }

            if (!TrayMenuReanchor.TryDescribeWindow(hwnd, visible, out CandidateWindow window)
                || !TrayMenuReanchor.IsReanchorCandidate(window, _ownPid, _monitorBounds, _clickZone))
            {
                return true;
            }

            found = hwnd;
            foundWindow = window;
            return false;
        }, IntPtr.Zero);

        if (found == IntPtr.Zero)
        {
            return;
        }

        // Claim the window before moving it. A claim held by a newer watch means that click's
        // anchor wins — never fight over one popup.
        if (!_gate.TryClaimWindow(found, _id))
        {
            _claimedByOthers.Add(found);
            TrayPeekDiagnostics.LogNote(
                $"reanchor skip hwnd={found} class={foundWindow.ClassName}: owned by another watch");
            return;
        }

        POINT pos = TrayMenuReanchor.ComputeAnchoredPosition(foundWindow.Rect, _anchor, _workArea);
        // The click path no longer shows and hides the tray (clicks are UIA-driven and cursor-free),
        // so a popup owned by Shell_TrayWnd is not torn down at the end of the click any more: the
        // owner is left alone. SWP_NOZORDER keeps the popup's own topmost z-order, above the bar.
        uint flags = NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER;

        // A newer watch may have stolen the claim between the two checks; moving now would undo
        // its move, so drop this one instead.
        if (!_gate.OwnsWindow(found, _id))
        {
            _gate.ReleaseWindow(found, _id);
            _claimedByOthers.Add(found);
            TrayPeekDiagnostics.LogNote(
                $"reanchor skip hwnd={found} class={foundWindow.ClassName}: another watch took it");
            return;
        }

        if (!NativeMethods.SetWindowPos(found, IntPtr.Zero, pos.X, pos.Y, 0, 0, flags))
        {
            _gate.ReleaseWindow(found, _id);
            TrayPeekDiagnostics.LogNote($"reanchor move failed hwnd={found} class={foundWindow.ClassName}");
            return;
        }

        bool late = elapsedMs >= TrayMenuReanchor.LateMoveMs;
        _moved[found] = new MovedPopup(pos, Moves: 0, MovedAtMs: elapsedMs);
        if (firstMoveAt < 0)
        {
            firstMoveAt = elapsedMs;
            _discovery.TrySetResult(true);
        }

        TrayPeekDiagnostics.LogNote(
            $"reanchor moved hwnd={found} class={foundWindow.ClassName} late={late} elapsed={(int)elapsedMs}ms " +
            $"rect={foundWindow.Rect.Left},{foundWindow.Rect.Top},{foundWindow.Rect.Right},{foundWindow.Rect.Bottom} " +
            $"to {pos.X},{pos.Y}");
    }

    /// <summary>
    /// Puts a moved popup back when its owner re-positions it after our move. Stops per window when
    /// it closed, when a newer watch claims it, or when its move/time budget is spent.
    /// </summary>
    private void ReassertMoved(System.Diagnostics.Stopwatch sw)
    {
        if (_moved.Count == 0)
        {
            return;
        }

        // Collect first, mutate after: a Dictionary cannot be written while it is enumerated.
        var updates = new List<(IntPtr Hwnd, MovedPopup State, bool Finished)>(_moved.Count);
        foreach ((IntPtr hwnd, MovedPopup state) in _moved)
        {
            bool alive = NativeMethods.IsWindow(hwnd) && NativeMethods.IsWindowVisible(hwnd);
            bool owns = _gate.OwnsWindow(hwnd, _id);
            long sinceMove = sw.ElapsedMilliseconds - state.MovedAtMs;
            if (!TrayMenuReanchor.ShouldContinueReassert(alive, owns, state.Moves, sinceMove))
            {
                if (!owns)
                {
                    TrayPeekDiagnostics.LogNote(
                        $"reanchor reassert stop hwnd={hwnd}: another watch owns it");
                }

                updates.Add((hwnd, state, true));
                continue;
            }

            if (!NativeMethods.GetWindowRect(hwnd, out RECT rect))
            {
                updates.Add((hwnd, state, true));
                continue;
            }

            POINT wanted = TrayMenuReanchor.ComputeAnchoredPosition(rect, _anchor, _workArea);
            if (!TrayMenuReanchor.ShouldReassert(rect, wanted, TrayMenuReanchor.ReassertTolerancePx))
            {
                updates.Add((hwnd, state with { Target = wanted }, false));
                continue;
            }

            int moves = state.Moves + 1;
            _ = NativeMethods.SetWindowPos(
                hwnd, IntPtr.Zero, wanted.X, wanted.Y, 0, 0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER);
            updates.Add((hwnd, state with { Target = wanted, Moves = moves }, false));
            TrayPeekDiagnostics.LogNote(
                $"reanchor reassert #{moves} hwnd={hwnd} from {rect.Left},{rect.Top} to {wanted.X},{wanted.Y} (was {state.Target.X},{state.Target.Y})");
        }

        foreach ((IntPtr hwnd, MovedPopup state, bool finished) in updates)
        {
            if (finished)
            {
                _gate.ReleaseWindow(hwnd, _id);
                _moved.Remove(hwnd);
            }
            else
            {
                _moved[hwnd] = state;
            }
        }
    }

    private void Cleanup()
    {
        if (Interlocked.Exchange(ref _cleaned, 1) != 0)
        {
            return;
        }

        if (_gate.IsWatching(_id))
        {
            _gate.EndWatch(_id);
        }

        foreach (IntPtr hwnd in _moved.Keys)
        {
            _gate.ReleaseWindow(hwnd, _id);
        }

        _moved.Clear();
        if (!_discovery.Task.IsCompleted)
        {
            _discovery.TrySetResult(false);
        }

        _armed.Set();
    }

    /// <summary>Target the popup was last placed at, and how many correction moves it already cost.</summary>
    private readonly record struct MovedPopup(POINT Target, int Moves, long MovedAtMs);
}
