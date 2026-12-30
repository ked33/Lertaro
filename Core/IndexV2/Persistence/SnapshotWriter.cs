using System.Runtime.InteropServices;
using Lertaro.Core.Indexer.NetworkDrive.Walk;
using Lertaro.Core.IndexV2.Delta;

namespace Lertaro.Core.IndexV2.Persistence;

// Serialize writers for the same cache path, including rebuilds and saves on distinct live
// indexes. A compaction holds this gate through publication, without blocking live readers.
public static class SnapshotWriter
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> _pathLocks =
        new(StringComparer.OrdinalIgnoreCase);

    internal static object GetPathLock(string path) => _pathLocks.GetOrAdd(path, static _ => new object());

    public static void Write(FileRecordStore store, string path)
    {
        lock (GetPathLock(path))
            WriteAndPublish(store, null, path);
    }

    internal static void WriteMerged(FrozenDelta frozen, string path, CompactionStamp stamp)
    {
        lock (GetPathLock(path))
            WriteAndPublish(Compaction.CreateStore(frozen.Snapshot, stamp), frozen, path);
    }

    private static void WriteAndPublish(FileRecordStore store, FrozenDelta? delta, string path)
    {
        var temp = path + ".tmp";
        try
        {
            Stage(store, delta, temp);
            FileRecordStoreReplaceHelper.ReplaceWithRetry(temp, path, SnapshotWriterOps.TryDelete);
        }
        catch
        {
            SnapshotWriterOps.TryDelete(temp);
            throw;
        }
    }

    // Write and flush the candidate while the old mapping is still serving queries. The caller
    // owns the path gate and decides when to publish the flushed file.
    internal static long Stage(FileRecordStore store, FrozenDelta? delta, string temp)
    {
        if (delta != null && SnapshotMetadataWriter.CanCopy(delta))
            return SnapshotMetadataWriter.Stage(delta, store, temp);
        var columns = delta == null ? SnapshotColumns.FromStore(store) : SnapshotColumns.Merge(delta);
        var count = columns.Ids.Length;
        var names = columns.Names;
        var childStarts = new int[count + 1];
        var uidStarts = new int[names.Count + 1];
        for (var n = 0; n < count; n++)
        {
            var parent = columns.Parents[n];
            if (parent >= 0) childStarts[parent + 1]++;
            uidStarts[columns.NameIds[n] + 1]++;
        }
        for (var n = 0; n < count; n++) childStarts[n + 1] += childStarts[n];
        for (var n = 0; n < names.Count; n++) uidStarts[n + 1] += uidStarts[n];
        var children = new int[childStarts[count]];
        var uidRows = new int[count];
        // Fill backwards from exclusive ends. The decremented ends become starts, avoiding
        // two full cursor clones while keeping rows in ascending order inside each bucket.
        for (var n = count - 1; n >= 0; n--)
        {
            var parent = columns.Parents[n];
            if (parent >= 0) children[--childStarts[parent + 1]] = n;
            uidRows[--uidStarts[columns.NameIds[n] + 1]] = n;
        }
        RestoreStarts(childStarts, children.Length);
        RestoreStarts(uidStarts, count);

        var meta = new SnapshotFormat.Meta
        {
            SourceKey = store.SourceKey,
            SourceRoot = PathHelpers.BuildSourceRoot(store.SourceKey),
            SourceKind = store.SourceKind,
            IdKind = store.IdKind,
            FileSystemType = store.FileSystemType,
            VolumeSerialNumber = store.VolumeSerialNumber,
            RootId = store.RootId,
            JournalId = store.JournalId,
            NextUsn = store.NextUsn,
            RowCount = count,
            UniqueCount = names.Count,
            NameBlobLength = names.Blob.Length,
            ChildrenLength = children.Length,
            AliasEntryCount = names.ProviderIds.Count,
            AliasBlobLength = (int)names.AliasBlob.Length,
            OrphanCount = columns.OrphanRows.Count,
            TotalFiles = count - columns.Directories,
            TotalDirs = columns.Directories,
            IsComplete = store.IsComplete,
            ExclusionRulesFingerprint = store.ExclusionRulesFingerprint,
            AliasProvidersFingerprint = names.Fingerprint,
            LastUpdated = store.LastUpdated,
        };

        var directory = Path.GetDirectoryName(temp);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        using var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024);
        using var writer = new BinaryWriter(stream, SnapshotFormat.NameEncoding, leaveOpen: true);
        SnapshotFormat.WriteHeader(writer, meta);
        SnapshotFormat.FinishHeader(stream, meta);
        var offsets = SnapshotFormat.ComputeSectionOffsets(meta, out var totalLength);

        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.NameIds, MemoryMarshal.AsBytes(columns.NameIds));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.Flags, MemoryMarshal.AsBytes(columns.Flags));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.ParentIndexes, MemoryMarshal.AsBytes(columns.Parents));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.UniqueMasks, MemoryMarshal.AsBytes(names.Masks));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.NameOffsets, MemoryMarshal.AsBytes(names.Offsets));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.NameBlob, names.Blob);
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.Ids, MemoryMarshal.AsBytes(columns.Ids));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.Sizes, MemoryMarshal.AsBytes(columns.Sizes));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.CreationTimes, MemoryMarshal.AsBytes(columns.Creation));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.LastWriteTimes, MemoryMarshal.AsBytes(columns.LastWrite));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.LastAccessTimes, MemoryMarshal.AsBytes(columns.LastAccess));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.ChildStarts, MemoryMarshal.AsBytes(childStarts));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.Children, MemoryMarshal.AsBytes(children));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.UidStarts, MemoryMarshal.AsBytes(uidStarts));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.UidRows, MemoryMarshal.AsBytes(uidRows));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.AliasStarts, MemoryMarshal.AsBytes(names.AliasStarts));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.AliasEntryOffsets, MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(names.AliasOffsets)));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.AliasProviderIds, CollectionsMarshal.AsSpan(names.ProviderIds));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.AliasBlob, names.AliasBlob.GetBuffer().AsSpan(0, (int)names.AliasBlob.Length));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.OrphanRows, MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(columns.OrphanRows)));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.OrphanFrns, MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(columns.OrphanFrns)));
        SnapshotWriterOps.WriteSection(stream, offsets, SnapshotSection.UniqueAsciiBits, MemoryMarshal.AsBytes(names.AsciiBits));
        stream.SetLength(totalLength);
        // Disposing the stream flushes to the OS cache, not to the platter, and the File.Replace
        // that follows is a namespace operation that can reach the disk first -- a power loss
        // then leaves the live path pointing at a zero-length or torn snapshot.
        stream.Flush(flushToDisk: true);

        return totalLength;
    }

    private static void RestoreStarts(int[] starts, int length)
    {
        Array.Copy(starts, 1, starts, 0, starts.Length - 1);
        starts[^1] = length;
    }

    internal static int FirstRowForId(UInt128[] ids, UInt128 id) => SnapshotWriterOps.FirstRowForId(ids, id);
}
