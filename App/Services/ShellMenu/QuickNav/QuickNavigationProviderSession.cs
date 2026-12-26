using System.Runtime.CompilerServices;
using Lertaro.App.Services.Plugin;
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

    internal sealed record Group(IQuickNavigationProvider Provider, IReadOnlyList<DynamicMenuItem> Items);

    internal Task<Group?[]> LoadAsync(AppSearchResult result)
    {
        _result = result;
        return Task.WhenAll(providers.Select(provider => Task.Run(() =>
        {
            var state = States.GetOrCreateValue(provider);
            lock (state)
            {
                if (IsClosed) return null;
                if (state.Owner != null) Clear(provider, state);
                state.Owner = this;
                try
                {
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
            }
        })));
    }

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
