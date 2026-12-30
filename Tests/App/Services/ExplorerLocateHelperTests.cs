using System.Diagnostics;
using Lertaro.App.Services;
using Lertaro.Core;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;
using static Lertaro.App.Tests.Services.ExplorerShellWindowsHelperTests;

namespace Lertaro.App.Tests.Services;

// Which folder a "locate in Explorer" should end up showing. Only the decision is covered: the rest of
// the call is ShellWindows COM against a live Explorer window.
[TestClass]
public sealed class ExplorerLocateHelperTests
{
    private sealed class Locator(bool accepted) : IFolderLocateAdapter
    {
        public string? Item { get; private set; }
        public string? Manager { get; private set; }

        public bool TryLocateAsDefault(string path, string? configuredManager)
        {
            Item = path;
            Manager = configuredManager;
            return accepted;
        }
    }

    [TestMethod]
    [DataRow(@"C:\Links\App.lnk", false)]
    [DataRow(@"C:\Program Files\App\App.exe", true)]
    [DataRow(@"C:\Data\Subfolder", true)]
    public void NativeLocateForwardsTheRequestedItemAndStopsAfterAcceptance(string path, bool enabled)
    {
        var manager = new DefaultFileManagerSetting { Enabled = enabled, Path = @"C:\Tools\arke.exe" };
        var first = new Locator(true);
        var other = new Locator(true);
        Assert.IsTrue(ExplorerLocateHelper.TryLocateWithAdapter(path, manager, [first, other]));
        Assert.AreEqual(path, first.Item);
        Assert.AreEqual(enabled ? manager.Path : null, first.Manager);
        Assert.IsNull(other.Item);
    }

    [TestMethod]
    [DataRow(@"C:\", false)]
    [DataRow("shell:AppsFolder", false)]
    [DataRow(@"relative\file", false)]
    [DataRow(@"C:\Data\file", true)]
    public void NativeLocateLeavesSpecialTargetsAndExplicitExplorerTabsToShell(string path, bool useExplorerTabs)
    {
        var adapter = new Locator(true);
        var manager = new DefaultFileManagerSetting { OpenFoldersInNewExplorerTabs = useExplorerTabs };
        Assert.IsFalse(ExplorerLocateHelper.TryLocateWithAdapter(path, manager, [adapter]));
        Assert.IsNull(adapter.Item);
    }

    [TestMethod]
    public void MissingOrDecliningAdaptersKeepShellFallback()
    {
        const string path = @"C:\Data\file.txt";
        var manager = new DefaultFileManagerSetting { Enabled = true, Path = @"C:\Other\manager.exe" };
        var adapter = new Locator(false);
        Assert.IsFalse(ExplorerLocateHelper.TryLocateWithAdapter(path, manager, []));
        Assert.IsFalse(ExplorerLocateHelper.TryLocateWithAdapter(path, manager, [adapter]));
        Assert.AreEqual(manager.Path, adapter.Manager);
    }

    [TestMethod]
    public void TrySelectActiveView_NoNativeTabs_MatchesOnlyTheRequestedParent()
    {
        var wrong = new FakeFolder { Self = new FakeItem { Path = @"C:\wrong" } };
        var target = new FakeFolder { Self = new FakeItem { Path = @"C:\target" } };
        var first = new FakeWindow(new FakeDocument(wrong, wrong));
        var second = new FakeWindow(new FakeDocument(target, target));
        Assert.IsFalse(ExplorerLocateHelper.TrySelectActiveView(first, IntPtr.Zero, @"C:\target", "same", out var stage));
        Assert.AreEqual("folder-mismatch", stage);
        Assert.IsNull(first.Document.SelectedItem);
        Assert.IsTrue(ExplorerLocateHelper.TrySelectActiveView(second, IntPtr.Zero, @"C:\TARGET\", "same", out _));
        Assert.AreSame(target.Item, second.Document.SelectedItem);
    }

    [TestMethod]
    public void TrySelectActiveView_UnknownTabOrMissingItem_DoesNotSelect()
    {
        var folder = new FakeFolder { Self = new FakeItem { Path = @"C:\target" }, Item = null };
        var view = new FakeWindow(new FakeDocument(folder, folder));
        Assert.IsFalse(ExplorerLocateHelper.TrySelectActiveView(view, new IntPtr(1), @"C:\target", "item", out var tab));
        Assert.AreEqual("tab-mismatch", tab);
        Assert.IsFalse(ExplorerLocateHelper.TrySelectActiveView(view, IntPtr.Zero, @"C:\target", "item", out var item));
        Assert.AreEqual("item-not-ready", item);
        Assert.IsNull(view.Document.SelectedItem);
    }

    [TestMethod]
    public void VerificationDeadline_NeverRestartsTheLocateBudget()
    {
        var second = Stopwatch.Frequency;
        Assert.AreEqual(2 * second, ExplorerLocateHelper.VerificationDeadline(5 * second, second));
        Assert.AreEqual(5 * second, ExplorerLocateHelper.VerificationDeadline(5 * second, 5 * second - 1));
        Assert.AreEqual(5 * second, ExplorerLocateHelper.VerificationDeadline(5 * second, 6 * second));
    }

    [TestMethod]
    [DataRow(@"C:\folder\file.txt", @"C:\folder")]
    [DataRow(@"C:\folder\sub", @"C:\folder")]
    [DataRow(@"C:\folder\sub\", @"C:\folder")]
    [DataRow(@"C:\folder\sub/", @"C:\folder")]
    [DataRow(@"C:\脚本", @"C:\")]
    [DataRow(@"\\server\share\sub\", @"\\server\share")]
    public void ResolveContainingFolder_FilesAndFoldersResolveToTheirParent(string path, string expected) =>
        Assert.AreEqual(expected, ExplorerLocateHelper.ResolveContainingFolder(path));

    [TestMethod]
    [DataRow(@"C:\")]
    [DataRow("shell:AppsFolder")]
    [DataRow("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}")]
    public void ResolveContainingFolder_NothingToShow_ReportsNoFolder(string path) =>
        // A drive root and a virtual shell token have no containing folder, which is what routes them to
        // the shell-locate fallback instead of pretending there was one to open. Null or empty, exactly:
        // only "no folder" is promised, not which spelling of it comes back.
        Assert.IsTrue(
            string.IsNullOrEmpty(ExplorerLocateHelper.ResolveContainingFolder(path)),
            $"'{path}' resolved to a containing folder");
}
