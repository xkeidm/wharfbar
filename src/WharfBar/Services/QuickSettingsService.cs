using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Windows.Threading;
using Microsoft.Win32;
using WharfBar.Native;
using WharfBar.Resources;

namespace WharfBar.Services;

internal enum QuickSettingsPage
{
    Main,
    Mixer,
    Network,
    Wifi,
    Bluetooth,
    Project,
}

internal sealed record QuickTileState(
    string Id,
    string Label,
    string Glyph,
    bool IsEnabled,
    bool IsActive,
    bool HasChevron,
    string Tooltip);

internal sealed record NetworkDetails(
    bool IsOnline,
    NetworkKind Kind,
    string Title,
    string Subtitle,
    string AdapterName,
    string? Ipv4);

/// <summary>
/// Quick Settings actions: network details, documented WinRT radio toggles where available,
/// Settings URIs for the rest; the Project tile opens the native Windows Project panel (no tray-icon mirroring).
/// Radio objects are discovered once and cached, and kept live by StateChanged events —
/// doing a RequestAccessAsync + GetRadiosAsync round on every toggle delayed the toggle by seconds.
/// </summary>
internal sealed class QuickSettingsService : IDisposable
{
    private readonly DispatcherTimer _timer;
    private readonly Dispatcher _dispatcher;
    private bool _disposed;
    private bool _wifiOn;
    private bool _bluetoothOn;
    private bool _airplaneOn;
    private bool _radiosKnown;
    private int _radioInitBusy;
    private bool _radioScanCompleted;
    private readonly NightLightService _nightLight;
    private readonly VeilService _veil;
    private readonly SystemCapabilitiesService _capabilities;
    private readonly EventHandler _onVeilChanged;
    private readonly EventHandler _onCapabilitiesChanged;

    private readonly Dictionary<Windows.Devices.Radios.RadioKind, List<Windows.Devices.Radios.Radio>> _radios = [];

    /// <summary>
    /// Session truth for airplane mode after <em>we</em> toggled it. The OS flag
    /// (<c>SystemRadioState</c>) does not follow radio-API toggles, so the tile would
    /// otherwise snap back to the stale OS value. <c>null</c> = follow the OS flag.
    /// </summary>
    private bool? _airplaneSessionOverride;

    /// <summary>Tile light: the API, the system flag, or the Settings switch's read-back.</summary>
    private bool _energySaverOn;

    /// <summary>
    /// The last read-back of the "Always use energy saver" switch.
    /// It does not change if the write fails. With no battery the API stays <c>Disabled</c>, so the tile counts that too.
    /// </summary>
    private bool? _alwaysOnSwitch;

    private bool _energySaverHooked;

    internal QuickSettingsService(
        NightLightService nightLight,
        VeilService veil,
        SystemCapabilitiesService capabilities)
    {
        _nightLight = nightLight;
        _veil = veil;
        _capabilities = capabilities;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _onVeilChanged = (_, _) =>
        {
            if (_disposed)
            {
                return;
            }

            Tiles = BuildTiles();
            Changed?.Invoke(this, EventArgs.Empty);
        };
        _onCapabilitiesChanged = (_, _) =>
        {
            if (_disposed)
            {
                return;
            }

            Tiles = BuildTiles();
            Changed?.Invoke(this, EventArgs.Empty);
        };
        veil.Changed += _onVeilChanged;
        capabilities.Changed += _onCapabilitiesChanged;
        _energySaverOn = ReadEnergySaverOn();
        HookEnergySaver();
        Network = ReadNetworkDetails();
        Tiles = BuildTiles();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => Refresh();

        // Radio discovery (WinRT Windows.Devices.Radios + the access request) is deferred to the
        // first panel open (StartPolling): the tile state is only consumed by the Quick Settings
        // flyout, so a running shell that never opens it must not load the WinRT radio stack at
        // startup. StartPolling re-runs the discovery, and every toggle happens from the open panel.
    }

    internal NetworkDetails Network { get; private set; }

    internal bool IsWifiRadioOn => _wifiOn;

    internal bool IsBluetoothRadioOn => _bluetoothOn;

    /// <summary>Hardware answers used to hide unsupported tiles (see <see cref="QuickSettingsCapabilityFilter"/>).</summary>
    internal SystemCapabilities Capabilities => _capabilities.Current;

    internal IReadOnlyList<QuickTileState> Tiles { get; private set; }

    internal event EventHandler? Changed;

    internal void StartPolling()
    {
        if (_disposed)
        {
            return;
        }

        Refresh();
        _timer.Start();
        // A panel open is the moment the tiles are seen: re-probe the hardware lazily, off the UI thread.
        _capabilities.Refresh(force: true);
        _ = InitializeRadiosAsync();
    }

    internal void StopPolling() => _timer.Stop();

    internal async Task ToggleTileAsync(string tileId)
    {
        switch (tileId)
        {
            case "wifi":
                await ToggleRadioKindAsync(Windows.Devices.Radios.RadioKind.WiFi).ConfigureAwait(true);
                break;
            case "bluetooth":
                await ToggleRadioKindAsync(Windows.Devices.Radios.RadioKind.Bluetooth).ConfigureAwait(true);
                break;
            case "airplane":
                await SetAirplaneAsync(!_airplaneOn).ConfigureAwait(true);
                break;
            case "nightlight":
                if (!_nightLight.SetEnabled(!_nightLight.IsEnabled))
                {
                    OpenSettingsUri("ms-settings:nightlight");
                }

                break;
            case "veil":
                _veil.SetEnabled(!_veil.IsEnabled);
                break;
            case "batterysaver":
                bool requested = EnergySaverTile.RequestedOn(
                    EnergySaverRead.ApiOn(),
                    EnergySaverRead.SystemFlagOn(),
                    _alwaysOnSwitch);
                bool? applied = await Task.Run(() => EnergySaverAlwaysOn.TrySet(requested)).ConfigureAwait(true);
                if (applied is bool on)
                {
                    _alwaysOnSwitch = on;
                }

                break;
        }

        Refresh();
    }

    internal void OpenNetworkSettings()
    {
        string uri = Network.Kind switch
        {
            NetworkKind.WiFi => "ms-settings:network-wifi",
            NetworkKind.Ethernet => "ms-settings:network-ethernet",
            _ => "ms-settings:network",
        };
        OpenSettingsUri(uri);
    }

    internal void OpenSoundSettings() => OpenSettingsUri("ms-settings:sound");

    internal void OpenSettingsHome() => OpenSettingsUri("ms-settings:");

    internal static void OpenSettingsUri(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WharfBar: Open settings failed — {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        _veil.Changed -= _onVeilChanged;
        _capabilities.Changed -= _onCapabilitiesChanged;
        foreach (List<Windows.Devices.Radios.Radio> list in _radios.Values)
        {
            foreach (Windows.Devices.Radios.Radio radio in list)
            {
                radio.StateChanged -= OnRadioStateChanged;
            }
        }

        _radios.Clear();
        if (_energySaverHooked)
        {
            Windows.System.Power.PowerManager.EnergySaverStatusChanged -= OnEnergySaverStatusChanged;
            _energySaverHooked = false;
        }
    }

    private void HookEnergySaver()
    {
        try
        {
            Windows.System.Power.PowerManager.EnergySaverStatusChanged += OnEnergySaverStatusChanged;
            _energySaverHooked = true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WharfBar: energy saver listen failed — {ex.Message}");
        }
    }

    private void OnEnergySaverStatusChanged(object? sender, object args)
    {
        if (_disposed)
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            Refresh();
            return;
        }

        _ = _dispatcher.BeginInvoke(Refresh);
    }

    private bool ReadEnergySaverOn()
        => EnergySaverTile.IsActive(EnergySaverRead.ApiOn(), EnergySaverRead.SystemFlagOn(), _alwaysOnSwitch);

    private void Refresh()
    {
        try
        {
            // Gated internally (slow interval, thread-pool probe): the 2 s poll does not hit wlanapi.
            _capabilities.Refresh();
            _nightLight.PollRegistry();
            _energySaverOn = ReadEnergySaverOn();
            NetworkDetails nextNet = ReadNetworkDetails();
            IReadOnlyList<QuickTileState> nextTiles = BuildTiles();
            Network = nextNet;
            Tiles = nextTiles;
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            // The 2 s poll runs on the dispatcher: an escaping throw would reach the unhandled
            // exception path and can kill the shell. Keep the previous tile state and retry on
            // the next tick instead.
            Debug.WriteLine($"WharfBar: quick settings refresh failed — {ex}");
        }
    }

    private IReadOnlyList<QuickTileState> BuildTiles()
    {
        var catalog = new List<QuickTileState>
        {
            new(
                "wifi",
                "Wi-Fi",
                "\uE701",
                IsEnabled: !_airplaneOn,
                IsActive: _wifiOn && !_airplaneOn,
                HasChevron: true,
                Tooltip: _airplaneOn ? Strings.Qs_TurnOffAirplane : "Wi-Fi"),
            new(
                "bluetooth",
                "Bluetooth",
                "\uE702",
                IsEnabled: !_airplaneOn,
                IsActive: _bluetoothOn && !_airplaneOn,
                HasChevron: true,
                Tooltip: _airplaneOn ? Strings.Qs_TurnOffAirplane : "Bluetooth"),
            new(
                "airplane",
                Strings.Qs_Airplane,
                "\uE709",
                IsEnabled: true,
                IsActive: _airplaneOn,
                HasChevron: false,
                Tooltip: Strings.Qs_Airplane),
            new(
                "project",
                Strings.Qs_Project,
                "\uE7F4",
                IsEnabled: true,
                IsActive: false,
                HasChevron: true,
                Tooltip: Strings.Qs_Project),
            new(
                "nightlight",
                Strings.Qs_NightLight,
                "\uE708",
                IsEnabled: true,
                IsActive: _nightLight.IsEnabled,
                HasChevron: false,
                Tooltip: Strings.Qs_NightLight),
            new(
                "veil",
                Strings.Qs_Overlay,
                "\uE790",
                IsEnabled: true,
                IsActive: _veil.IsEnabled,
                HasChevron: false,
                Tooltip: Strings.Qs_ColorOverlay),
            new(
                "batterysaver",
                Strings.Qs_EnergySaver,
                "\uEBC0",
                IsEnabled: true,
                IsActive: _energySaverOn,
                HasChevron: false,
                Tooltip: _energySaverOn ? Strings.Qs_EnergySaverOn : Strings.Qs_EnergySaver),
        };

        // The stored config is not touched: tiles the hardware cannot back are only not rendered.
        return QuickSettingsCapabilityFilter.FilterTiles(catalog, _capabilities.Current);
    }

    /// <summary>Discovers the radios once, caches them, and subscribes to StateChanged.</summary>
    private async Task InitializeRadiosAsync()
    {
        if (Interlocked.Exchange(ref _radioInitBusy, 1) != 0)
        {
            return;
        }

        try
        {
            if (_radioScanCompleted || !await EnsureRadioAccessAsync())
            {
                return;
            }

            var radios = await Windows.Devices.Radios.Radio.GetRadiosAsync();
            foreach (Windows.Devices.Radios.Radio radio in radios)
            {
                CacheRadio(radio);
            }

            _radioScanCompleted = true;
            UpdateRadioStates();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WharfBar: Radio init failed — {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _radioInitBusy, 0);
        }
    }

    private void OnRadioStateChanged(Windows.Devices.Radios.Radio sender, object args)
    {
        if (_disposed)
        {
            return;
        }

        // WinRT thread — UI state'ine dokunmadan dispatcher'a aktar.
        _dispatcher.BeginInvoke(UpdateRadioStates);
    }

    private void UpdateRadioStates()
    {
        bool wifi = false;
        bool bt = false;
        foreach (var (kind, list) in _radios)
        {
            bool anyOn = list.Any(r => r.State == Windows.Devices.Radios.RadioState.On);
            if (kind == Windows.Devices.Radios.RadioKind.WiFi)
            {
                wifi = anyOn;
            }
            else if (kind == Windows.Devices.Radios.RadioKind.Bluetooth)
            {
                bt = anyOn;
            }
        }

        if (_radios.Count > 0)
        {
            _wifiOn = wifi;
            _bluetoothOn = bt;
            _radiosKnown = true;
        }

        UpdateAirplaneFlag();
        Tiles = BuildTiles();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateAirplaneFlag()
    {
        if (_airplaneSessionOverride is bool session)
        {
            _airplaneOn = session;
        }
        else if (TryReadSystemRadioState(out bool systemAirplane))
        {
            _airplaneOn = systemAirplane;
        }
        else
        {
            bool sawWifi = _radios.ContainsKey(Windows.Devices.Radios.RadioKind.WiFi);
            bool sawBt = _radios.ContainsKey(Windows.Devices.Radios.RadioKind.Bluetooth);
            _airplaneOn = _radiosKnown
                ? !_wifiOn && !_bluetoothOn && (sawWifi || sawBt)
                : false;
        }
    }

    /// <summary>
    /// Optimistic toggle: flip the tile immediately (raise Changed), then flip the radio in the background.
    /// The radio change takes ~100 ms; the old flow waited for the whole WinRT round and only
    /// then updated the UI, which made the toggle feel like it took seconds.
    /// </summary>
    private async Task ToggleRadioKindAsync(Windows.Devices.Radios.RadioKind kind)
    {
        bool turnOn = kind == Windows.Devices.Radios.RadioKind.WiFi ? !_wifiOn : !_bluetoothOn;
        if (kind == Windows.Devices.Radios.RadioKind.WiFi)
        {
            _wifiOn = turnOn;
        }
        else
        {
            _bluetoothOn = turnOn;
        }

        Tiles = BuildTiles();
        Changed?.Invoke(this, EventArgs.Empty);

        try
        {
            if (!await EnsureRadioAccessAsync())
            {
                OpenSettingsUri(kind == Windows.Devices.Radios.RadioKind.WiFi
                    ? "ms-settings:network-wifi"
                    : "ms-settings:bluetooth");
                UpdateRadioStates();
                return;
            }

            List<Windows.Devices.Radios.Radio>? targets = _radios.GetValueOrDefault(kind);
            if (targets is null or { Count: 0 })
            {
                var radios = await Windows.Devices.Radios.Radio.GetRadiosAsync();
                foreach (Windows.Devices.Radios.Radio radio in radios)
                {
                    CacheRadio(radio);
                }

                _radioScanCompleted = true;
                targets = _radios.GetValueOrDefault(kind);
            }

            if (targets is null or { Count: 0 })
            {
                OpenSettingsUri(kind == Windows.Devices.Radios.RadioKind.WiFi
                    ? "ms-settings:network-wifi"
                    : "ms-settings:bluetooth");
                UpdateRadioStates();
                return;
            }

            var state = turnOn
                ? Windows.Devices.Radios.RadioState.On
                : Windows.Devices.Radios.RadioState.Off;
            foreach (Windows.Devices.Radios.Radio radio in targets)
            {
                Windows.Devices.Radios.RadioAccessStatus result = await radio.SetStateAsync(state);
                if (result != Windows.Devices.Radios.RadioAccessStatus.Allowed)
                {
                    Debug.WriteLine($"WharfBar: {kind} SetStateAsync -> {result}");
                }
            }

            UpdateRadioStates();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WharfBar: Radio toggle failed — {ex.Message}");
            OpenSettingsUri("ms-settings:network");
            UpdateRadioStates();
        }
    }

    private void CacheRadio(Windows.Devices.Radios.Radio radio)
    {
        if (radio.Kind is not (Windows.Devices.Radios.RadioKind.WiFi or Windows.Devices.Radios.RadioKind.Bluetooth))
        {
            return;
        }

        if (!_radios.TryGetValue(radio.Kind, out List<Windows.Devices.Radios.Radio>? list))
        {
            list = [];
            _radios[radio.Kind] = list;
        }

        if (list.Exists(existing => string.Equals(existing.Name, radio.Name, StringComparison.Ordinal)))
        {
            return;
        }

        radio.StateChanged += OnRadioStateChanged;
        list.Add(radio);
    }

    private async Task<bool> EnsureRadioAccessAsync()
    {
        try
        {
            Windows.Devices.Radios.RadioAccessStatus access =
                await Windows.Devices.Radios.Radio.RequestAccessAsync();
            return access == Windows.Devices.Radios.RadioAccessStatus.Allowed;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WharfBar: Radio access failed — {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Real airplane-mode flag as maintained by the Windows radio manager
    /// (<c>radiosvc</c>). Only changes when airplane mode itself is toggled —
    /// individual radio toggles leave it untouched.
    /// </summary>
    private static bool TryReadSystemRadioState(out bool airplaneOn)
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\RadioManagement\SystemRadioState");
            if (key?.GetValue(null) is int value)
            {
                airplaneOn = value != 0;
                return true;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WharfBar: SystemRadioState read failed — {ex.Message}");
        }

        airplaneOn = false;
        return false;
    }

    private async Task SetAirplaneAsync(bool enable)
    {
        try
        {
            if (!await EnsureRadioAccessAsync())
            {
                OpenSettingsUri("ms-settings:network-airplanemode");
                return;
            }

            List<Windows.Devices.Radios.Radio>? targets =
            [
                .. _radios.GetValueOrDefault(Windows.Devices.Radios.RadioKind.WiFi) ?? [],
                .. _radios.GetValueOrDefault(Windows.Devices.Radios.RadioKind.Bluetooth) ?? [],
                .. _radios.GetValueOrDefault(Windows.Devices.Radios.RadioKind.MobileBroadband) ?? [],
            ];
            if (targets.Count == 0)
            {
                var radios = await Windows.Devices.Radios.Radio.GetRadiosAsync();
                targets = radios.Where(r => r.Kind
                    is Windows.Devices.Radios.RadioKind.WiFi
                        or Windows.Devices.Radios.RadioKind.Bluetooth
                        or Windows.Devices.Radios.RadioKind.MobileBroadband).ToList();
            }

            var state = enable
                ? Windows.Devices.Radios.RadioState.Off
                : Windows.Devices.Radios.RadioState.On;
            foreach (Windows.Devices.Radios.Radio radio in targets)
            {
                await radio.SetStateAsync(state);
            }

            // The OS flag does not follow radio-API toggles (and writing it needs admin) —
            // keep the tile honest with a session override.
            _airplaneOn = enable;
            _airplaneSessionOverride = enable;
            Tiles = BuildTiles();
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WharfBar: Airplane toggle failed — {ex.Message}");
            OpenSettingsUri("ms-settings:network-airplanemode");
        }
    }

    private static NetworkDetails ReadNetworkDetails()
    {
        bool available = NetworkInterface.GetIsNetworkAvailable();
        if (!available)
        {
            return new NetworkDetails(
                false,
                NetworkKind.Offline,
                Strings.Qs_NoConnection,
                Strings.Qs_NetworkUnavailable,
                string.Empty,
                null);
        }

        NetworkKind kind = NetworkKind.Other;
        string adapter = string.Empty;
        string? ipv4 = null;

        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up
                    || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback
                        or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                NetworkKind candidate = nic.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Wireless80211 => NetworkKind.WiFi,
                    NetworkInterfaceType.Ethernet
                        or NetworkInterfaceType.Ethernet3Megabit
                        or NetworkInterfaceType.FastEthernetT
                        or NetworkInterfaceType.FastEthernetFx
                        or NetworkInterfaceType.GigabitEthernet => NetworkKind.Ethernet,
                    _ => NetworkKind.Other,
                };

                bool better = kind == NetworkKind.Other && candidate != NetworkKind.Other
                    || candidate == NetworkKind.WiFi && kind != NetworkKind.WiFi
                    || candidate == NetworkKind.Ethernet && kind == NetworkKind.Other;

                if (!better && adapter.Length > 0)
                {
                    continue;
                }

                kind = candidate;
                adapter = nic.Name;
                ipv4 = null;
                foreach (UnicastIPAddressInformation addr in nic.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    {
                        ipv4 = addr.Address.ToString();
                        break;
                    }
                }

                if (candidate == NetworkKind.WiFi)
                {
                    break;
                }
            }
        }
        catch (NetworkInformationException)
        {
            return new NetworkDetails(true, NetworkKind.Other, Strings.Qs_Connected, Strings.Qs_NetworkConnected, string.Empty, null);
        }

        string title = kind switch
        {
            NetworkKind.WiFi => "Wi-Fi",
            NetworkKind.Ethernet => "Ethernet",
            _ => Strings.Qs_Network,
        };

        string subtitle = string.IsNullOrEmpty(adapter)
            ? Strings.Qs_Connected
            : string.IsNullOrEmpty(ipv4)
                ? adapter
                : $"{adapter} · {ipv4}";

        return new NetworkDetails(true, kind, title, subtitle, adapter, ipv4);
    }
}
