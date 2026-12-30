using Lertaro.Core.Hook;
using Lertaro.Core.Hook.InlineSearch;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;
using System.Windows.Automation;

namespace Lertaro.Core.Tests.Hook.InlineSearch;

[TestClass]
[DoNotParallelize]
public sealed class KeyboardHookServiceInlineSearchExtensionsTests
{
    [TestInitialize]
    public void Initialize() => UserSettings.ForceReload();

    [TestCleanup]
    public void Cleanup() => UserSettings.ForceReload();

    [TestMethod]
    [DataRow(0x10u)]
    [DataRow(0x12u)]
    public void HandleInlineSearchKeys_InjectedText_RemainsWithHost(uint flags)
    {
        using var service = new KeyboardHookService(new ExplorerTracker()) { IsInlineSearchVisible = true };
        var characters = 0;
        service.OnCharacterTyped += _ => characters++;

        Assert.IsFalse(service.HandleInlineSearchKeys(0x41,
            new KeyboardNativeMethods.KBDLLHOOKSTRUCT { vkCode = 0x41, flags = flags }, IntPtr.Zero));
        Assert.AreEqual(0, characters);
    }

    [TestMethod]
    [DataRow(0x41)]
    [DataRow(0x31)]
    [DataRow(0x61)]
    [DataRow(KeyboardNativeMethods.VK_PROCESSKEY)]
    public void HandleInlineSearchKeys_QuickNavigationBypassesHostUntilClosed(int key)
    {
        using var tracker = new ExplorerTracker();
        var adapter = new FileManager();
        tracker.SetActiveInlineAdapterDirectly(adapter, IntPtr.Zero);
        var active = true;
        using var service = new KeyboardHookService(tracker) { SuppressInlineSearch = () => active };
        var characters = 0;
        service.OnCharacterTyped += _ => characters++;
        var input = new KeyboardNativeMethods.KBDLLHOOKSTRUCT { vkCode = (uint)key };

        Assert.IsFalse(service.HandleInlineSearchKeys(key, input, IntPtr.Zero));
        Assert.AreEqual(0, adapter.Probes);
        Assert.AreEqual(0, characters);

        active = false;
        Assert.IsTrue(service.HandleInlineSearchKeys(key, input, IntPtr.Zero));
        Assert.AreEqual(1, adapter.Probes);
        Assert.AreEqual(1, characters);
    }

    [TestMethod]
    public void HandleInlineSearchKeys_QuickNavigationOpensDuringHostProbe()
    {
        using var tracker = new ExplorerTracker();
        var active = false;
        tracker.SetActiveInlineAdapterDirectly(new FileManager(() => active = true), IntPtr.Zero);
        using var service = new KeyboardHookService(tracker) { SuppressInlineSearch = () => active };
        var characters = 0;
        service.OnCharacterTyped += _ => characters++;

        Assert.IsFalse(service.HandleInlineSearchKeys(0x41, new() { vkCode = 0x41 }, IntPtr.Zero));
        Assert.IsTrue(active);
        Assert.AreEqual(0, characters);
    }

    [TestMethod]
    [DataRow(0x41)]
    [DataRow(KeyboardNativeMethods.VK_PROCESSKEY)]
    [DataRow(KeyboardNativeMethods.VK_BACK)]
    [DataRow(KeyboardNativeMethods.VK_ESCAPE)]
    [DataRow(KeyboardNativeMethods.VK_RETURN)]
    [DataRow(KeyboardNativeMethods.VK_DOWN)]
    public void HandleInlineSearchKeys_QuickNavigationKeepsKeysEvenWhenInlineCardIsForwarding(int key)
    {
        using var tracker = new ExplorerTracker();
        using var service = new KeyboardHookService(tracker)
        {
            SuppressInlineSearch = static () => true,
            IsInlineSearchVisible = true
        };

        Assert.IsFalse(service.HandleInlineSearchKeys(key, new() { vkCode = (uint)key }, IntPtr.Zero));
    }

    private sealed class FileManager(Action? onProbe = null) : IInlineSearchAdapter
    {
        public int Probes { get; private set; }
        public bool IsFileExplorer => true;
        public bool CanHandle(nint hwnd, string className, string processName) => true;
        public bool CanTrigger(nint focusedHwnd, string className)
        {
            Probes++;
            onProbe?.Invoke();
            return true;
        }
        public string? GetSearchScope(nint hwnd) => null;
        public bool ExecuteItem(nint hwnd, string path, string searchInput) => false;
        public bool GetDockBounds(nint hwnd, out AdapterRect rect) { rect = default; return false; }
        public bool CanEnterActionsMode(nint hwnd) => false;
    }

    [TestMethod]
    public void UiaContextMenuDetector_OnlyVisibleMenusAreContextMenus()
    {
        Assert.IsTrue(UiaContextMenuDetector.IsVisibleMenu(ControlType.Menu, isOffscreen: false));
        Assert.IsFalse(UiaContextMenuDetector.IsVisibleMenu(ControlType.Menu, isOffscreen: true));
        Assert.IsFalse(UiaContextMenuDetector.IsVisibleMenu(ControlType.List, isOffscreen: false));
    }
}
