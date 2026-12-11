using Lertaro.App.Helpers.Visuals;

namespace Lertaro.App.Tests.Helpers.Visuals;

[TestClass]
public sealed class WindowCornerRegionFallbackTests
{
    [TestMethod]
    public void TryGetEllipseSize_ScalesDipRadiusIntoPhysicalPixels()
    {
        Assert.IsTrue(WindowCornerRegionFallback.TryGetEllipseSize(
            widthPx: 800, heightPx: 400, radiusDip: 8,
            dpiScaleX: 1.5, dpiScaleY: 2,
            out var ellipseWidth, out var ellipseHeight));

        Assert.AreEqual(24, ellipseWidth);
        Assert.AreEqual(32, ellipseHeight);
    }

    [TestMethod]
    public void TryGetEllipseSize_UsesOneToOneScaleForInvalidDpiValues()
    {
        Assert.IsTrue(WindowCornerRegionFallback.TryGetEllipseSize(
            widthPx: 100, heightPx: 100, radiusDip: 8,
            dpiScaleX: 0, dpiScaleY: double.NaN,
            out var ellipseWidth, out var ellipseHeight));

        Assert.AreEqual(16, ellipseWidth);
        Assert.AreEqual(16, ellipseHeight);
    }

    [TestMethod]
    public void TryGetEllipseSize_ClampsEllipseToSmallWindowBounds()
    {
        Assert.IsTrue(WindowCornerRegionFallback.TryGetEllipseSize(
            widthPx: 20, heightPx: 12, radiusDip: 8,
            dpiScaleX: 1, dpiScaleY: 1,
            out var ellipseWidth, out var ellipseHeight));

        Assert.AreEqual(16, ellipseWidth);
        Assert.AreEqual(12, ellipseHeight);
    }

    [TestMethod]
    public void TryGetEllipseSize_RejectsInvalidDimensionsAndRadius()
    {
        Assert.IsFalse(WindowCornerRegionFallback.TryGetEllipseSize(
            widthPx: 0, heightPx: 12, radiusDip: 8,
            dpiScaleX: 1, dpiScaleY: 1,
            out var ellipseWidth, out var ellipseHeight));
        Assert.AreEqual(0, ellipseWidth);
        Assert.AreEqual(0, ellipseHeight);

        Assert.IsFalse(WindowCornerRegionFallback.TryGetEllipseSize(
            widthPx: 20, heightPx: 12, radiusDip: double.NaN,
            dpiScaleX: 1, dpiScaleY: 1,
            out ellipseWidth, out ellipseHeight));
    }
}
