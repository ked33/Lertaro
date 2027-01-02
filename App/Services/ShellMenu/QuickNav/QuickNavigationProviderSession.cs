using System.IO;
using System.Runtime.CompilerServices;
using Lertaro.App.Services.Plugin;
using Lertaro.Core.Wire;
using Lertaro.PluginSdk.Abstractions;
using Lertaro.PluginSdk.Abstractions.Plugins;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;

namespace Lertaro.App.Services.ShellMenu.QuickNav;

// Each provider owns one mutable set of handles. Never wait for it on the dispatcher:
// a worker rendering a plugin's icon can itself be waiting on Dispatcher.Invoke.
internal sealed class QuickNavigationProviderSession(IQuickNavigationProvider[] providers)
{
    private sealed class ProviderState
    {
        internal volatile QuickNavigationProviderSession? Owner;
    }

    private static readonly ConditionalWeakTable<IQuickNavigationProvider, ProviderState> States = new();
    private readonly CancellationTokenSource _lifetime = new();
    internal CancellationToken Closed => _lifetime.Token;
    private bool IsClosed => _lifetime.IsCancellationRequested;
    private AppSearchResult? _result;
    private Task<Group?>[] _reads = [];
    private Task _contextReady = Task.CompletedTask;

    internal sealed record Group(IQuickNavigationProvider Provider, IReadOnlyList<DynamicMenuItem> Items, bool Pending = false);

    internal AppSearchResult CreateResult(string? folder = null)
    {
        var closed = Closed;
        var path = folder ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new AppSearchResult
        {
            FullPath = path, Name = Path.GetFileName(path), IsDir = true,
            OpenedFolderPathsLoader = () => CaptureOpenedFoldersAsync(closed)
        };
    }

    private static async Task<IReadOnlyList<string>> CaptureOpenedFoldersAsync(CancellationToken closed)
    {
        if (closed.IsCancellationRequested) return [];
        var hookClient = App.HookClient;
        if (hookClient?.IsConnected != true)
            return PluginSdk.Services.ExplorerPathService.GetOpenedFolderPaths();
        var completion = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<IReadOnlyList<string>> handler = _ => completion.TrySetResult(PluginSdk.Services.ExplorerPathService.GetOpenedFolderPaths());
        hookClient.OnOpenedFoldersCaptured += handler;
        try
        {
            hookClient.SendMessage(new IpcMessage { Id = IpcMessageId.RequestOpenedFolders });
            return await completion.Task.WaitAsync(TimeSpan.FromMilliseconds(2100), closed).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (closed.IsCancellationRequested) { return []; }
        catch (TimeoutException) { }
        finally { hookClient.OnOpenedFoldersCaptured -= handler; }
        return PluginSdk.Services.ExplorerPathService.GetOpenedFolderPaths();
    }

    internal bool Matches(IQuickNavigationProvider[] current) =>
        providers.SequenceEqual(current, ReferenceEqualityComparer.Instance);

    private void Start(AppSearchResult result, bool prepare)
    {
        _result = result;
        _reads = providers.Select(provider => ReadRootAsync(provider, result, prepare)).ToArray();
    }

    internal Task<Group?[]> LoadAsync(AppSearchResult result, bool prepare = false)
    {
        Start(result, prepare);
        return Task.WhenAll(_reads);
    }

    // Reuse in-flight reads if a click beats the idle layout. Stop waiting as soon as
    // there is real content, leaving slots for slower groups in the configured order.
    internal async Task<Group?[]> FirstPageAsync(AppSearchResult result)
    {
        if (_result == null) Start(result, prepare: true);
        _reads = _reads.Select(ResolveAsync).ToArray();

        var groups = new Group?[providers.Length];
        var remaining = Enumerable.Range(0, providers.Length).ToList();
        var closed = Closed;
        while (remaining.Count > 0)
        {
            await Task.WhenAny(remaining.Select(i => _reads[i])).WaitAsync(closed);
            closed.ThrowIfCancellationRequested();
            foreach (var i in remaining.Where(i => _reads[i].IsCompleted).ToArray())
            {
                groups[i] = await _reads[i];
                remaining.Remove(i);
            }
            if (groups.Any(g => g != null)) break;
        }
        foreach (var i in remaining) groups[i] = new(providers[i], [], Pending: true);
        return groups;
    }

    // Only directory-dependent providers wait for a missing host path. A parked menu
    // can already navigate folders in the explicitly captured window.
    internal void Bind(AppSearchResult result, string? directory, Func<string?> readDirectory)
    {
        if (!string.IsNullOrEmpty(directory)) SetDirectory(result, directory);
        else _contextReady = CaptureAsync();

        async Task CaptureAsync()
        {
            try
            {
                var path = await Task.Run(readDirectory);
                if (!IsClosed && !string.IsNullOrEmpty(path)) SetDirectory(result, path);
            }
            catch (Exception ex)
            {
                Core.Logger.Log($"[QuickNavigation] Directory capture failed: {ex.Message}", Core.LogLevel.Debug);
            }
        }
    }

    private static void SetDirectory(AppSearchResult result, string directory)
    {
        result.ContextDirectory = result.FullPath = directory;
        result.Name = Path.GetFileName(directory);
    }

    internal Task<Group?> FinishGroupAsync(int index) => ResolveAsync(_reads[index]);

    private async Task<Group?> ResolveAsync(Task<Group?> read)
    {
        var group = await read.ConfigureAwait(false);
        if (group is not { Pending: true }) return group;
        await _contextReady.ConfigureAwait(false);
        return IsClosed ? null : await ReadRootAsync(group.Provider, _result!, prepare: false).ConfigureAwait(false);
    }

    private Task<Group?> ReadRootAsync(IQuickNavigationProvider provider, AppSearchResult result, bool prepare) =>
        Task.Run<Group?>(() =>
        {
            if (IsClosed) return null;
            // A context-only provider may still be finishing work from a closed menu.
            // Its lock must not hold up preparation of independent groups.
            if (prepare)
            {
                try { if (!provider.CanPrepareRoot) return new Group(provider, [], Pending: true); }
                catch (Exception) { return new Group(provider, [], Pending: true); }
            }
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var state = States.GetOrCreateValue(provider);
            lock (state)
            {
                if (IsClosed) return null;
                try
                {
                    if (state.Owner != null) Clear(provider, state);
                    state.Owner = this;
                    if (!PluginPerformanceMonitor.Measure(provider, () => provider.CanProvide(result)) || IsClosed)
                        return null;
                    var items = Read(provider, result, IntPtr.Zero);
                    return items.Count == 0 || IsClosed ? null : new Group(provider, items);
                }
                catch (Exception ex)
                {
                    Core.Logger.Log($"[QuickNavigation] {provider.GetType().Name} failed: {ex.Message}", Core.LogLevel.Warn);
                    return null;
                }
                finally { QuickNavigationTiming.Provider(provider.GetType().Name, started, prepare); }
            }
        });

    // Check again on the dispatcher: the root may already have reopened by the time a
    // worker's continuation runs. Never block the dispatcher on the provider lock.
    internal static bool IsCurrent(IQuickNavigationProvider provider, ISearchResult result) =>
        States.TryGetValue(provider, out var state) && state.Owner is { IsClosed: false } owner
        && ReferenceEquals(owner._result, result);

    // Called only by background submenu workers. A queued request must never look up
    // a recycled handle in another popup's session.
    internal static IReadOnlyList<DynamicMenuItem> LoadChildren(IQuickNavigationProvider provider,
        ISearchResult result, IntPtr handle)
    {
        var state = States.GetOrCreateValue(provider);
        lock (state)
            return IsCurrent(provider, result) ? Read(provider, result, handle) : [];
    }

    private static IReadOnlyList<DynamicMenuItem> Read(IQuickNavigationProvider provider,
        ISearchResult result, IntPtr handle) =>
        PluginPerformanceMonitor.Measure(provider, () => provider.GetMenuItems(result, handle)?.ToList() ?? []);

    internal Task CloseAsync()
    {
        if (IsClosed) return Task.CompletedTask;
        // An opened-folders lookup can hold the provider lock while waiting for IPC.
        // Release that wait before the next session queues behind it.
        _lifetime.Cancel();
        _lifetime.Dispose();
        if (_result == null) return Task.CompletedTask;
        return Task.WhenAll(providers.Select(provider => Task.Run(() =>
        {
            var state = States.GetOrCreateValue(provider);
            lock (state)
            {
                if (ReferenceEquals(state.Owner, this)) Clear(provider, state);
            }
        })));
    }

    private static void Clear(IQuickNavigationProvider provider, ProviderState state)
    {
        state.Owner = null;
        try { PluginPerformanceMonitor.Measure(provider, provider.ClearSession); }
        catch (Exception ex)
        {
            Core.Logger.Log($"[QuickNavigation] {provider.GetType().Name} cleanup failed: {ex.Message}", Core.LogLevel.Warn);
        }
    }
}
