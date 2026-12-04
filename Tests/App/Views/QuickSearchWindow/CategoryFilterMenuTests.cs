using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Lertaro.App.Views.QuickSearchWindow;
using Lertaro.PluginSdk.Abstractions.Plugins;

namespace Lertaro.App.Tests.Views.QuickSearchWindow;

[TestClass]
[DoNotParallelize]
public sealed class CategoryFilterMenuTests
{
    [StaTestMethod]
    public void SearchDistinguishesDuplicateNamesByKeyword_OnlyEnterCommits()
    {
        _ = Application.ResourceAssembly;
        var items = Enumerable.Range(0, 200).Select(index => new SidebarFilterItem
        {
            Id = index.ToString(), DisplayName = "Documents", SearchKeywords = $"type-{index:D3}",
            MatchPredicate = _ => throw new AssertFailedException("The menu searches metadata, not files.")
        }).ToArray();
        var menu = new CategoryFilterMenu();
        var window = new Window
        {
            Content = menu, Width = 360, Height = 340, Left = -10000, Top = -10000,
            ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None
        };
        SidebarFilterItem? chosen = null;
        var cancelled = false;
        menu.ItemChosen += item => chosen = item;
        menu.Cancelled += () => cancelled = true;
        try
        {
            menu.SetItems(items, items[0]);
            window.Show();
            window.UpdateLayout();
            Pump();
            var list = Assert.IsInstanceOfType<ListBox>(menu.FindName("ItemsList"));
            Assert.IsNull(list.ItemContainerGenerator.ContainerFromItem(items[^1]));

            menu.HandleNavigationKey(KeyEvent(menu, Key.Down));
            Assert.IsNull(chosen);
            Assert.AreSame(items[1], list.SelectedItem);

            var search = Assert.IsInstanceOfType<TextBox>(menu.FindName("SearchBox"));
            search.Text = "TYPE-199";
            Pump();
            Assert.AreSame(items[^1], Assert.ContainsSingle(list.Items.Cast<object>()));
            Assert.IsNull(chosen);

            menu.HandleNavigationKey(KeyEvent(menu, Key.Enter));
            Assert.AreSame(items[^1], chosen);

            search.Text = "missing category";
            Pump();
            Assert.IsEmpty(list.Items);
            Assert.AreEqual(Visibility.Visible, ((TextBlock)menu.FindName("NoMatch")).Visibility);
            search.Text = string.Empty;
            Assert.HasCount(200, list.Items);
            menu.HandleNavigationKey(KeyEvent(menu, Key.Escape));
            Assert.IsTrue(cancelled);
        }
        finally { window.Close(); Pump(); }
    }

    private static KeyEventArgs KeyEvent(UIElement target, Key key) =>
        new(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
}
