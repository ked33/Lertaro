using System.IO;
using System.Windows;
using System.Windows.Input;
using Lertaro.PluginSdk.Abstractions;
using Lertaro.PluginSdk.Abstractions.Plugins;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;
using MenuItem = System.Windows.Controls.MenuItem;
using Separator = System.Windows.Controls.Separator;
using WindowInteropHelper = System.Windows.Interop.WindowInteropHelper;

using Lertaro.App.Services.Plugin;
using Lertaro.App.Services.ShellMenu.ActionFlyout;
using Lertaro.App.Views.QuickSearchWindow.Helpers;
using Lertaro.Core.Wire;
namespace Lertaro.App.Services.ShellMenu.QuickNav;

public static class QuickNavigationMenu
{
    public static bool IsShowingShellMenu { get; set; }

    private static QuickNavigationProviderSession? _session;
    private static QuickNavigationSurface? _activeContextMenu;
    private static QuickNavigationSurface? _spare;

    internal static bool IsActive => _activeContextMenu != null;

    private static void SetActiveMenu(QuickNavigationSurface? menu)
    {
        if (ReferenceEquals(_activeContextMenu, menu)) return;
        _activeContextMenu = menu;
        App.HookClient?.SendMessage(new IpcMessage { Id = IpcMessageId.SetQuickNavigationActive, BoolVal = IsActive });
    }

    internal static bool HasSession => _session != null;

    internal static QuickNavigationSurface TakeSurface()
    {
        var menu = _spare ?? CreateMenu();
        _spare = null;
        return menu;
    }

    internal static void RecycleParked(QuickNavigationSurface menu)
    {
        if (QuickNavigationRootMenu.TryReset(menu)) _spare = menu;
        else MenuHelperWindow.Discard(menu);
    }

    internal static bool ConsumeMiddleClick(int x, int y, bool insideApp, IntPtr foregroundAtPress)
    {
        var menu = _activeContextMenu;
        var helper = MenuHelperWindow.HandleIfCreated;
        var action = QuickNavMiddleClickActivation.Route(insideApp, menu?.IsOpen == true,
            foregroundAtPress, helper, menu?.Tag is System.Drawing.Point origin && origin.X == x && origin.Y == y);
        if (action == QuickNavMiddleClickActivation.ClickAction.Dismiss) menu!.IsOpen = false;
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

        _ = ShowCoreAsync(mouseX, mouseY, trigger, tracker.ActivePath, hoveredFolder, isCurrentTrigger, fromMiddleClick);
    }

    public static void ShowFromKeyboard()
    {
        var point = System.Windows.Forms.Cursor.Position;
        var tracker = InlineSearchManager.Instance.ExplorerTracker;
        if (!tracker.IsDesktop && (tracker.IsActiveWindowDialog || tracker.ActiveInlineAdapter?.IsFileExplorer == true))
        {
            Show(point.X, point.Y);
            return;
        }

        _ = ShowCoreAsync(point.X, point.Y, new QuickNavTriggerContext(IntPtr.Zero, IntPtr.Zero, null, IsDesktop: true),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }

    internal static void ShowArke(int x, int y, nint view, IQuickNavigationTabAdapter adapter, string? folder,
        Func<bool> isCurrent, QuickNavigationTiming? timing)
    {
        if (!isCurrent()) return;
        var trigger = new QuickNavTriggerContext(0, view, adapter, IsDesktop: false, TabAdapter: adapter);
        _ = ShowCoreAsync(x, y, trigger, folder, isCurrentTrigger: isCurrent, fromMiddleClick: true,
            confirmedArke: true, timing: timing);
    }

    private static async Task ShowCoreAsync(int mouseX, int mouseY, QuickNavTriggerContext trigger, string? contextDirectory,
        string? hoveredFolder = null, Func<bool>? isCurrentTrigger = null, bool fromMiddleClick = false,
        bool confirmedArke = false, QuickNavigationTiming? timing = null)
    {
        if (_activeContextMenu != null) _activeContextMenu.IsOpen = false;
        if (_session != null) _ = _session.CloseAsync();
        var providers = PluginManager.Instance.QuickNavigationProviders.ToArray();
        var prepared = confirmedArke ? QuickNavigationPreparation.Take(providers) : null;
        if (!confirmedArke) QuickNavigationPreparation.Discard();
        var session = prepared?.Session ?? new QuickNavigationProviderSession(providers);
        _session = session;
        var menu = prepared?.Menu;
        var cache = menu != null ? "layout" : prepared != null ? "data" : "cold";
        bool Current() => ReferenceEquals(_session, session);
        try
        {
            AppSearchResult result;
            if (confirmedArke)
            {
                result = prepared?.Result ?? session.CreateResult();
                session.Bind(result, contextDirectory, () => trigger.TabAdapter!.GetSearchScope(trigger.ActiveHwnd));
                timing?.Mark("snapshot");
                if (menu == null)
                {
                    var groups = await session.FirstPageAsync(result);
                    if (!Current() || isCurrentTrigger?.Invoke() == false) return;
                    timing?.Mark("data");
                    menu = TakeSurface();
                    QuickNavigationRootMenu.Populate(menu, result, trigger, groups, Current);
                }
                else menu.Trigger = trigger;
                timing?.Mark("bind");
            }
            else
            {
                // Keep context-specific providers and Explorer's pinned hover row together.
                var folder = await Task.Run(() => !string.IsNullOrEmpty(contextDirectory) && Directory.Exists(contextDirectory)
                    ? contextDirectory : null);
                if (!Current()) return;
                result = session.CreateResult(folder);
                result.ContextDirectory = contextDirectory ?? string.Empty;
                result.HoveredFolderPath = hoveredFolder;
                var groups = await session.LoadAsync(result);
                if (!Current() || isCurrentTrigger?.Invoke() == false) return;
                menu = TakeSurface();
                QuickNavigationRootMenu.Populate(menu, result, trigger, groups, Current);
            }

            // Validate the original host only before activating the helper. After activation
            // the helper owns the foreground and deferred rows use session identity alone.
            if (menu.Items.Count == 0 || !Current() || isCurrentTrigger?.Invoke() == false) return;
            if (fromMiddleClick) menu.Tag = new System.Drawing.Point(mouseX, mouseY);
            // Acquire can show the helper while the file manager still owns the keyboard.
            SetActiveMenu(menu);
            ShowMenu(menu, mouseX, mouseY, session, timing);
            if (confirmedArke && Current() && menu.IsOpen)
            {
                timing?.WatchFrame(menu, cache);
                QuickNavigationRootMenu.FinishPending(menu, result, session, Current);
            }
        }
        catch (OperationCanceledException) when (!Current()) { }
        catch (Exception ex)
        {
            Core.Logger.Log($"[QuickNavigation] Root menu failed: {ex.Message}", Core.LogLevel.Warn);
        }
        finally
        {
            if (Current() && _activeContextMenu?.IsOpen != true)
            {
                SetActiveMenu(null);
                _session = null;
                _ = session.CloseAsync();
                // A late host change can invalidate the trigger after rows were bound.
                if (menu != null) MenuHelperWindow.Discard(menu);
                QuickNavigationPreparation.Invalidate();
            }
        }
    }

    private static QuickNavigationSurface CreateMenu()
    {
        var menu = new QuickNavigationSurface();
        menu.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != System.Windows.Input.MouseButton.Middle || !menu.IsOpen
                || menu.Tag is not System.Drawing.Point origin || !ReferenceEquals(_activeContextMenu, menu)) return;
            // Near a screen edge the opening point may land on a real folder row.
            var point = menu.PointToScreen(e.GetPosition(menu));
            if (Math.Round(point.X) == origin.X && Math.Round(point.Y) == origin.Y) e.Handled = true;
        };
        menu.PreviewKeyDown += (_, e) =>
        {
            if (IsShowingShellMenu) return;
            QuickNavigationMenuKeyHandler.HandleShortcutKeyDown(menu, e);
            if (e.Key == Key.Escape) { menu.IsOpen = false; e.Handled = true; }
            else if (!e.Handled && menu.IsKeyboardFocused && e.Key is Key.Down or Key.Up)
                e.Handled = QuickNavigationMenuKeyHandler.BoundaryItem(menu, e.Key)?.Focus() == true;
        };
        return menu;
    }

    private static void ShowMenu(QuickNavigationSurface contextMenu, int mouseX, int mouseY,
        QuickNavigationProviderSession session, QuickNavigationTiming? timing)
    {
        var helperWin = MenuHelperWindow.Acquire(contextMenu, mouseX, mouseY, timing);
        var hook = App.HookClient;
        void Outside(int x, int y)
        {
            if (!Views.InlineSearchWindow.Helpers.InlineSearchWindowNativeMethods.IsPointInsideWindow(x, y))
                contextMenu.Dispatcher.BeginInvoke(() =>
                {
                    if (ReferenceEquals(_session, session)) contextMenu.IsOpen = false;
                });
        }

        void Closed(object? sender, RoutedEventArgs e)
        {
            contextMenu.Closed -= Closed;
            if (hook != null) hook.OnMouseClick -= Outside;
            if (!ReferenceEquals(_session, session)) return;
            SetActiveMenu(null);
            _session = null;
            _ = session.CloseAsync();
            // A pending right-click flyout still references its owner and selection.
            var keep = !IsShowingShellMenu && QuickNavigationRootMenu.TryReset(contextMenu);
            helperWin.Release(keep);
            if (keep) _spare = contextMenu;
            QuickNavigationPreparation.Invalidate();
            foreach (var provider in PluginManager.Instance.DynamicActionProviders)
                PluginPerformanceMonitor.Measure(provider, provider.ClearSession);
        }

        if (hook != null) hook.OnMouseClick += Outside;
        contextMenu.Closed += Closed;
        try
        {
            if (!helperWin.IsActive) helperWin.Activate();
            var hwnd = new WindowInteropHelper(helperWin).Handle;
            if (hwnd != IntPtr.Zero && QuickSearchWindowNative.GetForegroundWindow() != hwnd)
                QuickSearchWindowController.ForceForeground(hwnd, useAltTapBypass: false);
            contextMenu.IsOpen = true;
        }
        catch
        {
            if (contextMenu.IsOpen) contextMenu.IsOpen = false;
            else Closed(null, new RoutedEventArgs());
            throw;
        }
    }

    // Retains the menu-item construction entry points used by QuickNavigationSubMenuLoader.
    internal static Separator CreateSeparator()
    {
        var separator = QuickNavigationMenuContentExtensions.CreateSeparator();
        separator.Loaded += (_, _) => separator.Height = 1 / System.Windows.Media.VisualTreeHelper.GetDpi(separator).DpiScaleY;
        return separator;
    }

    internal static MenuItem CreateGroupHeader(string groupName, Action? headerAction, string? headerActionTooltip, QuickNavigationSurface contextMenu) =>
        QuickNavigationMenuContentExtensions.CreateGroupHeader(groupName, headerAction, headerActionTooltip, contextMenu);

    internal static MenuItem CreateMenuItem(DynamicMenuItem item, ISearchResult result, IQuickNavigationProvider provider, QuickNavigationSurface contextMenu) =>
        QuickNavigationMenuContentExtensions.CreateMenuItem(item, result, provider, contextMenu);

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
