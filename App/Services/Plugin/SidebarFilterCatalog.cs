using Lertaro.PluginSdk.Abstractions.Plugins;

namespace Lertaro.App.Services.Plugin;

// Separate providers can contribute type rows, but those rows share one OR selection group.
internal static class SidebarFilterCatalog
{
    internal static IReadOnlyList<SidebarFilterGroup> Collect(IEnumerable<ISidebarFilterProvider> providers)
    {
        var groups = new List<SidebarFilterGroup>();
        SidebarFilterGroup? types = null;
        var typeIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in providers.SelectMany(provider => provider.GetFilterGroups()))
        {
            if (group.Items.Count == 0) continue;
            if (!string.Equals(group.Id, "Type", StringComparison.OrdinalIgnoreCase))
            {
                groups.Add(group);
                continue;
            }
            if (types == null)
            {
                types = new SidebarFilterGroup { Id = "Type", Header = group.Header, AllowMultiSelect = true };
                groups.Add(types);
            }
            foreach (var item in group.Items)
                if (!string.IsNullOrEmpty(item.Id) && typeIds.Add(item.Id)) types.Items.Add(item);
        }
        groups.RemoveAll(group => group.Items.Count == 0);
        return groups;
    }
}
