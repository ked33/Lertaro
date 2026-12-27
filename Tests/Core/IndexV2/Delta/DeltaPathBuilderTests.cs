using Lertaro.Core.IndexV2.Delta;

namespace Lertaro.Core.Tests.IndexV2.Delta;

[TestClass]
public sealed class DeltaPathBuilderTests
{
    [TestMethod]
    public void GetFullPath_RenameForwardingPreservesTheTailAndSkipsEmptySegments()
    {
        using var fixture = LiveIndexFixture.Build("Z",
        [
            LiveIndexFixture.Root(),
            new(2, 1, "old", FileRecordFlags.Directory),
            new(3, 2, "", FileRecordFlags.Directory),
            new(4, 3, @"child\", FileRecordFlags.Directory),
            new(5, 4, "报告.txt", FileRecordFlags.None),
            new(6, 1, "other", FileRecordFlags.Directory),
        ]);
        fixture.Index.Mutate((snapshot, delta) =>
        {
            var row = snapshot.FirstRowForId(5);
            Assert.AreEqual(@"Z:\old\child\报告.txt", delta.GetFullPath(row));
            Assert.IsTrue(DeltaLinkOps.RemoveLinkForRename(delta, 2, 1, "old"));
            Assert.AreEqual(@"Z:\child\报告.txt", delta.GetFullPath(row));
            Assert.IsTrue(DeltaLinkOps.AddLink(delta, 2, 6, "new", FileRecordFlags.Directory));
            Assert.AreEqual(@"Z:\other\new\child\报告.txt", delta.GetFullPath(row));
            Assert.ThrowsExactly<IndexOutOfRangeException>(() => delta.GetFullPath(snapshot.Count));
            Assert.AreEqual(@"Z:\", delta.GetFullPath(0));
            Assert.AreEqual(@"Z:\other\new\child\报告.txt", delta.GetFullPath(row));
        });
    }

    [TestMethod]
    public void GetFullPath_StopsAfter512RowsAndDoesNotRetainSegmentsForTheNextPath()
    {
        var records = new List<FileRecord> { LiveIndexFixture.Root() };
        for (var i = 1; i <= 513; i++)
            records.Add(new FileRecord((ulong)i + 1, (ulong)i, $"dir{i}", FileRecordFlags.Directory));
        using var fixture = LiveIndexFixture.Build("Z", records);
        fixture.Index.Read<object?>((_, delta) =>
        {
            var tail = string.Join('\\', Enumerable.Range(2, 512).Select(i => $"dir{i}"));
            Assert.AreEqual(@"Z:\" + tail, delta.GetFullPath(513));
            Assert.AreEqual(@"Z:\dir1", delta.GetFullPath(1));
            return null;
        });
    }
}
