using Lertaro.Core.IndexV2;
using Lertaro.Core.IndexV2.Delta;
using Lertaro.Core.IndexV2.Persistence;

namespace Lertaro.Core.Tests.IndexV2.Delta;

[TestClass]
public sealed class FrozenDeltaTests
{
    [TestMethod]
    public void Rebase_DuringMerge_PreservesLinkIdentityMovesMetadataRevertsAndCascades()
    {
        using var fixture = LiveIndexFixture.Build("C", [
            LiveIndexFixture.Root(),
            new FileRecord(4, 1, "old", FileRecordFlags.Directory),
            new FileRecord(5, 4, "child", FileRecordFlags.None),
            new FileRecord(6, 1, "link1", FileRecordFlags.None),
            new FileRecord(6, 4, "link2", FileRecordFlags.None),
            new FileRecord(8, 1, "original", FileRecordFlags.None, 22),
            new FileRecord(9, 1, "deleted", FileRecordFlags.None),
        ]);
        var live = fixture.Index;
        live.Mutate((_, d) =>
        {
            d.Remove(9);
            d.Upsert(2, 1, "new", FileRecordFlags.Directory, 0, 0, 0, 0);
            d.Upsert(3, 2, "nested", FileRecordFlags.None, 1, 0, 0, 0);
            d.Upsert(5, 2, "moved", FileRecordFlags.None, 2, 0, 0, 0);
            DeltaLinkOps.AddLink(d, 6, 2, "link3", FileRecordFlags.None);
            DeltaLinkOps.UpdateMetadata(d, 8, 99, 1, 2, 3);
            d.Upsert(10, 1, "dead", FileRecordFlags.None, 0, 0, 0, 0);
            d.Remove(10);
        });
        var frozen = live.Read((_, d) => new FrozenDelta(d));
        var path = fixture.Path + ".next";
        live.Mutate((_, d) =>
        {
            DeltaLinkOps.UpdateMetadata(d, 8, 22, 0, 0, 0);
            DeltaLinkOps.UpdateMetadata(d, 6, 35, 4, 5, 6);
            DeltaLinkOps.UpdateFlags(d, 6, FileRecordFlags.Hidden);
            Assert.IsTrue(DeltaLinkOps.RemoveLink(d, 6, 4, "link2"));
            d.Upsert(5, 1, "moved-again", FileRecordFlags.None, 3, 0, 0, 0);
            d.Upsert(10, 1, "back", FileRecordFlags.None, 100, 0, 0, 0);
            d.Upsert(9, 1, "reused", FileRecordFlags.None, 4, 0, 0, 0);
            d.Remove(4);
            Assert.IsTrue(DeltaLinkOps.RemoveLinkForRename(d, 2, 1, "new"));
            DeltaLinkOps.AddLink(d, 2, 1, "renamed", FileRecordFlags.Directory);
        });

        SnapshotWriter.WriteMerged(frozen, path, new CompactionStamp(7, 100));
        using var next = Snapshot.Open(path);
        Assert.AreEqual(100L, next.NextUsn);
        Assert.AreEqual(99L, next.Sizes[next.FirstRowForId(8)]);
        Assert.AreEqual("new", next.GetName(next.FirstRowForId(2)));
        Assert.AreEqual(-1, next.FirstRowForId(10));

        var rebased = live.Read((_, d) => frozen.Rebase(d, next));
        var actual = Compaction.BuildMergedStore(next, rebased);
        CollectionAssert.AreEquivalent(live.ToStore().Records, actual.Records);
        Assert.AreEqual(live.GetCounts(), (next.TotalFiles + rebased.FileCountDelta, next.TotalDirs + rebased.DirCountDelta));
        Assert.AreEqual(@"C:\renamed\nested", rebased.GetFullPath(next.FirstRowForId(3)));
        Assert.IsTrue(rebased.Exists(9));
        Assert.IsTrue(rebased.Exists(10));
        rebased.Remove(10);
        Assert.IsFalse(rebased.Exists(10));
        Assert.IsTrue(DeltaLinkOps.RemoveLink(rebased, 2, 1, "renamed"));
        Assert.IsFalse(rebased.Exists(3));
        Assert.IsTrue(rebased.Exists(5));
        Assert.IsTrue(rebased.Exists(6));
    }

    [TestMethod]
    public void Rebase_UnchangedRowsDoNotBecomePendingOnANoOpBatch()
    {
        using var fixture = LiveIndexFixture.Build("D", [
            LiveIndexFixture.Root(), new FileRecord(2, 1, "a", FileRecordFlags.None)
        ]);
        fixture.Index.Mutate((_, d) =>
        {
            DeltaLinkOps.UpdateMetadata(d, 2, 9, 1, 2, 3);
            d.Upsert(3, 1, "b", FileRecordFlags.None, 1, 0, 0, 0);
        });
        var frozen = fixture.Index.Read((_, d) => new FrozenDelta(d));
        SnapshotWriter.WriteMerged(frozen, fixture.Path + ".next", default);
        using var next = Snapshot.Open(fixture.Path + ".next");
        fixture.Index.Mutate((_, d) => DeltaLinkOps.UpdateMetadata(d, 2, 9, 1, 2, 3));
        Assert.AreEqual(0, fixture.Index.Read((_, d) => frozen.Rebase(d, next).PendingChangeCount));
    }
}
