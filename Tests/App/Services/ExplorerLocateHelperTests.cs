using System.Diagnostics;
using Lertaro.App.Services;
using static Lertaro.App.Tests.Services.ExplorerShellWindowsHelperTests;

namespace Lertaro.App.Tests.Services;

// Which folder a "locate in Explorer" should end up showing. Only the decision is covered: the rest of
// the call is ShellWindows COM against a live Explorer window.
[TestClass]
public sealed class ExplorerLocateHelperTests
{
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
