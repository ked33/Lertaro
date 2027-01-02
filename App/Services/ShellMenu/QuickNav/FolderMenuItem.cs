using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Lertaro.PluginSdk.Abstractions.Plugins;
using Lertaro.PluginSdk.Helpers;
using Lertaro.PluginSdk.Services;
using MenuItem = System.Windows.Controls.MenuItem;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace Lertaro.App.Services.ShellMenu.QuickNav;

// Retain MenuItem's native popup, placement and automation peer. Only directory
// popups have a recycling panel and a data source of names instead of controls.
internal sealed class FolderMenuItem : MenuItem
{
    private static readonly object[] Loading = [new object()];
    private readonly QuickNavigationSurface _menu;
    private readonly QuickNavigationRow _binding;
    private ScrollViewer? _scroll;
    private bool _enter;
    private bool _returning;
    private bool _ready;
    private int _offset;
    internal string Target { get; private set; } = "";
    internal CancellationTokenSource? Request { get; set; }
    private readonly HashSet<FolderMenuItem> _visibleRows = [];
    private bool _refreshQueued;
    internal int RealizedCount => _visibleRows.Count;

    internal FolderMenuItem(QuickNavigationSurface menu)
    {
        _menu = menu;
        // Resolve from the owning surface before adding this row to the tree.
        // A dynamic Style reference can re-enter WPF style invalidation during
        // attachment and recycling. The style's theme brushes stay dynamic.
        if (menu.TryFindResource(typeof(MenuItem)) is Style style) Style = style;
        if (menu.TryFindResource("QuickNavFolderPanel") is ItemsPanelTemplate panel) ItemsPanel = panel;
        _binding = new(this, menu, true);
        VirtualizingPanel.SetIsVirtualizing(this, true);
        VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
        VirtualizingPanel.SetCacheLengthUnit(this, VirtualizationCacheLengthUnit.Item);
        VirtualizingPanel.SetCacheLength(this, new VirtualizationCacheLength(1));
        SubmenuOpened += (_, e) =>
        {
            if (e.OriginalSource != this || !_menu.IsOpen) return;
            if (_scroll != null && PresentationSource.FromVisual(this) != null)
            {
                var point = PointToScreen(default);
                var area = System.Windows.Forms.Screen.FromPoint(new((int)point.X, (int)point.Y)).WorkingArea;
                var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
                _scroll.MaxHeight = Math.Min(UiMetrics.MenuItemHeight * 36, Math.Max(1, area.Height / dpi.DpiScaleY - 10));
            }
            _menu.Folders.Opened(this);
        };
        SubmenuClosed += (_, e) =>
        {
            if (e.OriginalSource != this || IsSubmenuOpen) return;
            if (_menu.IsOpen) _menu.Folders.Closed(this);
            else Stop();
            if (_ready) _offset = (int)(_scroll?.VerticalOffset ?? 0);
            _enter = false;
            if (HasItems) Placeholder();
        };
        Unloaded += (_, _) =>
        {
            if (_menu.IsOpen) _menu.Folders.Closed(this);
            else Stop();
            IsSubmenuOpen = false;
        };
    }

    internal static bool CanBrowse(DynamicMenuItem item) =>
        item is { HasSubMenu: true, IsActionable: true, OnExecute: null, BrowseDirectory: { Length: > 0 } path }
        && Path.IsPathFullyQualified(path) && !UserPathResolver.IsVirtualPath(path);

    internal void Bind(string path, bool directory)
    {
        IsHighlighted = false;
        Target = path;
        _offset = 0;
        _enter = false;
        _ready = false;
        if (directory) Placeholder();
        else ItemsSource = null;
    }

    internal void Stop()
    {
        var request = Request;
        Request = null;
        request?.Cancel();
        request?.Dispose();
    }

    // Keep one item while closed. WPF walks Items.Count on open to update
    // commands. Attach the real snapshot only after that walk, even on a hit.
    private void Placeholder()
    {
        _ready = false;
        ItemsSource = Loading;
    }

    internal void ShowRows(FolderEntry[]? rows)
    {
        if (rows == null)
        {
            var retry = new MenuItem { Header = TranslationService.Get("QuickNav_RetryFolder"), StaysOpenOnClick = true };
            retry.Click += (_, e) =>
            {
                e.Handled = true;
                if (!_menu.IsOpen || !IsSubmenuOpen) return;
                Focus();
                Stop();
                Placeholder();
                _menu.Folders.Opened(this);
            };
            ItemsSource = new[] { retry };
        }
        else if (rows.Length == 0)
            ItemsSource = new[] { new MenuItem { Header = TranslationService.Get("QuickNav_EmptySubmenu"), IsEnabled = false } };
        else ItemsSource = rows;
        _ready = true;
        if (_enter && IsKeyboardFocused) FocusIndex(0);
        else if (_offset > 0) _scroll?.ScrollToVerticalOffset(Math.Min(_offset, Items.Count - 1));
        _enter = false;
    }

    public override void OnApplyTemplate()
    {
        if (_scroll != null) _scroll.ScrollChanged -= Scrolled;
        base.OnApplyTemplate();
        _scroll = GetTemplateChild("SubMenuScrollViewer") as ScrollViewer;
        if (_scroll == null) return;
        _scroll.MaxHeight = UiMetrics.MenuItemHeight * 36;
        _scroll.Width = 330;
        _scroll.ScrollChanged += Scrolled;
    }

    private void Scrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource == _scroll) RefreshIcons();
    }

    private void RefreshIcons()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _refreshQueued = false;
            if (!IsSubmenuOpen || !_menu.IsOpen || _scroll == null) return;
            foreach (var child in _visibleRows)
            {
                var index = ItemContainerGenerator.IndexFromContainer(child);
                var visible = index >= _scroll.VerticalOffset && index < _scroll.VerticalOffset + _scroll.ViewportHeight;
                child._binding.UpdateVisibleIcon(child, visible);
                if (!visible && child.IsSubmenuOpen) child.IsSubmenuOpen = false;
            }
        }, DispatcherPriority.Background);
    }

    protected override DependencyObject GetContainerForItemOverride() =>
        ReferenceEquals(ItemsSource, Loading)
            ? new MenuItem { Header = TranslationService.Get("QuickNav_Loading"), IsEnabled = false }
            : new FolderMenuItem(_menu);

    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        if (element is not FolderMenuItem child || item is not FolderEntry entry) return;
        _visibleRows.Add(child);
        RefreshIcons();
        var path = Path.Join(Target, entry.Name);
        var data = new DynamicMenuItem { Text = entry.Name, HasSubMenu = entry.IsDirectory, IsPathAvailable = true };
        child.DataContext = child._binding;
        child.Bind(path, entry.IsDirectory);
        AutomationProperties.SetName(child, entry.Name);
        QuickNavigationMenuContentExtensions.BindActions(child, child._binding, data, path, _menu);
        child._binding.SetIcon(child, data, path, visibleOnly: true);
    }

    protected override void ClearContainerForItemOverride(DependencyObject element, object item)
    {
        if (element is FolderMenuItem child && item is FolderEntry)
        {
            _visibleRows.Remove(child);
            if (_menu.IsOpen) _menu.Folders.Closed(child);
            else child.Stop();
            child.IsSubmenuOpen = false;
            child.IsHighlighted = false;
            child._binding.Reset(child);
            child.ItemsSource = null;
            child.Target = "";
        }
        base.ClearContainerForItemOverride(element, item);
    }

    // Skip MenuItem's private open/close timers. In particular a MouseEnter
    // while a sibling is open must never inherit the system MenuShowDelay.
    protected override void OnMouseEnter(MouseEventArgs e)
    {
        if (!_menu.IsOpen || !IsEnabled) return;
        IsHighlighted = true;
        _menu.Folders.Enter(this);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_menu.IsOpen) return;
        _menu.Folders.TrackPointer();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (_menu.IsOpen) _menu.Folders.Leave(this);
        IsHighlighted = IsSubmenuOpen;
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        if (e.NewFocus != this || !HasItems || _returning || IsSubmenuOpen || !_menu.IsOpen
            || InputManager.Current.MostRecentInputDevice is not KeyboardDevice) return;
        var target = Target;
        Dispatcher.BeginInvoke(() =>
        {
            if (_menu.IsOpen && IsKeyboardFocused && HasItems && !_returning && Target == target) IsSubmenuOpen = true;
        }, DispatcherPriority.Input);
    }

    internal bool HandleKey(Key key)
    {
        _menu.Folders.CancelPending();
        if (key == Key.Right && HasItems)
        {
            _enter = true;
            IsSubmenuOpen = true;
            if (_ready && _enter) { _enter = false; FocusIndex(0); }
            return true;
        }
        if (ItemsControlFromItemContainer(this) is not FolderMenuItem parent) return false;
        if (key == Key.Left)
        {
            parent._returning = true;
            parent.Focus();
            parent.IsSubmenuOpen = false;
            parent._returning = false;
            return true;
        }
        if (key != Key.Down && key != Key.Up) return false;
        var index = parent.ItemContainerGenerator.IndexFromContainer(this);
        var count = parent.Items.Count;
        if (index >= 0 && count > 0)
            parent.FocusIndex((index + (key == Key.Down ? 1 : -1) + count) % count);
        return true;
    }

    private void FocusIndex(int index)
    {
        if (ItemContainerGenerator.ContainerFromIndex(index) is MenuItem { IsVisible: true } row)
        {
            row.Focus();
            row.BringIntoView();
            return;
        }
        var request = Request;
        _scroll?.ScrollToVerticalOffset(index);
        Dispatcher.BeginInvoke(() =>
        {
            if (IsSubmenuOpen && request != null && Request == request && _menu.IsOpen
                && ItemContainerGenerator.ContainerFromIndex(index) is MenuItem next)
                next.Focus();
        }, DispatcherPriority.Loaded);
    }
}
