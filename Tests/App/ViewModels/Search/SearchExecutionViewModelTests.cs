using System.Windows;
using Lertaro.App.Services.Plugin;
using Lertaro.App.ViewModels.Search;
using Lertaro.Core;
using Lertaro.PluginSdk.Abstractions.Plugins;

namespace Lertaro.App.Tests.ViewModels.Search;

[TestClass]
[DoNotParallelize]
public sealed class SearchExecutionViewModelTests
{
    private List<ISidebarFilterProvider> _providers = null!;
    private ISidebarFilterProvider[] _savedProviders = [];
    private UserSettings _settings = null!;
    private List<string> _savedDisabledComponents = null!;
    private bool _savedShowCategoryFilter;
    private readonly TypeRows _typeRows = new();

    private static string TypeRowsId => $"{typeof(TypeRows).Assembly.GetName().Name}.dll::FilterProvider::{nameof(TypeRows)}_0";

    [TestInitialize]
    public void Initialize()
    {
        _providers = (List<ISidebarFilterProvider>)PluginManager.Instance.AllSidebarFilterProviders;
        _savedProviders = _providers.ToArray();
        _providers.Clear();
        _providers.Add(_typeRows);
        _settings = UserSettings.Load();
        _savedShowCategoryFilter = _settings.SearchWindow.ShowCategoryFilter;
        _savedDisabledComponents = _settings.DisabledPluginComponents;
        _settings.SearchWindow.ShowCategoryFilter = true;
        _settings.DisabledPluginComponents = [];
        PluginManager.Instance.RefreshDisabledComponents();
    }

    [TestCleanup]
    public void Cleanup()
    {
        _providers.Clear();
        _providers.AddRange(_savedProviders);
        _settings.SearchWindow.ShowCategoryFilter = _savedShowCategoryFilter;
        _settings.DisabledPluginComponents = _savedDisabledComponents;
        PluginManager.Instance.RefreshDisabledComponents();
    }

    [TestMethod]
    public void DisabledTypeProvider_HidesAllOnlyBarButKeepsResultsVisible()
    {
        _settings.DisabledPluginComponents.Add(TypeRowsId);
        PluginManager.Instance.RefreshDisabledComponents();
        using var vm = new QuickSearchViewModel();
        vm.ResultsPanelVisibility = Visibility.Visible;

        Assert.HasCount(1, vm.Categories);
        Assert.IsFalse(vm.Search.ShowCategoryBar, "the keyboard handler must not reserve the cycling shortcut");
        Assert.AreEqual(Visibility.Collapsed, vm.CategoryBarVisibility);
        Assert.AreEqual(Visibility.Visible, vm.ResultsPanelVisibility);
        Assert.IsNull(vm.ActiveCategoryFilter);
    }

    [TestMethod]
    public void RebuildCategories_DisabledThenEnabledProviderUpdatesVisibilityAndClearsItsFilter()
    {
        using var vm = new QuickSearchViewModel();
        vm.ResultsPanelVisibility = Visibility.Visible;
        vm.SelectedCategory = vm.Categories[1];
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        _settings.DisabledPluginComponents.Add(TypeRowsId);
        PluginManager.Instance.RefreshDisabledComponents();
        vm.RebuildCategoryTabs();

        Assert.AreEqual(Visibility.Collapsed, vm.CategoryBarVisibility);
        Assert.IsFalse(vm.Search.ShowCategoryBar);
        Assert.AreSame(vm.Categories[0], vm.SelectedCategory);
        Assert.IsNull(vm.ActiveCategoryFilter);
        CollectionAssert.Contains(raised, nameof(SearchExecutionViewModel.ShowCategoryBar));
        CollectionAssert.Contains(raised, nameof(QuickSearchViewModel.CategoryBarVisibility));

        raised.Clear();
        _settings.DisabledPluginComponents.Remove(TypeRowsId);
        PluginManager.Instance.RefreshDisabledComponents();
        vm.RebuildCategoryTabs();

        Assert.AreEqual(Visibility.Visible, vm.CategoryBarVisibility);
        Assert.IsTrue(vm.Search.ShowCategoryBar);
        Assert.AreSame(vm.Categories[0], vm.SelectedCategory);
        CollectionAssert.Contains(raised, nameof(QuickSearchViewModel.CategoryBarVisibility));
    }

    [TestMethod]
    public void CategoryBarVisibility_FollowsResultsPanelWhenTypesAreAvailable()
    {
        using var vm = new QuickSearchViewModel();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.ResultsPanelVisibility = Visibility.Visible;
        Assert.AreEqual(Visibility.Visible, vm.CategoryBarVisibility);
        vm.ResultsPanelVisibility = Visibility.Collapsed;
        Assert.AreEqual(Visibility.Collapsed, vm.CategoryBarVisibility);
        CollectionAssert.Contains(raised, nameof(QuickSearchViewModel.CategoryBarVisibility));
    }

    [TestMethod]
    public void RebuildCategories_UserHidesBarDespiteAvailableTypes()
    {
        using var vm = new QuickSearchViewModel();
        vm.ResultsPanelVisibility = Visibility.Visible;
        vm.SelectedCategory = vm.Categories[1];
        _settings.SearchWindow.ShowCategoryFilter = false;

        vm.RebuildCategoryTabs();

        Assert.HasCount(2, vm.Categories);
        Assert.IsFalse(vm.Search.ShowCategoryBar);
        Assert.AreEqual(Visibility.Collapsed, vm.CategoryBarVisibility);
        Assert.AreSame(vm.Categories[0], vm.SelectedCategory);
        Assert.IsNull(vm.ActiveCategoryFilter);
    }

    [TestMethod]
    public void CustomRows_RemainWhenBuiltinsAreDisabledAndKeepSelectionAcrossReorder()
    {
        var rows = new CustomRows();
        _providers.Add(rows);
        _settings.DisabledPluginComponents.Add(TypeRowsId);
        PluginManager.Instance.RefreshDisabledComponents();
        using var vm = new QuickSearchViewModel();
        vm.SelectedCategory = vm.Categories.Single(row => row.Id == "link");
        Assert.AreEqual("*.lnk", vm.ActiveCategoryFileTypeRule);

        var originalCategories = vm.Categories;
        vm.RebuildCategoryTabs();
        Assert.AreSame(originalCategories, vm.Categories);

        rows.Items.Reverse();
        vm.RebuildCategoryTabs();
        Assert.AreEqual("link", vm.SelectedCategory.Id);
        Assert.IsTrue(vm.Search.ShowCategoryBar);

        rows.Items.RemoveAll(row => row.Id == "link");
        vm.RebuildCategoryTabs();
        Assert.AreSame(vm.Categories[0], vm.SelectedCategory);
        Assert.IsNull(vm.ActiveCategoryFileTypeRule);
    }

    [TestMethod]
    public void FullSidebar_MergesTypeRowsAndReconcilesSelectionOnSettingsChanges()
    {
        var rows = new CustomRows();
        _providers.Add(rows);
        PluginManager.Instance.RefreshDisabledComponents();
        using var vm = new SearchViewModel();
        var group = vm.DynamicSidebarGroups.Single(g => g.Id == "Type");
        Assert.HasCount(3, group.Items);
        Assert.IsTrue(group.AllowMultiSelect);
        group.Items.Single(row => row.Id == "Folder").SetSelectedSilently(true);
        group.Items.Single(row => row.Id == "link").SetSelectedSilently(true);
        var predicate = group.CombinedPredicate!;
        Assert.IsTrue(predicate(new AppSearchResult { Name = "Folder", IsDir = true }));
        Assert.IsTrue(predicate(new AppSearchResult { Name = "Shortcut.lnk" }));
        Assert.IsFalse(predicate(new AppSearchResult { Name = "Document.txt" }));
        rows.Items.Reverse();
        vm.RebuildSidebarFilters(refreshResults: false);
        group = vm.DynamicSidebarGroups.Single(g => g.Id == "Type");
        Assert.HasCount(2, group.Items.Where(row => row.IsSelected).ToArray());

        rows.Items.RemoveAll(row => row.Id == "link");
        vm.RebuildSidebarFilters(refreshResults: false);
        Assert.AreEqual("Folder", vm.DynamicSidebarGroups.Single(g => g.Id == "Type").Items.Single(row => row.IsSelected).Id);
    }

    [TestMethod]
    public void Shortcut_SelectsItsRowAndSecondPressClearsBothStates()
    {
        _providers.Add(new CustomRows());
        using var vm = new QuickSearchViewModel();
        // Exercise state changes without dispatching an index query from this unit test.
        vm.Search.IsActionsMode = true;
        var shortcut = new SearchFilterShortcut("lnk", "Alt+D1", "@lnk", "*.lnk") { CategoryId = "link" };

        vm.ToggleFilterShortcut(shortcut);
        Assert.AreEqual("link", vm.SelectedCategory.Id);
        Assert.AreSame(shortcut, vm.FilterSession.Active);
        Assert.IsNull(vm.ActiveCategoryFilter, "The mirrored row must not intersect a shortcut's rule again.");
        Assert.IsNull(vm.ActiveCategoryFileTypeRule);
        vm.ToggleFilterShortcut(shortcut);
        Assert.AreSame(vm.Categories[0], vm.SelectedCategory);
        Assert.IsFalse(vm.FilterSession.IsActive);

        vm.SelectedCategory = vm.Categories.Single(row => row.Id == "link");
        vm.ToggleFilterShortcut(shortcut);
        Assert.AreSame(vm.Categories[0], vm.SelectedCategory, "A mouse-selected matching category also toggles off.");
        Assert.IsFalse(vm.FilterSession.IsActive);
    }

    [TestMethod]
    public void Shortcut_HiddenRowStillFiltersAndClickingAllClearsIt()
    {
        using var vm = new QuickSearchViewModel();
        var shortcut = new SearchFilterShortcut("lnk", "Alt+D1", "@lnk", "*.lnk") { CategoryId = "missing" };
        vm.ApplyFilterShortcut(shortcut, refresh: false);
        Assert.AreSame(vm.Categories[0], vm.SelectedCategory);
        Assert.IsTrue(vm.FilterSession.IsActive);
        vm.SelectedCategory = vm.Categories[0];
        Assert.IsFalse(vm.FilterSession.IsActive);
        Assert.AreEqual(Visibility.Collapsed, vm.ResultsPanelVisibility);
        CollectionAssert.AreEqual(new[] { "@lnk" }, vm.FilterSession.WithTokens(["@lnk"]).ToArray());
    }

    [TestMethod]
    public void Shortcut_BarDisabledNeverForcesItVisible()
    {
        _providers.Add(new CustomRows());
        _settings.SearchWindow.ShowCategoryFilter = false;
        using var vm = new QuickSearchViewModel();
        vm.ApplyFilterShortcut(new("lnk", "Alt+D1", "@lnk", "*.lnk") { CategoryId = "link" }, refresh: false);
        Assert.IsTrue(vm.FilterSession.IsActive);
        Assert.IsFalse(vm.Search.ShowCategoryBar);
        Assert.AreSame(vm.Categories[0], vm.SelectedCategory);
        vm.RebuildCategoryTabs();
        Assert.IsTrue(vm.FilterSession.IsActive);
        Assert.AreSame(vm.Categories[0], vm.SelectedCategory);
    }

    [TestMethod]
    public void Shortcut_MouseCategoryReplacesSessionAndRebuildUsesUpdatedCategoryId()
    {
        _providers.Add(new CustomRows());
        using var vm = new QuickSearchViewModel();
        vm.Search.IsActionsMode = true;
        var shortcut = new SearchFilterShortcut("lnk", "Alt+D1", "@lnk", "*.lnk") { CategoryId = "link" };
        vm.ApplyFilterShortcut(shortcut, refresh: false);
        vm.SelectedCategory = vm.Categories.Single(row => row.Id == "Folder");
        Assert.IsFalse(vm.FilterSession.IsActive);
        Assert.AreEqual("Folder", vm.SelectedCategory.Id);

        vm.ApplyFilterShortcut(shortcut, refresh: false);
        vm.FilterSession.Set(shortcut with { CategoryId = "text" }, refresh: false);
        vm.RebuildCategoryTabs();
        Assert.AreEqual("text", vm.SelectedCategory.Id);
        Assert.IsTrue(vm.FilterSession.IsActive);
    }

    [TestMethod]
    [DataRow(false, true, true)]
    [DataRow(true, true, true)]
    [DataRow(true, true, false)]
    [DataRow(true, false, true)]
    public void ClearShortcut_SelectsAllFromCategoryOrSessionAndPreservesQuery(bool useShortcut, bool showBar, bool visibleRow)
    {
        if (visibleRow) _providers.Add(new CustomRows());
        _settings.SearchWindow.ShowCategoryFilter = showBar;
        using var vm = new QuickSearchViewModel();
        vm.Search.IsActionsMode = true;
        vm.SearchQuery = "report :@pdf";
        if (useShortcut) vm.ApplyFilterShortcut(new("lnk", "Alt+D2", "@lnk", "*.lnk") { CategoryId = "link" }, refresh: false);
        else vm.SelectedCategory = vm.Categories.Single(row => row.Id == "Folder");

        vm.ClearFilterShortcut();

        Assert.AreSame(vm.Categories[0], vm.SelectedCategory);
        Assert.IsFalse(vm.FilterSession.IsActive);
        Assert.IsNull(vm.ActiveCategoryFilter);
        Assert.IsNull(vm.ActiveCategoryFileTypeRule);
        Assert.AreEqual(showBar, vm.Search.ShowCategoryBar);
        Assert.AreEqual("report :@pdf", vm.SearchQuery);
        CollectionAssert.AreEqual(new[] { "@pdf" }, vm.FilterSession.WithTokens(["@pdf"]).ToArray());
    }

    [TestMethod]
    public void ClearShortcut_AlreadyAllDoesNotRefreshResults()
    {
        using var vm = new QuickSearchViewModel();
        vm.Search.IsSearching = true;
        var result = new AppSearchResult { Name = "report.txt" };
        vm.Search.Results.Add(result);

        vm.ClearFilterShortcut();
        vm.ClearFilterShortcut();

        Assert.IsTrue(vm.Search.IsSearching);
        Assert.AreSame(result, Assert.ContainsSingle(vm.Search.Results));
    }

    private sealed class CustomRows : ISidebarFilterProvider
    {
        public List<SidebarFilterItem> Items { get; } =
            [new() { Id = "link", DisplayName = "Shortcuts", FileTypeRule = "*.lnk",
                MatchPredicate = row => !row.IsDir && row.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) }, new() { Id = "text" }];
        public IEnumerable<SidebarFilterGroup> GetFilterGroups() => [new() { Id = "Type", Items = Items }];
    }

    private sealed class TypeRows : ISidebarFilterProvider
    {
        public IEnumerable<SidebarFilterGroup> GetFilterGroups() =>
        [
            new()
            {
                Id = "Type",
                Items = [new() { Id = "Folder", MatchPredicate = row => row.IsDir }],
            },
        ];
    }
}
