using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Windows.Threading;
using WharfBar.Models;
using WharfBar.Native;
using Windows.Devices.Radios;

namespace WharfBar.Services;

/// <summary>
/// Hardware the shell can actually use on this machine. The values are passed to
/// <see cref="QuickSettingsCapabilityFilter"/>, which hides entries the hardware does not support
/// (a desktop without a WLAN interface must not show a Wi-Fi tile).
/// </summary>
internal sealed record SystemCapabilities(
    bool HasWifi,
    bool HasBluetooth,
    bool HasBattery,
    bool HasProjectionTargets)
{
    /// <summary>
    /// Optimistic state used before the first probe finished (and when a probe fails): nothing is
    /// hidden by guesswork — a supported tile disappearing is worse than an unsupported one showing.
    /// </summary>
    internal static SystemCapabilities Unknown { get; } = new(true, true, true, true);
}

/// <summary>
/// Detection with the APIs the shell already uses: wlanapi for Wi-Fi, the WinRT radio stack for
/// Bluetooth, <c>GetSystemPowerStatus</c> for the battery and the display configuration for
/// projection targets. Each probe is fail-open (an unavailable API reports "supported").
/// </summary>
internal static class SystemCapabilityDetector
{
    /// <summary>Wi-Fi hardware: a WLAN interface from wlanapi, or an 802.11 NIC as the fallback.</summary>
    internal static bool DetectWifi()
    {
        try
        {
            if (WlanApi.TryOpen(out IntPtr handle))
            {
                try
                {
                    return WlanApi.TryGetInterfaceGuid(handle, out _);
                }
                finally
                {
                    WlanApi.Close(handle);
                }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Older/Server SKUs may not ship wlanapi; the .NET NIC list is the fallback below.
            Debug.WriteLine($"WharfBar: wlanapi unavailable — {ex.Message}");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WharfBar: Wi-Fi capability probe failed — {ex.Message}");
        }

        try
        {
            return HasWirelessAdapter(
                NetworkInterface.GetAllNetworkInterfaces().Select(n => n.NetworkInterfaceType));
        }
        catch (NetworkInformationException ex)
        {
            Debug.WriteLine($"WharfBar: network interface probe failed — {ex.Message}");
            return true;
        }
    }

    /// <summary>Pure helper: any 802.11 adapter in the list.</summary>
    internal static bool HasWirelessAdapter(IEnumerable<NetworkInterfaceType> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        return types.Any(type => type == NetworkInterfaceType.Wireless80211);
    }

    /// <summary>Battery present? A desktop reports <c>BatteryFlag=NoBattery</c> / 255 percent.</summary>
    internal static bool DetectBattery() => BatteryPresent(PowerStatus.Query());

    /// <summary>Pure helper: the parsed <c>GetSystemPowerStatus</c> snapshot already carries the answer.</summary>
    internal static bool BatteryPresent(PowerStatusInfo status) => status.IsBatteryPresent;

    /// <summary>
    /// Projection needs a second display target. The active paths from <c>QueryDisplayConfig</c>
    /// are authoritative; the monitor count from <c>GetSystemMetrics</c> is the fallback when the
    /// display database cannot be read.
    /// </summary>
    internal static bool DetectProjection()
    {
        int targets;
        try
        {
            targets = DisplayTopology.QueryActivePathCount();
            if (targets <= 0)
            {
                targets = DisplayTopology.ReadMonitorMetrics().Monitors;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WharfBar: projection capability probe failed — {ex.Message}");
            return true;
        }

        return ProjectionSupported(targets);
    }

    /// <summary>Pure helper: fewer than two active targets means there is nothing to project to.</summary>
    internal static bool ProjectionSupported(int activeDisplayTargets) => activeDisplayTargets >= 2;

    /// <summary>
    /// Bluetooth radio present? Returns <see langword="null"/> when the radio stack cannot be read
    /// (the caller keeps the previous answer instead of hiding a supported tile).
    /// </summary>
    internal static async Task<bool?> DetectBluetoothAsync()
    {
        try
        {
            // Same access gate the radio toggles use; without it the radio list can be empty by policy.
            RadioAccessStatus access = await Radio.RequestAccessAsync();
            if (access != RadioAccessStatus.Allowed)
            {
                Debug.WriteLine($"WharfBar: Bluetooth capability probe access={access}");
                return null;
            }

            IReadOnlyList<Radio> radios = await Radio.GetRadiosAsync();
            return radios.Any(radio => radio.Kind == RadioKind.Bluetooth);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WharfBar: Bluetooth capability probe failed — {ex.Message}");
            return null;
        }
    }
}

/// <summary>
/// Pure filtering of the quick-settings catalog and the top-bar status catalog against
/// <see cref="SystemCapabilities"/>. The stored config is never edited: an unsupported entry is
/// only not rendered.
/// </summary>
internal static class QuickSettingsCapabilityFilter
{
    internal const string WifiTile = "wifi";
    internal const string BluetoothTile = "bluetooth";
    internal const string AirplaneTile = "airplane";
    internal const string ProjectTile = "project";
    internal const string BatterySaverTile = "batterysaver";

    /// <summary>True when the quick-settings tile should be rendered.</summary>
    internal static bool IsTileSupported(string tileId, SystemCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(tileId);
        ArgumentNullException.ThrowIfNull(capabilities);
        return tileId switch
        {
            WifiTile => capabilities.HasWifi,
            BluetoothTile => capabilities.HasBluetooth,
            ProjectTile => capabilities.HasProjectionTargets,
            BatterySaverTile => capabilities.HasBattery,

            // Airplane mode is a radio switch: on a machine without any radio it has nothing to control.
            AirplaneTile => capabilities.HasWifi || capabilities.HasBluetooth,
            _ => true,
        };
    }

    /// <summary>Drops unsupported tiles, keeping the catalog order of the rest.</summary>
    internal static IReadOnlyList<QuickTileState> FilterTiles(
        IReadOnlyList<QuickTileState> tiles,
        SystemCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(tiles);
        ArgumentNullException.ThrowIfNull(capabilities);

        var visible = new List<QuickTileState>(tiles.Count);
        foreach (QuickTileState tile in tiles)
        {
            if (IsTileSupported(tile.Id, capabilities))
            {
                visible.Add(tile);
            }
        }

        return visible;
    }

    /// <summary>True when the quick-settings sub-page can be opened on this machine.</summary>
    internal static bool IsPageSupported(QuickSettingsPage page, SystemCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        return page switch
        {
            QuickSettingsPage.Wifi => capabilities.HasWifi,
            QuickSettingsPage.Bluetooth => capabilities.HasBluetooth,
            QuickSettingsPage.Project => capabilities.HasProjectionTargets,
            _ => true,
        };
    }

    /// <summary>True when the top-bar status item can be rendered on this machine.</summary>
    internal static bool IsStatusItemSupported(string id, SystemCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(capabilities);
        return !string.Equals(id, TopBarStatusItemIds.Battery, StringComparison.Ordinal)
            || capabilities.HasBattery;
    }

    /// <summary>Drops unsupported status items, keeping the user's stored order.</summary>
    internal static IReadOnlyList<string> FilterStatusItems(
        IReadOnlyList<string> items,
        SystemCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(capabilities);

        var visible = new List<string>(items.Count);
        foreach (string id in items)
        {
            if (IsStatusItemSupported(id, capabilities))
            {
                visible.Add(id);
            }
        }

        return visible;
    }
}

/// <summary>
/// Answers <see cref="SystemCapabilities"/> lazily: the first probe runs when a consumer first
/// asks (startup initialize, quick-settings open, settings → top bar), then again on display
/// changes and on a slow interval. Detection runs on the thread pool — the UI thread never blocks
/// on wlanapi/WinRT.
/// </summary>
internal sealed class SystemCapabilitiesService : IDisposable
{
    /// <summary>Slow re-probe while a consumer keeps asking; hardware presence rarely changes.</summary>
    internal static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(20);

    private readonly Dispatcher _dispatcher;
    private readonly MonitorMessageWindow _messageWindow;
    private SystemCapabilities _current = SystemCapabilities.Unknown;
    private DateTime _lastProbeUtc = DateTime.MinValue;
    private int _probeGate;
    private bool _disposed;

    internal SystemCapabilitiesService()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        // WM_DISPLAYCHANGE: a monitor plug/unplug changes the projection answer; re-probe then.
        _messageWindow = new MonitorMessageWindow();
        _messageWindow.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    internal SystemCapabilities Current => _current;

    /// <summary>Raised on the UI thread when the capability set changed.</summary>
    internal event EventHandler? Changed;

    /// <summary>
    /// Starts a probe when due (or always with <paramref name="force"/>). Never blocks the caller:
    /// the synchronized probes run on the thread pool and Bluetooth is awaited there.
    /// </summary>
    internal void Refresh(bool force = false)
    {
        if (_disposed)
        {
            return;
        }

        DateTime now = DateTime.UtcNow;
        if (!force && now - _lastProbeUtc < ProbeInterval)
        {
            return;
        }

        if (Interlocked.Exchange(ref _probeGate, 1) != 0)
        {
            return;
        }

        try
        {
            _lastProbeUtc = now;
            SystemCapabilities baseline = _current;
            _ = Task.Run(() => ProbeAsync(baseline));
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _probeGate, 0);
            Debug.WriteLine($"WharfBar: capability probe scheduling failed — {ex.Message}");
        }
    }

    private async Task ProbeAsync(SystemCapabilities baseline)
    {
        try
        {
            // WinRT radio discovery is the slow leg; the cheap probes run first on the same worker.
            bool wifi = SystemCapabilityDetector.DetectWifi();
            bool battery = SystemCapabilityDetector.DetectBattery();
            bool projection = SystemCapabilityDetector.DetectProjection();
            bool? bluetooth = await SystemCapabilityDetector.DetectBluetoothAsync().ConfigureAwait(false);

            var next = new SystemCapabilities(
                wifi,
                bluetooth ?? baseline.HasBluetooth,
                battery,
                projection);
            Publish(next);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WharfBar: capability probe failed — {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _probeGate, 0);
        }
    }

    private void Publish(SystemCapabilities next)
    {
        if (_disposed || next == _current)
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            try
            {
                _ = _dispatcher.BeginInvoke(new Action(() => Publish(next)));
            }
            catch (Exception ex)
            {
                // Dispatcher already shut down (app exit): the answer is no longer needed.
                Debug.WriteLine($"WharfBar: capability publish skipped — {ex.Message}");
            }

            return;
        }

        _current = next;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => Refresh(force: true);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _messageWindow.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _messageWindow.Dispose();
    }
}
