using System.Text.Json;
using Lertaro.Plugins.CoreExtensions.Models;

namespace Lertaro.Plugins.CoreExtensions.Tests.Models;

[TestClass]
public sealed class CustomFilterOrderConverterTests
{
    [TestMethod]
    [DataRow("null")]
    [DataRow("\"bad\"")]
    [DataRow("true")]
    [DataRow("-1")]
    [DataRow("1.5")]
    [DataRow("9223372036854775808")]
    [DataRow("{\"unknown\":[1,2]}")]
    [DataRow("[1,2]")]
    public void Read_InvalidMetadataKeepsTheFilterAndFallsBackToLegacyOrder(string value)
    {
        var filter = JsonSerializer.Deserialize<CustomFilterItem>(
            "{\"ShowAsRowOrder\":" + value + ",\"Rule\":\"*.lnk\",\"ShowAsRow\":true}")!;
        Assert.AreEqual(0L, filter.ShowAsRowOrder);
        Assert.AreEqual("*.lnk", filter.Rule);
        Assert.IsTrue(filter.ShowAsRow);
    }

    [TestMethod]
    public void RoundTrip_PreservesLargePositiveOrderAndWritesNegativeAsZero()
    {
        var filter = new CustomFilterItem { ShowAsRowOrder = long.MaxValue };
        var roundTrip = JsonSerializer.Deserialize<CustomFilterItem>(JsonSerializer.Serialize(filter))!;
        Assert.AreEqual(long.MaxValue, roundTrip.ShowAsRowOrder);
        filter.ShowAsRowOrder = -1;
        roundTrip = JsonSerializer.Deserialize<CustomFilterItem>(JsonSerializer.Serialize(filter))!;
        Assert.AreEqual(0L, roundTrip.ShowAsRowOrder);
    }
}
