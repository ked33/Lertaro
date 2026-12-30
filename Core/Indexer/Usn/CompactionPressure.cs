using Lertaro.Core.DriveMonitoring;
using Lertaro.Core.IndexV2;

namespace Lertaro.Core.Indexer.Usn;

// Read all scheduling inputs from one generation. No directory walk or stat on the idle timer.
internal readonly record struct CompactionPressure(
    int Pending, long DeltaBytes, long SnapshotBytes, ulong JournalId, long DurableUsn)
{
    internal static CompactionPressure Read(LiveIndex live) => live.Read(static (snapshot, delta) =>
    {
        // ponytail: estimate payload from fixed columns and retained UTF-16 names, excluding
        // collection overhead and aliases. Profile retained bytes if provider payloads dominate.
        var bytes = 4L * delta.DeletedBase.Count + 20L * delta.RenamedAway.Count
            + 24L * delta.MetadataOverrides.Count + 64L * (delta.Added.Count + delta.BaseOverrides.Count)
            + delta.AddedNameBytes;
        return new CompactionPressure(delta.PendingChangeCount, bytes, snapshot.Length,
            snapshot.JournalId, snapshot.NextUsn);
    });

    internal bool CanAdvance(UsnIndexer.DriveRuntimeMetadata metadata) =>
        !metadata.JournalWatermarkPinned && JournalId != 0 && metadata.JournalId == JournalId
        && metadata.NextUsn > DurableUsn;

    // Once the journal has started rolling, keep a quarter of its retained window as replay
    // margin. The query can trigger a save but its NextUsn must never be stamped on the file.
    internal bool NearWrap(UsnJournalInfo? journal) =>
        journal is { } info && info.JournalId == JournalId && info.FirstUsn > 0
        && info.NextUsn > info.FirstUsn && DurableUsn <= info.FirstUsn + (info.NextUsn - info.FirstUsn) / 4;
}
