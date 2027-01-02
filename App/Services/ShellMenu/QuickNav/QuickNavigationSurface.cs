using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Lertaro.App.Services.ShellMenu.QuickNav;

// MenuBase keeps the rows in submenu mode (hover and arrow navigation) while the
// root lives in a reusable window. ContextMenu creates a fresh Popup HWND per open.
internal sealed class QuickNavigationSurface : MenuBase
{
    private FolderHover? _folders;
    internal FolderHover Folders => _folders ??= new();
    internal event RoutedEventHandler? Opened;
    internal bool HasPendingOpenHandlers => Opened != null;
    internal event RoutedEventHandler? Closed;

    // Populated at the actual press, after a parked root may already have been laid out.
    internal QuickNavTriggerContext Trigger { get; set; }

    internal QuickNavigationSurface()
    {
        Focusable = true;
        MouseMove += (_, _) => _folders?.TrackPointer();
        FocusVisualStyle = null;
        KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
    }

    internal bool IsOpen
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (value)
            {
                Focus();
                Opened?.Invoke(this, new());
            }
            else
            {
                _folders?.Cancel();
                _folders = null;
                foreach (var row in Items.OfType<System.Windows.Controls.MenuItem>())
                    if (row.IsSubmenuOpen) row.IsSubmenuOpen = false;
                if (IsMouseCaptureWithin) System.Windows.Input.Mouse.Capture(null);
                if (IsKeyboardFocusWithin) Keyboard.ClearFocus();
                FocusManager.SetFocusedElement(this, null);
                Closed?.Invoke(this, new());
            }
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new MenuPeer(this);

    private sealed class MenuPeer(QuickNavigationSurface owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Menu;
        protected override string GetClassNameCore() => "Menu";
    }
}
