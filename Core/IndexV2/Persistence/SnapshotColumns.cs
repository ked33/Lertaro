using System.Runtime.InteropServices;
using Lertaro.Core.IndexV2.Delta;

namespace Lertaro.Core.IndexV2.Persistence;

// Both scanner output and compaction populate the same final columns. Only the scanner can
// have an unordered base. During compaction the only sort is over surviving additions.
internal sealed class SnapshotColumns(int count, FrozenDelta? delta)
{
    internal readonly SnapshotNames Names = new(delta);
    internal readonly uint[] NameIds = new uint[count];
    internal readonly ushort[] Flags = new ushort[count];
    internal readonly int[] Parents = new int[count];
    internal readonly UInt128[] Ids = new UInt128[count];
    internal readonly long[] Sizes = new long[count];
    internal readonly uint[] Creation = new uint[count];
    internal readonly uint[] LastWrite = new uint[count];
    internal readonly uint[] LastAccess = new uint[count];
    internal readonly List<int> OrphanRows = new();
    internal readonly List<UInt128> OrphanFrns = new();
    internal int Directories;
    private int _lastParent = -1;

    internal static SnapshotColumns FromStore(FileRecordStore store)
    {
        var records = CollectionsMarshal.AsSpan(store.Records);
        var count = 0;
        var sorted = true;
        UInt128 previous = 0;
        foreach (ref readonly var record in records)
        {
            if (record.IsDeleted) continue;
            if (previous > record.Id) sorted = false;
            previous = record.Id;
            count++;
        }
        var columns = new SnapshotColumns(count, null);
        var order = sorted && count == records.Length ? null : Order(records, columns.Ids, sorted);
        for (var n = 0; n < count; n++)
            columns.Set(n, records[order == null ? n : order[n]]);
        for (var n = 0; n < count; n++)
            columns.Resolve(n, records[order == null ? n : order[n]].ParentId);
        columns.Finish();
        return columns;
    }

    private static int[] Order(ReadOnlySpan<FileRecord> records, Span<UInt128> ids, bool sorted)
    {
        var count = ids.Length;
        var order = new int[count];
        var n = 0;
        for (var i = 0; i < records.Length; i++)
            if (!records[i].IsDeleted) order[n++] = i;
        if (!sorted)
        {
            // Sorting the narrow keys avoids random accesses to wide records in the comparator.
            // Reuse the output ID column until the final rows are populated.
            for (var i = 0; i < count; i++) ids[i] = records[order[i]].Id;
            ids.Sort(order.AsSpan());
            for (var first = 0; first < count;)
            {
                var end = first + 1;
                while (end < count && ids[first] == ids[end]) end++;
                if (end > first + 1) Array.Sort(order, first, end - first);
                first = end;
            }
        }
        return order;
    }

    internal static SnapshotColumns Merge(FrozenDelta delta)
    {
        var columns = new SnapshotColumns(delta.Count, delta);
        var source = delta.Snapshot;
        var added = Order(delta.Added, columns.Ids.AsSpan(0, delta.VisibleAdded), false);
        delta.PrepareMapping();
        var n = 0;
        var i = 0;
        for (var row = 0; row <= source.Count; row++)
        {
            // Strictly smaller: all base links for an equal ID precede newly appended links.
            while (i < added.Length && (row == source.Count || delta.Added[added[i]].Id < source.Ids[row]))
            {
                var index = added[i++];
                delta.MapAdded(index, n);
                columns.Parents[n] = ~index;
                columns.Set(n++, delta.Added[index]);
            }
            if (row == source.Count) break;
            if (delta.Dropped.Contains(row))
            {
                delta.MapBase(row, -1);
                continue;
            }
            delta.MapBase(row, n);
            // Temporarily hold the input row in the parent column until all IDs are known.
            columns.Parents[n] = row;
            if (delta.Overrides.TryGetValue(row, out var record))
                columns.Set(n, record);
            else
            {
                columns.Ids[n] = source.Ids[row];
                columns.NameIds[n] = columns.Names.InternBase((int)source.NameIds[row]);
                columns.Flags[n] = source.Flags[row];
                if (source.IsDirectory(row)) columns.Directories++;
                columns.Sizes[n] = source.Sizes[row];
                columns.Creation[n] = source.CreationTimes[row];
                columns.LastWrite[n] = source.LastWriteTimes[row];
                columns.LastAccess[n] = source.LastAccessTimes[row];
            }
            n++;
        }
        foreach (var (row, value) in delta.Metadata)
        {
            var target = delta.BaseRow(row);
            if (target >= 0 && !delta.Overrides.ContainsKey(row))
                (columns.Sizes[target], columns.Creation[target], columns.LastWrite[target], columns.LastAccess[target]) = value;
        }
        for (var target = 0; target < n; target++)
        {
            var row = columns.Parents[target];
            if (row < 0) columns.Resolve(target, delta.Added[~row].ParentId);
            else if (delta.Overrides.TryGetValue(row, out var record)) columns.Resolve(target, record.ParentId);
            else if (source.ParentIndexes[row] is var parent && (uint)parent < (uint)source.Count
                && source.Ids[parent] != source.Ids[row] && delta.BaseRow(parent) is var mapped && mapped >= 0)
                columns.Parents[target] = mapped;
            else columns.Resolve(target, source.GetParentId(row));
        }
        columns.Finish();
        return columns;
    }

    private void Set(int row, in FileRecord record)
    {
        Ids[row] = record.Id;
        NameIds[row] = Names.Intern(record.Name);
        Flags[row] = (ushort)record.Flags;
        if (record.IsDirectory) Directories++;
        Sizes[row] = record.Size;
        Creation[row] = record.CreationTimeUnixSeconds;
        LastWrite[row] = record.LastWriteTimeUnixSeconds;
        LastAccess[row] = record.LastAccessTimeUnixSeconds;
    }

    private void Resolve(int row, UInt128 parent)
    {
        if (parent == Ids[row])
        {
            Parents[row] = -1;
            return;
        }
        if (_lastParent < 0 || Ids[_lastParent] != parent)
            _lastParent = SnapshotWriterOps.FirstRowForId(Ids, parent);
        Parents[row] = _lastParent;
        if (_lastParent >= 0) return;
        OrphanRows.Add(row);
        OrphanFrns.Add(parent);
    }

    private void Finish()
    {
        if (OrphanRows.Count > 0)
            ResolveSequenceMismatches();
        Names.Build();
    }

    // Only unresolved parent keys need the low 48-bit MFT fallback. A single orphan previously
    // caused a dictionary containing every file on the drive. Keep first-row tie breaking.
    private void ResolveSequenceMismatches()
    {
        const ulong mask = 0xFFFFFFFFFFFF;
        var missing = new Dictionary<ulong, int>();
        foreach (var id in OrphanFrns) missing.TryAdd((ulong)id & mask, -1);
        var remaining = missing.Count;
        for (var i = 0; i < Ids.Length && remaining > 0; i++)
        {
            var key = (ulong)Ids[i] & mask;
            if (!missing.TryGetValue(key, out var row) || row >= 0) continue;
            missing[key] = i;
            remaining--;
        }
        var kept = 0;
        for (var i = 0; i < OrphanRows.Count; i++)
        {
            var parent = missing[(ulong)OrphanFrns[i] & mask];
            Parents[OrphanRows[i]] = parent;
            if (parent >= 0) continue;
            OrphanRows[kept] = OrphanRows[i];
            OrphanFrns[kept++] = OrphanFrns[i];
        }
        OrphanRows.RemoveRange(kept, OrphanRows.Count - kept);
        OrphanFrns.RemoveRange(kept, OrphanFrns.Count - kept);
    }
}
