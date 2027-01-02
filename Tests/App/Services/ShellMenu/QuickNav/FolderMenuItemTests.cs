using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Lertaro.App.Services.ShellMenu.QuickNav;
using Lertaro.PluginSdk.Abstractions.Plugins;
using Lertaro.PluginSdk.Helpers;

namespace Lertaro.App.Tests.Services.ShellMenu.QuickNav;

[TestClass]
[DoNotParallelize]
public sealed class FolderMenuItemTests
{
    [TestMethod]
    [DataRow(@"C:\folder", true)]
    [DataRow(@"\\server\share\folder", true)]
    [DataRow("foldercascader://history", false)]
    [DataRow("shell:Downloads", false)]
    [DataRow("::{virtual}", false)]
    [DataRow("relative", false)]
    public void CanBrowse_RequiresAnExplicitPhysicalTarget(string path, bool expected)
    {
        var item = new DynamicMenuItem { HasSubMenu = true, BrowseDirectory = path };
        Assert.AreEqual(expected, FolderMenuItem.CanBrowse(item));
        item.IsActionable = false;
        Assert.IsFalse(FolderMenuItem.CanBrowse(item));
        item.IsActionable = true;
        item.OnExecute = () => { };
        Assert.IsFalse(FolderMenuItem.CanBrowse(item));
    }

    [StaTestMethod]
    public void EmptyAndRetryRowsRemainDistinct()
    {
        var parent = new FolderMenuItem(new());
        parent.Bind(@"C:\folder", true);
        Assert.IsTrue(parent.HasItems);
        Assert.AreEqual(0, parent.RealizedCount);
        parent.ShowRows(null);
        Assert.IsTrue(((MenuItem)parent.Items[0]).IsEnabled);
        parent.ShowRows([]);
        Assert.IsFalse(((MenuItem)parent.Items[0]).IsEnabled);
        parent.Bind(@"C:\file", false);
        Assert.IsFalse(parent.HasItems);
    }

    [StaTestMethod]
    public void LargeDirectory_RealizesOnlyTheViewportAndRebindsAfterScrolling()
    {
        var root = new QuickNavigationSurface();
        root.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/Lertaro.App;component/Resources/Styles/Controls/Menu.xaml", UriKind.Relative)
        });
        var parent = new FolderMenuItem(root) { Header = "Folder" };
        parent.Bind(@"C:\folder", true);
        Assert.AreSame(root.FindResource(typeof(MenuItem)), parent.Style);
        Assert.AreSame(root.FindResource("QuickNavFolderPanel"), parent.ItemsPanel);
        root.Items.Add(parent);
        var host = new Popup { Child = root };
        void Layout() => root.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        try
        {
            // Keep the navigation session inactive. Exercise the real template and
            // generator without opening any files or sending commands to a host.
            host.IsOpen = true;
            Layout();
            parent.IsSubmenuOpen = true;
            var rows = Enumerable.Range(0, 10_000).Select(i => new FolderEntry($"row{i}", i < 5000)).ToArray();
            parent.ShowRows(rows);
            Layout();
            Assert.IsGreaterThan(0, parent.RealizedCount);
            Assert.IsLessThan(100, parent.RealizedCount);
            var first = (FolderMenuItem)parent.ItemContainerGenerator.ContainerFromIndex(0);
            Assert.AreEqual(@"C:\folder\row0", first.Target);
            Assert.IsTrue(first.HasItems);
            var scroll = (ScrollViewer)parent.Template.FindName("SubMenuScrollViewer", parent);
            scroll.ScrollToEnd();
            Layout();
            var last = (FolderMenuItem)parent.ItemContainerGenerator.ContainerFromIndex(rows.Length - 1);
            Assert.AreEqual(@"C:\folder\row9999", last.Target);
            Assert.IsFalse(last.HasItems);
            Assert.IsLessThan(100, parent.RealizedCount);
        }
        finally
        {
            parent.IsSubmenuOpen = false;
            host.IsOpen = false;
        }
    }
}
