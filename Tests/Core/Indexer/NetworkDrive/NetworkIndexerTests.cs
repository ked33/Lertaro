using System.Reflection;

using Lertaro.Core.Indexer.NetworkDrive;
using Lertaro.Core.IndexV2.Persistence;
using Lertaro.Core.SearchIndex.Query;

namespace Lertaro.Core.Tests.Indexer.NetworkDrive;

[TestClass]
public sealed class NetworkIndexerTests
{
    // Parallel cases reuse Y and Z with different contents. Keep their snapshots out of the shared drive cache.
    private readonly DirectoryInfo _snapshots = Directory.CreateTempSubdirectory("lertaro-network-tests-");

    [TestCleanup]
    public void Cleanup() => _snapshots.Delete(recursive: true);

    [TestMethod]
    public void RefreshDrive_PendingProbe_PreservesCachedItemCount()
    {
        using var indexer = new NetworkIndexer();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(NetworkIndexer).GetField("_configured", flags)!.SetValue(indexer, true);
        var modes = (Dictionary<string, string>)typeof(NetworkIndexer).GetField("_refreshModes", flags)!.GetValue(indexer)!;
        var statuses = (Dictionary<string, NetworkIndexStatus>)typeof(NetworkIndexer).GetField("_statuses", flags)!.GetValue(indexer)!;
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        modes[root] = "Manual";
        statuses[root] = new NetworkIndexStatus { Drive = root, State = "cached", Items = 42 };

        Assert.IsTrue(indexer.RefreshDrive(root));

        var status = Assert.ContainsSingle(indexer.GetStatuses());
        Assert.AreEqual("indexing", status.State);
        Assert.AreEqual(42, status.Items);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(int.MaxValue)]
    public void SearchSnapshots_CategoryReachesEachShareBeforeItsLimit(int limit)
    {
        using var first = OpenShare("Y", "report.exe", "report-a.png");
        using var second = OpenShare("Z", "report.exe", "report-b.png");
        var rows = new List<SearchResult>();
        NetworkIndexerSearchExtensions.SearchSnapshots([first, second], SearchQueryParser.Parse("report"), "report", null,
            limit, rows.Add, CancellationToken.None, category: PluginSdk.Helpers.SearchCategoryFilter.Image);
        Assert.HasCount(Math.Min(2, limit), rows);
        Assert.IsTrue(rows.All(r => r.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)));
        if (limit >= 2)
            CollectionAssert.AreEquivalent(new[] { "report-a.png", "report-b.png" }, rows.ConvertAll(r => r.Name));
    }

    // Regression coverage: "complete" on its own must not count as cached when the pass finished with
    // directories it never captured. Gating on IsComplete alone is what left those directories missing
    // forever under the default Manual refresh mode, because nothing ever ran a second pass.
    [TestMethod]
    public void IsFullyCached_CompleteIndexWithUncapturedDirectories_IsNotFullyCached()
    {
        Assert.IsTrue(NetworkIndexer.IsFullyCached(isComplete: true, hasUncapturedDirectories: false));
        Assert.IsFalse(NetworkIndexer.IsFullyCached(isComplete: true, hasUncapturedDirectories: true));
        Assert.IsFalse(NetworkIndexer.IsFullyCached(isComplete: false, hasUncapturedDirectories: false));
        Assert.IsFalse(NetworkIndexer.IsFullyCached(isComplete: false, hasUncapturedDirectories: true));
    }

    [TestMethod]
    public void SearchSnapshots_BoundedLimitKeepsBestMatchesAcrossShares_NotFirstToArrive()
    {
        using var noisyShare = OpenShare(
            "Y",
            Enumerable.Range(0, 12).Select(i => $"AutofillStates{i}").ToArray());
        using var exactShare = OpenShare("Z", "code-atlas");

        var hits = new List<SearchResult>();
        NetworkIndexerSearchExtensions.SearchSnapshots(
            [noisyShare, exactShare],
            SearchQueryParser.Parse("atlas"),
            "atlas",
            directoryFilterLower: null,
            limit: 3,
            hits.Add,
            CancellationToken.None);

        Assert.HasCount(3, hits);
        Assert.AreEqual("code-atlas", hits[0].Name);
    }

    private NetworkIndex OpenShare(string drive, params string[] names)
    {
        var store = new FileRecordStore
        {
            SourceKey = drive,
            SourceKind = FileRecordSourceKind.NetworkMappedDrive,
            IdKind = FileRecordIdKind.SourceLocalId64,
            RootId = 1,
        };
        store.Records.Add(new FileRecord(1, 1, string.Empty, FileRecordFlags.Directory | FileRecordFlags.SourceRoot));
        for (var i = 0; i < names.Length; i++)
            store.Records.Add(new FileRecord((ulong)(i + 2), 1, names[i], FileRecordFlags.None));
        var path = Path.Combine(_snapshots.FullName, drive + ".idx");
        SnapshotWriter.Write(store, path);
        return NetworkIndex.FromSnapshotFile(drive, path);
    }
}
