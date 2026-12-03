using System.Windows;
using System.Windows.Input;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Lertaro.App.Helpers;
using Lertaro.App.Services;
using Lertaro.App.ViewModels.Settings;
using Lertaro.App.ViewModels.Settings.Plugins;
using Lertaro.App.ViewModels.Settings.QuickPanel;
using Lertaro.Core;
using Lertaro.Core.SearchIndex;

namespace Lertaro.App;

// Provides the Settings title-bar search box and result popup. SettingsWindowSearchActivationHelper
// activates results.
internal static class SettingsWindowSearchExtensions
{
    private static readonly ConditionalWeakTable<SettingsWindow, SettingsWindowSearchController> SearchControllers = new();

    public static void CloseSearchPopup(this SettingsWindow window)
    {
        if (SearchControllers.TryGetValue(window, out var controller)) controller.Close();
        window.SearchResultsPopup.IsOpen = false;
        window.LstSearchResults.ItemsSource = null;
    }

    internal static string BuildBreadcrumb(SettingsSearchEntry entry)
    {
        var parts = new List<string> { TranslationManager.Instance[$"Settings_{entry.Section}"] };
        if (entry.TabLabelKey != null)
            parts.Add(TranslationManager.Instance[entry.TabLabelKey]);
        if (entry.SubTabLabelKey != null)
            parts.Add(TranslationManager.Instance[entry.SubTabLabelKey]);
        return string.Join(" › ", parts);
    }

    internal static List<SettingsSearchResultItem> BuildAllEntries(SettingsViewModel? vm, bool evaluateConditionalVisibility = true) => EnumerateEntries(vm, evaluateConditionalVisibility).ToList();

    internal static IEnumerable<SettingsSearchResultItem> EnumerateEntries(SettingsViewModel? vm, bool evaluateConditionalVisibility = true)
    {
        foreach (var entry in EnumerateRawEntries(vm, evaluateConditionalVisibility))
            yield return entry with { SearchText = NormalizeSearchText(string.Join('\n', entry.Label, entry.SectionLabel, entry.SearchText)) };
    }

    private static IEnumerable<SettingsSearchResultItem> EnumerateRawEntries(SettingsViewModel? vm, bool evaluateConditionalVisibility)
    {
        foreach (var entry in SettingsSearchIndex.Entries)
        {
            if (entry.IsVisible != null && (!evaluateConditionalVisibility || vm == null || !entry.IsVisible(vm)))
                continue;

            var values = vm != null && evaluateConditionalVisibility ? SettingsSearchValues.GetText(entry, vm) : string.Empty;
            yield return new SettingsSearchResultItem(TranslationManager.Instance[entry.LabelKey], BuildBreadcrumb(entry), entry.Section, entry.Activate, entry.TargetElementName,
                SearchText: string.Join('\n', entry.LabelKey, Description(entry.LabelKey), values));
        }

        var pluginsSectionLabel = TranslationManager.Instance["Settings_Plugins"];
        var plugins = vm?.Plugins.Plugins ?? (IEnumerable<PluginInfoViewModel>)PluginLoaderHelper.BuildPluginList(UserSettings.Load());
        // SDK navigation uses positions in the canonical list. The live page may sink disabled
        // plugins or change its display sort; retain its VM instances, but not that display order.
        foreach (var plugin in PluginLoaderHelper.SortForDisplay(plugins))
        {
            var capturedPlugin = plugin;
            void RevealPlugin(SettingsViewModel settings)
            {
                settings.Plugins.IsRuntimeStatusTab = false;
                settings.Plugins.SelectedPlugin = capturedPlugin;
                capturedPlugin.IsConfigTab = false;
            }

            yield return new SettingsSearchResultItem(plugin.Name, pluginsSectionLabel, "Plugins", RevealPlugin,
                Reveal: new SettingsSearchDynamicReveal("PluginsList", capturedPlugin),
                SearchText: string.Join('\n', plugin.Description, plugin.DllFileName, plugin.Version));

            foreach (var component in plugin.RawComponents)
            {
                yield return new SettingsSearchResultItem(component.DisplayName, $"{pluginsSectionLabel} › {plugin.Name}", "Plugins", RevealPlugin,
                    Reveal: new SettingsSearchDynamicReveal("PluginDetailsCard/ComponentList", component),
                    SearchText: component.Description);
            }

            var configTabLabel = TranslationManager.Instance["Common_Configure"];

            IEnumerable<SettingsSearchResultItem> ConfigFields(IEnumerable<PluginConfigFieldViewModel> fields, string parentBreadcrumb, PluginConfigFieldViewModel? ownerGroup = null, bool sensitive = false)
            {
                foreach (var field in fields)
                {
                    // Keep the top-level tab as the reveal target even when the schema nests a
                    // second Group inside it. The nested group is only a visual section, not one of
                    // PluginInfoViewModel.ConfigGroups, so targeting it would leave the wrong tab
                    // selected after a settings search result is activated.
                    var currentGroup = field.IsGroup && ownerGroup == null ? field : ownerGroup;
                    var sensitiveValue = sensitive || SettingsSearchPluginEntries.IsSensitive(field.SchemaField.Key);
                    var label = field.Label;
                    if (!string.IsNullOrWhiteSpace(label))
                    {
                        var breadcrumb = string.IsNullOrWhiteSpace(field.GroupName) || field.IsGroup
                            ? parentBreadcrumb
                            : $"{parentBreadcrumb} › {field.GroupName}";

                        var capturedGroup = currentGroup;
                        object? target = null;
                        void RevealPluginConfig(SettingsViewModel settings)
                        {
                            settings.Plugins.IsRuntimeStatusTab = false;
                            settings.Plugins.SelectedPlugin = capturedPlugin;
                            capturedPlugin.IsConfigTab = true;
                            if (capturedGroup != null && capturedPlugin.ConfigGroups.Contains(capturedGroup))
                            {
                                capturedPlugin.SelectedConfigGroup = capturedGroup;
                            }
                            target = SettingsSearchPluginEntries.ResolveField(capturedPlugin.ConfigFields, field.SchemaField);
                        }

                        yield return new SettingsSearchResultItem(label, breadcrumb, "Plugins", RevealPluginConfig,
                            Reveal: new SettingsSearchDynamicReveal(string.Empty, field, ResolveTarget: () => target),
                            SearchText: vm != null && evaluateConditionalVisibility ? SettingsSearchPluginEntries.Text(field, sensitiveValue) : string.Empty);
                    }

                    if (field.Children is { Count: > 0 })
                    {
                        foreach (var child in ConfigFields(field.Children, parentBreadcrumb, currentGroup, sensitiveValue))
                            yield return child;
                    }
                }
            }

            if (plugin.ConfigFields is { Count: > 0 })
            {
                foreach (var entry in ConfigFields(plugin.ConfigFields, $"{pluginsSectionLabel} › {plugin.Name} › {configTabLabel}"))
                    yield return entry;
            }
        }

        var hotkeysSectionLabel = TranslationManager.Instance["Settings_Hotkeys"];
        var pluginActionsTabLabel = TranslationManager.Instance["Hotkeys_Tab_PluginActions"];
        var pluginActionGroups = vm?.Hotkeys.PluginActionGroups ?? (IEnumerable<PluginActionGroupViewModel>)HotkeyPluginActionGroupBuilder.Build(UserSettings.Load().Hotkeys.PluginActionHotkeys);
        foreach (var group in pluginActionGroups)
        {
            var capturedGroup = group;
            void SelectPluginActionsTab(SettingsViewModel v) => v.Hotkeys.SelectedTab = "PluginActions";

            yield return new SettingsSearchResultItem(group.PluginName, $"{hotkeysSectionLabel} › {pluginActionsTabLabel}", "Hotkeys", SelectPluginActionsTab,
                Reveal: new SettingsSearchDynamicReveal("PluginActionGroupsList", capturedGroup));

            foreach (var action in group.Items)
            {
                var searchLabel = string.IsNullOrWhiteSpace(action.HotkeyValue)
                    ? action.DisplayName
                    : $"{action.DisplayName} ({action.HotkeyValue})";

                yield return new SettingsSearchResultItem(searchLabel, $"{hotkeysSectionLabel} › {pluginActionsTabLabel} › {group.PluginName}", "Hotkeys", SelectPluginActionsTab,
                    Reveal: new SettingsSearchDynamicReveal("PluginActionGroupsList", capturedGroup, action));
            }
        }

        var quickPanelSectionLabel = TranslationManager.Instance["Settings_QuickPanel"];
        var quickPanelPluginTabsLabel = TranslationManager.Instance["QuickPanel_PluginTabs"];
        var quickPanelPluginTabs = vm?.QuickPanel.PluginTabs ?? QuickPanelPluginTabCatalog.Available(UserSettings.Load().QuickPanel);
        foreach (var pluginTab in quickPanelPluginTabs)
        {
            var capturedTab = pluginTab;
            void SelectPluginTabSection(SettingsViewModel v) => v.QuickPanel.SelectedSection = "PluginTabs";

            yield return new SettingsSearchResultItem(capturedTab.Name, $"{quickPanelSectionLabel} › {quickPanelPluginTabsLabel}", "QuickPanel", SelectPluginTabSection,
                Reveal: new SettingsSearchDynamicReveal("QuickPanelPluginTabsList", capturedTab));
        }

        // Keep the SDK's positional catalog unchanged. The window-only value rows are appended after
        // it, and carry their own navigation action rather than exposing a new positional index.
        if (vm != null && evaluateConditionalVisibility)
            foreach (var plugin in PluginLoaderHelper.SortForDisplay(plugins))
                foreach (var entry in SettingsSearchPluginEntries.Enumerate(plugin, $"{pluginsSectionLabel} › {plugin.Name} › {TranslationManager.Instance["Common_Configure"]}"))
                    yield return entry;
    }

    private static string Description(string key) => string.Join('\n',
        new[] { key + "Desc", key + "Hint", key.Replace("Label", "Desc", StringComparison.Ordinal), key.Replace("Title", "Hint", StringComparison.Ordinal) }
            .Distinct().Where(candidate => candidate != key)
            .Select(candidate => TranslationManager.Instance.TryGet(candidate, out var value) ? value : string.Empty));

    internal static string NormalizeSearchText(string text)
    {
        if (!text.Contains('+')) return text;
        text = Regex.Replace(text, @"\s*\+\s*", "+");
        text = Regex.Replace(text, @"(?<=\+)D(?=[0-9]\b)", "", RegexOptions.IgnoreCase);
        return Regex.Replace(text, @"\b(?:Control|Windows)(?=\+)",
            match => match.Value.Equals("Control", StringComparison.OrdinalIgnoreCase) ? "Ctrl" : "Win", RegexOptions.IgnoreCase);
    }

    public static void OnSettingsSearchTextChanged(this SettingsWindow window) =>
        SearchControllers.GetValue(window, key => new SettingsWindowSearchController(key)).Refresh();

    public static void OnSettingsSearchKeyDown(this SettingsWindow window, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (window.LstSearchResults.SelectedItem is SettingsSearchResultItem item)
                window.ActivateSearchResult(item);
            e.Handled = true;
        }
        else if (e.Key == Key.Down && window.LstSearchResults.Items.Count > 0)
        {
            window.LstSearchResults.SelectedIndex = (window.LstSearchResults.SelectedIndex + 1) % window.LstSearchResults.Items.Count;
            window.ScrollSelectedResultIntoView();
            e.Handled = true;
        }
        else if (e.Key == Key.Up && window.LstSearchResults.Items.Count > 0)
        {
            var count = window.LstSearchResults.Items.Count;
            window.LstSearchResults.SelectedIndex = (window.LstSearchResults.SelectedIndex - 1 + count) % count;
            window.ScrollSelectedResultIntoView();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            window.TxtSettingsSearch.Text = string.Empty;
            e.Handled = true;
        }
    }

    private static void ScrollSelectedResultIntoView(this SettingsWindow window)
    {
        if (window.LstSearchResults.SelectedItem != null)
            window.LstSearchResults.ScrollIntoView(window.LstSearchResults.SelectedItem);
    }

    public static void OnSettingsSearchResultsMouseUp(this SettingsWindow window, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is FrameworkElement { DataContext: SettingsSearchResultItem item })
            window.ActivateSearchResult(item);
    }

    internal static List<SettingsSearchResultItem> RankSearchResults(
        string query, IEnumerable<SettingsSearchResultItem> entries, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        query = NormalizeSearchText(query.Trim());
        if (query.Length == 0) return [];
        var fuzzy = FuzzyQuery.Parse(query);
        var matches = new List<(SettingsSearchResultItem Entry, int Index, bool Literal, double Weight)>();
        var index = 0;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var title = fuzzy.Rank(entry.Label);
            var text = entry.SearchText.Length == 0 ? entry.SectionLabel : entry.SearchText;
            var literal = entry.Label.Contains(query, StringComparison.OrdinalIgnoreCase)
                || text.Contains(query, StringComparison.OrdinalIgnoreCase);
            // A literal value already qualifies for the leading result tier. Scoring the entire
            // description/path list again only adds fuzzy work; keep title quality as its tie-break.
            var secondary = literal ? MatchRank.NoMatch : fuzzy.Rank(text);
            if (literal || title.IsMatch || secondary.IsMatch)
                matches.Add((entry, index, literal, Math.Max(title.Weight, secondary.Weight)));
            index++;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return matches.OrderByDescending(match => match.Literal).ThenByDescending(match => match.Weight)
            .ThenBy(match => match.Index).Select(match => match.Entry).ToList();
    }
}
