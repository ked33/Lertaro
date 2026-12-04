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
}
