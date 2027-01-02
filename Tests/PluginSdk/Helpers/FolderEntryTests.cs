using System.IO;
using Lertaro.PluginSdk.Helpers;

namespace Lertaro.PluginSdk.Tests.Helpers;

[TestClass]
public sealed class FolderEntryTests
{
    [TestMethod]
    public void Read_UsesOneLevelWithVisibleDirectoriesFirstAndNamesIgnoringCase()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            folder.CreateSubdirectory("Zed");
            var nested = folder.CreateSubdirectory("alpha");
            File.WriteAllText(Path.Join(nested.FullName, "nested.txt"), "");
            File.WriteAllText(Path.Join(folder.FullName, "Blue"), "");
            File.WriteAllText(Path.Join(folder.FullName, "a.txt"), "");
            var hidden = folder.CreateSubdirectory("hidden");
            hidden.Attributes |= FileAttributes.Hidden;
            var system = Path.Join(folder.FullName, "system.txt");
            File.WriteAllText(system, "");
            File.SetAttributes(system, FileAttributes.System);
            var actual = FolderEntry.Read(folder.FullName);
            CollectionAssert.AreEqual(new FolderEntry[]
            {
                new("alpha", true), new("Zed", true), new("a.txt", false), new("Blue", false)
            }, actual);
        }
        finally { folder.Delete(recursive: true); }
    }

    [TestMethod]
    public void Read_CancellationPrecedesOpeningTheDirectory()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            FolderEntry.Read(Path.Join(Path.GetTempPath(), Path.GetRandomFileName()), cancellation.Token));
    }
}
