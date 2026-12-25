using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using Lertaro.PluginSdk.Abstractions;
using Lertaro.PluginSdk.Abstractions.Plugins;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;
using MenuItem = System.Windows.Controls.MenuItem;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Separator = System.Windows.Controls.Separator;
using Application = System.Windows.Application;
using WindowInteropHelper = System.Windows.Interop.WindowInteropHelper;

using Lertaro.App.Services.Plugin;
using Lertaro.App.Services.ShellMenu.ActionFlyout;
using Lertaro.App.Views.QuickSearchWindow.Helpers;
using PointNative = Lertaro.App.Views.InlineSearchWindow.Helpers.InlineSearchWindowNativeMethods;
namespace Lertaro.App.Services.ShellMenu.QuickNav;

public static class QuickNavigationMenu
{
    public static bool IsShowingShellMenu { get; set; }

    // Bumped once per Show() call so a menu's own Closed handler can tell whether a NEWER Show() has
    // already started by the time it runs -- see that handler's own comment for the empty-submenu bug
    // this exists to fix.
    private static int _sessionGeneration;
    // The most recently opened popup. A new Show() takes ownership of the shared UI session, so it
    // closes any older popup first; otherwise two popups can remain open against one provider and
    // their asynchronous submenu loads can race each other.
    private static ContextMenu? _activeContextMenu;

    internal static bool ConsumeMiddleClick(int x, int y, bool insideApp, IntPtr foregroundAtPress)
    {
        var menu = _activeContextMenu;
        var helper = MenuHelperWindow.HandleIfCreated;
        bool onHelper = insideApp && helper != IntPtr.Zero && menu?.IsOpen == true
            && PointNative.WindowFromPoint(new() { x = x, y = y }) == helper;
        var action = QuickNavMiddleClickActivation.Route(insideApp && !onHelper, menu?.IsOpen == true,
            foregroundAtPress, helper, menu?.Tag is System.Drawing.Point origin && origin.X == x && origin.Y == y);
        if (action == QuickNavMiddleClickActivation.ClickAction.Dismiss)
        {
            menu!.IsOpen = false;
            // Closed may follow a popup animation. Give Explorer the next click immediately.
            if (ReferenceEquals(_activeContextMenu, menu) && menu.PlacementTarget is MenuHelperWindow anchor)
                MenuHelperWindow.Release(anchor);
        }
        return action != QuickNavMiddleClickActivation.ClickAction.Trigger;
    }

    public static void Show(int mouseX, int mouseY) => Show(mouseX, mouseY, null, null);

    internal static void Show(int mouseX, int mouseY, string? hoveredFolder, Func<bool>? isCurrentTrigger,
        bool fromMiddleClick = false, IQuickNavigationTabAdapter? tabAdapter = null)
    {
        if (isCurrentTrigger?.Invoke() == false) return;
        var tracker = InlineSearchManager.Instance.ExplorerTracker;

        // Captured now, before anything below (the helper window grabbing foreground, the popup sitting
        // open while the user browses it) has a chance to perturb ExplorerTracker's state -- see
        // QuickNavTriggerContext's own comment for why re-reading the tracker live at click time is not safe.
        var trigger = new QuickNavTriggerContext(
            DialogHwnd: tracker.IsExplorerOrDesktopActive && tracker.IsActiveWindowDialog ? tracker.ActiveHwnd : IntPtr.Zero,
            ActiveHwnd: tracker.ActiveHwnd,
            ActiveAdapter: tracker.ActiveInlineAdapter,
            IsDesktop: tracker.IsDesktop,
            TabAdapter: tabAdapter);

        var path = tracker.ActivePath;
        var contextDirectory = path;
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
            path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        ShowCore(mouseX, mouseY, trigger, path, contextDirectory, hoveredFolder, isCurrentTrigger, fromMiddleClick);
    }

    public static void ShowFromKeyboard()
    {
        var point = Cursor.Position;
        var tracker = InlineSearchManager.Instance.ExplorerTracker;
        if (!tracker.IsDesktop && (tracker.IsActiveWindowDialog || tracker.ActiveInlineAdapter?.IsFileExplorer == true))
        {
            Show(point.X, point.Y);
            return;
        }

        ShowCore(
            point.X,
            point.Y,
            new QuickNavTriggerContext(IntPtr.Zero, IntPtr.Zero, null, IsDesktop: true),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }

    private static void ShowCore(int mouseX, int mouseY, QuickNavTriggerContext trigger, string path, string? contextDirectory,
        string? hoveredFolder = null, Func<bool>? isCurrentTrigger = null, bool fromMiddleClick = false)
    {
        var generation = ++_sessionGeneration;
        var previous = _activeContextMenu;
        _activeContextMenu = null;
        if (previous != null && previous.IsOpen) previous.IsOpen = false;
        try
        {
            ShowMenu(mouseX, mouseY, generation, trigger, path, contextDirectory, hoveredFolder, isCurrentTrigger, fromMiddleClick);
        }
        finally
        {
            // The displaced popup's delayed Closed skips cleanup. If its replacement could
            // not open (empty providers or a stale trigger), hand the foreground back here.
            if (generation == _sessionGeneration && _activeContextMenu == null && previous?.PlacementTarget is MenuHelperWindow helper)
                MenuHelperWindow.Release(helper);
        }
    }

    private static async Task<IReadOnlyList<string>> CaptureOpenedFoldersAsync()
    {
        var hookClient = App.HookClient;
        if (hookClient?.IsConnected != true)
            return PluginSdk.Services.ExplorerPathService.GetOpenedFolderPaths();
        var completion = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<IReadOnlyList<string>> handler = _ => completion.TrySetResult(PluginSdk.Services.ExplorerPathService.GetOpenedFolderPaths());
        hookClient.OnOpenedFoldersCaptured += handler;
        try
        {
            hookClient.SendMessage(new Core.Wire.IpcMessage { Id = Core.Wire.IpcMessageId.RequestOpenedFolders });
            return await completion.Task.WaitAsync(TimeSpan.FromMilliseconds(2100)).ConfigureAwait(false);
        }
        catch (TimeoutException) { }
        finally { hookClient.OnOpenedFoldersCaptured -= handler; }
        return PluginSdk.Services.ExplorerPathService.GetOpenedFolderPaths();
    }

    private static void ShowMenu(int mouseX, int mouseY, int generation, QuickNavTriggerContext trigger, string path, string? contextDirectory,
        string? hoveredFolder, Func<bool>? isCurrentTrigger, bool fromMiddleClick)
    {
        if (generation != _sessionGeneration || isCurrentTrigger?.Invoke() == false) return;
        // Hover identity is already resolved; all directory contents load only on submenu expansion.
        var dummyResult = new AppSearchResult
        {
            FullPath = path, Name = Path.GetFileName(path), IsDir = true, ContextDirectory = contextDirectory ?? string.Empty,
            HoveredFolderPath = hoveredFolder, OpenedFolderPathsLoader = CaptureOpenedFoldersAsync
        };
        var contextMenu = new ContextMenu();
        if (fromMiddleClick)
        {
            contextMenu.Tag = new System.Drawing.Point(mouseX, mouseY);
            contextMenu.PreviewMouseDown += (_, e) =>
            {
                if (e.ChangedButton != System.Windows.Input.MouseButton.Middle || !contextMenu.IsOpen
                    || !ReferenceEquals(_activeContextMenu, contextMenu)) return;
                // Near a monitor edge WPF may place a real folder row under the opening point.
                // The hook owns dismissal; prevent the same press from arming the folder row.
                var point = contextMenu.PointToScreen(e.GetPosition(contextMenu));
                if (Math.Round(point.X) != mouseX || Math.Round(point.Y) != mouseY) return;
                e.Handled = true;
            };
        }
        contextMenu.PreviewKeyDown += (_, e) => QuickNavigationMenuKeyHandler.HandleShortcutKeyDown(contextMenu, e);
        contextMenu.PreviewKeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Escape) { contextMenu.IsOpen = false; e.Handled = true; } };

        // Do not ClearSession here: an older popup may still have a background submenu fetch in
        // flight. Provider handles are monotonically allocated and every live popup closes through the
        // generation-guarded Closed handler below, so sharing the map until then is safe; clearing it
        // here can corrupt the newer menu while that stale fetch is still allocating handles.
        foreach (var provider in PluginManager.Instance.QuickNavigationProviders)
        {
            if (!PluginPerformanceMonitor.Measure(provider, () => provider.CanProvide(dummyResult))) continue;
            var providerItems = PluginPerformanceMonitor.Measure(provider,
                () => provider.GetMenuItems(dummyResult, IntPtr.Zero)?.ToList() ?? new List<DynamicMenuItem>());
            if (providerItems.Count == 0) continue;

            if (provider.ShowGroupHeader)
            {
                var headerAction = provider.HeaderAction;
                contextMenu.Items.Add(CreateGroupHeader(
                    provider.GroupName,
                    headerAction != null ? () => headerAction(dummyResult) : null,
                    provider.HeaderActionTooltip,
                    contextMenu));
            }

            foreach (var item in providerItems)
            {
                if (item.IsSeparator) { contextMenu.Items.Add(CreateSeparator()); continue; }
                var row = item.LoadDeferredItem != null && string.IsNullOrEmpty(item.Text)
                    ? new MenuItem { Visibility = Visibility.Collapsed, IsEnabled = false, Focusable = false }
                    : CreateMenuItem(item, dummyResult, provider, contextMenu, trigger, enableRightClick: false);
                var separator = item.IsPinnedToTop ? CreateSeparator() : null;
                if (separator != null)
                {
                    contextMenu.Items.Insert(0, row);
                    contextMenu.Items.Insert(1, separator);
                }
                else contextMenu.Items.Add(row);
                if (item.LoadDeferredItem != null)
                    QuickNavigationDeferredItems.Attach(contextMenu, row, item,
                        resolved => CreateMenuItem(resolved, dummyResult, provider, contextMenu, trigger, enableRightClick: false),
                        () => generation == _sessionGeneration, separator);
            }
        }

        QuickNavigationDeferredItems.UpdateSeparators(contextMenu);
        if (contextMenu.Items.Count == 0) return;

        double dpiScaleX = 1.0, dpiScaleY = 1.0;
        var src = Application.Current.MainWindow != null ? PresentationSource.FromVisual(Application.Current.MainWindow) : null;
        if (src?.CompositionTarget != null)
        {
            dpiScaleX = src.CompositionTarget.TransformFromDevice.M11;
            dpiScaleY = src.CompositionTarget.TransformFromDevice.M22;
        }

        // Providers and the opened-folder snapshot can complete after Explorer navigated elsewhere.
        // Validate before the helper takes foreground itself; keyboard/menu summons have no mouse gate.
        if (generation != _sessionGeneration || isCurrentTrigger?.Invoke() == false) return;
        var helperWin = MenuHelperWindow.Acquire(mouseX, mouseY);
        helperWin.LostActivation = () => { if (!IsShowingShellMenu) contextMenu.IsOpen = false; };
        helperWin.Activate();

        var hwnd = new WindowInteropHelper(helperWin).Handle;
        // Show() normally activates this window. Avoid a second, asynchronous focus grab after
        // the popup has taken keyboard focus; keep the hook fallback only when activation failed.
        if (hwnd != IntPtr.Zero && QuickSearchWindowNative.GetForegroundWindow() != hwnd)
            QuickSearchWindowController.ForceForeground(hwnd, useAltTapBypass: false);

        contextMenu.PlacementTarget = helperWin;
        contextMenu.Placement = PlacementMode.AbsolutePoint;
        contextMenu.HorizontalOffset = mouseX * dpiScaleX;
        contextMenu.VerticalOffset = mouseY * dpiScaleY;

        Action<int, int> clickOutsideHandler = (x, y) =>
        {
            if (!Views.InlineSearchWindow.Helpers.InlineSearchWindowNativeMethods.IsPointInsideWindow(x, y))
                Application.Current.Dispatcher.BeginInvoke(() => contextMenu.IsOpen = false);
        };

        if (App.HookClient != null)
            App.HookClient.OnMouseClick += clickOutsideHandler;

        contextMenu.Closed += (s, e) =>
        {
            if (ReferenceEquals(_activeContextMenu, contextMenu))
                _activeContextMenu = null;

            if (App.HookClient != null)
                App.HookClient.OnMouseClick -= clickOutsideHandler;
            // Parked, not closed: the anchor is one window for the process (see MenuHelperWindow), and
            // parking it is only right when no newer Show() has taken it over since this menu did -- the
            // same guard the cleanup below needs, for the same reason.
            if (generation == _sessionGeneration)
                MenuHelperWindow.Release(helperWin);

            // Clear shared provider sessions only if no newer Show has started. A delayed Closed event
            // from an older menu must not delete the newer menu's handle-to-path mappings.
            //
            // Release menu-owned resources here. The shared icon cache is bounded and the idle
            // trimmer handles process-wide memory maintenance between interactions.
            if (generation == _sessionGeneration)
            {
                foreach (var provider in PluginManager.Instance.QuickNavigationProviders)
                    PluginPerformanceMonitor.Measure(provider, provider.ClearSession);
                foreach (var provider in PluginManager.Instance.DynamicActionProviders)
                    PluginPerformanceMonitor.Measure(provider, provider.ClearSession);
            }
        };

        contextMenu.Opened += (s, e) => contextMenu.Focus();
        _activeContextMenu = contextMenu;
        contextMenu.IsOpen = true;
    }

    // Retains the menu-item construction entry points used by QuickNavigationSubMenuLoader.
    internal static Separator CreateSeparator()
    {
        var separator = QuickNavigationMenuContentExtensions.CreateSeparator();
        separator.Loaded += (_, _) => separator.Height = 1 / System.Windows.Media.VisualTreeHelper.GetDpi(separator).DpiScaleY;
        return separator;
    }

    internal static MenuItem CreateGroupHeader(string groupName, Action? headerAction, string? headerActionTooltip, ContextMenu contextMenu) =>
        QuickNavigationMenuContentExtensions.CreateGroupHeader(groupName, headerAction, headerActionTooltip, contextMenu);

    internal static MenuItem CreateMenuItem(DynamicMenuItem item, ISearchResult result, IQuickNavigationProvider provider, ContextMenu contextMenu, QuickNavTriggerContext trigger, bool enableRightClick = true) =>
        QuickNavigationMenuContentExtensions.CreateMenuItem(item, result, provider, contextMenu, trigger, enableRightClick);

    public static T? FindVisualParent<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child != null)
        {
            if (child is T p) return p;
            child = child is FrameworkContentElement fce ? fce.Parent : System.Windows.Media.VisualTreeHelper.GetParent(child);
        }
        return null;
    }

}
