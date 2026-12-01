# 01 — Architecture

> Phase 1–9 + Phase 8 + **the dock redesign (2026-10-04)** code is in the working tree. Below,
> the **current** structure and the **target** structure are marked separately.

## Stack

-.NET 8 WPF, `UseWPF`, target TFM: `net8.0-windows10.0.19041.0`
- WPF-UI package (Fluent controls, backdrop preference order: WPF-UI first)
- `app.manifest` → Per-Monitor V2 DPI
- `AllowUnsafeBlocks`: **not required** for basic P/Invoke; turn it on only if `unsafe` code is actually written

## Why WPF (not Flutter / Electron)

The resource-use priority dominates: Flutter/Electron embed their own render engine (Skia/Chromium) in the
package; for a simple dock/bar that is unnecessary RAM and startup cost. WPF uses the
Windows compositor through DirectX; a typical light dock/bar aims to stay in the ~30–60 MB RAM band.

Fully native (C++/Win32 + Direct2D) would have been lighter still, but there would have been no ready design
system for Fluent (Mica, theme) — for a personal project, WPF + WPF-UI strikes the balance.

## Idle load

While the application is open, continuous work is sparse. While a panel is closed, Wi-Fi, the mixer, and network details are not polled.

| Work | Cadence | Note |
|----|--------|-----|
| Clock | next minute boundary, one-shot | The text has minute resolution (`d MMM ddd HH:mm`), so the timer re-arms to the next minute instead of waking the UI thread every second (`StatusService.UntilNextMinute`). The UI is refreshed only when the text changes |
| Window census | 3 s, single pass | `WindowCensus`. Each dock does not run its own `EnumWindows` round; the process path is in the pid cache |
| CPU / GPU / RAM / network speed | CPU/RAM 1 s; GPU PDH + network 4 s **while the user is present**, off the UI | `SystemStatsService`. The 1 s CPU/RAM tick matches Task Manager's resolution; the CPU value is the same `% Processor Time` figure Task Manager's total tracks (`% Processor Utility` is frequency-weighted and is not shown). The PDH GPU wildcard and the network counter read are the expensive samples and run every fourth tick — skipped once the user has been idle for 2 min (`ShouldTakeSlowSample`), carrying the last values (the next slow tick after input refreshes them). Both display strings are formatted once per sample and carried on the snapshot, so change detection does not rebuild them four times a tick. If the visible text and the network label have not changed, there is no `Changed`. If `showSystemStats` is off, the timer stops |
| Tray mirror | 4 s timer, coalesced poll | The 4 s tick only posts one poll (a slow poll cannot queue a backlog). The **direct desktop-root UI Automation walk is gated**: it runs only while `Shell_TrayWnd` is visible and fully on screen, because a parked/hidden tray (the normal state while WharfBar runs) virtualizes its XAML buttons while the walk still traverses the whole desktop tree — measured at ~0.4 s CPU per pass every 4 s (the idle hot spot). Outside that, reads belong to the **state blip** (`ABM_SETSTATE(0)` ↔ `ABS_AUTOHIDE`, work-area flip) gated by `TrayStateBlipGate`: bootstrap of a never-filled mirror + bounded retries, later ≥10/≥20 min apart, user idle ≥3 min, no maximized/bottom-touching window, and never while a fullscreen foreground window (WharfBar's own overlay included) covers the primary monitor — the shell's own desktop is never that window (`TrayFullscreenBlockPolicy`: `Progman`/`WorkerW` covers the monitor by construction and is the foreground window whenever no app has focus). There is no cursor-hopping quiet read. Icons are cached by pixel signature; an unchanged snapshot raises no `Changed`. An empty read never clears a populated mirror (a stale icon beats a blank bar); the snapshot resets only when `Shell_TrayWnd` changes. Clicks never move the pointer: UIA `InvokePattern` (left), two invokes (double), verified focus + the Menu key (right) on the button element cached by the read; if that element died, one bounded repair blip re-reads the tray and the gesture is replayed. A menu owner's own pointer warp (it anchors the menu at the real tray icon) is prevented: `TrayPointerGuard` arms a `ClipCursor` clip (a box of `ClipMarginPx = 6` physical px around the click) immediately before the Menu key and releases it after `ClipHoldMs = 150` ms, so the owner's `SetCursorPos` is clamped near the click; a short escape watcher still puts the pointer back if it lands in the tray-anchor band (`TrayCursorWarp`), and a `SetCursorPos` the foreground refused is logged honestly. The pointer stays where the user clicked. A click repair re-captures the strip when the last capture is ≥15 s old. Re-anchor: a bounded 2.5 s watch + 1.5 s re-assert per click, one watcher process-wide, popup-only style classification |
| Dock auto-hide | 200 ms while hidden, 50 ms while visible | While hidden, the hide timer does not run |
| Dock progress | 2 s / 20 s | UI Automation is 2 s only while there is a running application and the tray button is open; otherwise 20 s |
| Bluetooth notification | 30 s | If the list is the same, the island is not refreshed. Skipped while the user has been idle for 2 min (`ShouldRefresh`); 2 s while the Quick Settings Bluetooth page is open |
| Island music timeline | 250 ms playing, 1 s paused, only while the Music tab is visible | `MediaSessionService.RefreshTimeline()` interpolates the SMTC position locally; `Changed` fires only after a ≥200 ms move or a duration/seek change |
| Island hover watch | 100 ms, only while an unpinned panel is open | Geometry-sampled pointer (`Mouse.GetPosition` vs pill/open-popup rects); stops on pin or close |
| Island deadline clock | one-shot to the next presence deadline, 8 ms floor | `ArmIslandClock`: a deadline that already passed must not re-arm at ~1 ms; the tick re-arms in a `finally` if it threw, so a transient error cannot leave the clock inert |
| Volume indicator | 1 s | A single Core Audio scalar read |
| Desktop icon guard | 250 ms work-area watch; live icon read 3 s while active / 30 s when idle | `DesktopIconLayoutGuard` reads the COM folder view to adopt user drags — that read backs off to 30 s after 1 min of no input (`LiveRefreshIntervalMs`); the 250 ms monitor check stays |
| Taskbar watchdog | blocked on the watched process, no polling | The `--taskbar-watchdog` child blocks in `WaitForExit` and checks the baseline file once after the parent exits (normal restore deletes it; a crash leaves it) |

### Memory footprint

Long sessions stay flat: image-bearing caches are bounded or downscaled, and the per-tick paths do not allocate frame-sized buffers.

| Area | Bound |
|------|-------|
| Dock restore snapshot cache | Frames are stored **downscaled to ≤480 px wide** (materialized, frozen) with a 48 MiB byte budget next to the 32-entry cap — full-resolution `PrintWindow` frames were up to 8.3 MB each (265 MB at the cap) |
| Window snapshots | The blank check samples ~64 evenly spaced rows instead of copying the whole frame (one 1080p copy was ~8.3 MB of LOH per minimize/preview) |
| Album art (SMTC) | Decoded at `DecodePixelWidth = 256` (a native 3000² cover is ~36 MB per retained session); the last-cover tint pin is a `WeakReference`, the computed color stays cached |
| Wallpaper accent | The wallpaper is decoded at 64 px wide for the 32×32 dominant sample (a 4K decode was ~33 MB, 8K ~132 MB, per apply) |
| App icons | `AppIconService` caches at most 256 entries (oldest-first eviction); `ShellDisplayName` is a concurrent, bounded (2048) cache |
| Onboarding wallpapers | The static thumbnail caches are dropped when the step unloads or the wizard closes (was up to ~24 MB pinned for the process) |
| Bar repaint | The 3 s wallpaper watch memoizes the last (wallpaper path, tone) and does not re-write the palette brushes, bump the palette revision, or refill the island pill when the decision is unchanged; a theme/config/wallpaper broadcast forces the pass |
| Stats hover card | The sparkline card is painted only while its tooltip is open (it used to rebuild three point collections per second while invisible) |
| Brightness (DDC/CI + WMI) | The monitor scan, the `System.Management` WMI searcher and the brightness watcher start lazily on the first brightness consumer (flyout / island HUD / display change), not at startup |

> Early project notes assumed both windows were AppBars. The current decision: the top bar is an AppBar,
> the dock is an overlay (ADR-001). The folder name is **`Views/`**, not `/Windows`.

## Known architectural limit — no global menu

Windows has no system-wide application menu the way macOS does. Application-specific menus like File/Edit/View
**will not** be on the top bar — only the clock, status indicators, and the control
area. This is a deliberate scope limit, not a missing feature.

## Current folder structure (Phase 1–9)

**Views** is used so the folder name `/Windows` is not confused with Win32.

```
WharfBar.sln # at the repo root; two app projects + two test projects
.gitignore
src/WharfBar/
 Views/
 TopBarWindow.xaml(.cs) # top bar; AppBar; left brand logo menu (logoStyle); CENTER island (IslandPill); right status/overflow; WndProc
 QuickSettingsFlyout.xaml(.cs) # Win11-style quick settings (volume/network; ADR-006)
 BrightnessFlyout.xaml(.cs) # Monitor brightness flyout (DDC/CI + WMI Monitorian)
 MediaFlyout.xaml(.cs) # Media flyout: cover/title/artist/controls + session picker (ADR-008)
IslandFlyout.xaml(.cs) # Island hub panel: icon-only tab strip (segmented row or left rail via `island.hubLayout`; Clipboard / Wallpaper / Music / Shelf / Prompter / Camera / Color / Being) + body host (clipboard, wallpaper, music, shelf, prompter, camera, color picker, WharfBeing; ADR-010)
 ColorPickerWindow.xaml(.cs) # Screen color picker overlay: fullscreen monitor topmost (frozen BitBlt frame + cursor-centred loupe); affordance placement/flip is `ColorPickerLayout` (ADR-010 addendum)
 WallpaperGalleryView.xaml(.cs) # Wallpaper hub body: thumbnail grid, click apply, Open folder
 WallpaperTransitionWindow.xaml(.cs) # WorkerW wallpaper crossfade (SPI after fade; 1×1 then parent)
 AboutWindow.xaml(.cs) # About dialog (no AppBar)
 OnboardingWindow.xaml(.cs) # First-run setup wizard shell: left step rail, header, footer (Skip/Back/Continue); shown modally over the already running shell
 Views/Onboarding/
 WelcomeStep.xaml(.cs) # Setup 1/7: brand hero, what the app adds, taskbar note (no config)
 AppearanceStep.xaml(.cs) # Setup 2/7: theme cards, accent source, logo style; applies live through AppearanceApplier
 TopBarStep.xaml(.cs) # Setup 3/7: status item toggles, system stats, bar background + tint opacity
 DockStep.xaml(.cs) # Setup 4/7: dock position tiles, icon size, background + tint opacity, behavior toggles
 WallpaperStep.xaml(.cs) # Setup 5/7: bundled + user wallpaper thumbnails, click applies the Windows wallpaper
 TourStep.xaml(.cs) # Setup 6/7: drawn mini shell mock + how-to-use cards (top bar, dock, keys, settings)
 FinishStep.xaml(.cs) # Setup 7/7: config summary, start-with-Windows and UI language
 DockWindow.xaml(.cs) # bottom overlay; a three-section dock strip from its own list; plate (Mica / transparent / tinted); fullscreen / work-area
 VeilWindow.xaml(.cs) # fullscreen overlay (click-through, fade; ADR-007)
 SettingsWindow.xaml(.cs) # Settings main window (NavigationView)
 GalleryWindow.xaml(.cs) # Launchpad widget / plugin gallery (ADR-017)
 ThemeCrossfadeOverlayWindow.cs # no-input topmost snapshot window used by the light/dark crossfade (180 ms fade)
 PluginGalleryView.xaml(.cs) # card list: built-in + local manifest, slot description
 DockItemViewModel.cs # the slot's draw-ready snapshot (icon + tooltip + section flags)
 Views/Controls/
 DockStrip.cs # strip `Panel`: live scale 1 (the math is in `DockStripLayout`)
 DockItemCell.xaml(.cs) # a single slot: button + glyph + hover fill + running pill
 Views/Pages/
 GeneralPage.xaml(.cs) # Settings: general (autostart, language picker + restart note)
 Resources/
 Strings.resx # neutral English UI strings (fallback)
 Strings.tr.resx # Turkish satellite; missing keys fall back to neutral
 Strings.Designer.cs # generated accessors for XAML {x:Static} and C#
 AppearancePage.xaml(.cs) # Settings: appearance (theme → WharfBar + optional Windows via SystemThemeWriter; wallpaper pair sync)
 DockPage.xaml(.cs) # Settings: dock (content list, auto-hide, icon size, background, position, running apps)
 TopBarPage.xaml(.cs) # Settings: top bar (status items)
 VeilPage.xaml(.cs) # Settings: Overlay (color/opacity/shortcut; ADR-007)
 IslandPage.xaml(.cs) # Settings: Island (visibility/persistence/limits/maintenance; ADR-010)
 PluginsPage.xaml(.cs) # Settings: plugin and widget catalog (ADR-017)
 AboutPage.xaml(.cs) # Settings: about
 Native/
 NativeMethods.cs # DllImports, RECT / APPBARDATA / MONITORINFO / MARGINS
 MonitorNative.cs # dxva2.dll (DDC/CI) + user32.dll monitor P/Invoke
 AppBar.cs # SHAppBarMessage wrapper; QUERYPOS/SETPOS; idempotent ABM_REMOVE
 AppBarPlacement.cs # SETPOS no-op, WM_WINDOWPOSCHANGING clamp, dock slide range
 Display.cs # primary monitor bounds + DPI → physical pixels
 Dwm.cs # corner, immersive dark, backdrop fallback, frame extend
 ShellIcon.cs # IShellItemImageFactory + SHGetFileInfo icon extraction / Destroy
 TaskbarNative.cs # Shell_TrayWnd + ABM_GETSTATE/SETSTATE wrapper
 ProcessIntegrity.cs # token integrity RID; below medium → restricted-launch warning (UIPI cannot drive the shell)
 SendInputKeys.cs # Win+B / Win+N / Win+P / Space / Enter
 TrayOverflowNative.cs # overflow window / TrayNotifyWnd chevron / Win+B
 TrayToolbar.cs # real tray toolbar TB_* reader + click forward (ADR-009)
 WindowEnumeration.cs # EnumWindows candidates (Shell_TrayWnd and similar excluded)
 AppUserModelId.cs # GetCurrentProcessExplicitAppUserModelID
 DockHitTest.cs # WS_EX_TRANSPARENT toggle (ApplyInteractive / ApplyPassthrough)
 PowerStatus.cs # GetSystemPowerStatus wrapper
 NotifyIconHost.cs # Shell_NotifyIcon ADD/DELETE (its own tray icon)
 AudioEndpointVolume.cs # master volume / mute + read-only capture mute (Core Audio)
 CoreAudioDevices.cs # render device list + default selection
 CoreAudioSessions.cs # application session volumes
 Hotkey.cs # RegisterHotKey P/Invoke + shortcut parser (ADR-007)
 LowLevelKeyboardHook.cs # WH_KEYBOARD_LL on its own message-loop thread; the handler only returns "swallow" (ADR-020)
 DesktopWallpaper.cs # SPI_SETDESKWALLPAPER / SPI_GETDESKWALLPAPER thin wrapper (island wallpaper gallery)
 DesktopIconView.cs # documented shell view chain (IShellWindows -> IShellBrowser -> IFolderView): desktop icon positions read/write, no explorer memory
 WindowEventHook.cs # out-of-context EVENT_SYSTEM_MOVESIZEEND / EVENT_OBJECT_SHOW WinEvents (top-bar strip guard)
 ScreenBitBlt.cs # BitBlt + GetDIBits screen capture (BGRA top-down, physical px, virtual-screen clamp; island color picker)
 SystemAccentPack.cs # PURE: accent DWORD + palette bytes for HKCU write
 SystemAccentWriter.cs # best-effort undocumented HKCU Accent/DWM + ImmersiveColorNotify broadcast (off the UI thread)
 ImmersiveColorNotify.cs # shared WM_SETTINGCHANGE ("ImmersiveColorSet") for accent + Windows theme writers (blocking broadcast: never call from the UI thread)
 SystemThemeWriter.cs # best-effort HKCU Personalize light/dark (AppsUseLightTheme / SystemUsesLightTheme); no exit restore; off-thread
 ClipboardNative.cs # clipboard P/Invokes (OpenClipboard/GlobalAlloc/listener) + opt-out read/write (ADR-010)
 Models/
 PinnedApp.cs # pin record (path, args, label)
 DockAppItem.cs # unified dock row + `DockSection` (Pinned | Running | Minimized)
 DemoPinnedApps.cs # the default 4 pins (config seed)
 TopBarStatusItemIds.cs # status-strip id catalog + Normalize
 MediaSnapshot.cs # playing-media snapshot (SMTC; Idle + HasSession) — ADR-008
 IslandEntry.cs # island entry (Text/File, preview, file path, time, source application) — ADR-010
 AppConfig.cs # JSON root schema + DockConfig + TopBarConfig + IslandConfig (+ soft onboardingCompleted marker)
 Services/
 SingleInstanceGuard.cs # named Mutex
 QuitChannel.cs # `--quit` cross-process request: signal the running instance, wait on the mutex (installer/uninstaller path)
 WindowAppearance.cs # WPF-UI theme + backdrop; DWM fine-tuning
 AppThemePreference.cs # config theme → ApplicationTheme (refreshes WPF-UI's cached system theme first)
 AppearanceApplier.cs # shared theme/accent/logo apply pipeline (Appearance settings page + onboarding Appearance step)
 ThemeApplyGuard.cs # the only ApplicationThemeManager.Apply entry point; main window detached for the call
 ThemeCoordinator.cs # one coordinated theme switch (in-app + Windows broadcast), schedules from WndProc, after-fade follow-ups
 ThemeTransition.cs # captures the shell windows, applies the theme underneath, fades the old frame out (crossfade)
 ThemeTransitionPolicy.cs # PURE: crossfade/suppression durations, capture eligibility, snapshot pixel budget
 ThemeCrossfadeRegistry.cs # shell windows that opt into the crossfade (weak refs, capture-time visual lookup)
 OnboardingStepMotion.cs # PURE: step transition direction, 32 DIP slide + 220 ms ease-out (matches QuickSettingsPageMotion)
 BrandPalette.cs # PURE: accent + dark/light → logo tile colours (HSL, per-role saturation caps; ADR-019)
 BrandLogo.cs # Dusk mark + Windows logo geometry (128 grid, frozen); bar glyph + cached dock tile DrawingImage (ADR-019)
 ConfigService.cs # read/write %AppData%/WharfBar/config.json
 LocalizationService.cs # resolve config.language → CultureInfo; Apply at startup
 AppIconService.cs # ShellIcon → WPF ImageSource (DPI-sized)
 ProcessLauncherService.cs # Process.Start launcher
 WindowActivationService.cs # focusing / minimize toggle on a repeated click
 FullscreenState.cs # in-process fullscreen signal (TopBar → Dock)
 StripIntrusionPolicy.cs # PURE: does a window intrude on a monitor's top AppBar strip, and to which y — unit tested
 TopBarStripGuard.cs # app-wide strip guard: WinEvent hooks + one SetWindowPos push + startup/display sweeps
 WorkAreaChanged.cs # dock reposition event after AppBar placement
 DockAutoHideController.cs # edge-band poll, show/hide animation, state machine; tray-peek edge-band suppression
 AutostartService.cs # Startup-folder.lnk; synced with AppConfig.autostart
 StatusService.cs # Clock + network/battery (.NET / GetSystemPowerStatus)
 SystemStatsService.cs # CPU/GPU/RAM sampling (GetSystemTimes / GlobalMemoryStatusEx / PDH)
 MediaSessionSelector.cs # session selection policy: current stays until a Playing transition / pick / removal; MoveCurrent ring (ADR-008)
 MediaSessionService.cs # SMTC monitoring: snapshot + optimistic play/pause/next/previous + picker (ADR-008)
 MonitorBrightnessService.cs # Monitor scan, DDC/CI + WMI brightness read/write (debounced)
 VolumeService.cs # master volume poll
 AudioMixerService.cs # device + application mixer
 QuickSettingsService.cs # quick-setting tiles / network actions (including the veil tile)
 WifiService.cs # network list + connect via the Wlan API (QS Wifi page)
 NetworkDetailsService.cs # Network page "Properties": IP/gateway/DNS/MAC/link speed + live ↓/↑ (IPv4 byte delta)
 BluetoothService.cs # paired BT devices + connected state (QS Bluetooth page)
 NightLightService.cs # CloudStore best-effort night-light read/write + session override
 ProjectionService.cs # projection modes via SetDisplayConfig (QS Project page)
 VeilService.cs # overlay state, fade, hotkey host, config persistence (ADR-007)
 ClipboardMessageWindow.cs # clipboard-change listener (message-only HwndSource; WM_CLIPBOARDUPDATE) — ADR-010
 IslandPruner.cs # the island's PURE core: accept/dedupe/prune/search/preview/drop name — ADR-010
 IslandStore.cs # atomic write of %AppData%/WharfBar/island.json + %AppData%/WharfBar/Drop — ADR-010
 IslandHub.cs # hub tab enum + config normalize/resolve (Music-unavailable → Clipboard; flag gating in TopBarWindow) + `island.hubLayout` normalize (`NormalizeLayout`/`ToConfig`) + the open pill's glyph/display-name mapping — unit tested
 ScreenSampler.cs # picker math: pure TryCropBox (centre-clamped 13×13 BGRA crop, size-guarded) / TrySample live-box fallback + AverageBgra (test seam); GDI via ScreenBitBlt
 WallpaperCatalog.cs # PURE merge/list of bundled + AppData wallpaper paths (.jpg/.jpeg/.png/.webp)
 WallpaperAccent.cs # PURE-ish: decode wallpaper → IslandPalette.Dominant → luminance window
 WallpaperAccentApplier.cs # after SPI success: WPF-UI Apply + ApplyLogoChanges + SystemAccentWriter
 WallpaperService.cs # SPI apply + current-path read; path guard; optional transition overlay; optional accent side effect; `HubApplied` → remember hub path
 WallpaperPair.cs # PURE: `-light`/`-dark` sibling path resolution (same folder, case-insensitive suffix)
 WallpaperThemeSyncPolicy.cs # PURE: external Windows follow only in `system` theme; skip HighContrast
 WallpaperThemeSync.cs # `island.lastHubWallpaper` + partner apply when resolved theme changes
 WallpaperTransitionPolicy.cs # PURE: ShouldAnimate(mode, respectSystem, clientAreaAnimation) + UsesBlur
 WallpaperTransitionMotion.cs # PURE: fade ms, blur radius, decode width (~½ primary px)
 IslandService.cs # island lifecycle: STA read thread, a single timeline, debounced write — ADR-010
 ColorMath.cs # PURE color formatting: #RRGGBB (uppercase) / rgb(r,g,b) — unit tested
 IslandPickedColors.cs # session-scoped recent colors (top 8; never written to disk) — unit tested
 TrayIconService.cs # Its own Shell_NotifyIcon + Quit menu
 TaskbarVisibilityService.cs # taskbar capture / hide / restore + watchdog spawn/self-heal
 DesktopIconLayoutGuard.cs # desktop icon arrangement guard: work-area watch + cell re-projection on its own STA thread
 DesktopIconLayout.cs # PURE icon-layout snapshot (monitor + grid cell) and work-area/pitch re-projection math
 TaskbarWatchdogState.cs # watchdog baseline JSON store (%LOCALAPPDATA%/WharfBar)
 TaskbarWatchdog.cs # --taskbar-watchdog mode: brings the taskbar back from outside if the process dies without a restore
 DockItemStore.cs # the dock's ordered, deduplicated, persistent fixed list (App is a single instance)
 RunningAppsSource.cs # EnumWindows in the background; one identity per application via path + AUMID + pid
 WindowCensus.cs # a single EnumWindows for all docks (3 s) + pid path cache
 MinimizedWindowsSource.cs # the minimized subset from the WindowCensus table
 DockWindowPicker.cs # PURE window selection for a dock box: this monitor, open before minimized, 8 cap — unit tested
 DockHoverCard.cs # pure composition of the dock hover/sticky card (app header + titled window rows, app-name suffix stripped; no screen previews)
 DockAppsComposer.cs # taskbar pins on the left (read-only) + dock.items, unpinned running apps on the right
 TaskbarPinnedAppsSource.cs # read-only scan of User Pinned\TaskBar *.lnk; no writing
 DockStripBuilder.cs # adds a 1 px separator slot on section changes
 DockMagnification.cs # PURE magnification math: falloff curve, effect radius, smoothing independent of frame rate
 DockStripLayout.cs # PURE horizontal layout: slot scales, reflow offsets, window budget (max width/height)
 DockDropFormats.cs # dropped-file filter (.lnk/.exe/.bat/.cmd) + path resolution
 ShortcutResolver.cs #.lnk → target path / args / label (read direction; the `.lnk` **write** path was removed on 2026-10-04)
 PluginCatalog.cs # local manifest catalog + built-in on/off (ADR-017); no assembly is loaded
 LaunchpadCatalogCache.cs # process-wide Start Menu + recent snapshot (30 min TTL; one in-flight scan shared by warm-up and the window; PURE `IsStale` — unit tested)
 LaunchpadCatalog.cs # Start Menu `*.lnk` + `*.url` scan (per-directory, skips reparse points and the Startup folder; Turkish-safe search; prefix ranking)
 LaunchpadRecent.cs # Recent shortcuts, junk/protocol and ` (54)` counter filtering, relative age
 LaunchpadLayout.cs # PURE card/scroll/phone-panel sizing for the screen DIPs
 LaunchpadTileNav.cs # PURE arrow-key math over the tile grids (row/column, section handoff)
 LaunchpadSearch.cs # culture-independent I/i folding for the search box
 LaunchpadWarmup.cs # decodes every cached catalog icon in idle UI-thread slices (8 per pass) into the shared `AppIconService`
 WindowsKeyGesture.cs # PURE Win-key tap/chord decision table for the Launchpad shortcut — unit tested
 WindowsKeyLauncher.cs # bare Windows key -> Launchpad: swallows the physical key and synthesizes it only for Win+<key> chords (ADR-020)
 TrayOverflowInvoker.cs # peek-show + native overflow + hide again
 TrayMirrorService.cs # polls the tray toolbar, filters system icons, publishes a `TrayMirrorItem` snapshot (ADR-009), cursor-free UIA click replay + gated state-blip reads
 TrayUiaGesture.cs # PURE click→UIA gesture map (left = Invoke, double = two invokes, right = focus + Menu key); no physical click exists
 TrayCursorWarp.cs # PURE rule: has the pointer been warped into the tray-anchor band (the escape-undo check); a user-moved pointer is never touched
 TrayPointerGuard.cs # prevention: a `ClipCursor` box (`ClipMarginPx = 6`) armed just before the Menu key, released after `ClipHoldMs = 150` ms, plus a short escape watcher
 NotificationCenterInvoker.cs # Win+N
 App.xaml(.cs) # Startup: restricted-launch guard → taskbar hide → TopBar + Dock + tray → first-run setup wizard
 app.manifest # PerMonitorV2 + longPathAware + asInvoker
 WharfBar.csproj
src/WharfBeing/ # vendored companion app (own WharfBeing.exe; the user's Turkish digital-wellbeing UI)
 WharfBeing.csproj
 App.xaml(.cs) # the tracker shell: single instance, tracking start, tray, live-summary writer
 Services/LiveSummary.cs # PURE live-summary model/serializer (~60 s + on data change)
 Services/LiveSummaryWriter.cs # atomic %LOCALAPPDATA%\WharfBeing\summary.json (schema v1) for WharfBar
 Services/TrackingEngine.cs # foreground sampler; skips WharfBeing itself AND WharfBar's shell windows
 Services/UsageRepository.cs # SQLite usage DB (Microsoft.Data.Sqlite is this app's own dependency)
tests/WharfBar.Tests/ # xUnit: shell pure logic + XAML smoke tests
tests/WharfBeing.Tests/ # xUnit: summary contract, tracking math, shell-exclusion
```

`MainWindow.xaml(.cs)`, which came from the `dotnet new wpf` template, was deleted; `StartupUri` was removed and
startup was moved into `App.OnStartup`.

Dock auto-hide / hit-test (Phase 8) is implemented.
Replacing the shell (Phase 9) is ADR-005.
The dock redesign is the ADR-005 revision: an independent list and a magnification engine.
Color overlay (veil) is ADR-007. The media panel (SMTC) is ADR-008.
The island (clipboard history + dropped files) is ADR-010.

## Responsibilities

| Component | Job |
|---------|--------|
| `TopBarWindow` | AppBar; **brand logo: left click and right click both open the app menu**; **island in the center** (`IslandPill` + `IslandPopup`); right cluster; quick settings; `dateTime` + `notifications` (Win+N); `controlCenter` → QS Main; `volume` → QS Mixer; `brightness` → `BrightnessFlyout`; `media` → `MediaFlyout` (hidden when there is no session); `network` → QS Network |
| `QuickSettingsFlyout` | Win11-style quick settings (tiles / volume mixer / network). Page changes in an open panel are a 220 ms slide+fade (`QuickSettingsPageMotion`); there is none on the first open — ADR-006. Tiles/pages are filtered by `QuickSettingsCapabilityFilter` from `SystemCapabilitiesService` (`SystemCapabilityDetector`), so Wi-Fi/Bluetooth/projection/battery UI is hidden when the hardware is absent (fail-open probe; a radio that is only switched off keeps its tile) |
| `SystemCapabilitiesService` | Lazy hardware probe (startup, QS open, Settings → Top bar, `WM_DISPLAYCHANGE`, 20 s gate; runs on the thread pool and publishes to the UI): Wi-Fi = `WlanApi` interface enumeration + `Wireless80211` NIC fallback, Bluetooth = WinRT `Radio.GetRadiosAsync`, battery = `GetSystemPowerStatus`, projection = `QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS)` path count with a `GetSystemMetrics(SM_CMONITORS)` fallback. A failed probe is `Unknown` = everything available (never hide working hardware) |
| `BrightnessFlyout` | Monitorian-style monitor brightness popover (master slider + independent monitor cards) |
| `MediaSessionService` | SMTC (`GlobalSystemMediaTransportControlsSessionManager`) monitoring: snapshot (cover/title/artist/playback state), commands (Play/Pause, Next/Previous), session selection; the album cover is decoded at `DecodePixelWidth = 256` (the island/panel draw it small; a native-resolution cover would pin tens of MB per session); **optimistic play/pause** — `TogglePlayPause` flips and publishes `IsPlaying` before the SMTC command and reverts when it is refused, a 1 s optimistic window keeps the panel poll from undoing the flip until `PlaybackInfoChanged` is authoritative; `PublishPlaybackNow()` publishes playback state/timeline on a playback event without a metadata/artwork reload; the timeline position is **interpolated locally** (`MediaTimeline`: raw `Position` + `(now − LastUpdatedTime) × PlaybackRate`, clamped) because SMTC freezes between app reports; `RefreshTimeline()` publishes it and raises `Changed` after a ≥200 ms move or an `IsPlaying` change; transient `GetPlaybackInfo`/`GetTimelineProperties` COM failures are non-destructive (no fake pause, no selection drop); a monotonic reload generation discards late metadata/artwork completions and the artwork cache is per session + revision (a changed cover with the same title/artist refreshes); events are marshaled to the Dispatcher where it was created; init failure retries in 10 s; `Changed` / `SessionsChanged` (ADR-008) |
| `MediaSessionSelector` | Pure selection policy: the current session stays until it disappears; only a **transition into Playing**, a chevron pick (`MoveCurrent`) or removal changes it (a paused/stopped session never steals and is never dropped mid-skip; `Changing` counts as playing). A newly appearing playing session is promoted only while the current one is not playing; removal fallback prefers a still-playing session — unit tested (ADR-008) |
| `MediaAppNameResolver` | AUMID → Windows application name (layered): Start Menu shortcut AUMID match (e.g. "Zen", "YouTube Music"), then the running process's `FileDescription` (e.g. `chrome.exe` → "Google Chrome"), then a simplified exe name; a cache per AUMID — unit tested (ADR-008) |
| `MediaFlyout` | Flyout content: session picker (if there is more than one), cover + title/artist, Play/Pause + Next/Previous; fixed 340px width; when there is no session, "No media playing" (the popup does not close) |
| `IslandService` | The island's lifecycle: a message-only clipboard listener, a **separate STA read thread**, a single unified timeline, disk writes debounced by 750 ms; `Changed` / `EntryAdded` are raised on the UI dispatcher; file copy/delete is on the STA; `Dispose` → flush the pending write (ADR-010) |
| `IslandPruner` | The island's **pure** core: accept rule (opt-out, 64 KB, empty/whitespace), moving consecutive identical content up, day/`MaxItems` pruning, search matching, preview/relative-time formatting, drop file-name generation — unit tested (ADR-010) |
| `IslandStore` | Atomic **replacement** of `%AppData%/WharfBar/island.json` (metadata) (tmp + `File.Replace`) + `%AppData%/WharfBar/Drop` (dropped files); a single `_ioGate` lock; a corrupt file becomes `.bak` (`.bak.1` on a second corruption), a 64 MB size cap, tolerant per-entry reading; **does not sort** (ADR-010) |
| `ClipboardNative` | Documented clipboard P/Invokes; `CanIncludeInClipboardHistory` opt-out read **and** write; clipboard-owner process name (`GetClipboardOwner` → pid → `QueryFullProcessImageName`) (ADR-010) |
| `ClipboardMessageWindow` | Message-only `HwndSource` (`ParentWindow = -3`) + `AddClipboardFormatListener`; `WM_CLIPBOARDUPDATE` → `ClipboardChanged`; `Dispose` removes the listener **once** (the API is not idempotent) (ADR-010) |
| `IslandFlyout` | Hub shell: horizontal tab strip + `BodyHost` swaps clipboard / wallpaper / music / **shelf chips** / **prompter reading editor** / **camera** / **color picker** inside the same popup (no nested `Popup`). `PresentHub` restores `island.hubTab` on open (primary); Music tab hidden without SMTC; secondary bars keep only Music. The tabs are icon-only in both layouts (`island.hubLayout`: `segmented` row above the body with a sliding accent underline — default; `rail` vertical 54 DIP icon rail left of the body, panel 560 DIP) so all eight tabs fit; the open pill detaches from the panel (3 DIP gap; plain panel silhouette with the dock plate's 14 DIP corners — convex, `BuildPanel` arcs sweep clockwise like the panel path — and a collapse chevron) and the hub is keyboard-operable (`Ctrl+Tab` / `Ctrl+1..8` / `Ctrl+F`). Clipboard body: search + list (`MaxRenderedRows = 200`); wallpaper body → `WallpaperGalleryView`; shelf body: chips with context menu + OLE drag-out; a file drag hovering the primary pill previews the Shelf tab (pulsing drop-target glow, new-chip arrival animation); camera body: the mirror preview + status, toggle via `CameraMirrorRequested` (event only); picker body: recent colors + `ScreenPickerRequested`; music body (ADR-010/ADR-018): 112 DIP rounded cover with an album-tint bloom, redesign header/app-source/title rows, a designed seek timeline (chrome-free `Slider` interaction over a 5 DIP rounded track, tinted fill + 13 DIP thumb; read-only when `CanSeek` is false), and animated play/pause glyph, transport hover/press, playing pulse and cover crossfade (all gated by `ClientAreaAnimation`); the play/pause circle takes the album tint (accent without one) with a contrast-aware glyph; the panel tint is a silhouette-clipped gradient layer that starts at the fillet tips/join line (top bar paints the joined pill with the same `FlyoutSurface.CreateTinted` composite), not a body-clipped radial glow; the timeline polls at 250 ms while playing / 1 s paused |
| `PrompterMotion` / island **Prompter** body | Pure motion engine (`BaseSpeedDip 66`, `ReadingFontDip 17`, `Toggle`, `ClampMultiplier 0.5–3.0`, `SpeedDipPerSec` zero with client-area animation off, `UpdateOffset`, `ClampOffset`, `EndEpsilonDip 0.25`, `CanStartPlayback` — the single play gate) — unit tested — plus the read-view body: multiline editor on top; Playing locks it read-only, bumps the font to `ReadingFontDip`, auto-scrolls the editor's **inner** ScrollViewer (`PART_ContentHost`) on a 16 ms `DispatcherTimer` (started only while Playing and the body is visible; demoted Paused on tab switch and stopped+Editing on panel close); reaching the bottom returns to Editing and fires `PrompterPinnedChanged(false)`; manual vertical drag scrolls the same offset without pausing. Control bar: play/pause toggle (+ label swap `Play`/`Pause`; disabled with a reason tooltip while `CanStartPlayback` is false — text fully fits → `Nothing to scroll…`, scroll at the bottom → `Scroll is at the bottom…`; refresh rides the inner ScrollViewer's `ScrollChanged`, deferred once at tab open so the first measurement sees settled layout), speed slider 0.5–3.0 with a live `1.0×` label, `Back to start` (rescroll, keep text), `.txt` loader, `Paste from clipboard` (.IslandService.TryLastClipboardText, gentle no-op when empty) (island prompter phase 2) |
| `WallpaperGalleryView` | Thumbnail grid (**WharfBar** bundled + **Yours** AppData groups); click → `WallpaperService.TryApply`; selection chrome when the current desktop path matches a catalog entry; **`Open folder`** → Explorer on `%AppData%/WharfBar/wallpapers/` |
| `WallpaperCatalog` | **Pure** file listing from two roots; extension filter; stable sort by file name — unit tested |
| `WallpaperService` | `TryApply` / `TryGetCurrentPath`; rejects paths outside bundled `Wallpapers/` and `%AppData%/WharfBar/wallpapers/`. When `TransitionRequest` + policy allow: WorkerW crossfade first, **SPI on fade complete**; else instant SPI. Cancels/replaces an in-flight overlay on re-apply. After successful apply, if `island.wallpaperAccent`: `WallpaperAccentApplier` (SPI path unchanged). Hub apply raises `HubApplied` → `WallpaperThemeSync.Remember` (and partner auto-apply updates the same field) |
| `WallpaperAccent` / `WallpaperAccentApplier` | Sample dominant color from the applied image (same luminance window as island album tint); WharfBar accent via `ApplicationAccentColorManager.Apply(..., systemAccentColor: false)` + `App.ApplyLogoChanges`; then `SystemAccentWriter.TryApply` (best-effort HKCU) |
| `SystemAccentWriter` / `SystemAccentPack` | Undocumented `HKCU\...\Explorer\Accent` + `DWM` values + `WM_SETTINGCHANGE` (`ImmersiveColorSet`); silent failure; no explorer restart; no exit restore |
| `WallpaperTransitionPolicy` | Pure matrix: `off` → never; `fade`/`blurFade` + `respectSystem` + `!ClientAreaAnimation` → no; `respectSystem=false` → yes for non-`off`. `UsesBlur` only for `blurFade` — unit tested |
| `WallpaperTransitionMotion` | Pure timing/sizing: fade/blur durations, blur radius, decode width ≈ half primary monitor width (clamped) |
| `WallpaperTransitionWindow` | WorkerW-hosted crossfade (behind icons); HWND starts 1×1 off-screen, parents under WorkerW, then fills the client — avoids top-level fullscreen → `ABN_FULLSCREENAPP` dock collapse; SPI runs from the completed callback |
| `DesktopWallpaperHost` | Progman `0x052C` + enum to locate the wallpaper WorkerW behind `SHELLDLL_DefView` |
| `DesktopWallpaper` | Documented `SystemParametersInfo` only; v1 does not change Windows wallpaper style (Fill/Fit/…) |
| `IslandHub` | `IslandHubTab` + `Normalize` / `Resolve(saved, musicAvailable)`; maps to `island.hubTab` soft strings; `NormalizeLayout` / `ToConfig(IslandHubLayout)` for `island.hubLayout` — unit tested |
| `ScreenBitBlt` | Documented GDI capture: `BitBlt` (SRCCOPY) + `GetDIBits` (32bpp top-down BGRA) via `GetDC`/`CreateCompatibleDC`/`CreateCompatibleBitmap`; `TryCapture` / `TryCaptureRect` in physical pixels clamped into the virtual screen; every DC / bitmap / selection released in `finally` |
| `ScreenSampler` | Picker sampling: pure `TryCropBox` (centre-clamped 13×13 BGRA crop of the frozen frame that feeds the loupe; the pick is the crop's centre pixel, up to 6 px from the cursor when the crop clamps at a frame edge), `TrySample` (clamped physical-px live box — the low-quality fallback) and pure `AverageBgra` (test-only seam) |
| `ColorMath` | Pure formatting: `ToHex` (#RRGGBB, uppercase) / `ToRgb` (`rgb(r,g,b)`) — unit tested |
| `ColorPickerLayout` | Pure picker affordance placement: the loupe is centred on the cursor, the HEX/hint card sits below it and flips above near the monitor bottom (y-axis flip), and both rectangles are clamped inside the viewport — unit tested |
| `IslandPickedColors` | Session-scoped recent colors for the picker body (top 8, pure `Pushed`: newest first, duplicate → move up, prune from the oldest; transparent is not stored); never written to disk — unit tested |
| `VeilService` | Overlay state + fade + hotkey host (message-only `HwndSource`); `SetEnabled` → `Config.Save`; `UnregisterHotKey` on exit (ADR-007) |
| `VeilWindow` | Fullscreen layered overlay (solid color fill, `Topmost`, permanent `WS_EX_TRANSPARENT` passthrough, 280 ms fade); primary-monitor rect + re-placement on `WM_DISPLAYCHANGE` / `WM_DPICHANGED` |
| `HotkeyNative` / `HotkeyParser` | `RegisterHotKey` / `UnregisterHotKey` P/Invoke; `Ctrl+F11` string ↔ (modifiers, vk) parse/format (ADR-007) |
| `LowLevelKeyboardHook` | One global `WH_KEYBOARD_LL` hook on its own message-loop thread (a busy dispatcher must not make Windows skip the hook); `Install(2 s)` reports a refused install instead of crashing; the handler answers "swallow / pass" only. Injections are recognized through `LLKHF_INJECTED` (ADR-020) |
| `WindowsKeyLauncher` | Bare Windows-key tap → `LaunchpadWindow.Toggle` on the dispatcher. Physical Win key events are swallowed; the first chord key makes the hook synthesize the Win key-down and the key-up follows on release, so every Win+<key> shortcut still works. Injected Win keys are never touched. `Dispose` releases the hook before the shell state is restored (ADR-020) |
| `AboutWindow` | About dialog; no shell registration |
| `OnboardingWindow` | First-run setup shell: numbered step rail (icons + completed checks, jump-to-step), header (title/subtitle from the step table) and footer (Skip / Back / Continue or "Start WharfBar" / "Done" in replay). Modal over the already running shell; a fresh step instance per visit so it always reads the live config; theme-follows the app (`AppThemeWatcher`) and is refreshed by `App.ApplyThemeChanges`. Each step change is a Windows-style page transition: the whole pane (header + body) slides in 32 DIP from the right on forward, from the left on back, fading in over 220 ms; the clip that keeps it off the rail is on the static host, not the moved pane, and the whole transition is skipped with `ClientAreaAnimation` off. Only the explicit skip/close/finish path sets `onboardingCompleted`, not a quit mid-setup |
| `OnboardingStepMotion` | Pure transition numbers for the wizard: `DirectionFor(from, to)` (index growth = forward), `SlideOffset` (±32 DIP), 220 ms duration and the shared ease-out cubic; the pane clear-and-restart lives in `OnboardingWindow.PrepareStepTransition` / `PlayStepTransition` — unit tested |
| `Onboarding` steps (`Views/Onboarding/*`) | One `UserControl` per step. Welcome is informational; Appearance/Top bar/Dock/Wallpaper edit the live config and call `App.Apply*` / `Recreate*` so the real shell updates behind the wizard; Wallpaper applies through a step-owned `WallpaperService` with `AccentEnabled = false`; Tour is a drawn mini shell + explanation cards; Finish reads back the summary and owns start-with-Windows + language (restart note) |
| `AppearanceApplier` | Single home for the appearance apply pipeline shared by the Appearance settings page and the onboarding step: theme (config + preference + guarded `ApplicationThemeManager` apply + Windows personalization + accent + save + one coordinated re-assert of the shell, all inside the `ThemeTransition` crossfade), accent source and logo style. Behavior is identical for both entry points |
| `MonitorBrightnessService` | DDC/CI (desktop `dxva2.dll`) + WMI (`WmiMonitorBrightness`) scan; a 50ms debounced background write. The display scan, WMI searcher and brightness watcher start lazily on the first consumer (flyout / island HUD / display change) so a shell that never reads brightness pays nothing at startup |
| `MonitorNative` | `dxva2.dll` P/Invoke functions + `user32.dll` monitor queries |
| `VolumeService` / `AudioEndpointVolume` | Default render-endpoint volume / mute (Core Audio) + a **read-only** default capture-endpoint mute read (`TryGetCaptureMute`; the island camera body's Microphone row — no write method) |
| `AudioMixerService` / `CoreAudioDevices` / `CoreAudioSessions` | A single device + dropdown + application session volumes (ADR-006) |
| `QuickSettingsService` | Network detail, WinRT radio, Settings URI / Win+P |
| `NotificationCenterInvoker` | Native notification center (`Win+N`) |
| `AppBar` | `ABM_NEW` / `QUERYPOS` / `SETPOS` / `REMOVE`; no SETPOS on the same rect; `ABN_*` dispatch; re-registration |
| `AppBarPlacement` | QUERYPOS no-op, approved-rect clamp, dock auto-hide Y range |
| `NativeMethods` | Raw `DllImport` + structs + constants; `internal`, not called directly from the UI |
| `Display` | Primary monitor bounds, DPI, DIP → pixel conversion |
| `Dwm` | Corner preference, immersive dark, backdrop fallback, frame extend |
| `WindowAppearance` | WPF-UI theme + Mica; DWM fine-tuning; theme refresh. Apply paths go through `ThemeApplyGuard`; a translucent apply reads the system backdrop back (`DWMWA_SYSTEMBACKDROP_TYPE`, legacy `DWMWA_MICA_EFFECT`) so a stray Mica attribute is cleared immediately |
| `ThemeApplyGuard` | The only place that calls `ApplicationThemeManager.Apply`. WPF-UI repaints `Application.MainWindow` on every apply (`RestoreContentBackground` opaque fill; the removal step is skipped for backdrop `None`, and the default backdrop pushes Mica onto the window) — the main window is the primary top bar, whose background must follow `topBar.backgroundMode`, so the guard detaches `MainWindow` for the duration of the call and restores it unconditionally afterwards |
| `ThemeTransition` / `ThemeTransitionPolicy` / `ThemeCrossfadeRegistry` | Light/dark switch as a crossfade: every registered shell window (top bars, docks, Settings/Onboarding/Gallery) captures its content to a frozen bitmap, a topmost no-input overlay shows that frame while the theme swaps underneath, then it fades out over **180 ms** ease-out; the policy holds the pure numbers (fade, 320 ms reactive-refresh suppression, capture eligibility, 4 MP snapshot budget) and the client-area-animation gate (reduced motion → instant, as everywhere else). Rapid switches drop stale frames and recapture |
| `ThemeCoordinator` | Owns "the app theme changed" as one switch. Windows broadcast handlers only *schedule* it (never apply inside the WndProc: `WM_SETTINGCHANGE` is sent synchronously and the sender waits); a pending switch suppresses per-window re-applies; wallpaper theme-partner follow runs only after the crossfade |
| `SingleInstanceGuard` | Named Mutex; blocks a second instance |
| `QuitChannel` | `WharfBar.exe --quit` (`Program.Main` branches to it before WPF starts): signals the running instance's named event and waits on the single-instance mutex, so an installer/uninstaller replaces or deletes the binary only after the taskbar and every AppBar are restored. `0` = nothing running or it quit, `1` = still running (an older build without `--quit`, or a 10 s timeout), `2` = unexpected error |
| `DockWindow` | Overlay: centered on the bottom edge (default) or a vertical plate on the left edge; read-only taskbar pins + `dock.items` on the left, unpinned running apps on the right, one icon per application; button rhythm (icon 24, button 40, gap 4, plate padding 10×8), no magnification; background `mica` (DWM, window = plate) or `transparent`/`tint` (layered, corner 14); drag-reorder, file drop, `dock.position` (`bottom-center` \| `left`), a "Windows" submenu; no AppBar |
| `TaskbarVisibilityService` | Capture the taskbar baseline at startup; hide `Shell_TrayWnd` / secondary; keep-hidden monitoring (no `ReapplyHide` inside `ApplyPlacement`); restore on exit. The baseline is written to the watchdog state file, the `--taskbar-watchdog` child process is spawned; if a stale file exists, the tray is shown first at startup (self-heal) |
| `DesktopIconLayoutGuard` | Desktop icon arrangement: capture before the first work-area change (own STA thread/dispatcher), per-monitor work-area signature watch (250 ms), cell re-projection after the shell settles, user drags adopted, exit merge into the restored work areas. The live folder-view read runs every 3 s while the user is present and backs off to 30 s after 1 min of idle input. Stands down when the layout is auto-arranged / off-grid or the shell view is unavailable |
| `DesktopIconLayout` | **Pure**: `WorkAreaRect`, `MonitorWorkArea`, `DesktopIconCell`, `DesktopIconLayoutSnapshot.Create` (monitor + anchor + column/row; refuses off-grid layouts) and `DesktopIconLayoutMap.Map` (anchor delta + live pitch) — unit tested |
| `DesktopIconView` | Documented shell view chain (`Shell.Application` → `IShellWindows.FindWindowSW(SWC_DESKTOP)` → `IShellBrowser.QueryActiveShellView` → `IFolderView`) for reading/writing desktop icon positions; no explorer memory; reports stale views instead of throwing |
| `TaskbarWatchdog` | Headless mode (`Program.Main` branches, WPF does not start): blocks on the watched process (no 500 ms poll), checks the baseline file once after it exits, and applies the baseline if the process died without a restore. Safe against PID reuse and a new instance rewriting the file |
| `RunningAppsSource` | `EnumWindows` background thread + `IsHungAppWindow`. Windows are merged on application identity: canonical exe path, AppUserModelId, or pid (transitive). A second process is not dropped; `WindowCount` counts the windows |
| `WindowCensus` | A **single** `EnumWindows` pass for all docks, 3 s, background thread. The process path stays in the cache until the pid disappears. `RunningAppsSource` and `MinimizedWindowsSource` share this snapshot |
| `MinimizedWindowsSource` | Holds the minimized subset of the `WindowCensus` table; `ForProcess(pid)` from the `Windows` cache — the "Windows" menu does **not** call `EnumWindows` on the UI thread (it locks on a hung HWND) |
| `DockItemStore` | The dock's write list: ordered, deduplicated by normalized path, a persistent fixed list (`dock.items`); `TryAdd`/`Remove`/`Move`/`Reload` + `Changed`. The list core is in the `*Core` statics → tested without touching the disk. The key is **always** the normalized path, not `Id` (in a pinned-and-running box, `Id` comes from the running application). Also owns `dock.itemOrder` (frozen left-group display order): `SetOrder`/`ReorderOnStrip` persist it, `Move` unfreezes the moved key |
| `TaskbarPinnedAppsSource` | `User Pinned\TaskBar\*.lnk` **read-only**. The order is the file name in the `Taskband\Favorites` blob; otherwise the file name. It writes neither to the folder nor to the registry |
| `DockAppsComposer` | Left: taskbar pin order, then those that exist only in `dock.items` (the same target once) — unless `dock.itemOrder` freezes a sequence: mentioned tiles in that order, unmentioned trail behind, stale keys ignored. Right: unpinned running apps. Match: full path (`\\?\` is stripped), AppUserModelId, or a resolved `.lnk`; folder pins do not merge with `explorer.exe`. A closed pin has `IsRunning` false. The same application (path / AUMID / pid) is a single box; a count badge while `WindowCount` > 1. A minimized window, or a window behind, does not become a second box |
| `DockStripBuilder` / `DockStripLayout` / `DockMagnification` / `DockPlateMetrics` | One item per row (no separator). Live strip scale is 1; plate metrics are `DockPlateMetrics` (button, gap 4, padding 10×8). The magnification math stays tested and is not applied to the window |
| `ShortcutResolver` | Resolve `.lnk` → target path / args / label (so a dropped shortcut can enter the dock list). The dynamic `.lnk` **creation** path was removed on 2026-10-04, together with `TogglePin`, which wrote a `.lnk` to the taskbar |
| `WindowActivationService` | Focus the running window; if it is already in front, `SW_MINIMIZE` on a repeated click |
| `TrayOverflowInvoker` | Peek-show the hidden tray → `TrayOverflowNative` → overflow; then hide again |
| `ShellIcon` | `IShellItemImageFactory` (DPI px) + `SHGetFileInfo` fallback; destroy the icon / bitmap |
| `AppIconService` | `ShellIcon` → WPF `ImageSource` (size is the cache key); bounded to 256 entries, oldest-first |
| `ProcessLauncherService` | `Process.Start` on a pin click |
| `FullscreenState` | `TopBarWindow` `ABN_FULLSCREENAPP` → hide/show the dock |
| `StripIntrusionPolicy` | **Pure** decision for the strip guard: no clamp without a top AppBar, when the window is already below `rcWork.Top`, entirely above the screen, or fullscreen (covers its monitor); otherwise the window moves to `rcWork.Top` — unit tested |
| `TrayFullscreenBlockPolicy` | **Pure** decision for the fullscreen exclusion that can defer a tray state blip: only a real app covering the primary monitor blocks it (`IsZoomed`/minimized/desktop excluded). The shell desktop (`Progman`, `WorkerW`, `GetShellWindow`) never blocks — it covers its monitor and is the foreground window whenever no app has focus, so counting it dropped every event-driven refresh (2026-11-27 Tailscale report) — unit tested |
| `TopBarStripGuard` | App-wide enforcement of the reserved strip (Windows has no "forbid placement" API): out-of-context `EVENT_SYSTEM_MOVESIZEEND` / `EVENT_OBJECT_SHOW` hooks post the hwnd, the deferred pass re-reads the rect and pushes a normal framed window below the bar with one `SetWindowPos` (`SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_ASYNCWINDOWPOS`); never mid-drag; fullscreen / tool / no-activate / own-process windows excluded; `QueueSweep` on startup, display/DPI change and top-bar rebuild |
| `WorkAreaChanged` | Reposition the dock after top-bar AppBar placement |
| `DockAutoHideController` | `dock.autoHide` state + edge-band poll; show/hide animation; fullscreen bridge; a stealth tray peek suppresses the edge-band show (`ShouldShowForCursor`) |
| `DockHitTest` | `ApplyInteractive` / `ApplyPassthrough` — `WS_EX_TRANSPARENT` toggle |
| `DemoPinnedApps` | The default 4 pins — the first `config.json` seed |
| `AppConfig` / `DockConfig` | JSON schema (`schemaVersion` 2) |
| `ConfigService` | Read/write JSON; `.bak` + default on a broken/incompatible schema. Also owns the first-run signal: `IsFirstRun` (no `config.json` at load) and the soft `onboardingCompleted` marker (a config written before the field existed, or a reset after corruption, counts as completed; an explicit `false` stays incomplete) |
| `AppThemePreference` | The `theme` field → `ApplicationTheme`; `Resolve()` drives wallpaper pair sync. In **system** mode it refreshes WPF-UI's cached system theme first (the cache is otherwise only updated inside the library's own apply) — without it an OS light/dark flip resolves to the stale previous theme and every "changed?" gate stays false |
| `SystemThemeWriter` / `SystemAccentWriter` / `ImmersiveColorNotify` | When Appearance sets **light** or **dark**, best-effort `HKCU\...\Themes\Personalize` (`AppsUseLightTheme`, `SystemUsesLightTheme`) + `WM_SETTINGCHANGE` (`ImmersiveColorSet`); **system** skips the registry write; silent failure; no exit restore (same policy as accent). The registry writes stay synchronous, but the **broadcast** (`SendMessageTimeout(HWND_BROADCAST)`, up to the 1 s timeout) runs on the thread pool: on the UI thread it froze the shell and re-entered our own WndProcs between the theme apply and its compensating re-assert |
| `WallpaperPair` | Pure `-light` ↔ `-dark` partner path when the sibling file exists; unpaired names (solids, `turkey-*`, brand PNGs) → no-op — unit tested |
| `WallpaperThemeSync` | Remembers hub-applied paths in `island.lastHubWallpaper`; `FollowResolvedTheme` applies the partner via `WallpaperService.TryApply` (transition + accent unchanged). **Appearance** → sync after theme change (`fromExternalWindows: false`). **`theme=system`** → sync after bars/dock refresh on `ImmersiveColorSet` (`fromExternalWindows: true`). Fixed light/dark ignores external Windows theme for wallpaper |
| `BrandPalette` | Pure: accent colour + `isDark` → tile background / pier / sea lines / sun (ADR-019) — unit tested |
| `BrandLogo` | One home for the logo geometry: `BarGlyph(logoStyle)` (one-colour top bar shape) and `DockTile(logoStyle, …, sizePx)` (themed launch tile; solid small mark at every size). Accent: fresh `GetColorizationColor` with the system accent on, else the applied `SystemAccentColor` resource |
| `AutostartService` | Startup-folder `WharfBar.lnk`; create/delete with `autostart` true/false |
| `LocalizationService` | Normalizes `config.language` (`system` \| `en` \| `tr`); `ResolveCulture` maps `system` → OS UI culture (`tr*` → `tr-TR`, else `en-US`); `Apply` sets `CurrentCulture` / `CurrentUICulture` and default thread cultures **before** the first window (beside theme). Changing language in Settings → General saves immediately and takes effect on the **next launch** (optional Quit now); there is no live UI rebuild |
| `StatusService` | Clock + network/battery; `.NET NetworkInformation` + `GetSystemPowerStatus`; clock/date formatting uses `CurrentCulture` (follows UI language) |
| `NetworkDetailsService` | Network-page "Properties" (2 s poll, while the page is open): the active adapter (Wi-Fi > Ethernet priority) → IP/gateway/DNS/MAC/link speed; live ↓/↑ Mbps from the `GetIPv4Statistics` byte delta, a counter reset or a duration of 0 → null ("—"). The pure calculation methods are unit tested |
| `SystemStatsService` | The top bar's left-cluster CPU/GPU/RAM reading (CPU/RAM every 1 s, GPU/network every 4 s, off the UI thread); `GetSystemTimes` + `GlobalMemoryStatusEx` + PDH `\GPU Engine(*)\Utilization Percentage` (`PdhAddEnglishCounterW`, independent of localization). The CPU number is the `GetSystemTimes` busy share — the same `% Processor Time` figure Task Manager's own CPU total tracks; `% Processor Utility` is frequency-weighted and is deliberately not used (on a boosting CPU it reads much higher than the busy share). The UI is not refreshed if the visible text and the network label have not changed. Sampling stops if `showSystemStats` is off. GPU engine samples are grouped onto the physical adapter by the LUID in the sample name (`ParseAdapterKey`/`GroupByAdapters`); software adapters (`DXGI_ADAPTER_FLAG_SOFTWARE` — Microsoft Basic Render Driver/WARP, `GetSoftwareAdapterLuidKeys`) are excluded: Windows counts them as a D3D adapter, but they are not a physical GPU, and Task Manager does not list them either. When `topBar.showGpuPerAdapter` is on, `GPU0 x% · GPU1 y%`; when it is off, a single total. The pure calculation methods are unit tested |
| `TrayIconService` / `NotifyIconHost` | Its own tray icon + Quit menu (`Shell_NotifyIcon`) |
| `TrayMirrorService` | Polls the tray toolbar every 4 s, filters system icons, and publishes a `TrayMirrorItem` snapshot only when it changed; icon pixels live in `TrayIconCache` (keyed by `TrayIconSignature`) and are captured inside a gated state blip (`TrayStateBlipGate`), because the parked auto-hide tray virtualizes its UIA buttons and there is no cursor-hopping hover read. A read that found the tray empty never clears a populated snapshot — only a new `Shell_TrayWnd` does. Clicks are replayed with UIA (`InvokePattern` for left/double, verified focus + Menu key for right) on the element cached with the snapshot, with one bounded repair blip when that element died; WharfBar never moves the pointer itself. A menu owner's `SetCursorPos` warp is prevented, not undone: `TrayPointerGuard` clips the cursor with `ClipCursor` (`ClipMarginPx = 6`) right before the Menu key and releases it after `ClipHoldMs = 150` ms, and a short escape watcher (`TrayCursorWarp`) still restores a pointer that lands in the tray-anchor band. Click forward (ADR-009) |
| `PowerStatus` | Battery / AC line (`GetSystemPowerStatus`) |
| `WharfBeingService` | Reads the vendored WharfBeing tracker's published `%LOCALAPPDATA%\WharfBeing\summary.json` (documented file bridge, schema v1; WharfBeing's UI is not embedded and no assembly is loaded — ADR-017 untouched) for the top-bar `wharfBeing` item, its flyout and the island `being` tab. Poll is a cheap 30 s file stamp, a full read only when the stamp changed, plus a `Process.GetProcessesByName("WharfBeing")` probe on the same tick; the pure `WharfBeingSummaryParser` decides `HasData` (schemaVersion 1 + parseable `updatedUtc` + age ≤ 24 h), `IsStale` (≥ 3 min) and normalizes numbers/top apps, never throwing. `Changed` is raised on the dispatcher; the flyout/island open calls `Refresh()`. Launch: `WharfBeingLaunchPolicy` resolves the co-located `AppContext.BaseDirectory\WharfBeing\WharfBeing.exe` (installer/portable/dev `run.bat` layout) then a sibling exe, the configured `topBar.wharfBeingPath`, an observed running-process path and standard install locations; `OpenWharfBeing()` raises a running tracker's window or starts it, `AutoStartIfEnabled()` starts it once at shell startup **minimized** (`--minimized`, soft `topBar.wharfBeingAutoStart` default on) and the tracker is deliberately not stopped on exit. `WharfBeingSnapshot`/`WharfBeingAppUsage`/`WharfBeingIslandState` live in `Models/` |

## First-run setup (onboarding)

A fresh install (no `config.json`) must not drop the user straight into the shell. `App.OnStartup`
creates the shell first and then, at `DispatcherPriority.ApplicationIdle`, opens `OnboardingWindow`
modally while `config.onboardingCompleted` is false (or `--setup` was passed). Because the shell is
already running, every step edits the **live** config and calls the app's existing apply methods, so
the real top bar, dock and desktop behind the wizard preview each choice — the window is only the
rail/header/footer shell, the wizard is not a separate preview surface.

```
App.OnStartup
  → ConfigService.LoadOrCreate()     // IsFirstRun = no config.json; an upgrade gets the marker set
  → shell (taskbar hide, top bar AppBar, docks, tray, strip guard)
  → ApplicationIdle → !onboardingCompleted || --setup
       → OnboardingWindow.ShowDialog()
            → step UserControl (fresh instance per visit): Config.Save + App.Apply*/Recreate*
            → Skip / title-bar close / final button → dialog closes
       → onboardingCompleted = true   // not when the app is shutting down mid-setup
```

The marker is a **soft** `AppConfig` field (`schemaVersion` unchanged):

- Older configs without the field count as completed on load, so an upgrade never shows setup.
- A corrupt/incompatible config that is reset to defaults also counts as completed (an existing
  user lost settings, it is not a new install).
- Quitting the app while the wizard is open leaves the field `false`, so the next launch continues
  the setup; a skip or a normal close marks it complete.
- Settings → General → **Run setup again** reopens the wizard in replay mode (final button "Done");
  `WharfBar.exe --setup` forces it for QA.

`Onboarding_*` copy lives in `Strings.resx` / `Strings.tr.resx`; the offline screenshot harness
(`.superpowers/scratch/onboarding-render`) renders every step in both themes and languages and uses
the `App.SuppressShellStartup` tooling hook to build windows without starting the shell.

## Island (ADR-010)

It is **not** a separate window: the island is **inside** the top bar, a
`Border` centered in the middle cell of the Grid; the panel is a `Popup` inside the same window.

```
TopBarWindow.xaml — root Grid (no columns; the three clusters share the same cell)
 ├─ StackPanel (left) : logo + system stats
 ├─ Border "IslandPill" (HorizontalAlignment=Center, AllowDrop) ← island
 └─ StackPanel "StatusStrip" (right) : tray mirror, clock, notification, QS, network, battery …
 (catalog v6 default: tray mirror → hidden icons → volume → brightness → network → battery →
 quick settings → clock → notifications; `media` stays in the catalog but is off by default — ADR-011)

Popup "IslandPopup" (Placement=Bottom, PlacementTarget=IslandPill, StaysOpen=True,
 AllowsTransparency=True, PopupAnimation=None)
 └─ local:IslandFlyout (hub tab strip + BodyHost: clipboard | WallpaperGalleryView | music | shelf chips | prompter reading editor | camera | color picker)
```

The island is only on the primary bar, a pill centered so the AppBar stays **30 DIP** (ADR-011).
When idle, a clipboard glyph; in `persistent` music, the cover thumbnail + the track name (no satellite, no equalizer); on a volume/brightness change, a short counter.
The multi-line panel is the same `IslandPopup` with an in-panel **hub** (`IslandFlyout`): seven tabs on the primary bar, Music-only chrome on secondary bars. Last selected tab is persisted as `island.hubTab` (soft string; no `schemaVersion` bump). Wallpaper apply is primary-bar only (`AttachWallpaper`). The rules are `IslandPresence`. Click and
file drop stay on the same control.

### Wallpaper apply + transition

```
WallpaperGalleryView click
  → WallpaperService.TryApply(path)
       → read previous desktop path (SPI get)
       → if policy + decode + WorkerW OK:
            WallpaperTransitionWindow (1×1 → SetParent(WorkerW) → fill client)
              → crossfade previous → next behind icons
              → on complete: DesktopWallpaper.TrySet (SPI)
         else: DesktopWallpaper.TrySet immediately
       → if island.wallpaperAccent: WallpaperAccentApplier (WharfBar + best-effort system accent; not SPI)
```

SPI remains the only **wallpaper** apply path. Decode/WorkerW failure → instant SPI. A concurrent apply cancels the prior overlay. Accent sync is a post-success side effect; it does not run on exit restore.

### Theme ↔ Windows + hub wallpaper pairs

Design detail: [`05-theme-windows-wallpaper.md`](05-theme-windows-wallpaper.md).

```
Appearance theme change (light | dark)
  → config.theme + AppThemePreference.Mode
  → ThemeTransition.Run: capture every shell window (top bars, docks, Settings/Onboarding/Gallery)
       → ThemeApplyGuard.Apply (only ApplicationThemeManager.Apply entry point; MainWindow detached)
       → SystemThemeWriter.TryApplyAsync (HKCU Personalize + off-thread ImmersiveColorNotify)
       → optional system accent → Config.Save → App.ApplyThemeChanges (all surfaces re-assert)
       → fade the captured frames out (180 ms; instant when client-area animation is off)
  → after the fade: App.FollowWallpaperTheme(fromExternalWindows: false)

Appearance theme = system
  → no SystemThemeWriter; any shell window's WM_THEMECHANGED / WM_SETTINGCHANGE(ImmersiveColorSet)
    handler (or AppThemeWatcher) only *schedules* ThemeCoordinator.TryScheduleSystemThemeChange —
    never applies inside the WndProc (the broadcast is synchronous and the sender waits)
  → the scheduled switch refreshes WPF-UI's cached system theme, then runs the same crossfaded
    ThemeTransition and re-asserts every surface
  → after the fade: App.FollowWallpaperTheme(fromExternalWindows: true)

Hub WallpaperGalleryView click
  → WallpaperService.TryApply → HubApplied → WallpaperThemeSync.Remember(full path)
  → if resolved theme differs from current `-light`/`-dark` variant and sibling exists:
       FollowResolvedTheme may apply partner (same transition/accent rules)
```

The top bar's background is an invariant, not a side effect: `ThemeApplyGuard` keeps WPF-UI from
repainting the main window at all, the bar re-asserts the configured mode on every library theme
apply (`ApplicationThemeManager.Changed`), and
`TopBarWindow.OnBackgroundValueChanged` watches `Window.Background` itself — any foreign fill (opaque
`#FAFAFA`/`#202020`, a tinted plate, a stale Mica attribute) is corrected in the same frame, so the
mode the user picked always wins. Details: [`04-gotchas.md`](04-gotchas.md).

Gallery UI still shows separate light and dark thumbnails; pairing is backend-only.

### New files and their jobs

| File | Job |
|-------|-------|
| `Native/ClipboardNative.cs` | Documented clipboard P/Invokes: `OpenClipboard`/`CloseClipboard`, `GetClipboardData`, `SetClipboardData`, `EmptyClipboard`, `IsClipboardFormatAvailable`, `RegisterClipboardFormatW`, `GlobalAlloc`/`GlobalLock`/`GlobalUnlock`/`GlobalFree`/`GlobalSize`, `Add`/`RemoveClipboardFormatListener`, `GetClipboardOwner` + `GetWindowThreadProcessId`. `TryReadText` reads the opt-out flag **fail-closed**; `TryWriteText` writes the text as UTF-16 **and** writes the opt-out along with it; `GetOwnerProcessName` returns the source application name |
| `Models/IslandEntry.cs` | `internal enum IslandEntryKind { Text, File }` + `internal sealed record IslandEntry(long Id, IslandEntryKind Kind, string Text, string? FilePath, DateTime CapturedAtUtc, string? SourceApp)` — the record of the single unified timeline |
| `Services/IslandPruner.cs` | **Pure** core (no Win32 and no file system → fully tested): `ShouldCapture`, `Prepend` (consecutive identical → move up), `Prune` (day + `MaxItems`, no day limit in session mode), `Matches`, `FormatPreview`, `FormatRelativeTime`, `BuildDropFileName` |
| `Services/IslandPresence.cs` | Pill face, music-panel duration, HUD priority (no WPF). `TitleMaxWidth` is the narrow-monitor cap |
| `Services/IslandStore.cs` | A separate persistence file: `island.json` (tmp + `File.Replace`), the `Drop` folder; a single `_ioGate` lock; `.bak` / `.bak.1`; a 64 MB size cap; one corrupt field does not drop the whole history; **does not sort** (order is the consumer's job) |
| `Services/ClipboardMessageWindow.cs` | Message-only `HwndSource` (`ParentWindow = -3`, the existing `MonitorMessageWindow` pattern); `WM_CLIPBOARDUPDATE` raises `ClipboardChanged` on the UI thread |
| `Services/IslandService.cs` | Lifecycle + orchestration: the STA read thread, `Entries`/`Latest`, `ApplyConfig`, `AddDroppedFiles`, `PutBack`, `OpenShelfFile` (guarded by `CanOpenShelfFile`), `PutOnClipboard` (picker copy; separate writer twin of `PutBack`), `TryLastClipboardText` (prompter `Paste from clipboard`; read-only newest-text pick), `Remove`, `Clear`, `DeleteDroppedFiles`, `Changed`/`EntryAdded`, `Dispose` |
| `Views/IslandFlyout.xaml(.cs)` | Hub panel: tab strip + seven bodies; `Attach(service)` for clipboard while open; `AttachWallpaper` on primary only; `PresentHub` / `HubTabChanged` (user tab click → config save); shelf chips (context menu + OLE drag-out), the prompter reading body (`PrompterMotion` + playback pin), the camera body (`CameraMirrorRequested` — event only, the window applies), and the picker body (`ScreenPickerRequested`, `ShowPickerCopyFeedback`) |
| `Views/WallpaperGalleryView.xaml(.cs)` | Wallpaper hub body; `Attach(WallpaperService)`; bundled pack under `Wallpapers/` (abstract/scenic pairs, solids, Turkey city photos, brand marks — see that folder’s README; copy-to-output beside the exe) |
| `Services/WallpaperCatalog.cs` | Lists image files from bundled + user directories |
| `Services/WallpaperService.cs` | Apply guard + SPI delegate |
| `Native/DesktopWallpaper.cs` | `SPI_SETDESKWALLPAPER` / `SPI_GETDESKWALLPAPER` |
| `Native/WindowEventHook.cs` | Out-of-context `SetWinEventHook` (`EVENT_SYSTEM_MOVESIZEEND`, `EVENT_OBJECT_SHOW`); documented WinEvents, nothing injected |
| `Services/StripIntrusionPolicy.cs` | **Pure** strip-intrusion decision (physical-pixel rects): clamp target y or no-op — unit tested |
| `Services/TopBarStripGuard.cs` | App-wide strip guard: hook → deferred rect check → one async `SetWindowPos` push; coalesced sweep |
| `Services/IslandHub.cs` | Tab enum + config normalization + open-pill glyph/name mapping |
| `Native/ScreenBitBlt.cs` | GDI capture (`BitBlt` + `GetDIBits`, top-down BGRA): `TryCapture` / `TryCaptureRect`; no `GetPixel` |
| `Views/ColorPickerWindow.xaml(.cs)` | Screen color picker overlay: fullscreen monitor topmost, cursor-centred loupe + HEX/hint card, `Settled`/`Cancelled`; a frozen BitBlt frame is captured before the dim mask shows; Esc cancels through a temporary global `VK_ESCAPE` hotkey (keyboard focus is the fallback) |
| `Services/ColorPickerLayout.cs` | Pure placement: loupe centred on the cursor, info card below (flipped above near the bottom; both clamped inside the monitor) — unit tested |
| `Services/ScreenSampler.cs` / `ColorMath.cs` / `IslandPickedColors.cs` | Sampling (frozen-frame 13×13 loupe crop, centre-pixel pick — up to 6 px off the cursor at a frame edge; live-box `TrySample` fallback when there is no frozen frame) + pure formatting + session-scoped recent-colors store |
| `Views/Pages/IslandPage.xaml(.cs)` | Settings page: visibility, persistence, days/limit, wallpaper transition ComboBox + **Follow Windows animation** + **Match accent to wallpaper** toggles, maintenance actions; island service fields need `Config.Save` **+** `IslandService.ApplyConfig` where applicable |

### Clipboard reading on the STA thread

`OpenClipboard` can block; if it is done on the UI thread, the whole bar freezes. `System.Windows.Clipboard`
is **not used** in the store (it is bound to the UI thread). Flow:

1. `WM_CLIPBOARDUPDATE` arrives on the UI thread (`ClipboardMessageWindow`).
2. The work is queued onto `IslandService`'s **separate STA dispatcher thread** (`Dispatcher.Run`,
 `ApartmentState.STA`, `WharfBar.Island`). The signal is shared via `volatile Dispatcher?` and
 readiness is waited on for 1 s; if it is late, the capture is **silently skipped but
 logged** (so it does not stay invisible).
3. If it is locked, wait briefly 3 × 40 ms and retry; if it still will not open, the event is **silently
 dropped**. A retry is never done on the UI thread.
4. The result returns to the UI thread with `BeginInvoke`: adding the entry, pruning, and `Changed` happen **on the UI**
 (the single timeline is UI-only). File copy/delete is on the STA as well.

### A separate persistence file

History is **not written** to `config.json`: `ConfigService.Save` rewrites the whole file on the UI
thread on every call, while clipboard changes are high-frequency. Instead:

| Path | Content |
|-----|--------|
| `%AppData%\WharfBar\island.json` | Entry metadata (`version` + `entries`); 750 ms debounce, atomic replacement |
| `%AppData%\WharfBar\Drop\` | Copies of dropped files (the original is not touched) |

While `island.persistence = "session"`, **metadata** is never written (`Commit` calls `ScheduleSave` only in persistent
mode) and `island.json` is not read; `Drop` copies of dropped files
are written to disk regardless of the mode. A file-write error is not shown to the user; the in-memory
list keeps working and is retried on the next change. File **content** does not enter the on-disk metadata.

### Scope

v1: only the primary monitor's bar (the same limit as `trayMirror` — the service is a single instance in `TopBarEngine`,
`AttachIsland` is called only on the primary). When `Enabled=false` the pill is not drawn,
the listener is not set up, and `island.json` is not read; existing entries are left without touching the disk.
`Clear` does **not** delete file copies (deliberate); only `DeleteDroppedFiles` deletes them, and that
action scans the `Drop` folder so it also covers orphans.

### Redesign and color mode (ADR-018)

- **Decision:** the tint is optional and user-selectable (`island.colorMode`); the default is `album` (tints from the cover while music plays; neutral otherwise).
- **Deferred (not built):** progress bar that thickens on hover; pill-shaped search box with icon; large-icon empty state; image row type with type badge; restyled meter and satellites; play-button focus visual.
- **Join:** the island `Popup` is `AllowsTransparency` (its own layered window, allowed; the Mica ban applies to the bar window only), so the panel is one **silhouette** (`IslandSilhouette`, pure geometry): 24 DIP corners and 10 DIP concave fillets that flare up beside the pill, a drop shadow, and a top-lit gradient rim (tinted when a color is active). The popup child is padded 24 DIP for the shadow; `VerticalOffset` is -12. Near a screen edge WPF may nudge the popup up to 24 DIP, drifting the join. Manual check: the transparent strip over the pill must not swallow pill clicks.
- **Pin:** no pin action on clipboard rows (`IslandService` has no pin support).
- **Code:** `Services/IslandPalette` (pure: `Dominant` — saturation²/mid-brightness weighted with a vibrant-average fallback for gray/dark covers, `Luminance`, `Lightness`, `Saturation`, `Blend`, `ClampLuminance`, `Tint` — the cover's HSL lightness is remapped into a readable 0.36–0.72 window; the accent is only the no-cover/no-music fallback; plus the tint-strength constants `PanelTintTopAlpha` 0x20 / `PanelTintJoinAlpha` 0x28 / `PanelTintHeaderAlpha` 0x32 / `PanelTintBodyAlpha` 0x60 / `PanelTintBottomAlpha` 0x8A / `PanelTintDeepShade` 0.16, `PillTintAmount` 0x1E and `PillTintHoverAmount` 0x36 for the closed capsule, `CompositeOver` for the tinted-surface composite and `ReadableForeground` — luminance threshold 0.5 → white or `#121212` glyph) + `Views/IslandTintSource` (32×32 `TransformedBitmap` copy, cached by bitmap reference, UI thread) → `IslandFlyout.ApplyTint` (silhouette-clipped gradient tint layer + rim + cover bloom + seek fill + play/pause circle; the old BodyHost-clipped `AmbientGlow` radial is gone). The gradient box starts at the fillet tips and its tint begins at the join alpha, so the pill join, the fillets and the tab strip are washed with the album color instead of staying neutral; the top bar fills the joined pill with the **same** composite (`FlyoutSurface.CreateTinted` at `IslandFlyout.JoinTintAmount`) so the join has no color step. The joined pill's 1 DIP stroke uses the panel rim's top color (`IslandFlyout.JoinRimColor` → `TopBarWindow.ApplyIslandJoinRim`, re-applied on `SurfaceTintChanged`) so the fillet arc and the pill side share one continuous edge; while the panel is closed the capsule keeps a subtle tint over the bar's own capsule fill (`TopBarWindow.UpdateClosedIslandPillFill`, `CreateTintedOver`) — the indicator follows the album. The pill tooltip is suppressed while the panel is open so it cannot float over the tab strip. The play/pause circle takes the tint (hover lifted 14 % toward white) and its glyph switches between white and near-black from the fill luminance; the ring pulse takes the same hue; with no tint the accent brush and its hover state stay exactly as before. The pill otherwise only owns cover/thumb/glyph chrome (`TopBarWindow.ApplyIslandContentChrome`). `IslandTintTests` asserts the contrast budget of the alpha ladder. Motion numbers are in `Services/IslandMotion` (pure; `Gate` zeroes them when `ClientAreaAnimation` is off). `WallpaperAccent` keeps its own saturation gate so a gray wallpaper does not repaint the Windows accent.

### Island widgets phase 1 — shelf + screen color picker (ADR-010 addendum)

- **Decision:** the hub grows two more tabs on the primary bar: **Shelf** (`shelf`, the existing
  dropped-file timeline rendered as chips) and **Color** (`colorpicker`, a screen color picker).
  Soft fields: `island.hubTab` accepts `shelf` / `colorpicker`, and two new soft bools
  `island.shelfTab` / `island.colorpickerTab` (default **`true`**) gate the tabs; `schemaVersion` stays **2**.
- **Tab resolve (`TopBarWindow.Island.ResolveHubTab`):** on the primary bar, when the latest pill face
  is the **Drop** face and the shelf tab is on, the panel opens on the **Shelf** tab (the user just
  dropped files, they want to see them). Otherwise the saved tab goes through `IslandHub.Resolve`
  (unknown → Clipboard; Music saved without an SMTC session → Clipboard, unchanged), and afterwards
  a `Shelf`/`Prompter`/`Camera`/`ColorPicker` resolve whose config flag is off falls back to **Clipboard**. All four
  flag-arms live in `ResolveHubTab`; secondary bars keep Music only.
- **Shelf tab:** each dropped entry is a chip — a 3-letter extension badge + the file name.
  Chip context menu: **`Open with app`** (guarded by `IslandService.CanOpenShelfFile` →
  `OpenShelfFile`; the `Drop`-prefix and device-namespace guards unchanged) and **`Remove from list`**.
  Panel footer **`Empty shelf`** → `DeleteDroppedFiles` (the same `Drop`-folder orphan scan).
  The chip is also a drag **source**: a real OLE drag-out (`DragDrop.DoDragDrop`,
  `DataFormats.FileDrop`, the file path) drops a copy into Explorer/folder windows.
- **Color picker tab:** session-scoped recent colors (`IslandPickedColors`, top 8, pure `Pushed`
  — no disk, never enters `island.json`). **`Screen picker`** closes the island panel first and
  opens `ColorPickerWindow`: a transparent topmost covering the primary **monitor**
  (`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`, `ShowActivated=false`, `Dwm.SetSystemBackdrop(None)` —
  no Mica on a layered window). A frozen `BitBlt` frame of the monitor is captured **before**
  the dim mask shows and every sample comes from that frame (sampling after the mask sits down
  returns darkened colors — see `docs/04-gotchas.md`). Pick → `ColorMath.ToHex` → `IslandService.PutOnClipboard`
  (a dedicated clipboard **write** twin on the STA thread; `TryWriteText` marks its own record with
  `CanIncludeInClipboardHistory=0`, so the pick never enters Win+V history — paste flow is `Ctrl+V`);
  the hub comes back after the overlay closes and lights a ✓/✗ copy feedback in the Color body
  (the overlay closes on feedback after 900 ms success / 1.6 s failure, with a 3 s failsafe).
- **Motion:** the pill→panel morph gets a ratio-driven duration — `IslandMotion.MorphOpenMs` /
  `MorphCloseMs` lerp **230→170 ms** (open) and **150→110 ms** (close) as the pill/panel width
  ratio rises (clamped 0.18–1); easing is `BackEase(0.28)` on open / `CubicEase` on close and is
  applied to the **scale axis only** (`MorphEase` — a fade must not overshoot). The general chip
  flyout constants became `ChipFlyoutOpenMs` 230 / `ChipFlyoutCloseMs` 150. Everything stays
  `RenderTransform`-based on the inner panel surface (`IslandHost.PanelSurface`) and is zeroed by
  `ClientAreaAnimation` (reduced motion).

### Island prompter reading tab (ADR-010 addendum, phase 2)

- **Decision:** the hub grows a sixth primary-bar tab, **Prompter** (`prompter`): a reading
  auto-scroll view. Soft field `island.prompterTab` (default **`true`**) gates the tab;
  `schemaVersion` stays **2**. Primary bar only (config flag + `_primarySurface` — the phase 1
  Shelf/Color clone); secondary bars keep Music only.
- **Tab order / resolve:** the enum order is Clipboard → Wallpaper → Music → Shelf → Prompter →
  Camera → ColorPicker (phase 3 inserts Camera after Prompter, before ColorPicker).
  `IslandHub.Resolve` is unchanged (unknown → Clipboard; Music saved without an SMTC
  session → Clipboard), and `ResolveHubTab` gains a third flag-arm: a saved `prompter` tab whose
  config flag is off falls back to **Clipboard**. (Phase 3 adds a fourth arm: a saved `camera`
  tab with `island.cameraTab` off also falls back to **Clipboard**.)
- **Body + playback:** a multiline reading editor over a control bar — play/pause toggle (label
  swap `Play`/`Pause`), speed slider 0.5–3.0 (tick 0.1, live `1.0×` label), `Back to start`,
  `.txt` load (`OpenFileDialog`, `.txt` filter), and `Paste from clipboard` → the additive read-only
  `IslandService.TryLastClipboardText` (the newest text record of the island history; gentle
  no-op when empty — no clipboard read). Playing locks the editor read-only, bumps the font to
  17 DIP and auto-scrolls its inner `ScrollViewer` on a 16 ms `DispatcherTimer`; reaching the
  bottom returns to Editing and unpins; manual vertical drag never pauses. Play is gated by the
  pure `CanStartPlayback`: with nothing to scroll below the current offset the request returns to
  Editing, and the button side of the same decision disables the toggle with a reason tooltip
  (`Nothing to scroll…` / `Scroll is at the bottom…`) — short text and end-of-reading are spoken
  dead ends, not silent ones (refresh rides `ScrollChanged`, deferred at tab open). The math is
  `PrompterMotion` (pure: `BaseSpeedDip` 66 px/s @1×, `ReadingFontDip` 17, `Toggle`,
  `ClampMultiplier` 0.5–3.0, `SpeedDipPerSec`, `UpdateOffset`, `ClampOffset`,
  `EndEpsilonDip 0.25`, `CanStartPlayback`); see
  `docs/04-gotchas.md` for the sharp edges (playback pin vs. auto-close;
  `ClientAreaAnimation=false` keeps the speed at 0; the enable check measures with the
  editing font).
- **Playback pin (deliberate):** while Playing, the auto-close funnel is guarded at the
  `SyncIslandPopup` `Panel == None` branch — a hover-out duration or a transient-hold expiry no
  longer closes the panel. An explicit close (the pill click) always wins via a one-shot marker;
  unpinning runs a catch-up sync, and the subscription is torn down in `DetachIsland`.

### Island camera tab (ADR-010 addendum, phase 3)

- **Decision:** the hub grows a seventh primary-bar tab, **Camera** (`camera`), between Prompter
  and ColorPicker: a live preview of the running camera mirror plus a display-only microphone
  read. Soft field `island.cameraTab` (default **`true`**) gates the tab; `schemaVersion` stays
  **2**. Primary bar only (config flag + `_primarySurface` — the Shelf/Prompter/Color clone);
  secondary bars keep Music only.
- **Tab order / resolve:** the enum order becomes Clipboard → Wallpaper → Music → Shelf →
  Prompter → Camera → ColorPicker, and `ResolveHubTab` gains a fourth flag-arm: a saved
  `camera` tab with `island.cameraTab` off falls back to **Clipboard** (`IslandHub.Resolve`
  unchanged: unknown → Clipboard; Music saved without an SMTC session → Clipboard).
- **Body:** a rounded preview — `CameraPreviewHost` (`Height=180`, corner clip rebuilt from the
  live size on `SizeChanged`, 14 DIP, the MusicCover clip pattern) around
  `CameraPreviewImage` (`Stretch=Uniform`); when closed, a placeholder glyph + status instead of
  a picture. Below: a **Camera** row with `CameraToggleButton` (on/off) and a **Microphone** row
  that is display-only (no control, no write).
- **Status mapping:** `CameraMirrorHost.Preview == null` → `Closed`; `preview.Status == "Camera"`
  → `Active`; anything else shows verbatim (e.g. `No camera`). Microphone:
  `AudioEndpointVolume.TryGetCaptureMute` true + not muted → `Active`; true + muted → `Muted`;
  a failed read (no capture device) → `Unknown`. The body reads both at `PresentHub` and then
  on a 2000 ms `DispatcherTimer` (started only while the camera body is visible; the
  `CameraMirrorHost.Updated` subscription rides the same lifecycle and is torn down on tab
  switch and on the panel-close paths).
- **On/off path:** the toggle only raises the `CameraMirrorRequested` event — the body never
  calls `Apply` itself. The window handler `OnIslandCameraMirrorRequested` does
  `PluginCatalog.SetEnabled(_config.Current, PluginCatalog.CameraMirror, enable)` +
  `CameraMirrorHost.Apply(_config.Current.Island.CameraMirror)` + `_config.Save(_config.Current)` —
  the same three steps the widget gallery toggle (Settings > Widgets) applies; both write the
  same `island.cameraMirror` bool. The pill face and the body refresh through the pre-existing
  `CameraMirrorHost.Updated` pipeline. `CameraMirrorHost` stays the **single capture owner**
  (`Apply(bool)` is the only start/stop path); see `docs/04-gotchas.md` for the mic-read sharp
  edges (read-only capture dataflow; `Updated` can fire from a background thread).

## Brand logo and logo style (ADR-019)

- **Decision:** WharfBar shows its own "Dusk" mark (solid pier to the horizon + low sun; no plank gaps, no sea lines; source SVGs in `docs/brand/logo/`) by default. `logoStyle` = `windows` brings back the Windows logo. One setting covers the top bar and the dock on every monitor.
- **Top bar:** always one colour (`TextFillColorPrimaryBrush`), the solid small mark or four panes, 18 DIP box. Replaces the old drawn Windows logo; the menu and the 30 DIP bar are unchanged.
- **Dock:** the Launchpad tile becomes a rounded brand tile at the normal icon size; click and menu unchanged. Themed colours (`BrandPalette.For(accent, isDark)`), with accent → HSL `(h, s, l)`:

| Role | Dark | Light |
|------|------|-------|
| tile background | `hsl(h, min(s,0.45), 0.17)` | `hsl(h, min(s,0.40), 0.94)` |
| pier (and Windows panes) | `hsl(h, min(s,0.35), 0.94)` | `hsl(h, min(s,0.55), 0.20)` |
| sea lines | `hsl(h, min(s,0.50), 0.38)` | `hsl(h, min(s,0.40), 0.72)` |
| sun | `#F2B66B` | `#E59A45` |

  Rounded to the nearest byte; a grey accent has `h = 0`, `s = 0`. `#0078D4` → dark `#182E3F` / `#EAF0F5` / `#306791`, light `#EAF1F6` / `#17374F` / `#9BBBD4` (`BrandPaletteTests`).
- **Geometry:** WPF vector geometry only (no SVG library, no new package), 128 grid, frozen; tiles are cached `DrawingImage`s keyed by style and palette. The WharfBar mark is the small solid pier + sun at every size (plank gaps and sea lines were dropped for clarity at dock scale).
- **App identity:** `ApplicationIcon` = `Assets/WharfBar.ico` (multi-size dusk tile); Settings title bar, About, and window chrome use `Assets/WharfBar.png`. Tray falls back to the exe icon via `SHGetFileInfo`. Rebuild rasters with `python tools/render-app-icon.py`.
- **Live update:** no timer. The dock's existing theme messages (`WM_THEMECHANGED`, `WM_SYSCOLORCHANGE`, `WM_DWMCOLORIZATIONCOLORCHANGED`, `WM_SETTINGCHANGE("ImmersiveColorSet")`) re-apply the surface and then swap the launch cell's glyph. Settings → Appearance (logo, theme, accent) calls `App.ApplyLogoChanges`. With the system accent on, the tile reads `ApplicationAccentColorManager.GetColorizationColor()` fresh; other WPF-UI accent brushes still update only when `ApplySystemAccent` runs.

## Windows key opens the Launchpad (ADR-020)

- **Decision:** a bare Windows key tap opens (and closes) the Launchpad on the primary monitor; every `Win+<key>` shortcut keeps its Windows meaning, and the Start menu does not open for the tap.
- **Why a hook:** the shell owns the Win-key hotkey — `RegisterHotKey(hwnd, id, MOD_WIN, 0)` comes back `ERROR_HOTKEY_ALREADY_REGISTERED` (1409) — so the app cannot claim it through the documented hotkey API. A `WH_KEYBOARD_LL` hook is the remaining public path.
- **How:** both physical Win key events are swallowed, so the shell's hotkey state never arms. The first non-Win key pressed while Win is held makes the hook synthesize the Win key-down (`SendInput`) and pass the physical key; on the Win key-up the hook blocks the physical event and synthesizes the key-up. Injected Win keys (the dock Task View tile, the `Win+B/N/P` helpers) pass untouched, so the app does not fight itself.
- **Rejected:** blocking only the key-up (the OS key state stays down and the next key becomes `Win+<key>`); `RegisterHotKey` (owned by the shell); IAT-hooking the shell's `twinui` hotkey registration (Open-Shell's approach — far too invasive for a user-space shell).
- **Failure:** a refused hook install (restricted launch, security software) is only a debug log — the app runs normally without the Windows-key shortcut. Verification notes: `docs/04-gotchas.md`.

## Window model

```
┌─────────────────────────────────────┐
│ TopBarWindow (AppBar, ABE_TOP) │ ← work area reserved
├─────────────────────────────────────┤
│ │
│ Desktop / apps │
│ │
├─────────────────────────────────────┤
│ DockWindow (Topmost overlay) │ ← usually no AppBar
└─────────────────────────────────────┘
```


## Lifecycle

Implemented (Phase 1–9):

1. `App.OnStartup` → `SingleInstanceGuard.TryAcquire`; if the mutex cannot be acquired, `Shutdown`
2. `ConfigService.LoadOrCreate` → `%AppData%/WharfBar/config.json`; `LocalizationService.Apply(config.Language)` then `AppThemePreference` is applied
3. `AutostartService.Apply(config.Autostart)` — syncs the Startup-folder shortcut
4. `TaskbarVisibilityService.CaptureAndHide` — if a stale watchdog file exists, the tray is shown first
 (self-heal); `ABM_GETSTATE` + `Shell_TrayWnd` visibility baseline; the baseline is written to the watchdog
 file; then hide with `ShowWindow(SW_HIDE)` and spawn the `--taskbar-watchdog` child process
5. `TopBarWindow.Show` — AppBar + left Windows menu + `StatusService` / overflow
6. `DockWindow.Show(config)` — overlay; `TaskbarPinnedAppsSource` (read-only) + `DockItemStore` + `RunningAppsSource` + `MinimizedWindowsSource`
 → `DockAppsComposer` (pins on the left, including closed ones; unpinned running apps on the right); no AppBar registration
7. `TrayIconService` — its own tray icon + Quit menu
8. `OnSourceInitialized` (TopBar) → `HwndSource.AddHook`; `RegisterWindowMessage("TaskbarCreated")`;
 create the `AppBar` (`ABE_TOP`, callback message `WharfBarAppBarMessage`); the status strip is bound;
 the media service is set up: `new MediaSessionService` → `Changed`/`SessionsChanged` subscriptions →
 `MediaHost.Attach(_media)` → `_ = _media.InitializeAsync` (ADR-008)
9. `OnSourceInitialized` (Dock) → hook; `WindowAppearance`; `DockHitTest.ApplyInteractive`;
 `FullscreenState` / `WorkAreaChanged` subscriptions; the three sources + the composer are set up; the first
 `RebuildStrip`; placement
10. Exit paths are wired → `ABM_NEW` → placement is applied → `WorkAreaChanged.Notify`
11. Exit: `DisposeOwnedServices` (service subscriptions are released; `_media.Dispose`) →
 **taskbar restore** (`TaskbarVisibilityService.Restore`) → tray dispose → close the dock
 → `ABM_REMOVE` (idempotent; `ReleaseShellState` order: restore first, then remove).
 The single-instance mutex is released **last** in `OnExit`, after the restore wait, so
 `WharfBar.exe --quit` — the installer/uninstaller path — returns only once the taskbar and every
 AppBar are restored.

### Placement math (physical pixels)

WPF's DIP-based `Left/Top/Width/Height` properties are **not used** — they assume the primary
monitor's scale. Instead:

1. `GetDpiForWindow(hwnd)` → the current monitor's DPI (96 if it returns 0)
2. `dip * dpi / 96` → bar height in pixels
3. `MonitorFromWindow(MONITOR_DEFAULTTOPRIMARY)` + `GetMonitorInfo` → primary monitor bounds
4. `ABM_QUERYPOS` → the edge the shell approved; the opposite edge is written back so that it preserves the height
5. `ABM_SETPOS` → move to the approved rect with `SetWindowPos`

### The `ABM_REMOVE` guarantee

`AppBar.Remove` is guarded with `Interlocked.Exchange`: only the first call reaches the shell, so
binding it to more than one path is safe. The wired paths:

| Path | Scenario it covers |
|-----|-------------------|
| `Window.OnClosing` | Normal close |
| `Application.Exit` | Exit via `Shutdown` |
| `Application.SessionEnding` | Logoff / restart |
| `AppDomain.ProcessExit` | Process end without a window |
| `DispatcherUnhandledException` | Unhandled error on the UI thread |
| `AppDomain.UnhandledException` | Unhandled error on other threads |

After `Remove`, `Register` is rejected; this stops a late `TaskbarCreated`
message that arrives during shutdown from re-registering the AppBar.

### Multi-monitor parity (what is per monitor, what is primary only)

Every enabled monitor gets its **own** `TopBarWindow` (AppBar, `ABE_TOP`) and its own `DockWindow`
(overlay + `DockWorkAreaReservation` while auto-hide is off). `MonitorManager` reconciles that window
set against the live monitors × `config.monitors` (`topBar` / `dock` per entry); a newly seen
non-primary display defaults to **both off** (`MonitorIdentityMatcher.Resolve`). All bars share one
`TopBarEngine` (status, volume, media, quick settings, stats).

| Surface | Per monitor | Primary only |
|--------|-------------|--------------|
| Top bar window + its AppBar reservation | ✓ | |
| Bar background mode/tint | ✓ | wallpaper-driven contrast (the wallpaper analysis is primary-only) |
| Dock plate, magnification, auto-hide, work-area reservation | ✓ | |
| Status strip items (clock, volume, brightness, media, quick settings, notifications, stats) | ✓ | |
| Tray mirror (`trayMirror`) | | ✓ (ADR-009): a secondary bar keeps the tray slot collapsed and its `trayOverflow` button opens the native `Win+B` overflow |
| Island: music presence/pill | ✓ | ✓ for clipboard history, file drop, the hub, wallpaper apply, shelf, prompter and camera (`TopBarWindow.Island` guards on `Monitor.IsPrimary`) |
| Quick settings / media / brightness flyouts | ✓ (they open from the bar that was clicked) | |
| Logo menu | ✓ (the bar's own menu) | |
| Launchpad | | ✓ (`Display.GetPrimaryMonitorBounds`) |
| Veil overlay, color picker | | ✓ (primary-monitor rect) |
| Taskbar hide + bottom work-area release | | ✓ (the Windows taskbar is one primary-monitor AppBar) |
| Desktop icon layout guard | ✓ (per-monitor projection) | |
| Notification-area icon + Quit | | ✓ (one process) |

Display changes: `WM_DISPLAYCHANGE` → `MonitorManager.Refresh` + `Reconcile` +
`RepointWindowsToLiveMonitors`. Windows capture `MonitorInfo` at construction, and placement, the
dock's AppBar reservation and the per-monitor window filter (`DockMonitorWindowFilter`) read that
copy — `MonitorWindowSync.ShouldRepoint` decides when the live entry (resolution, arrangement, DPI,
primary flag) has to replace it, then the window re-applies its placement. Per-window DPI comes from
`WM_DPICHANGED` / `GetDpiForWindow`; the strip guard re-sweeps after a display/DPI change.

Per-monitor regression checklist (needs a second display; run with `run.bat`):

- [ ] Plug in the second display: a bar appears there (when its `monitors[].topBar` is on) and reserves
  its own top edge; no second island clipboard chrome and no second tray mirror
- [ ] Enable the dock on the second display: the plate sits on that monitor's bottom edge, maximized
  windows and desktop icons on that monitor stop above it
- [ ] Change the second display's resolution or arrangement while both bars are up: the bar and dock
  follow immediately (no restart) and the dock reservation covers the new strip
- [ ] Different scale per display (e.g. 100 % / 150 %): bar height and dock icon size stay correct on
  both; drag a window across the boundary and back
- [ ] Unplug the second display: its bar/dock close, the primary work area returns, no stale strip
- [ ] Change which display is primary: `MainWindow` ownership and the theme/background behavior follow
  the new primary bar
- [ ] Explorer restart with two bars: both re-register (`TaskbarCreated`), no duplicate strip

### Message handling (`TopBarWindow.WndProc`)

| Message | Behavior |
|-------|----------|
| `ABN_POSCHANGED`, `ABN_STATECHANGE` | Queue placement with `Dispatcher.BeginInvoke`; `ABM_SETPOS` only when the QUERYPOS result has changed (deadlock / wait cursor if `SHAppBarMessage` runs inside explorer's `SendMessage`) |
| `ABN_FULLSCREENAPP` | `HWND_BOTTOM` while a fullscreen application is present, `HWND_TOPMOST` when it ends; `FullscreenState.Instance.Set` |
| `ABN_WINDOWARRANGE` | No handling in v1 |
| `TaskbarCreated` | `ABM_NEW` again (explorer restarted) + placement + `TaskbarVisibilityService.ReapplyHide` |
| `WM_DPICHANGED`, `WM_DISPLAYCHANGE` | Re-apply placement with `Dispatcher.BeginInvoke` |
| `WM_WINDOWPOSCHANGED` | `ABM_WINDOWPOSCHANGED` (skipped during our own move) |
| `WM_WINDOWPOSCHANGING` | Clamp to the approved AppBar rect (phantom work-area push; a bar under the bar) |
| `WM_ACTIVATE` | `ABM_ACTIVATE` |

## Config schema (`schemaVersion` 2)

Location: `%AppData%/WharfBar/config.json` 
Implementation: `Models/AppConfig.cs` + `Services/ConfigService.cs` (camelCase JSON, indented).

```json
{
 "schemaVersion": 2,
 "theme": "system",
 "language": "system",
 "logoStyle": "wharfbar",
 "autostart": true,
 "dock": {
 "autoHide": true,
 "iconSize": 24,
 "backgroundMode": "mica",
 "tintOpacity": 40,
 "position": "bottom-center",
 "showRunningApps": true,
 "items": [
 { "path": "C:\\\\...\\\\app.exe", "args": "", "label": "App" }
 ]
 },
 "topBar": {
 "backgroundMode": "tint",
 "tintOpacity": 40,
 "showSystemStats": true,
 "showGpuPerAdapter": true,
 "statusCatalogVersion": 7,
 "statusItems": [
 "trayMirror",
 "trayOverflow",
 "volume",
 "brightness",
 "network",
 "wharfBeing",
 "battery",
 "controlCenter",
 "dateTime",
 "notifications"
 ],
 "wharfBeingPath": ""
 },
 "veil": {
 "enabled": false,
 "color": "#4a90d9",
 "opacity": 40,
 "hotKey": "Ctrl+F11"
 },
 "island": {
 "enabled": true,
 "persistence": "session",
 "retentionDays": 30,
 "maxItems": 200,
 "musicPresence": "persistent",
 "bluetoothNotice": true,
 "cameraMirror": false,
 "hubTab": "clipboard",
 "shelfTab": true,
 "colorpickerTab": true,
 "prompterTab": true,
 "cameraTab": true,
 "wallpaperTransition": "blurFade",
 "wallpaperRespectSystemAnimation": true,
 "wallpaperAccent": true,
 "lastHubWallpaper": ""
 },
 "plugins": {
 "enabled": []
 },
 "pinnedApps": [
 { "path": "C:\\\\...\\\\app.exe", "args": "", "label": "App" }
 ]
}
```

| Field | Meaning |
|------|--------|
| `schemaVersion` | Required; only `1`/`2` are accepted (`> 2` → `.bak` + default). **2** brought in the `monitors` block; the dock redesign **left the schema at 2 anyway** — a preference for reading without breakage via per-field defaults (`conventions.md:24`) |
| `theme` | `system` \| `light` \| `dark` (`AppThemePreference`). **Light/dark** also write Windows Personalization via `SystemThemeWriter`; **system** does not write Windows (WharfBar follows Windows). Pair wallpaper sync uses the resolved theme (see `WallpaperThemeSync`) |
| `language` | UI + formatting culture: `system` / `en` / `tr` (default `system`); applied at startup via `LocalizationService`. Soft field (`schemaVersion` stays 2). `system` uses `CultureInfo.InstalledUICulture` (`tr*` → Turkish, otherwise English). User strings come from `Resources/Strings.resx` + `Strings.tr.resx` (`{x:Static}` / `Strings.*` in C#). A change in Settings → General is saved immediately and applies after restart |
| `logoStyle` | `wharfbar` (default) \| `windows` — the top bar logo and the dock launch tile on every monitor. Soft string; `LogoStyles.Normalize`, unknown/missing → `wharfbar`. `schemaVersion` stays **2** (ADR-019) |
| `autostart` | `true` → `WharfBar.lnk` at Startup; `false` → the shortcut is deleted (`AutostartService`) |
| `dock.autoHide` | `false` on a fresh install (the dock is shown; auto-hide is opt-in) → edge-band proximity + animated hide when `true`; `false` → always visible and reserves its strip |
| `dock.iconSize` | DIP; 16–36 (default **24**). The old 48/72 and the previous default of 28 are pulled down to 24 on load |
| `dock.backgroundMode` | `mica` \| `transparent` \| `tint`; unknown → `mica`. Independent of the top bar. Mica is real DWM (`AllowsTransparency=false`). Tint/transparent is a layered window; switching rebuilds the dock |
| `dock.tintOpacity` | 0–100; `tint` only; default **40**. The fill is dark `#202020` / light `#FAFAFA` |
| `dock.surface` | A retired JSON field (`mica` \| `acrylic`). Pinned to `mica` on load; the choice goes through `backgroundMode` |
| `dock.items` | An ordered write list (Path/Args/Label). Taskbar pins are read-only in addition; “pin / unpin” changes only this list. The key is the normalized full path |
| `dock.itemOrder` | Frozen left-group display order (normalized paths, taskbar pins included), written by the strip's drag-reorder so a taskbar-pinned tile can move too. The taskbar side stays read-only (ADR-005). Empty = taskbar order, then `dock.items` order; a settings-page row drag unfreezes that key; stale keys are ignored |
| `dock.position` | `bottom-center` (default) \| `left`. Only these two anchors are supported; the retired `bottom-left` / `bottom-right` values (and anything unknown) load as `bottom-center` (`DockPositions.Normalize`), so a corner-anchored config becomes the centered bottom dock |
| `dock.magnification` | It stays in JSON, is clamped to 1.0–2.0 on load (default 1.15), and is **not applied**. The strip scale is 1 |
| `dock.showRunningApps` | Unpinned running apps + minimized windows |
| `topBar.backgroundMode` | `mica` \| `transparent` \| `tint`; unknown → `mica` (the default). A Mica ↔ translucent switch requires a TopBar recreate |
| `topBar.tintOpacity` | 0–100; alpha in tint mode; default **40**; clamped on load |
| `topBar.statusCatalogVersion` | Soft catalog version (independent of `schemaVersion` 2). Current **7** (2026-11-26): a missing `controlCenter` is inserted before `volume`, a missing `brightness` after `volume`, a missing `media` after `brightness`, and a missing `wharfBeing` after `network` (`Ensure*`; an old version is moved to the current one at startup — ADR-008/009). **v6 (2026-11-12):** the untouched default order is moved once to the Windows tray-corner order with volume/brightness on; a list the user reordered or toggled is not touched. **v7:** existing configs get `wharfBeing` inserted after `network` when absent (it renders only while a valid summary exists, so a machine without WharfBeing is unchanged); a v7 list with the item removed keeps it removed |
| `topBar.statusItems` | Visible status-item ids (left→right order). Unknown ids are dropped; empty/missing → `DefaultOrder`. The **default** (catalog v7) is the Windows tray-corner order — `trayMirror` → `trayOverflow` → `volume` → `brightness` → `network` → `wharfBeing` → `battery` → `controlCenter` → `dateTime` → `notifications`; `media` stays in the catalog but is off by default (ADR-011) and `wharfBeing` hides itself until WharfBeing publishes a summary. Every catalog item is listed on right-click and in the Top Bar setting, the saved list is not stripped, and a hidden item does not turn itself on. **Show all** inserts the missing ones next to their catalog neighbor. Dragging on the bar changes the order with `MoveToInsertion`. `statusCatalogVersion` stays at the current value. A soft field (`schemaVersion` 2) |
| `topBar.trayOrder` | Saved left→right order of the **mirrored tray icons** (soft field, no `schemaVersion` bump; empty/missing = live tray order). Keys are `TrayMirrorOrder.UniqueKeys` (stable tooltip-name keys; unnamed/repeated buttons get an index-suffixed key that is only best-effort across tray reorders). `TrayMirrorOrder.MergeSavedOrder` puts saved-known keys first in saved order, appends unknown keys in live tray order and drops gone/pill-parked keys; the merge runs on every mirror publish. Written by dragging one mirrored icon onto another on the top bar; parking/restoring an icon into the overflow pill still uses `topBar.trayOverflowIcons` |
| `topBar.showSystemStats` | The `CPU x% · GPU y% · RAM z%` reading next to the brand logo in the left cluster (default **`true`**; soft bool — a missing field falls back to the default). If there is no GPU counter, the GPU section is not shown |
| `topBar.showGpuPerAdapter` | If there is more than one physical GPU, number the GPU sections (`GPU0 x% · GPU1 y%`); when off, a single combined segment (default **`true`**; soft bool). With a single GPU both modes look the same |
| `topBar.wharfBeingPath` | Optional explicit path to `WharfBeing.exe` for the indicator's Open/Start action (soft, default empty, no `schemaVersion` bump). Resolution order: this override first (an intentional choice wins), then the co-located `AppContext.BaseDirectory\WharfBeing\WharfBeing.exe` (installer/portable/dev `run.bat` layout), a sibling `AppContext.BaseDirectory\WharfBeing.exe`, the executable path observed from a running tracker process, then `%LOCALAPPDATA%\WharfBeing\…`, `%ProgramFiles%\WharfBeing\…` and `%ProgramFiles(x86)%\…`. Only used for launching/raising the tracker; the summary is always read from `%LOCALAPPDATA%\WharfBeing\summary.json` (schemaVersion 1, atomic write; >3 min = stale, >24 h or invalid = no data) |
| `topBar.wharfBeingAutoStart` | Start the vendored WharfBeing tracker once at shell startup when it is not already running and an exe resolves (soft bool, default **`true`**). The shell start passes `--minimized`, so the tracker stays in the tray with no window over the desktop; a user Open raises/starts it normally. WharfBar deliberately does **not** stop the tracker on exit (it is an independent wellbeing tracker). Settings → Top bar shows the toggle |
| `veil.enabled` | Overlay on/off (persistent; written by the QS tile + the shortcut + the page toggle). Default **`false`** |
| `veil.color` | Overlay color `#RRGGBB` (soft; invalid/missing → the `VeilNormalizer` default **`#4A90D9`**, normalized to lowercase; `#RGB` is accepted) |
| `veil.opacity` | 0–100 overlay strength; `ClampOpacity` on load (default **40**). Black + high opacity = brightness reduction (there is no separate control) |
| `veil.hotKey` | Global shortcut text (`Ctrl+F11`); empty = none. A soft field: if it is invalid, it is not registered and the string is kept (a warning on the page) |
| `island.enabled` | Island + clipboard listener on/off (default **`true`**). When `false`, the pill is not drawn, the `WM_CLIPBOARDUPDATE` listener is not set up, and `island.json` is not read; entries are left without touching the disk. Turning it off from the settings page also takes effect on the service via `IslandService.ApplyConfig` (ADR-010) |
| `island.persistence` | `"session"` \| `"persistent"` (default **`"session"`**). **A string, not an enum** — an enum-typed field threw `JsonException` on the value `"Persistent"` and reset the whole config. `IslandNormalizer.NormalizePersistence` is case-insensitive; an unresolvable value falls back to `"session"` (ADR-010) |
| `island.retentionDays` | How many days back are kept in persistent mode; clamped with `ClampRetentionDays` to 1–3650 on load (default **30**). Ignored in session mode (ADR-010) |
| `island.maxItems` | A hard cap on the entry count (independent of the day limit); clamped with `ClampMaxItems` to 10–5000 on load (default **200**). The panel also builds at most 200 rows (`IslandFlyout.MaxRenderedRows`); anything beyond that is reported with the note "N more entries (narrow with search)" (ADR-010) |
| `island.musicPresence` | `"persistent"` (default) \| `"transient"`. How music sits on the pill (ADR-011). A soft string; `IslandNormalizer.NormalizeMusicPresence`, unresolvable → `persistent`. `schemaVersion` does not increase |
| `island.idleLabel` | `"clipboard"` (default, the pill says **Clipboard**) \| `"lastClip"` (a preview of the last text). A soft string; `IslandNormalizer.NormalizeIdleLabel`, unresolvable → `clipboard`. `schemaVersion` does not increase (ADR-012) |
| `island.colorMode` | `"album"` (default) \| `"system"` \| `"neutral"`. Who is tinted and the fallbacks: `IslandPalette.Tint` (album colors are luminance-remapped into a readable window; the accent is the no-cover fallback). In `album` the expanded pill/panel (panel gradient, joined pill fill, closed-pill hint) and the music play/pause circle follow the cover. A soft string; `IslandNormalizer.NormalizeColorMode`, unresolvable → `album`. `schemaVersion` stays **2** (ADR-018) |
| `island.bluetoothNotice` | The name of a newly connected paired device stays on the pill for a short time (default **`true`**). Soft bool (ADR-015) |
| `island.cameraMirror` | A camera preview on the pill. Default **`false`**; turned on from the gallery. If there is no permission, the text stays (ADR-015) |
| `island.hubTab` | Last island hub page: `"clipboard"` (default) \| `"wallpaper"` \| `"music"` \| `"shelf"` \| `"prompter"` \| `"camera"` \| `"colorpicker"` \| `"being"`. Soft string; `IslandNormalizer.NormalizeHubTab` / `IslandHub.Normalize`, unresolvable → `clipboard`. On open, `IslandHub.Resolve` falls back to Clipboard when Music is saved but no SMTC session exists; `ResolveHubTab` moves to the shelf when the latest pill face is Drop and adds a Clipboard fallback for a `shelf`/`prompter`/`camera`/`colorpicker`/`being` tab whose config flag is off (`IslandHub.IsTabVisible` covers the 8-tab strip). Written on the primary bar when the user clicks a tab (`HubTabChanged`); `schemaVersion` stays **2** (ADR-010 addendum) |
| `island.hubLayout` | Hub tab presentation: `"segmented"` (default — a segmented icon-only row above the body with a sliding accent underline) \| `"rail"` (a 54 DIP vertical icon rail left of the body; panel width 560 DIP). Soft string; `IslandNormalizer.NormalizeHubLayout` / `IslandHub.NormalizeLayout`, unresolvable → `segmented`. Applied on the next panel open (`IslandFlyout.ApplyHubLayout`); settings → Island has the picker. `schemaVersion` stays **2** |
| `island.wharfBeingTab` | The island hub's **WharfBeing / Denge** tab visible/usable (soft bool, default **`true`**). Off hides the tab; a saved `hubTab = "being"` falls back to Clipboard. The body shows today's total, goal progress, focus/limit and top-3 apps with Open/Refresh actions. Settings → Island shows the toggle |
| `island.prompterTab` | The island hub's **Prompter** (reading auto-scroll) tab visible/usable (default **`true`**). Soft bool; a saved `prompter` tab with this off resolves to Clipboard. `schemaVersion` stays **2** (island prompter phase 1/2) |
| `island.cameraTab` | The island hub's **Camera** (camera preview + display-only mic read) tab visible/usable (default **`true`**). Soft bool; a saved `camera` tab with this off resolves to Clipboard. `schemaVersion` stays **2** (island camera phase 3) |
| `island.shelfTab` | The island hub's **Shelf** (shelf) tab visible/usable (default **`true`**). Soft bool; hiding it also drops the Drop-face default to Clipboard. `schemaVersion` stays **2** (ADR-010 addendum) |
| `island.colorpickerTab` | The island hub's **Color** (color picker) tab visible/usable (default **`true`**). Soft bool; a saved `colorpicker` tab with this off resolves to Clipboard. `schemaVersion` stays **2** (ADR-010 addendum) |
| `island.wallpaperTransition` | Post-apply animation: `"off"` \| `"fade"` \| `"blurFade"` (default **`blurFade`**). Soft string; `IslandNormalizer.NormalizeWallpaperTransition`, unresolvable → **`blurFade`**. Primary monitor only; overlay shows the **previous** image fading out over the SPI-applied desktop. `schemaVersion` stays **2** |
| `island.wallpaperRespectSystemAnimation` | When **`true`** (default), skip the overlay if `SystemParameters.ClientAreaAnimation` is false. When **`false`**, `fade`/`blurFade` run even when Windows animation effects are off. Soft bool; `schemaVersion` stays **2** |
| `island.wallpaperAccent` | After a successful island hub wallpaper apply, sync WharfBar accent (and best-effort Windows HKCU accent) from the image dominant color (default **`true`**). Soft bool; `schemaVersion` stays **2**. Does not alter SPI wallpaper apply or restore accent/wallpaper on exit |
| `island.lastHubWallpaper` | Full path of the last wallpaper applied through the island hub (default **`""`**). Soft string; normalized to empty when whitespace on load; not path-validated until sync. Drives light/dark **pair** auto-switch only for hub-applied wallpapers with a `-light`/`-dark` sibling; partner apply updates this field. `schemaVersion` stays **2** |
| `plugins.enabled` | Local manifest ids (`%AppData%/WharfBar/plugins/<folder>/manifest.json`). A soft list; `schemaVersion` stays **2**. Built-in ids do not live here. Registration is not drawing: no assembly is loaded, and top-bar and dock slots are not drawn in v1 (ADR-017) |
| `pinnedApps` | **Legacy.** Read only once, by `ConfigService.MigrateDockItems`, when `dock.items` is empty, and then **cleared**. The live taskbar `.lnk` scan was removed on 2026-10-04 (ADR-005 revision) |

If the file is missing on first run, the default is written with `DemoPinnedApps`. The save is atomic
(temp + replace). Broken JSON → `config.json.bak` + the default.
