using System.Runtime.InteropServices;
using Lertaro.Core.IndexV2.Delta;
using Lertaro.Core.SearchIndex;

namespace Lertaro.Core.IndexV2.Persistence;

// No row moved and the alias layout still matches. Copy unchanged bytes directly from the
// mapping and patch only bounded blocks containing size or timestamp changes. Never patch a
// published file in place. The variable-length header can grow or shrink independently.
internal static class SnapshotMetadataWriter
{
    internal static bool CanCopy(FrozenDelta delta) =>
        delta.VisibleAdded == 0 && delta.Dropped.Count == 0 && delta.Overrides.Count == 0
        && !delta.Snapshot.Meta.HasRecursiveSizes
        && delta.Snapshot.AliasProvidersFingerprint == AliasProviderRegistry.ComputeProvidersFingerprint();

    internal static long Stage(FrozenDelta delta, FileRecordStore store, string temp)
    {
        var snapshot = delta.Snapshot;
        var meta = snapshot.Meta.Copy();
        meta.JournalId = store.JournalId;
        meta.NextUsn = store.NextUsn;
        meta.IsComplete = store.IsComplete;
        meta.ExclusionRulesFingerprint = store.ExclusionRulesFingerprint;
        meta.LastUpdated = store.LastUpdated;
        var directory = Path.GetDirectoryName(temp);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        using var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024);
        using var writer = new BinaryWriter(stream, SnapshotFormat.NameEncoding, leaveOpen: true);
        SnapshotFormat.WriteHeader(writer, meta);
        SnapshotFormat.FinishHeader(stream, meta);
        var offsets = SnapshotFormat.ComputeSectionOffsets(snapshot.Meta, out var end);
        var cursor = snapshot.Meta.SectionsOffset;
        if (delta.Metadata.Count != 0)
        {
            var rows = delta.Metadata.Keys.ToArray();
            Array.Sort(rows);
            var buffer = new byte[64 * 1024];
            Patch(SnapshotSection.Sizes, sizeof(long));
            Patch(SnapshotSection.CreationTimes, sizeof(uint));
            Patch(SnapshotSection.LastWriteTimes, sizeof(uint));
            Patch(SnapshotSection.LastAccessTimes, sizeof(uint));

            void Patch(SnapshotSection section, int width)
            {
                var start = offsets[(int)section];
                var limit = start + (long)snapshot.Count * width;
                var i = 0;
                while (i < rows.Length)
                {
                    var block = start + (long)rows[i] * width;
                    CopyUntil(block);
                    var length = (int)Math.Min(buffer.Length, limit - block);
                    var bytes = buffer.AsSpan(0, length);
                    snapshot.Bytes(block, length).CopyTo(bytes);
                    while (i < rows.Length && start + (long)rows[i] * width < block + length)
                    {
                        var row = rows[i++];
                        var at = (int)(start + (long)row * width - block);
                        var value = delta.Metadata[row];
                        if (section == SnapshotSection.Sizes)
                            MemoryMarshal.Write(bytes[at..], in value.Size);
                        else
                        {
                            var time = section == SnapshotSection.CreationTimes ? value.Creation
                                : section == SnapshotSection.LastWriteTimes ? value.LastWrite : value.LastAccess;
                            MemoryMarshal.Write(bytes[at..], in time);
                        }
                    }
                    stream.Write(bytes);
                    cursor += length;
                }
            }
        }
        CopyUntil(end);
        stream.Flush(flushToDisk: true);
        return stream.Length;

        void CopyUntil(long limit)
        {
            while (cursor < limit)
            {
                var length = (int)Math.Min(1 << 20, limit - cursor);
                stream.Write(snapshot.Bytes(cursor, length));
                cursor += length;
            }
        }
    }
}
