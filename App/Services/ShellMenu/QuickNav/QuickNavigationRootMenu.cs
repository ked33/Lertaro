using System.Windows;
using Lertaro.PluginSdk.Abstractions.Plugins;
using MenuItem = System.Windows.Controls.MenuItem;
using Separator = System.Windows.Controls.Separator;

namespace Lertaro.App.Services.ShellMenu.QuickNav;

// One popup can keep its measured root controls. Contents and actions always come
// from the current provider snapshot, even if every visible title stayed the same.
internal static class QuickNavigationRootMenu
{
    internal static void Populate(QuickNavigationSurface menu, AppSearchResult result, QuickNavTriggerContext trigger,
        IReadOnlyList<QuickNavigationProviderSession.Group?> groups, Func<bool> isCurrent)
    {
        var index = 0;
        foreach (var group in groups)
        {
            if (group == null) continue;
            var provider = group.Provider;
            if (provider.ShowGroupHeader)
            {
                var action = provider.HeaderAction;
                Put(QuickNavigationMenu.CreateGroupHeader(provider.GroupName,
                    action == null ? null : () => action(result), provider.HeaderActionTooltip, menu));
            }

            foreach (var item in group.Items)
            {
                if (item.IsSeparator)
                {
                    Put(Current() as Separator ?? QuickNavigationMenu.CreateSeparator());
                    continue;
                }
                var row = item.LoadDeferredItem != null && string.IsNullOrEmpty(item.Text)
                    ? new MenuItem { Visibility = Visibility.Collapsed, IsEnabled = false, Focusable = false }
                    : QuickNavigationMenuContentExtensions.CreateMenuItem(item, result, provider, menu, trigger,
                        existing: item.IsPinnedToTop ? null : Current() as MenuItem);
                var separator = item.IsPinnedToTop ? QuickNavigationMenu.CreateSeparator() : null;
                if (separator != null)
                {
                    menu.Items.Insert(0, row);
                    menu.Items.Insert(1, separator);
                    index += 2;
                }
                else Put(row);
                if (item.LoadDeferredItem != null)
                    QuickNavigationDeferredItems.Attach(menu, row, item,
                        resolved => QuickNavigationMenu.CreateMenuItem(resolved, result, provider, menu, trigger),
                        isCurrent, separator);
            }
        }
        while (menu.Items.Count > index) menu.Items.RemoveAt(menu.Items.Count - 1);
        QuickNavigationDeferredItems.UpdateSeparators(menu);

        object? Current() => index < menu.Items.Count ? menu.Items[index] : null;
        void Put(object entry)
        {
            if (index == menu.Items.Count) menu.Items.Add(entry);
            else if (!ReferenceEquals(Current(), entry)) menu.Items[index] = entry;
            index++;
        }
    }

    internal static bool TryReset(QuickNavigationSurface menu)
    {
        // ponytail: cache one root of at most 32 entries. Discard larger menus to bound
        // retained controls. A visited branch owns child rows and possibly a page loader,
        // so discard that branch without losing the other measured rows.
        if (menu.IsOpen || menu.Items.Count > 32) return false;

        for (var i = menu.Items.Count - 1; i >= 0; i--)
        {
            if (menu.Items[i] is MenuItem { Tag: null, IsSubmenuOpen: false, DataContext: QuickNavigationRow binding } row)
                binding.Reset(row);
            else if (menu.Items[i] is not Separator)
                menu.Items.RemoveAt(i);
        }
        menu.Tag = null;
        return true;
    }
}
