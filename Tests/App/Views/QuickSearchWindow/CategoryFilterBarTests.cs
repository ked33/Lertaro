using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Lertaro.App.Views.QuickSearchWindow;
using Lertaro.PluginSdk.Abstractions.Plugins;

namespace Lertaro.App.Tests.Views.QuickSearchWindow;

[TestClass]
[DoNotParallelize]
public sealed class CategoryFilterBarTests
{
    [StaTestMethod]
    public void Overflow_KeepsAllVisibleAndVirtualizes_WithoutIncreasingHeight()
    {
        using var host = new BarHost(400);
        var all = Assert.IsInstanceOfType<System.Windows.Controls.Primitives.ToggleButton>(host.Bar.FindName("AllButton"));
        var more = Assert.IsInstanceOfType<Button>(host.Bar.FindName("MoreButton"));
        Assert.IsTrue(all.IsVisible);
        Assert.AreSame(host.Items[0], all.Content);
        Assert.AreEqual(Visibility.Visible, more.Visibility);
        Assert.AreEqual(30d, host.Bar.ActualHeight);
        Assert.IsNull(host.List.ItemContainerGenerator.ContainerFromItem(host.Items[^1]));

        host.Bar.SelectedItem = host.Items[^1];
        Pump();
        host.Window.UpdateLayout();
        var row = Assert.IsInstanceOfType<ListBoxItem>(host.List.ItemContainerGenerator.ContainerFromItem(host.Items[^1]));
        var bounds = row.TransformToAncestor(host.List).TransformBounds(new Rect(row.RenderSize));
        Assert.IsTrue(new Rect(host.List.RenderSize).IntersectsWith(bounds));
        Assert.IsTrue(all.IsVisible);
        StringAssert.Contains(Assert.IsInstanceOfType<TextBlock>(more.ToolTip).Text, host.Items[^1].DisplayName);
        Assert.IsLessThan(host.List.Items.Count, host.List.Items.Cast<object>()
            .Count(item => host.List.ItemContainerGenerator.ContainerFromItem(item) != null));

        host.Window.Width = 260;
        Pump();
        host.Window.UpdateLayout();
        Assert.AreEqual(30d, host.Bar.ActualHeight);
        Assert.IsTrue(all.IsVisible);
    }

    [StaTestMethod]
    public void Wheel_BrowsesWithoutChangingSelection_AndAllClearsIt()
    {
        using var host = new BarHost(100);
        host.Bar.SelectedItem = host.Items[1];
        Pump();
        host.Window.UpdateLayout();
        var scroll = Assert.IsInstanceOfType<ScrollViewer>(host.List.Template.FindName("PART_ScrollViewer", host.List));
        var before = scroll.HorizontalOffset;
        var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent };

        host.Bar.RaiseEvent(wheel);
        host.Window.UpdateLayout();
        Pump();

        Assert.IsTrue(wheel.Handled);
        Assert.AreSame(host.Items[1], host.Bar.SelectedItem);
        Assert.IsGreaterThan(before, scroll.HorizontalOffset);
        var all = Assert.IsInstanceOfType<System.Windows.Controls.Primitives.ToggleButton>(host.Bar.FindName("AllButton"));
        all.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Assert.AreSame(host.Items[0], host.Bar.SelectedItem);
    }

    [StaTestMethod]
    public void CategoriesThatFit_HideMore_AndLongNamesStayBounded()
    {
        using var host = new BarHost(2);
        var more = Assert.IsInstanceOfType<Button>(host.Bar.FindName("MoreButton"));
        Assert.AreEqual(Visibility.Collapsed, more.Visibility);
        host.Items[1].DisplayName = new string('W', 300);
        host.Bar.ItemsSource = [host.Items[0], host.Items[1]];
        Pump();
        host.Window.UpdateLayout();

        var row = Assert.IsInstanceOfType<ListBoxItem>(host.List.ItemContainerGenerator.ContainerFromItem(host.Items[1]));
        Assert.IsLessThanOrEqualTo(180d, row.ActualWidth);
        Assert.AreEqual(30d, host.Bar.ActualHeight);
    }

    [StaTestMethod]
    public void MoreMenu_ClosesWhenCategoryBarIsHidden()
    {
        using var host = new BarHost(100);
        Assert.IsFalse(host.Bar.IsMenuOpen);
        host.Bar.OpenMenu();
        Pump();
        Assert.IsTrue(host.Bar.IsMenuOpen);

        host.Bar.Visibility = Visibility.Collapsed;
        Pump();
        Assert.IsFalse(host.Bar.IsMenuOpen);
    }

    [StaTestMethod]
    public void ClickingAlreadySelectedAllStillInvokesItToClearAnUnlistedShortcut()
    {
        using var host = new BarHost(2);
        SidebarFilterItem? invoked = null;
        host.Bar.ItemInvoked += item => invoked = item;
        var all = Assert.IsInstanceOfType<System.Windows.Controls.Primitives.ToggleButton>(host.Bar.FindName("AllButton"));
        all.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Assert.AreSame(host.Items[0], invoked);
        Assert.AreSame(host.Items[0], host.Bar.SelectedItem);
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private sealed class BarHost : IDisposable
    {
        public SidebarFilterItem[] Items { get; }
        public CategoryFilterBar Bar { get; }
        public ListBox List { get; }
        public Window Window { get; }

        public BarHost(int count)
        {
            _ = Application.ResourceAssembly;
            Items = Enumerable.Range(0, count).Select(index => new SidebarFilterItem
            {
                Id = index.ToString(), DisplayName = index == 0 ? "All" : $"Category {index}", SearchKeywords = $"type{index}",
                MatchPredicate = _ => throw new AssertFailedException("Browsing categories must not evaluate file rules.")
            }).ToArray();
            Bar = new CategoryFilterBar { ItemsSource = Items, SelectedItem = Items[0], VerticalAlignment = VerticalAlignment.Top };
            Window = new Window
            {
                Content = Bar, Width = 420, Height = 100, Left = -10000, Top = -10000,
                ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None
            };
            Window.Show();
            Window.UpdateLayout();
            Pump();
            List = Assert.IsInstanceOfType<ListBox>(Bar.FindName("CategoryList"));
        }

        public void Dispose() { Window.Close(); Pump(); }
    }
}
