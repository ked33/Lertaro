using Lertaro.Core.IndexV2.Delta;
using Lertaro.Core.IndexV2.Persistence;

namespace Lertaro.Core.IndexV2;

// Fields the snapshot itself doesn't own live authority over -- LOCAL drives track JournalId/NextUsn
// externally (UsnIndexer.DriveRuntimeMetadata, updated on every USN batch, only synced to the snapshot
// at compaction time); NETWORK/WSL/folder drives similarly track IsComplete/ExclusionRulesFingerprint/
// LastUpdated externally (NetworkIndex's own mutable properties, set by the caller after a scan
// finishes). All default to "keep the snapshot's current value" when omitted.
public readonly record struct CompactionStamp(
    ulong? JournalId = null,
    long? NextUsn = null,
    bool? IsComplete = null,
    string? ExclusionRulesFingerprint = null,
    DateTime? LastUpdated = null);

// Disk compaction merges directly into snapshot columns. Only callers needing a scan baseline
// materialize a FileRecordStore with one decoded name per record.
public static class Compaction
{
    public static void Compact(Snapshot snapshot, DeltaOverlay delta, string path, CompactionStamp stamp = default)
    {
        if (!ReferenceEquals(snapshot, delta.Snapshot))
            throw new ArgumentException("The overlay belongs to a different snapshot.", nameof(delta));
        SnapshotWriter.WriteMerged(new FrozenDelta(delta), path, stamp);
    }

    // NetworkIndex.ToStore needs this materialized form as the next scan baseline.
    public static FileRecordStore BuildMergedStore(Snapshot snapshot, DeltaOverlay delta, CompactionStamp stamp = default)
    {
        var store = CreateStore(snapshot, stamp);
        store.Records.Capacity = snapshot.Count + delta.VisibleAddedCount;

        for (var row = 0; row < snapshot.Count; row++)
        {
            if (delta.DeletedBase.Contains(row) || delta.RenamedAway.ContainsKey(row))
                continue;

            if (delta.BaseOverrides.TryGetValue(row, out var o))
            {
                store.Records.Add(new FileRecord(snapshot.Ids[row], o.ParentFrn, o.Name, (FileRecordFlags)o.Flags,
                    o.Size, o.Creation, o.LastWrite, o.LastAccess));
            }
            else
            {
                var (size, creation, lastWrite, lastAccess) = delta.MetadataOf(row);
                store.Records.Add(new FileRecord(snapshot.Ids[row], snapshot.GetParentId(row), snapshot.GetName(row),
                    (FileRecordFlags)snapshot.Flags[row], size, creation, lastWrite, lastAccess));
            }
        }

        foreach (var record in delta.Added)
        {
            if (record.Removed)
                continue;
            store.Records.Add(new FileRecord(record.Id, record.ParentFrn, record.Name, (FileRecordFlags)record.Flags,
                record.Size, record.Creation, record.LastWrite, record.LastAccess));
        }

        return store;
    }

    internal static FileRecordStore CreateStore(Snapshot snapshot, CompactionStamp stamp) => new()
    {
        SourceKey = snapshot.SourceKey,
        SourceKind = snapshot.SourceKind,
        IdKind = snapshot.IdKind,
        FileSystemType = snapshot.FileSystemType,
        VolumeSerialNumber = snapshot.VolumeSerialNumber,
        RootId = snapshot.RootId,
        JournalId = stamp.JournalId ?? snapshot.JournalId,
        NextUsn = stamp.NextUsn ?? snapshot.NextUsn,
        IsComplete = stamp.IsComplete ?? snapshot.IsComplete,
        ExclusionRulesFingerprint = stamp.ExclusionRulesFingerprint ?? snapshot.ExclusionRulesFingerprint,
        LastUpdated = stamp.LastUpdated ?? snapshot.LastUpdated,
    };
}
