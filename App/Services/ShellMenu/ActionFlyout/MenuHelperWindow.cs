using System.Windows;
using System.Windows.Interop;
using Lertaro.App.Helpers.Visuals;
using Lertaro.App.Services.ShellMenu.QuickNav;
using Lertaro.App.Views.Controls.Dialogs;
using Lertaro.App.Views.InlineSearchWindow.Helpers;
using Lertaro.Core.Hook;
using Border = System.Windows.Controls.Border;
using ScrollViewer = System.Windows.Controls.ScrollViewer;
using Point = System.Drawing.Point;
using Native = Lertaro.App.Views.InlineSearchWindow.Helpers.InlineSearchWindowNativeMethods;

namespace Lertaro.App.Services.ShellMenu.ActionFlyout;

// The menu is the content of this transient host. Keep its HWND and measured rows
// together off screen so reopening does not create a second window or render target.
internal sealed class MenuHelperWindow : Window, ITransientHostWindow
{
    private const uint MoveOnly = Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE;
    private const uint ParkWithoutActivation = Native.SWP_NOSIZE | Native.SWP_NOACTIVATE;
    private static MenuHelperWindow? _shared;
    private IntPtr _returnFocusTo;
    private Point _origin;
    private readonly ScrollViewer _scroll = new()
    {
        Focusable = false,
        VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto
    };

    internal static IntPtr HandleIfCreated => _shared == null ? IntPtr.Zero : new WindowInteropHelper(_shared).Handle;

    private MenuHelperWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowInTaskbar = false;
        ShowActivated = false;
        SetResourceReference(BackgroundProperty, "MenuBackground");
        var border = new Border { Child = _scroll };
        border.SetResourceReference(StyleProperty, "MenuPopupChrome");
        System.Windows.Controls.Grid.SetIsSharedSizeScope(border, true);
        WindowSurface.Apply(this, border);
        Content = border;
        WindowParking.Park(this);
        SizeChanged += (_, _) => { if (_scroll.Content is QuickNavigationSurface { IsOpen: true }) Place(); };
        Deactivated += (_, _) =>
        {
            if (!QuickNavigationMenu.IsShowingShellMenu && _scroll.Content is QuickNavigationSurface menu)
                menu.IsOpen = false;
        };
        Closed += (_, _) =>
        {
            if (ReferenceEquals(_shared, this)) _shared = null;
            if (_scroll.Content is QuickNavigationSurface menu) menu.IsOpen = false;
            _scroll.Content = null;
        };
    }

    internal static MenuHelperWindow Prewarm(QuickNavigationSurface menu, Point origin)
    {
        var window = _shared ??= new MenuHelperWindow();
        if (!ReferenceEquals(window._scroll.Content, menu)) window._scroll.Content = menu;
        // Measure against the likely monitor while parked. Recheck at the press for
        // mixed-DPI setups and work-area changes without invalidating equal dimensions.
        window._origin = origin;
        var area = Screen.FromPoint(origin).WorkingArea;
        var scale = InlineCardSpace.DpiScaleFor(InlineCardSpace.MonitorForPoint(origin));
        var height = area.Height / scale.Y;
        var width = area.Width / scale.X;
        if (window.MaxHeight != height) window.MaxHeight = height;
        if (window.MaxWidth != width) window.MaxWidth = width;
        if (!window.IsVisible) window.Show();
        window.UpdateLayout();
        return window;
    }

    internal static void Discard(QuickNavigationSurface menu)
    {
        if (_shared != null && ReferenceEquals(_shared._scroll.Content, menu))
            _shared._scroll.Content = null;
    }

    internal static MenuHelperWindow Acquire(QuickNavigationSurface menu, int physicalX, int physicalY, QuickNavigationTiming? timing)
    {
        var foreground = ExplorerNativeHooks.GetForegroundWindow();
        var window = Prewarm(menu, new Point(physicalX, physicalY));
        if (foreground != IntPtr.Zero && foreground != HandleIfCreated)
            window._returnFocusTo = foreground;
        timing?.Mark("layout");
        window.Place(activate: true);
        timing?.Mark("position");
        return window;
    }

    private void Place(bool activate = false)
    {
        var area = Screen.FromPoint(_origin).WorkingArea;
        var scale = InlineCardSpace.DpiScaleFor(InlineCardSpace.MonitorForPoint(_origin));
        var point = Fit(_origin, area, (int)Math.Ceiling(ActualWidth * scale.X), (int)Math.Ceiling(ActualHeight * scale.Y));
        // The HWND already exists. Move both physical coordinates and activate in
        // one operation. A later resize must never reclaim focus from another app.
        if (activate) Topmost = true;
        var insertAfter = activate ? Native.HWND_TOPMOST : IntPtr.Zero;
        var flags = activate ? Native.SWP_NOSIZE | Native.SWP_SHOWWINDOW : MoveOnly;
        if (!Native.SetWindowPos(HandleIfCreated, insertAfter, point.X, point.Y, 0, 0, flags))
            WindowParking.PlaceAtPoint(this, point.X, point.Y);
    }

    internal static Point Fit(Point origin, Rectangle area, int width, int height) => new(
        Math.Clamp(origin.X, area.Left, Math.Max(area.Left, area.Right - width)),
        Math.Clamp(origin.Y, area.Top, Math.Max(area.Top, area.Bottom - height)));

    internal void Release(bool keepRows)
    {
        if (!ReferenceEquals(_shared, this)) return;
        var target = _returnFocusTo;
        _returnFocusTo = IntPtr.Zero;
        const int offScreen = (int)WindowParking.OffScreen;
        Topmost = false;
        if (!Native.SetWindowPos(HandleIfCreated, Native.HWND_NOTOPMOST, offScreen, offScreen, 0, 0,
            ParkWithoutActivation))
            WindowParking.Park(this);
        if (!keepRows) _scroll.Content = null;
        _scroll.ScrollToTop();
        RelinquishForeground(HandleIfCreated, ExplorerNativeHooks.GetForegroundWindow(), target,
            hwnd => ExplorerNativeHooks.IsWindowVisible(hwnd) && !ExplorerNativeHooks.IsIconic(hwnd)
                && ExplorerNativeHooks.SetForegroundWindow(hwnd), Hide);
    }

    internal static void RelinquishForeground(IntPtr helper, IntPtr foreground, IntPtr target,
        Func<IntPtr, bool> restore, Action hide)
    {
        // Windows can report no foreground window while the popup is deactivating.
        // A real foreground window other than our helper owns the user's new focus.
        if (helper == IntPtr.Zero || (foreground != IntPtr.Zero && foreground != helper)) return;
        // If the original window disappeared or Windows refuses the handoff, hiding the
        // still-active helper lets Windows choose the next foreground window.
        if (target == IntPtr.Zero || target == helper || !restore(target)) hide();
    }
}
