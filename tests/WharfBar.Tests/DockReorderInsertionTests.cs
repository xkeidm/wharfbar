using WharfBar.Services;
using Xunit;

namespace WharfBar.Tests;

public class DockReorderInsertionTests
{
    // Four settled slots, each 40 DIP wide with a 4 DIP gap: centers at 20, 64, 108, 152.
    private static readonly double[] Centers = [20d, 64d, 108d, 152d];

    [Fact]
    public void InsertionIndexFromAxis_NoSlots_IsZero()
    {
        Assert.Equal(0, DockReorder.InsertionIndexFromAxis(500d, [], 0));
        Assert.Equal(0, DockReorder.InsertionIndexFromAxis(-10d, Centers, 0));
    }

    [Fact]
    public void InsertionIndexFromAxis_BeforeTheFirstCenter_InsertsFirst()
    {
        Assert.Equal(0, DockReorder.InsertionIndexFromAxis(0d, Centers, 4));
        Assert.Equal(0, DockReorder.InsertionIndexFromAxis(19d, Centers, 4));
    }

    [Fact]
    public void InsertionIndexFromAxis_PastTheLastCenter_Appends()
    {
        Assert.Equal(4, DockReorder.InsertionIndexFromAxis(153d, Centers, 4));
        Assert.Equal(4, DockReorder.InsertionIndexFromAxis(9000d, Centers, 4));
    }

    [Theory]
    [InlineData(20d, 0)]   // on slot 0's center: still before it
    [InlineData(41d, 0)]   // just before the halfway point of slot 0 -> slot 1
    [InlineData(42d, 1)]   // exact halfway rounds up
    [InlineData(64d, 1)]   // on slot 1's center: still before its own slot
    [InlineData(108d, 2)]
    [InlineData(152d, 3)]  // exactly on the last center: before the last slot
    public void InsertionIndexFromAxis_RoundsToTheNearestSlotBoundary(double axis, int expected)
    {
        Assert.Equal(expected, DockReorder.InsertionIndexFromAxis(axis, Centers, 4));
    }

    [Fact]
    public void InsertionIndexFromAxis_ShorterCountUsesOnlyTheListedCenters()
    {
        // Two settled slots, four measured centers: the tail must not produce index 3.
        Assert.Equal(2, DockReorder.InsertionIndexFromAxis(130d, Centers, 2));
    }

    [Fact]
    public void InsertionIndexFromAxis_DegenerateCenters_DoesNotDivideByZero()
    {
        double[] duplicated = [10d, 10d, 40d];

        Assert.Equal(0, DockReorder.InsertionIndexFromAxis(10d, duplicated, 3));
        Assert.Equal(2, DockReorder.InsertionIndexFromAxis(40d, duplicated, 3));
        Assert.Equal(3, DockReorder.InsertionIndexFromAxis(41d, duplicated, 3));
    }

    [Fact]
    public void InsertionIndexFromAxis_FewerCentersThanCount_StaysInRange()
    {
        int index = DockReorder.InsertionIndexFromAxis(100d, [20d], 4);

        Assert.Equal(1, index);
    }
}
