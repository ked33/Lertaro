using System.Runtime.InteropServices;
using System.Text;
using Lertaro.PluginSdk;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;
using Lertaro.PluginSdk.Helpers;

namespace Lertaro.Plugins.Arke.Win32;

/// <summary>
/// Bounded WM_COPYDATA client and Win32 window helpers for Arke's v1 integration API.
/// </summary>
internal static class ArkeIpcClient
{
    private const uint WM_COPYDATA = 0x004A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const uint MSGFLT_ALLOW = 1;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const uint SendTimeoutMs = 1500;
    private const int MaxReplyBytes = 4 * 1024 * 1024;
    private const string QueryClassName = "LertaroArkeQueryWindow";

    private static readonly IntPtr HwndMessage = new(-3);
    private static readonly TimeSpan WorkerTimeout = TimeSpan.FromMilliseconds(2000);
    private static readonly object ClassLock = new();
    private static bool _classRegistered;
    private static WndProcDelegate? _wndProc;

    [ThreadStatic] private static string? _capturedReply;

    internal static string? QueryState(IntPtr arkeHwnd) =>
        SendJson(arkeHwnd, ArkeProtocol.StateRequestJson);

    internal static bool SendOpen(IntPtr arkeHwnd, string openRequestJson) =>
        ArkeProtocol.IsOkResponse(SendJson(arkeHwnd, openRequestJson));

    // Global locate already runs on a shell STA. Give the receiving window permission to
    // come forward and never repeat a request that may still be executing after a timeout.
    internal static bool SendLocate(IntPtr hwnd, string request)
    {
        var pid = GetProcessId(hwnd);
        if (pid == 0) return false;
        AllowSetForegroundWindow(pid);
        var reply = SendJsonCore(hwnd, request, out var pending);
        if (!pending) return ArkeProtocol.IsOkResponse(reply);
        Logger.Log("[Arke] Locate sent without a confirmed reply.", LogLevel.Warn);
        return true;
    }

    internal static bool IsArkeWindow(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return false;
        var className = GetClassName(hWnd);
        if (!ArkeProtocol.IsArkeClassName(className)) return false;
        return ArkeProtocol.IsArkeWindow(className, OpenFolderWindowEnumerator.GetProcessName(hWnd));
    }

    internal static uint GetProcessId(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return 0;
        GetWindowThreadProcessId(hWnd, out var pid);
        return pid;
    }

    internal static bool TryGetDockBounds(IntPtr hWnd, out AdapterRect rect)
    {
        rect = default;
        if (hWnd == IntPtr.Zero) return false;

        if (DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var nativeRect, Marshal.SizeOf<RECT>()) == 0)
        {
            rect = new()
            {
                Left = nativeRect.Left,
                Top = nativeRect.Top,
                Right = nativeRect.Right,
                Bottom = nativeRect.Bottom
            };
            return true;
        }

        if (GetWindowRect(hWnd, out nativeRect))
        {
            rect = new()
            {
                Left = nativeRect.Left,
                Top = nativeRect.Top,
                Right = nativeRect.Right,
                Bottom = nativeRect.Bottom
            };
            return true;
        }

        return false;
    }

    private static string? SendJson(IntPtr arkeHwnd, string requestJson)
    {
        if (arkeHwnd == IntPtr.Zero || string.IsNullOrEmpty(requestJson))
            return null;

        return RunOnSta(() => SendJsonCore(arkeHwnd, requestJson, out _), null);
    }

    private static T RunOnSta<T>(Func<T> func, T fallback)
    {
        using var done = new ManualResetEventSlim(false);
        Exception? error = null;
        var result = fallback;
        var thread = new Thread(() =>
        {
            try { result = func(); }
            catch (Exception ex) { error = ex; }
            finally { done.Set(); }
        })
        {
            IsBackground = true,
            Name = "ArkeIpcQuerySta"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        if (!done.Wait(WorkerTimeout))
            Logger.Log("[Arke] WM_COPYDATA query timed out; returning null.", LogLevel.Warn);
        else if (error != null)
            Logger.Log($"[Arke] WM_COPYDATA query failed: {error.Message}", LogLevel.Warn);

        return result;
    }

    private static string? SendJsonCore(IntPtr arkeHwnd, string requestJson, out bool pending)
    {
        pending = false;
        EnsureClassRegistered();

        var moduleHandle = GetModuleHandle(null);
        var receiver = CreateWindowExW(
            0, QueryClassName, null, 0, 0, 0, 0, 0, HwndMessage, IntPtr.Zero, moduleHandle, IntPtr.Zero);
        if (receiver == IntPtr.Zero)
            return null;

        // Lertaro's Hook runs elevated while Arke runs at medium integrity; allow Arke's synchronous
        // WM_COPYDATA reply through UIPI so Windows does not silently drop it.
        ChangeWindowMessageFilterEx(receiver, WM_COPYDATA, MSGFLT_ALLOW, IntPtr.Zero);

        try
        {
            _capturedReply = null;
            var payload = Encoding.UTF8.GetBytes(requestJson);
            var pin = GCHandle.Alloc(payload, GCHandleType.Pinned);
            try
            {
                var cds = new COPYDATASTRUCT
                {
                    dwData = (IntPtr)ArkeProtocol.CopyDataTag,
                    cbData = payload.Length,
                    lpData = pin.AddrOfPinnedObject()
                };

                // Deliberately omit SMTO_BLOCK: Arke answers synchronously via a nested WM_COPYDATA
                // sent back to receiver on this thread while SendMessageTimeoutW is waiting.
                var sent = SendMessageTimeoutW(
                    arkeHwnd, WM_COPYDATA, receiver, ref cds, SMTO_ABORTIFHUNG, SendTimeoutMs, out var handled);
                pending = IsReplyPending(_capturedReply, sent != IntPtr.Zero, handled != IntPtr.Zero, Marshal.GetLastWin32Error());
            }
            finally
            {
                pin.Free();
            }

            return string.IsNullOrEmpty(_capturedReply) ? null : _capturedReply;
        }
        finally
        {
            DestroyWindow(receiver);
        }
    }

    internal static bool IsReplyPending(string? reply, bool sent, bool handled, int error)
    {
        const int ErrorTimeout = 1460;
        return string.IsNullOrEmpty(reply) && (sent ? handled : error == ErrorTimeout);
    }

    private static void EnsureClassRegistered()
    {
        lock (ClassLock)
        {
            if (_classRegistered) return;
            _wndProc = QueryWndProc;
            var wc = new WNDCLASS
            {
                lpfnWndProc = _wndProc,
                hInstance = GetModuleHandle(null),
                lpszClassName = QueryClassName
            };
            RegisterClassW(ref wc);
            _classRegistered = true;
        }
    }

    private static IntPtr QueryWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_COPYDATA)
        {
            var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
            if (cds.dwData == (IntPtr)ArkeProtocol.CopyDataTag
                && cds.lpData != IntPtr.Zero
                && cds.cbData > 0
                && cds.cbData <= MaxReplyBytes)
            {
                var buffer = new byte[cds.cbData];
                Marshal.Copy(cds.lpData, buffer, 0, cds.cbData);
                _capturedReply = Encoding.UTF8.GetString(buffer).TrimEnd('\0');
            }
            return (IntPtr)1;
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static string GetClassName(IntPtr hWnd)
    {
        var sb = new StringBuilder(256);
        return GetClassNameW(hWnd, sb, sb.Capacity) > 0 ? sb.ToString() : string.Empty;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct COPYDATASTRUCT
    {
        public IntPtr dwData;
        public int cbData;
        public IntPtr lpData;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASS
    {
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(
        IntPtr hWnd, uint msg, IntPtr wParam, ref COPYDATASTRUCT lParam,
        uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassW(ref WNDCLASS lpWndClass);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string? lpWindowName, uint dwStyle,
        int x, int y, int w, int h, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeWindowMessageFilterEx(IntPtr hWnd, uint msg, uint action, IntPtr changeInfo);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
}
