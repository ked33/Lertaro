using Lertaro.Core.IndexV2.Delta;
using Lertaro.Core.IndexV2.Search;
using Lertaro.Core.IndexV2.Search.PathMode;
using Lertaro.Core.SearchIndex.Fzf;

namespace Lertaro.Core.Tests.IndexV2.Search.PathMode;

// The fan-out branch of a path-mode search is the only place in the search pipeline that runs a
// Parallel.For over the index. Its token has to reach ParallelOptions: without it the per-chunk
// ThrowIfCancellationRequested is wrapped into an AggregateException, which SearchStreamPump reports as
// "the local index broke" instead of the ordinary supersede-on-next-keystroke cancellation.
[TestClass]
public sealed class PathSearchFuzzyTests
{
    [TestMethod]
    public void SearchStreaming_PathChunksKeepTiedFilesAndDirectoryOnlyHits()
    {
        var entries = new List<FileRecord> { LiveIndexFixture.Root(), new(2, 1, "docs", FileRecordFlags.Directory) };
        for (var i = 0; i < 17000; i++)
            entries.Add(new FileRecord((ulong)i + 3, 2, $"report{i:D5}.txt", FileRecordFlags.None, i));
        entries.Add(new FileRecord(17003, 2, "report.zip", FileRecordFlags.Directory));
        entries.Add(new FileRecord(17004, 2, "report.zip", FileRecordFlags.None));

        using var fixture = LiveIndexFixture.Build("Z", entries);
        var rows = new List<SearchResult>();
        IndexV2Searcher.SearchStreaming(fixture.Index, @"docs\report", int.MaxValue, rows.Add,
            CancellationToken.None, fileNameFilter: "*.txt");
        Assert.HasCount(17001, rows);
        Assert.AreEqual("report.zip", rows.Single(row => row.IsDir).Name);
        CollectionAssert.AreEqual(Enumerable.Range(0, 17000).Select(i => (long)i).ToArray(),
            rows.Where(row => !row.IsDir).Select(row => row.Metadata.Size).ToArray());
    }

    [TestMethod]
    public void SearchStreaming_SiblingOverridesFollowTheCurrentParentAcrossQueries()
    {
        using var fixture = LiveIndexFixture.Build("Z",
        [
            LiveIndexFixture.Root(),
            new(2, 1, "docs", FileRecordFlags.Directory),
            new(3, 2, "old", FileRecordFlags.None),
        ]);
        fixture.Index.Mutate((_, delta) =>
        {
            delta.Upsert(3, 2, "report-1.txt", FileRecordFlags.None, 1, 0, 0, 0);
            delta.Upsert(4, 2, "report-2.txt", FileRecordFlags.None, 2, 0, 0, 0);
        });
        var results = new List<SearchResult>();
        IndexV2Searcher.SearchStreaming(fixture.Index, @"docs\report", 10, results.Add, CancellationToken.None);
        Assert.HasCount(2, results);
        Assert.AreEqual(results[0].RankSortKey, results[1].RankSortKey);

        fixture.Index.Mutate((_, delta) => delta.Upsert(2, 1, "new", FileRecordFlags.Directory, 0, 0, 0, 0));
        results.Clear();
        IndexV2Searcher.SearchStreaming(fixture.Index, @"docs\report", 10, results.Add, CancellationToken.None);
        Assert.IsEmpty(results);
        IndexV2Searcher.SearchStreaming(fixture.Index, @"new\report", 10, results.Add, CancellationToken.None);
        Assert.HasCount(2, results);
        Assert.IsTrue(results.All(r => r.Path.StartsWith(@"Z:\new\", StringComparison.Ordinal)));
    }

    [TestMethod]
    [DataRow("report")]
    [DataRow(@"docs\report")]
    public void SearchStreaming_TiedOverridesAndLinksKeepTheirPhysicalRowsAcrossTombstones(string query)
    {
        using var fixture = LiveIndexFixture.Build("Z",
        [
            LiveIndexFixture.Root(),
            new(2, 1, "docs", FileRecordFlags.Directory),
            new(3, 2, "old-a", FileRecordFlags.None),
            new(4, 2, "old-b", FileRecordFlags.None),
        ]);
        fixture.Index.Mutate((_, delta) =>
        {
            delta.Upsert(4, 2, "report-b.txt", FileRecordFlags.None, 4, 0, 0, 0);
            delta.Upsert(3, 2, "report-a.txt", FileRecordFlags.None, 3, 0, 0, 0);
            delta.Upsert(5, 2, "report-x.txt", FileRecordFlags.None, 5, 0, 0, 0);
            delta.Remove(5);
            DeltaLinkOps.AddLink(delta, 6, 2, "report-d.txt", FileRecordFlags.None);
            DeltaLinkOps.AddLink(delta, 6, 2, "report-c.txt", FileRecordFlags.None);
        });

        fixture.Index.Read<object?>((snapshot, delta) =>
        {
            var rows = new List<SearchResult>();
            PathSearchFuzzy.SearchStreaming(snapshot, delta, query, int.MaxValue, rows.Add, CancellationToken.None, null);
            CollectionAssert.AreEqual(new[] { "report-a.txt", "report-b.txt", "report-d.txt", "report-c.txt" },
                rows.ConvertAll(row => row.Name));
            CollectionAssert.AreEqual(new long[] { 3, 4, 0, 0 }, rows.ConvertAll(row => row.Metadata.Size));
            Assert.HasCount(1, rows.Select(row => row.RankSortKey).Distinct());
            return null;
        });
    }

    [TestMethod]
    public void BoundedParallelPathSearch_EqualKeysAlwaysKeepTheSameRows()
    {
        using var fixture = BuildFixture();
        string[]? expected = null;
        for (var i = 0; i < 25; i++)
        {
            var rows = new List<SearchResult>();
            IndexV2Searcher.SearchStreaming(fixture.Index, @"docs\report", 10,
                rows.Add, CancellationToken.None, fileNameFilter: "*.txt");
            var paths = rows.Select(r => r.Path).ToArray();
            expected ??= paths;
            Assert.HasCount(10, rows);
            CollectionAssert.AreEqual(expected, paths);
        }
    }

    private const int UniqueNames = 1500; // past the fan-out's 1024-match threshold

    [TestMethod]
    public void ACancelledFanOut_IsOperationCanceledNotAnAggregateException()
    {
        using var fixture = BuildFixture();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        fixture.Index.Read<object?>((snapshot, delta) =>
        {
            // Without ParallelOptions.CancellationToken, Parallel.For wraps the body's throw into an
            // AggregateException, which is a different type the assertion below would reject.
            Assert.ThrowsExactly<OperationCanceledException>(() =>
                PathSearchFuzzy.SearchStreaming(snapshot, delta, @"z\report", 10, _ => { }, cancelled.Token, null));
            return null;
        });
    }

    [TestMethod]
    public void ACancelledPhaseAScan_DoesNotWalkTheWholeUniqueTable()
    {
        // Phase A used to take no token at all, so a broad path-mode query superseded by the next keystroke
        // still scanned every unique name on the drive -- several abandoned scans at once, each pinning
        // every core, which is the exact problem SearchMatcher.MatchUniques' own token exists to prevent.
        using var fixture = BuildFixture();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        fixture.Index.Read<object?>((snapshot, delta) =>
        {
            Assert.ThrowsExactly<OperationCanceledException>(() =>
                SearchMatcherPath.MatchUniquesForPath(snapshot, FzfPattern.Parse("report"), cancelled.Token));
            return null;
        });
    }

    [TestMethod]
    public void ACancelledDirOnlyScan_AbortsTheSerialBranchToo()
    {
        // A dir-only query ("src\") passes a null pattern and takes the serial branch rather than the
        // Parallel.For, so it never sees ParallelOptions' cancellation and needs the check in the loop.
        using var fixture = BuildFixture();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        fixture.Index.Read<object?>((snapshot, delta) =>
        {
            Assert.ThrowsExactly<OperationCanceledException>(() =>
                SearchMatcherPath.MatchUniquesForPath(snapshot, null, cancelled.Token));
            return null;
        });
    }

    [TestMethod]
    public void AnUncancelledPhaseA_StillReturnsEveryMatchingUnique()
    {
        using var fixture = BuildFixture();
        fixture.Index.Read<object?>((snapshot, delta) =>
        {
            Assert.HasCount(UniqueNames, SearchMatcherPath.MatchUniquesForPath(snapshot, FzfPattern.Parse("report")));
            return null;
        });
    }

    private static LiveIndexFixture BuildFixture()
    {
        var records = new List<FileRecord> { LiveIndexFixture.Root() };
        records.Add(new FileRecord(2, 1, "docs", FileRecordFlags.Directory));
        for (var i = 0; i < UniqueNames; i++)
            records.Add(new FileRecord((ulong)(i + 3), 2, $"report{i}.txt", FileRecordFlags.None));
        return LiveIndexFixture.Build("Z", records);
    }
}
