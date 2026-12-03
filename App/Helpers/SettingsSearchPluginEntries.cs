using System.Collections;
using System.Globalization;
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
        !sensitive && field.IsSimpleField && !field.IsButton ? ValueText(field.SchemaField, field.Value) : string.Empty,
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

    internal static void Append(List<SettingsSearchResultItem> results, PluginInfoViewModel plugin, string breadcrumb)
    {
        foreach (var field in plugin.ConfigFields)
            Visit(field, [], breadcrumb);

        void Visit(PluginConfigFieldViewModel field, Step[] parents, string parentBreadcrumb)
        {
            if (IsSensitive(field.SchemaField.Key)) return;
            var path = parents.Append(new Step(field.SchemaField.Key)).ToArray();
            if (field.IsArray)
                Walk(field.SchemaField, field.LocalValueStore, field, path, parentBreadcrumb, addSelf: false);
            else
                foreach (var child in field.Children)
                    Visit(child, path, parentBreadcrumb + " › " + field.Label);
        }

        void Walk(PluginConfigField schema, object? raw, PluginConfigFieldViewModel? live,
            Step[] path, string parentBreadcrumb, bool addSelf)
        {
            if (IsSensitive(schema.Key) && schema.SubFields is { Count: > 0 }) return;
            var label = Translate(schema.LabelKey);
            if (string.IsNullOrWhiteSpace(label)) label = schema.Key;
            var value = ConfigValueHelper.UnpackValue(live?.LocalValueStore ?? raw ?? schema.DefaultValue);
            if (schema.FieldType == ConfigFieldType.Array)
            {
                var loaded = live?.HasLoadedArrayItems == true ? live.ArrayItems : null;
                var rows = loaded != null
                    ? loaded.Select(row => row.GetValue())
                    : (value as IEnumerable)?.Cast<object?>() ?? [];
                var index = 0;
                foreach (var rawRow in rows)
                {
                    var row = loaded?[index];
                    var rowValue = ConfigValueHelper.UnpackValue(rawRow);
                    var rowPath = path[..^1].Append(new Step(schema.Key, index)).ToArray();
                    var rowTitle = RowTitle(schema, rowValue, index);
                    var rowBreadcrumb = parentBreadcrumb + " › " + label + " › " + rowTitle;
                    if (schema.SubFields is { Count: > 0 })
                    {
                        var values = rowValue as IDictionary;
                        foreach (var child in schema.SubFields)
                            Walk(child, values?[child.Key], row?.Children.FirstOrDefault(f => f.SchemaField.Key == child.Key),
                                rowPath.Append(new Step(child.Key)).ToArray(), rowBreadcrumb, addSelf: true);
                    }
                    else
                    {
                        Add(label, rowBreadcrumb, ValueText(schema, rowValue), rowPath, schema);
                    }
                    index++;
                }
                return;
            }
            if (addSelf)
                Add(label, parentBreadcrumb, ValueText(schema, schema.SubFields is { Count: > 0 } ? null : value), path, schema);
            if (schema.SubFields is not { Count: > 0 }) return;
            var children = value as IDictionary;
            foreach (var child in schema.SubFields)
                Walk(child, children?[child.Key], live?.Children.FirstOrDefault(f => f.SchemaField.Key == child.Key),
                    path.Append(new Step(child.Key)).ToArray(), parentBreadcrumb + " › " + label, addSelf: true);
        }

        void Add(string label, string parentBreadcrumb, string value, Step[] path, PluginConfigField schema)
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
            results.Add(new SettingsSearchResultItem(caption, parentBreadcrumb, "Plugins", Activate,
                Reveal: new SettingsSearchDynamicReveal(string.Empty, plugin, ResolveTarget: () => target),
                SearchText: string.Join('\n', schema.Key, Translate(schema.DescriptionKey), value)));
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

    private static string RowTitle(PluginConfigField schema, object? value, int index)
    {
        if (value is IDictionary values && schema.SubFields != null)
            foreach (var child in schema.SubFields.Where(child => child.FieldType == ConfigFieldType.Text && !IsSensitive(child.Key)))
                if (values[child.Key] is string text && !string.IsNullOrWhiteSpace(text))
                    return text.Length <= 60 ? text : text[..60] + "…";
        return (index + 1).ToString(CultureInfo.CurrentCulture);
    }

    private static string Translate(string? key) => string.IsNullOrEmpty(key) ? string.Empty
        : TranslationManager.Instance.TryGet(key, out var text) ? text : key;
}
