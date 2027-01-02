using System.Windows;
using Lertaro.PluginSdk.Abstractions;
using Lertaro.PluginSdk.Abstractions.Plugins;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;
using Lertaro.PluginSdk.Services;
using MenuItem = System.Windows.Controls.MenuItem;
using Separator = System.Windows.Controls.Separator;
using Application = System.Windows.Application;
using MouseButtonEventHandler = System.Windows.Input.MouseButtonEventHandler;

using Lertaro.App.Services.Plugin;
using Lertaro.App.Services.ShellMenu.QuickNav.RightClickActions;
using Lertaro.App.Converters;
namespace Lertaro.App.Services.ShellMenu.QuickNav;

// Builds QuickNavigationMenu items. The menu retains Show, FindVisualParent, and the construction entry
// points used by other callers.
internal static class QuickNavigationMenuContentExtensions
{
    // Match the separator in the action flyout across theme changes.
    internal static Separator CreateSeparator()
    {
        var separator = new Separator();
        separator.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "SeparatorBrush");
        return separator;
    }

    // One per IQuickNavigationProvider contributing root-level items, labeling which provider they came
    // from -- same non-interactive, always-shown-even-for-a-single-group convention the actions menu's
    // own section headers use (ActionMenuItemTemplate's SectionHeaderVisibility block), via a dedicated
    // style (QuickNavGroupHeaderStyle in Menu.xaml) since this popup's items are plain MenuItems, not
    // ActionMenuItemTemplate-driven rows.
    internal static MenuItem CreateGroupHeader(string groupName, Action? headerAction, string? headerActionTooltip, QuickNavigationSurface contextMenu) =>
        CreateHeaderMenuItem(groupName, headerAction, headerActionTooltip, contextMenu);

    // Shared by the root-level provider group header (Show()) and any DynamicMenuItem a provider marks
    // IsHeader (CreateMenuItem below), so a submenu category header looks and behaves identically to
    // the root one. Header set to a plain string with no action, or a Grid (label + button) once one
    // is wired -- QuickNavGroupHeaderStyle's TemplateBinding only works for the former, hence the two
    // separate styles in Menu.xaml.
    private static MenuItem CreateHeaderMenuItem(string text, Action? headerAction, string? headerActionTooltip, QuickNavigationSurface contextMenu)
    {
        if (headerAction == null)
        {
            return new MenuItem
            {
                Header = text,
                Style = (Style)Application.Current.FindResource("QuickNavGroupHeaderStyle")
            };
        }

        var grid = new System.Windows.Controls.Grid();
        grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });

        var textBlock = new System.Windows.Controls.TextBlock
        {
            Text = text,
            Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("AccentBlue"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        System.Windows.Controls.Grid.SetColumn(textBlock, 0);
        grid.Children.Add(textBlock);

        var button = new System.Windows.Controls.Button
        {
            Content = "\uE710", // Segoe MDL2 Assets "Add" glyph
            Style = (Style)Application.Current.FindResource("QuickNavHeaderActionButtonStyle"),
            ToolTip = headerActionTooltip
        };
        System.Windows.Controls.Grid.SetColumn(button, 1);
        // Close before opening a prompt so it cannot inherit the transient host.
        button.Click += (s, e) =>
        {
            e.Handled = true;
            contextMenu.IsOpen = false;
            Application.Current.Dispatcher.BeginInvoke(headerAction, System.Windows.Threading.DispatcherPriority.Background);
        };
        grid.Children.Add(button);

        return new MenuItem
        {
            Header = grid,
            Focusable = false,
            // A click anywhere on this row (not just the button) would otherwise close the whole menu
            // per WPF's default leaf-MenuItem behavior, even though nothing was actually invoked --
            // this keeps the row itself inert; the button's own handler above closes the menu on its
            // own terms once headerAction has actually been dispatched.
            StaysOpenOnClick = true,
            Style = (Style)Application.Current.FindResource("QuickNavGroupHeaderWithActionStyle")
        };
    }

    // Caps how wide a single cascading-menu row's own text is allowed to grow before it starts
    // scrolling instead -- without this, a long file/folder name (see GitHub issue #184: a level-3
    // Explorer folder with a long name) made the whole QuickNavigationSurface/Popup auto-size to fit it, dragging
    // every OTHER row's column out just as wide. Chosen to comfortably fit a typical folder name at this
    // menu's own FontSize (13, see Menu.xaml) without still feeling like a Listary-style cramped fixed
    // width -- not user-configurable, matching how every other row metric in this menu is a fixed value.
    private const double MaxItemTextWidth = 220;

    // ScrollViewer clips the TextBlock to MaxItemTextWidth without a visible scrollbar -- the same
    // container shape DataTemplates.xaml's own search-result rows already use for MarqueeBehavior, just
    // built in code here since this menu has no XAML template of its own. TextTrimming stays None: the
    // marquee is what reveals the rest of an overflowing name (on hover/keyboard-highlight), not an
    // ellipsis, which would defeat the point of scrolling to it at all.
    internal static System.Windows.Controls.ScrollViewer CreateItemHeader(string text)
    {
        var textBlock = new System.Windows.Controls.TextBlock
        {
            Text = text,
            TextTrimming = TextTrimming.None,
            VerticalAlignment = VerticalAlignment.Center
        };
        Helpers.Visuals.MarqueeBehavior.SetEnableMarquee(textBlock, true);

        var header = new System.Windows.Controls.ScrollViewer
        {
            HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Disabled,
            Focusable = false,
            MaxWidth = MaxItemTextWidth,
            Content = textBlock
        };
        ScrollViewerHelper.SetBubbleMouseWheel(header, true);
        return header;
    }

    internal static void SetItemHeader(MenuItem row, string text)
    {
        if (row.Header is System.Windows.Controls.TextBlock current)
        {
            current.Text = text;
            return;
        }
        if (row.Header is System.Windows.Controls.ScrollViewer { Content: System.Windows.Controls.TextBlock old }
            && old.Text == text) return;
        row.Header = new System.Windows.Controls.TextBlock
        {
            Text = text, MaxWidth = MaxItemTextWidth, VerticalAlignment = VerticalAlignment.Center
        };
    }

    // Recent folders often include the entire parent path. Only the highlighted row
    // can scroll, so defer its ScrollViewer and animation listeners until interaction.
    internal static void EnableMarqueeIfNeeded(MenuItem row)
    {
        if (row.Header is System.Windows.Controls.TextBlock title && title.ActualWidth >= MaxItemTextWidth - 1)
            row.Header = CreateItemHeader(title.Text);
    }

    internal static MenuItem CreateMenuItem(DynamicMenuItem item, ISearchResult result,
        IQuickNavigationProvider provider, QuickNavigationSurface contextMenu,
        bool enableRightClick = true, MenuItem? existing = null)
    {
        if (item.IsHeader) return CreateHeaderMenuItem(item.Text, item.OnExecute, null, contextMenu);

        var hasChildren = item.HasSubMenu && item.SubMenuHandle != IntPtr.Zero;
        var menuItem = existing?.DataContext is QuickNavigationRow prior && prior.HasChildren == hasChildren
            ? existing : new MenuItem();
        var row = menuItem.DataContext as QuickNavigationRow ?? new QuickNavigationRow(menuItem, contextMenu, hasChildren);
        menuItem.IsEnabled = menuItem.Focusable = !item.IsDisabled;

        var itemPath = hasChildren
            ? QuickNavigationPathResolver.TryResolveSubMenuPath(provider, item.SubMenuHandle)
            : QuickNavigationPathResolver.TryResolveCommandPath(provider, item.CommandId);
        if (hasChildren)
        {
            ((MenuItem)menuItem.Items[0]).Header = TranslationService.Get("QuickNav_Loading");
            row.LoadChildren = () => _ = QuickNavigationSubMenuLoader.EnsureLoadedAsync(menuItem, result, item, provider, contextMenu);
        }

        row.SetIcon(menuItem, item, itemPath);
        var canNavigate = IsPathAvailable(item, itemPath);

        void TriggerAction(bool newTab)
        {
            var trigger = contextMenu.Trigger;
            var tabAction = QuickNavigationNavigator.GetTabAction(trigger, item, itemPath, canNavigate, newTab);
            if (newTab && tabAction == null)
            {
                if (enableRightClick) PluginContextMenuHelper.Show(canNavigate, itemPath, item.HasSubMenu, menuItem, contextMenu);
                return;
            }

            // Pure navigation categories are marked non-actionable by their provider, while a real
            // directory with an available path remains actionable even at the root level. Both paths
            // still expand on hover/keyboard-focus/right-arrow; this gate only controls click/Enter.
            if (!item.IsActionable || (item.HasSubMenu && !canNavigate)) return;

            // Metadata is only a display hint. Validate the actual target and kind on execution.
            if (!CanExecutePath(item, itemPath)) return;

            contextMenu.IsOpen = false;
            Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (tabAction != null)
                    _ = Task.Run(tabAction);
                else if (item.HasSubMenu)
                {
                    if (canNavigate) QuickNavigationNavigator.NavigateOrOpen(itemPath!, isDir: true, trigger);
                }
                else
                {
                    // Plugin-owned action: call OnExecute directly if set.
                    if (item.OnExecute != null)
                        item.OnExecute();
                    else if (!string.IsNullOrEmpty(itemPath))
                        QuickNavigationNavigator.NavigateOrOpen(itemPath, isDir: false, trigger);
                    else
                        PluginPerformanceMonitor.Measure(provider, () => provider.ExecuteCommand(result, item.CommandId, IntPtr.Zero));
                }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        Action triggerAction = () => TriggerAction(newTab: false);
        AttachMiddleClick(menuItem, item, canNavigate, () =>
        {
            if (!CanExecutePath(item, itemPath)) return;
            // Windows Explorer keeps its existing QTTabBar middle-click route. Third-party adapters
            // such as Arke receive the explicit tab request here instead.
            var trigger = contextMenu.Trigger;
            var tabAction = trigger.TabAdapter != null
                ? QuickNavigationNavigator.GetTabAction(trigger, item, itemPath, canNavigate, newTab: true)
                : null;
            contextMenu.IsOpen = false;
            Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (tabAction != null)
                    _ = Task.Run(tabAction);
                else
                    FileExecutor.OpenFolderWithShell(itemPath!);
            }),
                System.Windows.Threading.DispatcherPriority.Background);
        });

        row.Execute = TriggerAction;
        row.KeyDown = e => QuickNavigationMenuKeyHandler.HandlePreviewKeyDown(e, menuItem, item,
            contextMenu, itemPath, canNavigate, enableRightClick, triggerAction);

        return menuItem;
    }

    internal static bool IsPathAvailable(DynamicMenuItem item, string? path, Func<string, bool>? check = null) =>
        !string.IsNullOrEmpty(path) && (item.IsPathAvailable ?? (check ?? (p => Helpers.FavoritePathResolver.IsPathAvailable(p)))(path));

    internal static bool CanExecutePath(DynamicMenuItem item, string? path) =>
        item.IsPathAvailable != true || (item.HasSubMenu
            ? PluginSdk.Helpers.PathAvailability.IsFolderAvailable(path)
            : Helpers.FavoritePathResolver.IsPathAvailable(path));

    internal static void AttachMiddleClick(MenuItem menuItem, DynamicMenuItem item, bool canNavigate, Action openFolder)
    {
        // Single-key shortcuts use exactly the middle-click route, including its eligibility gates.
        void OpenFolder()
        {
            if (menuItem.IsEnabled && !item.IsDisabled && item.IsActionable && item.HasSubMenu && canNavigate)
                openFolder();
        }
        if (!QuickNavigationMenuKeyHandler.AttachShortcut(menuItem, item, OpenFolder))
            SetItemHeader(menuItem, item.Text);
        if (menuItem.DataContext is QuickNavigationRow row) row.OpenFolder = OpenFolder;
        else AttachMiddleGesture(menuItem, OpenFolder);
    }

    internal static Action AttachMiddleGesture(MenuItem menuItem, Action openFolder)
    {
        var pressed = false;
        MouseButtonEventHandler handle = (s, e) =>
        {
            if (e.ChangedButton != System.Windows.Input.MouseButton.Middle ||
                QuickNavigationMenu.FindVisualParent<MenuItem>(e.OriginalSource as DependencyObject) != menuItem) return;

            if (e.RoutedEvent == UIElement.PreviewMouseDownEvent)
            {
                // The root menu handles a second press at its opening point before any row.
                pressed = !e.Handled && menuItem.IsEnabled;
                e.Handled = true;
                return;
            }

            // The global hook opens this menu on middle DOWN. Its trailing UP must not open a folder.
            var wasPressed = pressed;
            pressed = false;
            e.Handled = true;
            if (wasPressed) openFolder();
        };
        menuItem.AddHandler(UIElement.PreviewMouseDownEvent, handle, handledEventsToo: true);
        menuItem.AddHandler(UIElement.PreviewMouseUpEvent, handle, handledEventsToo: true);
        menuItem.MouseLeave += (s, e) => pressed = false;
        menuItem.Unloaded += (s, e) => pressed = false;
        return () => pressed = false;
    }
}
