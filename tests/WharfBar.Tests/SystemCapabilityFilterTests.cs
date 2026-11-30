using System.Net.NetworkInformation;
using WharfBar.Native;
using WharfBar.Services;
using Xunit;

namespace WharfBar.Tests;

/// <summary>
/// Pure hardware-capability filtering of the quick-settings catalog and the top-bar status
/// catalog. The capability record is the detection result; nothing here touches the machine.
/// </summary>
public class SystemCapabilityFilterTests
{
    private static readonly SystemCapabilities AllSupported = new(
        HasWifi: true,
        HasBluetooth: true,
        HasBattery: true,
        HasProjectionTargets: true);

    private static QuickTileState Tile(string id) =>
        new(id, id, string.Empty, IsEnabled: true, IsActive: false, HasChevron: false, Tooltip: id);

    private static IReadOnlyList<QuickTileState> Catalog =>
    [
        Tile(QuickSettingsCapabilityFilter.WifiTile),
        Tile(QuickSettingsCapabilityFilter.BluetoothTile),
        Tile(QuickSettingsCapabilityFilter.AirplaneTile),
        Tile(QuickSettingsCapabilityFilter.ProjectTile),
        Tile(QuickSettingsCapabilityFilter.BatterySaverTile),
        Tile("nightlight"),
        Tile("veil"),
    ];

    [Fact]
    public void FilterTiles_AllSupported_KeepsEveryTileInOrder()
    {
        IReadOnlyList<QuickTileState> filtered =
            QuickSettingsCapabilityFilter.FilterTiles(Catalog, AllSupported);

        Assert.Equal(Catalog.Select(t => t.Id), filtered.Select(t => t.Id));
    }

    [Fact]
    public void FilterTiles_NoWifi_HidesTheWifiTile()
    {
        var capabilities = AllSupported with { HasWifi = false };

        IReadOnlyList<QuickTileState> filtered =
            QuickSettingsCapabilityFilter.FilterTiles(Catalog, capabilities);

        Assert.DoesNotContain(filtered, t => t.Id == QuickSettingsCapabilityFilter.WifiTile);
        Assert.Contains(filtered, t => t.Id == QuickSettingsCapabilityFilter.BluetoothTile);
    }

    [Fact]
    public void FilterTiles_NoBluetooth_HidesTheBluetoothTile()
    {
        var capabilities = AllSupported with { HasBluetooth = false };

        IReadOnlyList<QuickTileState> filtered =
            QuickSettingsCapabilityFilter.FilterTiles(Catalog, capabilities);

        Assert.DoesNotContain(filtered, t => t.Id == QuickSettingsCapabilityFilter.BluetoothTile);
        Assert.Contains(filtered, t => t.Id == QuickSettingsCapabilityFilter.WifiTile);
    }

    [Fact]
    public void FilterTiles_NoRadiosAtAll_HidesAirplaneModeToo()
    {
        var capabilities = AllSupported with { HasWifi = false, HasBluetooth = false };

        IReadOnlyList<QuickTileState> filtered =
            QuickSettingsCapabilityFilter.FilterTiles(Catalog, capabilities);

        Assert.DoesNotContain(filtered, t => t.Id == QuickSettingsCapabilityFilter.AirplaneTile);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void FilterTiles_OneRadioPresent_KeepsAirplaneMode(bool wifi, bool bluetooth)
    {
        var capabilities = AllSupported with { HasWifi = wifi, HasBluetooth = bluetooth };

        IReadOnlyList<QuickTileState> filtered =
            QuickSettingsCapabilityFilter.FilterTiles(Catalog, capabilities);

        Assert.Contains(filtered, t => t.Id == QuickSettingsCapabilityFilter.AirplaneTile);
    }

    [Fact]
    public void FilterTiles_NoBattery_HidesTheEnergySaverTile()
    {
        var capabilities = AllSupported with { HasBattery = false };

        IReadOnlyList<QuickTileState> filtered =
            QuickSettingsCapabilityFilter.FilterTiles(Catalog, capabilities);

        Assert.DoesNotContain(filtered, t => t.Id == QuickSettingsCapabilityFilter.BatterySaverTile);
    }

    [Fact]
    public void FilterTiles_SingleDisplay_HidesTheProjectTile()
    {
        var capabilities = AllSupported with { HasProjectionTargets = false };

        IReadOnlyList<QuickTileState> filtered =
            QuickSettingsCapabilityFilter.FilterTiles(Catalog, capabilities);

        Assert.DoesNotContain(filtered, t => t.Id == QuickSettingsCapabilityFilter.ProjectTile);
    }

    [Fact]
    public void FilterTiles_UnsupportedHardwareOnly_KeepsTheAlwaysAvailableTiles()
    {
        var capabilities = new SystemCapabilities(
            HasWifi: false,
            HasBluetooth: false,
            HasBattery: false,
            HasProjectionTargets: false);

        IReadOnlyList<QuickTileState> filtered =
            QuickSettingsCapabilityFilter.FilterTiles(Catalog, capabilities);

        Assert.Equal(["nightlight", "veil"], filtered.Select(t => t.Id));
    }

    [Fact]
    public void FilterTiles_UnknownCapabilities_HidesNothing()
    {
        IReadOnlyList<QuickTileState> filtered =
            QuickSettingsCapabilityFilter.FilterTiles(Catalog, SystemCapabilities.Unknown);

        Assert.Equal(Catalog.Count, filtered.Count);
    }

    [Theory]
    // hasWifi, hasBluetooth, hasBattery, hasProjection
    [InlineData("Wifi", false, true, true, true, false)]
    [InlineData("Wifi", true, false, false, false, true)]
    [InlineData("Bluetooth", false, true, true, false, true)]
    [InlineData("Bluetooth", false, false, true, false, false)]
    [InlineData("Project", false, false, false, false, false)]
    [InlineData("Project", false, false, true, true, true)]
    [InlineData("Main", false, false, false, false, true)]
    [InlineData("Mixer", false, false, false, false, true)]
    [InlineData("Network", false, false, false, false, true)]
    public void IsPageSupported_FollowsTheHardware(
        string pageName,
        bool hasWifi,
        bool hasBluetooth,
        bool hasBattery,
        bool hasProjection,
        bool expected)
    {
        var page = Enum.Parse<QuickSettingsPage>(pageName);
        var capabilities = new SystemCapabilities(hasWifi, hasBluetooth, hasBattery, hasProjection);

        Assert.Equal(expected, QuickSettingsCapabilityFilter.IsPageSupported(page, capabilities));
    }

    [Theory]
    [InlineData("battery", false, false)]
    [InlineData("battery", true, true)]
    [InlineData("dateTime", false, true)]
    [InlineData("network", false, true)]
    [InlineData("trayMirror", false, true)]
    public void IsStatusItemSupported_OnlyTheBatteryNeedsHardware(
        string id,
        bool hasBattery,
        bool expected)
    {
        var capabilities = AllSupported with { HasBattery = hasBattery };

        Assert.Equal(expected, QuickSettingsCapabilityFilter.IsStatusItemSupported(id, capabilities));
    }

    [Fact]
    public void FilterStatusItems_DropsTheBatteryButKeepsTheStoredOrder()
    {
        string[] stored = ["trayMirror", "volume", "battery", "controlCenter", "dateTime"];
        var capabilities = AllSupported with { HasBattery = false };

        IReadOnlyList<string> filtered =
            QuickSettingsCapabilityFilter.FilterStatusItems(stored, capabilities);

        Assert.Equal(["trayMirror", "volume", "controlCenter", "dateTime"], filtered);
    }

    [Fact]
    public void FilterStatusItems_BatteryPresent_KeepsTheWholeList()
    {
        string[] stored = ["volume", "battery", "dateTime"];

        IReadOnlyList<string> filtered =
            QuickSettingsCapabilityFilter.FilterStatusItems(stored, AllSupported);

        Assert.Equal(stored, filtered);
    }

    [Fact]
    public void HasWirelessAdapter_OnlyAcceptsWireless80211()
    {
        Assert.True(SystemCapabilityDetector.HasWirelessAdapter(
            [NetworkInterfaceType.Ethernet, NetworkInterfaceType.Wireless80211]));
        Assert.False(SystemCapabilityDetector.HasWirelessAdapter(
            [NetworkInterfaceType.Ethernet, NetworkInterfaceType.Loopback]));
        Assert.False(SystemCapabilityDetector.HasWirelessAdapter([]));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void ProjectionSupported_NeedsTwoTargets(int targets, bool expected)
    {
        Assert.Equal(expected, SystemCapabilityDetector.ProjectionSupported(targets));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BatteryPresent_FollowsThePowerStatusSnapshot(bool present)
    {
        var status = new PowerStatusInfo { IsBatteryPresent = present };

        Assert.Equal(present, SystemCapabilityDetector.BatteryPresent(status));
    }
}
