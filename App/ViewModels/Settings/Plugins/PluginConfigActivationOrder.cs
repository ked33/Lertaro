using Lertaro.PluginSdk.Abstractions;

namespace Lertaro.App.ViewModels.Settings.Plugins;

// Only opt-in arrays retain this one host-owned metadata value; it is not an editable schema field.
internal static class PluginConfigActivationOrder
{
    internal static string? FieldKey(PluginConfigField schema) =>
        schema.ActivationOrderField is { Length: > 0 } key
        && schema.SubFields is { } fields
        && fields.Any(field => field.Key == key && field.FieldType == ConfigFieldType.Boolean)
        && !fields.Any(field => field.Key == key + "Order") ? key : null;

    internal static long Read(object? value) => value switch
    {
        long number when number > 0 => number,
        int number when number > 0 => number,
        _ => 0
    };

    internal static void Normalize(IEnumerable<PluginConfigArrayItemViewModel> items)
    {
        long next = 0;
        // Legacy/invalid values precede numbered entries, with original order as a stable tie breaker.
        foreach (var item in items.OrderBy(item => Math.Max(0, item.ActivationOrder)))
            item.ActivationOrder = item.IsActivationEnabled ? ++next : 0;
    }

    internal static void Append(PluginConfigArrayItemViewModel item, IEnumerable<PluginConfigArrayItemViewModel> items)
    {
        if (!item.IsActivationEnabled) { item.ActivationOrder = 0; return; }
        var siblings = items.Where(other => !ReferenceEquals(other, item));
        var maximum = siblings.Max(other => (long?)other.ActivationOrder) ?? 0;
        if (maximum == long.MaxValue)
        {
            Normalize(siblings);
            maximum = siblings.Max(other => (long?)other.ActivationOrder) ?? 0;
        }
        item.ActivationOrder = maximum + 1;
    }
}
