using System.Security.Cryptography;
using System.Text;
using Lertaro.PluginSdk.Abstractions;
using Lertaro.PluginSdk.Abstractions.Plugins;
using Lertaro.PluginSdk.Helpers;
using Lertaro.PluginSdk.Services;

namespace Lertaro.Plugins.CoreExtensions.Providers.QueryTokens;

// Settings notifications replace the entire immutable projection. Opening a search window reuses its rules.
internal sealed class CustomFilterCatalog
{
    private static readonly object Gate = new();
    private static CustomFilterCatalog? _cached;
    private static Func<string, string, object?, object?>? _reader;

    internal string Prefix { get; }
    internal string? ClearFilterHotkey { get; }
    internal IReadOnlyList<SidebarFilterItem> Rows { get; }
    internal IReadOnlyList<SearchFilterShortcut> Shortcuts { get; }
    internal IReadOnlyDictionary<string, Func<ISearchResult, bool>> QueryPredicates { get; }

    static CustomFilterCatalog()
    {
        PluginSettingsService.SettingChanged += (pluginId, key) =>
        {
            if (pluginId == CustomFilterQueryTokenProvider.PluginId && key is
                CustomFilterQueryTokenProvider.SettingKey or CustomFilterQueryTokenProvider.PrefixSettingKey
                or CustomFilterQueryTokenProvider.LegacySidebarSettingKey or CustomFilterQueryTokenProvider.AllHotkeySettingKey)
                Invalidate();
        };
        TranslationService.CultureChanged += _ => Invalidate();
    }

    private static void Invalidate()
    {
        lock (Gate) _cached = null;
    }

    internal static CustomFilterCatalog Get()
    {
        // ponytail: one lock serializes cold snapshots; very large catalogs can build off-lock and publish by version.
        lock (Gate)
        {
            if (!ReferenceEquals(_reader, PluginSettingsService.GetSettingFunc))
            {
                _reader = PluginSettingsService.GetSettingFunc;
                _cached = null;
            }
            return _cached ??= new CustomFilterCatalog();
        }
    }

    private CustomFilterCatalog()
    {
        var filters = CustomFilterQueryTokenProvider.GetConfiguredFilters();
        Prefix = CustomFilterQueryTokenProvider.GetConfiguredPrefix();
        var clearHotkey = PluginSettingsService.GetSetting(CustomFilterQueryTokenProvider.PluginId,
            CustomFilterQueryTokenProvider.AllHotkeySettingKey, CustomFilterQueryTokenProvider.DefaultAllHotkey);
        ClearFilterHotkey = string.IsNullOrWhiteSpace(clearHotkey) ? null : clearHotkey.Trim();
        var rowResolver = new CustomFilterRuleResolver(filters, Prefix, allowDisabledReferences: true);
        var queryResolver = new CustomFilterRuleResolver(filters, Prefix);
        var compiled = new Dictionary<string, Func<ISearchResult, bool>>(StringComparer.OrdinalIgnoreCase);
        var keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<(SidebarFilterItem Row, long Order)>();
        var shortcuts = new List<SearchFilterShortcut>();
        var queryPredicates = new Dictionary<string, Func<ISearchResult, bool>>(StringComparer.OrdinalIgnoreCase);
        foreach (var filter in filters)
        {
            if (!filter.Enabled) continue;
            var keyword = filter.Keyword?.Trim() ?? string.Empty;
            SearchFilterShortcut? shortcut = null;
            if (keyword.Length > 0 && keywords.Add(keyword))
            {
                var queryRule = queryResolver.Expand(filter.Rule, out _);
                if (queryRule.Length > 0)
                {
                    queryPredicates.Add(keyword, Compile(queryRule));
                    if (!string.IsNullOrWhiteSpace(filter.Hotkey))
                    {
                        shortcut = new SearchFilterShortcut(keyword, filter.Hotkey, Prefix + keyword, queryRule);
                        shortcuts.Add(shortcut);
                    }
                }
            }

            if (!filter.ShowAsRow || string.IsNullOrWhiteSpace(filter.DisplayName)) continue;
            var rule = rowResolver.Expand(filter.Rule, out _);
            if (rule.Length == 0) continue;
            var id = RowId(keyword, filter.DisplayName, rule);
            if (shortcut != null) shortcuts[^1] = shortcut with { CategoryId = id };
            if (!ids.Add(id)) continue;
            rows.Add((new SidebarFilterItem
            {
                Id = id,
                DisplayName = filter.DisplayName,
                SearchKeywords = keyword.Length > 0 ? keyword : rule,
                FileTypeRule = rule,
                IconData = string.IsNullOrWhiteSpace(filter.Icon) ? null : filter.Icon.Trim(),
                MatchPredicate = Compile(rule)
            }, filter.ShowAsRowOrder));
        }
        // Missing metadata belongs to legacy rows: retain their original order ahead of new activations.
        Rows = rows.OrderBy(item => Math.Max(0, item.Order)).Select(item => item.Row).ToList();
        Shortcuts = shortcuts;
        QueryPredicates = queryPredicates;

        Func<ISearchResult, bool> Compile(string rule)
        {
            if (compiled.TryGetValue(rule, out var predicate)) return predicate;
            var matcher = new FileTypeFilter(rule);
            predicate = result => matcher.Matches(result.Name, result.IsDir);
            compiled.Add(rule, predicate);
            return predicate;
        }
    }

    private static string RowId(string keyword, string label, string rule)
    {
        // Include the rule for ambiguous/empty keywords too: deleting one row cannot select a different rule.
        var name = keyword.Length > 0 ? "keyword:" + keyword : "label:" + label.Trim();
        var identity = name.ToUpperInvariant() + "\0" + rule.ToUpperInvariant();
        return "Type_Custom_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }
}
