using Lertaro.Core.Hook.InlineSearch;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;

namespace Lertaro.Core.Tests.Hook.InlineSearch;

[TestClass]
public sealed class MouseHookServiceTests
{
    [TestMethod]
    [DataRow(true, false, true, true)]
    [DataRow(true, false, false, false)]
    [DataRow(false, false, true, false)]
    [DataRow(true, true, true, false)]
    public void MiddleClickOnlyConsumesTheConfirmedQuickNavGesture(bool enabled, bool suppressed, bool listHit, bool consumed)
    {
        using var service = new MouseHookService
        {
            MiddleClickEnabled = () => enabled,
            SuppressQuickNavTrigger = () => suppressed
        };
        var probes = 0;
        var notifications = 0;
        service.OnMouseMiddleClick += (x, y, foreground, click) =>
        {
            Assert.AreEqual((-50, 21, (nint)7), (x, y, foreground));
            Assert.AreEqual(consumed ? 42L : 0L, click.ArkeWindow);
            Assert.AreEqual(consumed ? 8u : 0u, click.ArkeProcess);
            Assert.IsGreaterThanOrEqualTo(click.Started, click.Tested);
            notifications++;
        };

        Assert.AreEqual(consumed, service.MiddleDown(-50, 21, 7, (x, y) =>
        {
            probes++;
            return listHit && x == -50 && y == 21 ? ((nint)42, 8u) : default;
        }));
        Assert.AreEqual(consumed, service.MiddleUp());
        Assert.IsFalse(service.MiddleUp());
        Assert.AreEqual(enabled && !suppressed ? 1 : 0, probes);
        Assert.AreEqual(suppressed ? 0 : 1, notifications);
    }

    [TestMethod]
    public void DisconnectDuringHitTestLeavesBothEdgesWithTheHost()
    {
        var connected = true;
        using var service = new MouseHookService { MiddleClickEnabled = () => connected };
        service.OnMouseMiddleClick += (_, _, _, click) => Assert.AreEqual(0L, click.ArkeWindow);
        Assert.IsFalse(service.MiddleDown(1, 2, 7, (_, _) =>
        {
            connected = false;
            return (1, 42u);
        }));
        Assert.IsFalse(service.MiddleUp());
    }

    [TestMethod]
    public void AStoppedHookOrNewPressCannotConsumeAnUnrelatedRelease()
    {
        using var service = new MouseHookService { MiddleClickEnabled = () => true };
        Assert.IsFalse(service.MiddleDown(1, 2, 7, (_, _) => (1, 42u)));
        service.OnMouseMiddleClick += (_, _, _, _) => { };
        Assert.IsTrue(service.MiddleDown(1, 2, 7, (_, _) => (1, 42u)));
        Assert.IsFalse(service.MiddleDown(9, 8, 7, (_, _) => default));
        Assert.IsFalse(service.MiddleUp());
        Assert.IsTrue(service.MiddleDown(1, 2, 7, (_, _) => (1, 42u)));
        service.Stop();
        Assert.IsFalse(service.MiddleUp());
    }

    [TestMethod]
    public void ArkeRequiresAnEnabledFileManagerAndItsPointCheckEvenWithInlineSearchOff()
    {
        var adapter = new FileManager();
        Assert.IsTrue(MouseHookService.AcceptsArkeClick([adapter], 1, "ArkeWindow", "ARKE", -50, 21));
        Assert.IsFalse(MouseHookService.AcceptsArkeClick([adapter], 1, "ArkeWindow", "arke", 0, 21));
        Assert.IsFalse(MouseHookService.AcceptsArkeClick([adapter], 1, "ArkeWindow", "other", -50, 21));
        Assert.IsFalse(MouseHookService.AcceptsArkeClick([adapter], 1, "Popup", "arke", -50, 21));
        Assert.IsFalse(MouseHookService.AcceptsArkeClick([], 1, "ArkeWindow", "arke", -50, 21));
    }

    private sealed class FileManager : IInlineSearchAdapter
    {
        public bool IsFileExplorer => true;
        public bool CanRecognizeHost(nint hwnd, string className, string processName) => hwnd == 1 && className == "ArkeWindow";
        public bool CanShowQuickNav(nint hwnd, string className, int screenX, int screenY) => screenX == -50 && screenY == 21;
        public bool CanHandle(nint hwnd, string className, string processName) => false;
        public bool CanTrigger(nint focusedHwnd, string className) => false;
        public string? GetSearchScope(nint hwnd) => null;
        public bool ExecuteItem(nint hwnd, string path, string searchInput) => false;
        public bool GetDockBounds(nint hwnd, out AdapterRect rect) { rect = default; return false; }
        public bool CanEnterActionsMode(nint hwnd) => false;
    }

    [TestMethod]
    [DataRow(0x0200, 0)]
    [DataRow(0x0201, 1)]
    [DataRow(0x0202, 1)]
    [DataRow(0x0204, 1)]
    [DataRow(0x0207, 1)]
    [DataRow(0x020A, 1)]
    [DataRow(0x020B, 1)]
    [DataRow(0x020C, 1)]
    [DataRow(0x020E, 1)]
    public void NotifyButtonOrWheel_OnlyActionsCancelKeyboardGesture(int message, int expected)
    {
        using var service = new MouseHookService();
        var cancellations = 0;
        service.OnMouseButtonOrWheel += () => cancellations++;
        service.NotifyButtonOrWheel(message);
        Assert.AreEqual(expected, cancellations);
    }
}
