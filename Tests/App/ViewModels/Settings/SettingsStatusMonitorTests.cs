using Lertaro.App.ViewModels.Settings;
using Lertaro.Core;
using Lertaro.Core.Indexer.Usn;

namespace Lertaro.App.Tests.ViewModels.Settings;

[TestClass]
public sealed class SettingsStatusMonitorTests
{
    [TestMethod]
    public void Snapshot_TimeoutBlocksSavingAndNextSuccessfulReadRestoresStreamedStatus()
    {
        var streamed = new UsnIndexer.IndexerStatus { State = "ready" };
        var settings = new MachineSettings();
        var disconnected = SettingsStatusMonitor.Snapshot(streamed, null);
        Assert.AreEqual("error", disconnected.Status.State);

        var restored = SettingsStatusMonitor.Snapshot(streamed, settings);
        Assert.AreSame(streamed, restored.Status);
        Assert.AreEqual("ready", restored.Status.State);
        Assert.AreSame(settings, restored.Settings);
    }

    [TestMethod]
    public async Task RefreshIfIdle_OverlappingTicksShareWorkAndNextTickCanRefresh()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        Task Refresh(CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            return pending.Task;
        }

        var first = SettingsStatusMonitor.RefreshIfIdle(Task.CompletedTask, Refresh, CancellationToken.None);
        var second = SettingsStatusMonitor.RefreshIfIdle(first, Refresh, CancellationToken.None);
        pending.SetResult();
        await Task.WhenAll(first, second);
        Assert.AreSame(first, second);
        Assert.AreEqual(1, calls);
        await SettingsStatusMonitor.RefreshIfIdle(first, Refresh, CancellationToken.None);
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public async Task RefreshIfIdle_ClosedWindowDoesNotScheduleWork()
    {
        var current = Task.CompletedTask;
        var result = SettingsStatusMonitor.RefreshIfIdle(current,
            _ => throw new InvalidOperationException("Unexpected refresh."), new CancellationToken(true));
        Assert.AreSame(current, result);
        await result;
    }
}
