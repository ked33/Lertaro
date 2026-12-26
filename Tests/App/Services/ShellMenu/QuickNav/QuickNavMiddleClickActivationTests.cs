using Lertaro.App.Services.ShellMenu.QuickNav;

namespace Lertaro.App.Tests.Services.ShellMenu.QuickNav;

// Middle-click may need to activate Explorer explicitly. Its tracker then publishes the foreground
// window and folder separately, so opening the menu must also wait for the clicked host's context.
[TestClass]
public sealed class QuickNavMiddleClickActivationTests
{
    private static readonly IntPtr Explorer = new(0x11);
    private static readonly IntPtr Console = new(0x22);

    private static QuickNavMiddleClickActivation.Host Host(IntPtr hwnd, string? path) =>
        new(hwnd, "host", "CabinetWClass", IsDesktop: false, path);

    [TestMethod]
    public void RepeatedMiddleClicksOpenDismissAndReopenAfterExplorerRegainsForeground()
    {
        var helper = new IntPtr(0x33);
        Assert.AreEqual(QuickNavMiddleClickActivation.ClickAction.Trigger,
            QuickNavMiddleClickActivation.Route(false, false, Explorer, IntPtr.Zero));
        Assert.AreEqual(QuickNavMiddleClickActivation.ClickAction.Dismiss,
            QuickNavMiddleClickActivation.Route(false, true, helper, helper));
        Assert.AreEqual(QuickNavMiddleClickActivation.ClickAction.Trigger,
            QuickNavMiddleClickActivation.Route(false, false, Explorer, helper));
    }

    [TestMethod]
    public void MiddleClickDeliveredAfterThePopupClosedCannotReopenIt()
    {
        var helper = new IntPtr(0x33);
        Assert.AreEqual(QuickNavMiddleClickActivation.ClickAction.Ignore,
            QuickNavMiddleClickActivation.Route(false, false, helper, helper));
    }

    [TestMethod]
    public void MiddleClickOnMenuItemIsLeftToItsWpfHandler()
    {
        var helper = new IntPtr(0x33);
        Assert.AreEqual(QuickNavMiddleClickActivation.ClickAction.Ignore,
            QuickNavMiddleClickActivation.Route(true, true, helper, helper));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void MiddleClickAtTheOpeningPointDismissesEvenWhenThePopupCoversIt(bool insideApp)
    {
        var helper = new IntPtr(0x33);
        Assert.AreEqual(QuickNavMiddleClickActivation.ClickAction.Dismiss,
            QuickNavMiddleClickActivation.Route(insideApp, true, IntPtr.Zero, helper, atOpeningPoint: true));
    }

    [TestMethod]
    public void ExplorerWaitsOnlyForFileListClasses()
    {
        Assert.IsTrue(QuickNavMiddleClickActivation.ShouldWait(
            new(Explorer, "explorer", "DirectUIHWND")));
        Assert.IsTrue(QuickNavMiddleClickActivation.ShouldWait(
            new(Explorer, "EXPLORER", "SysListView32")));
        Assert.IsFalse(QuickNavMiddleClickActivation.ShouldWait(
            new(Console, "cmd", "ConsoleWindowClass")));
        Assert.IsFalse(QuickNavMiddleClickActivation.ShouldWait(
            new(Explorer, "explorer", "CabinetWClass")));
    }

    [TestMethod]
    public void AnInactiveArkeFileListCanActivateWithoutTakingFocusBackFromAnotherWindow()
    {
        var arke = new IntPtr(0x44);
        var click = new QuickNavMiddleClickActivation.ClickTarget(arke, "ARKE", "ArkeWindow");
        Assert.IsTrue(QuickNavMiddleClickActivation.ShouldActivate(click, "ArkeWindow", true, Console, Console));
        Assert.IsFalse(QuickNavMiddleClickActivation.ShouldActivate(click, "ArkeWindow", false, Console, Console));
        Assert.IsFalse(QuickNavMiddleClickActivation.ShouldActivate(click, "ArkeWindow", true, Console, Explorer));
        Assert.IsFalse(QuickNavMiddleClickActivation.ShouldWait(click with { ProcessName = "other" }));
        Assert.IsFalse(QuickNavMiddleClickActivation.ShouldWait(click with { ClassName = "ArkeWindow.Popup" }));
        var result = QuickNavMiddleClickActivation.Resolve(Host(Console, @"C:\previous"), click,
            () => Host(arke, @"C:\clicked"), _ => Assert.Fail("already activated"));
        Assert.AreEqual(arke, result?.Hwnd);
    }

    [TestMethod]
    [DataRow("DirectUIHWND", 0x22, 0x22, true)]
    [DataRow("SysListView32", 0x33, 0x33, true)]
    [DataRow("DirectUIHWND", 0, 0, true)]
    [DataRow("DirectUIHWND", 0x22, 0, true)]
    [DataRow("DirectUIHWND", 0x22, 0x11, false)]
    [DataRow("DirectUIHWND", 0x11, 0x11, false)]
    [DataRow("DirectUIHWND", 0x22, 0x33, false)]
    [DataRow("DirectUIHWND", 0, 0x33, false)]
    public void ActivationUsesTheClickedExplorerWithoutTakingFocusBackFromANewerWindow(
        string fileListClass, int foregroundAtPress, int foregroundNow, bool expected)
    {
        var actual = QuickNavMiddleClickActivation.ShouldActivate(
            new(Explorer, "EXPLORER", fileListClass), "CabinetWClass", true,
            new IntPtr(foregroundAtPress), new IntPtr(foregroundNow));

        Assert.AreEqual(expected, actual);
    }

    [TestMethod]
    [DataRow(0x11, "notepad", "DirectUIHWND", "CabinetWClass", true)]
    [DataRow(0x11, "explorer", "SysTreeView32", "CabinetWClass", true)]
    [DataRow(0x11, "explorer", "DirectUIHWND", "CabinetWClass", false)]
    [DataRow(0x11, "explorer", "DirectUIHWND", "#32770", true)]
    [DataRow(0x11, "explorer", "SysListView32", "WorkerW", true)]
    [DataRow(0, "explorer", "DirectUIHWND", "CabinetWClass", true)]
    public void ActivationRejectsOtherAppsNavigationPanesDialogsDesktopAndMissingWindows(
        int root, string processName, string childClass, string rootClass, bool isFolderView) => Assert.IsFalse(QuickNavMiddleClickActivation.ShouldActivate(
            new(new IntPtr(root), processName, childClass), rootClass, isFolderView, Console, Console));

    [TestMethod]
    public void ActivatingAnInactiveExplorerStillWaitsForItsFolderToBePublished()
    {
        var click = new QuickNavMiddleClickActivation.ClickTarget(Explorer, "explorer", "DirectUIHWND");
        Assert.IsTrue(QuickNavMiddleClickActivation.ShouldActivate(click, "CabinetWClass", true, Console, Console));
        var waited = 0;

        var result = QuickNavMiddleClickActivation.Resolve(
            Host(Console, @"C:\previous"), click,
            () => Host(Explorer, waited == 0 ? @"C:\previous" : @"C:\clicked"),
            ms => waited += ms);

        Assert.AreEqual(QuickNavMiddleClickActivation.PollMs, waited);
        Assert.AreEqual(Explorer, result?.Hwnd);
        Assert.AreEqual(@"C:\clicked", result?.Path);
    }

    [TestMethod]
    public void AnAlreadyTrackedWindowIsUsedImmediately()
    {
        var reads = 0;
        var result = QuickNavMiddleClickActivation.Resolve(
            Host(Explorer, @"C:\here"),
            new(Explorer, "explorer", "DirectUIHWND"),
            () => { reads++; return Host(Explorer, @"C:\here"); },
            _ => Assert.Fail("nothing to wait for"));

        Assert.AreEqual(0, reads);
        Assert.AreEqual(Explorer, result?.Hwnd);
    }

    [TestMethod]
    public void ReopenedExplorerCanPublishItsFolderAfterTheForegroundEvent()
    {
        var waited = 0;
        var result = QuickNavMiddleClickActivation.Resolve(
            Host(Explorer, null), new(Explorer, "explorer", "DirectUIHWND"),
            () => Host(Explorer, waited == 0 ? null : @"C:\current"),
            ms => waited += ms);

        Assert.AreEqual(QuickNavMiddleClickActivation.PollMs, waited);
        Assert.AreEqual(@"C:\current", result?.Path);
    }

    [TestMethod]
    public void AClickElsewhereDoesNotWait()
    {
        var result = QuickNavMiddleClickActivation.Resolve(
            Host(Console, @"C:\old"),
            new(Explorer, "notepad", "Edit"),
            () => Host(Explorer, @"C:\new"),
            _ => Assert.Fail("another program's click must not be delayed"));

        Assert.AreEqual(Console, result?.Hwnd);
    }

    [TestMethod]
    public void ItWaitsUntilTheClickedExplorerPublishesItsOwnPath()
    {
        var reads = 0;
        var waited = 0;
        var result = QuickNavMiddleClickActivation.Resolve(
            Host(Console, @"C:\old"),
            new(Explorer, "explorer", "DirectUIHWND"),
            () =>
            {
                reads++;
                return reads < 3 ? Host(Console, @"C:\old") : Host(Explorer, @"C:\clicked");
            },
            ms => waited += ms,
            waitMs: 400,
            pollMs: 15);

        Assert.AreEqual(@"C:\clicked", result?.Path);
        Assert.AreEqual(30, waited);
    }

    [TestMethod]
    public void AnActivationThatHasNotPublishedAPathYetKeepsWaiting()
    {
        var reads = 0;
        var result = QuickNavMiddleClickActivation.Resolve(
            Host(Console, @"C:\old"),
            new(Explorer, "explorer", "SysListView32"),
            () =>
            {
                reads++;
                return reads == 1 ? Host(Explorer, null) : Host(Explorer, @"C:\clicked");
            },
            _ => { },
            waitMs: 400,
            pollMs: 15);

        Assert.AreEqual(@"C:\clicked", result?.Path);
    }

    [TestMethod]
    public void ASameFolderSwitchOpensOnceTheWaitIsSpent()
    {
        var result = QuickNavMiddleClickActivation.Resolve(
            Host(Console, @"C:\shared"),
            new(Explorer, "explorer", "DirectUIHWND"),
            () => Host(Explorer, @"C:\shared"),
            _ => { },
            waitMs: 30,
            pollMs: 15);

        Assert.AreEqual(Explorer, result?.Hwnd);
        Assert.AreEqual(@"C:\shared", result?.Path);
    }

    [TestMethod]
    public void AClickThatNeverActivatesExplorerOpensNothing()
    {
        var result = QuickNavMiddleClickActivation.Resolve(
            Host(Console, @"C:\old"),
            new(Explorer, "explorer", "DirectUIHWND"),
            () => Host(Console, @"C:\old"),
            _ => { },
            waitMs: 30,
            pollMs: 15);

        Assert.IsNull(result);
    }
}
