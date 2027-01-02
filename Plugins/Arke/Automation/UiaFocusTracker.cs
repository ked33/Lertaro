using System.Windows.Automation;

namespace Lertaro.Plugins.Arke.Automation;

/// <summary>
/// Checks whether Arke's currently focused UI element is an editable text input (address bar,
/// filter/search box, inline rename, password prompt, or settings field). Arke renders inside a
/// single GPUI HWND and exposes its text inputs via AccessKit as UI Automation Edit controls.
///
/// Throttled because CanTrigger runs on every keystroke inside the low-level keyboard hook.
/// </summary>
internal static class UiaFocusTracker
{
    private static readonly TimeSpan Throttle = TimeSpan.FromMilliseconds(250);
    private static DateTime _lastCheckUtc = DateTime.MinValue;
    private static bool _lastResult;

    internal static bool IsFocusedElementEditable()
    {
        var now = DateTime.UtcNow;
        if (now - _lastCheckUtc < Throttle)
            return _lastResult;

        _lastCheckUtc = now;
        try
        {
            // AccessKit is out of process. Fetch the control type with the focus snapshot
            // instead of asking the remote element for it in a second call.
            var request = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
            request.Add(AutomationElement.ControlTypeProperty);
            using var scope = request.Activate();
            var controlType = AutomationElement.FocusedElement?.Cached.ControlType;
            _lastResult = controlType == ControlType.Edit || controlType == ControlType.Document;
        }
        catch
        {
            _lastResult = false;
        }

        return _lastResult;
    }

    internal static bool IsFileListPoint(int screenX, int screenY)
    {
        try
        {
            // Fetch the control type with each node, including raw AccessKit ancestors.
            var request = new CacheRequest { TreeFilter = System.Windows.Automation.Automation.RawViewCondition };
            request.Add(AutomationElement.ControlTypeProperty);
            using var scope = request.Activate();
            var element = AutomationElement.FromPoint(new System.Windows.Point(screenX, screenY));
            for (var current = element; current != null;
                 current = TreeWalker.RawViewWalker.GetParent(current, request))
            {
                if (IsFileListControlType(current.Cached.ControlType)) return true;
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException
            or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            return false;
        }

        return false;
    }

    internal static bool IsFileListControlType(ControlType controlType) => controlType == ControlType.List;
}
