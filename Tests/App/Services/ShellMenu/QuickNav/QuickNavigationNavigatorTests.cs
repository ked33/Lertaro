using Lertaro.App.Services.ShellMenu.QuickNav;
using Lertaro.Core;
using Lertaro.PluginSdk.Abstractions.Plugins;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;
using Lertaro.PluginSdk.Helpers;

namespace Lertaro.App.Tests.Services.ShellMenu.QuickNav;

[TestClass]
public sealed class QuickNavigationNavigatorTests
{
    private sealed class TabAdapter : IQuickNavigationTabAdapter
    {
        public List<(IntPtr Window, string Path, bool Directory, bool NewTab)> Opens { get; } = [];
        public bool OpenQuickNavItem(IntPtr hwnd, string path, bool isDirectory, bool newTab)
        {
            Opens.Add((hwnd, path, isDirectory, newTab));
            return true;
        }
        public bool CanHandle(IntPtr hwnd, string className, string processName) => false;
        public bool CanTrigger(IntPtr focusedHwnd, string className) => false;
        public string? GetSearchScope(IntPtr hwnd) => null;
        public bool ExecuteItem(IntPtr hwnd, string path, string searchInput) => false;
        public bool GetDockBounds(IntPtr hwnd, out AdapterRect rect) { rect = default; return false; }
        public bool CanEnterActionsMode(IntPtr hwnd) => false;
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void TabAction_UsesCapturedWindowEvenWithInlineSearchDisabled(bool directory, bool newTab)
    {
        var adapter = new TabAdapter();
        var trigger = new QuickNavTriggerContext(IntPtr.Zero, new IntPtr(42), null, false, adapter);
        var item = new DynamicMenuItem { HasSubMenu = directory };
        var path = directory ? @"%SystemRoot%\Temp" : @"D:\Work\report.pdf";

        var action = QuickNavigationNavigator.GetTabAction(trigger, item, path, true, newTab);
        Assert.IsNotNull(action);
        Assert.IsEmpty(adapter.Opens);
        action();

        var opened = Assert.ContainsSingle(adapter.Opens);
        Assert.AreEqual((trigger.ActiveHwnd, Environment.ExpandEnvironmentVariables(path), directory, newTab), opened);
    }

    [TestMethod]
    public void TabAction_DoesNotHandleFiles()
    {
        var adapter = new TabAdapter();
        var trigger = new QuickNavTriggerContext(IntPtr.Zero, new IntPtr(42), null, false, adapter);
        var item = new DynamicMenuItem { HasSubMenu = false };

        Assert.IsNull(QuickNavigationNavigator.GetTabAction(trigger, item, @"D:\Work\report.pdf", true, false));
        Assert.IsNull(QuickNavigationNavigator.GetTabAction(trigger, item, @"D:\Work\report.pdf", true, true));
    }

    [TestMethod]
    public void TabAction_LeavesOtherTriggersAndNonNavigationItemsAlone()
    {
        var adapter = new TabAdapter();
        var trigger = new QuickNavTriggerContext(IntPtr.Zero, new IntPtr(42), adapter, false, adapter);
        var folder = new DynamicMenuItem { HasSubMenu = true };
        const string path = @"D:\Work";
        Assert.IsNull(QuickNavigationNavigator.GetTabAction(trigger with { TabAdapter = null }, folder, path, true, true));
        Assert.IsNull(QuickNavigationNavigator.GetTabAction(trigger with { DialogHwnd = new IntPtr(1) }, folder, path, true, true));
        Assert.IsNull(QuickNavigationNavigator.GetTabAction(trigger, folder, path, false, true));
        Assert.IsNull(QuickNavigationNavigator.GetTabAction(trigger, folder, "https://example.com", true, true));
        Assert.IsNull(QuickNavigationNavigator.GetTabAction(trigger, folder, "shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}", true, true));
        Assert.IsNull(QuickNavigationNavigator.GetTabAction(trigger, new() { OnExecute = () => { } }, path, true, true));
        Assert.IsNull(QuickNavigationNavigator.GetTabAction(trigger, new() { IsActionable = false }, path, true, false));
        Assert.IsNull(QuickNavigationNavigator.GetTabAction(trigger, new() { IsDisabled = true }, path, true, true));
    }

    [TestMethod]
    public void ResolveNavigationPath_PreservesVirtualShellContainer()
    {
        const string path = "shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}";

        Assert.AreEqual(path, QuickNavigationNavigator.ResolveNavigationPath(path));
    }

    [TestMethod]
    public void ResolveNavigationPath_ResolvesPhysicalShellFolder()
    {
        var path = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

        Assert.IsFalse(UserPathResolver.IsVirtualPath(QuickNavigationNavigator.ResolveNavigationPath("shell:Desktop")));
        Assert.AreEqual(path, QuickNavigationNavigator.ResolveNavigationPath("shell:Desktop"), ignoreCase: true);
    }

    [TestMethod]
    public void FolderBelongsToExplorerTabRoute_OnlySpeaksForExplorerOwnWindows()
    {
        var tabs = new DefaultFileManagerSetting { OpenFoldersInNewExplorerTabs = true };

        Assert.IsTrue(QuickNavigationNavigator.FolderBelongsToExplorerTabRoute(true, false, true, tabs));

        // A file, a virtual item and a third-party manager's window all keep navigating in place: the
        // option is about Explorer's tabs, and none of those has one to open.
        Assert.IsFalse(QuickNavigationNavigator.FolderBelongsToExplorerTabRoute(false, false, true, tabs));
        Assert.IsFalse(QuickNavigationNavigator.FolderBelongsToExplorerTabRoute(true, true, true, tabs));
        Assert.IsFalse(QuickNavigationNavigator.FolderBelongsToExplorerTabRoute(true, false, false, tabs));

        // Off is off, and a configured replacement file manager owns folder opens -- the same gate
        // FileExecutor applies before it asks for a tab, so a folder cannot end up in neither route.
        Assert.IsFalse(QuickNavigationNavigator.FolderBelongsToExplorerTabRoute(true, false, true, new DefaultFileManagerSetting()));
        Assert.IsFalse(QuickNavigationNavigator.FolderBelongsToExplorerTabRoute(true, false, true,
            new DefaultFileManagerSetting { OpenFoldersInNewExplorerTabs = true, Enabled = true, Path = @"D:\Files.exe" }));
        Assert.IsTrue(QuickNavigationNavigator.FolderBelongsToExplorerTabRoute(true, false, true,
            new DefaultFileManagerSetting { OpenFoldersInNewExplorerTabs = true, Enabled = true }));
    }
}
