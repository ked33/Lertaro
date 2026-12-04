using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Lertaro.PluginSdk.Abstractions.Plugins;
using UserControl = System.Windows.Controls.UserControl;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace Lertaro.App.Views.QuickSearchWindow;

// Created on the first request for More. Its private collection view filters category metadata only;
// arrow-key browsing is local and never evaluates file predicates or reruns the main search.
public partial class CategoryFilterMenu : UserControl
{
    private ListCollectionView? _view;
    private string _query = string.Empty;
    public event Action<SidebarFilterItem>? ItemChosen;
    public event Action? Cancelled;

    public CategoryFilterMenu() => InitializeComponent();

    internal void SetItems(IReadOnlyList<SidebarFilterItem> items, SidebarFilterItem? selected)
    {
        _view = null;
        SearchBox.Text = string.Empty;
        _query = string.Empty;
        _view = new ListCollectionView(items as IList ?? items.ToArray()) { Filter = Matches };
        ItemsList.ItemsSource = _view;
        ItemsList.SelectedItem = selected != null && _view.Contains(selected) ? selected : _view.Cast<object>().FirstOrDefault();
        NoMatch.Visibility = _view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (ItemsList.SelectedItem != null) ItemsList.ScrollIntoView(ItemsList.SelectedItem);
    }

    private bool Matches(object item) => item is SidebarFilterItem category
        && (_query.Length == 0 || category.DisplayName.Contains(_query, StringComparison.OrdinalIgnoreCase)
            || category.SearchKeywords?.Contains(_query, StringComparison.OrdinalIgnoreCase) == true);

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        _query = SearchBox.Text.Trim();
        if (_view == null) return;
        _view.Refresh();
        ItemsList.SelectedIndex = _view.IsEmpty ? -1 : 0;
        NoMatch.Visibility = _view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (ItemsList.SelectedItem != null) ItemsList.ScrollIntoView(ItemsList.SelectedItem);
    }

    internal void FocusSearch() => Dispatcher.BeginInvoke(new Action(() =>
    {
        if (IsVisible) { SearchBox.Focus(); Keyboard.Focus(SearchBox); }
    }), DispatcherPriority.Input);

    private void Menu_PreviewKeyDown(object sender, KeyEventArgs e) => HandleNavigationKey(e);

    internal void HandleNavigationKey(KeyEventArgs e)
    {
        if (e.Handled) return;
        if (e.Key == Key.Escape)
        {
            Cancelled?.Invoke();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (ItemsList.SelectedItem is SidebarFilterItem selected) ItemChosen?.Invoke(selected);
            e.Handled = true;
        }
        else if (e.Key is Key.Up or Key.Down)
        {
            if (ItemsList.Items.Count > 0)
            {
                var index = Math.Clamp(ItemsList.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, ItemsList.Items.Count - 1);
                ItemsList.SelectedIndex = index;
                ItemsList.ScrollIntoView(ItemsList.SelectedItem);
            }
            e.Handled = true;
        }
    }

    private void Items_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(ItemsList, source) is ListBoxItem { Content: SidebarFilterItem selected })
        {
            ItemChosen?.Invoke(selected);
            e.Handled = true;
        }
    }
}
