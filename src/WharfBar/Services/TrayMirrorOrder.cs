using System.Collections;
using WharfBar.Models;

namespace WharfBar.Services;

/// <summary>
/// Pure tray-mirror list order helpers (unit-tested; no window access).
/// Keeps ApplyTrayMirror from Insert-index crashes when UIA publishes duplicate
/// keys or RemoveAt shrinks the collection before Insert.
/// </summary>
internal static class TrayMirrorOrder
{
    /// <summary>
    /// Prefix separator for index-suffixed keys. The UIA tray exposes unnamed buttons (no
    /// tooltip) and sometimes two buttons with the same name; a bare name/empty key would make
    /// them collide — <see cref="UniqueByKey"/> would silently drop all but the first and the
    /// bar would show fewer icons than the tray.
    /// <para>
    /// Limitation: the suffix is the button's current tray index, so unnamed/repeated keys are
    /// stable only while the tray order is. If a button before it appears or disappears, the
    /// same physical button gets a different <c>\0#index</c> key. Only the plain tooltip-name
    /// keys (the common case) can be persisted in <c>topBar.trayOverflowIcons</c> / matched across
    /// polls; dragging an unnamed button out of the box is not stable across reorders and is
    /// accepted as a known cost of not inventing synthetic identities for buttons UIA does not
    /// name.
    /// </para>
    /// </summary>
    internal const char KeySuffixSeparator = '\0';

    /// <summary>
    /// One unique mirror key per tray button, in tray order. A unique name is kept as-is
    /// (persisted overflow keys are tooltip names); unnamed buttons and repeated names get
    /// <c>name\0#index</c> / <c>\0#index</c> so no button is lost to de-duplication. The index is
    /// the tray position at read time: those keys change when the tray order changes (see
    /// <see cref="KeySuffixSeparator"/>), while a unique tooltip name stays stable.
    /// </summary>
    internal static IReadOnlyList<string> UniqueKeys(IReadOnlyList<string?> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var keys = new List<string>(names.Count);
        for (int i = 0; i < names.Count; i++)
        {
            string name = names[i]?.Trim() ?? string.Empty;
            if (name.Length == 0)
            {
                keys.Add($"{KeySuffixSeparator}#{i}");
                continue;
            }

            keys.Add(seen.Add(name) ? name : $"{name}{KeySuffixSeparator}#{i}");
        }

        return keys;
    }

    internal static IReadOnlyList<TrayMirrorItem> UniqueByKey(IEnumerable<TrayMirrorItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var unique = new List<TrayMirrorItem>();
        foreach (TrayMirrorItem item in items)
        {
            if (seen.Add(item.Key))
            {
                unique.Add(item);
            }
        }

        return unique;
    }

    /// <summary>
    /// Moves each desired item to index <c>i</c>. Desired is de-duplicated by reference;
    /// Insert is clamped to <c>[0, items.Count]</c> after any RemoveAt.
    /// </summary>
    internal static void SyncOrder(IList items, IReadOnlyList<object> desired)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(desired);

        var uniqueDesired = new List<object>(desired.Count);
        foreach (object host in desired)
        {
            if (!ContainsRef(uniqueDesired, host))
            {
                uniqueDesired.Add(host);
            }
        }

        for (int i = 0; i < uniqueDesired.Count; i++)
        {
            object host = uniqueDesired[i];
            int current = IndexOfRef(items, host);
            if (current == i)
            {
                continue;
            }

            if (current >= 0)
            {
                items.RemoveAt(current);
            }

            items.Insert(Math.Min(i, items.Count), host);
        }
    }

    /// <summary>
    /// Normalizes a persisted key list (the saved strip order, and reuseable for box membership):
    /// trims, drops empty entries and removes duplicates while keeping the first occurrence.
    /// </summary>
    internal static IReadOnlyList<string> NormalizeKeys(IEnumerable<string?>? keys)
    {
        var result = new List<string>();
        if (keys is null)
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? raw in keys)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string key = raw.Trim();
            if (seen.Add(key))
            {
                result.Add(key);
            }
        }

        return result;
    }

    /// <summary>
    /// Merges the saved strip order with the live tray keys for one mirror publish:
    /// <list type="number">
    /// <item>saved keys that the tray still exposes, in saved order;</item>
    /// <item>live keys that are not saved yet (a new tray app), appended in live tray order;</item>
    /// <item>unknown saved keys (the app is gone) and keys parked in the overflow pill
    /// (<paramref name="boxedKeys"/>) are dropped.</item>
    /// </list>
    /// Pure: the caller hands in the keys as the mirror reads them (<see cref="UniqueKeys"/>), so
    /// this never invents identities.
    /// </summary>
    internal static IReadOnlyList<string> MergeSavedOrder(
        IReadOnlyList<string> liveKeys,
        IEnumerable<string?>? savedOrder,
        IEnumerable<string?>? boxedKeys = null)
    {
        ArgumentNullException.ThrowIfNull(liveKeys);

        var live = new HashSet<string>(NormalizeKeys(liveKeys), StringComparer.Ordinal);
        var boxed = new HashSet<string>(NormalizeKeys(boxedKeys), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>(liveKeys.Count);
        foreach (string key in NormalizeKeys(savedOrder))
        {
            if (boxed.Contains(key) || !live.Contains(key))
            {
                continue;
            }

            if (seen.Add(key))
            {
                result.Add(key);
            }
        }

        foreach (string key in liveKeys)
        {
            if (string.IsNullOrWhiteSpace(key) || boxed.Contains(key))
            {
                continue;
            }

            if (seen.Add(key))
            {
                result.Add(key);
            }
        }

        return result;
    }

    /// <summary>
    /// Applies an already merged key order to a snapshot: items not named in
    /// <paramref name="orderedKeys"/> keep their relative position at the end (never dropped, so a
    /// merge bug cannot hide an icon).
    /// </summary>
    internal static IReadOnlyList<TrayMirrorItem> OrderByKeys(
        IReadOnlyList<TrayMirrorItem> items,
        IReadOnlyList<string> orderedKeys)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(orderedKeys);

        var byKey = new Dictionary<string, TrayMirrorItem>(StringComparer.Ordinal);
        foreach (TrayMirrorItem item in items)
        {
            byKey.TryAdd(item.Key, item);
        }

        var ordered = new List<TrayMirrorItem>(items.Count);
        foreach (string key in orderedKeys)
        {
            if (byKey.Remove(key, out TrayMirrorItem? item))
            {
                ordered.Add(item);
            }
        }

        foreach (TrayMirrorItem item in items)
        {
            if (byKey.Remove(item.Key, out TrayMirrorItem? leftover))
            {
                ordered.Add(leftover);
            }
        }

        return ordered;
    }

    /// <summary>One visible mirror slot on the bar, in the ItemsControl's coordinate space.</summary>
    internal readonly record struct TrayStripSlot(string Key, double Left, double Width);

    /// <summary>
    /// Where <paramref name="draggedKey"/> should land among the other strip slots. 0 is before the
    /// first other icon; the number of other slots appends after the last one. The dragged icon's
    /// own slot is skipped so its midpoint does not chase the pointer; a pointer on a neighbor's
    /// center counts as the right half (insert after that neighbor). Returns -1 when the dragged
    /// key is not in <paramref name="slots"/>.
    /// </summary>
    internal static int ResolveInsertionIndex(
        IReadOnlyList<TrayStripSlot> slots,
        string draggedKey,
        double pointerX)
    {
        ArgumentNullException.ThrowIfNull(slots);

        int dragged = -1;
        for (int i = 0; i < slots.Count; i++)
        {
            if (string.Equals(slots[i].Key, draggedKey, StringComparison.Ordinal))
            {
                dragged = i;
                break;
            }
        }

        if (dragged < 0)
        {
            return -1;
        }

        int insertAt = 0;
        for (int i = 0; i < slots.Count; i++)
        {
            if (i == dragged)
            {
                continue;
            }

            double center = slots[i].Left + (slots[i].Width / 2d);
            if (pointerX < center)
            {
                return insertAt;
            }

            insertAt++;
        }

        return insertAt;
    }

    /// <summary>
    /// Horizontal position of the insertion line for gap <paramref name="insertAt"/>: the left edge
    /// of the icon that would be pushed right, or the right edge of the last other icon when
    /// appending. In the same coordinate space as <paramref name="slots"/>.
    /// </summary>
    internal static double InsertionEdge(
        IReadOnlyList<TrayStripSlot> slots,
        string draggedKey,
        int insertAt)
    {
        ArgumentNullException.ThrowIfNull(slots);

        int seen = 0;
        double lastRight = 0;
        foreach (TrayStripSlot slot in slots)
        {
            if (string.Equals(slot.Key, draggedKey, StringComparison.Ordinal))
            {
                continue;
            }

            if (seen == insertAt)
            {
                return slot.Left;
            }

            lastRight = slot.Left + slot.Width;
            seen++;
        }

        return lastRight;
    }

    /// <summary>
    /// Moves <paramref name="draggedKey"/> to gap <paramref name="insertAt"/> (the same gap space
    /// as <see cref="ResolveInsertionIndex"/>). Returns false when the key is not in the order or
    /// the order would not change. Keys that are not part of the visible strip stay in the list.
    /// </summary>
    internal static bool MoveToInsertion(List<string> order, string? draggedKey, int insertAt)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (string.IsNullOrWhiteSpace(draggedKey))
        {
            return false;
        }

        string key = draggedKey.Trim();
        int from = order.FindIndex(k => string.Equals(k, key, StringComparison.Ordinal));
        if (from < 0)
        {
            return false;
        }

        var previous = new List<string>(order);
        order.RemoveAt(from);
        order.Insert(Math.Clamp(insertAt, 0, order.Count), key);
        return !order.SequenceEqual(previous, StringComparer.Ordinal);
    }

    private static bool ContainsRef(List<object> list, object host)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], host))
            {
                return true;
            }
        }

        return false;
    }

    private static int IndexOfRef(IList items, object host)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (ReferenceEquals(items[i], host))
            {
                return i;
            }
        }

        return -1;
    }
}
