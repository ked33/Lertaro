using Lertaro.Plugins.CoreExtensions.Models;

namespace Lertaro.Plugins.CoreExtensions.Providers.QueryTokens;

// Resolves a snapshot's references once per rule, with bounded work even for a branching reference graph.
internal sealed class CustomFilterRuleResolver
{
    private const int MaxDepth = 32;
    private const int MaxTokens = 4096;
    private const int MaxCharacters = 65_536;
    private readonly Dictionary<string, CustomFilterItem> _filters = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _prefix;
    private readonly bool _allowDisabledReferences;

    internal CustomFilterRuleResolver(IReadOnlyList<CustomFilterItem> filters, string prefix, bool allowDisabledReferences = false)
    {
        _prefix = string.IsNullOrEmpty(prefix) ? "@" : prefix;
        _allowDisabledReferences = allowDisabledReferences;
        foreach (var filter in filters)
        {
            if (!string.IsNullOrWhiteSpace(filter.Keyword))
            {
                var key = filter.Keyword.Trim();
                if (!_filters.TryGetValue(key, out var current) || (!current.Enabled && filter.Enabled))
                    _filters[key] = filter;
            }
        }
    }

    public static string Expand(string? rule, IReadOnlyList<CustomFilterItem> filters, string prefix,
        bool allowDisabledReferences = false) => new CustomFilterRuleResolver(filters, prefix, allowDisabledReferences).Expand(rule, out _);

    internal string Expand(string? rule, out string? errorKey)
    {
        var expanded = new List<string>();
        var output = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var completed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tokens = 0;
        var characters = 0;
        var outputCharacters = 0;
        string? error = null;
        var valid = Visit(rule, 0);
        errorKey = error ?? (expanded.Count == 0 ? "CoreExtensions_CustomFilter_RuleEmpty" : null);
        return valid && errorKey == null ? string.Join("; ", expanded) : string.Empty;

        bool Visit(string? currentRule, int depth)
        {
            if (string.IsNullOrWhiteSpace(currentRule)) return true;
            if (depth > MaxDepth || currentRule.Length > MaxCharacters - characters)
                return Fail("CoreExtensions_CustomFilter_RuleTooComplex");
            characters += currentRule.Length;
            foreach (var token in currentRule.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (++tokens > MaxTokens) return Fail("CoreExtensions_CustomFilter_RuleTooComplex");
                if (!token.StartsWith(_prefix, StringComparison.OrdinalIgnoreCase))
                {
                    if (output.Add(token))
                    {
                        var added = token.Length + (expanded.Count == 0 ? 0 : 2);
                        if (added > MaxCharacters - outputCharacters)
                            return Fail("CoreExtensions_CustomFilter_RuleTooComplex");
                        outputCharacters += added;
                        expanded.Add(token);
                    }
                    continue;
                }

                var name = token[_prefix.Length..].Trim();
                if (!_filters.TryGetValue(name, out var referenced))
                    return Fail("CoreExtensions_CustomFilter_RuleMissingReference");
                if (!_allowDisabledReferences && !referenced.Enabled) continue;
                if (active.Contains(name)) return Fail("CoreExtensions_CustomFilter_RuleCycle");
                if (completed.Contains(name)) continue;
                active.Add(name);
                if (!Visit(referenced.Rule, depth + 1)) return false;
                active.Remove(name);
                completed.Add(name);
            }
            return true;
        }

        bool Fail(string key)
        {
            error = key;
            return false;
        }
    }
}
