using Lertaro.Plugins.CoreExtensions.Providers.QueryTokens;
using Lertaro.PluginSdk.Abstractions.Plugins;
using Lertaro.PluginSdk.Services;

namespace Lertaro.Plugins.CoreExtensions.Providers.Filters;

// A separate component keeps user-defined rows available when the built-in type component is disabled.
public sealed class CustomFilterSidebarProvider : ISidebarFilterProvider
{
    public int SortOrder => 2;

    public IEnumerable<SidebarFilterGroup> GetFilterGroups() =>
    [
        new()
        {
            Id = "Type",
            Header = TranslationService.Get("CoreExtensions_Config_CustomFiltersGroupLabel"),
            AllowMultiSelect = true,
            Items = CustomFilterCatalog.Get().Rows.ToList()
        }
    ];
}
