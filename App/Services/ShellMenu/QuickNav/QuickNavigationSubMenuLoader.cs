using Lertaro.PluginSdk.Abstractions;
using Lertaro.PluginSdk.Abstractions.Plugins;
using Lertaro.PluginSdk.Services;
using MenuItem = System.Windows.Controls.MenuItem;

using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;
using System.Windows.Controls;
using System.Windows.Threading;
namespace Lertaro.App.Services.ShellMenu.QuickNav;

// Loads quick-navigation submenu items in the background.
internal static class QuickNavigationSubMenuLoader
{
    public static async Task EnsureLoadedAsync(MenuItem menuItem, ISearchResult result, DynamicMenuItem item,
        IQuickNavigationProvider provider, QuickNavigationSurface contextMenu, QuickNavTriggerContext trigger)
    {
        // Hover, focus and SubmenuOpened can all arrive before the first fetch completes.
        if (menuItem.Tag != null || !contextMenu.IsOpen) return;
        menuItem.Tag = "loading";

        IReadOnlyList<DynamicMenuItem> subItems;
        try
        {
            subItems = await Task.Run(() => QuickNavigationProviderSession.LoadChildren(provider, result, item.SubMenuHandle));
        }
        catch (Exception ex)
        {
            Core.Logger.Log($"[QuickNavigation] Submenu failed: {ex.Message}", Core.LogLevel.Warn);
            subItems = [];
        }
        if (!contextMenu.IsOpen || !QuickNavigationProviderSession.IsCurrent(provider, result)) return;

        menuItem.Tag = "loaded";
        var continuation = subItems.LastOrDefault(subItem => subItem.IsContinuation);
        menuItem.Items.Clear();
        AddItems(menuItem, subItems.Where(subItem => !subItem.IsContinuation), result, provider, contextMenu, trigger);

        if (menuItem.Items.Count == 0)
            menuItem.Items.Add(new MenuItem { Header = TranslationService.Get("QuickNav_EmptySubmenu"), IsEnabled = false });

        if (continuation != null)
            AttachContinuationLoader(menuItem, continuation, result, provider, contextMenu, trigger);

        // Refresh the open branch without toggling IsSubmenuOpen, which causes a flash.
        await menuItem.Dispatcher.InvokeAsync(() =>
        {
            if (!contextMenu.IsOpen || !QuickNavigationProviderSession.IsCurrent(provider, result)) return;
            menuItem.InvalidateMeasure();
            menuItem.InvalidateArrange();
            menuItem.UpdateLayout();
        }, DispatcherPriority.Loaded);
    }

    private static void AddItems(MenuItem menuItem, IEnumerable<DynamicMenuItem> items, ISearchResult result, IQuickNavigationProvider provider, QuickNavigationSurface contextMenu, QuickNavTriggerContext trigger)
    {
        foreach (var subItem in items)
            // Root items already do this IsSeparator check (see QuickNavigationMenu.Show) -- missing
            // here meant a separator nested inside any submenu rendered as a real MenuItem with an
            // empty Header instead of an actual divider line, showing up as a blank row.
            menuItem.Items.Add(subItem.IsSeparator ? QuickNavigationMenu.CreateSeparator() : QuickNavigationMenu.CreateMenuItem(subItem, result, provider, contextMenu, trigger));
    }

    private static void AttachContinuationLoader(MenuItem menuItem, DynamicMenuItem initialContinuation,
        ISearchResult result, IQuickNavigationProvider provider, QuickNavigationSurface contextMenu, QuickNavTriggerContext trigger)
    {
        menuItem.Dispatcher.BeginInvoke(() =>
        {
            if (!contextMenu.IsOpen || !QuickNavigationProviderSession.IsCurrent(provider, result)
                || menuItem.Template?.FindName("SubMenuScrollViewer", menuItem) is not ScrollViewer scrollViewer) return;
            var continuation = initialContinuation;
            var isLoading = false;
            scrollViewer.ScrollChanged += async (_, _) =>
            {
                if (isLoading || continuation == null || !contextMenu.IsOpen
                    || scrollViewer.VerticalOffset + scrollViewer.ViewportHeight < scrollViewer.ExtentHeight - 96) return;

                var nextHandle = continuation.SubMenuHandle;
                isLoading = true;
                try
                {
                    var items = await Task.Run(() => QuickNavigationProviderSession.LoadChildren(provider, result, nextHandle));
                    if (!contextMenu.IsOpen || !QuickNavigationProviderSession.IsCurrent(provider, result)) return;
                    continuation = items.LastOrDefault(item => item.IsContinuation);
                    AddItems(menuItem, items.Where(item => !item.IsContinuation), result, provider, contextMenu, trigger);
                }
                catch (Exception ex)
                {
                    Core.Logger.Log($"[QuickNavigation] Continuation failed: {ex.Message}", Core.LogLevel.Warn);
                }
                finally { isLoading = false; }
            };
        }, DispatcherPriority.Loaded);
    }

}
