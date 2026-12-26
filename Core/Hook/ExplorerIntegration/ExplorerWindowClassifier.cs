using System.Text;
using Lertaro.PluginSdk.Registries;

using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;
using Lertaro.Core.Hook.InlineSearch;
namespace Lertaro.Core.Hook;

/// <summary>
/// Handles window classification and path tracking for ExplorerTracker,
/// delegating path collection to registered IActivePathCollector plugins.
/// </summary>
internal sealed class ExplorerWindowClassifier
{
    private readonly ExplorerTracker _tracker;
    private readonly FileDialogNavigationTracker _dialogTracker;

    private long _generation;
    internal const int DefaultPluginTimeoutMs = 2000;

    public ExplorerWindowClassifier(ExplorerTracker tracker, FileDialogNavigationTracker dialogTracker)
    {
        _tracker = tracker;
        _dialogTracker = dialogTracker;
    }

    internal void Invalidate() => Interlocked.Increment(ref _generation);

    // Probe without holding StateLock. A newer foreground, including A -> B -> A, invalidates a
    // slow answer. Only the short commit is serialized with Quick Switch and the IPC mirror.
    public bool CheckActiveWindow(IntPtr hwnd, int lockWaitMs = Timeout.Infinite, int pluginTimeoutMs = DefaultPluginTimeoutMs)
    {
        if (hwnd == IntPtr.Zero || ExplorerFocusChangeFilter.IsIgnored(_tracker, hwnd)) return false;
        var generation = Interlocked.Increment(ref _generation);
        var pid = _tracker.WindowProcessId(hwnd);
        var budget = TimeSpan.FromMilliseconds(pluginTimeoutMs);
        bool Current() => generation == Volatile.Read(ref _generation) && pid != 0
            && _tracker.WindowProcessId(hwnd) == pid && ExplorerNativeHooks.GetForegroundWindow() == hwnd;

        try
        {
            var dialog = FindMatchingDialogWindow(hwnd, pluginTimeoutMs, out var adapter);
            if (!Current()) return false;
            var root = dialog != IntPtr.Zero ? dialog : ExplorerNativeHooks.GetAncestor(hwnd, ExplorerNativeHooks.GA_ROOTOWNER);
            if (root == IntPtr.Zero) root = hwnd;
            var desktop = ExplorerNativeHooks.IsDesktopWindow(root, out var cls);
            var process = _tracker.GetProcessName(root);
            var rootPid = _tracker.WindowProcessId(root);
            var title = new StringBuilder(256);
            ExplorerNativeHooks.GetWindowText(root, title, title.Capacity);
            string? path = null, providerScope = null;
            IInlineSearchAdapter? inline = null;
            IActivePathCollector? collector = null;
            var timedOut = false;

            if (adapter != null)
            {
                (IInlineSearchAdapter Adapter, IntPtr Hwnd)? remembered;
                lock (_tracker.StateLock)
                {
                    remembered = root != _tracker.LastActiveHwnd && !_tracker.IsActiveWindowExplorer
                        ? _tracker.LastPathProvider : null;
                }
                if (remembered is { } provider && ExplorerNativeHooks.IsWindow(provider.Hwnd))
                    providerScope = ExplorerStaInvoker.RunOnStaWithTimeout(
                        () => provider.Adapter.GetSearchScope(provider.Hwnd), null, budget);
                path = ExplorerStaInvoker.RunOnStaWithTimeout(() => adapter.GetCurrentPath(root), null, budget);
            }
            else
            {
                if (root != hwnd)
                    adapter = ExplorerStaInvoker.RunOnStaWithTimeout(
                        () => FileDialogAdapterRegistry.GetMatchingAdapter(root, cls, process), null, budget);
                if (adapter == null)
                {
                    inline = ExplorerStaInvoker.RunOnStaWithTimeout(
                        () => InlineSearchAdapterRegistry.GetMatchingAdapter(root, cls, process), null, budget);
                    collector = ExplorerStaInvoker.RunOnStaWithTimeout(() => ActivePathCollectorRegistry.GetCollectors()
                        .FirstOrDefault(c => c.CanHandle(root, cls, process)), null, budget);
                    if (collector != null && Current())
                    {
                        // Record the identity even when the first read has no path yet.
                        if (!desktop && root == hwnd) _dialogTracker.SetSource(root);
                        path = ExplorerStaInvoker.RunOnStaWithTimeout(
                            () => ReadCollector(collector, root, cls, process), null, budget, out timedOut);
                    }
                }
            }

            if (!Monitor.TryEnter(_tracker.StateLock, lockWaitMs)) return false;
            try
            {
                if (!Current() || rootPid == 0 || _tracker.WindowProcessId(root) != rootPid) return false;
                if (adapter == null && collector == null && inline == null)
                {
                    if (!_tracker.IsActiveWindowDialog ||
                        (!ExplorerWindowRelationshipHelper.IsDescendantOrOwned(_tracker.ActiveHwnd, hwnd) && !IsImeWindow(hwnd)))
                        _tracker.Deactivate();
                    return false;
                }

                if (adapter != null && _tracker.IsActiveWindowExplorer && !_tracker.IsDesktop)
                    _tracker.RememberPathProvider(_tracker.ActiveInlineAdapter, _tracker.ActiveHwnd);
                _tracker.IsDesktop = desktop;
                _tracker.IsExplorerOrDesktopActive = adapter != null || collector != null;
                _tracker.ApplyWindow(root, new(process, adapter, inline));
                if (adapter == null) _tracker.LastActiveExplorerClassName = cls;
                if (_tracker.LastActiveHwnd != root)
                {
                    _tracker.LastActiveHwnd = root;
                    _tracker.RaiseExplorerActivated(root, title.ToString(), cls, desktop);
                }

                if (adapter != null)
                {
                    _dialogTracker.HandleDialogSeen(root);
                    if (!string.IsNullOrEmpty(path)) _tracker.LastPath = path;
                    _tracker.RaisePathProviderScope(providerScope);
                    _tracker.RaisePathCaptured(_tracker.LastPath ?? string.Empty, false, true);
                }
                else
                {
                    if (!desktop)
                    {
                        _tracker.RememberPathProvider(inline, root, path);
                        if (!timedOut) _dialogTracker.SetLastActiveExplorerPath(path);
                    }
                    if (collector != null && !timedOut && (path ?? string.Empty) != _tracker.LastPath)
                        _tracker.UpdatePath(path ?? string.Empty, desktop);
                }
                return !string.IsNullOrEmpty(path);
            }
            finally { Monitor.Exit(_tracker.StateLock); }
        }
        catch (Exception ex)
        {
            _tracker.RaiseError(ex.Message);
            return false;
        }
    }

    private static string? ReadCollector(IActivePathCollector collector, IntPtr root, string className, string process)
    {
        var info = new KeyboardNativeMethods.GUITHREADINFO();
        info.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(info);
        var thread = KeyboardNativeMethods.GetWindowThreadProcessId(root, out _);
        var focused = KeyboardNativeMethods.GetGUIThreadInfo(thread, ref info) && info.hwndFocus != IntPtr.Zero
            ? info.hwndFocus : root;
        var name = new StringBuilder(256);
        KeyboardNativeMethods.GetClassName(focused, name, name.Capacity);
        return collector.TryGetPath(focused, name.ToString(), root, className, process);
    }

    private IntPtr FindMatchingDialogWindow(IntPtr hwnd, int pluginTimeoutMs, out IFileDialogAdapter? adapter)
    {
        var current = hwnd;
        while (current != IntPtr.Zero)
        {
            var sbClass = new StringBuilder(256);
            ExplorerNativeHooks.GetClassName(current, sbClass, sbClass.Capacity);
            var className = sbClass.ToString();

            ExplorerNativeHooks.GetWindowThreadProcessId(current, out var pid);
            var processName = ProcessNameResolver.GetNameWithoutExtension(pid);

            // Bounded, like every other plugin read here -- see ExplorerStaInvoker's own summary, which says
            // exactly that. An adapter's CanHandle is a cross-process read for the dialogs whose widgets carry
            // no window handles (WPS goes through UI Automation) and for the ones that walk child windows, and
            // the target's thread is busiest precisely in the moment this is asked of it: the instant a dialog
            // takes the foreground. Asked directly, it parks the WinEvent tracker thread for as long as the
            // other process likes -- which is not "this one window is misclassified" but "nothing in the
            // session is tracked any more", and the log shows it as total silence rather than as a wrong answer.
            var matched = ExplorerStaInvoker.RunOnStaWithTimeout(
                () => FileDialogAdapterRegistry.GetMatchingAdapter(current, className, processName),
                (IFileDialogAdapter?)null,
                TimeSpan.FromMilliseconds(pluginTimeoutMs));
            if (matched != null)
            {
                adapter = matched;
                return current;
            }

            current = ExplorerNativeHooks.GetParent(current);
        }

        adapter = null;
        return IntPtr.Zero;
    }

    private bool IsImeWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var sbClass = new StringBuilder(256);
        ExplorerNativeHooks.GetClassName(hwnd, sbClass, sbClass.Capacity);
        var fgClass = sbClass.ToString();
        return fgClass.Contains("IME", StringComparison.OrdinalIgnoreCase) || fgClass.Contains("Candidate", StringComparison.OrdinalIgnoreCase) || fgClass.Contains("InputTip", StringComparison.OrdinalIgnoreCase) || fgClass.Contains("InputSwitch", StringComparison.OrdinalIgnoreCase);
    }
}
