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
        public bool CanPrepareRoot { get; init; }
        internal int Clears;
        internal int Reads;
        internal string? Directory;
        internal Action? OnRead;
        public bool CanProvide(ISearchResult result) => true;
        public IEnumerable<DynamicMenuItem> GetMenuItems(ISearchResult result, IntPtr hMenu)
        {
            Reads++;
            Directory = result.ContextDirectory;
            OnRead?.Invoke();
            yield return new() { Text = name };
        }

        public void ClearSession() => Clears++;
        public void ExecuteCommand(ISearchResult result, uint commandId, IntPtr ownerHwnd) { }
    }

    [TestMethod]
    public async Task PreparedRootsReuseHandlesAndBindTheActualDirectoryBeforeDeferredReads()
    {
        var folders = new Provider("Folders") { CanPrepareRoot = true };
        var commands = new Provider("Run here");
        var session = new QuickNavigationProviderSession([commands, folders]);
        var result = session.CreateResult();
        try
        {
            var groups = await session.LoadAsync(result, prepare: true);
            Assert.IsTrue(groups[0]!.Pending);
            Assert.AreEqual(0, commands.Reads);
            Assert.IsFalse(QuickNavigationProviderSession.IsCurrent(commands, result));
            Assert.IsFalse(groups[1]!.Pending);
            Assert.IsTrue(QuickNavigationProviderSession.IsCurrent(folders, result));
            Assert.IsTrue(session.Matches([commands, folders]));
            Assert.IsFalse(session.Matches([folders, commands]));
            Assert.IsFalse(session.Matches([new Provider("Run here"), folders]));
            Assert.IsFalse(session.Matches([folders]));

            session.Bind(result, @"\\server\share\work", () => throw new InvalidOperationException());
            var late = await session.FinishGroupAsync(0);
            Assert.AreSame(commands, late!.Provider);
            Assert.AreEqual(@"\\server\share\work", commands.Directory);
            Assert.AreEqual(commands.Directory, result.FullPath);
            Assert.AreEqual("work", result.Name);
            Assert.AreEqual(1, commands.Reads);
            Assert.AreEqual(1, folders.Reads);
        }
        finally { await session.CloseAsync(); }
        Assert.AreEqual(1, commands.Clears);
        Assert.AreEqual(1, folders.Clears);
    }

    [TestMethod]
    public async Task InFlightPreparationDoesNotHoldUpTheFirstUsableGroupOrRestartTheSlowOne()
    {
        using var release = new ManualResetEventSlim();
        var slow = new Provider("Slow") { CanPrepareRoot = true, OnRead = () => release.Wait(TimeSpan.FromSeconds(10)) };
        var fast = new Provider("Fast") { CanPrepareRoot = true };
        var session = new QuickNavigationProviderSession([slow, fast]);
        var result = new AppSearchResult();
        try
        {
            var preparing = session.LoadAsync(result, prepare: true);
            var page = await session.FirstPageAsync(result).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(preparing.IsCompleted);
            Assert.IsTrue(page[0]!.Pending);
            Assert.AreSame(fast, page[1]!.Provider);
            release.Set();
            var complete = await preparing;
            Assert.AreSame(complete[1], page[1]);
            Assert.AreSame(complete[0], await session.FinishGroupAsync(0));
            Assert.AreEqual(1, slow.Reads);
            Assert.AreEqual(1, fast.Reads);
        }
        finally { release.Set(); await session.CloseAsync(); }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task MissingDirectoryOnlyDelaysContextProvidersAndClosedMenusIgnoreTheReply(bool close)
    {
        using var release = new ManualResetEventSlim();
        var commands = new Provider("Context");
        var folders = new Provider("Folders") { CanPrepareRoot = true };
        var session = new QuickNavigationProviderSession([commands, folders]);
        var result = new AppSearchResult();
        try
        {
            session.Bind(result, null, () =>
            {
                release.Wait(TimeSpan.FromSeconds(10));
                return @"D:\Clicked";
            });
            var page = await session.FirstPageAsync(result).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsTrue(page[0]!.Pending);
            Assert.AreSame(folders, page[1]!.Provider);
            var pending = session.FinishGroupAsync(0);
            Assert.IsFalse(pending.IsCompleted);
            if (close) await session.CloseAsync();
            release.Set();
            var group = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            if (close)
            {
                Assert.IsNull(group);
                Assert.AreEqual(0, commands.Reads);
                Assert.AreEqual("", result.ContextDirectory);
            }
            else
            {
                Assert.AreSame(commands, group!.Provider);
                Assert.AreEqual(@"D:\Clicked", commands.Directory);
                Assert.AreEqual(1, commands.Reads);
            }
        }
        finally { release.Set(); await session.CloseAsync(); }
    }

    [TestMethod]
    public async Task OnlyContextProvidersStillProduceARealFirstPage()
    {
        var provider = new Provider("Only");
        var session = new QuickNavigationProviderSession([provider]);
        var result = new AppSearchResult();
        try
        {
            await session.LoadAsync(result, prepare: true);
            Assert.AreEqual(0, provider.Reads);
            var group = Assert.ContainsSingle(await session.FirstPageAsync(result));
            Assert.AreSame(provider, group!.Provider);
            Assert.IsFalse(group.Pending);
            Assert.AreEqual(1, provider.Reads);
        }
        finally { await session.CloseAsync(); }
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
