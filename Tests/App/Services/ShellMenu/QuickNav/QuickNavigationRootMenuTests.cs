using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Lertaro.App.Services.ShellMenu.QuickNav;
using Lertaro.PluginSdk.Abstractions;
using Lertaro.PluginSdk.Abstractions.Plugins;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;

namespace Lertaro.App.Tests.Services.ShellMenu.QuickNav;

[TestClass]
public sealed class QuickNavigationRootMenuTests
{
    private sealed class Provider : IQuickNavigationProvider
    {
        public string GroupName => "Folders";
        public bool ShowGroupHeader => false;
        public bool CanProvide(ISearchResult result) => true;
        public IEnumerable<DynamicMenuItem> GetMenuItems(ISearchResult result, IntPtr hMenu) => [];
        public void ExecuteCommand(ISearchResult result, uint commandId, IntPtr ownerHwnd) { }
        public void ClearSession() { }
    }

    private static void Populate(QuickNavigationSurface menu, params DynamicMenuItem[] items) =>
        QuickNavigationRootMenu.Populate(menu, new(), default, [new(new Provider(), items)], () => true);

    [StaTestMethod]
    public void Reuse_DropsSessionDelegatesAndRebindsLabelShortcutAndEnabledState()
    {
        var menu = new QuickNavigationSurface { Tag = new System.Drawing.Point(40, 80) };
        Populate(menu, new DynamicMenuItem { Text = "First", ShortcutHint = "F", IsDisabled = true });
        var row = (MenuItem)menu.Items[0];
        var binding = (QuickNavigationRow)row.DataContext;
        Assert.AreEqual("F", AutomationProperties.GetAcceleratorKey(row));
        Assert.IsFalse(row.IsEnabled);
        Assert.IsTrue(QuickNavigationRootMenu.TryReset(menu));
        Assert.IsNull(menu.Tag);
        Assert.IsNull(binding.Execute);
        Assert.IsNull(binding.OpenFolder);
        Assert.IsNull(binding.KeyDown);
        Assert.AreEqual("", AutomationProperties.GetAcceleratorKey(row));
        Populate(menu, new DynamicMenuItem { Text = "Second", ShortcutHint = "S" });
        Assert.AreSame(row, menu.Items[0]);
        Assert.AreEqual("Second (S)", ((TextBlock)row.Header).Text);
        Assert.IsTrue(row.IsEnabled && row.Focusable);
        Assert.IsFalse(QuickNavigationMenuKeyHandler.TryInvokeShortcut(menu, Key.F, ModifierKeys.None, false));
        Assert.IsTrue(QuickNavigationMenuKeyHandler.TryInvokeShortcut(menu, Key.S, ModifierKeys.None, false));
    }

    [StaTestMethod]
    public void Reuse_MiddleReleaseCannotExecuteTheNewBindingAfterAnOldPress()
    {
        var menu = new QuickNavigationSurface();
        Populate(menu, new DynamicMenuItem { Text = "Old" });
        var row = (MenuItem)menu.Items[0];
        row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Middle)
            { RoutedEvent = UIElement.PreviewMouseDownEvent });
        Assert.IsTrue(QuickNavigationRootMenu.TryReset(menu));
        Populate(menu, new DynamicMenuItem { Text = "New" });
        Assert.AreSame(row, menu.Items[0]);
        ((QuickNavigationRow)row.DataContext).OpenFolder = () => Assert.Fail("Stale middle press");
        row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 1, MouseButton.Middle)
            { RoutedEvent = UIElement.PreviewMouseUpEvent });
    }

    [StaTestMethod]
    public void Reuse_ChangedShapeReplacesFolderAndRemovesExtraRows()
    {
        var menu = new QuickNavigationSurface();
        Populate(menu, new() { Text = "Folder", HasSubMenu = true, SubMenuHandle = 1 },
            new() { IsSeparator = true }, new() { Text = "Command" });
        var folder = (MenuItem)menu.Items[0];
        Assert.IsTrue(folder.HasItems);
        Assert.IsTrue(QuickNavigationRootMenu.TryReset(menu));
        Assert.IsNull(((QuickNavigationRow)folder.DataContext).LoadChildren);
        Populate(menu, new DynamicMenuItem { Text = "New command" });
        Assert.AreEqual(1, menu.Items.Count);
        Assert.AreNotSame(folder, menu.Items[0]);
        Assert.IsFalse(((MenuItem)menu.Items[0]).HasItems);
        Assert.IsTrue(QuickNavigationRootMenu.TryReset(menu));
        Populate(menu);
        Assert.AreEqual(0, menu.Items.Count);
    }

    [StaTestMethod]
    public void Reuse_PinnedEntryAndSeparatorPrecedeExistingRows()
    {
        var menu = new QuickNavigationSurface();
        Populate(menu, new DynamicMenuItem { Text = "First" });
        Assert.IsTrue(QuickNavigationRootMenu.TryReset(menu));
        Populate(menu, new() { Text = "First" }, new() { Text = "Hover", IsPinnedToTop = true });
        Assert.AreEqual("Hover", ((TextBlock)((MenuItem)menu.Items[0]).Header).Text);
        Assert.AreEqual(Visibility.Visible, ((Separator)menu.Items[1]).Visibility);
        Assert.AreEqual("First", ((TextBlock)((MenuItem)menu.Items[2]).Header).Text);
    }

    [StaTestMethod]
    [DataRow("loading")]
    [DataRow("loaded")]
    public void Reset_DiscardsVisitedBranchAndKeepsUntouchedSibling(string state)
    {
        var menu = new QuickNavigationSurface();
        Populate(menu, new() { Text = "First", HasSubMenu = true, SubMenuHandle = 1 },
            new() { Text = "Second", HasSubMenu = true, SubMenuHandle = 2 });
        var first = (MenuItem)menu.Items[0];
        var second = (MenuItem)menu.Items[1];
        second.Tag = state;

        Assert.IsTrue(QuickNavigationRootMenu.TryReset(menu));
        Assert.AreEqual(1, menu.Items.Count);
        Assert.AreSame(first, menu.Items[0]);
        Assert.IsNull(second.Parent);
        Populate(menu, new() { Text = "Next", HasSubMenu = true, SubMenuHandle = 3 },
            new() { Text = "Another", HasSubMenu = true, SubMenuHandle = 4 });
        Assert.AreSame(first, menu.Items[0]);
        Assert.AreNotSame(second, menu.Items[1]);
        Assert.IsNull(((MenuItem)menu.Items[1]).Tag);
    }

    [StaTestMethod]
    public void Reset_SkipsOversizedMenus()
    {
        var menu = new QuickNavigationSurface();
        for (var i = 0; i < 33; i++) menu.Items.Add(new MenuItem());
        Assert.IsFalse(QuickNavigationRootMenu.TryReset(menu));
    }

    [StaTestMethod]
    public void LongTitle_DefersMarqueeUntilTheRowIsHovered()
    {
        var menu = new QuickNavigationSurface();
        Populate(menu, new DynamicMenuItem { Text = new string('W', 100) });
        var row = (MenuItem)menu.Items[0];
        var title = (TextBlock)row.Header;
        title.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        title.Arrange(new Rect(title.DesiredSize));
        title.UpdateLayout();
        Assert.AreSame(title, row.Header);
        row.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseEnterEvent });
        Assert.IsInstanceOfType<ScrollViewer>(row.Header);
        Assert.AreEqual(220, ((ScrollViewer)row.Header).MaxWidth);
    }
}
