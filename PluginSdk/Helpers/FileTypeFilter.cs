using System.IO.Enumeration;
using System.Text.Json;

namespace Lertaro.PluginSdk.Helpers;

/// <summary>Expanded custom-filter rules, shared by the plugin and the index before result limits.</summary>
public sealed class FileTypeFilter
{
    // Internal transport envelope, not user rule syntax. NUL cannot occur in a Windows filename.
    private const string IntersectionPrefix = "\0Lertaro.FileTypeFilter.All:";
    private const int MaxIntersectionLength = 65_536;
    private const int MaxIntersectionRules = 32;
    private static readonly JsonSerializerOptions IntersectionJsonOptions = new() { MaxDepth = 2 };
    private readonly string[] _patterns = [];
    private readonly FileTypeFilter[]? _intersection;
    private readonly bool _files;
    private readonly bool _folders;

    public string Rule { get; }

    public FileTypeFilter(string rule)
    {
        Rule = rule;
        if (rule.StartsWith(IntersectionPrefix, StringComparison.Ordinal))
        {
            // Invalid or nested envelopes fail closed; their contents never become wildcard patterns.
            _intersection = TryReadIntersection(rule, out var rules)
                ? rules.Select(part => new FileTypeFilter(part)).ToArray() : [];
            return;
        }
        var patterns = new List<string>();
        foreach (var part in rule.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case ":f": case "folder": case "dir": _folders = true; break;
                case ":-f": case "file": _files = true; break;
                default:
                    patterns.Add(part.Contains('*') || part.Contains('?') ? part : $"*.{part.TrimStart('.')}");
                    break;
            }
        }
        _patterns = patterns.ToArray();
    }

    /// <summary>
    /// Combines independent filters with AND while preserving OR within each ordinary rule.
    /// Null means no constraint; an empty rule matches nothing. The returned rule can cross the
    /// existing search transport unchanged. Oversized or invalid intersections match nothing.
    /// </summary>
    public static string? IntersectRules(string? first, string? second)
    {
        if (first == null) return second;
        if (second == null) return first;
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second)) return string.Empty;
        if (first.Length > MaxIntersectionLength || second.Length > MaxIntersectionLength) return string.Empty;
        if (!ReadRules(first, out var left) || !ReadRules(second, out var right)) return string.Empty;
        var rules = left.Concat(right).Distinct(StringComparer.Ordinal).ToArray();
        if (rules.Length > MaxIntersectionRules) return string.Empty;
        if (rules.Length == 1) return rules[0];
        var combined = IntersectionPrefix + JsonSerializer.Serialize(rules);
        return combined.Length <= MaxIntersectionLength ? combined : string.Empty;
    }

    private static bool ReadRules(string rule, out string[] rules)
    {
        if (rule.StartsWith(IntersectionPrefix, StringComparison.Ordinal))
            return TryReadIntersection(rule, out rules);
        rules = [rule];
        return true;
    }

    private static bool TryReadIntersection(string rule, out string[] rules)
    {
        rules = [];
        if (rule.Length > MaxIntersectionLength) return false;
        try
        {
            var parsed = JsonSerializer.Deserialize<string[]>(rule.AsSpan(IntersectionPrefix.Length), IntersectionJsonOptions);
            if (parsed is not { Length: > 0 and <= MaxIntersectionRules }
                || parsed.Any(part => part == null || part.StartsWith(IntersectionPrefix, StringComparison.Ordinal)))
                return false;
            rules = parsed;
            return true;
        }
        catch (JsonException) { return false; }
    }

    public bool Matches(string name, bool isDirectory)
    {
        if (_intersection != null)
        {
            foreach (var filter in _intersection)
                if (!filter.Matches(name, isDirectory)) return false;
            return _intersection.Length > 0;
        }
        if (isDirectory) return _folders;
        if (_files) return true;
        foreach (var pattern in _patterns)
            if (FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true)) return true;
        return false;
    }
}
