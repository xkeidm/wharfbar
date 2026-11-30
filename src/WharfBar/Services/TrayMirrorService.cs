using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using WharfBar.Models;
using WharfBar.Native;
using System.Threading;

namespace WharfBar.Services;

/// <summary>
/// Polls the real tray and publishes a filtered snapshot for the top bar mirror (ADR-009).
/// Hybrid source: the classic <c>ToolbarWindow32</c> via documented comctl32 TB_* messages when
/// present (real icons, older Windows); UI Automation as the Windows 11 25H2+ fallback (the
/// classic toolbar was removed there). Read-only: the only shell state it touches is the bounded
/// state blip that unparks the tray to read it; nothing else is modified.
/// <para>
/// <b>Clicks never move the physical cursor.</b> UI Automation's <c>InvokePattern</c> (left) and
/// button focus + the Menu key (right) replay the gesture on the cached tray button, and a cached
/// element keeps working while the tray is hidden (measured on 25H2: a fresh UIA walk returns 0
/// buttons, yet the element captured earlier still invokes and still opens its context menu).
/// When the cached element has died (XAML rebuild, explorer restart) one bounded, cursor-free
/// state blip re-reads the tray and the gesture is replayed on the fresh element.
/// </para>
/// <para>
/// Refresh: the parked auto-hide tray virtualizes its XAML buttons, so a read needs the tray
/// unparked. Only the gated state blip (<see cref="TrayStateBlipGate"/>) unparks it — there is no
/// cursor-hopping hover reveal any more — and the icon pixel capture rides inside that blip.
/// A read that comes back empty never clears a populated mirror (a stale icon beats a blank bar).
/// Besides the bootstrap/retry/upkeep budget, bounded event-driven requests
/// (<see cref="RequestRefresh"/>) refresh a populated mirror when tray state changes without the
/// tooltip changing — a VPN connect/disconnect, a session unlock, a power resume, or the user
/// pointing at an icon. They are coalesced into the next poll and rate-limited by the gate; a click
/// and a theme change still never spend a blip.
/// </para>
/// <para>
/// Two things must not cost one of those refreshes: the shell's desktop is never a "fullscreen app"
/// that blocks a blip (it covers its monitor and is the foreground window whenever no app has focus,
/// see <see cref="TrayFullscreenBlockPolicy"/>), and a hover that lands inside the user cooldown
/// waits for the cooldown instead of being discarded (see <see cref="TrayStateBlipGate.UserRefreshMaxAge"/>).
/// Without the first one a VPN toggle was dropped for the whole session — the 2026-11-27 Tailscale
/// report — and without the second the pointer had to leave the icon and come back before it could
/// ever be refreshed.
/// </para>
/// </summary>
internal sealed class TrayMirrorService : IDisposable
{
    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(4);

    /// <summary>Time the shell gets to rebuild the XAML tray around a show before it is read.</summary>
    private const int PeekSettleMs = 160;

    /// <summary>
    /// Budget for the state blip to actually unpark the tray. <c>ABM_SETSTATE(0)</c> is
    /// asynchronous (measured 0.3–1.2 s), and a read taken while the bar still sits in its 2 px
    /// sliver sees the virtualized XAML tray: 0 buttons that say nothing about the tray.
    /// 2026-11-09 diag: one start had the tray fully on screen at read time, the next was still
    /// parked and the false "empty" blanked the mirror for the whole session.
    /// </summary>
    private const int UnparkWaitTimeoutMs = 1500;

    /// <summary>Budget for the verified <c>SetWindowPos</c> fallback when the state drop did not unpark it.</summary>
    private const int UnparkMoveTimeoutMs = 600;

    /// <summary>
    /// Second read before a shown tray may be declared empty: explorer rebuilds the XAML tray
    /// around every show, so the first read right after the reveal is often the rebuild, not the
    /// tray (a false <see cref="TrayBlipOutcome.ConfirmedEmpty"/> used to wipe the whole mirror).
    /// </summary>
    private const int EmptyConfirmDelayMs = 220;

    /// <summary>Taskbar strip height the state flip would reserve (physical px, 100–150 % DPI).</summary>
    private const int ReservedStripPx = 72;

    /// <summary>How long a click session waits for a running state blip to release the tray peek.</summary>
    private const int ClickJoinGraceMs = 3000;

    /// <summary>
    /// Budget for the click repair path: drop the app-bar state, let explorer unpark the tray,
    /// read it and replay the gesture. Only reached when a cached UIA element has died.
    /// </summary>
    private const int ClickRepairTimeoutMs = 1500;

    /// <summary>How long a click waits for the re-anchor watcher to place the owner's popup.</summary>
    private const int ClickReanchorWaitMs = 450;

    /// <summary>Gap between the two invoked left clicks that make up a mirrored double-click.</summary>
    private const int DoubleClickGapMs = 90;

    /// <summary>A click repair re-captures the strip only when the last capture is older than this.</summary>
    private static readonly TimeSpan ClickCaptureMinAge = TimeSpan.FromSeconds(15);

    /// <summary>Attempts for the repair path's fresh UIA read (the shell rebuilds the tree on show).</summary>
    private const int RepairReadAttempts = 4;

    /// <summary>
    /// Why a refresh returned no icons. The decision to clear the mirror needs exactly this distinction:
    /// only <see cref="ConfirmedEmpty"/> is <b>evidence</b> about the tray (the tray was shown,
    /// yet read as empty); every other value means "we never looked", and the snapshot is kept.
    /// </summary>
    internal enum TrayBlipOutcome
    {
        /// <summary>Never attempted: throttled, mid-click, user busy, or full screen. Not evidence.</summary>
        Skipped,

        /// <summary>Attempted but the peek did not open / the tray never came on screen / UIA navigation threw — the tray was never read.</summary>
        Inconclusive,

        /// <summary>Attempted, the tray was shown, and the read came back empty: the tray really is empty.</summary>
        ConfirmedEmpty,

        /// <summary>Attempted and icons were read (and also returned).</summary>
        Refreshed,
    }

    private readonly Dispatcher _dispatcher;
    private readonly TaskbarVisibilityService _taskbar;
    private readonly System.Threading.Timer _timer;
    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private Dispatcher? _staDispatcher;
    private ImageSource? _fallback;
    private IntPtr _lastToolbar;
    private bool _disposed;
    private int _clickBusy;

    // A state blip (unpark the tray, read it, park it again) and a click repair both need the
    // tray shown. One gate serializes them: the poll runs on the STA worker, a click on a
    // background thread. The poll never blocks on it (a queued click read runs on the same
    // dispatcher, so blocking there would deadlock); it just skips the tick.
    private readonly SemaphoreSlim _peekGate = new(1, 1);

    // A parked tray reads empty on every poll; that is not evidence and must never blank the
    // bar. An empty read never clears a held snapshot — a stale icon beats a blank bar (and the
    // work-area jump that filling it would need).
    private readonly TrayIconCache<ImageSource> _iconCache = new();
    private IReadOnlyList<TrayMirrorItem> _lastGoodUiaItems = [];
    private IReadOnlyList<TrayMirrorItem> _lastPublished = [];

    /// <summary>
    /// Mirror state of the last publish. A state-only change (empty mirror: not read yet →
    /// verified empty) must still reach the bar, otherwise the chevron keeps saying "reading…".
    /// </summary>
    private TrayMirrorState _lastPublishedState = TrayMirrorState.Unread;
    private int _lastDirectReadCount = int.MinValue;
    private DateTime _lastPixelCapture;

    // State-blip bookkeeping, per explorer instance (reset when Shell_TrayWnd changes).
    private IntPtr _shellTray;

    // State blips spent on this explorer instance. A counter, not a bool: a bootstrap that never
    // read the tray (lost unpark race, UIA walk threw, peek refused) is NOT evidence that the tray
    // is empty, so the gate may retry it a bounded number of times while the mirror is still blank.
    private int _bootstrapBlips;
    private bool _stateBlipConfirmedEmpty;
    private DateTime _lastStateChange;

    // Event-driven refresh intent: one pending request at a time, coalesced (a user-initiated
    // hover upgrades a background event). It is consumed by the next poll that can spend a blip,
    // and a request that ages out of its intent window is dropped instead of being replayed against
    // a much newer tray state.
    // _refreshRequestKind: 0 = none, 1 = background, 2 = user-initiated.
    private int _refreshRequestKind;
    private long _refreshRequestTicks;

    // One diag line per request: a hover that lands inside the cooldown waits (see TryRefreshTray)
    // and would otherwise log the same deferral every 4 s poll.
    private volatile bool _refreshDeferredLogged;

    // A bootstrap that the blocked-window checks keep deferring must not stay deferred forever:
    // with the bar empty the mirror gets no icons at all (2026-11-10 field report on a
    // dual-monitor PC — a maximized window on the primary monitor deferred the only read for the
    // whole session). After MaxBlockedBootstrapWait one blip runs anyway.
    private DateTime _bootstrapBlockedAt;

    // Fullscreen-on-primary skips were silent; log the transition once instead of every poll.
    private bool _fullscreenBlockedLogged;

    // Once UIA has delivered icons, the mirror source is locked for the session: the
    // classic toolbar can transiently reappear during state blips (unpark windows) and
    // its differently-keyed items would wipe and re-add the whole mirror on every flip.
    private bool _uiaLocked;

    // 1 while a poll is posted/running on the STA worker; coalesces timer ticks so a slow poll
    // cannot build a backlog of duplicate polls (see QueuePoll).
    private int _pollQueued;

    internal TrayMirrorService(Dispatcher dispatcher, TaskbarVisibilityService taskbar)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _taskbar = taskbar ?? throw new ArgumentNullException(nameof(taskbar));

        // Desktop-scope UIA walks (TrayUiaReader) return empty/throw on MTA threads and
        // need a pumping STA apartment, so every read runs on this dedicated STA
        // dispatcher thread; timers/clicks just schedule work onto it.
        var staThread = new Thread(() =>
        {
            _staDispatcher = Dispatcher.CurrentDispatcher;
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "WharfBar.TrayMirror",
        };
        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();

        _timer = new System.Threading.Timer(
            _ => QueuePoll(),
            null,
            PollInterval,
            PollInterval);

        // Event-driven freshness: a tray icon can change its pixels without changing its tooltip
        // (the VPN connected/disconnected report), so a populated snapshot would otherwise stay
        // stale for the whole session. These only queue a request; the gated blip decides.
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        NetworkChange.NetworkAddressChanged += OnNetworkAvailabilityChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    /// <summary>
    /// Coalesced, bounded refresh request from outside the poll (network/session/power events and
    /// the bar's pointer-enter hooks). The request only reaches the tray through the gated state
    /// blip; the gate's cooldowns (≥60 s user-initiated, ≥5 min background) and the fullscreen
    /// exclusion still apply, and one poll carries at most one request.
    /// <para>
    /// A user-initiated request upgrades a pending background one (the user is looking at the
    /// icon right now). Call it from pointer-enter, never from a click: a click has its own
    /// bounded repair blip and must not cause an extra work-area flip.
    /// </para>
    /// </summary>
    internal void RequestRefresh(string reason, bool userInitiated)
    {
        if (_disposed)
        {
            return;
        }

        // Startup is the bootstrap's job; a network/session event during the first seconds would
        // only add a second work-area flip right behind it (the desktop is still settling).
        if (DateTime.UtcNow - _startedUtc < TrayStateBlipGate.StartupQuietPeriod)
        {
            TrayPeekDiagnostics.LogNote($"refresh dropped reason=startup-warmup source={reason}");
            return;
        }

        // A pointer can enter an icon while its own click session is still replaying the gesture;
        // that click already has a bounded repair blip and the extra flip must not interleave.
        if (Volatile.Read(ref _clickBusy) != 0)
        {
            TrayPeekDiagnostics.LogNote($"refresh dropped reason=click-in-flight source={reason}");
            return;
        }

        int wanted = userInitiated ? 2 : 1;
        int current = Volatile.Read(ref _refreshRequestKind);
        bool hadRequest = Interlocked.Read(ref _refreshRequestTicks) != 0;
        if (current >= wanted)
        {
            // Already queued at the same or a higher priority: this event is coalesced into it.
            if (hadRequest)
            {
                return;
            }
        }

        Interlocked.Exchange(ref _refreshRequestKind, wanted);
        Interlocked.Exchange(ref _refreshRequestTicks, DateTime.UtcNow.Ticks);
        _refreshDeferredLogged = false;
        if (!hadRequest)
        {
            TrayPeekDiagnostics.LogNote($"refresh requested reason={reason} user={userInitiated}");
        }

        QueuePoll();
    }

    private void OnNetworkAvailabilityChanged(object? sender, EventArgs e) =>
        RequestRefresh("network-change", userInitiated: false);

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        // A lock/unlock can swap tray icons (VPN clients, IM apps) without a network event.
        if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.SessionLogon)
        {
            RequestRefresh($"session-{e.Reason}", userInitiated: false);
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        // Resume rebuilds tray clients; the cached pixels may predate sleep.
        if (e.Mode == PowerModes.Resume)
        {
            RequestRefresh("power-resume", userInitiated: false);
        }
    }

    /// <summary>
    /// Posts one poll onto the STA worker unless the previous one is still pending or running.
    /// The timer fires on a thread-pool thread; without this gate a slow poll (a visible tray
    /// costs a full UI Automation walk) would queue a backlog of duplicate polls that then run
    /// back to back on the worker.
    /// </summary>
    private void QueuePoll()
    {
        if (_disposed || Interlocked.Exchange(ref _pollQueued, 1) != 0)
        {
            return;
        }

        Dispatcher? dispatcher = _staDispatcher;
        if (dispatcher is null)
        {
            Interlocked.Exchange(ref _pollQueued, 0);
            return;
        }

        _ = dispatcher.BeginInvoke(Poll, DispatcherPriority.Background);
    }

    /// <summary>Queues <paramref name="action"/> onto the STA dispatcher and waits for it.</summary>
    private T RunOnSta<T>(Func<T> action)
    {
        Dispatcher? dispatcher = _staDispatcher;
        if (dispatcher is null)
        {
            throw new InvalidOperationException("Tray mirror STA worker not started.");
        }

        return dispatcher.Invoke(action, DispatcherPriority.Send);
    }

    internal event EventHandler? Changed;

    internal IReadOnlyList<TrayMirrorItem> Items { get; private set; } = [];

    /// <summary>
    /// What the bar may honestly say about the tray: populated, verified-empty (icons are in
    /// Windows' hidden area) or not read yet. Drives the chevron tooltip so an empty mirror is
    /// never silent (ADR-009 keeps hidden icons in <c>Win+B</c>).
    /// </summary>
    internal TrayMirrorState State { get; private set; } = TrayMirrorState.Unread;

    internal void Reenumerate() => _ = _staDispatcher?.BeginInvoke(Poll, DispatcherPriority.Background);

    /// <summary>
    /// Windows theme / accent / colorization changed: tray apps swap their light/dark icon
    /// variants and the captured crops carry the old taskbar paint. The next gated state blip
    /// re-captures them; the request only re-runs the poll so a dead cached element list is
    /// rebuilt as soon as the gate allows a blip.
    /// </summary>
    internal void NotifyAppearanceChanged() => Reenumerate();

    /// <summary>
    /// Replays a click on a mirrored tray icon <b>without touching the physical cursor</b>.
    /// Classic toolbar (older Windows): documented TB_* mouse messages at the item rect.
    /// UIA (Windows 11 25H2+): the button element cached in the mirror snapshot is driven with
    /// <c>InvokePattern</c> (left / double) or focus + the Menu key (right). A cached element keeps
    /// working while the tray is hidden (measured on 25H2), so the click needs no peek at all; if
    /// the element has died, one bounded state blip re-reads the tray and replays the gesture.
    /// <paramref name="anchorRect"/> is the mirror icon's on-screen rect (physical px); the
    /// re-anchor watcher moves the owner's popup/menu under it.
    /// </summary>
    internal void Click(TrayMirrorItem item, TrayClick kind, Rect anchorRect)
    {
        if (item.Tag is not AutomationElement)
        {
            IntPtr toolbar = _lastToolbar;
            if (toolbar == IntPtr.Zero)
            {
                return;
            }

            RECT anchor = ToNativeRect(anchorRect);
            if (anchor.Width > 0 && TrayToolbar.TryGetItemScreenRect(toolbar, item.Index, out RECT button))
            {
                // Snapshot before SendMessage: the owner may create the menu inside that call. The
                // watch is armed (running) before the mouse message is posted.
                _ = BeginReanchor(button, anchor);
            }

            TrayToolbar.ClickItem(toolbar, item.Index, kind);
            return;
        }

        // Claim the busy flag synchronously: the STA poll checks it at entry, so a state blip
        // cannot start between this call being queued and its Task.Run beginning. A click that
        // arrives while another one is still running is dropped — replaying two gestures on the
        // same XAML button concurrently opens two popups and corrupts the focus/menu-key path.
        if (Interlocked.CompareExchange(ref _clickBusy, 1, 0) != 0)
        {
            TrayPeekDiagnostics.LogNote("click skipped: another click session is active");
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                ClickUia(item, kind, anchorRect);
            }
            catch (Exception ex)
            {
                TrayPeekDiagnostics.LogNote($"click ERROR: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _clickBusy, 0);
            }
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        NetworkChange.NetworkAddressChanged -= OnNetworkAvailabilityChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _timer.Dispose();
        _staDispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
    }

    /// <summary>
    /// Next pending event-driven refresh (user-initiated wins), or
    /// <see cref="TrayStateBlipReason.None"/>. A request older than its intent window is dropped:
    /// a hover must not jump the desktop later, and a background request waiting behind e.g. a
    /// fullscreen app must not replay against a much newer tray state.
    /// </summary>
    private TrayStateBlipReason TakeRefreshRequest(DateTime now)
    {
        int kind = Volatile.Read(ref _refreshRequestKind);
        long ticks = Interlocked.Read(ref _refreshRequestTicks);
        if (kind == 0 || ticks == 0)
        {
            return TrayStateBlipReason.None;
        }

        bool userInitiated = kind >= 2;
        TimeSpan age = now - new DateTime(ticks, DateTimeKind.Utc);
        if (TrayStateBlipGate.IsRefreshRequestStale(userInitiated, age))
        {
            ClearRefreshRequest();
            TrayPeekDiagnostics.LogNote(
                $"refresh request dropped reason=stale user={userInitiated} age={age.TotalSeconds:F0}s");
            return TrayStateBlipReason.None;
        }

        return userInitiated ? TrayStateBlipReason.UserRefresh : TrayStateBlipReason.BackgroundRefresh;
    }

    private void ClearRefreshRequest()
    {
        Interlocked.Exchange(ref _refreshRequestKind, 0);
        Interlocked.Exchange(ref _refreshRequestTicks, 0);
    }

    /// <summary>
    /// Drops a queued <b>user</b> refresh whose moment has passed (a click started, or another
    /// peek holds the tray). A background request keeps waiting inside its intent window — a VPN
    /// state change must still land when the gate opens.
    /// </summary>
    private void DropPendingUserRefresh(string reason)
    {
        if (Volatile.Read(ref _refreshRequestKind) < 2)
        {
            return;
        }

        ClearRefreshRequest();
        TrayPeekDiagnostics.LogNote($"user refresh dropped reason={reason}");
    }

    private void Poll()
    {
        if (_disposed)
        {
            Interlocked.Exchange(ref _pollQueued, 0);
            return;
        }

        try
        {
            IntPtr toolbar = TrayToolbar.FindToolbarHwnd();
            if (toolbar != IntPtr.Zero && !_uiaLocked)
            {
                IReadOnlyList<TrayMirrorItem> classic = PollToolbar(toolbar);
                if (classic.Count > 0)
                {
                    _lastToolbar = toolbar;
                    State = TrayMirrorStates.For(classic.Count, TrayBlipOutcome.Skipped);
                    Publish(classic);
                    return;
                }
            }

            Publish(PollUia());
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"WharfBar: tray mirror poll failed — {ex.Message}");
        }
        finally
        {
            // Release the coalescing gate last: a tick that arrived while this poll ran is dropped
            // and the regular cadence picks the next one up.
            Interlocked.Exchange(ref _pollQueued, 0);
        }
    }

    /// <summary>
    /// Pure: is the direct desktop-root UI Automation walk worth paying for this poll? Only while
    /// explorer actually shows the tray: while the taskbar is hidden/parked (the normal state while
    /// WharfBar runs) the XAML tray is virtualized and the walk can only return nothing, while it
    /// still costs a full desktop-tree traversal. Reads then belong to the gated state blip.
    /// </summary>
    internal static bool ShouldWalkTrayUia(bool trayVisible, bool trayFullyOnScreen) =>
        trayVisible && trayFullyOnScreen;

    private IReadOnlyList<TrayMirrorItem> PollToolbar(IntPtr toolbar)
    {
        IReadOnlyList<TrayButtonInfo> buttons = TrayToolbar.ReadButtons(toolbar);
        var items = new List<TrayMirrorItem>(buttons.Count);
        DateTime now = DateTime.UtcNow;
        for (int i = 0; i < buttons.Count; i++)
        {
            TrayButtonInfo b = buttons[i];
            if (TraySystemIconFilter.IsSystemIcon(b.Tooltip)
                || TraySystemIconFilter.IsWharfBarIcon(b.Tooltip))
            {
                continue;
            }

            items.Add(BuildToolbarItem(toolbar, b, i, now));
        }

        _iconCache.Retain(items.Select(static item => item.Key));
        return items;
    }

    private IReadOnlyList<TrayMirrorItem> PollUia()
    {
        // Desktop-root UIA read (TrayUiaReader). While the strip-release auto-hide state is on,
        // explorer parks the tray in a 2 px sliver and virtualizes its XAML buttons, so this
        // direct read is empty most of the time; the gated state blip (TryRefreshTray) unparks
        // the tray and reads (and captures) the real buttons. Poll already runs on the STA
        // worker, so a direct call — RunOnSta here would deadlock on the queue it is blocking.
        TrackShellInstance();

        // The walk roots at the DESKTOP and traverses its whole UI Automation tree: measured at
        // ~0.4 s of CPU per pass on this desktop (the idle hot spot). While the auto-hide tray is
        // hidden/parked — the normal state while WharfBar runs — explorer virtualizes the tray
        // buttons, so that walk can only return nothing. Reads then belong to the gated state blip,
        // which unparks the tray first; only a tray explorer is actually showing is worth walking.
        IntPtr tray = TrayUiaReader.FindTrayHwnd();
        bool trayVisible = tray != IntPtr.Zero && NativeMethods.IsWindowVisible(tray);
        bool trayFullyOnScreen = trayVisible && TrayAutoHideReveal.IsFullyOnScreenNow(tray);
        IReadOnlyList<UiaTrayButton>? buttons = null;
        bool directHasButtons = false;
        if (ShouldWalkTrayUia(trayVisible, trayFullyOnScreen))
        {
            buttons = TrayUiaReader.TryGetTrayButtons();
            directHasButtons = buttons is { Count: > 0 };
            LogDirectReadTransition(buttons?.Count ?? -1);
        }

        IReadOnlyList<TrayMirrorItem>? refreshed = TryRefreshTray(directHasButtons, out TrayBlipOutcome outcome);
        if (refreshed is { Count: > 0 })
        {
            _lastGoodUiaItems = refreshed;
            _uiaLocked = true;
            _iconCache.Retain(refreshed.Select(static item => item.Key));
            State = TrayMirrorStates.For(refreshed.Count, outcome);
            return refreshed;
        }

        // Null (walk failed), empty (virtualized parked tray) and a refresh that proved nothing
        // all mean "no fresh data" — hold the last good snapshot, never publish an empty one.
        buttons ??= [];

        // A direct read means the tray is actually shown: it needs no state blip. A pending
        // refresh request is still answered here — re-crop every button from one capture instead
        // of flipping the work area for pixels we can take for free.
        bool recaptureForRequest =
            directHasButtons && TakeRefreshRequest(DateTime.UtcNow) != TrayStateBlipReason.None;
        if (recaptureForRequest)
        {
            ClearRefreshRequest();
            TrayPeekDiagnostics.LogNote("refresh request satisfied by the visible tray (capture, no blip)");
        }

        // Cached pixels for known keys; a new key (or a pending refresh) gets one shared capture
        // only if the tray is actually shown (the direct read only has buttons while it is —
        // outside that PrintWindow would paint nothing), else a letter glyph that the next state
        // blip replaces.
        var items = new List<TrayMirrorItem>(buttons.Count);
        DateTime now = DateTime.UtcNow;
        TrayCaptureFrame? frame = null;
        bool frameTried = false;
        var stats = default(CaptureStats);
        Dictionary<string, Rect> knownRects = RectsByKey(_lastGoodUiaItems);
        IReadOnlyList<string> keys = TrayMirrorOrder.UniqueKeys(
            buttons.Select(static b => b.Name).ToList());
        for (int i = 0; i < buttons.Count; i++)
        {
            UiaTrayButton b = buttons[i];
            string key = keys[i];
            Rect rect = knownRects.GetValueOrDefault(key);
            ImageSource icon;
            if (recaptureForRequest || !_iconCache.TryGet(key, out icon))
            {
                if (!frameTried)
                {
                    frameTried = true;
                    _ = TrayCapture.TryCaptureFrame(tray, out frame);
                }

                icon = CaptureIcon(frame, b, key, now, captureAttempted: frame is not null, ref stats, out Rect captured);
                if (captured.Width > 0)
                {
                    rect = captured;
                }
            }

            // Key by tooltip/name (unique per button, index-suffixed when needed): most tray apps
            // keep a stable tooltip; state-bearing names (e.g. EarTrumpet percent) churn that one
            // icon — the accepted UIA-path cost.
            items.Add(new TrayMirrorItem(key, i, i, b.Name, icon, b.Element, rect));
        }

        if (items.Count == 0)
        {
            // A parked tray reads empty on EVERY poll; that is not evidence about the tray. Even a
            // verified read of an empty tray never clears a populated mirror: a stale icon beats a
            // blank bar (and the work-area jump that filling it would need). The snapshot is reset
            // only when the shell instance changes (TrackShellInstance), and a dead item is dropped
            // by the click repair when the user tries to use it.
            if (ShouldHoldSnapshotOnEmptyRead(_lastGoodUiaItems.Count))
            {
                State = TrayMirrorStates.For(_lastGoodUiaItems.Count, outcome);
                return _lastGoodUiaItems;
            }

            _lastGoodUiaItems = [];
            _iconCache.Clear();
            State = TrayMirrorStates.For(0, outcome);
            return items;
        }

        _lastGoodUiaItems = items;
        _iconCache.Retain(items.Select(static item => item.Key));
        _uiaLocked = true;
        State = TrayMirrorStates.For(items.Count, outcome);
        return items;
    }

    /// <summary>
    /// Pure: does an empty read keep the held snapshot on the bar, or clear the mirror?
    /// A parked auto-hide tray virtualizes its buttons, so an empty direct read is the NORMAL
    /// state while WharfBar runs; and a "verified empty" refresh has been measured to lie while a
    /// fullscreen window (WharfBar's own colour picker) covers the monitor. A stale icon is
    /// therefore preferred over a blank mirror (and over the work-area jump needed to re-read it),
    /// and a populated snapshot is only dropped when the shell instance changes.
    /// </summary>
    internal static bool ShouldHoldSnapshotOnEmptyRead(int heldItemCount) => heldItemCount > 0;

    /// <summary>
    /// Pure: what a blip that actually ran proves. Split out of the peek plumbing so the
    /// "only a fully shown tray counts as evidence" rule is testable without Win32 — the caller
    /// must never hand <see cref="TrayBlipOutcome.ConfirmedEmpty"/> to a blip that never looked.
    /// <paramref name="unparkVerified"/> must be the <b>effect</b> (the tray is fully on screen
    /// while the read runs), never the intent: the state drop is asynchronous, so "we asked
    /// explorer to unpark it" is not enough and a read of the parked, virtualized tray returns 0
    /// buttons without meaning the tray is empty.
    /// </summary>
    internal static TrayBlipOutcome ClassifyBlipRead(bool unparkVerified, bool readWalkFailed, int readCount) =>
        !unparkVerified || readWalkFailed ? TrayBlipOutcome.Inconclusive
            : readCount > 0 ? TrayBlipOutcome.Refreshed
            : TrayBlipOutcome.ConfirmedEmpty;

    /// <summary>
    /// Unparks the tray for one gated state blip, then reads and captures the icons. There is no
    /// cursor-hopping hover reveal any more: <paramref name="directHasButtons"/> short-circuits when
    /// a direct read already exposed the buttons, and otherwise only <see cref="TrayStateBlipGate"/>
    /// may spend the work-area flip. Returns a ready snapshot, or null with
    /// <paramref name="outcome"/> saying why — only <see cref="TrayBlipOutcome.ConfirmedEmpty"/> is
    /// evidence that the tray is empty (and even that keeps a populated mirror, see
    /// <see cref="ShouldHoldSnapshotOnEmptyRead"/>). Runs on the STA worker (Poll already does).
    /// </summary>
    private IReadOnlyList<TrayMirrorItem>? TryRefreshTray(bool directHasButtons, out TrayBlipOutcome outcome)
    {
        outcome = TrayBlipOutcome.Skipped;
        if (Volatile.Read(ref _clickBusy) != 0)
        {
            // The pointer may have entered an icon right before its click started (the hover
            // request races the click). A user refresh must not jump the desktop after the menu
            // opened; the click path already refreshes via its own bounded repair blip.
            DropPendingUserRefresh("click-in-flight");
            return null;
        }

        // Non-blocking on purpose: this runs on the STA worker and a click's UIA read is queued
        // onto that same dispatcher — blocking here while a click holds the gate would deadlock.
        // A skipped refresh costs one cadence tick.
        if (!_peekGate.Wait(0))
        {
            DropPendingUserRefresh("peek-gate-busy");
            return null;
        }

        try
        {
            DateTime now = DateTime.UtcNow;
            bool hasSnapshot = _lastGoodUiaItems.Count > 0;
            TimeSpan idle = TrayAutoHideReveal.UserIdleTime();

            if (directHasButtons)
            {
                // Fresh buttons already came from the direct read; a blip would only move windows
                // for pixels we already have. Cached bitmaps stay until the next gated read.
                return null;
            }

            // A fullscreen foreground window on the PRIMARY monitor (WharfBar's own colour picker
            // included) makes the shell virtualize the tray: a read taken there returns 0 buttons
            // no matter how the bar is shown (2026-11-09 diag: a false "tray is empty" under the
            // fullscreen picker), and a work-area flap under a fullscreen app is visible. Never
            // blip there. A fullscreen app on a secondary monitor must not block the primary read:
            // the blip only reflows the primary work area (2026-11-10 field report: the old check
            // measured the foreground window's own monitor and blocked silently on monitor 2).
            if (TryGetFullscreenForegroundOnPrimary(out string fullscreenWindow))
            {
                if (!_fullscreenBlockedLogged)
                {
                    _fullscreenBlockedLogged = true;
                    TrayPeekDiagnostics.LogNote(
                        $"state-blip skipped: fullscreen foreground on primary ({fullscreenWindow})");
                }

                return null;
            }

            _fullscreenBlockedLogged = false;

            // A coalesced event-driven request (network/VPN change, session unlock, power resume,
            // pointer-enter) is a pending candidate for this poll. It only refreshes a populated
            // mirror and only inside its cooldown; the bootstrap/retry budget is unaffected.
            TrayStateBlipReason requested = TakeRefreshRequest(now);

            // ABM_SETSTATE(0) ↔ ABS_AUTOHIDE reserves and releases the taskbar strip, so every
            // maximized/snapped/bottom-touching window jumps twice. Gated hard (bootstrap of an
            // empty mirror, its bounded retries, or rare upkeep while the user is away). A blocked
            // blip does not stamp the clock — except a bootstrap blocked for too long: the only
            // read must not be deferred forever (that leaves the bar with no tray icons at all,
            // 2026-11-10 field report).
            TrayStateBlipReason reason = TrayStateBlipGate.Decide(
                hasSnapshot: hasSnapshot,
                bootstrapAttempts: _bootstrapBlips,
                trayConfirmedEmpty: _stateBlipConfirmedEmpty,
                sinceLastStateChange: now - _lastStateChange,
                userIdle: idle,
                requestedRefresh: requested);
            if (reason == TrayStateBlipReason.None)
            {
                _bootstrapBlockedAt = default;
                if (requested == TrayStateBlipReason.UserRefresh && !_refreshDeferredLogged)
                {
                    // The request keeps waiting inside its intent window instead of being thrown
                    // away: a hover that lands while the previous blip is still cooling down (the
                    // normal case right after a VPN toggle — a poll may have spent that blip seconds
                    // ago) is then honored as soon as the cooldown allows, with the pointer still on
                    // the icon. `TrayStateBlipGate.UserRefreshMaxAge` outlives the cooldown and drops
                    // a request that never got its turn, so a hover can never jump the desktop long
                    // after the user moved on.
                    _refreshDeferredLogged = true;
                    TrayPeekDiagnostics.LogNote(
                        $"user refresh deferred reason=cooldown since={(now - _lastStateChange).TotalSeconds:F0}s " +
                        $"maxAge={TrayStateBlipGate.RefreshRequestMaxAge(userInitiated: true).TotalSeconds:F0}s");
                }

                return null;
            }

            // Event-driven refreshes skip the maximized/affected-window deferral on purpose: it is
            // the common desktop state, and deferring behind it would reintroduce the stale-icon
            // bug these requests exist to fix. Their cooldown is the bound instead; the fullscreen
            // exclusion above still applies to every blip.
            bool eventRefresh = TrayStateBlipGate.IsEventRefresh(reason);
            string blocker = string.Empty;
            if (!eventRefresh)
            {
                bool allAffected = TrayStateBlipGate.ChecksAllAffectedWindows(reason, _bootstrapBlips);
                blocker = allAffected
                    ? (TrayAutoHideReveal.HasWindowAffectedByWorkAreaChange(ReservedStripPx)
                        ? "affected window on primary"
                        : string.Empty)
                    : FindMaximizedWindowOnPrimary() ?? string.Empty;
            }

            if (blocker.Length > 0)
            {
                if (_bootstrapBlockedAt == default)
                {
                    _bootstrapBlockedAt = now;
                }

                if (!TrayStateBlipGate.ShouldForceBlockedBootstrap(
                        hasSnapshot, reason, now - _bootstrapBlockedAt))
                {
                    // Visible to QA in the diag log: an empty mirror can stay empty for as long as
                    // this window is up, so the reason must not be silent.
                    TrayPeekDiagnostics.LogNote(
                        $"state-blip blocked reason={reason} attempt={_bootstrapBlips} ({blocker})");
                    return null;
                }

                TrayPeekDiagnostics.LogNote(
                    $"state-blip forced after {(now - _bootstrapBlockedAt).TotalSeconds:F0}s blocked " +
                    $"reason={reason} attempt={_bootstrapBlips} ({blocker})");
            }

            // The read that follows answers whatever request was pending, even if it comes back
            // unverified: the work-area flip has been spent, so repeating the request would flap
            // again without new information.
            ClearRefreshRequest();
            _bootstrapBlockedAt = default;
            _lastStateChange = now;
            _bootstrapBlips++;
            TrayPeekDiagnostics.LogStateChange($"refresh-{reason}");
            IReadOnlyList<TrayMirrorItem>? result = TryPeekIcons(out outcome);
            if (outcome == TrayBlipOutcome.ConfirmedEmpty)
            {
                _stateBlipConfirmedEmpty = true;
            }
            else if (outcome == TrayBlipOutcome.Refreshed)
            {
                _stateBlipConfirmedEmpty = false;
            }

            return result;
        }
        finally
        {
            _peekGate.Release();
        }
    }

    /// <summary>
    /// True when the foreground window is a real fullscreen app covering the <b>primary</b>
    /// monitor (<see cref="TrayFullscreenBlockPolicy"/> holds the decision). The shell's desktop is
    /// never one: it covers its monitor and is the foreground window whenever no app has focus, so
    /// counting it as fullscreen silently dropped every event-driven refresh (2026-11-27 field
    /// report: a disabled Tailscale connection kept its "Connected" icon because the log repeated
    /// <c>state-blip skipped: fullscreen foreground on primary (class='Progman' …)</c>). The monitor
    /// is the primary one on purpose: the state blip reflows the primary work area only, so a
    /// fullscreen app on a secondary monitor must not block the read (2026-11-10 field report: the
    /// old code measured the foreground window's own monitor, so a fullscreen app on monitor 2
    /// blocked the primary tray permanently and silently). <paramref name="window"/> is a short
    /// class/title description for the diag log.
    /// </summary>
    private static bool TryGetFullscreenForegroundOnPrimary(out string window)
    {
        window = string.Empty;
        IntPtr foreground = NativeMethods.GetForegroundWindow();
        if (foreground == IntPtr.Zero
            || foreground == NativeMethods.GetDesktopWindow()
            || foreground == NativeMethods.GetShellWindow()
            || !NativeMethods.GetWindowRect(foreground, out RECT bounds))
        {
            return false;
        }

        // The desktop window always resolves to the primary monitor; the flag check guards the
        // API's fallback (a monitor-less caller gets the nearest monitor instead).
        IntPtr monitor = NativeMethods.MonitorFromWindow(
            NativeMethods.GetDesktopWindow(),
            NativeMethods.MONITOR_DEFAULTTOPRIMARY);
        var info = new MONITORINFO
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>(),
        };
        if (monitor == IntPtr.Zero
            || !NativeMethods.GetMonitorInfo(monitor, ref info)
            || (info.dwFlags & NativeMethods.MONITORINFOF_PRIMARY) == 0)
        {
            return false;
        }

        if (!TrayFullscreenBlockPolicy.BlocksStateBlip(
                TrayFullscreenBlockPolicy.IsShellDesktop(ClassNameOf(foreground)),
                iconic: NativeMethods.IsIconic(foreground),
                zoomed: NativeMethods.IsZoomed(foreground),
                TrayFullscreenBlockPolicy.CoversMonitor(bounds, info.rcMonitor)))
        {
            return false;
        }

        window = DescribeWindow(foreground);
        return true;
    }

    /// <summary><c>class='…' title='…'</c> for the diag log (bounded, best effort).</summary>
    private static string DescribeWindow(IntPtr hwnd)
    {
        var title = new System.Text.StringBuilder(256);
        _ = NativeMethods.GetWindowText(hwnd, title, title.Capacity);
        // One diag line per attempt: a title with a line break must not split it.
        string text = title.ToString().Replace('\r', ' ').Replace('\n', ' ');
        if (text.Length > 80)
        {
            text = text[..80];
        }

        return $"class='{ClassNameOf(hwnd)}' title='{text}'";
    }

    /// <summary>Window class name of <paramref name="hwnd"/>, or <c>''</c> when the call fails.</summary>
    private static string ClassNameOf(IntPtr hwnd)
    {
        var cls = new System.Text.StringBuilder(256);
        return NativeMethods.GetClassName(hwnd, cls, cls.Capacity) > 0 ? cls.ToString() : string.Empty;
    }

    /// <summary>
    /// A new <c>Shell_TrayWnd</c> means explorer restarted: its tray is a fresh unknown, so every
    /// cached element, icon, snapshot and gate is dropped and the bootstrap is re-armed. Dead UIA
    /// elements (and their stale icons) must not survive into the new shell — mirrored clicks
    /// would forward to them and silently miss.
    /// </summary>
    private void TrackShellInstance()
    {
        IntPtr tray = TrayUiaReader.FindTrayHwnd();
        if (tray == IntPtr.Zero || tray == _shellTray)
        {
            return;
        }

        bool restarted = _shellTray != IntPtr.Zero;
        if (restarted)
        {
            TrayPeekDiagnostics.LogNote($"shell restarted tray={tray}");
        }

        _shellTray = tray;
        _bootstrapBlips = 0;
        _stateBlipConfirmedEmpty = false;
        _lastStateChange = default;
        _bootstrapBlockedAt = default;
        _fullscreenBlockedLogged = false;
        _uiaLocked = false;
        _lastToolbar = IntPtr.Zero;
        _lastGoodUiaItems = [];
        _iconCache.Clear();
        State = TrayMirrorState.Unread;
        if (restarted)
        {
            // Clear the bar now instead of waiting for the next poll to diff an empty snapshot
            // against the previous one (equal counts would otherwise skip the Changed event).
            Publish([], force: true);
        }
    }

    /// <summary>
    /// Shows the tray just long enough to read buttons and capture icons. The parked auto-hide
    /// tray virtualizes its XAML content — a stealth show in place reads zero buttons — so the
    /// state blip drops <c>ABS_AUTOHIDE</c> first (the work-area flip is the price of a real read),
    /// verifies that explorer actually unparked the bar, then reads the buttons and captures the
    /// icons <b>while the peek is still open</b>: PrintWindow needs a shown, rendered window; once
    /// the peek ends every capture comes back a solid black DIB. No cursor input is involved.
    /// Must run on the STA worker.
    /// </summary>
    private IReadOnlyList<TrayMirrorItem>? TryPeekIcons(out TrayBlipOutcome outcome)
    {
        TrayPeekDiagnostics.LogNote("refresh state-blip");
        outcome = TrayBlipOutcome.Skipped;
        bool shown = false;
        bool readWalkFailed = true;
        int readCount = 0;
        bool trayFullyOnScreen = false;
        bool locked = false;
        bool refreshWindow = false;
        try
        {
            // Hold the desktop's paint across the autohide drop/restore so icon positions do not
            // flash the intermediate work area. Unlock is in the finally.
            locked = NativeMethods.LockWindowUpdate(NativeMethods.GetDesktopWindow());
            TaskbarNative.SetState(0);
            _taskbar.BeginIconRefresh();
            refreshWindow = true;
            shown = _taskbar.BeginTrayPeek(stealth: true);
            if (shown)
            {
                IntPtr tray = TrayUiaReader.FindTrayHwnd();
                if (tray != IntPtr.Zero)
                {
                    // ABM_SETSTATE(0) is asynchronous: the bar can still sit in its 2 px sliver when
                    // the peek opens (2026-11-09 diag: y=1032 at one start, still y=1078 at the
                    // next). Wait for the EFFECT, then fall back to one verified SetWindowPos. A
                    // read taken on the parked, virtualized tray returns 0 buttons that say nothing
                    // about the tray being empty — so an unverified unpark must never be read.
                    trayFullyOnScreen = TrayAutoHideReveal.WaitFullyOnScreen(tray, UnparkWaitTimeoutMs)
                        || TaskbarNative.TryEnsureTrayOnScreen(tray, UnparkMoveTimeoutMs);
                    if (!trayFullyOnScreen)
                    {
                        TrayPeekDiagnostics.LogNote(
                            $"state-blip unpark NOT verified — read skipped attempt={_bootstrapBlips}");
                        outcome = TrayBlipOutcome.Inconclusive;
                        return null;
                    }
                }

                Thread.Sleep(PeekSettleMs);

                if (tray != IntPtr.Zero)
                {
                    // Evidence requires the tray fully on screen WHILE the read runs. "Not parked"
                    // alone also means "rect read failed" or "explorer is mid slide-out" — a read
                    // that never looked must not claim the tray is empty. The blip can also lose its
                    // unpark again during the settle (explorer clamps the bar back).
                    trayFullyOnScreen = TrayAutoHideReveal.IsFullyOnScreenNow(tray);
                    if (!trayFullyOnScreen)
                    {
                        TrayPeekDiagnostics.LogNote(
                            $"state-blip re-parked before the read — read skipped attempt={_bootstrapBlips}");
                        outcome = TrayBlipOutcome.Inconclusive;
                        return null;
                    }
                }

                IReadOnlyList<UiaTrayButton>? read = TrayUiaReader.TryGetTrayButtons();
                if (read is { Count: 0 })
                {
                    // Explorer rebuilds the XAML tray around every show; one short second read
                    // separates "still rebuilding" from "the tray really is empty".
                    Thread.Sleep(EmptyConfirmDelayMs);
                    read = TrayUiaReader.TryGetTrayButtons();
                }

                readWalkFailed = read is null;
                readCount = read?.Count ?? 0;
                if (read is { Count: > 0 })
                {
                    outcome = TrayBlipOutcome.Refreshed;
                    TrayPeekDiagnostics.LogNote(
                        $"refresh outcome={outcome} blip=True onScreen={trayFullyOnScreen} " +
                        $"count={read.Count} attempt={_bootstrapBlips}");
                    return BuildCapturedItems(tray, read, skipCaptureIndex: -1, "refresh");
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WharfBar: tray icon refresh failed — {ex.Message}");
        }
        finally
        {
            _taskbar.EndTrayPeek();
            if (refreshWindow)
            {
                _taskbar.EndIconRefresh();
            }

            if (locked)
            {
                _ = NativeMethods.LockWindowUpdate(IntPtr.Zero);
            }
        }

        // Peek that never opened, an unverified unpark, or a UIA walk that threw: nothing was
        // read, so nothing is proved. Only a tray that was fully on screen and read back zero
        // buttons is evidence of an empty tray.
        outcome = ClassifyBlipRead(trayFullyOnScreen, readWalkFailed, readCount);

        // The outcome decides whether the mirror is kept or cleared; the diag line is how a
        // false ConfirmedEmpty is diagnosed after the fact.
        TrayPeekDiagnostics.LogNote(
            $"refresh outcome={outcome} blip=True shown={shown} onScreen={trayFullyOnScreen} " +
            $"walkFailed={readWalkFailed} count={readCount} attempt={_bootstrapBlips}");
        return null;
    }

    /// <summary>
    /// Builds a snapshot from a live read while the tray is shown: one <c>PrintWindow</c>, then
    /// a crop per button. <paramref name="skipCaptureIndex"/> keeps the cached icon for a button
    /// under the cursor (its hover plate would be captured as a "change"). Runs on the STA.
    /// </summary>
    private IReadOnlyList<TrayMirrorItem> BuildCapturedItems(
        IntPtr tray,
        IReadOnlyList<UiaTrayButton> read,
        int skipCaptureIndex,
        string source)
    {
        _ = TrayCapture.TryCaptureFrame(tray, out TrayCaptureFrame? frame);
        DateTime now = DateTime.UtcNow;
        var stats = default(CaptureStats);
        Dictionary<string, Rect> knownRects = RectsByKey(_lastGoodUiaItems);
        IReadOnlyList<string> keys = TrayMirrorOrder.UniqueKeys(
            read.Select(static b => b.Name).ToList());
        var items = new List<TrayMirrorItem>(read.Count);
        for (int i = 0; i < read.Count; i++)
        {
            UiaTrayButton b = read[i];
            string key = keys[i];
            ImageSource icon;
            Rect rect;
            if (i == skipCaptureIndex)
            {
                rect = TrayUiaReader.GetIconRect(b.Element);
                icon = _iconCache.TryGet(key, out ImageSource cached)
                    ? cached
                    : _iconCache.Fallback(key, () => TrayLetterGlyph.Build(b.Name), now, captureAttempted: false);
            }
            else
            {
                icon = CaptureIcon(frame, b, key, now, captureAttempted: true, ref stats, out rect);
            }

            if (rect.IsEmpty || rect.Width <= 0)
            {
                rect = knownRects.GetValueOrDefault(key);
            }

            // Key by tooltip/name (unique per button, index-suffixed when needed): most tray apps
            // keep a stable tooltip; state-bearing names (e.g. EarTrumpet percent) churn that one
            // icon — the accepted UIA-path cost.
            items.Add(new TrayMirrorItem(key, i, i, b.Name, icon, b.Element, rect));
        }

        if (stats.Captured > 0)
        {
            _lastPixelCapture = now;
        }

        TrayPeekDiagnostics.LogNote(
            $"{source} read={read.Count} frame={frame is not null} captured={stats.Captured} changed={stats.Changed}");
        return items;
    }

    private static Dictionary<string, Rect> RectsByKey(IReadOnlyList<TrayMirrorItem> items)
    {
        var rects = new Dictionary<string, Rect>(StringComparer.Ordinal);
        foreach (TrayMirrorItem item in items)
        {
            if (item.ScreenRect.Width > 0)
            {
                rects.TryAdd(item.Key, item.ScreenRect);
            }
        }

        return rects;
    }

    /// <summary>
    /// Description of a visible maximized window on the primary monitor, or null when there is
    /// none. Only windows the user can actually see count: cloaked windows (other virtual
    /// desktops, suspended UWP), tool/no-activate overlays and WharfBar's own windows make the
    /// desktop jump nothing, and they used to defer the bootstrap read forever (2026-11-10 field
    /// report: bar empty, no visible maximized window, log repeating <c>state-blip blocked
    /// reason=Bootstrap</c>).
    /// </summary>
    private static string? FindMaximizedWindowOnPrimary()
    {
        string? culprit = null;
        uint ownPid = (uint)Environment.ProcessId;
        NativeMethods.EnumWindows((hwnd, lParam) =>
        {
            if (culprit is not null
                || !NativeMethods.IsWindowVisible(hwnd)
                || NativeMethods.IsIconic(hwnd)
                || !NativeMethods.IsZoomed(hwnd))
            {
                return true;
            }

            int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
            if ((exStyle & (NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE)) != 0)
            {
                return true;
            }

            _ = NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == ownPid)
            {
                return true;
            }

            if (NativeMethods.DwmGetWindowAttribute(
                    hwnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0
                && cloaked != 0)
            {
                return true;
            }

            IntPtr monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
            var info = new MONITORINFO
            {
                cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>(),
            };
            if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info)
                || (info.dwFlags & NativeMethods.MONITORINFOF_PRIMARY) == 0)
            {
                return true;
            }

            culprit = DescribeWindow(hwnd);
            return false;
        }, IntPtr.Zero);
        return culprit;
    }

    private struct CaptureStats
    {
        internal int Captured;
        internal int Changed;
    }

    /// <summary>
    /// Crops the button out of <paramref name="frame"/> and runs it through the signature cache:
    /// unchanged pixels return the cached instance (no UI work), a failed crop keeps the last real
    /// icon (bounded by <see cref="TrayIconCache{TIcon}.StaleIconLimit"/>) or a letter glyph.
    /// </summary>
    private ImageSource CaptureIcon(
        TrayCaptureFrame? frame,
        UiaTrayButton button,
        string cacheKey,
        DateTime now,
        bool captureAttempted,
        ref CaptureStats stats,
        out Rect rect)
    {
        rect = Rect.Empty;
        if (frame is not null)
        {
            rect = TrayUiaReader.GetIconRect(button.Element);
            if (!rect.IsEmpty && rect.Width > 0 && rect.Height > 0
                && TrayCapture.TryCropIcon(frame, ToNativeRect(rect), out TrayIconCrop? crop)
                && crop is not null)
            {
                stats.Captured++;
                ulong signature = TrayIconSignature.Compute(crop.Pixels, crop.Icon.PixelWidth, crop.Icon.PixelHeight);
                ImageSource icon = _iconCache.Accept(cacheKey, crop.Icon, signature, now, out bool changed);
                if (changed)
                {
                    stats.Changed++;
                }

                return icon;
            }
        }

        string name = button.Name;
        return _iconCache.Fallback(cacheKey, () => TrayLetterGlyph.Build(name), now, captureAttempted);
    }

    private TrayMirrorItem BuildToolbarItem(IntPtr toolbar, TrayButtonInfo button, int index, DateTime now)
    {
        string key = $"{button.CommandId}\0{button.Tooltip}";
        ImageSource? icon = null;
        if (TrayToolbar.TryGetIcon(toolbar, button.ImageIndex, out IntPtr hIcon))
        {
            try
            {
                BitmapSource bmp = Imaging.CreateBitmapSourceFromHIcon(
                    hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                bmp.Freeze();
                // Same pixels → the cached instance, so a steady 4 s poll publishes nothing.
                icon = _iconCache.Accept(key, bmp, TrayIconSignature.Of(bmp), now, out _);
            }
            finally
            {
                NativeMethods.DestroyIcon(hIcon);
            }
        }

        icon ??= _iconCache.Fallback(key, () => Fallback, now, captureAttempted: true);
        return new TrayMirrorItem(key, button.CommandId, index, button.Tooltip, icon);
    }

    /// <summary>Diag only on a change of the direct read's shape (null / empty / count), not every poll.</summary>
    private void LogDirectReadTransition(int count)
    {
        int shape = count <= 0 ? count : 1;
        if (shape == _lastDirectReadCount)
        {
            return;
        }

        _lastDirectReadCount = shape;
        TrayPeekDiagnostics.LogNote(count < 0 ? "direct read failed" : $"direct read buttons={count}");
    }

    private void ClickUia(TrayMirrorItem item, TrayClick kind, Rect anchorRect)
    {
        TrayPeekDiagnostics.LogNote($"click begin kind={kind} key='{item.Key}'");

        // A menu owner may call SetCursorPos to its real tray icon at the screen's bottom edge
        // while it opens its menu (measured 0–20 ms after the keyboard Menu key). The guard
        // prevents that visible warp with a short cursor clip; an escape is put back, and a
        // refused SetCursorPos is logged instead of being reported as a restore.
        _ = NativeMethods.GetCursorPos(out POINT pointerHome);
        TrayPointerGuard? pointer = null;
        if (kind == TrayClick.Right && TryGetPrimaryMonitor(out RECT monitor))
        {
            pointer = TrayPointerGuard.Start(pointerHome, ToNativeRect(item.ScreenRect), monitor);
        }

        try
        {
            // Fast path: the button element cached by the last mirror read. It keeps working while
            // the tray is hidden (measured on 25H2), so the common click needs no peek, no app-bar
            // state change and no pointer input at all.
            AutomationElement? cached = item.Tag as AutomationElement;
            bool stale = false;
            if (cached is not null
                && TryReplayOnButton(item, cached, kind, anchorRect, out stale, pointer)
                && !stale)
            {
                TrayPeekDiagnostics.LogNote("click done (cached element)");
                return;
            }

            // The cached element died (explorer rebuilt its XAML tree, the shell restarted): one
            // bounded, cursor-free repair round — unpark the tray, read the live buttons, replay
            // the gesture on the fresh element.
            TrayPeekDiagnostics.LogNote(stale ? "click element stale — repair" : "click action refused — repair");
            if (RepairAndReplay(item, kind, anchorRect, pointer))
            {
                TrayPeekDiagnostics.LogNote("click done (repair)");
            }
            else
            {
                TrayPeekDiagnostics.LogNote("click dropped");
            }
        }
        finally
        {
            pointer?.Dispose();
        }
    }

    private static bool TryGetPrimaryMonitor(out RECT monitor)
    {
        monitor = default;
        IntPtr tray = TrayUiaReader.FindTrayHwnd();
        IntPtr anchor = tray != IntPtr.Zero ? tray : NativeMethods.GetDesktopWindow();
        IntPtr handle = NativeMethods.MonitorFromWindow(anchor, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
        var info = new MONITORINFO
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>(),
        };
        if (handle == IntPtr.Zero || !NativeMethods.GetMonitorInfo(handle, ref info))
        {
            return false;
        }

        monitor = info.rcMonitor;
        return true;
    }

    /// <summary>
    /// Replays one mirrored gesture on a UIA button without any pointer input: left / double via
    /// <c>InvokePattern</c>, right via verified keyboard focus + the Menu key (Shift+F10 as the
    /// fallback for owners that ignore the Menu key). The re-anchor watcher starts <b>before</b>
    /// the gesture, so a popup created synchronously inside it is still a "new" window. Returns
    /// true when the UIA action was accepted; <paramref name="stale"/> says the element is gone.
    /// </summary>
    private static bool TryReplayOnButton(
        TrayMirrorItem item,
        AutomationElement element,
        TrayClick kind,
        Rect anchorRect,
        out bool stale,
        TrayPointerGuard? pointer = null)
    {
        stale = false;
        Rect buttonRect = item.ScreenRect.Width > 0
            ? item.ScreenRect
            : TrayUiaReader.GetScreenRect(element);
        RECT anchor = ToNativeRect(anchorRect);
        TrayReanchorWatch? reanchor = buttonRect.Width > 0 && anchor.Width > 0
            ? BeginReanchor(ToNativeRect(buttonRect), anchor)
            : null;

        bool accepted = false;
        try
        {
            switch (TrayUiaGestures.For(kind))
            {
                case TrayUiaGesture.FocusMenuKey:
                    // The clip is armed inside the focus+menu-key sequence: the tray button's focus
                    // change releases any earlier clip, and the owner warps the pointer right after
                    // the key.
                    if (!TrayUiaReader.TryOpenContextMenu(element, out stale, pointer is null ? null : pointer.ArmClip))
                    {
                        return false;
                    }

                    // Owners that only answer Shift+F10 (measured: NVIDIA's tray button) show no popup
                    // for the Menu key. Give the (already armed) watcher a moment, then try the other
                    // keyboard gesture; the same watch covers the popup it opens.
                    if (!WaitForReanchor(reanchor, ClickReanchorWaitMs))
                    {
                        pointer?.ArmClip();
                        SendInputKeys.TrySendShiftF10();
                        WaitForReanchor(reanchor, ClickReanchorWaitMs);
                    }

                    accepted = true;
                    return true;

                case TrayUiaGesture.InvokeTwice:
                    if (!TrayUiaReader.TryInvoke(element, out stale))
                    {
                        return false;
                    }

                    Thread.Sleep(DoubleClickGapMs);
                    TrayUiaReader.TryInvoke(element, out _);
                    WaitForReanchor(reanchor, ClickReanchorWaitMs);
                    accepted = true;
                    return true;

                default:
                    if (!TrayUiaReader.TryInvoke(element, out stale))
                    {
                        return false;
                    }

                    WaitForReanchor(reanchor, ClickReanchorWaitMs);
                    accepted = true;
                    return true;
            }
        }
        finally
        {
            // A refused gesture has no popup to anchor: stop the watch instead of leaving it to
            // grab an unrelated window. On success it keeps running for its own bounded follow-up
            // window (late popups / an owner that re-positions its flyout).
            if (!accepted)
            {
                reanchor?.Cancel();
            }
        }
    }

    /// <summary>
    /// Waits a bounded time for the armed watch to move its first popup. False when it has already
    /// finished without a candidate (so the caller may retry the gesture); true when it moved one
    /// or is still watching (it keeps running for its own bounded follow-up window).
    /// </summary>
    private static bool WaitForReanchor(TrayReanchorWatch? reanchor, int timeoutMs)
    {
        if (reanchor is null)
        {
            return true;
        }

        try
        {
            return reanchor.WaitForDiscovery(timeoutMs);
        }
        catch (Exception ex) when (ex is AggregateException or ObjectDisposedException)
        {
            TrayPeekDiagnostics.LogNote($"click reanchor wait: {ex.GetType().Name}");
            return true;
        }
    }

    /// <summary>
    /// Cursor-free repair round for a click whose cached element is gone: unpark the tray (a
    /// verified state blip — the only way to expose the XAML buttons), read the live tray, rebuild
    /// the mirror snapshot (which also refreshes its icons and elements), then replay the gesture
    /// on the fresh element. Returns false when the tray could not be read or the item is gone.
    /// </summary>
    private bool RepairAndReplay(TrayMirrorItem item, TrayClick kind, Rect anchorRect, TrayPointerGuard? pointer)
    {
        if (!_peekGate.Wait(ClickJoinGraceMs))
        {
            TrayPeekDiagnostics.LogNote("click repair skipped: tray peek gate busy");
            return false;
        }

        bool peeked = false;
        bool stateDropped = false;
        try
        {
            peeked = _taskbar.BeginTrayPeek(stealth: true);
            if (!peeked)
            {
                TrayPeekDiagnostics.LogNote("click repair peek FAILED");
                return false;
            }

            IntPtr tray = TrayUiaReader.FindTrayHwnd();
            if (tray == IntPtr.Zero)
            {
                return false;
            }

            // The parked auto-hide tray virtualizes its buttons: drop the state so explorer
            // unparks it, then verify the effect before reading it.
            if (TrayAutoHideReveal.IsParkedNow(tray))
            {
                stateDropped = true;
                _lastStateChange = DateTime.UtcNow;
                TrayPeekDiagnostics.LogStateChange("click-repair");
                _taskbar.BeginIconRefresh();
            }

            if (!TrayAutoHideReveal.WaitFullyOnScreen(tray, ClickRepairTimeoutMs))
            {
                _ = TaskbarNative.TryEnsureTrayOnScreen(tray, ClickRepairTimeoutMs);
            }

            if (!TrayAutoHideReveal.IsFullyOnScreenNow(tray))
            {
                TrayPeekDiagnostics.LogNote("click repair: tray did not come on screen");
                return false;
            }

            IReadOnlyList<UiaTrayButton>? live = null;
            for (int attempt = 0; attempt < RepairReadAttempts && live is not { Count: > 0 }; attempt++)
            {
                if (attempt > 0)
                {
                    Thread.Sleep(PeekSettleMs);
                }

                live = RunOnSta(() => TrayUiaReader.TryGetTrayButtons());
            }

            if (live is not { Count: > 0 })
            {
                TrayPeekDiagnostics.LogNote($"click repair: live read empty (walkFailed={live is null})");
                return false;
            }

            int index = ResolveLiveIndex(item, live);
            if (index < 0)
            {
                // The app is gone while the mirror still held its icon: drop the stale item.
                TrayPeekDiagnostics.LogNote("click skipped: item no longer in the tray");
                DropItem(item.Key);
                return false;
            }

            CaptureDuringClick(live, index);
            AutomationElement target = live[index].Element;
            return TryReplayOnButton(item, target, kind, anchorRect, out _, pointer);
        }
        catch (Exception ex)
        {
            TrayPeekDiagnostics.LogNote($"click repair error: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
        finally
        {
            if (stateDropped)
            {
                _taskbar.EndIconRefresh();
            }

            _taskbar.EndTrayPeek();
            _peekGate.Release();
        }
    }

    /// <summary>
    /// The click repair already has the tray shown, so refresh the icons then, throttled by
    /// <see cref="ClickCaptureMinAge"/>. Replaces the mirror snapshot with fresh elements, which
    /// is what makes the next click stay on the no-peek fast path.
    /// </summary>
    private void CaptureDuringClick(IReadOnlyList<UiaTrayButton> live, int targetIndex)
    {
        if (DateTime.UtcNow - _lastPixelCapture < ClickCaptureMinAge)
        {
            return;
        }

        try
        {
            RunOnSta(() =>
            {
                IntPtr tray = TrayUiaReader.FindTrayHwnd();
                IReadOnlyList<TrayMirrorItem> items = BuildCapturedItems(tray, live, targetIndex, "click-capture");
                _lastGoodUiaItems = items;
                _uiaLocked = true;
                _iconCache.Retain(items.Select(static i => i.Key));
                Publish(items);
                return true;
            });
        }
        catch (Exception ex)
        {
            TrayPeekDiagnostics.LogNote($"click-capture error: {ex.Message}");
        }
    }

    private static RECT ToNativeRect(Rect rect) => new()
    {
        Left = (int)Math.Round(rect.Left),
        Top = (int)Math.Round(rect.Top),
        Right = (int)Math.Round(rect.Right),
        Bottom = (int)Math.Round(rect.Bottom),
    };

    /// <summary>
    /// Arms the popup watch with a snapshot taken now. The caller must invoke this before the
    /// synthetic click: the watch claims its discovery slot synchronously and the call only returns
    /// once its loop is running, so a popup created inside the gesture is already a "new" window.
    /// Matching stays geometric (button zone + <c>#32768</c>); 25H2 XAML tray buttons all report
    /// explorer's pid, so pid cannot pick the menu.
    /// </summary>
    private static TrayReanchorWatch? BeginReanchor(RECT buttonRect, RECT anchor)
    {
        if (buttonRect.Width <= 0 || anchor.Width <= 0)
        {
            return null;
        }

        HashSet<IntPtr> snapshot = TrayMenuReanchor.CaptureVisibleWindows();
        return TrayMenuReanchor.Arm(buttonRect, anchor, snapshot);
    }

    /// <summary>
    /// Fresh UIA button index matching the mirrored item's key; -1 when gone. Matching rules live
    /// in <see cref="TrayButtonMatcher"/> (exact → containment for named keys; unnamed items
    /// resolve by their poll-time index — never containment, which would hit the wrong app).
    /// </summary>
    private static int ResolveLiveIndex(TrayMirrorItem item, IReadOnlyList<UiaTrayButton> buttons)
    {
        string?[] names = new string[buttons.Count];
        for (int i = 0; i < buttons.Count; i++)
        {
            names[i] = buttons[i].Name;
        }

        return TrayButtonMatcher.ResolveIndex(names, item.Key, item.Index);
    }

    /// <summary>Drops a mirrored item whose tray button no longer exists (the app exited).</summary>
    private void DropItem(string key)
    {
        if (!_lastGoodUiaItems.Any(i => string.Equals(i.Key, key, StringComparison.Ordinal)))
        {
            return;
        }

        IReadOnlyList<TrayMirrorItem> next = _lastGoodUiaItems
            .Where(i => !string.Equals(i.Key, key, StringComparison.Ordinal))
            .ToList();
        _lastGoodUiaItems = next;
        _iconCache.Retain(next.Select(static i => i.Key));
        Publish(next, force: true);
    }

    private ImageSource Fallback => _fallback ??= BuildFallback();

    private static ImageSource BuildFallback()
    {
        var bmp = new RenderTargetBitmap(20, 20, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (DrawingContext dc = dv.RenderOpen())
        {
            dc.DrawEllipse(
                new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)),
                null,
                new Point(10, 10),
                6,
                6);
        }

        bmp.Render(dv);
        bmp.Freeze();
        return bmp;
    }

    /// <param name="force">
    /// Publish even when the diff says nothing changed. Used after an explorer restart: the old
    /// snapshot's icons are dead, and an empty snapshot equal in count to the previous one would
    /// otherwise skip the <see cref="Changed"/> event that clears the bar.
    /// </param>
    private void Publish(IReadOnlyList<TrayMirrorItem> items, bool force = false)
    {
        // Steady polls hand back the same keys and cached icon instances: no Changed, so the bar
        // skips ApplyTrayMirror + a status layout pass every 4 s. The mirror STATE is compared too:
        // "not read yet" → "verified empty" publishes no new icons but changes what the chevron
        // must tell the user, so it has to raise the event.
        TrayMirrorState state = State;
        if (!force && state == _lastPublishedState && TrayMirrorDiff.IsSameSnapshot(_lastPublished, items))
        {
            return;
        }

        _lastPublished = items;
        _lastPublishedState = state;
        if (_dispatcher.CheckAccess())
        {
            Items = items;
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        _dispatcher.BeginInvoke(() =>
        {
            Items = items;
            Changed?.Invoke(this, EventArgs.Empty);
        });
    }
}
