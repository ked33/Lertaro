using Lertaro.Core.Hook;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;

namespace Lertaro.Core.Tests.Hook;

[TestClass]
public sealed class RecentFolderTrackerTests
{
    private sealed class StubAdapter(bool isFileExplorer, Func<IntPtr, string, string, bool> recognize) : IInlineSearchAdapter
    {
        public string Name => "Stub";
        public bool IsFileExplorer => isFileExplorer;
        public bool CanHandle(IntPtr hwnd, string className, string processName) => false;
        public bool CanRecognizeHost(IntPtr hwnd, string className, string processName) => recognize(hwnd, className, processName);
        public bool CanTrigger(IntPtr focusedHwnd, string className) => false;
        public string? GetSearchScope(IntPtr hwnd) => null;
        public bool ExecuteItem(IntPtr hwnd, string path, string searchInput) => false;
        public bool GetDockBounds(IntPtr hwnd, out AdapterRect rect) { rect = default; return false; }
        public bool CanEnterActionsMode(IntPtr hwnd) => false;
    }

    private sealed class StubCollector(Func<IntPtr, string, string, bool> canHandle, Func<IntPtr, string?> readPath) : IActivePathCollector
    {
        public string Name => "Stub";
        public string TargetName => "Stub";
        public bool CanHandle(string className) => false;
        public bool CanHandle(IntPtr windowHwnd, string windowClassName, string processName) =>
            canHandle(windowHwnd, windowClassName, processName);
        public string? TryGetPath(IntPtr activeHwnd, string activeClassName, IntPtr windowHwnd, string windowClassName, string processName) =>
            readPath(windowHwnd);
    }

    [TestMethod]
    public void TracksNativeExplorerAndThirdPartyFileManagersButExcludesDesktopAndDialogs()
    {
        IInlineSearchAdapter[] adapters =
        [
            new StubAdapter(true, (_, cls, proc) => cls == "ArkeWindow" && proc == "arke"),
            new StubAdapter(false, (_, cls, _) => cls == "#32770")
        ];
        IActivePathCollector[] collectors =
        [
            new StubCollector((_, cls, proc) => cls == "ArkeWindow" && proc == "arke", _ => @"D:\Work"),
            new StubCollector((_, cls, _) => cls == "HwndWrapper[QuickPanel]", _ => @"D:\QuickPanel")
        ];

        Assert.IsTrue(ExplorerRecentFolderTracker.IsTrackableWindow(new(1), "CabinetWClass", "explorer", false, [], []));
        Assert.IsTrue(ExplorerRecentFolderTracker.IsTrackableWindow(new(2), "ArkeWindow", "arke", false, adapters, collectors));
        Assert.IsFalse(ExplorerRecentFolderTracker.IsTrackableWindow(new(2), "ArkeWindow", "arke", false, adapters, []));
        Assert.IsFalse(ExplorerRecentFolderTracker.IsTrackableWindow(new(3), "#32770", "notepad", false, adapters, collectors));
        Assert.IsFalse(ExplorerRecentFolderTracker.IsTrackableWindow(new(4), "HwndWrapper[QuickPanel]", "Lertaro", false, adapters, collectors));
        Assert.IsFalse(ExplorerRecentFolderTracker.IsTrackableWindow(new(5), "WorkerW", "explorer", true, adapters, collectors));
        Assert.IsFalse(ExplorerRecentFolderTracker.IsTrackableWindow(IntPtr.Zero, "ArkeWindow", "arke", false, adapters, collectors));
    }

    [TestMethod]
    public void CollectorPathReadReturnsFirstMatchingPathAndSurvivesThrowingCollector()
    {
        IActivePathCollector[] collectors =
        [
            new StubCollector((_, _, _) => true, _ => throw new InvalidOperationException("boom")),
            new StubCollector((_, cls, proc) => cls == "ArkeWindow" && proc == "arke", _ => @"D:\Work")
        ];

        Assert.AreEqual(@"D:\Work", ExplorerRecentFolderTracker.ReadCollectorPath(new(10), "ArkeWindow", "arke", collectors));
        Assert.IsNull(ExplorerRecentFolderTracker.ReadCollectorPath(new(10), "Notepad", "notepad", collectors));
    }

    [TestMethod]
    public void BurstCoalescesIntoOneReadAndDoesNotPollAfterward()
    {
        using var visited = new ManualResetEventSlim();
        var reads = 0;
        using var tracker = new ExplorerRecentFolderTracker((_, _, _) => visited.Set(),
            _ => { Interlocked.Increment(ref reads); return (10, @"C:\A"); }, (_, _) => true, quietMs: 750);
        tracker.Configure(true);
        for (var i = 0; i < 500; i++) tracker.Request(1);
        Assert.IsTrue(visited.Wait(10000));
        Assert.AreEqual(1, Volatile.Read(ref reads));
        Thread.Sleep(250);
        Assert.AreEqual(1, Volatile.Read(ref reads));
    }

    [TestMethod]
    public void BusyReadDoesNotSpawnMoreWorkersAndPendingReadUsesNewestWindow()
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        var reads = 0;
        string? recorded = null;
        using var tracker = new ExplorerRecentFolderTracker((_, path, _) => { recorded = path; finished.Set(); },
            target =>
            {
                Interlocked.Increment(ref reads);
                if (target == 1) { started.Set(); release.Wait(10000); }
                return (10, target == 1 ? @"C:\Old" : @"C:\New");
            }, (_, _) => true, quietMs: 20);
        try
        {
            tracker.Configure(true);
            tracker.Request(1);
            Assert.IsTrue(started.Wait(10000));
            for (var i = 0; i < 500; i++) tracker.Request(2);
            Thread.Sleep(100);
            Assert.AreEqual(1, Volatile.Read(ref reads));
            release.Set();
            Assert.IsTrue(finished.Wait(10000));
            Assert.AreEqual(@"C:\New", recorded);
            Assert.AreEqual(2, Volatile.Read(ref reads));
        }
        finally { release.Set(); }
    }

    [TestMethod]
    public void DisabledRecorderIgnoresPendingAndNewRequests()
    {
        var reads = 0;
        using var tracker = new ExplorerRecentFolderTracker((_, _, _) => { },
            _ => { Interlocked.Increment(ref reads); return (10, @"C:\A"); }, (_, _) => true, quietMs: 100);
        tracker.Configure(true);
        tracker.Request(1);
        tracker.Configure(false);
        tracker.Request(2);
        Thread.Sleep(250);
        Assert.AreEqual(0, Volatile.Read(ref reads));
    }

    [TestMethod]
    public void ChangedActiveTabDiscardsSample()
    {
        using var checkedTarget = new ManualResetEventSlim();
        var visits = 0;
        using var tracker = new ExplorerRecentFolderTracker((_, _, _) => Interlocked.Increment(ref visits),
            _ => (10, @"C:\OldTab"), (_, _) => { checkedTarget.Set(); return false; }, quietMs: 20);
        tracker.Configure(true);
        tracker.Request(1);
        Assert.IsTrue(checkedTarget.Wait(10000));
        Assert.AreEqual(0, Volatile.Read(ref visits));
    }
}
