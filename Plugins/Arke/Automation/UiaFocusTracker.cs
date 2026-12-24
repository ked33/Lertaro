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
            var focused = AutomationElement.FocusedElement;
            var controlType = focused?.Current.ControlType;
            _lastResult = controlType == ControlType.Edit || controlType == ControlType.Document;
        }
        catch
        {
            _lastResult = false;
        }

        return _lastResult;
    }
}
