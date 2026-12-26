using Lertaro.App.Services.ShellMenu.ActionFlyout;

namespace Lertaro.App.Tests.Services.ShellMenu.ActionFlyout;

[TestClass]
public sealed class MenuHelperWindowTests
{
    [TestMethod]
    [DataRow(-1000, 120, 320, 400, -1000, 120)]
    [DataRow(-10, 990, 320, 400, -320, 600)]
    [DataRow(-2010, 0, 320, 400, -1920, 40)]
    [DataRow(-200, 100, 2100, 1200, -1920, 40)]
    public void Fit_ClampsToTheClickedMonitorsWorkArea(int x, int y, int width, int height, int left, int top)
    {
        var area = new System.Drawing.Rectangle(-1920, 40, 1920, 960);
        Assert.AreEqual(new System.Drawing.Point(left, top), MenuHelperWindow.Fit(new(x, y), area, width, height));
    }

    [TestMethod]
    [DataRow(2)]
    [DataRow(0)]
    public void DismissalReturnsForegroundToTheWindowThatOpenedTheMenu(int foreground)
    {
        IntPtr explorer = 1, helper = 2, restored = IntPtr.Zero;
        MenuHelperWindow.RelinquishForeground(helper, foreground, explorer, hwnd =>
        {
            restored = hwnd;
            return true;
        }, () => Assert.Fail("The reusable helper can stay parked after restoring Explorer."));

        Assert.AreEqual(explorer, restored);
    }

    [TestMethod]
    public void DismissalPreservesTheWindowTheUserSwitchedTo()
    {
        MenuHelperWindow.RelinquishForeground(2, 3, 1,
            _ => throw new AssertFailedException("Another window already owns foreground."),
            () => Assert.Fail("The helper already lost activation."));
    }

    [TestMethod]
    [DataRow(0, false)]
    [DataRow(2, false)]
    [DataRow(1, true)]
    public void UnavailableTargetHidesTheForegroundHelper(int target, bool expectAttempt)
    {
        var attempted = false;
        var hidden = false;
        MenuHelperWindow.RelinquishForeground(2, 2, target, _ =>
        {
            attempted = true;
            return false;
        }, () => hidden = true);

        Assert.AreEqual(expectAttempt, attempted);
        Assert.IsTrue(hidden);
    }
}
