using Lertaro.Core.Indexer.NetworkDrive.Walk;

namespace Lertaro.Core.Tests.Indexer.NetworkDrive.Walk;

[TestClass]
public sealed class WhitelistWalkTests
{
    [TestMethod]
    public void ScanAndResume_ReachWhitelistUnderExcludedParentWithoutIncludingSiblings()
    {
        using var dir = new TempDirectory();
        var excluded = Path.Combine(dir.Path, ".excluded");
        var allowed = Directory.CreateDirectory(Path.Combine(excluded, "allowed")).FullName;
        var cache = Directory.CreateDirectory(Path.Combine(allowed, ".cache")).FullName;
        File.WriteAllText(Path.Combine(cache, "keep.tmp"), "x");
        File.WriteAllText(Path.Combine(excluded, "sibling.txt"), "x");
        File.WriteAllText(Path.Combine(dir.Path, ".gitignore"), ".excluded\n*.tmp\n");
        File.WriteAllText(Path.Combine(allowed, ".ignore"), "*\n");

        var without = Scan(dir.Path, []);
        Assert.IsFalse(without.Records.Any(r => r.Name == "keep.tmp"));

        var withWhitelist = Scan(dir.Path, [allowed], without);
        Assert.IsTrue(withWhitelist.Records.Any(r => r.Name == ".excluded"), "The tree needs the ancestor row.");
        Assert.IsTrue(withWhitelist.Records.Any(r => r.Name == "keep.tmp"));
        Assert.IsFalse(withWhitelist.Records.Any(r => r.Name == "sibling.txt"));

        var rules = ExclusionRuleSet.From(new UserSettings { WhitelistedPaths = [allowed],
            IndexRules = [new() { Pattern = ".*", Effect = IndexRuleEffect.Exclude }] });
        Assert.IsTrue(rules.IsExcludedPath(excluded, true), "Traversal must not reveal an excluded ancestor in search.");
        Assert.IsFalse(rules.IsExcludedPath(Path.Combine(cache, "keep.tmp"), false));

        var removed = Scan(dir.Path, [], withWhitelist);
        Assert.IsFalse(removed.Records.Any(r => r.Name == "keep.tmp"));
    }

    [TestMethod]
    public void TemporaryFailureAfterRename_CarriesOnlyTheAllowedSubtreeUntilRecovery()
    {
        using var dir = new TempDirectory();
        var excluded = Path.Combine(dir.Path, ".excluded");
        var staging = Directory.CreateDirectory(Path.Combine(dir.Path, "staging", "allowed")).FullName;
        File.WriteAllText(Path.Combine(staging, "keep.txt"), "keep");
        File.WriteAllText(Path.Combine(dir.Path, "staging", "omit.txt"), "omit");
        Directory.Move(Path.Combine(dir.Path, "staging"), excluded);
        var allowed = Path.Combine(excluded, "allowed");
        var baseline = Scan(dir.Path, [allowed]);
        var store = new FileRecordStore { RootId = 1 };
        store.Records.Add(baseline.Records[0]);
        var builder = new TreeBuilder(store, dir.Path, dir.Path,
            new WalkOptions([], [".*"], [], 0, 1, true, [allowed]), CancellationToken.None,
            (_, _) => { }, diffBaseline: TreeDiffBaseline.From(baseline));
        builder.RegisterDirectoryIndices(0, store.Records);
        builder.WalkDirectory(new WorkItem(dir.Path, dir.Path, 1, 0, NetworkIgnoreRuleSet.Empty),
            _ => throw new System.ComponentModel.Win32Exception(64), _ => false);
        CollectionAssert.AreEquivalent(new[] { ".excluded", "allowed", "keep.txt" },
            store.Records.Skip(1).Select(r => r.Name).ToArray());

        File.WriteAllText(Path.Combine(allowed, "new.txt"), "new");
        var recovered = Scan(dir.Path, [allowed], store);
        CollectionAssert.AreEquivalent(new[] { ".excluded", "allowed", "keep.txt", "new.txt" },
            recovered.Records.Skip(1).Select(r => r.Name).ToArray());
    }

    [TestMethod]
    public void Whitelist_DoesNotDisableTraversalDepthLimit()
    {
        var root = Path.Combine(Path.GetTempPath(), "lertaro-whitelist-depth");
        var filter = WalkFilter.Create(root, new WalkOptions([], [".*"], [], 1, 1, false, [root]));
        Assert.IsFalse(filter.ShouldDescend(Path.Combine(root, "a", "b"), FileAttributes.Directory, 2, NetworkIgnoreRuleSet.Empty));
    }

    private static FileRecordStore Scan(string root, string[] whitelist, FileRecordStore? previous = null)
    {
        var store = new FileRecordStore { RootId = 1 };
        store.Records.Add(new FileRecord(1, 1, "", FileRecordFlags.Directory | FileRecordFlags.SourceRoot));
        var builder = new TreeBuilder(store, root, root,
            new WalkOptions([], [".*"], [], 0, 1, true, whitelist),
            CancellationToken.None, (_, _) => { }, diffBaseline: TreeDiffBaseline.From(previous), recheckExclusions: previous != null);
        builder.RegisterDirectoryIndices(0, store.Records);
        builder.Run();
        return store;
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("lertaro-tests-").FullName;
        public void Dispose() { try { Directory.Delete(Path, recursive: true); } catch { } }
    }
}
