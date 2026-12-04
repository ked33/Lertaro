using Lertaro.PluginSdk.Abstractions;

namespace Lertaro.App.ViewModels.Settings.Plugins;

internal static class PluginConfigValidation
{
    internal static string? ValidatePending(IEnumerable<PluginInfoViewModel>? plugins)
    {
        if (plugins == null) return null;
        foreach (var plugin in plugins)
        {
            if (plugin.ValidateConfig == null || !plugin.HasPendingConfigEdits) continue;
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var field in plugin.ConfigFields) Collect(field, values);
            if (plugin.ValidateConfig(values) is { } error) return error;
        }
        return null;
    }

    private static void Collect(PluginConfigFieldViewModel field, Dictionary<string, object?> values)
    {
        if (!field.IsGroup)
        {
            if (field.FieldType is not (ConfigFieldType.CustomControl or ConfigFieldType.Button))
                values[field.SchemaField.Key] = PendingValue(field);
            return;
        }
        if (field.HasLoadedChildren)
        {
            foreach (var child in field.Children) Collect(child, values);
            return;
        }
        ReadUnloaded(field.SchemaField.SubFields, field, values);
    }

    private static object? PendingValue(PluginConfigFieldViewModel field)
    {
        // Drag reordering marks a loaded array dirty before its raw store is serialized by Commit.
        if (field.IsArray && field.HasLoadedArrayItems)
            return field.ArrayItems.Select(item => item.GetValue()).ToList();
        if (field.IsObject && field.HasLoadedChildren)
            return field.Children.ToDictionary(child => child.SchemaField.Key, PendingValue, StringComparer.OrdinalIgnoreCase);
        var value = field.SearchValue;
        return field.SchemaField.RequireNonEmpty && (value == null || value is string text && string.IsNullOrWhiteSpace(text))
            ? field.SchemaField.DefaultValue : value;
    }

    // Read raw persisted values without constructing editors for groups the user never opened.
    private static void ReadUnloaded(IEnumerable<PluginConfigField>? fields, PluginConfigFieldViewModel owner,
        Dictionary<string, object?> values)
    {
        if (fields == null) return;
        foreach (var field in fields)
        {
            if (field.FieldType == ConfigFieldType.Group) ReadUnloaded(field.SubFields, owner, values);
            else if (field.FieldType is not (ConfigFieldType.CustomControl or ConfigFieldType.Button))
                values[field.Key] = field.GetValue != null
                    ? field.GetValue() ?? field.DefaultValue
                    : owner.Settings.GetPluginSetting(owner.PluginId, field.Key, field.DefaultValue);
        }
    }
}
