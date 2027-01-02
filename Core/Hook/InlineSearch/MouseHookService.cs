using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Lertaro.Core.Wire;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;
using Lertaro.PluginSdk.Registries;

namespace Lertaro.Core.Hook.InlineSearch;

public class MouseHookService : IDisposable
{
    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_MBUTTONDOWN = 0x0207;
    private const int WM_MBUTTONUP = 0x0208;

    private const int SM_CXDOUBLECLK = 36;
    private const int SM_CYDOUBLECLK = 37;

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    private IntPtr _hookId = IntPtr.Zero;
    private LowLevelMouseProc? _proc;

    private readonly QuickNavDoubleClick _doubleClick = new(ExplorerBackgroundHitTest.Begin);
    private bool _consumeMiddleUp;
    private nint _warmedArke;
    internal Func<bool> DoubleClickEnabled { get; init; } = () => true;
    internal Func<bool> MiddleClickEnabled { get; init; } = () => false;
    internal Func<bool> SuppressQuickNavTrigger { get; init; } = () => false;

    public event Action<int, int>? OnMouseClick;
    public event Action<int, int, IntPtr>? OnMouseDoubleClick;
    public event Action<int, int, IntPtr, MiddleClickInfo>? OnMouseMiddleClick;
    // Separate from OnMouseClick (which also fires for this same button, for the existing
    // click-outside-closes-menu wiring) -- carries the raw hook timestamp so KeyboardHookService can
    // measure real elapsed time against a keystroke's own timestamp, not our processing latency.
    public event Action<uint>? OnRightButtonDown;

    public event Action? OnMouseButtonOrWheel;

    public void Start()
    {
        if (_hookId != IntPtr.Zero) return;
        _proc = HookCallback;
        var hMod = GetModuleHandle(null);
        _hookId = SetWindowsHookEx(WH_MOUSE_LL, _proc, hMod, 0);
        if (_hookId == IntPtr.Zero)
        {
            Logger.Log($"[MouseHookService] Failed to install mouse hook! Error={Marshal.GetLastWin32Error()}", LogLevel.Error);
        }
    }

    public void Stop()
    {
        _doubleClick.Clear();
        _consumeMiddleUp = false;
        if (_hookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        // Catch-all around the whole callback: an exception escaping a native low-level hook callback
        // terminates the process (taking every global hook down with it), and the handlers invoked
        // here include disk/IPC-adjacent work. Log and keep the hook chain flowing either way.
        try
        {
            if (nCode >= 0)
            {
                NotifyButtonOrWheel((int)wParam);
                if (wParam == (IntPtr)WM_LBUTTONDOWN)
                {
                    var hookStruct = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    if (DoubleClickEnabled())
                    {
                        var view = WindowFromPoint(hookStruct.pt);
                        if (_doubleClick.Press(view, hookStruct.pt.x, hookStruct.pt.y, hookStruct.time, GetDoubleClickTime(),
                            GetSystemMetrics(SM_CXDOUBLECLK), GetSystemMetrics(SM_CYDOUBLECLK)) && !SuppressQuickNavTrigger())
                            OnMouseDoubleClick?.Invoke(hookStruct.pt.x, hookStruct.pt.y, view);
                    }
                    else _doubleClick.Clear();
                    OnMouseClick?.Invoke(hookStruct.pt.x, hookStruct.pt.y);
                }
                else if (wParam == (IntPtr)WM_MBUTTONDOWN)
                {
                    var hookStruct = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    // A popup can close and return foreground while UIA is resolving the point.
                    var foreground = KeyboardNativeMethods.GetForegroundWindow();
                    if (MiddleDown(hookStruct.pt.x, hookStruct.pt.y, foreground, IsArkeListPoint)) return 1;
                }
                else if (wParam == (IntPtr)WM_MBUTTONUP && MiddleUp()) return 1;
                else if (wParam == (IntPtr)WM_RBUTTONDOWN)
                {
                    _doubleClick.Clear();
                    var hookStruct = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    OnRightButtonDown?.Invoke(hookStruct.time);
                    OnMouseClick?.Invoke(hookStruct.pt.x, hookStruct.pt.y);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"[MouseHookService] Hook callback error: {ex.Message}", LogLevel.Error);
        }

        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    internal bool MiddleDown(int x, int y, nint foreground, Func<int, int, (nint Window, uint Process)> hitTest)
    {
        var started = Stopwatch.GetTimestamp();
        _doubleClick.Clear();
        _consumeMiddleUp = false;
        if (SuppressQuickNavTrigger() || OnMouseMiddleClick is not { } notify) return false;

        // Arke opens a tab on DOWN. Decide before the popup can cover the hit point, but still
        // notify the App so it can open or dismiss Quick Navigation as usual. Recheck the link
        // after the cross-process read in case the App disconnected while it was in progress.
        var hit = MiddleClickEnabled() ? hitTest(x, y) : default;
        var consume = hit.Window != 0 && hit.Process != 0 && MiddleClickEnabled();
        notify(x, y, foreground, new(started, Stopwatch.GetTimestamp(),
            consume ? hit.Window.ToInt64() : 0, consume ? hit.Process : 0));
        _consumeMiddleUp = consume;
        return consume;
    }

    internal bool MiddleUp()
    {
        var consume = _consumeMiddleUp;
        _consumeMiddleUp = false;
        return consume;
    }

    // Let UI Automation and AccessKit initialize before the first time-limited press.
    // Never cache an element or an answer about the point: the view can scroll or change tabs.
    internal void PrepareArke(nint view, string className)
    {
        if (view == 0 || !className.Equals("ArkeWindow", StringComparison.OrdinalIgnoreCase)
            || !MiddleClickEnabled() || Interlocked.Exchange(ref _warmedArke, view) == view) return;
        _ = Task.Run(() => ExplorerStaInvoker.RunOnStaWithTimeout(() =>
        {
            if (ExplorerNativeHooks.GetForegroundWindow() != view) return false;
            ExplorerNativeHooks.GetWindowThreadProcessId(view, out var pid);
            var process = ProcessNameResolver.GetNameWithoutExtension(pid);
            if (FindArke(InlineSearchAdapterRegistry.GetAdapters(), view, className, process)
                is not IQuickNavigationTabAdapter { QuickNavigationEnabled: true }) return false;
            return System.Windows.Automation.AutomationElement.FromHandle(view) != null;
        }, false, TimeSpan.FromMilliseconds(250)));
    }

    private static (nint Window, uint Process) IsArkeListPoint(int x, int y)
    {
        var point = new POINT { x = x, y = y };
        var view = WindowFromPoint(point);
        if (view == 0) return default;
        var name = new StringBuilder(64);
        ExplorerNativeHooks.GetClassName(view, name, name.Capacity);
        var className = name.ToString();
        if (!className.Equals("ArkeWindow", StringComparison.OrdinalIgnoreCase)) return default;

        // A stalled UIA provider must not cost the desktop its low-level hooks. Use the tracker's
        // prestarted workers and leave the click with Arke if the adapter cannot confirm the hit.
        ExplorerNativeHooks.GetWindowThreadProcessId(view, out var pid);
        return ExplorerStaInvoker.RunOnStaWithTimeout(() => AcceptsArkeClick(
            InlineSearchAdapterRegistry.GetAdapters(), view, className, ProcessNameResolver.GetNameWithoutExtension(pid), x, y),
            false, TimeSpan.FromMilliseconds(50)) && WindowFromPoint(point) == view ? (view, pid) : default;
    }

    internal static bool AcceptsArkeClick(IEnumerable<IInlineSearchAdapter> adapters, nint view,
        string className, string processName, int x, int y) =>
        FindArke(adapters, view, className, processName)?.CanShowQuickNav(view, className, x, y) == true;

    private static IInlineSearchAdapter? FindArke(IEnumerable<IInlineSearchAdapter> adapters, nint view,
        string className, string processName)
    {
        if (!processName.Equals("arke", StringComparison.OrdinalIgnoreCase)) return null;
        foreach (var adapter in adapters)
        {
            if (adapter.IsFileExplorer && adapter.CanRecognizeHost(view, className, processName))
                return adapter;
        }
        return null;
    }

    internal static bool IsTapCancellingMessage(int message) => message is >= 0x0201 and <= 0x020E;

    public void Dispose() => Stop();

    internal void NotifyButtonOrWheel(int message)
    {
        // Button down/up (including X buttons), vertical wheel, and horizontal wheel. Motion is harmless.
        if (IsTapCancellingMessage(message)) OnMouseButtonOrWheel?.Invoke();
    }
}
