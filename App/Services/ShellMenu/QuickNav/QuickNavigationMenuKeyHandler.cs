using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Lertaro.PluginSdk.Abstractions;
using Lertaro.PluginSdk.Abstractions.Plugins;
using MenuItem = System.Windows.Controls.MenuItem;
using Application = System.Windows.Application;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

using Lertaro.App.Services.ShellMenu.QuickNav.RightClickActions;
namespace Lertaro.App.Services.ShellMenu.QuickNav;

// Handles quick-navigation item keys using the path and navigation state captured by CreateMenuItem.
internal static class QuickNavigationMenuKeyHandler
{
    // Keep execution on the menu item itself: its lifetime already follows the popup, and Tag is
    // reserved for the asynchronous submenu loader. No global hotkey or process-wide item registry.
    private static readonly DependencyProperty ShortcutActionProperty = DependencyProperty.RegisterAttached(
        "ShortcutAction", typeof(Action), typeof(QuickNavigationMenuKeyHandler));

    internal static bool AttachShortcut(MenuItem menuItem, DynamicMenuItem item, Action triggerAction)
    {
        var key = item.ShortcutHint?.ToUpperInvariant() ?? "";
        if (!item.IsActionable || item.IsHeader || item.IsSeparator || key.Length != 1 || key[0] is < 'A' or > 'Z') return false;

        QuickNavigationMenuContentExtensions.SetItemHeader(menuItem, $"{item.Text} ({key})");
        AutomationProperties.SetAcceleratorKey(menuItem, key);
        menuItem.SetValue(ShortcutActionProperty, triggerAction);
        return true;
    }

    internal static void ClearShortcut(MenuItem row)
    {
        if (row.GetValue(ShortcutActionProperty) == null) return;
        row.ClearValue(ShortcutActionProperty);
        row.ClearValue(AutomationProperties.AcceleratorKeyProperty);
    }

    internal static void HandleShortcutKeyDown(QuickNavigationSurface contextMenu, KeyEventArgs e)
    {
        if (e.Handled || !contextMenu.IsOpen || QuickNavigationMenu.IsShowingShellMenu) return;
        var scope = FindShortcutScope(contextMenu, Keyboard.FocusedElement);
        if (scope != null && TryInvokeShortcut(scope, Helpers.WpfUiHelper.GetActualKey(e), Keyboard.Modifiers, e.IsRepeat))
            e.Handled = true;
    }

    internal static MenuItem? BoundaryItem(ItemsControl menu, Key key)
    {
        var rows = menu.Items.OfType<MenuItem>().Where(row =>
            row.IsEnabled && row.Focusable && row.Visibility == Visibility.Visible);
        return key == Key.Up ? rows.LastOrDefault() : rows.FirstOrDefault();
    }

    internal static ItemsControl? FindShortcutScope(ItemsControl contextMenu, IInputElement? focused)
    {
        if (ReferenceEquals(focused, contextMenu)) return contextMenu;
        // A textbox, another popup, or a header button must never donate its typing to navigation.
        if (focused is not MenuItem menuItem) return null;
        var scope = ItemsControl.ItemsControlFromItemContainer(menuItem);
        var owner = scope;
        while (owner is MenuItem parent && parent.IsSubmenuOpen)
            owner = ItemsControl.ItemsControlFromItemContainer(parent);
        return ReferenceEquals(owner, contextMenu) ? scope : null;
    }

    internal static bool TryInvokeShortcut(ItemsControl scope, Key key, ModifierKeys modifiers, bool isRepeat)
    {
        // Physical entries have no letter shortcuts. Skip the entire snapshot.
        if (scope is FolderMenuItem || modifiers != ModifierKeys.None || key < Key.A || key > Key.Z) return false;
        var letter = ((char)('A' + (int)key - (int)Key.A)).ToString();
        MenuItem? match = null;
        foreach (var candidate in scope.Items.OfType<MenuItem>())
        {
            if (candidate.Visibility != Visibility.Visible || AutomationProperties.GetAcceleratorKey(candidate) != letter
                || candidate.GetValue(ShortcutActionProperty) is not Action) continue;
            // Include disabled entries in conflict detection: a drive disconnecting must not silently
            // redirect an ambiguous shortcut to another folder. Mouse activation remains available.
            if (match != null) return true;
            match = candidate;
        }
        if (match == null) return false;
        if (!isRepeat && match.IsEnabled && match.Focusable)
            ((Action)match.GetValue(ShortcutActionProperty))();
        return true;
    }

    public static void HandlePreviewKeyDown(
        KeyEventArgs e,
        MenuItem menuItem,
        DynamicMenuItem item,
        QuickNavigationSurface contextMenu,
        string? itemPath,
        bool canNavigate,
        bool enableRightClick,
        Action triggerAction)
    {
        // Submenu Popups can originate the routed event too; Handled prevents a second invocation
        // if the root QuickNavigationSurface already processed it.
        HandleShortcutKeyDown(contextMenu, e);
        if (e.Handled) return;

        // Action hotkeys (Ctrl+C, Ctrl+Enter, ...) fire directly on the highlighted item without
        // opening its action menu — like the full window's result list. Gated to real file/folder
        // items (same places the action menu is allowed), so nav categories don't respond.
        if (menuItem.IsFocused && enableRightClick && item.IsActionable && canNavigate && !string.IsNullOrEmpty(itemPath)
            && System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None)
        {
            var hotkeySelection = new[]
            {
                new AppSearchResult
                {
                    FullPath = itemPath!,
                    Name = Path.GetFileName(itemPath),
                    IsDir = item.HasSubMenu || Directory.Exists(itemPath),
                    ContextDirectory = Directory.Exists(itemPath) ? itemPath! : (Path.GetDirectoryName(itemPath) ?? string.Empty)
                }
            };
            var shim = new QuickNavShimView(() => contextMenu.IsOpen = false);
            if (Helpers.HotkeyActionTrigger.TryExecute(e, hotkeySelection, shim, SearchWindowType.Main, hideOnRun: true))
            {
                e.Handled = true;
                return;
            }
        }

        if ((e.Key == System.Windows.Input.Key.Enter || e.Key == System.Windows.Input.Key.Return) && menuItem.IsFocused)
        {
            e.Handled = true;
            triggerAction();
            return;
        }
        if (menuItem.IsFocused)
        {
            if (menuItem is FolderMenuItem folder && folder.HandleKey(e.Key))
            {
                e.Handled = true;
                return;
            }
            if (e.Key == System.Windows.Input.Key.Down)
            {
                if (NavigateToSibling(menuItem, forward: true)) { menuItem.IsSubmenuOpen = false; e.Handled = true; }
            }
            else if (e.Key == System.Windows.Input.Key.Up)
            {
                if (NavigateToSibling(menuItem, forward: false)) { menuItem.IsSubmenuOpen = false; e.Handled = true; }
            }
            else if (e.Key == System.Windows.Input.Key.Right && item.HasSubMenu && item.SubMenuHandle != IntPtr.Zero)
            {
                EnterSubmenu(menuItem);
                e.Handled = true;
            }
        }
        else if (menuItem is not FolderMenuItem && menuItem.IsSubmenuOpen && item.HasSubMenu && item.SubMenuHandle != IntPtr.Zero)
        {
            if (System.Windows.Input.Keyboard.FocusedElement is MenuItem focused && menuItem.Items.Contains(focused))
            {
                if (e.Key == System.Windows.Input.Key.Left)
                {
                    menuItem.Focus();
                    QuickNavigationSubmenuKeepAlive.CloseFromKeyboard(menuItem);
                    e.Handled = true;
                }
                else if (e.Key == System.Windows.Input.Key.Down || e.Key == System.Windows.Input.Key.Up)
                {
                    var items = menuItem.Items.OfType<MenuItem>().Where(i => i.IsEnabled && i.Focusable).ToList();
                    var index = items.IndexOf(focused);
                    if (index != -1 && items.Count > 0)
                    {
                        var nextIndex = e.Key == System.Windows.Input.Key.Down ? (index + 1) % items.Count : (index - 1 + items.Count) % items.Count;
                        items[nextIndex].Focus();
                        e.Handled = true;
                    }
                }
            }
            else if ((e.Key == System.Windows.Input.Key.Up || e.Key == System.Windows.Input.Key.Down) && menuItem.Items.OfType<MenuItem>().All(c => !c.IsEnabled))
            {
                menuItem.IsSubmenuOpen = false;
                Application.Current.Dispatcher.BeginInvoke(new Action(() => menuItem.Focus()));
                e.Handled = true;
            }
        }
    }

    internal static void EnterSubmenu(MenuItem parent)
    {
        // After Left the parent already owns focus, so GotKeyboardFocus will not
        // open its popup again. A child in a closed popup cannot receive focus.
        parent.IsSubmenuOpen = true;
        BoundaryItem(parent, Key.Down)?.Focus();
    }

    private static bool NavigateToSibling(MenuItem currentItem, bool forward)
    {
        var parent = System.Windows.Controls.ItemsControl.ItemsControlFromItemContainer(currentItem);
        var items = parent?.Items.OfType<MenuItem>().Where(i => i.IsEnabled && i.Focusable).ToList();
        var idx = items?.IndexOf(currentItem) ?? -1;
        if (idx == -1 || items == null || items.Count == 0) return false;
        var nextIdx = (idx + (forward ? 1 : -1) + items.Count) % items.Count;
        items[nextIdx].Focus();
        return true;
    }
}
