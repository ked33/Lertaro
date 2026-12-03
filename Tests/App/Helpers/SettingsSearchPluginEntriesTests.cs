using System.Reflection;
using System.Text.Json;
using Lertaro.App.Helpers;
using Lertaro.App.ViewModels.Settings;
using Lertaro.App.ViewModels.Settings.Plugins;
using Lertaro.Core;
using Lertaro.PluginSdk.Abstractions;

namespace Lertaro.App.Tests.Helpers;

[TestClass]
[DoNotParallelize]
public sealed class SettingsSearchPluginEntriesTests
{
    private const string PluginId = "search-test-plugin";
    private static readonly FieldInfo CachedSettings = typeof(UserSettings).Assembly
        .GetType("Lertaro.Core.UserSettingsPersistence")!
        .GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!;
    private object? _previousSettings;
    private UserSettings _settings = null!;
    private SettingsViewModel? _settingsVm;

    [TestInitialize]
    public void Initialize()
    {
        _previousSettings = CachedSettings.GetValue(null);
        _settings = new UserSettings();
        CachedSettings.SetValue(null, _settings);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try
        {
            if (_settingsVm != null)
            {
                // Cleanup must release subscriptions without reloading the real user's settings.
                typeof(SettingsViewModel).GetField("_isSaved", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(_settingsVm, true);
                _settingsVm.Cleanup();
            }
        }
        finally { CachedSettings.SetValue(null, _previousSettings); }
    }

    [StaTestMethod]
    public void BuildAllEntries_UnopenedObjectArray_FindsDisplayHotkey()
    {
        var (plugin, _, array) = CreateFilters();
        var vm = SettingsVm(plugin);

        var entries = SettingsWindowSearchExtensions.BuildAllEntries(vm);
        var results = SettingsWindowSearchExtensions.RankSearchResults("alt + 1", entries);

        Assert.Contains(entries.Single(entry => entry.Label == "Hotkey · Alt+1"), results);
        using var stored = JsonDocument.Parse(StoredFilters());
        Assert.AreEqual("Alt+D1", stored.RootElement[0].GetProperty("Hotkey").GetString());
        Assert.IsFalse(array.HasLoadedArrayItems);
        Assert.IsFalse(plugin.HasPendingConfigEdits);
    }

    [TestMethod]
    public void Append_UnopenedObjectArray_FindsKeywordAndRule()
    {
        var (plugin, _, _) = CreateFilters();
        var entries = Entries(plugin);

        Assert.Contains(entries.Single(entry => entry.Label == "Keyword · lnk"),
            SettingsWindowSearchExtensions.RankSearchResults("lnk", entries));
        Assert.Contains(entries.Single(entry => entry.Label == "Rule · *.lnk"),
            SettingsWindowSearchExtensions.RankSearchResults("*.lnk", entries));
    }

    [TestMethod]
    public void Append_DoesNotMaterializeArrayEditorsOrChangeStoredValues()
    {
        var (plugin, _, array) = CreateFilters();
        var stored = StoredFilters();

        _ = Entries(plugin);
        _ = Entries(plugin);

        Assert.IsFalse(array.HasLoadedArrayItems);
        Assert.IsFalse(array.IsDirty);
        Assert.IsFalse(plugin.HasPendingConfigEdits);
        Assert.AreEqual(stored, StoredFilters());
        Assert.IsNull(array.SelectedArrayItem);
    }

    [TestMethod]
    public void Append_UsesStagedRowEditsWithoutApplyingThem()
    {
        var (plugin, _, array) = CreateFilters();
        var stored = StoredFilters();
        var row = array.ArrayItems[0];
        row.Children.Single(field => field.SchemaField.Key == "Keyword").Value = "scripts";
        row.Children.Single(field => field.SchemaField.Key == "Hotkey").Value = "Alt+D2";
        row.Children.Single(field => field.SchemaField.Key == "Rule").Value = "*.ps1";

        var entries = Entries(plugin);

        Assert.IsNotNull(entries.SingleOrDefault(entry => entry.Label == "Hotkey · Alt+2"));
        Assert.IsNotNull(entries.SingleOrDefault(entry => entry.Label == "Rule · *.ps1"));
        Assert.IsTrue(entries.All(entry => entry.SectionLabel.EndsWith(" › scripts", StringComparison.Ordinal)));
        Assert.IsFalse(entries.Any(entry => entry.SearchText.Contains("*.lnk", StringComparison.Ordinal)));
        Assert.AreSame(row, array.ArrayItems[0]);
        Assert.IsTrue(array.IsDirty);
        Assert.IsTrue(plugin.HasPendingConfigEdits);
        Assert.AreEqual(stored, StoredFilters());
    }

    [StaTestMethod]
    public void Activate_SelectsMatchingArrayRowAndItsHotkeyField()
    {
        var (plugin, group, array) = CreateFilters(Row("doc", "Ctrl+D2", "*.pdf"), Row("lnk", "Alt+D1", "*.lnk"));
        var vm = SettingsVm(plugin);
        vm.Plugins.IsRuntimeStatusTab = true;
        var entry = SettingsWindowSearchExtensions.BuildAllEntries(vm)
            .Single(result => result.Label == "Hotkey · Alt+1");
        Assert.IsFalse(array.HasLoadedArrayItems);

        entry.Activate!(vm);

        Assert.AreSame(plugin, vm.Plugins.SelectedPlugin);
        Assert.IsFalse(vm.Plugins.IsRuntimeStatusTab);
        Assert.IsTrue(plugin.IsConfigTab);
        Assert.AreSame(group, plugin.SelectedConfigGroup);
        Assert.AreSame(array.ArrayItems[1], array.SelectedArrayItem);
        Assert.AreSame(array.ArrayItems[1].Children.Single(field => field.SchemaField.Key == "Hotkey"),
            entry.Reveal!.ResolveTarget!());
        Assert.IsFalse(plugin.HasPendingConfigEdits);
    }

    [StaTestMethod]
    public void Activate_AfterCleanEditorsWereReleased_ResolvesTheCurrentField()
    {
        var (plugin, group, array) = CreateFilters();
        var vm = SettingsVm(plugin);
        plugin.IsConfigTab = true;
        var previousField = array.ArrayItems[0].Children.Single(field => field.SchemaField.Key == "Rule");
        var entry = Entries(plugin).Single(result => result.Label == "Rule · *.lnk");
        plugin.IsConfigTab = false;
        Assert.IsFalse(group.HasLoadedChildren);

        entry.Activate!(vm);

        var currentArray = group.Children.Single(field => field.SchemaField.Key == "Filters");
        var currentField = currentArray.ArrayItems[0].Children.Single(field => field.SchemaField.Key == "Rule");
        Assert.AreNotSame(previousField, currentField);
        Assert.AreSame(currentField, entry.Reveal!.ResolveTarget!());
        Assert.AreSame(currentArray.ArrayItems[0], currentArray.SelectedArrayItem);
    }

    [StaTestMethod]
    public void Activate_ScalarGroupChildAfterEditorsWereReleased_ResolvesTheCurrentField()
    {
        var group = new PluginConfigFieldViewModel(PluginId, new PluginConfigField
        {
            Key = "Launcher", LabelKey = "Launcher", FieldType = ConfigFieldType.Group,
            SubFields = [new() { Key = "Name", LabelKey = "Launcher name", FieldType = ConfigFieldType.Text }]
        }, _settings);
        var plugin = Plugin([group]);
        var vm = SettingsVm(plugin);
        plugin.IsConfigTab = true;
        var previousField = group.Children.Single();
        var entry = SettingsWindowSearchExtensions.BuildAllEntries(vm).Single(result => result.Label == "Launcher name");
        plugin.IsConfigTab = false;
        Assert.IsFalse(group.HasLoadedChildren);

        entry.Activate!(vm);

        Assert.AreNotSame(previousField, group.Children.Single());
        Assert.AreSame(group.Children.Single(), entry.Reveal!.ResolveTarget!());
        Assert.AreSame(group, plugin.SelectedConfigGroup);
    }

    [StaTestMethod]
    public void BuildAllEntries_CanonicalCatalog_ExcludesValueRowsAndKeepsPositionsAcrossEdits()
    {
        var (plugin, _, array) = CreateFilters();
        var vm = SettingsVm(plugin);
        var canonical = SettingsWindowSearchExtensions.BuildAllEntries(vm, evaluateConditionalVisibility: false);
        var live = SettingsWindowSearchExtensions.BuildAllEntries(vm);
        Assert.IsFalse(canonical.Any(entry => entry.Label.StartsWith("Hotkey ·", StringComparison.Ordinal)));
        Assert.IsNotNull(live.SingleOrDefault(entry => entry.Label == "Hotkey · Alt+1"));
        Assert.IsFalse(array.HasLoadedArrayItems);

        array.ArrayItems[0].Children.Single(field => field.SchemaField.Key == "Keyword").Value = "edited keyword";
        array.AddCommand.Execute(null);
        var after = SettingsWindowSearchExtensions.BuildAllEntries(vm, evaluateConditionalVisibility: false);

        CollectionAssert.AreEqual(canonical.Select(entry => (entry.Label, entry.SectionLabel, entry.Section)).ToArray(),
            after.Select(entry => (entry.Label, entry.SectionLabel, entry.Section)).ToArray());
        Assert.IsFalse(after.Any(entry => entry.SearchText.Contains("edited keyword", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void Append_AndScalarText_DoNotExposeSensitiveValues()
    {
        var sensitiveKeys = new[] { "Password", "ClientSecret", "ApiKey", "api_key", "AccessToken", "pin", "ReceivePin" };
        var fields = sensitiveKeys.Select(key => new PluginConfigField
        {
            Key = key, LabelKey = key, FieldType = ConfigFieldType.Text,
            DefaultValue = "private-value-for-search-test"
        }).ToList();
        var array = new PluginConfigFieldViewModel(PluginId, new PluginConfigField
        {
            Key = "Credentials", LabelKey = "Credentials", FieldType = ConfigFieldType.Array,
            SubFields = fields,
            DefaultValue = new List<object>
            {
                sensitiveKeys.ToDictionary(key => key, _ => (object)"private-value-for-search-test")
            }
        }, _settings);
        var sensitiveArray = new PluginConfigFieldViewModel(PluginId, new PluginConfigField
        {
            Key = "ApiKeys", LabelKey = "API keys", FieldType = ConfigFieldType.Array,
            SubFields = [new() { Key = "Value", LabelKey = "Value", FieldType = ConfigFieldType.Text }],
            DefaultValue = new List<object>
            {
                new Dictionary<string, object> { ["Value"] = "private-value-for-search-test" }
            }
        }, _settings);
        var plugin = Plugin([array, sensitiveArray]);

        var entries = Entries(plugin);

        Assert.IsFalse(entries.Any(entry => (entry.Label + entry.SectionLabel + entry.SearchText)
            .Contains("private-value-for-search-test", StringComparison.Ordinal)));
        foreach (var schema in fields)
            Assert.IsFalse(SettingsSearchPluginEntries.Text(new PluginConfigFieldViewModel(PluginId, schema, _settings))
                .Contains("private-value-for-search-test", StringComparison.Ordinal));
        Assert.IsFalse(array.HasLoadedArrayItems);
    }

    [TestMethod]
    public void Append_ScalarArrayValues_AreSearchableWithoutCreatingEditors()
    {
        var array = new PluginConfigFieldViewModel(PluginId, new PluginConfigField
        {
            Key = "Folders", LabelKey = "Folders", FieldType = ConfigFieldType.Array,
            DefaultValue = new List<string> { @"C:\Tools\Launchers", @"D:\Documents" }
        }, _settings);
        var entries = Entries(Plugin([array]));

        Assert.HasCount(1, SettingsWindowSearchExtensions.RankSearchResults("Launchers", entries));
        Assert.IsFalse(array.HasLoadedArrayItems);
        Assert.IsFalse(array.IsDirty);
    }

    [TestMethod]
    public void Enumerate_LargeArray_ReadsOnlyRowsNeededForTheNextResult()
    {
        var rowsRead = 0;
        IEnumerable<object> Rows()
        {
            for (var index = 0; index < 10_000; index++)
            {
                rowsRead++;
                yield return Row("row " + index, "Alt+D1", "*.lnk");
            }
        }
        var array = new PluginConfigFieldViewModel(PluginId, new PluginConfigField
        {
            Key = "Filters", LabelKey = "Filters", FieldType = ConfigFieldType.Array,
            DefaultValue = Rows(),
            SubFields = [new() { Key = "Hotkey", LabelKey = "Hotkey", FieldType = ConfigFieldType.Hotkey }]
        }, _settings);
        var entries = SettingsSearchPluginEntries.Enumerate(Plugin([array]), "Plugins");
        Assert.AreEqual(0, rowsRead);

        using var iterator = entries.GetEnumerator();
        Assert.IsTrue(iterator.MoveNext());
        Assert.AreEqual("Hotkey · Alt+1", iterator.Current.Label);
        Assert.AreEqual(1, rowsRead);
        Assert.IsTrue(iterator.MoveNext());
        Assert.AreEqual(2, rowsRead);
        Assert.IsFalse(array.HasLoadedArrayItems);
    }

    [TestMethod]
    public void Enumerate_LargeJsonArray_LeavesRawValuesAndEditorsUnmaterialized()
    {
        var (plugin, _, array) = CreateFilters(Enumerable.Range(0, 10_000)
            .Select(index => Row("row " + index, "Alt+D1", "*.lnk")).ToArray());
        var raw = _settings.PluginSettings[PluginId]["Filters"];
        Assert.IsInstanceOfType<JsonElement>(raw);

        using var iterator = SettingsSearchPluginEntries.Enumerate(plugin, "Plugins").GetEnumerator();
        Assert.IsTrue(iterator.MoveNext());
        Assert.AreEqual("Keyword · row 0", iterator.Current.Label);
        Assert.IsTrue(iterator.MoveNext());
        Assert.AreEqual("Hotkey · Alt+1", iterator.Current.Label);
        Assert.AreSame(raw, array.SearchValue);
        Assert.IsFalse(array.HasLoadedArrayItems);
        Assert.IsFalse(plugin.HasPendingConfigEdits);
    }

    [TestMethod]
    public void Enumerate_NestedJsonContainers_ReadsValuesAndCaseInsensitiveKeys()
    {
        var raw = JsonSerializer.SerializeToElement(new[]
        {
            new { name = "Nested row", options = new { hotkey = "Alt+D1", paths = new[] { @"D:\Scripts" }, empty = (string?)null } }
        });
        var array = new PluginConfigFieldViewModel(PluginId, new PluginConfigField
        {
            Key = "Nested", LabelKey = "Nested", FieldType = ConfigFieldType.Array, DefaultValue = raw,
            SubFields = [
                new() { Key = "Name", LabelKey = "Name", FieldType = ConfigFieldType.Text },
                new() { Key = "Options", LabelKey = "Options", FieldType = ConfigFieldType.Object, SubFields = [
                    new() { Key = "Hotkey", LabelKey = "Hotkey", FieldType = ConfigFieldType.Hotkey },
                    new() { Key = "Paths", LabelKey = "Paths", FieldType = ConfigFieldType.Array },
                    new() { Key = "Empty", LabelKey = "Default", FieldType = ConfigFieldType.Text, DefaultValue = "fallback" }
                ] }
            ]
        }, _settings);

        var entries = Entries(Plugin([array]));

        Assert.IsNotNull(entries.SingleOrDefault(entry => entry.Label == "Hotkey · Alt+1"));
        Assert.IsNotNull(entries.SingleOrDefault(entry => entry.Label == @"Paths · D:\Scripts"));
        Assert.IsNotNull(entries.SingleOrDefault(entry => entry.Label == "Default · fallback"));
        Assert.IsTrue(entries.All(entry => entry.SectionLabel.Contains(" › Nested row", StringComparison.Ordinal)));
        Assert.IsInstanceOfType<JsonElement>(array.SearchValue);
        Assert.IsFalse(array.HasLoadedArrayItems);
    }

    private (PluginInfoViewModel Plugin, PluginConfigFieldViewModel Group, PluginConfigFieldViewModel Array)
        CreateFilters(params Dictionary<string, object>[] rows)
    {
        if (rows.Length == 0) rows = [Row("lnk", "Alt+D1", "*.lnk")];
        _settings.SetPluginSetting(PluginId, "Filters", JsonSerializer.SerializeToElement(rows));
        var group = new PluginConfigFieldViewModel(PluginId, new PluginConfigField
        {
            Key = "FilterGroup", LabelKey = "Filter configuration", FieldType = ConfigFieldType.Group,
            SubFields = [new PluginConfigField
            {
                Key = "Filters", LabelKey = "Filter rows", FieldType = ConfigFieldType.Array,
                SubFields = [
                    new() { Key = "Keyword", LabelKey = "Keyword", FieldType = ConfigFieldType.Text },
                    new() { Key = "Hotkey", LabelKey = "Hotkey", FieldType = ConfigFieldType.Hotkey },
                    new() { Key = "Rule", LabelKey = "Rule", FieldType = ConfigFieldType.Text }
                ]
            }]
        }, _settings);
        return (Plugin([group]), group, group.Children.Single());
    }

    private static Dictionary<string, object> Row(string keyword, string hotkey, string rule) => new()
    {
        ["Keyword"] = keyword, ["Hotkey"] = hotkey, ["Rule"] = rule
    };

    private string StoredFilters() =>
        JsonSerializer.Serialize(_settings.GetPluginSetting<object?>(PluginId, "Filters", null));

    private static PluginInfoViewModel Plugin(List<PluginConfigFieldViewModel> fields) =>
        new("Search test plugin", "1.0", "SearchTest.dll", "1.0", [], fields);

    private static List<SettingsSearchResultItem> Entries(PluginInfoViewModel plugin)
    {
        var entries = new List<SettingsSearchResultItem>();
        SettingsSearchPluginEntries.Append(entries, plugin, "Plugins");
        return entries;
    }

    private SettingsViewModel SettingsVm(PluginInfoViewModel plugin)
    {
        _settingsVm = new SettingsViewModel();
        _settingsVm.Plugins.Plugins.Clear();
        _settingsVm.Plugins.Plugins.Add(plugin);
        return _settingsVm;
    }
}
