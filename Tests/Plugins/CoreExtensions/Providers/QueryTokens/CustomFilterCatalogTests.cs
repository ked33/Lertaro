using Lertaro.Plugins.CoreExtensions.Models;
using Lertaro.Plugins.CoreExtensions.Providers.QueryTokens;
using Lertaro.PluginSdk.Services;

namespace Lertaro.Plugins.CoreExtensions.Tests.Providers.QueryTokens;

[TestClass]
[DoNotParallelize]
public sealed class CustomFilterCatalogTests
{
    [TestInitialize]
    [TestCleanup]
    public void Reset()
    {
        PluginSettingsService.GetSettingFunc = null;
        PluginSettingsService.NotifySettingChanged(CustomFilterQueryTokenProvider.PluginId, CustomFilterQueryTokenProvider.SettingKey);
    }

    [TestMethod]
    [DataRow(null, "Alt+D1")]
    [DataRow("Alt+D2", "Alt+D2")]
    [DataRow("  Ctrl+D3  ", "Ctrl+D3")]
    [DataRow("", null)]
    [DataRow("  ", null)]
    public void Get_ClearFilterHotkeyUsesDefaultOrConfiguredValueWithoutCreatingARule(string? configured, string? expected)
    {
        PluginSettingsService.GetSettingFunc = (_, key, fallback) => key switch
        {
            CustomFilterQueryTokenProvider.AllHotkeySettingKey => configured,
            CustomFilterQueryTokenProvider.SettingKey => new List<CustomFilterItem>(),
            _ => fallback
        };
        var provider = new CustomFilterQueryTokenProvider();

        Assert.AreEqual(expected, provider.GetClearFilterHotkey());
        Assert.IsEmpty(provider.GetFilterShortcuts());
        Assert.IsEmpty(CustomFilterCatalog.Get().Rows);
        Assert.IsEmpty(CustomFilterCatalog.Get().QueryPredicates);
    }

    [TestMethod]
    public void Get_ClearFilterHotkeyChangeInvalidatesTheSnapshot()
    {
        var hotkey = "Alt+D1";
        PluginSettingsService.GetSettingFunc = (_, key, fallback) =>
            key == CustomFilterQueryTokenProvider.AllHotkeySettingKey ? hotkey : fallback;
        var initial = CustomFilterCatalog.Get();
        hotkey = "Alt+D2";

        Assert.AreEqual("Alt+D1", CustomFilterCatalog.Get().ClearFilterHotkey);
        PluginSettingsService.NotifySettingChanged(CustomFilterQueryTokenProvider.PluginId, CustomFilterQueryTokenProvider.AllHotkeySettingKey);
        Assert.AreNotSame(initial, CustomFilterCatalog.Get());
        Assert.AreEqual("Alt+D2", CustomFilterCatalog.Get().ClearFilterHotkey);

        hotkey = "";
        PluginSettingsService.NotifySettingChanged(CustomFilterQueryTokenProvider.PluginId, CustomFilterQueryTokenProvider.AllHotkeySettingKey);
        Assert.IsNull(CustomFilterCatalog.Get().ClearFilterHotkey);
    }

    [TestMethod]
    public void Get_ReusesRowsAndCompiledPredicatesUntilRelevantSettingsChange()
    {
        var reads = 0;
        var filters = new List<CustomFilterItem>
        {
            new() { Keyword = "lnk", Label = "快捷方式", Rule = "*.lnk", ShowAsRow = true, Hotkey = "Alt+D1" }
        };
        PluginSettingsService.GetSettingFunc = (_, key, fallback) =>
        {
            reads++;
            return key == CustomFilterQueryTokenProvider.SettingKey ? filters : fallback;
        };
        var first = CustomFilterCatalog.Get();
        var readsAfterFirst = reads;

        Assert.AreSame(first, CustomFilterCatalog.Get());
        Assert.AreEqual(readsAfterFirst, reads);
        Assert.AreSame(first.Rows.Single().MatchPredicate, first.QueryPredicates["lnk"]);
        Assert.AreEqual(first.Rows.Single().Id, first.Shortcuts.Single().CategoryId);
        PluginSettingsService.NotifySettingChanged(CustomFilterQueryTokenProvider.PluginId, "UnrelatedSetting");
        Assert.AreSame(first, CustomFilterCatalog.Get());

        filters[0].Label = "Links";
        PluginSettingsService.NotifySettingChanged(CustomFilterQueryTokenProvider.PluginId, CustomFilterQueryTokenProvider.SettingKey);
        Assert.AreEqual(first.Rows.Single().Id, CustomFilterCatalog.Get().Rows.Single().Id);
        filters[0].Rule = "*.url";
        PluginSettingsService.NotifySettingChanged(CustomFilterQueryTokenProvider.PluginId, CustomFilterQueryTokenProvider.SettingKey);
        var changed = CustomFilterCatalog.Get();
        Assert.AreNotSame(first, changed);
        Assert.AreEqual("Links", changed.Rows.Single().DisplayName);
        Assert.AreEqual("*.url", changed.Rows.Single().FileTypeRule);
        Assert.AreNotEqual(first.Rows.Single().Id, changed.Rows.Single().Id);
    }

    [TestMethod]
    public void Get_PrefixCultureAndReaderChangesInvalidateTheSnapshot()
    {
        var prefix = "@";
        var filters = new List<CustomFilterItem> { new() { Keyword = "lnk", Rule = "*.lnk", Hotkey = "Alt+D1" } };
        PluginSettingsService.GetSettingFunc = (_, key, fallback) => key switch
        {
            CustomFilterQueryTokenProvider.PrefixSettingKey => prefix,
            CustomFilterQueryTokenProvider.SettingKey => filters,
            _ => fallback
        };
        var first = CustomFilterCatalog.Get();
        prefix = "!";
        PluginSettingsService.NotifySettingChanged(CustomFilterQueryTokenProvider.PluginId, CustomFilterQueryTokenProvider.PrefixSettingKey);
        var changed = CustomFilterCatalog.Get();

        Assert.AreNotSame(first, changed);
        Assert.AreEqual("!lnk", changed.Shortcuts.Single().Token);
        Assert.IsNull(changed.Shortcuts.Single().CategoryId, "A shortcut need not have a visible row.");
        TranslationService.NotifyCultureChanged("zh-CN");
        var translated = CustomFilterCatalog.Get();
        Assert.AreNotSame(changed, translated);
        PluginSettingsService.GetSettingFunc = (_, _, fallback) => fallback;
        Assert.AreNotSame(translated, CustomFilterCatalog.Get());
    }

    [TestMethod]
    public void Get_DisabledReferencesRemainRowOnlyAndNeverProduceAnEmptyShortcut()
    {
        var filters = new List<CustomFilterItem>
        {
            new() { Keyword = "base", Rule = "*.lnk", Enabled = false },
            new() { Keyword = "links", Rule = "@base", ShowAsRow = true, Hotkey = "Alt+D1" }
        };
        PluginSettingsService.GetSettingFunc = (_, key, fallback) => key == CustomFilterQueryTokenProvider.SettingKey ? filters : fallback;

        var catalog = CustomFilterCatalog.Get();

        Assert.AreEqual("*.lnk", catalog.Rows.Single().FileTypeRule);
        Assert.IsEmpty(catalog.Shortcuts);
        Assert.IsEmpty(catalog.QueryPredicates);
    }

    [TestMethod]
    public void Get_ExplicitEmptyConfigurationDoesNotRestoreDefaultKeywords()
    {
        PluginSettingsService.GetSettingFunc = (_, key, fallback) => key == CustomFilterQueryTokenProvider.SettingKey
            ? new List<CustomFilterItem>() : fallback;

        var empty = CustomFilterCatalog.Get();

        Assert.IsEmpty(empty.Rows);
        Assert.IsEmpty(empty.Shortcuts);
        Assert.IsEmpty(empty.QueryPredicates);
        PluginSettingsService.GetSettingFunc = (_, _, fallback) => fallback;
        Assert.IsTrue(CustomFilterCatalog.Get().QueryPredicates.ContainsKey("doc"));
    }

    [TestMethod]
    public void Get_RowsFollowActivationOrderWhileKeywordsKeepConfigurationOrder()
    {
        var filters = new List<CustomFilterItem>
        {
            new() { Keyword = "last", Rule = "*.lnk", ShowAsRow = true, ShowAsRowOrder = 50 },
            new() { Keyword = "legacy", Rule = "*.txt", ShowAsRow = true },
            new() { Keyword = "first", Rule = "*.png", ShowAsRow = true, ShowAsRowOrder = 3 },
            new() { Keyword = "hidden", Rule = "*.pdf", ShowAsRow = false, ShowAsRowOrder = 1 }
        };
        PluginSettingsService.GetSettingFunc = (_, key, fallback) => key == CustomFilterQueryTokenProvider.SettingKey ? filters : fallback;
        var initial = CustomFilterCatalog.Get();
        CollectionAssert.AreEqual(new[] { "legacy", "first", "last" }, initial.Rows.Select(row => row.DisplayName).ToArray());
        var ids = initial.Rows.ToDictionary(row => row.DisplayName, row => row.Id);
        filters.Reverse();
        PluginSettingsService.NotifySettingChanged(CustomFilterQueryTokenProvider.PluginId, CustomFilterQueryTokenProvider.SettingKey);
        var reordered = CustomFilterCatalog.Get();
        CollectionAssert.AreEqual(new[] { "legacy", "first", "last" }, reordered.Rows.Select(row => row.DisplayName).ToArray());
        foreach (var row in reordered.Rows) Assert.AreEqual(ids[row.DisplayName], row.Id);
    }
}
