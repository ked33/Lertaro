using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Lertaro.App.Helpers;
using Lertaro.App.ViewModels.Settings;

namespace Lertaro.App;

// Activates settings search results by resolving their section and visual-tree target.
internal static class SettingsWindowSearchActivationHelper
{
    private static readonly ConditionalWeakTable<FrameworkElement, object> PendingReveals = new();

    // Internal: called by SettingsWindowSearchExtensions.OnSettingsSearchKeyDown / OnSettingsSearchResultsMouseUp
    // and SettingsWindow.JumpToEntry.
    internal static void ActivateSearchResult(this SettingsWindow window, SettingsSearchResultItem item)
    {
        window.CloseSearchPopup();
        if (window.DataContext is SettingsViewModel vm)
            item.Activate?.Invoke(vm);

        window.SelectSection(item.Section);
        // Clearing the text fires TxtSettingsSearch_TextChanged, which closes the popup.
        window.TxtSettingsSearch.Text = string.Empty;

        if (window.GetSectionPage(item.Section) is { } page)
            QueueReveal(window, page, item);
    }

    internal static void QueueReveal(FrameworkElement owner, FrameworkElement page, SettingsSearchResultItem item)
    {
        var request = new object();
        PendingReveals.Remove(owner);
        PendingReveals.Add(owner, request);
        bool IsCurrent() => owner.IsVisible && page.IsVisible
            && PendingReveals.TryGetValue(owner, out var current) && ReferenceEquals(current, request);
        void CancelIfHidden(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is false && PendingReveals.TryGetValue(owner, out var current) && ReferenceEquals(current, request))
                PendingReveals.Remove(owner);
        }
        page.IsVisibleChanged += CancelIfHidden;

        owner.Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                if (!IsCurrent()) return;

                FrameworkElement? target;
                if (item.TargetElementName is { } targetName)
                {
                    target = ResolveNamedElement(page, targetName);
                }
                else if (item.Reveal is { } reveal)
                {
                    if (reveal.ListElementName.Length == 0)
                    {
                        var targetContext = reveal.ResolveTarget?.Invoke() ?? reveal.GroupItem;
                        target = FindDescendantByDataContext(page, targetContext);
                    }
                    else
                    {
                        if (ResolveNamedElement(page, reveal.ListElementName) is not ItemsControl list
                            || !list.IsVisible || !list.Items.Contains(reveal.GroupItem))
                            return;

                        if (list is System.Windows.Controls.ListBox listBox)
                        {
                            // A virtualized offscreen row has no visual to find yet. Realize only its viewport;
                            // one layout pass after ScrollIntoView is enough, with no polling or full-list walk.
                            listBox.ScrollIntoView(reveal.GroupItem);
                            listBox.UpdateLayout();
                        }
                        if (!IsCurrent()
                            || list.ItemContainerGenerator.ContainerFromItem(reveal.GroupItem) is not FrameworkElement container)
                            return;

                        target = reveal.ChildItem != null ? FindDescendantByDataContext(container, reveal.ChildItem) : null;
                        target ??= container;
                    }
                }
                else return;

                if (!IsCurrent() || target is not { IsVisible: true }) return;
                target.BringIntoView();
                if (IsCurrent() && target.IsVisible)
                    SettingsSearchHighlight.Show(target);
            }
            finally
            {
                page.IsVisibleChanged -= CancelIfHidden;
                if (PendingReveals.TryGetValue(owner, out var current) && ReferenceEquals(current, request))
                    PendingReveals.Remove(owner);
            }
        }), DispatcherPriority.ContextIdle);
    }

    private static FrameworkElement? ResolveNamedElement(FrameworkElement? root, string path)
    {
        var current = root;
        foreach (var segment in path.Split('/'))
        {
            if (current?.FindName(segment) is not FrameworkElement next)
                return null;
            current = next;
        }
        return current;
    }

    private static FrameworkElement? FindDescendantByDataContext(DependencyObject root, object dataContext)
    {
        var childCount = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < childCount; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement { } fe && ReferenceEquals(fe.DataContext, dataContext))
                return fe;

            if (FindDescendantByDataContext(child, dataContext) is FrameworkElement found)
                return found;
        }
        return null;
    }

    internal static FrameworkElement? GetSectionPage(this SettingsWindow window, string section) => section switch
    {
        "Service" => window.PageService,
        "Index" => window.PageIndex,
        "General" => window.PageGeneral,
        "Appearance" => window.PageAppearance,
        "Hotkeys" => window.PageHotkeys,
        "Plugins" => window.PagePlugins,
        "History" => window.PageHistory,
        "RecentFolders" => window.PageRecentFolders,
        "Favorites" => window.PageFavorites,
        "QuickLaunch" => window.PageQuickLaunch,
        "QuickPanel" => window.PageQuickPanel,
        "LocalSend" => window.PageLocalSend,
        "About" => window.PageAbout,
        _ => null,
    };
}
