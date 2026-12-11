using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Lertaro.App.Helpers.Visuals;

/// <summary>
/// Uses a native window region for rounded corners when DWM does not support the preference.
/// </summary>
internal static class WindowCornerRegionFallback
{
    internal static void Attach(Window window)
    {
        var radius = (CornerRadius)window.FindResource("CornerRadiusWindow");
        new Controller(window, radius.TopLeft).Attach();
    }

    internal static bool TryGetEllipseSize(
        int widthPx,
        int heightPx,
        double radiusDip,
        double dpiScaleX,
        double dpiScaleY,
        out int ellipseWidthPx,
        out int ellipseHeightPx)
    {
        ellipseWidthPx = 0;
        ellipseHeightPx = 0;
        if (widthPx <= 0 || heightPx <= 0 || !double.IsFinite(radiusDip) || radiusDip <= 0)
            return false;

        dpiScaleX = double.IsFinite(dpiScaleX) && dpiScaleX > 0 ? dpiScaleX : 1;
        dpiScaleY = double.IsFinite(dpiScaleY) && dpiScaleY > 0 ? dpiScaleY : 1;

        // CreateRoundRectRgn takes the corner ellipse's full width and height, in physical pixels.
        ellipseWidthPx = Math.Max(1, (int)Math.Round(
            Math.Min(radiusDip * dpiScaleX, widthPx / 2d) * 2,
            MidpointRounding.AwayFromZero));
        ellipseHeightPx = Math.Max(1, (int)Math.Round(
            Math.Min(radiusDip * dpiScaleY, heightPx / 2d) * 2,
            MidpointRounding.AwayFromZero));
        return true;
    }

    private sealed class Controller(Window window, double radiusDip)
    {
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(
            int left, int top, int right, int bottom, int ellipseWidth, int ellipseHeight);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr handle);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private readonly Window _window = window;
        private readonly double _radiusDip = radiusDip;
        private IntPtr _hwnd;
        private bool _initialized;
        private bool _usesDwm;
        private bool _hasRegion;
        private bool _updatePending;
        private RegionSize? _lastRegionSize;

        internal void Attach()
        {
            _window.Closed += OnClosed;
            if (new WindowInteropHelper(_window).Handle != IntPtr.Zero)
            {
                Initialize();
                return;
            }

            _window.SourceInitialized += OnSourceInitialized;
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            _window.SourceInitialized -= OnSourceInitialized;
            Initialize();
        }

        private void Initialize()
        {
            _hwnd = new WindowInteropHelper(_window).Handle;
            if (_hwnd == IntPtr.Zero)
                return;

            _initialized = true;
            _usesDwm = DwmWindowCorners.ApplyRound(_window);
            if (_usesDwm)
                return;

            _window.SizeChanged += OnSizeChanged;
            _window.DpiChanged += OnDpiChanged;
            _window.StateChanged += OnStateChanged;
            QueueRegionUpdate();
        }

        private void OnSizeChanged(object sender, SizeChangedEventArgs e) => QueueRegionUpdate();
        private void OnDpiChanged(object? sender, System.Windows.DpiChangedEventArgs e) => QueueRegionUpdate();

        private void OnStateChanged(object? sender, EventArgs e)
        {
            if (_window.WindowState == WindowState.Maximized)
                ClearRegion();
            else
                QueueRegionUpdate();
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            _window.SourceInitialized -= OnSourceInitialized;
            _window.SizeChanged -= OnSizeChanged;
            _window.DpiChanged -= OnDpiChanged;
            _window.StateChanged -= OnStateChanged;
            _window.Closed -= OnClosed;
            _initialized = false;
            _hwnd = IntPtr.Zero;
        }

        private void QueueRegionUpdate()
        {
            if (!_initialized || _usesDwm || _updatePending)
                return;

            _updatePending = true;
            _window.Dispatcher.BeginInvoke(new Action(() =>
            {
                _updatePending = false;
                UpdateRegion();
            }), DispatcherPriority.Render);
        }

        private void UpdateRegion()
        {
            if (_hwnd == IntPtr.Zero || _window.WindowState == WindowState.Minimized)
                return;

            if (_window.WindowState == WindowState.Maximized)
            {
                ClearRegion();
                return;
            }

            if (!GetWindowRect(_hwnd, out var rect))
                return;

            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;
            var dpi = VisualTreeHelper.GetDpi(_window);
            if (!TryGetEllipseSize(width, height, _radiusDip, dpi.DpiScaleX, dpi.DpiScaleY,
                    out var ellipseWidth, out var ellipseHeight))
            {
                ClearRegion();
                return;
            }

            var next = new RegionSize(width, height, ellipseWidth, ellipseHeight);
            if (_hasRegion && _lastRegionSize == next)
                return;

            var region = CreateRoundRectRgn(0, 0, width, height, ellipseWidth, ellipseHeight);
            if (region == IntPtr.Zero)
            {
                ClearRegion();
                return;
            }

            if (SetWindowRgn(_hwnd, region, redraw: true) != 0)
            {
                // SetWindowRgn owns the HRGN after success and releases it when the window is destroyed
                // or the next region replaces it.
                _hasRegion = true;
                _lastRegionSize = next;
            }
            else
            {
                DeleteObject(region);
                ClearRegion();
            }
        }

        private void ClearRegion()
        {
            if (!_hasRegion || _hwnd == IntPtr.Zero)
                return;

            if (SetWindowRgn(_hwnd, IntPtr.Zero, redraw: true) != 0)
            {
                _hasRegion = false;
                _lastRegionSize = null;
            }
        }

        private readonly record struct RegionSize(int Width, int Height, int EllipseWidth, int EllipseHeight);
    }
}
