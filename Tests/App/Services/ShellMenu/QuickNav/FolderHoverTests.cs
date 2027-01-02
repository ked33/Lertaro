using System.Windows;
using Lertaro.App.Services.ShellMenu.QuickNav;

namespace Lertaro.App.Tests.Services.ShellMenu.QuickNav;

[TestClass]
[DoNotParallelize]
public sealed class FolderHoverTests
{
    [TestMethod]
    [DataRow(30, 40, 60, 50, true)]
    [DataRow(30, 40, 30, 50, false)]
    [DataRow(30, 40, 20, 50, false)]
    [DataRow(30, 40, 50, 100, false)]
    [DataRow(270, 40, 225, 55, true)]
    [DataRow(270, 40, 280, 50, false)]
    public void Approaching_ProtectsOnlyMotionTowardsTheNearEdge(int x, int y, int nextX, int nextY, bool expected)
    {
        Assert.AreEqual(expected, FolderHover.Approaching(new(x, y), new(nextX, nextY), new Rect(100, 20, 100, 100)));
    }

    [StaTestMethod]
    public void CrossingRows_CancelsOnlyUncommittedRequests()
    {
        var surface = new QuickNavigationSurface();
        var first = new FolderMenuItem(surface);
        var second = new FolderMenuItem(surface);
        var hover = surface.Folders;
        hover.Enter(first);
        var initial = first.Request!.Token;
        hover.Enter(second);
        var current = second.Request!.Token;
        Assert.IsTrue(initial.IsCancellationRequested);
        hover.Leave(first);
        Assert.IsFalse(current.IsCancellationRequested);
        hover.Cancel();
        Assert.IsTrue(current.IsCancellationRequested);
        Assert.IsNull(second.Request);
    }
}
