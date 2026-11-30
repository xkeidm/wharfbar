using WharfBar.Models;
using WharfBar.Services;
using Xunit;

namespace WharfBar.Tests;

public class TrayMirrorOrderTests
{
    [Fact]
    public void UniqueKeys_KeepsEveryButton_WithUniqueKeysInOrder()
    {
        IReadOnlyList<string> keys = TrayMirrorOrder.UniqueKeys(
            ["Discord", "", "Discord", "EarTrumpet: 42%", null]);

        Assert.Equal(5, keys.Count);
        Assert.Equal("Discord", keys[0]);
        Assert.Equal("\0#1", keys[1]);
        Assert.NotEqual(keys[0], keys[2]);
        Assert.Contains("#2", keys[2], StringComparison.Ordinal);
        Assert.Equal("EarTrumpet: 42%", keys[3]);
        Assert.Equal("\0#4", keys[4]);
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void UniqueKeys_NoSuffixWhenNamesAreAlreadyUnique()
    {
        Assert.Equal(["A", "B", "C"], TrayMirrorOrder.UniqueKeys(["A", "B", "C"]));
    }

    [Fact]
    public void UniqueKeys_TrimsNamesSoPersistedTooltipKeysStillMatch()
    {
        Assert.Equal(["Steam"], TrayMirrorOrder.UniqueKeys([" Steam "]));
    }

    [Fact]
    public void UniqueByKey_KeepsFirstAndDropsDuplicates()
    {
        var items = new List<TrayMirrorItem>
        {
            new("a", 1, 0, "A", null),
            new("b", 2, 1, "B", null),
            new("a", 3, 2, "A2", null),
            new("c", 4, 3, "C", null),
        };

        IReadOnlyList<TrayMirrorItem> unique = TrayMirrorOrder.UniqueByKey(items);

        Assert.Equal(["a", "b", "c"], unique.Select(static i => i.Key).ToList());
        Assert.Equal("A", unique[0].Tooltip);
    }

    [Fact]
    public void SyncOrder_MovingEarlierItemToEnd_DoesNotThrow()
    {
        // Repro of the crash shape: RemoveAt(0) then Insert(target) with target == old Count-1.
        var items = new List<object> { "A", "B", "C" };

        TrayMirrorOrder.SyncOrder(items, ["B", "C", "A"]);

        Assert.Equal(["B", "C", "A"], items);
    }

    [Fact]
    public void SyncOrder_WhenDesiredLongerThanItems_ClampsInsert()
    {
        // Duplicate keys left one host in Items while desired indexes past Count.
        var host = new object();
        var items = new List<object> { host };

        TrayMirrorOrder.SyncOrder(items, [host, host]);

        Assert.Single(items);
        Assert.Same(host, items[0]);
    }

    [Fact]
    public void SyncOrder_ReordersWithoutClear()
    {
        var a = new object();
        var b = new object();
        var c = new object();
        var items = new List<object> { a, b, c };

        TrayMirrorOrder.SyncOrder(items, [c, a, b]);

        Assert.Equal([c, a, b], items);
    }

    // --- Saved strip order (topBar.trayOrder) ---

    [Fact]
    public void NormalizeKeys_DropsEmptyAndDuplicateKeys()
    {
        IReadOnlyList<string> keys = TrayMirrorOrder.NormalizeKeys(
            [" Discord ", "", "   ", null, "Discord", "Steam", "Steam"]);

        Assert.Equal(["Discord", "Steam"], keys);

        Assert.Empty(TrayMirrorOrder.NormalizeKeys(null));
    }

    [Fact]
    public void MergeSavedOrder_KnownKeysKeepTheSavedOrder()
    {
        IReadOnlyList<string> merged = TrayMirrorOrder.MergeSavedOrder(
            ["A", "B", "C"],
            ["C", "A", "B"]);

        Assert.Equal(["C", "A", "B"], merged);
    }

    [Fact]
    public void MergeSavedOrder_UnknownKeysAreAppendedInLiveTrayOrder()
    {
        IReadOnlyList<string> merged = TrayMirrorOrder.MergeSavedOrder(
            ["A", "New1", "B", "New2"],
            ["B", "A"]);

        Assert.Equal(["B", "A", "New1", "New2"], merged);
    }

    [Fact]
    public void MergeSavedOrder_DoesNotInventSavedKeysThatAreGone()
    {
        IReadOnlyList<string> merged = TrayMirrorOrder.MergeSavedOrder(
            ["A", "B"],
            ["Gone", "B", "A"]);

        Assert.Equal(["B", "A"], merged);
    }

    [Fact]
    public void MergeSavedOrder_ExcludesKeysParkedInTheOverflowPill()
    {
        IReadOnlyList<string> merged = TrayMirrorOrder.MergeSavedOrder(
            ["A", "Parked", "B"],
            ["Parked", "A", "B"],
            boxedKeys: ["Parked"]);

        Assert.Equal(["A", "B"], merged);
    }

    [Fact]
    public void MergeSavedOrder_ToleratesDuplicateSavedEntries()
    {
        IReadOnlyList<string> merged = TrayMirrorOrder.MergeSavedOrder(
            ["A", "B"],
            ["B", "B", "A", "A"]);

        Assert.Equal(["B", "A"], merged);
    }

    [Fact]
    public void OrderByKeys_AppliesTheMergedOrderWithoutLosingItems()
    {
        var a = new TrayMirrorItem("A", 1, 0, "A", null);
        var b = new TrayMirrorItem("B", 2, 1, "B", null);
        var c = new TrayMirrorItem("C", 3, 2, "C", null);

        IReadOnlyList<TrayMirrorItem> ordered = TrayMirrorOrder.OrderByKeys([a, b, c], ["C", "A", "B"]);

        Assert.Equal(["C", "A", "B"], ordered.Select(static i => i.Key).ToList());
    }

    [Fact]
    public void OrderByKeys_KeepsAnItemTheOrderDidNotMention()
    {
        // Defensive: a merge bug must not drop an icon from the bar.
        var a = new TrayMirrorItem("A", 1, 0, "A", null);
        var b = new TrayMirrorItem("B", 2, 1, "B", null);

        IReadOnlyList<TrayMirrorItem> ordered = TrayMirrorOrder.OrderByKeys([a, b], ["B"]);

        Assert.Equal(["B", "A"], ordered.Select(static i => i.Key).ToList());
    }

    // --- Drag-to-reorder insertion math ---

    private static IReadOnlyList<TrayMirrorOrder.TrayStripSlot> Slots(params (string Key, double Left, double Width)[] slots) =>
        slots.Select(static s => new TrayMirrorOrder.TrayStripSlot(s.Key, s.Left, s.Width)).ToList();

    [Fact]
    public void ResolveInsertionIndex_SkipsTheDraggedSlot()
    {
        // A(0..30) B(30..60) C(60..90), dragging A: pointer on A's own center is between the
        // others' gaps, not "after A" (the dragged slot must not chase the pointer).
        IReadOnlyList<TrayMirrorOrder.TrayStripSlot> slots = Slots(("A", 0, 30), ("B", 30, 30), ("C", 60, 30));

        Assert.Equal(0, TrayMirrorOrder.ResolveInsertionIndex(slots, "A", pointerX: 10));
        Assert.Equal(1, TrayMirrorOrder.ResolveInsertionIndex(slots, "A", pointerX: 50));
        Assert.Equal(2, TrayMirrorOrder.ResolveInsertionIndex(slots, "A", pointerX: 100));
    }

    [Fact]
    public void ResolveInsertionIndex_UnknownDraggedKeyIsMinusOne()
    {
        IReadOnlyList<TrayMirrorOrder.TrayStripSlot> slots = Slots(("A", 0, 30), ("B", 30, 30));

        Assert.Equal(-1, TrayMirrorOrder.ResolveInsertionIndex(slots, "Missing", pointerX: 10));
    }

    [Fact]
    public void InsertionEdge_ReturnsThePushedIconLeftOrTheLastRight()
    {
        IReadOnlyList<TrayMirrorOrder.TrayStripSlot> slots = Slots(("A", 0, 30), ("B", 30, 30), ("C", 60, 30));

        // Dragging B to the front: the line sits at A's left edge.
        Assert.Equal(0d, TrayMirrorOrder.InsertionEdge(slots, "B", 0));

        // Dragging B to the end: the line sits at C's right edge.
        Assert.Equal(90d, TrayMirrorOrder.InsertionEdge(slots, "B", 2));
    }

    [Fact]
    public void MoveToInsertion_ReordersAndReportsInvalidOrUnchangedMoves()
    {
        var order = new List<string> { "A", "B", "C" };

        Assert.True(TrayMirrorOrder.MoveToInsertion(order, "A", insertAt: 2));
        Assert.Equal(["B", "C", "A"], order);

        Assert.False(TrayMirrorOrder.MoveToInsertion(order, "A", insertAt: 2));
        Assert.False(TrayMirrorOrder.MoveToInsertion(order, "Missing", insertAt: 0));
        Assert.False(TrayMirrorOrder.MoveToInsertion(order, null, insertAt: 0));
    }

    [Fact]
    public void MoveToInsertion_ClampsAnOutOfRangeGap()
    {
        // The resolver never emits a gap past the end; the helper still clamps instead of throwing.
        var noChange = new List<string> { "A", "B", "C" };
        Assert.False(TrayMirrorOrder.MoveToInsertion(noChange, "C", insertAt: 99));
        Assert.Equal(["A", "B", "C"], noChange);

        var movedToEnd = new List<string> { "A", "B", "C" };
        Assert.True(TrayMirrorOrder.MoveToInsertion(movedToEnd, "A", insertAt: 99));
        Assert.Equal(["B", "C", "A"], movedToEnd);
    }
}
