using Lertaro.App.ViewModels.Search;
using Lertaro.App.ViewModels.Search.Dispatch;
using Lertaro.App.ViewModels.Search.DynamicSidebar;
using Lertaro.App.ViewModels.Search.Mapping;
using Lertaro.PluginSdk.Abstractions.Plugins;
using System.Reflection;

namespace Lertaro.App.Tests.ViewModels.Search;

[STATestClass]
[DoNotParallelize]
public sealed class SearchViewModelTests
{
    [TestMethod]
    public void Dispose_RejectsContentThatWasQueuedBeforeTheWindowClosed()
    {
        var vm = new SearchViewModel();
        SearchQueryDispatchController dispatcher;
        try
        {
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            dispatcher = (SearchQueryDispatchController)typeof(SearchViewModel).GetField("_dispatcher", fields)!.GetValue(vm)!;
            typeof(SearchQueryDispatchController).GetField("_accumulator", fields)!.SetValue(dispatcher,
                new StreamingResultAccumulator("report", resolveQueriedDirectory: _ => null));
            typeof(SearchQueryDispatchController).GetField("_searchSettled", fields)!.SetValue(dispatcher, true);
        }
        finally { vm.Dispose(); }

        dispatcher.ApplyContentRows([new AppSearchResult { FullPath = @"Z:\late.txt", IsFullSearchFileResult = true }], 0);

        Assert.IsEmpty(vm.FilteredResults);
    }

    [TestMethod]
    public async Task ContentArrivesWithTypeSelected_ClearingTypeRestoresItWithoutAnotherQuery()
    {
        using var vm = new SearchViewModel();
        var group = new DynamicSidebarGroupViewModel(new SidebarFilterGroup
        {
            Id = "Type", Items = [new SidebarFilterItem { Id = "Type_File", MatchPredicate = _ => true }]
        }, vm);
        vm.DynamicSidebarGroups.Add(group);
        group.Items[0].IsSelected = true;
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var dispatcher = (SearchQueryDispatchController)typeof(SearchViewModel).GetField("_dispatcher", fields)!.GetValue(vm)!;
        typeof(SearchQueryDispatchController).GetField("_accumulator", fields)!.SetValue(dispatcher,
            new StreamingResultAccumulator("report", resolveQueriedDirectory: _ => null));
        typeof(SearchQueryDispatchController).GetField("_searchSettled", fields)!.SetValue(dispatcher, true);
        var content = new AppSearchResult { Name = "report", FullPath = @"Z:\report.txt", IsFullSearchFileResult = true };

        dispatcher.ApplyContentRows([content], 0);
        await vm.PendingFilter;
        Assert.IsEmpty(vm.FilteredResults);
        group.Items[0].IsSelected = false;
        await vm.PendingFilter;

        Assert.AreSame(content, Assert.ContainsSingle(vm.FilteredResults));
        dispatcher.ApplyContentRows([new AppSearchResult { Name = "stale" }], -1);
        Assert.AreSame(content, Assert.ContainsSingle(vm.FilteredResults), "An obsolete provider batch is still rejected.");
    }

    [TestMethod]
    public void FilterAndSort_WhileQueryRuns_DoNotEndSearchState()
    {
        using var vm = new SearchViewModel();
        vm.SetQueryRunning(true);

        vm.OnDynamicFilterChanged();

        Assert.IsTrue(vm.IsSearching, "A completed filtering pass does not complete the index query.");
        vm.SetQueryRunning(false);
        Assert.IsFalse(vm.IsSearching);
    }

    [TestMethod]
    public void SpaceAnalyzer_TogglesNotifyOpenWindowsWithoutChangingWelcomeVisibility()
    {
        using var vm = new SearchViewModel { SpaceAnalyzerEnabled = false };
        var changes = new List<bool>();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.SpaceAnalyzerEnabled))
                changes.Add(vm.SpaceAnalyzerEnabled);
        };

        Assert.IsTrue(vm.ShowWelcomeHint);
        vm.SpaceAnalyzerEnabled = true;
        Assert.IsTrue(vm.ShowWelcomeHint);
        vm.IsActionsMode = true;
        vm.SpaceAnalyzerEnabled = false;
        Assert.IsFalse(vm.ShowWelcomeHint);
        vm.SpaceAnalyzerEnabled = true;
        Assert.IsFalse(vm.ShowWelcomeHint);
        vm.IsActionsMode = false;
        Assert.IsTrue(vm.ShowWelcomeHint);
        CollectionAssert.AreEqual(new[] { true, false, true }, changes);
    }

    [TestMethod]
    public void ClearQuery_EndsSearchStateAndClearsResults()
    {
        using var vm = new SearchViewModel();
        vm.SetQueryRunning(true);
        vm.FilteredResults.Add(new AppSearchResult { Name = "old", FullPath = @"Z:\old" });

        vm.AdvancedQuery = " ";

        Assert.IsFalse(vm.IsSearching);
        Assert.IsEmpty(vm.FilteredResults);
        Assert.IsTrue(vm.ShowWelcomeHint);
    }

    [TestMethod]
    public void FilterShortcut_SelectsItsTypeRowAndSecondPressClearsOnlyTheTypeGroup()
    {
        using var vm = new SearchViewModel();
        vm.DynamicSidebarGroups.Clear();
        var types = AddGroup(vm, "Type", "folder", "links");
        var dates = AddGroup(vm, "Date", "today");
        types.Items[0].SetSelectedSilently(true);
        dates.Items[0].SetSelectedSilently(true);
        var shortcut = new SearchFilterShortcut("lnk", "Alt+D1", "@lnk", "*.lnk") { CategoryId = "links" };

        vm.ApplyFilterShortcut(shortcut, refresh: false);

        Assert.AreSame(shortcut, vm.FilterSession.Active);
        Assert.AreEqual("links", Assert.ContainsSingle(types.Items.Where(item => item.IsSelected)).Id);
        Assert.IsTrue(dates.Items[0].IsSelected);

        vm.ToggleFilterShortcut(shortcut);

        Assert.IsFalse(vm.FilterSession.IsActive);
        Assert.IsFalse(types.HasSelection);
        Assert.IsTrue(dates.Items[0].IsSelected);
        Assert.IsTrue(vm.ShowWelcomeHint);
    }

    [TestMethod]
    public void FilterShortcut_ClearsAMouseSelectedMatchingRowWithoutStartingAnotherFilter()
    {
        using var vm = new SearchViewModel();
        vm.DynamicSidebarGroups.Clear();
        var types = AddGroup(vm, "Type", "links");
        types.Items[0].IsSelected = true;

        vm.ToggleFilterShortcut(new("lnk", "Alt+D1", "@lnk", "*.lnk") { CategoryId = "links" });

        Assert.IsFalse(types.HasSelection);
        Assert.IsFalse(vm.FilterSession.IsActive);
    }

    [TestMethod]
    public void FilterShortcut_HiddenRowStillFiltersAndClearsAnUnrelatedTypeSelection()
    {
        using var vm = new SearchViewModel();
        vm.DynamicSidebarGroups.Clear();
        var types = AddGroup(vm, "Type", "folder");
        types.Items[0].SetSelectedSilently(true);
        var shortcut = new SearchFilterShortcut("lnk", "Alt+D1", "@lnk", "*.lnk") { CategoryId = "hidden-links" };

        vm.ApplyFilterShortcut(shortcut, refresh: false);

        Assert.AreSame(shortcut, vm.FilterSession.Active);
        Assert.IsFalse(types.HasSelection);
        vm.ToggleFilterShortcut(shortcut);
        Assert.IsFalse(vm.FilterSession.IsActive);
        Assert.IsFalse(types.HasSelection);
    }

    [TestMethod]
    public void ManualTypeChangeClearsTheShortcutButOtherGroupsDoNot()
    {
        using var vm = new SearchViewModel();
        vm.DynamicSidebarGroups.Clear();
        var types = AddGroup(vm, "Type", "links", "folder");
        var dates = AddGroup(vm, "Date", "today");
        var shortcut = new SearchFilterShortcut("lnk", "Alt+D1", "@lnk", "*.lnk") { CategoryId = "links" };
        vm.ApplyFilterShortcut(shortcut, refresh: false);

        dates.Items[0].IsSelected = true;
        Assert.AreSame(shortcut, vm.FilterSession.Active);
        types.Items[1].IsSelected = true;
        Assert.IsFalse(vm.FilterSession.IsActive);
        Assert.IsTrue(types.Items[1].IsSelected);
        Assert.IsTrue(dates.Items[0].IsSelected);

        vm.ApplyFilterShortcut(shortcut, refresh: false);
        types.ClearCommand.Execute(null);
        Assert.IsFalse(vm.FilterSession.IsActive);
        Assert.IsFalse(types.HasSelection);
        Assert.IsTrue(dates.Items[0].IsSelected);
    }

    [TestMethod]
    public async Task ShortcutHighlight_DoesNotApplyASecondTypePredicate()
    {
        using var vm = new SearchViewModel();
        vm.DynamicSidebarGroups.Clear();
        var types = new DynamicSidebarGroupViewModel(new()
        {
            Id = "Type", Items = [new() { Id = "links", MatchPredicate = _ => false }]
        }, vm);
        vm.DynamicSidebarGroups.Add(types);
        vm.ApplyFilterShortcut(new("lnk", "Alt+D1", "@lnk", "*.lnk") { CategoryId = "links" }, refresh: false);
        var accepted = new AppSearchResult { Name = "shortcut.lnk", FullPath = @"Z:\shortcut.lnk" };

        vm.HandOffQuickSearchResults([accepted]);
        await vm.PendingFilter;

        Assert.IsTrue(types.HasSelection);
        Assert.AreSame(accepted, Assert.ContainsSingle(vm.FilteredResults));
    }

    [TestMethod]
    [DataRow(false, true)]
    [DataRow(true, true)]
    [DataRow(true, false)]
    public void ClearShortcut_ClearsTypeAndSessionButPreservesOtherGroupsAndExplicitTokens(bool useShortcut, bool visibleRow)
    {
        using var vm = new SearchViewModel();
        vm.DynamicSidebarGroups.Clear();
        var types = AddGroup(vm, "Type", "folder", visibleRow ? "links" : "documents");
        var dates = AddGroup(vm, "Date", "today");
        var sizes = AddGroup(vm, "Size", "large");
        dates.Items[0].SetSelectedSilently(true);
        sizes.Items[0].SetSelectedSilently(true);
        vm.AdvancedQuery = ":@pdf";
        if (useShortcut) vm.ApplyFilterShortcut(new("lnk", "Alt+D2", "@lnk", "*.lnk") { CategoryId = "links" }, refresh: false);
        else
        {
            types.Items[0].SetSelectedSilently(true);
            types.Items[1].SetSelectedSilently(true);
        }

        vm.ClearFilterShortcut();

        Assert.IsFalse(types.HasSelection);
        Assert.IsFalse(vm.FilterSession.IsActive);
        Assert.IsTrue(dates.Items[0].IsSelected);
        Assert.IsTrue(sizes.Items[0].IsSelected);
        Assert.AreEqual(":@pdf", vm.AdvancedQuery);
        CollectionAssert.AreEqual(new[] { "@pdf" }, vm.FilterSession.WithTokens(["@pdf"]).ToArray());
    }

    [TestMethod]
    public void ClearShortcut_AlreadyAllDoesNotCancelSearchOrRefreshResults()
    {
        using var vm = new SearchViewModel();
        vm.DynamicSidebarGroups.Clear();
        vm.SetQueryRunning(true);
        var result = new AppSearchResult { Name = "report.txt" };
        vm.FilteredResults.Add(result);

        vm.ClearFilterShortcut();
        vm.ClearFilterShortcut();

        Assert.IsTrue(vm.IsSearching);
        Assert.AreSame(result, Assert.ContainsSingle(vm.FilteredResults));
    }

    private static DynamicSidebarGroupViewModel AddGroup(SearchViewModel vm, string id, params string[] items)
    {
        var group = new DynamicSidebarGroupViewModel(new()
        {
            Id = id, AllowMultiSelect = true,
            Items = items.Select(item => new SidebarFilterItem { Id = item, MatchPredicate = _ => true }).ToList()
        }, vm);
        vm.DynamicSidebarGroups.Add(group);
        return group;
    }
}
