using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Threading;
using Lertaro.App.Services;
using Lertaro.PluginSdk.Abstractions.Plugins;
using UserControl = System.Windows.Controls.UserControl;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace Lertaro.App.Views.QuickSearchWindow;

// All stays anchored while the other categories use a bounded, virtualized viewport. Browsing the
// viewport or the lazy menu never changes a search; only a committed selection updates SelectedItem.
public partial class CategoryFilterBar : UserControl
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(nameof(ItemsSource),
        typeof(IReadOnlyList<SidebarFilterItem>), typeof(CategoryFilterBar), new PropertyMetadata(null, ItemsChanged));
    public static readonly DependencyProperty SelectedItemProperty = DependencyProperty.Register(nameof(SelectedItem),
        typeof(SidebarFilterItem), typeof(CategoryFilterBar), new FrameworkPropertyMetadata(null,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, SelectionChanged));

    public IReadOnlyList<SidebarFilterItem>? ItemsSource
    {
        get => (IReadOnlyList<SidebarFilterItem>?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }
    public SidebarFilterItem? SelectedItem
    {
        get => (SidebarFilterItem?)GetValue(SelectedItemProperty);
        set => SetValue(SelectedItemProperty, value);
    }

    private Popup? _popup;
    private CategoryFilterMenu? _menu;
    private bool _updating;
    private bool _scrollPending;
    public bool IsMenuOpen => _popup?.IsOpen == true;
    public event EventHandler? ReturnFocusRequested;
    public event Action<SidebarFilterItem>? ItemInvoked;

    public CategoryFilterBar()
    {
        InitializeComponent();
        Loaded += (_, _) => SynchronizeSelection();
        IsVisibleChanged += (_, _) => { if (!IsVisible) CloseMenu(); };
        Unloaded += (_, _) => CloseMenu();
        SizeChanged += (_, _) => ScrollIntoView(SelectedItem);
    }

    private static void ItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var bar = (CategoryFilterBar)d;
        bar._updating = true;
        bar.AllButton.Content = bar.ItemsSource?.FirstOrDefault();
        bar.CategoryList.ItemsSource = bar.ItemsSource?.Skip(1).ToArray();
        bar._updating = false;
        bar.SynchronizeSelection();
        if (bar.IsMenuOpen) bar._menu!.SetItems(bar.ItemsSource ?? [], bar.SelectedItem);
    }

    private static void SelectionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((CategoryFilterBar)d).SynchronizeSelection();

    private void SynchronizeSelection()
    {
        _updating = true;
        AllButton.IsChecked = ReferenceEquals(SelectedItem, AllButton.Content);
        CategoryList.SelectedItem = AllButton.IsChecked == true ? null : SelectedItem;
        _updating = false;
        var label = TranslationManager.Instance["Search_Category_More"];
        MoreTooltipText.Text = SelectedItem is { } selected
            ? string.Join('\n', label, selected.DisplayName, selected.SearchKeywords).TrimEnd()
            : label;
        System.Windows.Automation.AutomationProperties.SetName(MoreButton, label);
        ScrollIntoView(SelectedItem);
    }

    public void ScrollIntoView(object? item)
    {
        if (_scrollPending || item == null || ReferenceEquals(item, AllButton.Content)) return;
        _scrollPending = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _scrollPending = false;
            if (IsVisible && SelectedItem is { } selected && !ReferenceEquals(selected, AllButton.Content))
                CategoryList.ScrollIntoView(selected);
        }), DispatcherPriority.Loaded);
    }

    private void All_Click(object sender, RoutedEventArgs e)
    {
        SetCurrentValue(SelectedItemProperty, AllButton.Content);
        SynchronizeSelection();
        if (AllButton.Content is SidebarFilterItem all) ItemInvoked?.Invoke(all);
    }

    private void CategoryList_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(CategoryList, source) is ListBoxItem { Content: SidebarFilterItem item })
            ItemInvoked?.Invoke(item);
    }

    private void CategoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && CategoryList.SelectedItem is SidebarFilterItem selected)
            SetCurrentValue(SelectedItemProperty, selected);
    }

    private ScrollViewer? Scroller => CategoryList.Template.FindName("PART_ScrollViewer", CategoryList) as ScrollViewer;

    private void CategoryList_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is not ScrollViewer scroll) return;
        // Compare with the width before More consumes its slot, so hiding/showing it cannot oscillate.
        var fullWidth = scroll.ViewportWidth + (MoreButton.Visibility == Visibility.Visible ? MoreButton.Width : 0);
        MoreButton.Visibility = scroll.ExtentWidth > fullWidth + 0.5 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Bar_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0) return;
        if (Scroller is { } scroll)
            scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (IsMenuOpen) { CloseMenu(); return; }
        OpenMenu();
    }

    internal void OpenMenu()
    {
        if (_popup == null)
        {
            _menu = new CategoryFilterMenu();
            _menu.ItemChosen += selected =>
            {
                SetCurrentValue(SelectedItemProperty, selected);
                ItemInvoked?.Invoke(selected);
                CloseMenu();
                ReturnFocusRequested?.Invoke(this, EventArgs.Empty);
            };
            _menu.Cancelled += () =>
            {
                CloseMenu();
                ReturnFocusRequested?.Invoke(this, EventArgs.Empty);
            };
            _popup = new Popup
            {
                PlacementTarget = this, Placement = PlacementMode.Bottom, StaysOpen = false,
                AllowsTransparency = true, Child = _menu
            };
            _popup.Opened += (_, _) => _menu.FocusSearch();
        }
        _menu!.Width = Math.Clamp(ActualWidth, 240, 420);
        _menu.SetItems(ItemsSource ?? [], SelectedItem);
        _popup.IsOpen = true;
    }

    public void CloseMenu() => _popup?.IsOpen = false;

    public void HandleMenuKeyDown(KeyEventArgs e) => _menu?.HandleNavigationKey(e);

    // A focused WPF popup has its own HWND. Only that foreground window keeps the card open;
    // IsOpen alone would incorrectly ignore activation moving to another application.
    public bool OwnsPopupWindow(IntPtr hwnd) => IsMenuOpen && hwnd != IntPtr.Zero
        && PresentationSource.FromVisual(_menu!) is HwndSource source && source.Handle == hwnd;
}
