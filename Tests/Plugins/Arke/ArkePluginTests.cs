using System.Text.Json;

namespace Lertaro.Plugins.Arke.Tests;

[TestClass]
public sealed class ArkePluginTests
{
    [TestMethod]
    public void EveryShippedCultureResolvesPluginConfigAndComponentKeys()
    {
        var plugin = new ArkePlugin();
        var requiredKeys = plugin.GetConfigSchema().Fields
            .SelectMany(field => (string[])[field.LabelKey, field.DescriptionKey])
            .Concat([
                "Arke_PluginDesc",
                "Plugin_Comp_Desc_ArkePathCollector",
                "Plugin_Comp_Desc_ArkeInlineSearchAdapter"
            ])
            .ToArray();

        string[] cultures = ["en-US", "es-ES", "ja-JP", "ko-KR", "zh-CN", "zh-HK", "zh-TW"];
        foreach (var culture in cultures)
        {
            var strings = plugin.GetTranslations(culture);
            foreach (var key in requiredKeys)
                Assert.IsFalse(string.IsNullOrWhiteSpace(strings.GetValueOrDefault(key)), $"{culture}: {key}");
        }
    }

    [TestMethod]
    public void ConfigSchemaEnablesInlineSearchAndQuickNavByDefault()
    {
        var fields = new ArkePlugin().GetConfigSchema().Fields;
        Assert.HasCount(2, fields);

        var inlineSearch = fields.Single(f => f.Key == "EnableInlineSearch");
        Assert.AreEqual(true, inlineSearch.DefaultValue);

        var quickNav = fields.Single(f => f.Key == "EnableQuickNav");
        Assert.AreEqual(true, quickNav.DefaultValue);
    }

    [TestMethod]
    public void AdapterRecognizesHostAndDispatchesExecuteAndLocateRequests()
    {
        var adapter = new ArkeInlineSearchAdapter();
        Assert.IsTrue(adapter.IsFileExplorer);
        Assert.IsTrue(adapter.CanRecognizeHost(new(0x100), "ArkeWindow", "arke"));
        Assert.IsFalse(adapter.CanRecognizeHost(IntPtr.Zero, "ArkeWindow", "arke"));
        Assert.IsFalse(adapter.CanRecognizeHost(new(0x100), "ArkeWindow.Popup", "arke"));
        Assert.IsFalse(adapter.CanRecognizeHost(new(0x100), "CabinetWClass", "explorer"));

        string? executePayload = null;
        Assert.IsTrue(ArkeInlineSearchAdapter.ExecuteItemCore(new(0x100), @"D:\Work\", (_, payload) =>
        {
            executePayload = payload;
            return true;
        }));
        Assert.IsNotNull(executePayload);
        using var executeDoc = JsonDocument.Parse(executePayload);
        Assert.AreEqual(@"D:\Work", executeDoc.RootElement.GetProperty("path").GetString());
        Assert.IsFalse(executeDoc.RootElement.TryGetProperty("select", out _));

        string? locatePayload = null;
        Assert.IsTrue(ArkeInlineSearchAdapter.LocateItemCore(new(0x100), @"D:\Work\Sub\", (_, payload) =>
        {
            locatePayload = payload;
            return true;
        }));
        Assert.IsNotNull(locatePayload);
        using var locateDoc = JsonDocument.Parse(locatePayload);
        Assert.AreEqual(@"D:\Work", locateDoc.RootElement.GetProperty("path").GetString());
        Assert.AreEqual("Sub", locateDoc.RootElement.GetProperty("select")[0].GetString());

        Assert.IsFalse(ArkeInlineSearchAdapter.LocateItemCore(new(0x100), @"C:\", (_, _) => true));
    }

    [TestMethod]
    public void PathCollectorQueriesEachArkeProcessOnceForOpenedFolders()
    {
        const string state = """
        {
          "v": 1,
          "windows": [
            {
              "hwnd": "0x100",
              "active": true,
              "tabs": [{ "active": true, "panes": [{ "active": true, "location": { "kind": "folder", "path": "D:\\A" } }] }]
            },
            {
              "hwnd": "0x200",
              "active": false,
              "tabs": [{ "active": true, "panes": [{ "active": true, "location": { "kind": "folder", "path": "D:\\B" } }] }]
            }
          ]
        }
        """;

        var queries = 0;
        var folders = ArkePathCollector.GetOpenedFoldersCore(
            [new(0x100), new(0x200)],
            _ => 42u,
            _ =>
            {
                queries++;
                return state;
            });

        Assert.AreEqual(1, queries);
        Assert.HasCount(2, folders);
        Assert.AreEqual(@"D:\A", folders[0].Path);
        Assert.AreEqual(@"D:\B", folders[1].Path);
    }
}
