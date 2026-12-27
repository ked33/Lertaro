using Lertaro.Core.IndexV2.Search;

namespace Lertaro.Core.Tests.IndexV2.Search;

[TestClass]
public sealed class NameSearchTests
{
    [TestMethod]
    public void SearchStreaming_DenseResultsPreserveSiblingPathsAtTheDepthLimit()
    {
        var entries = new List<FileRecord> { LiveIndexFixture.Root() };
        for (ulong id = 2; id <= 514; id++)
            entries.Add(new FileRecord(id, id - 1, $"d{id}", FileRecordFlags.Directory));
        for (ulong i = 0; i < 1100; i++)
            entries.Add(new FileRecord(515 + i, i % 2 == 0 ? 514UL : 510UL, $"target-{i}.txt", FileRecordFlags.None, (long)i));
        using var fixture = LiveIndexFixture.Build("Z", entries);
        var rows = new List<SearchResult>();
        IndexV2Searcher.SearchStreaming(fixture.Index, "target", int.MaxValue, rows.Add, CancellationToken.None);

        Assert.HasCount(1100, rows);
        fixture.Index.Read<object?>((snapshot, delta) =>
        {
            foreach (var row in rows)
            {
                var index = snapshot.FirstRowForId((ulong)row.Metadata.Size + 515);
                Assert.AreEqual(delta.GetFullPath(index), row.Path);
            }
            return null;
        });
    }

    [TestMethod]
    public void SearchStreaming_MultipleChunksKeepRankKeysAndTiedRowsAcrossFilters()
    {
        var entries = new List<FileRecord> { LiveIndexFixture.Root() };
        for (var i = 0; i < 18000; i++)
            entries.Add(new FileRecord((ulong)i + 2, 1, $"Report-{i:D5}.txt", FileRecordFlags.None, i));
        entries.Add(new FileRecord(18002, 1, "Report-00000.txt", FileRecordFlags.None, 18000));
        entries.Add(new FileRecord(18003, 1, "Report-other.md", FileRecordFlags.None));
        using var fixture = LiveIndexFixture.Build("Z", entries);
        var rows = new List<SearchResult>();
        IndexV2Searcher.SearchStreaming(fixture.Index, "report", int.MaxValue, rows.Add, CancellationToken.None,
            fileNameFilter: "*.txt");

        Assert.HasCount(18001, rows);
        CollectionAssert.AreEqual(Enumerable.Range(0, 18001).Select(i => (long)i).ToArray(), rows.Select(r => r.Metadata.Size).ToArray());
        Assert.IsTrue(rows.All(row => row.RankSortKey == rows[0].RankSortKey));
    }

    [TestMethod]
    public void SearchStreaming_RefinedKeysMatchTheHighlightMaskOnOverlapsAndNormalizedNames()
    {
        string[] names = ["aaa.txt", "aaa_aaa", "aaaaaa", "baaaaa-aaA-aaaaaaa.txt", "aaaAAA-aaa", "aAaa", "b-AAA", "报告ＡＡＡ", "a-a-a", "e\u0301aaa"];
        var entries = names.Select((name, i) => new FileRecord((ulong)i + 2, 1, name, FileRecordFlags.None));
        using var fixture = LiveIndexFixture.Build("Z", entries.Prepend(LiveIndexFixture.Root()));
        var pattern = Core.SearchIndex.Fzf.FzfPattern.Parse("aaa");
        var rows = new List<SearchResult>();
        IndexV2Searcher.SearchStreaming(fixture.Index, "aaa", int.MaxValue, rows.Add, CancellationToken.None);

        Assert.IsTrue(rows.Count >= 5);
        foreach (var row in rows)
        {
            var rank = Core.SearchIndex.FuzzyMatcher.ComputeMatchRank(row.Name, pattern);
            Assert.AreEqual(SearchResultRelevance.HighKey(rank), (uint)(row.RankSortKey >> 32), row.Name);
        }
    }

    [TestMethod]
    [DataRow("report.txt", "*.md")]
    [DataRow("report报告.txt", "*.md")]
    public void SearchStreaming_WildcardRejectionOnlyKeepsTheDirectorySharingTheName(string name, string filter)
    {
        using var fixture = LiveIndexFixture.Build("Z",
        [
            LiveIndexFixture.Root(),
            new(2, 1, name, FileRecordFlags.Directory),
            new(3, 2, name, FileRecordFlags.None),
            new(4, 2, "report.md", FileRecordFlags.None),
        ]);
        var rows = new List<SearchResult>();
        IndexV2Searcher.SearchStreaming(fixture.Index, "report", int.MaxValue, rows.Add, CancellationToken.None,
            fileNameFilter: filter);

        Assert.HasCount(2, rows);
        Assert.AreEqual(name, rows.Single(row => row.IsDir).Name);
        Assert.AreEqual("report.md", rows.Single(row => !row.IsDir).Name);
    }

    [TestMethod]
    public void SearchStreaming_CallbackFailurePropagatesAndDoesNotCacheAPartialPage()
    {
        using var fixture = LiveIndexFixture.Build("Z",
        [
            LiveIndexFixture.Root(),
            new(2, 1, "report.txt", FileRecordFlags.None),
            new(3, 1, "report.md", FileRecordFlags.None),
        ]);
        var failure = new InvalidOperationException();
        var thrown = Assert.ThrowsExactly<InvalidOperationException>(() =>
            IndexV2Searcher.SearchStreaming(fixture.Index, "report", 2, _ => throw failure, CancellationToken.None));
        Assert.AreSame(failure, thrown);
        Assert.AreEqual(0, fixture.Index.SearchPages.RetainedEntryCount);

        var rows = new List<SearchResult>();
        IndexV2Searcher.SearchStreaming(fixture.Index, "report", 2, rows.Add, CancellationToken.None);
        Assert.HasCount(2, rows);
    }

    [TestMethod]
    public void Refinement_CancelledQuery_DoesNotRewriteRanks()
    {
        using var fixture = LiveIndexFixture.Build("Z", [LiveIndexFixture.Root(), new(2, 1, "report.txt", FileRecordFlags.None)]);
        fixture.Index.Read<object?>((snapshot, delta) =>
        {
            var ranks = new List<Core.SearchIndex.Fzf.FzfRank> { new(1, 123, 456) };
            var expected = ranks.ToArray();
            var token = new CancellationToken(canceled: true);
            var pattern = Core.SearchIndex.Fzf.FzfPattern.Parse("report");
            Assert.ThrowsExactly<OperationCanceledException>(() => NameSearch.RefineRanks(snapshot, delta, pattern, ranks, token));
            CollectionAssert.AreEqual(expected, ranks);
            Assert.ThrowsExactly<OperationCanceledException>(() => Core.IndexV2.Search.PathMode.PathSearchFuzzy.RefineWithWeight(snapshot, delta, null, pattern, ranks, token));
            CollectionAssert.AreEqual(expected, ranks);
            return null;
        });
    }

    [TestMethod]
    public void SearchStreaming_WholeNameMatchOutranksAncestorCompletedMatch()
    {
        using var fixture = LiveIndexFixture.Build("Z", new[]
        {
            LiveIndexFixture.Root(),
            new FileRecord(2, 1, "FX_Archive_Ocr", FileRecordFlags.Directory),
            new FileRecord(3, 1, "Archive", FileRecordFlags.Directory),
            new FileRecord(4, 3, "Ocr.md", FileRecordFlags.None),
        });
        var results = new List<SearchResult>();

        IndexV2Searcher.SearchStreaming(fixture.Index, "archive ocr", 10, results.Add, CancellationToken.None);

        var wholeName = results.Single(result => result.Path == @"Z:\FX_Archive_Ocr");
        var ancestorCompleted = results.Single(result => result.Path == @"Z:\Archive\Ocr.md");

        Assert.IsLessThan(0, SearchResultRankComparer.Instance.Compare(wholeName, ancestorCompleted));
    }

    // A whole-word hit later in the name ("code-atlas") beats a word-start hit at the left edge
    // ("atlasing*"); the exact/left-contiguous "atlas" still leads both.
    [TestMethod]
    public void SearchStreaming_LimitKeepsWholeWordHitsAheadOfWordStarts()
    {
        var records = new List<FileRecord>
        {
            LiveIndexFixture.Root(),
            new(2, 1, "code-atlas", FileRecordFlags.Directory),
            new(3, 1, "atlas", FileRecordFlags.Directory),
        };
        ulong id = 10;
        for (var i = 0; i < 20; i++)
        {
            records.Add(new FileRecord(id++, 1, $"atlasing{i}", FileRecordFlags.Directory));
            records.Add(new FileRecord(id++, 1, $"AutofillStates{i}", FileRecordFlags.None));
        }
        using var fixture = LiveIndexFixture.Build("Z", records.ToArray());
        var results = new List<SearchResult>();

        IndexV2Searcher.SearchStreaming(fixture.Index, "atlas", 5, results.Add, CancellationToken.None);

        var names = results.Order(SearchResultRankComparer.Instance).Select(result => result.Name).ToList();
        Assert.HasCount(5, names);
        CollectionAssert.AreEqual(new[] { "atlas", "code-atlas" }, names.Take(2).ToArray());
        Assert.IsTrue(names.Skip(2).All(name => name.StartsWith("atlasing", StringComparison.Ordinal)), string.Join(", ", names));
    }

    // Second half of the reported case: every "Atlas*" file starts at 0 and is contiguous; the later
    // "code-atlas" is not left-contiguous and must not take the cut.
    [TestMethod]
    public void SearchStreaming_LimitKeepsTheLeftContiguousHitAheadOfALaterWholeWord()
    {
        var records = new List<FileRecord>
        {
            LiveIndexFixture.Root(),
            new(2, 1, "Games", FileRecordFlags.Directory),
            new(3, 2, "Content", FileRecordFlags.Directory),
            new(4, 3, "Missions", FileRecordFlags.Directory),
            new(5, 1, "code-atlas", FileRecordFlags.Directory),
        };
        ulong id = 10;
        for (var i = 0; i < 20; i++)
            records.Add(new FileRecord(id++, 4, $"Atlas{i}.xml", FileRecordFlags.None));
        using var fixture = LiveIndexFixture.Build("Z", records.ToArray());
        var results = new List<SearchResult>();

        IndexV2Searcher.SearchStreaming(fixture.Index, "atlas", 3, results.Add, CancellationToken.None);

        Assert.IsTrue(results.Order(SearchResultRankComparer.Instance).First().Name.StartsWith("Atlas", StringComparison.Ordinal));
    }

    // Coverage is a match key; recency and depth are not. A shorter left-contiguous name with the same
    // matched length wins over a longer one.
    [TestMethod]
    public void SearchStreaming_LimitKeepsHigherCoverageAheadOfLongerNames()
    {
        var records = new List<FileRecord>
        {
            LiveIndexFixture.Root(),
            new(2, 1, "atlas-notes.txt", FileRecordFlags.None),
            new(3, 1, "atlas1.txt", FileRecordFlags.None),
        };
        ulong id = 10;
        for (var i = 0; i < 20; i++)
            records.Add(new FileRecord(id++, 1, $"atlas{i}.txt", FileRecordFlags.None));
        using var fixture = LiveIndexFixture.Build("Z", records.ToArray());
        var results = new List<SearchResult>();

        IndexV2Searcher.SearchStreaming(fixture.Index, "atlas", 3, results.Add, CancellationToken.None);

        Assert.AreEqual("atlas0.txt", results.Order(SearchResultRankComparer.Instance).First().Name);
    }

    [TestMethod]
    public void SearchStreaming_HalfWidthQueryMatchesFullWidthName()
    {
        using var fixture = LiveIndexFixture.Build("Z", new[]
        {
            LiveIndexFixture.Root(),
            new FileRecord(2, 1, "ｆａｓｔ.txt", FileRecordFlags.None),
        });
        var results = new List<SearchResult>();

        IndexV2Searcher.SearchStreaming(fixture.Index, "fast", 10, results.Add, CancellationToken.None);

        Assert.HasCount(1, results);
        Assert.AreEqual("ｆａｓｔ.txt", results[0].Name);
    }

    [TestMethod]
    public void SearchStreaming_FileNameFilterIsAppliedBeforeTheCandidateLimit()
    {
        using var fixture = LiveIndexFixture.Build("Z", new[]
        {
            LiveIndexFixture.Root(),
            new FileRecord(2, 1, "Archive.txt", FileRecordFlags.None),
            new FileRecord(3, 1, "Archive.md", FileRecordFlags.None),
        });
        var results = new List<SearchResult>();

        IndexV2Searcher.SearchStreaming(fixture.Index, "archive", 1, results.Add, CancellationToken.None,
            fileNameFilter: "*.md");

        Assert.HasCount(1, results);
        Assert.AreEqual("Archive.md", results[0].Name);
    }

    // PublishRanks skips a second SearchResultRelevance.Apply computation for any row RefineRanks
    // already packed the exact same relevance key into (see PublishRanks' `refined` guard) -- correct
    // only because RefineRanks and Apply are proven to compute an identical key from the same
    // (name, pattern)/(path, pattern) inputs. int.MaxValue mirrors the Full window's fileLimit (the
    // worst case from the investigated regression: scanKeep collapses to "everything matched", so
    // RefineRanks -- and, were the skip wrong, a second Apply -- runs over nearly every result).
    // Three different match qualities for the same query, so a divergence between the packed key and a
    // fresh Apply would surface as a wrong relative order, not merely as extra CPU time nothing here
    // can observe directly.
    [TestMethod]
    public void SearchStreaming_UnboundedWindowRanksCorrectlyWithoutASecondRelevanceApply()
    {
        using var fixture = LiveIndexFixture.Build("Z", new[]
        {
            LiveIndexFixture.Root(),
            new FileRecord(2, 1, "report", FileRecordFlags.None),
            new FileRecord(3, 1, "monthly-report", FileRecordFlags.None),
            new FileRecord(4, 1, "r_e_p_o_r_t", FileRecordFlags.None),
        });
        var results = new List<SearchResult>();

        IndexV2Searcher.SearchStreaming(fixture.Index, "report", int.MaxValue, results.Add, CancellationToken.None);

        var names = results.Order(SearchResultRankComparer.Instance).Select(result => result.Name).ToList();
        CollectionAssert.AreEqual(new[] { "report", "monthly-report", "r_e_p_o_r_t" }, names);
    }
}
