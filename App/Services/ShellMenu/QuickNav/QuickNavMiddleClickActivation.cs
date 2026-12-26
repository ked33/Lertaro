namespace Lertaro.App.Services.ShellMenu.QuickNav;

// Explorer may not activate on middle click, and the hook consumes Arke's press. Activate the host if
// the original foreground is still current, then wait for the tracker to publish that host's folder.
// Both activation and waiting stay off the hook callback, which must remain non-blocking.
internal static class QuickNavMiddleClickActivation
{
    // Long enough for the foreground event to be mirrored across the hook pipe. A same-folder switch
    // spends the whole budget, because the new window's path is then indistinguishable from the old
    // one's until the budget ends; the menu still opens for that folder.
    internal const int WaitMs = 400;
    internal const int PollMs = 15;

    internal readonly record struct ClickTarget(IntPtr Root, string ProcessName, string ClassName)
    {
        internal bool IsArke => ProcessName.Equals("arke", StringComparison.OrdinalIgnoreCase)
            && ClassName.Equals("ArkeWindow", StringComparison.OrdinalIgnoreCase);
    }

    internal readonly record struct Host(IntPtr Hwnd, string Process, string ClassName, bool IsDesktop, string? Path);

    internal enum ClickAction { Ignore, Dismiss, Trigger }

    internal static ClickAction Route(bool insideApp, bool menuIsOpen, IntPtr foregroundAtPress, IntPtr helper,
        bool atOpeningPoint = false)
    {
        if (menuIsOpen && atOpeningPoint) return ClickAction.Dismiss;
        if (insideApp) return ClickAction.Ignore; // Menu rows handle their own middle-button release.
        if (menuIsOpen) return ClickAction.Dismiss;
        // Deactivation may close the popup before its hook message reaches the UI dispatcher.
        if (helper != IntPtr.Zero && foregroundAtPress == helper) return ClickAction.Ignore;
        return ClickAction.Trigger;
    }

    internal static bool ShouldWait(ClickTarget click) =>
        click.Root != IntPtr.Zero
        && (click.IsArke || click.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)
            && IsFileListClass(click.ClassName));

    internal static bool IsFileListClass(string className) =>
        className.Equals("DirectUIHWND", StringComparison.OrdinalIgnoreCase)
        || className.Equals("SysListView32", StringComparison.OrdinalIgnoreCase);

    internal static bool ShouldActivate(ClickTarget click, string rootClass, bool isFolderView,
        IntPtr foregroundAtPress, IntPtr foregroundNow) =>
        ShouldWait(click) && isFolderView
        && rootClass.Equals(click.IsArke ? "ArkeWindow" : "CabinetWClass", StringComparison.OrdinalIgnoreCase)
        && foregroundNow != click.Root && (foregroundNow == foregroundAtPress || foregroundNow == IntPtr.Zero);

    // Null when the clicked host never became the tracked window: the menu stays closed.
    internal static Host? Resolve(Host before, ClickTarget click, Func<Host> read, Action<int> wait, int waitMs = WaitMs, int pollMs = PollMs)
    {
        if (!ShouldWait(click) || (before.Hwnd == click.Root && !string.IsNullOrEmpty(before.Path)))
            return before;

        var waited = 0;
        while (true)
        {
            var now = read();
            if (now.Hwnd == click.Root && PathSettled(before, now))
                return now;
            if (waited >= waitMs)
                return now.Hwnd == click.Root ? now : null;
            wait(pollMs);
            waited += pollMs;
        }
    }

    // The activation event publishes the hwnd before the folder. A path still empty, or still the
    // previous window's, is that in-between read.
    private static bool PathSettled(Host before, Host now) =>
        !string.IsNullOrEmpty(now.Path) && (before.Hwnd == now.Hwnd || now.Path != before.Path);
}
