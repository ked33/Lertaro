using System.IO;
using Lertaro.App.Services.ShellMenu.QuickNav;

namespace Lertaro.App.Tests.Services.ShellMenu.QuickNav;

[TestClass]
public sealed class FolderSnapshotsTests
{
    [TestMethod]
    public async Task Read_SharesOneSnapshotWithinMenuButRefreshesNextSession()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var cache = new FolderSnapshots();
            File.WriteAllText(Path.Join(dir.FullName, "before"), "");
            var first = cache.GetAsync(dir.FullName, default);
            var second = cache.GetAsync(dir.FullName, default);
            Assert.AreSame(await first, await second);
            File.WriteAllText(Path.Join(dir.FullName, "after"), "");
            Assert.HasCount(1, await cache.GetAsync(dir.FullName, default));
            Assert.HasCount(2, await new FolderSnapshots().GetAsync(dir.FullName, default));
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                cache.GetAsync(dir.FullName, new CancellationToken(canceled: true)));
        }
        finally { dir.Delete(true); }
    }

    [TestMethod]
    public async Task Read_EvictsLeastRecentlyUsedDirectory()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var cache = new FolderSnapshots();
            var paths = Enumerable.Range(0, 9).Select(i => dir.CreateSubdirectory($"d{i}").FullName).ToArray();
            foreach (var path in paths.Take(8)) await cache.GetAsync(path, default);
            File.WriteAllText(Path.Join(paths[0], "new"), "");
            File.WriteAllText(Path.Join(paths[1], "new"), "");
            Assert.IsEmpty(await cache.GetAsync(paths[0], default));
            await cache.GetAsync(paths[8], default);
            Assert.IsEmpty(await cache.GetAsync(paths[0], default));
            Assert.HasCount(1, await cache.GetAsync(paths[1], default));
        }
        finally { dir.Delete(true); }
    }

    [TestMethod]
    public async Task Read_FailureDoesNotPoisonRetry()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var cache = new FolderSnapshots();
            var path = Path.Join(dir.FullName, "missing");
            await Assert.ThrowsAsync<DirectoryNotFoundException>(() => cache.GetAsync(path, default));
            Directory.CreateDirectory(path);
            Assert.IsEmpty(await cache.GetAsync(path, default));
        }
        finally { dir.Delete(true); }
    }
}
