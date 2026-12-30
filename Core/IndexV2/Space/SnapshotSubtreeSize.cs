using Lertaro.Core.IndexV2.Persistence;

namespace Lertaro.Core.IndexV2.Space;

// Only for subtrees untouched by the overlay. Walk the mapped child spans directly, so even
// a drive-wide query needs no per-file allocations, ID searches or drive-sized totals array.
internal static class SnapshotSubtreeSize
{
    public static long Get(Snapshot snapshot, int directory)
    {
        var legacy = snapshot.RecursiveSizes;
        if (!legacy.IsEmpty)
            return Math.Max(0, legacy[directory]);

        var ids = snapshot.Ids;
        var sizes = snapshot.Sizes;
        var total = 0L;
        Stack<int>? pending = null;
        var remaining = snapshot.Count;
        do
        {
            if (--remaining < 0)
                throw new InvalidDataException("Cycle in snapshot directory tree.");
            foreach (var child in snapshot.ChildrenOf(directory))
            {
                if (snapshot.IsDirectory(child))
                    (pending ??= new()).Push(child);
                // The first of adjacent hard links owns the bytes, even across directories.
                else if (child == 0 || ids[child - 1] != ids[child])
                {
                    var size = Math.Max(0, sizes[child]);
                    if (size > long.MaxValue - total)
                        return long.MaxValue;
                    total += size;
                }
            }
        } while (pending != null && pending.TryPop(out directory));
        return total;
    }
}
