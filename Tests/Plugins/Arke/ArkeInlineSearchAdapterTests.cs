using System.Text.Json;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;

namespace Lertaro.Plugins.Arke.Tests;

[TestClass]
public sealed class ArkeInlineSearchAdapterTests
{
    [TestMethod]
    public void InlineSearchLeavesFilesToTheAppAndNavigatesFoldersInArke()
    {
        IInlineSearchAdapter adapter = new ArkeInlineSearchAdapter();

        Assert.IsFalse(adapter.HandlesInlineResult(isDirectory: false));
        Assert.IsTrue(adapter.HandlesInlineResult(isDirectory: true));
    }

    [TestMethod]
    public void ExplicitFileLocateStillSelectsTheFileInItsParent()
    {
        string? request = null;
        Assert.IsTrue(ArkeInlineSearchAdapter.LocateItemCore(new(42), @"D:\Work\tool.exe", (_, json) =>
        {
            request = json;
            return true;
        }));

        Assert.IsNotNull(request);
        using var doc = JsonDocument.Parse(request);
        Assert.AreEqual(@"D:\Work", doc.RootElement.GetProperty("path").GetString());
        Assert.AreEqual("tool.exe", doc.RootElement.GetProperty("select")[0].GetString());
        Assert.IsFalse(doc.RootElement.TryGetProperty("new_tab", out _));
    }
}
