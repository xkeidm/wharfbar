namespace WharfBar.Services;

/// <summary>Why a state blip (<c>ABM_SETSTATE(0)</c> ↔ <c>ABS_AUTOHIDE</c>) is allowed to run.</summary>
internal enum TrayStateBlipReason
{
    /// <summary>Not allowed — the bar keeps its (possibly stale) snapshot.</summary>
    None,

    /// <summary>First read of this shell session: the mirror has nothing to show yet.</summary>
    Bootstrap,

    /// <summary>The mirror is still empty after an earlier bootstrap could not read the tray.</summary>
    BootstrapRetry,

    /// <summary>Rare upkeep (new / exited tray apps) while the user is away.</summary>
    Maintenance,

    /// <summary>
    /// The user pointed at a mirrored icon or the chevron: a bounded user-initiated refresh so a
    /// hovered icon is not stale (the pre-hover read is the clean place; the click itself uses its
    /// cached element and its own repair blip and never triggers one of these).
    /// </summary>
    UserRefresh,

    /// <summary>
    /// A system event changed tray state (network/VPN, session unlock, power resume): a bounded
    /// background refresh so pixels are not stale for the whole session (the "VPN still shows
    /// connected" report). Coalesced and rate-limited.
    /// </summary>
    BackgroundRefresh,
}

/// <summary>
/// Pure gate for the only tray read that flaps the work area. Every blip reserves and releases
/// the taskbar strip, so every maximized/snapped/bottom-touching window jumps twice — a stale
/// icon is the lesser evil. Out-of-band requests (click follow-up, theme change, inconclusive
/// retry) never reach this gate; they only drive the stateless show-only peek. The one exception
/// is the event-driven refresh <see cref="TrayStateBlipReason.UserRefresh"/> /
/// <see cref="TrayStateBlipReason.BackgroundRefresh"/>: a stale tray icon is itself a reported
/// bug, so those may spend a blip while a populated mirror is on the bar, but only inside their
/// cooldowns and only one at a time.
/// <para>
/// A bootstrap that could not read the tray (lost unpark race, UIA walk threw, peek refused) is
/// <b>not evidence</b> that the tray is empty. It used to leave the mirror blank until a 10-minute
/// retry that also needed a 3-minute idle user (2026-11-09: on a machine where the quiet reveal
/// never works, a single lost race blanked the bar for the whole session). While the mirror has
/// never been filled the gate therefore allows a <b>short, bounded</b> retry series
/// (<see cref="BootstrapShortRetryInterval"/> × <see cref="MaxBootstrapAttempts"/>), and only a
/// <b>verified</b> empty tray (<c>trayConfirmedEmpty</c>) stops it at once.
/// </para>
/// </summary>
internal static class TrayStateBlipGate
{
    internal static readonly TimeSpan BootstrapRetryInterval = TimeSpan.FromMinutes(10);
    internal static readonly TimeSpan MaintenanceInterval = TimeSpan.FromMinutes(20);
    internal static readonly TimeSpan MinUserIdle = TimeSpan.FromMinutes(3);

    /// <summary>
    /// Gap between the bounded retries of a bootstrap that never read the tray. Short on purpose:
    /// the desktop already re-flowed for the first attempt, so a blank bar is the worse trade —
    /// but the series is capped and a verified-empty tray never continues it.
    /// </summary>
    internal static readonly TimeSpan BootstrapShortRetryInterval = TimeSpan.FromSeconds(30);

    /// <summary>How many state blips a shell session may spend trying to fill an empty mirror.</summary>
    internal const int MaxBootstrapAttempts = 3;

    /// <summary>
    /// How long a bootstrap may stay deferred by the blocked-window checks before one blip runs
    /// anyway. The blocked paths do not advance the attempt counters (a blocked blip is not
    /// evidence about the tray), so without this escape a visible maximized window on the primary
    /// monitor would defer the only read for the whole session and the bar would show no tray
    /// icons at all (2026-11-10 field report: dual-monitor PC, <c>state-blip blocked
    /// reason=Bootstrap attempt=0</c> repeating forever). One work-area reflow is the lesser evil.
    /// </summary>
    internal static readonly TimeSpan MaxBlockedBootstrapWait = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Minimum gap between two user-initiated event refreshes. The user is looking at the icon, so
    /// freshness wins over the one work-area jump — but hover must not be able to flap the desktop
    /// on a sweep across the strip.
    /// </summary>
    internal static readonly TimeSpan UserRefreshCooldown = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Minimum gap between two background event refreshes (network/VPN, session, power). Background
    /// tray state changes are rare, and a 5-minute floor keeps a flapping link from reflowing the
    /// desktop repeatedly.
    /// </summary>
    internal static readonly TimeSpan BackgroundRefreshCooldown = TimeSpan.FromMinutes(5);

    /// <summary>
    /// No event-driven refresh may spend a blip during the first seconds after start: the startup
    /// placement/bootstrap already re-flows the work area, and a network/session event racing it
    /// would flip the desktop a second time before it settles.
    /// </summary>
    internal static readonly TimeSpan StartupQuietPeriod = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long a queued user refresh keeps its intent. The pointer has usually left the icon by
    /// then; a much later blip would jump the desktop for a hover the user no longer sees. It must
    /// outlive <see cref="UserRefreshCooldown"/>: a request that arrives while the previous blip is
    /// still cooling down becomes eligible exactly when the cooldown ends, and a window no longer
    /// than the cooldown would let the next poll (every 4 s) find it already stale — the request
    /// could then never be honored, which is what used to discard a hover right after a VPN toggle.
    /// </summary>
    internal static readonly TimeSpan UserRefreshMaxAge = UserRefreshCooldown + TimeSpan.FromSeconds(15);

    /// <summary>
    /// How long a queued background refresh may wait for the gate to allow it (for example while a
    /// fullscreen app blocks the blip). A state change must still land after the blocker goes away.
    /// </summary>
    internal static readonly TimeSpan BackgroundRefreshMaxAge = TimeSpan.FromMinutes(10);

    /// <param name="hasSnapshot">The mirror currently shows (held) icons.</param>
    /// <param name="bootstrapAttempts">
    /// State blips already spent on this explorer instance (0 = none yet). Maintenance requires at
    /// least one: a snapshot supplied by another path must never trigger a work-area flip.
    /// </param>
    /// <param name="trayConfirmedEmpty">The last blip verifiably showed the tray and it had no app icons.</param>
    /// <param name="sinceLastStateChange">Time since the last tray-driven state flip.</param>
    /// <param name="userIdle">Time since the last user input.</param>
    /// <param name="requestedRefresh">
    /// A coalesced event-driven refresh request waiting for the gate, or
    /// <see cref="TrayStateBlipReason.None"/>. A request only acts on a populated mirror; an empty
    /// mirror keeps its bootstrap/retry budget (a request does not spend it).
    /// </param>
    internal static TrayStateBlipReason Decide(
        bool hasSnapshot,
        int bootstrapAttempts,
        bool trayConfirmedEmpty,
        TimeSpan sinceLastStateChange,
        TimeSpan userIdle,
        TrayStateBlipReason requestedRefresh = TrayStateBlipReason.None)
    {
        bool userAway = userIdle >= MinUserIdle;
        if (!hasSnapshot)
        {
            // Nothing on the bar: the bootstrap is the only read that can fill it. Once a snapshot
            // is supplied this branch is never reached — a work-area flapping blip must not run for
            // pixels the mirror already has.
            if (bootstrapAttempts == 0)
            {
                return TrayStateBlipReason.Bootstrap;
            }

            // Proven empty: nothing to fetch until the shell restarts (a click/overflow session
            // re-reads the tray anyway).
            if (trayConfirmedEmpty)
            {
                return TrayStateBlipReason.None;
            }

            // The earlier attempts never read the tray, so they prove nothing. Retry while the bar
            // is blank, bounded, without waiting for a 3-minute idle user (nobody can be idle and
            // blank-barred at the same time for long anyway) — see the type doc.
            if (bootstrapAttempts < MaxBootstrapAttempts
                && sinceLastStateChange >= BootstrapShortRetryInterval)
            {
                return TrayStateBlipReason.BootstrapRetry;
            }

            return userAway && sinceLastStateChange >= BootstrapRetryInterval
                ? TrayStateBlipReason.BootstrapRetry
                : TrayStateBlipReason.None;
        }

        // Event-driven refresh: bounded by its own cooldown instead of the idle upkeep rule. This
        // is the only path allowed to spend a blip for pixels the mirror already shows, and only
        // because a stale icon is the reported bug (VPN connected/disconnected).
        if (requestedRefresh is TrayStateBlipReason.UserRefresh or TrayStateBlipReason.BackgroundRefresh)
        {
            TimeSpan cooldown = requestedRefresh == TrayStateBlipReason.UserRefresh
                ? UserRefreshCooldown
                : BackgroundRefreshCooldown;
            // Keep the request pending while the cooldown runs (the caller decides whether a stale
            // user intent is dropped): None leaves the mirror as it is for now.
            return sinceLastStateChange >= cooldown ? requestedRefresh : TrayStateBlipReason.None;
        }

        // Maintenance only exists to refresh a mirror that a state blip itself filled. When another
        // path supplied the snapshot, no blip ever ran this shell — flipping the work area for
        // pixels already on the bar would be a gratuitous jump, so stay at None.
        return bootstrapAttempts > 0 && userAway && sinceLastStateChange >= MaintenanceInterval
            ? TrayStateBlipReason.Maintenance
            : TrayStateBlipReason.None;
    }

    /// <summary>Pure: is this an event-driven refresh (bounded by <see cref="UserRefreshCooldown"/> / <see cref="BackgroundRefreshCooldown"/>)?</summary>
    internal static bool IsEventRefresh(TrayStateBlipReason reason) =>
        reason is TrayStateBlipReason.UserRefresh or TrayStateBlipReason.BackgroundRefresh;

    /// <summary>Pure: how long the queued request of this kind keeps its intent.</summary>
    internal static TimeSpan RefreshRequestMaxAge(bool userInitiated) =>
        userInitiated ? UserRefreshMaxAge : BackgroundRefreshMaxAge;

    /// <summary>
    /// Pure: has a queued refresh request aged past its intent window? A stale hover must not jump
    /// the desktop later; a stale background request (waiting for e.g. a fullscreen app) is also
    /// dropped rather than replayed against a much newer state.
    /// </summary>
    internal static bool IsRefreshRequestStale(bool userInitiated, TimeSpan age) =>
        age >= RefreshRequestMaxAge(userInitiated);

    /// <summary>
    /// Pure: may a bootstrap that the blocked-window checks keep deferring run anyway? The blocked
    /// paths never advance <c>bootstrapAttempts</c> (a deferred blip proves nothing about the
    /// tray), so without this escape a visible maximized window on the primary monitor would
    /// defer the only read for the whole session. Only the first-read cases (Bootstrap and the
    /// bounded BootstrapRetry series) are forced; the bounded series still caps how often.
    /// </summary>
    internal static bool ShouldForceBlockedBootstrap(
        bool hasSnapshot,
        TrayStateBlipReason reason,
        TimeSpan blockedFor) =>
        !hasSnapshot
        && reason is TrayStateBlipReason.Bootstrap or TrayStateBlipReason.BootstrapRetry
        && blockedFor >= MaxBlockedBootstrapWait;

    /// <summary>
    /// Bootstrap of a fresh shell only waits for maximized windows (startup re-flows the desktop
    /// anyway); every later blip also waits for snapped / bottom-touching windows. Event-driven
    /// refreshes deliberately skip this deferral (the cooldown is their bound): deferring them
    /// behind the common maximized window would reintroduce the stale-icon bug this path exists
    /// to fix. The caller applies the fullscreen exclusion to every blip regardless.
    /// </summary>
    internal static bool ChecksAllAffectedWindows(TrayStateBlipReason reason) =>
        reason is TrayStateBlipReason.BootstrapRetry or TrayStateBlipReason.Maintenance;

    /// <summary>
    /// The bounded bootstrap retries (<see cref="MaxBootstrapAttempts"/> per shell) keep the cheap
    /// check: the desktop already re-flowed for the first blip, and the mirror is blank — waiting
    /// for every snapped/bottom-touching window to move would leave the bar empty indefinitely.
    /// The long-interval retry and maintenance keep the full check.
    /// </summary>
    internal static bool ChecksAllAffectedWindows(TrayStateBlipReason reason, int bootstrapAttempts) =>
        reason == TrayStateBlipReason.BootstrapRetry
            && bootstrapAttempts < MaxBootstrapAttempts
            ? false
            : ChecksAllAffectedWindows(reason);
}
