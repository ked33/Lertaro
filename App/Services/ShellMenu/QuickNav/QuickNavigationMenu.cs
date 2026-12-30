using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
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

    // Build the parked menu without activating it or asking providers for data.
    internal static async void Prewarm()
    {
        if (_session != null || _spare != null) return;
        try
        {
            var menu = CreateMenu();
            var label = PluginSdk.Services.TranslationService.Get("QuickNav_Loading");
            // Prepare the typical first page in small idle batches. A real trigger
            // can take the partially populated menu between any two batches.
            var icon = Task.Run(() => ShellIcons.ShellIconHelper.GetIconForPath("dummy_folder", true));
            const int batchSize = 4;
            for (var batch = 0; batch < 6; batch++)
            {
                if (batch != 0)
                {
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    if (_spare != menu || _session != null || menu.Items.Count != batch * batchSize) break;
                }
                for (var i = 0; i < batchSize; i++)
                {
                    var row = new MenuItem { Icon = new System.Windows.Controls.Image() };
                    _ = new QuickNavigationRow(row, menu, hasChildren: true);
                    QuickNavigationMenuContentExtensions.SetItemHeader(row, label);
                    menu.Items.Add(row);
                }
                if (batch == 0)
                {
                    MenuHelperWindow.Prewarm(menu);
                    _spare = menu;
                }
            }
            await icon;
        }
        catch (Exception ex)
        {
            Core.Logger.Log($"[QuickNavigation] Prewarm failed: {ex.Message}", Core.LogLevel.Debug);
        }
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

    private static async Task ShowCoreAsync(int mouseX, int mouseY, QuickNavTriggerContext trigger, string? contextDirectory,
        string? hoveredFolder = null, Func<bool>? isCurrentTrigger = null, bool fromMiddleClick = false)
    {
        if (_activeContextMenu != null) _activeContextMenu.IsOpen = false;
        if (_session != null) _ = _session.CloseAsync();
        var session = new QuickNavigationProviderSession(PluginManager.Instance.QuickNavigationProviders.ToArray());
        _session = session;
        QuickNavigationSurface? menu = null;
        bool Current() => ReferenceEquals(_session, session);
        try
        {
            // Even Directory.Exists can wait on a disconnected network drive.
            var path = await Task.Run(() => !string.IsNullOrEmpty(contextDirectory) && Directory.Exists(contextDirectory)
                ? contextDirectory : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            if (!Current()) return;
            var closed = session.Closed;
            var result = new AppSearchResult
            {
                FullPath = path, Name = Path.GetFileName(path), IsDir = true, ContextDirectory = contextDirectory ?? string.Empty,
                HoveredFolderPath = hoveredFolder, OpenedFolderPathsLoader = () => CaptureOpenedFoldersAsync(closed)
            };
            var groups = await session.LoadAsync(result);
            if (!Current() || isCurrentTrigger?.Invoke() == false) return;
            menu = _spare ?? CreateMenu();
            _spare = null;
            QuickNavigationRootMenu.Populate(menu, result, trigger, groups, Current);

            // Validate the original host only before activating the helper. After activation
            // the helper owns the foreground and deferred rows use session identity alone.
            if (menu.Items.Count == 0 || !Current() || isCurrentTrigger?.Invoke() == false) return;
            if (fromMiddleClick) menu.Tag = new System.Drawing.Point(mouseX, mouseY);
            // Acquire can show the helper while the file manager still owns the keyboard.
            SetActiveMenu(menu);
            ShowMenu(menu, mouseX, mouseY, session);
        }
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
            }
        }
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

    private static void ShowMenu(QuickNavigationSurface contextMenu, int mouseX, int mouseY, QuickNavigationProviderSession session)
    {
        var helperWin = MenuHelperWindow.Acquire(contextMenu, mouseX, mouseY);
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

    internal static MenuItem CreateMenuItem(DynamicMenuItem item, ISearchResult result, IQuickNavigationProvider provider, QuickNavigationSurface contextMenu, QuickNavTriggerContext trigger, bool enableRightClick = true) =>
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
