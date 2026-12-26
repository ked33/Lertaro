using Lertaro.App.Services.ShellMenu.QuickNav;
using Lertaro.PluginSdk.Abstractions;
using Lertaro.PluginSdk.Abstractions.Plugins;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;

namespace Lertaro.App.Tests.Services.ShellMenu.QuickNav;

[TestClass]
[DoNotParallelize]
public sealed class QuickNavigationProviderSessionTests
{
    private sealed class Provider(string name) : IQuickNavigationProvider
    {
        public string GroupName => name;
        internal int Clears;
        internal Action? OnRead;
        public bool CanProvide(ISearchResult result) => true;
        public IEnumerable<DynamicMenuItem> GetMenuItems(ISearchResult result, IntPtr hMenu)
        {
            OnRead?.Invoke();
            yield return new() { Text = name };
        }

        public void ClearSession() => Clears++;
        public void ExecuteCommand(ISearchResult result, uint commandId, IntPtr ownerHwnd) { }
    }

    [TestMethod]
    public async Task LoadAsync_SkipsFailedProviderAndKeepsConfiguredOrder()
    {
        var first = new Provider("First");
        var bad = new Provider("Bad") { OnRead = () => throw new InvalidOperationException() };
        var last = new Provider("Last");
        var session = new QuickNavigationProviderSession([first, bad, last]);
        try
        {
            var groups = await session.LoadAsync(new());
            Assert.AreSame(first, groups[0]!.Provider);
            Assert.IsNull(groups[1]);
            Assert.AreSame(last, groups[2]!.Provider);
        }
        finally { await session.CloseAsync(); }
        Assert.AreEqual(1, bad.Clears);
    }

    [TestMethod]
    public async Task CloseAsync_DoesNotBlockCallerOrClearDuringProviderRead()
    {
        using var finish = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new Provider("Slow")
        {
            OnRead = () =>
            {
                started.SetResult();
                finish.Wait(TimeSpan.FromSeconds(5));
            }
        };
        var session = new QuickNavigationProviderSession([provider]);
        var result = new AppSearchResult();
        var loading = session.LoadAsync(result);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(QuickNavigationProviderSession.IsCurrent(provider, result));
        var cleanup = session.CloseAsync();
        try
        {
            Assert.IsFalse(QuickNavigationProviderSession.IsCurrent(provider, result));
            Assert.IsFalse(cleanup.IsCompleted);
            Assert.AreEqual(0, provider.Clears);
        }
        finally { finish.Set(); }
        Assert.IsNull((await loading)[0]);
        await cleanup;
        Assert.AreEqual(1, provider.Clears);
    }

    [TestMethod]
    public async Task CloseAsync_CancelsPendingSnapshotBeforeWaitingForTheProviderLock()
    {
        var provider = new Provider("Folders");
        var session = new QuickNavigationProviderSession([provider]);
        var result = new AppSearchResult();
        await session.LoadAsync(result);
        var closed = session.Closed;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.OnRead = () =>
        {
            using var finished = new ManualResetEventSlim();
            using var registration = closed.Register(finished.Set);
            started.SetResult();
            Assert.IsTrue(finished.Wait(TimeSpan.FromSeconds(5)));
        };
        var loading = Task.Run(() => QuickNavigationProviderSession.LoadChildren(provider, result, 1));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await session.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await loading;
        Assert.IsTrue(closed.IsCancellationRequested);
        Assert.AreEqual(1, provider.Clears);
        await session.CloseAsync();
        Assert.AreEqual(1, provider.Clears);
    }

    [TestMethod]
    public async Task ReplacedSession_LateCloseAndQueuedChildrenCannotTouchCurrentHandles()
    {
        var provider = new Provider("Folders");
        var first = new QuickNavigationProviderSession([provider]);
        var second = new QuickNavigationProviderSession([provider]);
        var oldResult = new AppSearchResult();
        var newResult = new AppSearchResult();
        await first.LoadAsync(oldResult);
        await second.LoadAsync(newResult);
        try
        {
            await first.CloseAsync();
            Assert.AreEqual(1, provider.Clears);
            Assert.IsFalse(QuickNavigationProviderSession.IsCurrent(provider, oldResult));
            Assert.IsTrue(QuickNavigationProviderSession.IsCurrent(provider, newResult));
            Assert.IsEmpty(QuickNavigationProviderSession.LoadChildren(provider, oldResult, 1));
            Assert.HasCount(1, QuickNavigationProviderSession.LoadChildren(provider, newResult, 1));
        }
        finally { await second.CloseAsync(); }
        Assert.AreEqual(2, provider.Clears);
    }
}
