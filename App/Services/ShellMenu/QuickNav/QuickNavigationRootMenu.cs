using System.Windows;
using System.Windows.Threading;
using MenuItem = System.Windows.Controls.MenuItem;
using Separator = System.Windows.Controls.Separator;

namespace Lertaro.App.Services.ShellMenu.QuickNav;

// One popup can keep its measured root controls. Contents and actions always come
// from the current provider snapshot, even if every visible title stayed the same.
internal static class QuickNavigationRootMenu
{
    private sealed record PendingGroup(int Index);

    internal static void Populate(QuickNavigationSurface menu, AppSearchResult result, QuickNavTriggerContext trigger,
        IReadOnlyList<QuickNavigationProviderSession.Group?> groups, Func<bool> isCurrent, MenuItem? replace = null)
    {
        var index = replace == null ? 0 : menu.Items.IndexOf(replace);
        if (index < 0) return;
        if (replace == null) menu.Trigger = trigger;
        else menu.Items.RemoveAt(index);
        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            if (group == null) continue;
            if (group.Pending)
            {
                Put(new MenuItem
                {
                    Tag = new PendingGroup(i), Visibility = Visibility.Collapsed, IsEnabled = false, Focusable = false
                });
                continue;
            }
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
                    : QuickNavigationMenuContentExtensions.CreateMenuItem(item, result, provider, menu,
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
                        resolved => QuickNavigationMenu.CreateMenuItem(resolved, result, provider, menu),
                        isCurrent, separator);
            }
        }
        if (replace == null)
            while (menu.Items.Count > index) menu.Items.RemoveAt(menu.Items.Count - 1);
        QuickNavigationDeferredItems.UpdateSeparators(menu);

        object? Current() => replace == null && index < menu.Items.Count ? menu.Items[index] : null;
        void Put(object entry)
        {
            if (replace != null) menu.Items.Insert(index, entry);
            else if (index == menu.Items.Count) menu.Items.Add(entry);
            else if (!ReferenceEquals(Current(), entry)) menu.Items[index] = entry;
            index++;
        }
    }

    // Give the first render and input priority. The marker moves with its neighbors
    // if an earlier group finishes later, so no existing row needs to be rebound.
    internal static void FinishPending(QuickNavigationSurface menu, AppSearchResult result,
        QuickNavigationProviderSession session, Func<bool> isCurrent)
    {
        foreach (var row in menu.Items.OfType<MenuItem>())
            if (row.Tag is PendingGroup pending)
                menu.Dispatcher.BeginInvoke(new Action(async () =>
                {
                    if (!isCurrent() || !menu.IsOpen) return;
                    try
                    {
                        var group = await session.FinishGroupAsync(pending.Index);
                        if (group == null || !isCurrent() || !menu.IsOpen) return;
                        QuickNavigationDeferredItems.WhenSafe(menu, () =>
                        {
                            if (isCurrent()) Populate(menu, result, menu.Trigger, [group], isCurrent, row);
                        });
                    }
                    catch (Exception ex)
                    {
                        Core.Logger.Log($"[QuickNavigation] Late group failed: {ex.Message}", Core.LogLevel.Warn);
                    }
                }), DispatcherPriority.Background);
    }

    internal static bool TryReset(QuickNavigationSurface menu)
    {
        // ponytail: cache one root of at most 32 entries. Discard larger menus to bound
        // retained controls. A visited branch owns child rows and possibly a page loader,
        // so discard that branch without losing the other measured rows.
        // A never-shown deferred row still has a loader subscribed to Opened.
        if (menu.IsOpen || menu.HasPendingOpenHandlers || menu.Items.Count > 32) return false;

        for (var i = menu.Items.Count - 1; i >= 0; i--)
        {
            if (menu.Items[i] is MenuItem { Tag: null, IsSubmenuOpen: false, DataContext: QuickNavigationRow binding } row)
                binding.Reset(row);
            else if (menu.Items[i] is not Separator)
                menu.Items.RemoveAt(i);
        }
        menu.Tag = null;
        menu.Trigger = default;
        return true;
    }
}
