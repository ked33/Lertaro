using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using Lertaro.App.Helpers;
using Lertaro.App.ViewModels.Settings.Plugins;
using Lertaro.App.Views.Settings.Plugins;

namespace Lertaro.App.Tests;

[TestClass]
[DoNotParallelize]
public sealed class SettingsWindowSearchActivationHelperTests
{
    [StaTestMethod]
    public void QueueReveal_VirtualizedComponentOutsideViewport_ScrollsAndHighlights()
    {
        using var host = new RevealHost();
        var component = host.Components[^1];
        Assert.IsNull(host.List.ItemContainerGenerator.ContainerFromItem(component),
            "The target must start unrealized, otherwise the test does not exercise virtualized navigation.");

        host.Reveal(component);
        Pump();

        var container = Assert.IsInstanceOfType<ListBoxItem>(host.List.ItemContainerGenerator.ContainerFromItem(component));
        Assert.AreSame(component, container.DataContext);
        Assert.HasCount(1, AdornerLayer.GetAdornerLayer(container)!.GetAdorners(container)!);
        var bounds = container.TransformToAncestor(host.List).TransformBounds(new Rect(container.RenderSize));
        Assert.IsTrue(new Rect(host.List.RenderSize).IntersectsWith(bounds), "The matched component must be inside the viewport.");
        var realized = host.List.Items.Cast<object>().Count(item => host.List.ItemContainerGenerator.ContainerFromItem(item) != null);
        Assert.IsLessThan(host.List.Items.Count, realized, "Navigation must preserve virtualization.");
    }

    [StaTestMethod]
    public void QueueReveal_NewerNavigation_CancelsOlderHighlight()
    {
        using var host = new RevealHost();
        var first = host.Components[0];
        var second = host.Components[1];

        host.Reveal(first);
        host.Reveal(second);
        Pump();

        var firstRow = Assert.IsInstanceOfType<ListBoxItem>(host.List.ItemContainerGenerator.ContainerFromItem(first));
        var secondRow = Assert.IsInstanceOfType<ListBoxItem>(host.List.ItemContainerGenerator.ContainerFromItem(second));
        Assert.IsNull(AdornerLayer.GetAdornerLayer(firstRow)!.GetAdorners(firstRow));
        Assert.HasCount(1, AdornerLayer.GetAdornerLayer(secondRow)!.GetAdorners(secondRow)!);
    }

    [StaTestMethod]
    public void QueueReveal_LeavingAndReturningToPage_CancelsPendingHighlight()
    {
        using var host = new RevealHost();
        var component = host.Components[0];

        host.Reveal(component);
        host.Page.Visibility = Visibility.Collapsed;
        host.Page.Visibility = Visibility.Visible;
        Pump();

        var row = Assert.IsInstanceOfType<ListBoxItem>(host.List.ItemContainerGenerator.ContainerFromItem(component));
        Assert.IsNull(AdornerLayer.GetAdornerLayer(row)!.GetAdorners(row));
    }

    [StaTestMethod]
    public void QueueReveal_ChangingPluginBeforeDispatch_DoesNotHighlightReusedCard()
    {
        using var host = new RevealHost();
        host.Reveal(host.Components[^1]);
        var replacement = new PluginComponentViewModel("replacement", PluginComponentType.FilterProvider, "Replacement", true);
        host.Card.DataContext = new PluginInfoViewModel("Other plugin", "1.0", "Other.dll", "1.0", [replacement], []);
        Pump();

        var row = Assert.IsInstanceOfType<ListBoxItem>(host.List.ItemContainerGenerator.ContainerFromItem(replacement));
        Assert.IsNull(AdornerLayer.GetAdornerLayer(row)!.GetAdorners(row));
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    // Exercise the actual PluginCard template and its nested name scope without constructing the
    // SettingsWindow or scanning installed plugins.
    private sealed class RevealHost : IDisposable
    {
        public List<PluginComponentViewModel> Components { get; } = Enumerable.Range(0, 150)
            .Select(index => new PluginComponentViewModel($"component-{index}", PluginComponentType.FilterProvider, $"Component {index}", true))
            .ToList();
        public Grid Page { get; } = new();
        public PluginCard Card { get; }
        public ListBox List { get; }
        private readonly Window _window;

        public RevealHost()
        {
            // Initialize WPF's pack-resource support without creating the application singleton.
            _ = Application.ResourceAssembly;
            Card = new PluginCard
            {
                Name = "PluginDetailsCard",
                DataContext = new PluginInfoViewModel("Test plugin", "1.0", "Test.dll", "1.0", Components, [])
            };
            NameScope.SetNameScope(Page, new NameScope());
            Page.RegisterName(Card.Name, Card);
            Page.Children.Add(Card);
            _window = new Window
            {
                Content = new AdornerDecorator { Child = Page },
                Width = 650,
                Height = 350,
                Left = -10000,
                Top = -10000,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None
            };
            _window.Show();
            _window.UpdateLayout();
            Pump();
            List = Assert.IsInstanceOfType<ListBox>(Card.FindName("ComponentList"));
        }

        public void Reveal(PluginComponentViewModel component) => SettingsWindowSearchActivationHelper.QueueReveal(
            _window, Page, new SettingsSearchResultItem(component.DisplayName, "Plugins", "Plugins", null,
                Reveal: new SettingsSearchDynamicReveal("PluginDetailsCard/ComponentList", component)));

        public void Dispose()
        {
            _window.Close();
            Pump();
        }
    }
}
