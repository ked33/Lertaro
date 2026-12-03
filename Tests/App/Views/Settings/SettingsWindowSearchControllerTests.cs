using System.Diagnostics;
using System.Windows.Threading;
using Lertaro.App.Helpers;

namespace Lertaro.App.Tests.Views.Settings;

[TestClass]
public sealed class SettingsWindowSearchControllerTests
{
    [TestMethod]
    public async Task CaptureEntriesAsync_AlreadyCancelledDoesNotVisitEntries()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var visited = false;
        IEnumerable<SettingsSearchResultItem> Entries()
        {
            visited = true;
            yield return Entry(0);
        }

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            SettingsWindowSearchController.CaptureEntriesAsync(Entries(), cancellation.Token));

        Assert.IsFalse(visited);
    }

    [StaTestMethod]
    public void CaptureEntriesAsync_InputCancellationStopsBeforeVisitingTheNextEntry()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        using var cancellation = new CancellationTokenSource();
        var visits = 0;
        var disposed = false;
        IEnumerable<SettingsSearchResultItem> Entries()
        {
            try
            {
                for (var index = 0; index < 10; index++)
                {
                    visits++;
                    if (index == 0)
                    {
                        dispatcher.BeginInvoke(() => cancellation.Cancel(), DispatcherPriority.Input);
                        ExhaustSliceBudget();
                    }
                    yield return Entry(index);
                }
            }
            finally { disposed = true; }
        }

        var snapshot = SettingsWindowSearchController.CaptureEntriesAsync(Entries(), cancellation.Token);
        DrainDispatcher(dispatcher);

        Assert.IsTrue(snapshot.IsCanceled);
        Assert.Throws<OperationCanceledException>(() => snapshot.GetAwaiter().GetResult());
        Assert.AreEqual(1, visits);
        Assert.IsTrue(disposed);
    }

    [StaTestMethod]
    public void CaptureEntriesAsync_YieldsToInputAndKeepsEveryEntryInOrderOnTheDispatcher()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var entries = Enumerable.Range(0, 1024).Select(Entry).ToArray();
        var inputVisits = new List<int>();
        var visits = 0;
        var allReadsOnDispatcher = true;
        IEnumerable<SettingsSearchResultItem> Entries()
        {
            for (var index = 0; index < entries.Length; index++)
            {
                allReadsOnDispatcher &= dispatcher.CheckAccess();
                visits++;
                if (index is 0 or 512)
                {
                    dispatcher.BeginInvoke(() => inputVisits.Add(visits), DispatcherPriority.Input);
                    ExhaustSliceBudget();
                }
                yield return entries[index];
            }
        }

        var snapshot = SettingsWindowSearchController.CaptureEntriesAsync(Entries(), CancellationToken.None);
        DrainDispatcher(dispatcher);

        Assert.IsTrue(snapshot.IsCompletedSuccessfully);
        CollectionAssert.AreEqual(entries, snapshot.GetAwaiter().GetResult());
        CollectionAssert.AreEqual(new[] { 1, 513 }, inputVisits);
        Assert.IsTrue(allReadsOnDispatcher);
    }

    private static SettingsSearchResultItem Entry(int index) => new($"Entry {index}", "General", "General", null);

    private static void ExhaustSliceBudget()
    {
        // Force a batch boundary with a slow enumerator; assertions check event order, never elapsed time.
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < 5) Thread.SpinWait(100);
    }

    private static void DrainDispatcher(Dispatcher dispatcher)
    {
        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(() => frame.Continue = false, DispatcherPriority.ApplicationIdle);
        Dispatcher.PushFrame(frame);
    }
}
