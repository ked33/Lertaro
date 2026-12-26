using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace Lertaro.Core.Hook.InlineSearch;

// Arke draws its context menu inside the GPUI window. Windows therefore does not set the native
// GUI_INMENUMODE flag that covers ordinary Win32 and WPF menus. Its AccessKit tree still exposes the
// visible menu, which lets the keyboard hook leave menu accelerators with Arke.
internal static class UiaContextMenuDetector
{
    private const long CacheDurationMs = 100;
    private static IntPtr _cachedHost;
    private static long _cachedAt;
    private static bool _cachedOpen;

    internal static bool IsOpenFor(IntPtr hostHwnd)
    {
        if (hostHwnd == IntPtr.Zero) return false;
        var now = Environment.TickCount64;
        if (hostHwnd == _cachedHost && now - _cachedAt < CacheDurationMs) return _cachedOpen;

        var open = false;
        try
        {
            var root = AutomationElement.FromHandle(hostHwnd);
            var menuCondition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Menu);
            var menus = root.FindAll(TreeScope.Descendants, menuCondition);
            foreach (AutomationElement menu in menus)
            {
                if (IsVisibleMenu(menu.Current.ControlType, menu.Current.IsOffscreen))
                {
                    open = true;
                    break;
                }
            }

            // The focused element can be a menu item whose menu is represented outside the root's
            // native subtree. Walking its raw UIA parents covers that case and submenu navigation.
            if (!open)
            {
                for (var current = AutomationElement.FocusedElement; current != null;
                     current = TreeWalker.RawViewWalker.GetParent(current))
                {
                    if (IsVisibleMenu(current.Current.ControlType, current.Current.IsOffscreen))
                    {
                        open = true;
                        break;
                    }
                    if (current.Equals(root)) break;
                }
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException
            or COMException or UnauthorizedAccessException)
        {
            // UI Automation is an optional out-of-process provider. A transient provider failure must
            // leave the host usable and the keyboard hook alive.
        }

        _cachedHost = hostHwnd;
        _cachedAt = now;
        _cachedOpen = open;
        return open;
    }

    internal static bool IsVisibleMenu(ControlType controlType, bool isOffscreen) =>
        controlType == ControlType.Menu && !isOffscreen;
}
