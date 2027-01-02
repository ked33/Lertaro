using System.Text.Json;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;
using Lertaro.PluginSdk.Services;

namespace Lertaro.Plugins.Arke.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ArkeInlineSearchAdapterTests
{
    private readonly Func<string, string, object?, object?>? _settings = PluginSettingsService.GetSettingFunc;

    [TestInitialize]
    public void InitializeSettings() => PluginSettingsService.GetSettingFunc = null;

    [TestCleanup]
    public void RestoreSettings() => PluginSettingsService.GetSettingFunc = _settings;

    [TestMethod]
    public void ConfirmedPressRechecksQuickNavigationIndependentlyOfInlineSearch()
    {
        var enabled = true;
        PluginSettingsService.GetSettingFunc = (_, key, fallback) => key switch
        {
            "EnableInlineSearch" => false,
            "EnableQuickNav" => enabled,
            _ => fallback
        };
        IQuickNavigationTabAdapter adapter = new ArkeInlineSearchAdapter();
        Assert.IsFalse(adapter.CanHandle(1, "ArkeWindow", "arke"));
        Assert.IsTrue(adapter.QuickNavigationEnabled);
        enabled = false;
        Assert.IsFalse(adapter.QuickNavigationEnabled);
    }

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
