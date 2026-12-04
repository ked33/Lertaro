using Lertaro.App.Helpers;
using Lertaro.App.Services.Plugin;
using Lertaro.App.ViewModels.Settings.Plugins;
using Lertaro.Core;
using Lertaro.PluginSdk.Abstractions;
using Lertaro.PluginSdk.Abstractions.Plugins;
using Lertaro.PluginSdk.Services;

namespace Lertaro.App.Tests.Helpers;

[TestClass]
[DoNotParallelize]
public sealed class SearchFilterShortcutValidationTests
{
    private const string PluginId = "Lertaro.Plugins.CoreExtensions";
    private List<IQueryTokenProvider> _providers = null!;
    private IQueryTokenProvider[] _savedProviders = [];
    private Func<string, string, object?, object?>? _savedReader;
    private HotkeyPageSettings _savedHotkeys = null!;
    private readonly UserSettings _settings = new();
    private readonly FilterProvider _provider = new();

    [TestInitialize]
    public void Initialize()
    {
        _providers = (List<IQueryTokenProvider>)PluginManager.Instance.AllQueryTokenProviders;
        _savedProviders = _providers.ToArray();
        _providers.Clear();
        _providers.Add(_provider);
        _savedReader = PluginSettingsService.GetSettingFunc;
        PluginSettingsService.GetSettingFunc = (plugin, key, fallback) => _settings.GetPluginSetting(plugin, key, fallback);
        _savedHotkeys = UserSettings.Load().Hotkeys;
        UserSettings.Load().Hotkeys = new();
    }

    [TestCleanup]
    public void Cleanup()
    {
        _providers.Clear();
        _providers.AddRange(_savedProviders);
        PluginSettingsService.GetSettingFunc = _savedReader;
        UserSettings.Load().Hotkeys = _savedHotkeys;
    }

    [TestMethod]
    [DataRow(null, true)]
    [DataRow("", true)]
    [DataRow("Alt+D2", true)]
    [DataRow("Alt+1", false)]
    [DataRow("D2", false)]
    [DataRow("Alt+unknown", false)]
    public void ClearHotkey_ValidatesCanonicalConflictsAndAllowsDisabling(string? hotkey, bool valid)
    {
        var error = SearchFilterShortcutValidation.ValidateClearHotkey(hotkey, _provider.Filters, _ => null);
        if (valid) Assert.IsNull(error);
        else Assert.IsNotNull(error);
    }

    [TestMethod]
    public void ClearHotkey_RejectsReservedBinding() => Assert.IsNotNull(SearchFilterShortcutValidation.ValidateClearHotkey("Alt+D2", [], _ => "Action"));

    [TestMethod]
    public void Pending_UnrelatedPluginEditAllowsLegacyOverlapAndKeepsEditorsUnloaded()
    {
        var clear = ClearField();
        var rows = FilterField();
        var sibling = new PluginConfigFieldViewModel(PluginId, new() { Key = "Other", FieldType = ConfigFieldType.Text }, _settings);
        sibling.Value = "edited";

        Assert.IsNull(SearchFilterShortcutValidation.ValidatePending([Plugin(clear, rows, sibling)], new()));
        Assert.IsFalse(rows.HasLoadedArrayItems);
        Assert.IsFalse(clear.IsDirty);
        Assert.IsNull(SearchFilterShortcutValidation.ValidatePending(null, new()));
    }

    [TestMethod]
    public void Pending_EditingAllBindingRejectsOverlapButAllowsRebindingOrClearing()
    {
        var clear = ClearField();
        var plugin = Plugin(clear);
        clear.Value = "Alt+1";
        Assert.IsNotNull(SearchFilterShortcutValidation.ValidatePending([plugin], new()));
        clear.Value = "Alt+D2";
        Assert.IsNull(SearchFilterShortcutValidation.ValidatePending([plugin], new()));
        clear.Value = "";
        Assert.IsNull(SearchFilterShortcutValidation.ValidatePending([plugin], new()));
    }

    [TestMethod]
    public void Pending_EditingFilterBindingRejectsOverlapWithAll()
    {
        var rows = FilterField();
        rows.ArrayItems[0].Children.Single(child => child.SchemaField.Key == "Hotkey").Value = "Alt+1";

        Assert.IsNotNull(SearchFilterShortcutValidation.ValidatePending([Plugin(ClearField(), rows)], new()));
    }

    [TestMethod]
    public void Pending_NewBuiltinConflictIsRejectedButExistingConflictAllowsUnrelatedSaves()
    {
        _provider.Filters = [];
        var pending = new HotkeyPageSettings { CycleCategoryHotkey = "Alt+D1" };
        Assert.IsNotNull(SearchFilterShortcutValidation.ValidatePending(null, pending));

        UserSettings.Load().Hotkeys.CycleCategoryHotkey = "Alt+D1";
        Assert.IsNull(SearchFilterShortcutValidation.ValidatePending(null, pending));
    }

    [TestMethod]
    public void Pending_NewCustomActionConflictIsRejected()
    {
        _provider.Filters = [];
        var actions = new PluginConfigFieldViewModel("Lertaro.Plugins.CustomActions", new()
        {
            Key = "Actions", FieldType = ConfigFieldType.Array,
            DefaultValue = Array.Empty<object>(),
            SubFields = [new() { Key = "Hotkey", FieldType = ConfigFieldType.Hotkey }, new() { Key = "Title", FieldType = ConfigFieldType.Text }]
        }, _settings);
        actions.AddCommand.Execute(null);
        actions.ArrayItems[0].Children.Single(child => child.SchemaField.Key == "Hotkey").Value = "Alt+D1";
        actions.ArrayItems[0].Children.Single(child => child.SchemaField.Key == "Title").Value = "Action";

        Assert.IsNotNull(SearchFilterShortcutValidation.ValidatePending([Plugin(actions)], new()));
    }

    [TestMethod]
    public void Pending_ExistingCustomActionConflictAllowsUnrelatedSaves()
    {
        _provider.Filters = [];
        _settings.SetPluginSetting("Lertaro.Plugins.CustomActions", "Actions",
            new[] { new { Hotkey = "Alt+D1", Title = "Action" } });

        Assert.IsNull(SearchFilterShortcutValidation.ValidatePending(null, new()));
    }

    private PluginConfigFieldViewModel ClearField() => new(PluginId, new()
    {
        Key = "CustomFilterAllHotkey", FieldType = ConfigFieldType.Hotkey, DefaultValue = "Alt+D1", RequireModifier = true
    }, _settings);

    private PluginConfigFieldViewModel FilterField() => new(PluginId, new()
    {
        Key = "CustomFilters", FieldType = ConfigFieldType.Array,
        DefaultValue = new[] { new Dictionary<string, object?> { ["Keyword"] = "lnk", ["Hotkey"] = "Alt+D1", ["Rule"] = "*.lnk" } },
        SubFields =
        [
            new() { Key = "Keyword", FieldType = ConfigFieldType.Text },
            new() { Key = "Hotkey", FieldType = ConfigFieldType.Hotkey },
            new() { Key = "Rule", FieldType = ConfigFieldType.Text }
        ]
    }, _settings);

    private static PluginInfoViewModel Plugin(params PluginConfigFieldViewModel[] fields) => new("Test", "1", "plugin.dll", "1", [], [.. fields]);

    private sealed class FilterProvider : IQueryTokenProvider
    {
        internal SearchFilterShortcut[] Filters { get; set; } = [new("lnk", "Alt+D1", "@lnk", "*.lnk")];
        public IEnumerable<SearchFilterShortcut> GetFilterShortcuts() => Filters;
        public string? GetClearFilterHotkey() => "Alt+D1";
        public bool CanHandle(string token) => false;
        public Task<IReadOnlyList<ISearchResult>> ApplyAsync(string token, IReadOnlyList<ISearchResult> results) => Task.FromResult(results);
    }
}
