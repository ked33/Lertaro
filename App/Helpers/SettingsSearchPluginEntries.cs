using System.Collections;
using System.Globalization;
using System.Text.Json;
using Lertaro.App.Services;
using Lertaro.App.ViewModels.Settings;
using Lertaro.App.ViewModels.Settings.Plugins;
using Lertaro.Core;
using Lertaro.PluginSdk.Abstractions;

namespace Lertaro.App.Helpers;

// Reads array values without constructing every plugin's editor rows. Only activating a result opens
// its editor and selects its row; already materialized rows supply any unsaved edits instead.
internal static class SettingsSearchPluginEntries
{
    private readonly record struct Step(string Key, int Index = -1);

    internal static string Text(PluginConfigFieldViewModel field, bool sensitive = false) => string.Join('\n',
        field.SchemaField.Key, field.Description,
        !sensitive && field.IsSimpleField && !field.IsButton ? ValueText(field.SchemaField, field.SearchValue) : string.Empty,
        string.Join('\n', field.ChoiceItems.Select(option => option.Value + "\n" + option.Label)));

    internal static string ValueText(PluginConfigField schema, object? value)
    {
        if (IsSensitive(schema.Key)) return string.Empty;
        value = ConfigValueHelper.UnpackValue(value);
        if (value is IEnumerable sequence and not string)
            return string.Join('\n', sequence.Cast<object?>().Select(item => ValueText(schema, item)));
        var text = Convert.ToString(value, CultureInfo.CurrentCulture) ?? string.Empty;
        if (schema.FieldType == ConfigFieldType.Hotkey)
            return HotkeyStringFormat.ToDisplayText(text) + "\n" + text;
        if (schema.FieldType == ConfigFieldType.Choice)
        {
            var option = schema.ChoiceOptions?.FirstOrDefault(option => option.Value == text);
            return text + "\n" + Translate(option?.LabelKey ?? text);
        }
        return text;
    }

    internal static bool IsSensitive(string key) =>
        key.Contains("password", StringComparison.OrdinalIgnoreCase)
        || key.Contains("secret", StringComparison.OrdinalIgnoreCase)
        || key.Contains("apikey", StringComparison.OrdinalIgnoreCase)
        || key.Contains("api_key", StringComparison.OrdinalIgnoreCase)
        || key.EndsWith("token", StringComparison.OrdinalIgnoreCase)
        || key.Equals("pin", StringComparison.OrdinalIgnoreCase)
        || key.EndsWith("Pin", StringComparison.Ordinal);

    internal static void Append(List<SettingsSearchResultItem> results, PluginInfoViewModel plugin, string breadcrumb) =>
        results.AddRange(Enumerate(plugin, breadcrumb));

    internal static IEnumerable<SettingsSearchResultItem> Enumerate(PluginInfoViewModel plugin, string breadcrumb)
    {
        foreach (var field in plugin.ConfigFields)
            foreach (var entry in Visit(field, [], breadcrumb))
                yield return entry;

        IEnumerable<SettingsSearchResultItem> Visit(PluginConfigFieldViewModel field, Step[] parents, string parentBreadcrumb)
        {
            if (IsSensitive(field.SchemaField.Key)) yield break;
            var path = parents.Append(new Step(field.SchemaField.Key)).ToArray();
            if (field.IsArray)
            {
                foreach (var entry in Walk(field.SchemaField, null, field, path, parentBreadcrumb, addSelf: false))
                    yield return entry;
            }
            else
                foreach (var child in field.Children)
                    foreach (var entry in Visit(child, path, parentBreadcrumb + " › " + field.Label))
                        yield return entry;
        }

        IEnumerable<SettingsSearchResultItem> Walk(PluginConfigField schema, object? raw, PluginConfigFieldViewModel? live,
            Step[] path, string parentBreadcrumb, bool addSelf)
        {
            if (IsSensitive(schema.Key) && schema.SubFields is { Count: > 0 }) yield break;
            var label = Translate(schema.LabelKey);
            if (string.IsNullOrWhiteSpace(label)) label = schema.Key;
            if (schema.FieldType == ConfigFieldType.Array)
            {
                var loaded = live?.HasLoadedArrayItems == true ? live.ArrayItems : null;
                var rows = loaded?.Cast<object?>()
                    ?? ArrayValues(UnwrapNull(live?.SearchValue) ?? UnwrapNull(raw) ?? schema.DefaultValue);
                var index = 0;
                foreach (var rawRow in rows)
                {
                    var row = rawRow as PluginConfigArrayItemViewModel;
                    var rowValue = row == null ? rawRow : row.SimpleValueViewModel?.SearchValue;
                    var rowPath = path[..^1].Append(new Step(schema.Key, index)).ToArray();
                    var rowTitle = RowTitle(schema, rowValue, row, index);
                    var rowBreadcrumb = parentBreadcrumb + " › " + label + " › " + rowTitle;
                    if (schema.SubFields is { Count: > 0 })
                    {
                        foreach (var child in schema.SubFields)
                            foreach (var entry in Walk(child, ChildValue(rowValue, child.Key), row?.Children.FirstOrDefault(f => f.SchemaField.Key == child.Key),
                                rowPath.Append(new Step(child.Key)).ToArray(), rowBreadcrumb, addSelf: true))
                                yield return entry;
                    }
                    else
                    {
                        yield return Create(label, rowBreadcrumb, ValueText(schema, rowValue), rowPath, schema);
                    }
                    index++;
                }
                yield break;
            }
            var value = UnwrapNull(live?.SearchValue) ?? UnwrapNull(raw) ?? schema.DefaultValue;
            if (addSelf)
                yield return Create(label, parentBreadcrumb, ValueText(schema, schema.SubFields is { Count: > 0 } ? null : value), path, schema);
            if (schema.SubFields is not { Count: > 0 }) yield break;
            foreach (var child in schema.SubFields)
                foreach (var entry in Walk(child, ChildValue(value, child.Key),
                    live?.HasLoadedChildren == true ? live.Children.FirstOrDefault(f => f.SchemaField.Key == child.Key) : null,
                    path.Append(new Step(child.Key)).ToArray(), parentBreadcrumb + " › " + label, addSelf: true))
                    yield return entry;
        }

        SettingsSearchResultItem Create(string label, string parentBreadcrumb, string value, Step[] path, PluginConfigField schema)
        {
            object? target = null;
            void Activate(SettingsViewModel settings)
            {
                settings.Plugins.IsRuntimeStatusTab = false;
                settings.Plugins.SelectedPlugin = plugin;
                plugin.IsConfigTab = true;
                var group = plugin.ConfigGroups.FirstOrDefault(group => group.SchemaField.Key == path[0].Key);
                if (group != null) plugin.SelectedConfigGroup = group;
                target = ResolveTarget(plugin, path);
            }
            var displayValue = value.Split('\n', 2)[0].Trim();
            if (displayValue.Length > 100) displayValue = displayValue[..100] + "…";
            var caption = displayValue.Length == 0 ? label : $"{label} · {displayValue}";
            return new SettingsSearchResultItem(caption, parentBreadcrumb, "Plugins", Activate,
                Reveal: new SettingsSearchDynamicReveal(string.Empty, plugin, ResolveTarget: () => target),
                SearchText: string.Join('\n', schema.Key, Translate(schema.DescriptionKey), value));
        }
    }

    internal static PluginConfigFieldViewModel? ResolveField(IEnumerable<PluginConfigFieldViewModel> fields, PluginConfigField schema)
    {
        foreach (var field in fields)
        {
            if (ReferenceEquals(field.SchemaField, schema)) return field;
            if (ResolveField(field.Children, schema) is { } child) return child;
        }
        return null;
    }

    private static object? ResolveTarget(PluginInfoViewModel plugin, Step[] path)
    {
        IEnumerable<PluginConfigFieldViewModel> fields = plugin.ConfigFields;
        object? target = null;
        foreach (var step in path)
        {
            var field = fields.FirstOrDefault(field => field.SchemaField.Key == step.Key);
            if (field == null) break;
            target = field;
            if (step.Index >= 0)
            {
                if (step.Index >= field.ArrayItems.Count) break;
                var row = field.ArrayItems[step.Index];
                field.SelectedArrayItem = row;
                target = (object?)row.SimpleValueViewModel ?? field;
                fields = row.Children;
            }
            else fields = field.Children;
        }
        return target;
    }

    private static string RowTitle(PluginConfigField schema, object? value, PluginConfigArrayItemViewModel? row, int index)
    {
        if (schema.SubFields != null)
            foreach (var child in schema.SubFields.Where(child => child.FieldType == ConfigFieldType.Text && !IsSensitive(child.Key)))
            {
                var title = row == null ? ChildValue(value, child.Key)
                    : row.Children.FirstOrDefault(field => field.SchemaField.Key == child.Key)?.SearchValue;
                var text = title is JsonElement { ValueKind: JsonValueKind.String } json ? json.GetString() : title as string;
                if (!string.IsNullOrWhiteSpace(text))
                    return text.Length <= 60 ? text : text[..60] + "…";
            }
        return (index + 1).ToString(CultureInfo.CurrentCulture);
    }

    private static IEnumerable<object?> ArrayValues(object? value)
    {
        if (value is JsonElement { ValueKind: JsonValueKind.Array } json)
        {
            foreach (var row in json.EnumerateArray()) yield return row;
        }
        else if (value is IEnumerable values)
            foreach (var row in values) yield return row;
    }

    private static object? UnwrapNull(object? value) =>
        value is JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } ? null : value;

    private static object? ChildValue(object? value, string key)
    {
        if (value is IDictionary values) return values[key];
        if (value is JsonElement { ValueKind: JsonValueKind.Object } json)
        {
            if (json.TryGetProperty(key, out var child)) return child;
            foreach (var property in json.EnumerateObject())
                if (property.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) return property.Value;
        }
        return null;
    }

    private static string Translate(string? key) => string.IsNullOrEmpty(key) ? string.Empty
        : TranslationManager.Instance.TryGet(key, out var text) ? text : key;
}
