using System.Windows;
using System.Windows.Controls;
using Lertaro.App.Services.ShellMenu.QuickNav;

namespace Lertaro.App.Tests.Services.ShellMenu.QuickNav;

[TestClass]
public sealed class QuickNavigationSubmenuKeepAliveTests
{
    [StaTestMethod]
    public void ScreenBounds_DetachedRowAndPopupWithLayout_DoNotConvertCoordinates()
    {
        foreach (var element in new FrameworkElement[] { new MenuItem(), new Border() })
        {
            element.Measure(new Size(120, 30));
            element.Arrange(new Rect(0, 0, 120, 30));
            Assert.IsGreaterThan(0d, element.RenderSize.Width);
            Assert.IsGreaterThan(0d, element.RenderSize.Height);
            Assert.IsTrue(QuickNavigationSubmenuKeepAlive.ScreenBounds(element).IsEmpty);
        }
    }
}
