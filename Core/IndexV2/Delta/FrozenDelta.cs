using Lertaro.Core.IndexV2.Persistence;

namespace Lertaro.Core.IndexV2.Delta;

// The writer borrows the immutable mapping and copies only the mutable columns of the delta.
// Added positions are stable even across removals and resurrections. Keep those slots so an
// in-flight update addresses one exact hard link, without replaying callbacks or filesystem I/O.
internal sealed class FrozenDelta
{
    internal readonly Snapshot Snapshot;
    internal readonly HashSet<int> Dropped;
    internal readonly Dictionary<int, FileRecord> Overrides;
    internal readonly Dictionary<int, (long Size, uint Creation, uint LastWrite, uint LastAccess)> Metadata;
    internal readonly FileRecord[] Added;
    internal readonly int VisibleAdded;
    private int[]? _baseRows;
    private int[]? _addedRows;

    internal FrozenDelta(DeltaOverlay delta)
    {
        Snapshot = delta.Snapshot;
        Dropped = new(delta.DeletedBase);
        Dropped.UnionWith(delta.RenamedAway.Keys);
        Overrides = new(delta.BaseOverrides.Count);
        foreach (var (row, record) in delta.BaseOverrides)
        {
            var value = Value(record);
            if (value.IsDeleted) Dropped.Add(row);
            else Overrides.Add(row, value);
        }
        Metadata = new(delta.MetadataOverrides);
        Added = new FileRecord[delta.Added.Count];
        for (var i = 0; i < Added.Length; i++)
        {
            Added[i] = Value(delta.Added[i]);
            if (!Added[i].IsDeleted) VisibleAdded++;
        }
    }

    private static FileRecord Value(DeltaOverlay.DeltaRecord record) =>
        new(record.Id, record.ParentFrn, record.Name, record.Removed ? FileRecordFlags.Deleted : (FileRecordFlags)record.Flags,
            record.Size, record.Creation, record.LastWrite, record.LastAccess);

    internal int Count => Snapshot.Count - Dropped.Count + VisibleAdded;

    // Allocated outside the live lock. Metadata and name changes alone preserve all row numbers.
    internal void PrepareMapping()
    {
        if (Dropped.Count != 0 || VisibleAdded != 0)
            _baseRows = new int[Snapshot.Count];
        _addedRows = new int[Added.Length];
    }

    internal void MapBase(int row, int target)
    {
        if (_baseRows != null) _baseRows[row] = target;
    }

    internal void MapAdded(int row, int target) => _addedRows![row] = target;
    internal int BaseRow(int row) => _baseRows == null ? row : _baseRows[row];

    // Called under the final write lock only if a batch landed during serialization. Comparing
    // sparse overlays also sees partial batches and metadata reverting to the old on-disk value.
    internal DeltaOverlay Rebase(DeltaOverlay current, Snapshot next)
    {
        var result = new DeltaOverlay(next);
        foreach (var row in current.DeletedBase)
            if (!Dropped.Contains(row)) Remove(BaseRow(row), false);
        foreach (var row in current.RenamedAway.Keys)
            if (!Dropped.Contains(row)) Remove(BaseRow(row), true);

        foreach (var (row, record) in current.BaseOverrides)
        {
            if (Dropped.Contains(row))
            {
                if (((FileRecordFlags)record.Flags & FileRecordFlags.Deleted) == 0)
                    Add(record);
            }
            else if (!Overrides.TryGetValue(row, out var before) || Changed(before, record))
                Override(BaseRow(row), record);
        }
        foreach (var (row, value) in current.MetadataOverrides)
            if (!current.IsSuperseded(row) && (!Metadata.TryGetValue(row, out var old) || value != old))
                result.MetadataOverrides[BaseRow(row)] = value;
        foreach (var row in Metadata.Keys)
            if (!current.IsSuperseded(row) && !current.MetadataOverrides.ContainsKey(row))
                result.MetadataOverrides[BaseRow(row)] = current.MetadataOf(row);

        for (var i = 0; i < current.Added.Count; i++)
        {
            var record = current.Added[i];
            if (i >= Added.Length || Added[i].IsDeleted)
            {
                if (!record.Removed) Add(record);
            }
            else if (record.Removed)
                Remove(_addedRows![i], record.RemovedForRename);
            else if (Changed(Added[i], record))
                Override(_addedRows![i], record);
        }
        return result;

        void Remove(int row, bool rename)
        {
            // Cascades already ran on the live overlay. Repeating one here could delete a moved child.
            if (rename) result.RenamedAway.Add(row, next.Ids[row]);
            else result.DeletedBase.Add(row);
            result.CountRemoved(next.IsDirectory(row));
        }

        void Override(int row, DeltaOverlay.DeltaRecord record)
        {
            result.BaseOverrides.Add(row, record.Reparent(next));
            var directory = ((FileRecordFlags)record.Flags & FileRecordFlags.Directory) != 0;
            if (next.IsDirectory(row) == directory) return;
            result.CountRemoved(!directory);
            result.CountAdded(directory);
        }

        void Add(DeltaOverlay.DeltaRecord record)
        {
            result.AppendAdded(record.Reparent(next), current.IsUpserted(record));
            result.CountAdded(((FileRecordFlags)record.Flags & FileRecordFlags.Directory) != 0);
        }
    }

    private static bool Changed(in FileRecord before, DeltaOverlay.DeltaRecord now) =>
        before.Name != now.Name || before.ParentId != now.ParentFrn || (ushort)before.Flags != now.Flags
        || before.Size != now.Size || before.CreationTimeUnixSeconds != now.Creation
        || before.LastWriteTimeUnixSeconds != now.LastWrite || before.LastAccessTimeUnixSeconds != now.LastAccess;
}
