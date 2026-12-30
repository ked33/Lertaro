using Lertaro.PluginSdk.Abstractions;
using Lertaro.PluginSdk.Services;
using Lertaro.Plugins.CoreExtensions.Actions;

namespace Lertaro.Plugins.CoreExtensions.Tests.Actions;

[TestClass]
[DoNotParallelize]
public sealed class ClipboardTextWriterTests
{
    [TestInitialize]
    public void Initialize() => Reset();

    [TestCleanup]
    public void Cleanup() => Reset();

    private static void Reset()
    {
        ClipboardService.SetTextAsyncFunc = null;
        PluginNotificationService.ShowRequestFunc = null;
    }

    [TestMethod]
    public void Execute_AllTextActionsUseTheSameHostWriter()
    {
        var copies = new List<string>();
        ClipboardService.SetTextAsyncFunc = text =>
        {
            copies.Add(text);
            return Task.CompletedTask;
        };
        ISearchResult[] selection = [new Result()];
        new CopyPathAction().Execute(selection, null!);
        new CopyQuotedPathAction().Execute(selection, null!);
        new CopyNameAction().Execute(selection, null!);
        new CopyNameWithoutExtensionAction().Execute(selection, null!);

        CollectionAssert.AreEqual(new[] { selection[0].FullPath, $"\"{selection[0].FullPath}\"", "item.txt", "item" }, copies);
    }

    [TestMethod]
    public async Task CopyAsync_FailureReportsActionAndNeverShowsTheCopiedText()
    {
        var action = new CopyPathAction();
        ClipboardService.SetTextAsyncFunc = _ => Task.FromException(new InvalidOperationException("failed"));
        NotificationRequest? notice = null;
        PluginNotificationService.ShowRequestFunc = (request, _) => { notice = request; return null; };
        await ClipboardTextWriter.CopyAsync(action, "private text");

        Assert.IsNotNull(notice);
        Assert.AreEqual(action.DisplayName, notice.Title);
        Assert.AreEqual(TranslationService.Get("Action_CopyTextFailed"), notice.Message);
    }

    private sealed class Result : ISearchResult
    {
        public string Name => "item.txt";
        public string FullPath => @"C:\folder\item.txt";
        public string ContextDirectory => @"C:\folder";
        public bool IsDir => false;
        public bool IsApplication => false;
    }
}
