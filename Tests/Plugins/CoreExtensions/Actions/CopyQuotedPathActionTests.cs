using Lertaro.PluginSdk.Abstractions;
using Lertaro.Plugins.CoreExtensions.Actions;

namespace Lertaro.Plugins.CoreExtensions.Tests.Actions;

[TestClass]
public sealed class CopyQuotedPathActionTests
{
    [TestMethod]
    public void RegisteredImmediatelyAfterCopyPath_WithDistinctDefaultHotkey()
    {
        var actions = new CoreExtensionsPlugin().GetActions().ToList();
        var index = actions.FindIndex(action => action.GetType() == typeof(CopyPathAction));

        Assert.IsGreaterThanOrEqualTo(0, index);
        Assert.IsInstanceOfType<CopyQuotedPathAction>(actions[index + 1]);
        Assert.AreEqual("Ctrl+Shift+C", actions[index].Hotkey);
        Assert.AreEqual("Alt+Shift+C", actions[index + 1].Hotkey);
    }

    [TestMethod]
    public void CanExecute_RequiresAPathForEverySelectedItem()
    {
        var action = new CopyQuotedPathAction();
        var file = new FakeResult(@"Z:\missing.txt");

        Assert.IsTrue(action.CanExecute([file]));
        Assert.IsFalse(action.CanExecute([file, new FakeResult("")]));
        Assert.IsFalse(action.CanExecute([]));
    }

    [TestMethod]
    public void BuildText_QuotesSinglePathEvenWithoutSpaces()
    {
        var text = new CopyQuotedPathAction().BuildText([new FakeResult(@"C:\file.txt")]);

        Assert.AreEqual("\"C:\\file.txt\"", text);
    }

    [TestMethod]
    public void BuildText_QuotesEachPathInSelectionOrder_WithoutChangingPlainCopy()
    {
        const string file = @"C:\My Files\报告.txt";
        const string folder = @"\\server\share\";
        ISearchResult[] results = [new FakeResult(file), new FakeResult(folder, isDir: true)];

        Assert.AreEqual($"\"{file}\"{Environment.NewLine}\"{folder}\"", new CopyQuotedPathAction().BuildText(results));
        Assert.AreEqual($"{file}{Environment.NewLine}{folder}", new CopyPathAction().BuildText(results));
    }

    private sealed class FakeResult(string path, bool isDir = false) : ISearchResult
    {
        public string FullPath => path;
        public string Name => string.Empty;
        public string ContextDirectory => string.Empty;
        public bool IsDir => isDir;
        public bool IsApplication => false;
    }
}
