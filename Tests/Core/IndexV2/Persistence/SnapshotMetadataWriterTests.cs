using Lertaro.Core.IndexV2;
using Lertaro.Core.IndexV2.Delta;
using Lertaro.Core.IndexV2.Persistence;

namespace Lertaro.Core.Tests.IndexV2.Persistence;

[TestClass]
public sealed class SnapshotMetadataWriterTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Stage_MetadataAcrossBlockBoundariesOrOnlyStamp_MatchesFullWrite(bool updateRows)
    {
        var records = new List<FileRecord> { LiveIndexFixture.Root() };
        for (var i = 2; i <= 20_000; i++)
            records.Add(new FileRecord((ulong)i, 1, $"item{i % 100}", FileRecordFlags.None, i, 10, 20, 30));
        using var fixture = LiveIndexFixture.Build("C", records);
        var live = fixture.Index;
        if (updateRows)
            live.Mutate((_, d) =>
            {
                foreach (var id in new ulong[] { 20000, 2, 8193, 8194, 16385, 16386 })
                    DeltaLinkOps.UpdateMetadata(d, id, long.MaxValue - (long)id, 44, 55, uint.MaxValue);
            });
        var stamp = new CompactionStamp(42, 1234, true, new string('x', 300), DateTime.UtcNow);
        var path = fixture.Path + ".expected";
        var baseline = live.Read((s, d) =>
        {
            Assert.IsTrue(SnapshotMetadataWriter.CanCopy(new FrozenDelta(d)));
            return Compaction.BuildMergedStore(s, d, stamp);
        });
        SnapshotWriter.Write(baseline, path);
        Assert.IsTrue(live.Compact(fixture.Path, stamp, force: true));
        Assert.IsTrue(File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(fixture.Path)));
        Assert.IsTrue(live.Compact(fixture.Path, new CompactionStamp(ExclusionRulesFingerprint: ""), force: true));
        baseline.ExclusionRulesFingerprint = "";
        SnapshotWriter.Write(baseline, path);
        Assert.IsTrue(File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(fixture.Path)));
    }

    [TestMethod]
    public void StaleAliasesOrLegacyLayout_RequireRebuildingColumns()
    {
        using var fixture = LiveIndexFixture.Build("C", [
            LiveIndexFixture.Root(), new FileRecord(8, 1, "中文", FileRecordFlags.None)
        ]);
        var original = fixture.Index.Read((s, _) => s.AliasProvidersFingerprint);
        fixture.Index.Mutate((s, d) =>
        {
            s.Meta.HasRecursiveSizes = true;
            Assert.IsFalse(SnapshotMetadataWriter.CanCopy(new FrozenDelta(d)));
            s.Meta.HasRecursiveSizes = false;
            s.Meta.AliasProvidersFingerprint = "stale";
            Assert.IsFalse(SnapshotMetadataWriter.CanCopy(new FrozenDelta(d)));
        });
        Assert.IsTrue(fixture.Index.Compact(fixture.Path, force: true));
        Assert.AreEqual(original, fixture.Index.Read((s, _) => s.AliasProvidersFingerprint));
        Assert.AreEqual("中文", fixture.Index.Read((s, _) => s.GetName(1)));
    }
}
