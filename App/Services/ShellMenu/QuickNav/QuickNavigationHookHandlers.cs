using System.Windows.Threading;
using Lertaro.App.Helpers.App;
using Lertaro.App.Views.InlineSearchWindow.Helpers;
using Lertaro.Core;
using Lertaro.Core.Hook;
using Lertaro.Core.Hook.Ipc;
using Lertaro.Core.Wire;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;

namespace Lertaro.App.Services.ShellMenu.QuickNav;

// A consumed Arke press already passed the hook's point test. Other hosts still
// use ShellThread for eligibility before returning to the WPF dispatcher.
internal static class QuickNavigationHookHandlers
{
    private static int _triggerGeneration;

    public static void AttachTo(HookIpcClient hookClient, Dispatcher dispatcher)
    {
        hookClient.OnMouseDoubleClick += (x, y, view) => HandleDoubleClick(dispatcher, x, y, view);
        hookClient.OnMouseMiddleClick += (x, y, foreground, info) => HandleMiddleClick(dispatcher, x, y, foreground, info);
    }

    private static void HandleDoubleClick(Dispatcher dispatcher, int x, int y, IntPtr view)
    {
        if (view == IntPtr.Zero || !UserSettings.Load().Hotkeys.QuickNavTriggerOnDoubleClick) return;
        var generation = Interlocked.Increment(ref _triggerGeneration);
        if (!InlineSearchWindowNativeMethods.IsPointInsideWindow(x, y))
            QueueTrigger(dispatcher, x, y, MouseTriggerType.DoubleClick, generation, view);
    }

    private static void HandleMiddleClick(Dispatcher dispatcher, int x, int y, IntPtr foregroundAtPress, MiddleClickInfo info)
    {
        var generation = Interlocked.Increment(ref _triggerGeneration);
        var timing = QuickNavigationTiming.Start(info);
        var insideApp = InlineSearchWindowNativeMethods.IsPointInsideWindow(x, y);
        var view = InlineSearchWindowNativeMethods.WindowFromPoint(new() { x = x, y = y });
        _ = dispatcher.BeginInvoke(() =>
        {
            timing?.Mark("dispatch");
            if (QuickNavigationMenu.ConsumeMiddleClick(x, y, insideApp, foregroundAtPress)) return;
            if (generation != Volatile.Read(ref _triggerGeneration)) return;
            var settings = UserSettings.Load();
            if (!settings.Hotkeys.QuickNavTriggerOnMiddleClick) return;
            if (info.ArkeWindow != 0)
            {
                _ = ShowConfirmedArkeAsync(x, y, view, foregroundAtPress, generation, info, timing);
                return;
            }
            // A timed-out or rejected Arke press already went to the host. Only a legacy
            // hook needs the old point check. Menu dismissal above applies to both.
            if (info.Started != 0 && AppNativeHelper.GetClassNameOfWindow(view).Equals("ArkeWindow", StringComparison.OrdinalIgnoreCase))
                return;
            QueueTrigger(dispatcher, x, y, MouseTriggerType.MiddleClick, generation, view, foregroundAtPress,
                settings.ShowHoveredFolderInQuickNav);
        });
    }

    private static async Task ShowConfirmedArkeAsync(int x, int y, nint view, nint foregroundAtPress,
        int generation, MiddleClickInfo info, QuickNavigationTiming? timing)
    {
        try
        {
            var tracker = InlineSearchManager.Instance.ExplorerTracker;
            bool SamePress()
            {
                if (generation != Volatile.Read(ref _triggerGeneration)
                    || view != InlineSearchWindowNativeMethods.WindowFromPoint(new() { x = x, y = y })) return false;
                ExplorerNativeHooks.GetWindowThreadProcessId(view, out var pid);
                return QuickNavigationTriggerGate.MatchesConfirmedHit(info, view, pid);
            }

            if (!SamePress()) return;
            var click = new QuickNavMiddleClickActivation.ClickTarget(view,
                ProcessNameResolver.GetNameWithoutExtension(info.ArkeProcess), AppNativeHelper.GetClassNameOfWindow(view));
            if (!click.IsArke || QuickNavigationTriggerGate.FindFileManagerAdapter(
                    PluginSdk.Registries.InlineSearchAdapterRegistry.GetAdapters(), view, click.ClassName, click.ProcessName)
                is not IQuickNavigationTabAdapter { QuickNavigationEnabled: true } adapter) return;

            var foreground = ExplorerNativeHooks.GetForegroundWindow();
            if (foreground != view)
            {
                if (!SamePress() || !QuickNavMiddleClickActivation.ShouldActivate(click, click.ClassName, true,
                        foregroundAtPress, foreground) || !ExplorerNativeHooks.SetForegroundWindow(view)) return;
                // Cross-thread activation can complete after SetForegroundWindow returns.
                // Wait only for the HWND, never for a directory or an unrelated foreground.
                var deadline = Environment.TickCount64 + QuickNavMiddleClickActivation.WaitMs;
                while ((foreground = ExplorerNativeHooks.GetForegroundWindow()) != view)
                {
                    if ((foreground != 0 && foreground != foregroundAtPress)
                        || !SamePress() || Environment.TickCount64 >= deadline) return;
                    await Task.Delay(QuickNavMiddleClickActivation.PollMs);
                }
                timing?.Mark("activate");
            }

            // Activation and path updates are separate IPC messages. Identical folders may
            // produce no second path event at all. Never borrow another window's directory.
            var folder = view == foregroundAtPress && tracker.ActiveHwnd == view ? tracker.ActivePath : null;
            bool Current() => SamePress() && ExplorerNativeHooks.GetForegroundWindow() == view
                && (tracker.ActiveHwnd != view || !tracker.IsActiveWindowDialog)
                && (string.IsNullOrEmpty(folder) || IsSameContext(view, folder, tracker.ActiveHwnd, tracker.ActivePath));

            timing?.Mark("host");
            QuickNavigationMenu.ShowArke(x, y, view, adapter, folder, Current, timing);
        }
        catch (Exception ex)
        {
            Logger.Log($"[QuickNavigation] Arke activation failed: {ex.Message}", LogLevel.Warn);
        }
    }

    private static void QueueTrigger(Dispatcher dispatcher, int x, int y, MouseTriggerType triggerType, int generation,
        IntPtr view = default, IntPtr foregroundAtPress = default, bool showHoveredFolder = false)
    {
        var before = ReadHost();
        ShellThread.Run("QuickNavigationGate", () =>
        {
            if (generation != Volatile.Read(ref _triggerGeneration)) return;
            var fromMiddleClick = triggerType == MouseTriggerType.MiddleClick;
            var resolved = fromMiddleClick ? ResolveMiddleClickHost(before, x, y, view, foregroundAtPress, generation) : before;
            if (resolved is not { } host) return;
            var tracker = InlineSearchManager.Instance.ExplorerTracker;
            bool IsCurrent()
            {
                if (generation != Volatile.Read(ref _triggerGeneration)
                    || !IsSameContext(host.Hwnd, host.Path, tracker.ActiveHwnd, tracker.ActivePath)) return false;
                if (view != IntPtr.Zero && view != InlineSearchWindowNativeMethods.WindowFromPoint(new() { x = x, y = y })) return false;
                var foreground = InlineSearchWindowNativeMethods.GetForegroundWindow();
                return foreground == host.Hwnd || host.IsDesktop && ExplorerNativeHooks.IsDesktopWindow(foreground, out _);
            }

            if (!IsCurrent()) return;
            if (!QuickNavigationTriggerGate.CanShow(host.Hwnd, host.Process, host.ClassName, host.IsDesktop, x, y, triggerType, out var tabAdapter)
                && !(triggerType == MouseTriggerType.MiddleClick && FileDialogQuickNavGate.CanShow(host.Hwnd, host.Process, host.ClassName, x, y))) return;

            var capture = QuickNavigationTriggerGate.ShouldCaptureHoveredFolder(
                showHoveredFolder, triggerType, host.IsDesktop, host.Process)
                ? ExplorerHoveredFolder.CaptureAsync(host.Hwnd, x, y) : null;
            _ = ShowAfterHoverCaptureAsync(dispatcher, x, y, IsCurrent, capture, fromMiddleClick, tabAdapter);
        });
    }

    internal static bool IsSameContext(IntPtr expectedHwnd, string? expectedPath, IntPtr actualHwnd, string? actualPath)
        => expectedHwnd != IntPtr.Zero && expectedHwnd == actualHwnd
            && string.Equals(expectedPath, actualPath, StringComparison.OrdinalIgnoreCase);

    private static async Task ShowAfterHoverCaptureAsync(Dispatcher dispatcher, int x, int y, Func<bool> isCurrent,
        Task<string?>? capture, bool fromMiddleClick, IQuickNavigationTabAdapter? tabAdapter)
    {
        string? hoveredFolder = null;
        try
        {
            // Finish the bounded hit-test before constructing the root menu: no late insertion or
            // shifted rows under the pointer. Directory contents still load only on submenu expansion.
            if (capture != null) hoveredFolder = await capture.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Log($"[QuickNavigation] Hover capture failed: {ex.Message}", LogLevel.Debug);
        }
        _ = dispatcher.BeginInvoke(() => QuickNavigationMenu.Show(x, y, hoveredFolder, isCurrent, fromMiddleClick, tabAdapter));
    }

    private static QuickNavMiddleClickActivation.Host? ResolveMiddleClickHost(QuickNavMiddleClickActivation.Host before,
        int x, int y, IntPtr view, IntPtr foregroundAtPress, int generation)
    {
        var under = InlineSearchWindowNativeMethods.WindowFromPoint(new InlineSearchWindowNativeMethods.POINT { x = x, y = y });
        if (view == IntPtr.Zero || under != view) return null;
        // Keep an owned dialog separate from its Explorer owner.
        var root = under == IntPtr.Zero ? IntPtr.Zero : ExplorerNativeHooks.GetAncestor(under, 2 /* GA_ROOT */);
        if (root == IntPtr.Zero) root = under;
        var click = new QuickNavMiddleClickActivation.ClickTarget(
            root,
            AppNativeHelper.GetProcessNameOfWindow(root),
            AppNativeHelper.GetClassNameOfWindow(under));
        if (click.IsArke)
        {
            // The hook consumes the press that would normally activate an inactive Arke window.
            // Its sidebar and tabs share the same HWND, so verify the point before taking focus.
            if (root == before.Hwnd && root == foregroundAtPress) return before;
            if (!QuickNavigationTriggerGate.CanShow(root, click.ProcessName, click.ClassName, false,
                x, y, MouseTriggerType.MiddleClick, out _)) return null;
        }
        // The hook grants foreground permission for this gesture. Do not steal focus if another
        // window became active while the click was queued; a zero foreground is a shell transition.
        if (QuickNavMiddleClickActivation.ShouldWait(click)
            && generation == Volatile.Read(ref _triggerGeneration)
            && QuickNavMiddleClickActivation.ShouldActivate(click, AppNativeHelper.GetClassNameOfWindow(root),
                click.IsArke || Core.Hook.InlineSearch.ExplorerBackgroundHitTest.IsFolderView(under), foregroundAtPress,
                ExplorerNativeHooks.GetForegroundWindow())
            && !ExplorerNativeHooks.SetForegroundWindow(root))
            Logger.Log("[QuickNavigation] The clicked file manager could not be activated.", LogLevel.Debug);
        return QuickNavMiddleClickActivation.Resolve(before, click, ReadHost, Thread.Sleep);
    }

    private static QuickNavMiddleClickActivation.Host ReadHost()
    {
        var tracker = InlineSearchManager.Instance.ExplorerTracker;
        var hwnd = tracker.ActiveHwnd;
        return new QuickNavMiddleClickActivation.Host(
            hwnd,
            AppNativeHelper.GetProcessNameOfWindow(hwnd),
            AppNativeHelper.GetClassNameOfWindow(hwnd),
            tracker.IsDesktop,
            tracker.ActivePath);
    }
}
