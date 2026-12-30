using Lertaro.Core.IndexV2.Space;

namespace Lertaro.Core.Tests.IndexV2.Space;

[TestClass]
public sealed class SnapshotSubtreeSizeTests
{
    [TestMethod]
    public void Get_OnlyWalksTheRequestedSubtreeAndCountsTheFirstLinkOnce()
    {
        using var fixture = LiveIndexFixture.Build("C", [
            LiveIndexFixture.Root(),
            new FileRecord(2, 1, "docs", FileRecordFlags.Directory),
            new FileRecord(3, 2, "sub", FileRecordFlags.Directory),
            new FileRecord(4, 2, "a", FileRecordFlags.None, 9),
            new FileRecord(4, 3, "link", FileRecordFlags.None, 9),
            new FileRecord(5, 3, "b", FileRecordFlags.System, 7),
            new FileRecord(6, 3, "unknown", FileRecordFlags.None, -1),
            new FileRecord(7, 1, "outside", FileRecordFlags.None, 100)
        ]);

        var size = fixture.Index.Read((snapshot, _) => SnapshotSubtreeSize.Get(snapshot, 1));

        Assert.AreEqual(16L, size);
    }

    [TestMethod]
    public void Get_DeepTreesAndOverflow_DoNotLoseOrWrapBytes()
    {
        var records = new List<FileRecord> { LiveIndexFixture.Root() };
        for (var id = 2; id <= 600; id++)
            records.Add(new FileRecord((UInt128)id, (UInt128)(id - 1), "d", FileRecordFlags.Directory));
        records.Add(new FileRecord(601, 600, "big", FileRecordFlags.None, long.MaxValue - 5));
        records.Add(new FileRecord(602, 1, "small", FileRecordFlags.None, 6));
        using var fixture = LiveIndexFixture.Build("C", records);

        Assert.AreEqual(long.MaxValue, LiveSpaceQuery.GetEntries(fixture.Index, null).Entries.Single().Size);
    }
}
