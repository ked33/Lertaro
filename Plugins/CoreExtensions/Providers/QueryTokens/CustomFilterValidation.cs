using System.Text.Json;
using Lertaro.Plugins.CoreExtensions.Models;
using Lertaro.PluginSdk.Services;

namespace Lertaro.Plugins.CoreExtensions.Providers.QueryTokens;

internal static class CustomFilterValidation
{
    internal static string? Validate(IReadOnlyDictionary<string, object?> pending)
    {
        List<CustomFilterItem>? filters;
        try
        {
            filters = pending.TryGetValue(CustomFilterQueryTokenProvider.SettingKey, out var value)
                ? value switch
                {
                    List<CustomFilterItem> typed => typed,
                    JsonElement json => json.Deserialize<List<CustomFilterItem>>(),
                    null => [],
                    _ => JsonSerializer.SerializeToElement(value).Deserialize<List<CustomFilterItem>>()
                }
                : CustomFilterQueryTokenProvider.GetConfiguredFilters();
        }
        catch (JsonException) { return TranslationService.Get("CoreExtensions_CustomFilter_RuleInvalidConfiguration"); }
        if (filters == null || filters.Any(filter => filter == null))
            return TranslationService.Get("CoreExtensions_CustomFilter_RuleInvalidConfiguration");

        var prefix = pending.TryGetValue(CustomFilterQueryTokenProvider.PrefixSettingKey, out var rawPrefix)
            ? rawPrefix?.ToString() ?? "@"
            : CustomFilterQueryTokenProvider.GetConfiguredPrefix();
        var resolver = new CustomFilterRuleResolver(filters, prefix, allowDisabledReferences: true);
        var keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var filter in filters.Where(filter => filter.Enabled))
        {
            string? error;
            if (filter.ShowAsRow && string.IsNullOrWhiteSpace(filter.DisplayName))
                error = "CoreExtensions_CustomFilter_RuleNameRequired";
            else if (!string.IsNullOrWhiteSpace(filter.Keyword) && !keywords.Add(filter.Keyword.Trim()))
                error = "CoreExtensions_CustomFilter_RuleDuplicateKeyword";
            else
                resolver.Expand(filter.Rule, out error);
            if (error != null)
                return TranslationService.Format("CoreExtensions_CustomFilter_RuleError", filter.DisplayName, TranslationService.Get(error));
        }
        return null;
    }
}
