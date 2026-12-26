using System.Windows;
using System.Windows.Media.Imaging;
using Imaging = System.Windows.Interop.Imaging;
using Lertaro.PluginSdk.Abstractions.Plugins;
using Lertaro.App.Services.ShellIcons;
using Image = System.Windows.Controls.Image;
using MenuItem = System.Windows.Controls.MenuItem;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseButtonEventHandler = System.Windows.Input.MouseButtonEventHandler;

namespace Lertaro.App.Services.ShellMenu.QuickNav;

// The visual and its input handlers can survive reopening. Only these delegates refer
// to the current folder, provider and trigger. Drop them when parking the root menu.
internal sealed class QuickNavigationRow
{
    private readonly Action _cancelPress;
    internal Action<bool>? Execute;
    internal Action? OpenFolder;
    internal Action? LoadChildren;
    internal Action<KeyEventArgs>? KeyDown;
    internal bool HasChildren { get; }

    internal QuickNavigationRow(MenuItem row, QuickNavigationSurface menu, bool hasChildren)
    {
        HasChildren = hasChildren;
        row.DataContext = this;
        _cancelPress = QuickNavigationMenuContentExtensions.AttachMiddleGesture(row, () => OpenFolder?.Invoke());
        row.PreviewKeyDown += (_, e) => KeyDown?.Invoke(e);
        row.MouseEnter += (_, _) =>
        {
            QuickNavigationMenuContentExtensions.EnableMarqueeIfNeeded(row);
            LoadChildren?.Invoke();
        };
        row.GotKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus != row) return;
            QuickNavigationMenuContentExtensions.EnableMarqueeIfNeeded(row);
            // Returning with Left must not reopen the branch we are closing.
            if (LoadChildren == null || row.IsSubmenuOpen) return;
            LoadChildren();
            row.Dispatcher.BeginInvoke(() =>
            {
                if (menu.IsOpen && row.IsKeyboardFocused) row.IsSubmenuOpen = true;
            });
        };
        row.AddHandler(UIElement.PreviewMouseRightButtonUpEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (QuickNavigationMenu.FindVisualParent<MenuItem>(e.OriginalSource as DependencyObject) != row) return;
            e.Handled = true;
            Execute?.Invoke(true);
        }), handledEventsToo: true);

        if (!hasChildren)
        {
            row.Click += (_, e) => { if (e.Source == row) Execute?.Invoke(false); };
            return;
        }

        row.Items.Add(new MenuItem { IsEnabled = false });
        row.SubmenuOpened += (_, e) => { if (e.OriginalSource == row) LoadChildren?.Invoke(); };
        QuickNavigationSubmenuKeepAlive.Attach(row, menu);
        row.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (QuickNavigationMenu.FindVisualParent<MenuItem>(e.OriginalSource as DependencyObject) != row) return;
            e.Handled = true;
            Execute?.Invoke(false);
        }), handledEventsToo: true);
    }

    private static readonly SemaphoreSlim IconSlots = new(4);
    private bool _cacheHit;

    internal void SetIcon(MenuItem row, DynamicMenuItem item, string? path)
    {
        _cacheHit = false;
        if (item.HBitmapItem != IntPtr.Zero)
        {
            try
            {
                // The provider retains ownership of the HBITMAP.
                row.Icon = new Image { Source = Imaging.CreateBitmapSourceFromHBitmap(
                    item.HBitmapItem, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()) };
                return;
            }
            catch { }
        }
        else if (!string.IsNullOrWhiteSpace(item.IconPathData))
        {
            try
            {
                row.Icon = new Image { Source = PluginSdk.Helpers.VectorIconHelper.CreateVectorIcon(item.IconPathData, "TextPrimary") };
                return;
            }
            catch (Exception ex) { Core.Logger.Log($"[QuickNavigation] Invalid vector icon: {ex.Message}", Core.LogLevel.Warn); }
        }
        if (string.IsNullOrEmpty(path) || item.OnExecute != null) { row.Icon = null; return; }
        if (Helpers.FavoriteUrlHelper.IsWebUrl(path))
        {
            row.Icon = new Image { Source = Helpers.FavoriteUrlHelper.Icon };
            return;
        }

        var source = ShellIconHelper.GetCachedPathIcon(path, item.HasSubMenu, out var needsLoad);
        _cacheHit = !needsLoad;
        // Reset removes pending images. The remaining control can be rebound in place.
        if (row.Icon is not Image image) row.Icon = image = new Image();
        if (!ReferenceEquals(image.Source, source)) image.Source = source;
        if (needsLoad) LoadIcon(new WeakReference<Image>(image), path, item.HasSubMenu);
    }

    // A pending image is never reused. A late response cannot paint a different folder
    // or hold the popup alive while the shell waits for a remote drive.
    private static void LoadIcon(WeakReference<Image> target, string path, bool isDirectory)
    {
        _ = LazyBackgroundLoader.Start(IconSlots, () =>
        {
            if (!target.TryGetTarget(out _)) return Task.CompletedTask;
            var icon = ShellIconHelper.GetCachedPathIcon(path, isDirectory, out var needsLoad);
            if (needsLoad) icon = ShellIconHelper.GetIconForPath(path, isDirectory);
            if (icon != null)
                LazyBackgroundLoader.ApplyOnUiThread(() =>
                {
                    if (target.TryGetTarget(out var image)) image.Source = icon;
                });
            return Task.CompletedTask;
        });
    }

    internal void Reset(MenuItem row)
    {
        _cancelPress();
        Execute = null;
        OpenFolder = null;
        LoadChildren = null;
        KeyDown = null;
        QuickNavigationMenuKeyHandler.ClearShortcut(row);
        if (!_cacheHit) row.Icon = null;
        row.ClearValue(FrameworkElement.WidthProperty);
        row.ClearValue(FrameworkElement.HeightProperty);
    }
}
