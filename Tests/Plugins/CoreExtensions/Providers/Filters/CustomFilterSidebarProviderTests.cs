using Lertaro.Plugins.CoreExtensions.Models;
using Lertaro.Plugins.CoreExtensions.Providers.Filters;
using Lertaro.Plugins.CoreExtensions.Providers.QueryTokens;
using Lertaro.PluginSdk.Abstractions;
using Lertaro.PluginSdk.Services;

namespace Lertaro.Plugins.CoreExtensions.Tests.Providers.Filters;

[TestClass]
[DoNotParallelize]
public sealed class CustomFilterSidebarProviderTests
{
    [TestInitialize]
    [TestCleanup]
    public void ResetSettings()
    {
        PluginSettingsService.GetSettingFunc = null;
        PluginSettingsService.NotifySettingChanged(CustomFilterQueryTokenProvider.PluginId, CustomFilterQueryTokenProvider.SettingKey);
    }

    private sealed class FakeResult : ISearchResult
    {
        public string Name { get; init; } = "";
        public string FullPath { get; init; } = "";
        public string ContextDirectory { get; init; } = "";
        public bool IsDir { get; init; }
        public bool IsApplication { get; init; }
    }

    [TestMethod]
    public void GetFilterGroups_CustomFilter_ExpandsRuleAndKeepsIcon()
    {
        PluginSettingsService.GetSettingFunc = (pluginId, key, fallback) => key == CustomFilterQueryTokenProvider.SettingKey
            ? new List<CustomFilterItem>
            {
                new() { Keyword = "executables", Rule = "*.ps1; *.exe", Icon = "M1 2", ShowAsRow = true }
            }
            : fallback;

        var items = new CustomFilterSidebarProvider().GetFilterGroups().Single().Items;
        var item = Assert.ContainsSingle(items);

        Assert.AreEqual("executables", item.DisplayName);
        Assert.AreEqual("M1 2", item.IconData);
        Assert.AreEqual("executables", item.SearchKeywords);
        Assert.AreEqual("*.ps1; *.exe", item.FileTypeRule);
        Assert.IsNull(item.Category);
        Assert.IsTrue(item.MatchPredicate(new FakeResult { Name = "build.ps1" }));
        Assert.IsTrue(item.MatchPredicate(new FakeResult { Name = "tool.exe" }));
        Assert.IsFalse(item.MatchPredicate(new FakeResult { Name = "readme.txt" }));
    }

    [TestMethod]
    public void GetFilterGroups_CustomFilterReference_UsesDisabledQueryFilter()
    {
        PluginSettingsService.GetSettingFunc = (pluginId, key, fallback) => key switch
        {
            CustomFilterQueryTokenProvider.SettingKey => new List<CustomFilterItem>
            {
                new() { Keyword = "executables", Rule = "@scripts; *.exe", ShowAsRow = true },
                // The referenced entry is disabled on purpose: a row may still borrow its rule, which is the
                // one way the merged list differs from "enabled means reachable" -- the keyword is unreachable,
                // the reference is not.
                new() { Enabled = false, Keyword = "scripts", Rule = "*.ps1" },
            },
            _ => fallback
        };

        var item = Assert.ContainsSingle(new CustomFilterSidebarProvider().GetFilterGroups().Single().Items);

        Assert.IsTrue(item.MatchPredicate(new FakeResult { Name = "build.ps1" }));
        Assert.IsTrue(item.MatchPredicate(new FakeResult { Name = "tool.exe" }));
    }

    [TestMethod]
    public void GetFilterGroups_CustomFilterWithMissingRuleReference_IsOmitted()
    {
        PluginSettingsService.GetSettingFunc = (pluginId, key, fallback) => key == CustomFilterQueryTokenProvider.SettingKey
            ? new List<CustomFilterItem> { new() { Keyword = "missing", Rule = "@unknown", ShowAsRow = true } }
            : fallback;

        var ids = new CustomFilterSidebarProvider().GetFilterGroups().Single().Items.Select(i => i.Id).ToList();

        Assert.IsEmpty(ids);
    }

    [TestMethod]
    public void GetFilterGroups_CustomFilterWithEmptyName_IsOmitted()
    {
        PluginSettingsService.GetSettingFunc = (pluginId, key, fallback) => key == CustomFilterQueryTokenProvider.SettingKey
            ? new List<CustomFilterItem> { new() { Keyword = "  ", Rule = "*.exe", ShowAsRow = true } }
            : fallback;

        var ids = new CustomFilterSidebarProvider().GetFilterGroups().Single().Items.Select(item => item.Id);

        Assert.IsEmpty(ids);
    }

    [TestMethod]
    public void GetFilterGroups_DisabledSidebarFilter_IsHidden()
    {
        PluginSettingsService.GetSettingFunc = (pluginId, key, fallback) => key == CustomFilterQueryTokenProvider.SettingKey
            ? new List<CustomFilterItem> { new() { Enabled = false, Keyword = "scripts", Rule = "*.ps1", ShowAsRow = true } }
            : fallback;

        var ids = new CustomFilterSidebarProvider().GetFilterGroups().Single().Items.Select(item => item.Id);

        Assert.IsEmpty(ids);
    }

    [TestMethod]
    public void GetFilterGroups_AnEnabledEntry_OnlyBecomesARowWhenFlagged()
    {
        // One list, two triggers: typing must keep working for an entry nobody wants as a row, and the row
        // must not appear just because the entry exists.
        PluginSettingsService.GetSettingFunc = (pluginId, key, fallback) => key == CustomFilterQueryTokenProvider.SettingKey
            ? new List<CustomFilterItem>
            {
                new() { Keyword = "typedonly", Rule = "*.ps1" },
                new() { Keyword = "shown", Rule = "*.ps1", ShowAsRow = true },
            }
            : fallback;

        var items = new CustomFilterSidebarProvider().GetFilterGroups().Single().Items;

        Assert.AreEqual(1, items.Count(i => i.Id.StartsWith("Type_Custom_", StringComparison.Ordinal)));
        Assert.AreEqual("shown", items.Single(i => i.Id.StartsWith("Type_Custom_", StringComparison.Ordinal)).DisplayName);
    }

    [TestMethod]
    public void GetFilterGroups_ARowWithALabel_ReadsAsItsLabelAndNotItsKeyword()
    {
        // The keyword is what the user types and what @ references resolve against; the label is the row's
        // display name, which is the only way a row can read 文档 while the keyword stays doc.
        PluginSettingsService.GetSettingFunc = (pluginId, key, fallback) => key == CustomFilterQueryTokenProvider.SettingKey
            ? new List<CustomFilterItem> { new() { Keyword = "notes", Label = "笔记", Rule = "*.md", ShowAsRow = true } }
            : fallback;

        var item = new CustomFilterSidebarProvider().GetFilterGroups().Single().Items.Single(i => i.Id.StartsWith("Type_Custom_", StringComparison.Ordinal));

        Assert.AreEqual("笔记", item.DisplayName);
        Assert.IsTrue(item.MatchPredicate(new FakeResult { Name = "a.md" }));
    }

    [TestMethod]
    public void GetFilterGroups_HasIndependentRowsAndKeepsIdsAcrossReorderingAndDeletion()
    {
        var filters = new List<CustomFilterItem>
        {
            new() { Keyword = "lnk", Label = "快捷方式", Rule = "*.lnk", ShowAsRow = true },
            new() { Keyword = " LNK ", Label = "Scripts", Rule = "*.ps1", ShowAsRow = true },
            new() { Label = "Notes", Rule = "*.md", ShowAsRow = true }
        };
        PluginSettingsService.GetSettingFunc = (_, key, fallback) => key == CustomFilterQueryTokenProvider.SettingKey ? filters : fallback;
        var provider = new CustomFilterSidebarProvider();
        var group = provider.GetFilterGroups().Single();
        var ids = group.Items.ToDictionary(item => item.DisplayName, item => item.Id);

        Assert.AreEqual("Type", group.Id);
        Assert.IsTrue(group.AllowMultiSelect);
        Assert.AreEqual("*.md", group.Items.Single(item => item.DisplayName == "Notes").SearchKeywords);
        Assert.HasCount(3, ids.Values.Distinct().ToList());
        Assert.IsFalse(new TypeFilterProvider().GetFilterGroups().Single().Items.Any(item => item.Id.StartsWith("Type_Custom_", StringComparison.Ordinal)));
        filters.Reverse();
        filters.RemoveAt(2);
        PluginSettingsService.NotifySettingChanged(CustomFilterQueryTokenProvider.PluginId, CustomFilterQueryTokenProvider.SettingKey);

        var remaining = provider.GetFilterGroups().Single().Items;
        Assert.HasCount(2, remaining);
        foreach (var row in remaining) Assert.AreEqual(ids[row.DisplayName], row.Id);
        Assert.IsFalse(remaining.Any(row => row.Id == ids["快捷方式"]));
    }

    [TestMethod]
    public void GetFilterGroups_IdenticalRowsAreDeduplicatedAndMissingNamesAreSkipped()
    {
        PluginSettingsService.GetSettingFunc = (_, key, fallback) => key == CustomFilterQueryTokenProvider.SettingKey
            ? new List<CustomFilterItem>
            {
                new() { Keyword = "lnk", Rule = "*.lnk", ShowAsRow = true },
                new() { Keyword = " LNK ", Rule = "*.LNK", ShowAsRow = true },
                new() { Keyword = null!, Label = "", Rule = "*.txt", ShowAsRow = true }
            } : fallback;

        Assert.HasCount(1, new CustomFilterSidebarProvider().GetFilterGroups().Single().Items);
    }

}
