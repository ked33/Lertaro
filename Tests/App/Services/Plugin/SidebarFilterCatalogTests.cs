using Lertaro.App.Services.Plugin;
using Lertaro.PluginSdk.Abstractions.Plugins;

namespace Lertaro.App.Tests.Services.Plugin;

[TestClass]
public sealed class SidebarFilterCatalogTests
{
    [TestMethod]
    public void Collect_MergesTypeProvidersWithoutMutatingCachedDefinitions()
    {
        var builtin = new SidebarFilterGroup { Id = "Type", Header = "Types", Items = [new() { Id = "Folder" }] };
        var custom = new SidebarFilterGroup { Id = "Type", Header = "Custom", Items = [new() { Id = "Custom_link" }] };
        var date = new SidebarFilterGroup { Id = "Date", Items = [new() { Id = "Today" }] };

        var groups = SidebarFilterCatalog.Collect([new Provider(builtin, date), new Provider(custom)]);

        Assert.HasCount(2, groups);
        Assert.HasCount(2, groups[0].Items);
        Assert.IsTrue(groups[0].AllowMultiSelect);
        Assert.AreEqual("Types", groups[0].Header);
        Assert.AreSame(date, groups[1]);
        Assert.HasCount(1, builtin.Items);
        Assert.HasCount(1, custom.Items);
    }

    [TestMethod]
    public void Collect_CustomOnlyAndDuplicateIdsKeepOneUsableTypeGroup()
    {
        var custom = new SidebarFilterGroup { Id = "Type", Header = "Custom", Items =
            [new() { Id = "link" }, new() { Id = "link" }, new() { Id = "" }] };
        var groups = SidebarFilterCatalog.Collect([new Provider(new SidebarFilterGroup { Id = "Type" }), new Provider(custom)]);
        Assert.HasCount(1, groups);
        Assert.HasCount(1, groups[0].Items);
        Assert.AreEqual("Custom", groups[0].Header);
    }

    private sealed class Provider(params SidebarFilterGroup[] groups) : ISidebarFilterProvider
    {
        public IEnumerable<SidebarFilterGroup> GetFilterGroups() => groups;
    }
}
