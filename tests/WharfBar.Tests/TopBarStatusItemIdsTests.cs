using WharfBar.Models;
using Xunit;

namespace WharfBar.Tests;

public class TopBarStatusItemIdsTests
{
    [Fact]
    public void DefaultOrder_TurnsVolumeAndBrightnessOn_KeepsMediaInTheCatalogOnly()
    {
        Assert.Contains(TopBarStatusItemIds.Volume, TopBarStatusItemIds.DefaultOrder);
        Assert.Contains(TopBarStatusItemIds.Brightness, TopBarStatusItemIds.DefaultOrder);
        Assert.DoesNotContain(TopBarStatusItemIds.Media, TopBarStatusItemIds.DefaultOrder);

        var catalog = TopBarStatusItemIds.CatalogOrder.ToList();
        int volume = catalog.IndexOf(TopBarStatusItemIds.Volume);
        Assert.Equal(TopBarStatusItemIds.Brightness, catalog[volume + 1]);

        foreach (string id in TopBarStatusItemIds.DefaultOrder)
        {
            Assert.Contains(id, catalog);
        }
    }

    [Fact]
    public void DefaultOrder_FollowsTheWindowsTrayCornerOrder()
    {
        Assert.Equal(
            [
                TopBarStatusItemIds.TrayMirror,
                TopBarStatusItemIds.TrayOverflow,
                TopBarStatusItemIds.Volume,
                TopBarStatusItemIds.Brightness,
                TopBarStatusItemIds.Network,
                TopBarStatusItemIds.WharfBeing,
                TopBarStatusItemIds.Battery,
                TopBarStatusItemIds.ControlCenter,
                TopBarStatusItemIds.DateTime,
                TopBarStatusItemIds.Notifications,
            ],
            TopBarStatusItemIds.DefaultOrder);
    }

    [Fact]
    public void CatalogOrder_ContainsWharfBeing_RightAfterNetwork_BeforeBattery()
    {
        var catalog = TopBarStatusItemIds.CatalogOrder.ToList();
        int network = catalog.IndexOf(TopBarStatusItemIds.Network);
        Assert.True(network >= 0);
        Assert.Equal(TopBarStatusItemIds.WharfBeing, catalog[network + 1]);
        Assert.Equal(TopBarStatusItemIds.Battery, catalog[network + 2]);
        Assert.Contains(TopBarStatusItemIds.WharfBeing, TopBarStatusItemIds.DefaultOrder);
        Assert.True(TopBarStatusItemIds.IsKnown(TopBarStatusItemIds.WharfBeing));
    }

    [Fact]
    public void EnsureWharfBeing_InsertsAfterNetwork()
    {
        var items = new List<string>
        {
            TopBarStatusItemIds.Network,
            TopBarStatusItemIds.Battery,
            TopBarStatusItemIds.DateTime,
        };
        TopBarStatusItemIds.EnsureWharfBeing(items);
        Assert.Equal(
            [
                TopBarStatusItemIds.Network,
                TopBarStatusItemIds.WharfBeing,
                TopBarStatusItemIds.Battery,
                TopBarStatusItemIds.DateTime,
            ],
            items);
    }

    [Fact]
    public void EnsureWharfBeing_InsertsBeforeBattery_WhenNetworkIsHidden()
    {
        var items = new List<string>
        {
            TopBarStatusItemIds.DateTime,
            TopBarStatusItemIds.Battery,
        };
        TopBarStatusItemIds.EnsureWharfBeing(items);
        Assert.Equal(
            [TopBarStatusItemIds.DateTime, TopBarStatusItemIds.WharfBeing, TopBarStatusItemIds.Battery],
            items);
    }

    [Fact]
    public void EnsureWharfBeing_Appends_WhenNeitherNeighborIsPresent()
    {
        var items = new List<string> { TopBarStatusItemIds.DateTime, TopBarStatusItemIds.Notifications };
        TopBarStatusItemIds.EnsureWharfBeing(items);
        Assert.Equal(
            [TopBarStatusItemIds.DateTime, TopBarStatusItemIds.Notifications, TopBarStatusItemIds.WharfBeing],
            items);
    }

    [Fact]
    public void EnsureWharfBeing_NoOp_WhenAlreadyPresent()
    {
        var items = new List<string>
        {
            TopBarStatusItemIds.Network,
            TopBarStatusItemIds.WharfBeing,
            TopBarStatusItemIds.Battery,
        };
        TopBarStatusItemIds.EnsureWharfBeing(items);
        Assert.Equal(
            [TopBarStatusItemIds.Network, TopBarStatusItemIds.WharfBeing, TopBarStatusItemIds.Battery],
            items);
    }

    [Fact]
    public void InsertInCatalogOrder_ReenablesWharfBeingBetweenNetworkAndBattery()
    {
        var items = TopBarStatusItemIds.DefaultOrder
            .Where(id => id != TopBarStatusItemIds.WharfBeing)
            .ToList();

        List<string> placed = TopBarStatusItemIds.InsertInCatalogOrder(items, TopBarStatusItemIds.WharfBeing);

        int inserted = placed.IndexOf(TopBarStatusItemIds.WharfBeing);
        Assert.Equal(TopBarStatusItemIds.Network, placed[inserted - 1]);
        Assert.Equal(TopBarStatusItemIds.Battery, placed[inserted + 1]);
        Assert.Equal(TopBarStatusItemIds.DefaultOrder, placed);
    }

    [Fact]
    public void IsLegacyDefault_TrueForTheOldUntouchedOrder()
    {
        Assert.True(TopBarStatusItemIds.IsLegacyDefault(TopBarStatusItemIds.LegacyDefaultOrder));
        Assert.True(TopBarStatusItemIds.IsLegacyDefault(TopBarStatusItemIds.LegacyDefaultOrder.ToList()));
    }

    [Fact]
    public void IsLegacyDefault_FalseForTheNewDefaultAndCustomOrders()
    {
        Assert.False(TopBarStatusItemIds.IsLegacyDefault(TopBarStatusItemIds.DefaultOrder));
        Assert.False(TopBarStatusItemIds.IsLegacyDefault(
            [TopBarStatusItemIds.Battery, TopBarStatusItemIds.DateTime, TopBarStatusItemIds.Network]));
        Assert.False(TopBarStatusItemIds.IsLegacyDefault(null));
        Assert.False(TopBarStatusItemIds.IsLegacyDefault(
            TopBarStatusItemIds.LegacyDefaultOrder.Take(3).ToList()));
    }

    [Fact]
    public void Normalize_KeepsSavedVolumeBrightnessMedia()
    {
        var saved = new List<string>
        {
            TopBarStatusItemIds.DateTime,
            TopBarStatusItemIds.Volume,
            TopBarStatusItemIds.Brightness,
            TopBarStatusItemIds.Media,
            TopBarStatusItemIds.Battery,
        };
        Assert.Equal(saved, TopBarStatusItemIds.Normalize(saved));
    }

    [Fact]
    public void InsertInCatalogOrder_ReenablesMediaBetweenNeighbors()
    {
        List<string> placed = TopBarStatusItemIds.InsertInCatalogOrder(
            TopBarStatusItemIds.DefaultOrder.ToList(),
            TopBarStatusItemIds.Media);
        int media = placed.IndexOf(TopBarStatusItemIds.Media);
        Assert.True(media > placed.IndexOf(TopBarStatusItemIds.ControlCenter));
        Assert.True(media < placed.IndexOf(TopBarStatusItemIds.DateTime));
    }

    [Fact]
    public void InsertInCatalogOrder_KeepsCustomOrderAroundTheNewItem()
    {
        var custom = new List<string>
        {
            TopBarStatusItemIds.Battery,
            TopBarStatusItemIds.DateTime,
            TopBarStatusItemIds.Network,
        };

        List<string> placed = TopBarStatusItemIds.InsertInCatalogOrder(custom, TopBarStatusItemIds.Volume);

        Assert.Equal(
            [
                TopBarStatusItemIds.Battery,
                TopBarStatusItemIds.DateTime,
                TopBarStatusItemIds.Volume,
                TopBarStatusItemIds.Network,
            ],
            placed);
    }

    [Fact]
    public void Normalize_KeepsMedia_WhenPresent()
    {
        var items = new List<string> { TopBarStatusItemIds.Media, TopBarStatusItemIds.Battery };
        var normalized = TopBarStatusItemIds.Normalize(items);
        Assert.Contains(TopBarStatusItemIds.Media, normalized);
    }

    [Fact]
    public void EnsureMedia_InsertsAfterBrightness()
    {
        var items = new List<string>
        {
            TopBarStatusItemIds.Volume,
            TopBarStatusItemIds.Brightness,
            TopBarStatusItemIds.Network,
        };
        TopBarStatusItemIds.EnsureMedia(items);
        Assert.Equal(
            [TopBarStatusItemIds.Volume, TopBarStatusItemIds.Brightness, TopBarStatusItemIds.Media, TopBarStatusItemIds.Network],
            items);
    }

    [Fact]
    public void EnsureMedia_InsertsAfterVolume_WhenBrightnessMissing()
    {
        var items = new List<string>
        {
            TopBarStatusItemIds.Volume,
            TopBarStatusItemIds.Network,
        };
        TopBarStatusItemIds.EnsureMedia(items);
        Assert.Equal([TopBarStatusItemIds.Volume, TopBarStatusItemIds.Media, TopBarStatusItemIds.Network], items);
    }

    [Fact]
    public void EnsureMedia_Appends_WhenNeitherPresent()
    {
        var items = new List<string> { TopBarStatusItemIds.DateTime };
        TopBarStatusItemIds.EnsureMedia(items);
        Assert.Equal([TopBarStatusItemIds.DateTime, TopBarStatusItemIds.Media], items);
    }

    [Fact]
    public void EnsureMedia_NoOp_WhenAlreadyPresent()
    {
        var items = new List<string>
        {
            TopBarStatusItemIds.Network,
            TopBarStatusItemIds.Media,
            TopBarStatusItemIds.Battery,
        };
        TopBarStatusItemIds.EnsureMedia(items);
        Assert.Equal([TopBarStatusItemIds.Network, TopBarStatusItemIds.Media, TopBarStatusItemIds.Battery], items);
    }

    [Fact]
    public void DefaultOrder_ContainsTrayMirror_BeforeTrayOverflow()
    {
        var order = TopBarStatusItemIds.DefaultOrder.ToList();
        int trayOverflowIndex = order.IndexOf(TopBarStatusItemIds.TrayOverflow);
        Assert.True(trayOverflowIndex > 0);
        Assert.Equal(TopBarStatusItemIds.TrayMirror, order[trayOverflowIndex - 1]);
    }

    [Fact]
    public void EnsureTrayMirror_InsertsBeforeTrayOverflow()
    {
        var items = new List<string>
        {
            TopBarStatusItemIds.DateTime,
            TopBarStatusItemIds.TrayOverflow,
            TopBarStatusItemIds.Battery,
        };
        TopBarStatusItemIds.EnsureTrayMirror(items);
        Assert.Equal(
            [TopBarStatusItemIds.DateTime, TopBarStatusItemIds.TrayMirror, TopBarStatusItemIds.TrayOverflow, TopBarStatusItemIds.Battery],
            items);
    }

    [Fact]
    public void EnsureTrayMirror_Appends_WhenTrayOverflowMissing()
    {
        var items = new List<string> { TopBarStatusItemIds.DateTime };
        TopBarStatusItemIds.EnsureTrayMirror(items);
        Assert.Equal([TopBarStatusItemIds.DateTime, TopBarStatusItemIds.TrayMirror], items);
    }

    [Fact]
    public void EnsureTrayMirror_NoOp_WhenAlreadyPresent()
    {
        var items = new List<string> { TopBarStatusItemIds.TrayMirror, TopBarStatusItemIds.TrayOverflow };
        TopBarStatusItemIds.EnsureTrayMirror(items);
        Assert.Equal([TopBarStatusItemIds.TrayMirror, TopBarStatusItemIds.TrayOverflow], items);
    }

    [Fact]
    public void Move_OntoTheNextItem_SwapsWithIt()
    {
        var items = new List<string>
        {
            TopBarStatusItemIds.DateTime,
            TopBarStatusItemIds.Notifications,
            TopBarStatusItemIds.Network,
        };

        Assert.True(TopBarStatusItemIds.Move(
            items,
            TopBarStatusItemIds.DateTime,
            TopBarStatusItemIds.Notifications));
        Assert.Equal(
            [
                TopBarStatusItemIds.Notifications,
                TopBarStatusItemIds.DateTime,
                TopBarStatusItemIds.Network,
            ],
            items);
    }

    [Fact]
    public void Move_OntoThePreviousItem_SwapsWithIt()
    {
        var items = new List<string>
        {
            TopBarStatusItemIds.DateTime,
            TopBarStatusItemIds.Notifications,
            TopBarStatusItemIds.Network,
        };

        Assert.True(TopBarStatusItemIds.Move(
            items,
            TopBarStatusItemIds.Notifications,
            TopBarStatusItemIds.DateTime));
        Assert.Equal(
            [
                TopBarStatusItemIds.Notifications,
                TopBarStatusItemIds.DateTime,
                TopBarStatusItemIds.Network,
            ],
            items);
    }

    [Fact]
    public void Move_OntoTheLastItem_BecomesLast()
    {
        var items = new List<string>
        {
            TopBarStatusItemIds.DateTime,
            TopBarStatusItemIds.Notifications,
            TopBarStatusItemIds.Network,
            TopBarStatusItemIds.Battery,
        };

        Assert.True(TopBarStatusItemIds.Move(
            items,
            TopBarStatusItemIds.DateTime,
            TopBarStatusItemIds.Battery));
        Assert.Equal(
            [
                TopBarStatusItemIds.Notifications,
                TopBarStatusItemIds.Network,
                TopBarStatusItemIds.Battery,
                TopBarStatusItemIds.DateTime,
            ],
            items);
    }

    [Fact]
    public void Move_WhenTargetIsTheDraggedItem_LeavesOrder()
    {
        var items = new List<string>
        {
            TopBarStatusItemIds.DateTime,
            TopBarStatusItemIds.Network,
        };
        var before = items.ToList();

        Assert.False(TopBarStatusItemIds.Move(
            items,
            TopBarStatusItemIds.DateTime,
            TopBarStatusItemIds.DateTime));
        Assert.Equal(before, items);
    }

    [Fact]
    public void Move_WhenIdIsMissing_LeavesOrder()
    {
        var items = new List<string>
        {
            TopBarStatusItemIds.DateTime,
            TopBarStatusItemIds.Network,
        };
        var before = items.ToList();

        Assert.False(TopBarStatusItemIds.Move(items, TopBarStatusItemIds.Battery, TopBarStatusItemIds.Network));
        Assert.False(TopBarStatusItemIds.Move(items, TopBarStatusItemIds.DateTime, TopBarStatusItemIds.Battery));
        Assert.Equal(before, items);
    }

    [Fact]
    public void ShowAll_FromDefaultOrder_EqualsCatalogOrder()
    {
        Assert.Equal(
            TopBarStatusItemIds.CatalogOrder.ToList(),
            TopBarStatusItemIds.ShowAll(TopBarStatusItemIds.DefaultOrder));
    }

    [Fact]
    public void ShowAll_KeepsCustomOrder_AndInsertsMissingBesideNeighbors()
    {
        var custom = new List<string>
        {
            TopBarStatusItemIds.Battery,
            TopBarStatusItemIds.DateTime,
            TopBarStatusItemIds.Network,
        };

        List<string> all = TopBarStatusItemIds.ShowAll(custom);

        Assert.Equal(TopBarStatusItemIds.CatalogOrder.Count, all.Count);
        Assert.All(TopBarStatusItemIds.CatalogOrder, id => Assert.Contains(id, all));

        // The user's relative order survives; the inserted ids do not displace each other.
        Assert.True(all.IndexOf(TopBarStatusItemIds.Battery) < all.IndexOf(TopBarStatusItemIds.DateTime));
        Assert.True(all.IndexOf(TopBarStatusItemIds.DateTime) < all.IndexOf(TopBarStatusItemIds.Network));
        Assert.Single(all, id => id == TopBarStatusItemIds.Volume);
        Assert.Single(all, id => id == TopBarStatusItemIds.Media);
    }

    [Fact]
    public void ShowAll_WhenEveryCatalogIdIsPresent_LeavesOrder()
    {
        var custom = TopBarStatusItemIds.CatalogOrder.Reverse().ToList();
        Assert.Equal(custom, TopBarStatusItemIds.ShowAll(custom));
    }

    [Fact]
    public void ResolveInsertionIndex_SkipsDraggedSlot_AndAppendsPastTheLastNeighbor()
    {
        IReadOnlyList<TopBarStatusItemIds.StatusStripSlot> slots =
        [
            new(TopBarStatusItemIds.DateTime, 0, 40),
            new(TopBarStatusItemIds.Notifications, 44, 20),
            new(TopBarStatusItemIds.Network, 68, 20),
        ];

        Assert.Equal(2, TopBarStatusItemIds.ResolveInsertionIndex(slots, TopBarStatusItemIds.DateTime, 90));
        Assert.Equal(0, TopBarStatusItemIds.ResolveInsertionIndex(slots, TopBarStatusItemIds.DateTime, 10));
        Assert.Equal(1, TopBarStatusItemIds.ResolveInsertionIndex(slots, TopBarStatusItemIds.DateTime, 60));
        Assert.Equal(
            1,
            TopBarStatusItemIds.ResolveInsertionIndex(slots, TopBarStatusItemIds.Notifications, 54));
        Assert.Equal(-1, TopBarStatusItemIds.ResolveInsertionIndex(slots, TopBarStatusItemIds.Battery, 10));
    }

    [Fact]
    public void MoveToInsertion_OntoTheNextGap_SwapsWithTheNextVisibleItem()
    {
        var items = new List<string>
        {
            TopBarStatusItemIds.DateTime,
            TopBarStatusItemIds.Notifications,
            TopBarStatusItemIds.Network,
        };

        Assert.True(TopBarStatusItemIds.MoveToInsertion(items, TopBarStatusItemIds.DateTime, items, 1));
        Assert.Equal(
            [
                TopBarStatusItemIds.Notifications,
                TopBarStatusItemIds.DateTime,
                TopBarStatusItemIds.Network,
            ],
            items);
    }

    [Fact]
    public void MoveToInsertion_PastTheLastVisibleItem_BecomesLast()
    {
        var items = new List<string>
        {
            TopBarStatusItemIds.DateTime,
            TopBarStatusItemIds.Notifications,
            TopBarStatusItemIds.Network,
            TopBarStatusItemIds.Battery,
        };

        Assert.True(TopBarStatusItemIds.MoveToInsertion(items, TopBarStatusItemIds.DateTime, items, 3));
        Assert.Equal(
            [
                TopBarStatusItemIds.Notifications,
                TopBarStatusItemIds.Network,
                TopBarStatusItemIds.Battery,
                TopBarStatusItemIds.DateTime,
            ],
            items);
    }

    [Fact]
    public void MoveToInsertion_SameGap_LeavesOrder()
    {
        var items = new List<string>
        {
            TopBarStatusItemIds.DateTime,
            TopBarStatusItemIds.Network,
        };
        var before = items.ToList();

        Assert.False(TopBarStatusItemIds.MoveToInsertion(items, TopBarStatusItemIds.DateTime, items, 0));
        Assert.Equal(before, items);
    }

    [Fact]
    public void MoveToInsertion_KeepsHiddenIds_WhenTheVisibleOrderChanges()
    {
        var items = new List<string>
        {
            TopBarStatusItemIds.DateTime,
            TopBarStatusItemIds.Volume,
            TopBarStatusItemIds.Network,
        };
        IReadOnlyList<string> visible =
        [
            TopBarStatusItemIds.DateTime,
            TopBarStatusItemIds.Network,
        ];

        Assert.True(TopBarStatusItemIds.MoveToInsertion(
            items,
            TopBarStatusItemIds.Network,
            visible,
            0));
        Assert.Equal(
            [
                TopBarStatusItemIds.Network,
                TopBarStatusItemIds.DateTime,
                TopBarStatusItemIds.Volume,
            ],
            items);
    }
}
