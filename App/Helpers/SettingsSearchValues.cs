using System.Globalization;
using Lertaro.App.Services;
using Lertaro.App.ViewModels.Settings;
using Lertaro.App.ViewModels.Settings.General;
using Lertaro.App.ViewModels.Settings.LocalSend;
using Lertaro.Core;

namespace Lertaro.App.Helpers;

// Read staged editor values without constructing WPF pages or traversing arbitrary properties.
// Credentials and history/log contents deliberately stay out of the search snapshot.
internal static class SettingsSearchValues
{
    internal static string GetText(SettingsSearchEntry entry, SettingsViewModel vm) => entry.Section switch
    {
        "General" => GeneralText(entry.LabelKey, vm.General),
        "Hotkeys" => entry.LabelKey switch
        {
            "Settings_Blacklist" or "Blacklist_GlobalTitle" => ProcessText(vm.Blacklist.Global),
            "QuickPanel_BlacklistTitle" => ProcessText(vm.Blacklist.QuickPanel),
            _ => HotkeyText(entry.LabelKey, vm.Hotkeys)
        },
        "Appearance" => AppearanceText(entry.LabelKey, vm.Favorites.Settings, vm.ExistingAppearance),
        "Favorites" => FavoriteText(entry.LabelKey, vm.Favorites),
        "LocalSend" => LocalSendText(entry.LabelKey, vm.LocalSend),
        "Index" => IndexText(entry, vm),
        "QuickLaunch" => Text(entry.LabelKey switch
        {
            "QuickLaunch_Enabled" => vm.QuickLaunch.IsEnabled,
            "QuickLaunch_ShowShortcutBadges" => vm.QuickLaunch.ShowShortcutBadges,
            "QuickLaunch_ItemsTitle" => Join([vm.QuickLaunch.NewName, vm.QuickLaunch.NewPath,
                Join(vm.QuickLaunch.Items.Select(item =>
                    Join([item.IsEditing ? item.EditName : item.Name, item.IsEditing ? item.EditPath : item.Path])))]),
            "QuickLaunch_SourceTitle" => Join(vm.QuickLaunch.Sources.Select(item => Join([item.Name, item.Id, Text(item.IsEnabled)]))),
            _ => null
        }),
        "QuickPanel" => QuickPanelText(entry.LabelKey, vm.QuickPanel),
        "RecentFolders" => RecentFoldersText(entry.LabelKey, vm.Favorites.Settings.RecentFolders, vm.ExistingRecentFolders),
        "History" when entry.LabelKey == "Settings_History_Enable" => Text(entry.TargetElementName?.StartsWith("TabKeywordHistory/", StringComparison.Ordinal) == true
            ? vm.Favorites.Settings.EnableKeywordHistory : vm.Favorites.Settings.EnableHistory),
        "Service" when entry.LabelKey == "Service_Title" => Join([vm.Service.LoadingTitle, vm.Service.LoadingStats]),
        "About" => entry.LabelKey switch
        {
            "About_UserDataDir" => Logger.UserDataDir,
            "About_MachineDataDir" => Logger.SharedDataDir,
            "About_Homepage" => "https://lertaro.github.io/",
            "About_UserGuide" => TranslationManager.Instance["About_UserGuideUrl"],
            "Settings_About" => Join([typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(), typeof(UserSettings).Assembly.GetName().Version?.ToString()]),
            _ => string.Empty
        },
        _ => string.Empty
    };

    internal static string GeneralText(string key, GeneralSettingsViewModel vm) => Text(key switch
    {
        "General_Startup" => vm.StartWithWindows,
        "General_ElevatedHook" => vm.RequestElevatedHook,
        "General_AutoCheckUpdates" => vm.AutoCheckUpdates,
        "General_AutoSilentUpdate" => vm.AutoSilentUpdate,
        "General_GitHubMirrors" => Join(vm.UpdateMirrors.Slots.Select(slot => slot.Value)),
        "General_HardwareAcceleration" => vm.EnableHardwareAcceleration,
        "General_HideTrayIcon" => vm.HideTrayIcon,
        "General_EnableEverythingIpc" => vm.EnableEverythingIpc,
        "General_EnableFuzzyMatch" => vm.EnableFuzzyMatch,
        "General_OrFirstPrecedence" => vm.OrFirstPrecedence,
        "General_KeepSearchText" => vm.KeepSearchText,
        "General_ShowOpenedFoldersInInlineSearch" => vm.ShowOpenedFoldersInInlineSearch,
        "General_InlineSearchWindowWidth" => vm.InlineSearchWindowWidthPercent,
        "General_InlineSearchWindowMaxRows" => vm.InlineSearchWindowMaxRows,
        "General_InlineSearchDialogMaxRows" => vm.InlineSearchDialogMaxRows,
        "General_GlobalTokenPrefix" => vm.GlobalTokenPrefix,
        "General_LogLevel" => Join([vm.LogLevel, vm.SelectedLogLevel?.Label]),
        "General_EnableRankingDetailsExport" => vm.EnableRankingDetailsExport,
        "General_LangSelect" => Join([vm.PreferredLanguage, LanguageOption.GetLanguageDisplayName(vm.PreferredLanguage)]),
        "General_OpenFoldersInNewExplorerTabs" => vm.OpenFoldersInNewExplorerTabs,
        "General_DefaultFileManagerEnabled" => vm.FileManager.Enabled,
        "General_DefaultFileManagerPath" => vm.FileManager.Path,
        "General_DefaultFileManagerParameter" => vm.FileManager.Parameter,
        "General_LayoutWidth" => vm.Layout.SearchBarWidth,
        "General_LayoutHeight" => vm.Layout.SearchBarHeight,
        "General_LayoutDefaultDisplay" => DisplayText(vm.Layout.Display.DeviceName),
        "General_LayoutShowClock" => vm.Layout.ShowClock,
        "General_LayoutReopenFullWindowOnHotkey" => vm.Layout.ReopenAsFullWindowOnRepeatHotkey,
        "General_LayoutLockPosition" => vm.Layout.LockPosition,
        "General_LayoutAutoFillClipboard" => vm.EnableQuickSearchClipboardAutoFill,
        "General_LayoutShowCategoryFilter" => vm.Layout.ShowCategoryFilter,
        "General_LayoutRememberFilter" => vm.Layout.RememberCategoryFilter,
        "General_ResultTypeOrderTitle" => Join(vm.ResultTypeOrder.Items.Select(item => Join([item.DisplayName, item.Id, item.TriggerChar]))),
        "General_PreviewWindowWidth" => vm.PreviewWindow.Width,
        "General_PreviewWindowHeight" => vm.PreviewWindow.Height,
        "General_SearchWindowWidth" => vm.MainWindow.Width,
        "General_SearchWindowHeight" => vm.MainWindow.Height,
        "General_SearchWindowDefaultDisplay" => DisplayText(vm.MainWindow.Display.DeviceName),
        "General_SearchWindowSpaceAnalyzer" => vm.MainWindow.EnableSpaceAnalyzer,
        "General_SearchWindowSingleInstance" => vm.MainWindow.SingleInstance,
        "General_SearchWindowCloseOnRepeatHotkey" => vm.MainWindow.CloseOnRepeatHotkey,
        "General_SidebarGroupOrderTitle" => OrderText(vm.SidebarGroupOrder.Items),
        "General_ColumnOrderTitle" => OrderText(vm.ColumnOrder.Items),
        "General_ActionMenuGroupOrderTitle" => OrderText(vm.ActionMenuGroupOrder.Items),
        "General_QuickNavShowHoveredFolder" => vm.ShowHoveredFolderInQuickNav,
        "General_QuickNavListTitle" => OrderText(vm.QuickNavigationOrder.Items),
        "General_PreviewProvidersListTitle" => OrderText(vm.FilePreviewProviderOrder.Items),
        "General_ThumbnailProvidersListTitle" => OrderText(vm.ThumbnailProviderOrder.Items),
        _ => null
    });

    internal static string HotkeyText(string key, HotkeySettingsViewModel vm) => Text(key switch
    {
        "Hotkeys_ToggleLabel" => vm.ToggleHotkeyValue,
        "Hotkeys_OpenFullWindowByDefault" => vm.OpenFullWindowByDefault,
        "Hotkeys_AllowInFullscreen" => vm.AllowHotkeysInFullscreen,
        "Hotkeys_QuickSwitchLabel" => vm.QuickSwitchComboHotkey,
        "Hotkeys_SelectNextItem" => vm.NextItemHotkey,
        "Hotkeys_SelectPreviousItem" => vm.PreviousItemHotkey,
        "Hotkeys_SelectJumpItem" => vm.SelectJumpModifier,
        "Hotkeys_SelectActions" => vm.ActionsMenuHotkey,
        "Hotkeys_SelectComplete" => vm.CompleteFromSelectionHotkey,
        "Hotkeys_SelectQuickLook" => vm.QuickLookHotkey,
        "Hotkeys_CycleCategory" => vm.CycleCategoryHotkey,
        "Hotkeys_KeywordHistoryPrevious" => vm.KeywordHistoryPreviousHotkey,
        "Hotkeys_KeywordHistoryNext" => vm.KeywordHistoryNextHotkey,
        "Hotkeys_KeywordHistoryDelete" => vm.KeywordHistoryDeleteHotkey,
        "Hotkeys_OpenFullWindow" => vm.OpenFullWindowHotkey,
        "Hotkeys_LocalSendSendWindow" => vm.LocalSendSendWindowHotkey,
        "Hotkeys_StayOpen" => vm.StayOpenHotkey,
        "Hotkeys_QuickPanel" => vm.QuickPanelHotkey,
        "Hotkeys_QuickNavDoubleClick" => vm.QuickNavTriggerOnDoubleClick,
        "Hotkeys_QuickNavMiddleClick" => vm.QuickNavTriggerOnMiddleClick,
        "Hotkeys_QuickNavHotkey" => vm.QuickNavigationHotkey,
        _ => null
    });

    internal static string FavoriteText(string key, FavoritesSettingsViewModel vm) => key switch
    {
        "Favorites_FieldName" => vm.NewName,
        "Favorites_FieldPath" => vm.NewPath,
        "Favorites_FieldHotkey" => Join(vm.Items.Select(item => item.Hotkey)),
        "Favorites_ListTitle" => Join(vm.Items.Select(item => Join([
            item.IsEditing ? item.EditName : item.Name, item.IsEditing ? item.EditPath : item.Path, item.Hotkey]))),
        _ => string.Empty
    };

    internal static string LocalSendText(string key, LocalSendSettingsViewModel vm) => Text(key switch
    {
        "Settings_LocalSend_Enable" => vm.Enabled,
        "Settings_LocalSend_DeviceAlias" => vm.DeviceAlias,
        "Settings_LocalSend_DiscoveryTimeout" => vm.DiscoveryTimeout,
        "Settings_LocalSend_Port" => vm.Port,
        "Settings_LocalSend_EnableHttps" => vm.EnableHttps,
        "Settings_LocalSend_CreateChecksums" => vm.CreateChecksums,
        "Settings_LocalSend_VerifyChecksums" => vm.VerifyChecksums,
        "Settings_LocalSend_QuickSave" => vm.QuickSave,
        "Settings_LocalSend_DownloadDir" => vm.DownloadDirectoryDisplay,
        _ => null
    });

    private static string AppearanceText(string key, UserSettings settings, ThemeSettingsViewModel? vm) => Text(key switch
    {
        "Appearance_EnableAnimations" => settings.EnableAnimations,
        "Appearance_AnimateTransitions" => settings.AnimateTransitions,
        "Appearance_AnimateScrolling" => settings.AnimateScrolling,
        "Appearance_AnimateBackgrounds" => settings.AnimateBackgrounds,
        "Appearance_AnimateMarquee" => settings.AnimateMarquee,
        "Appearance_ModeGroupTitle" => vm?.ThemeModeTag ?? (settings.ThemeFollowSystem ? "FollowSystem" : settings.Theme),
        "General_ThemeSelect" => Join([settings.Theme, vm?.SelectedTheme?.Label]),
        "General_ThemeLightSelect" => Join([settings.LightThemeId, vm?.SelectedLightTheme?.Label]),
        "General_ThemeDarkSelect" => Join([settings.DarkThemeId, vm?.SelectedDarkTheme?.Label]),
        "Appearance_FontGroupTitle" => Join(settings.UiFontFamilies),
        _ => null
    });

    private static string RecentFoldersText(string key, RecentFoldersSettings settings, RecentFoldersSettingsViewModel? vm) => Text(key switch
    {
        "RecentFolders_Enable" => vm?.Enabled ?? settings.Enabled,
        "RecentFolders_Capacity" => vm?.Capacity ?? settings.Capacity,
        "RecentFolders_MenuLimit" => vm?.MenuLimit ?? settings.MenuLimit,
        "RecentFolders_Exclusions" => vm?.ExcludedDirectories ?? Join(settings.ExcludedDirectories),
        _ => null
    });

    private static string IndexText(SettingsSearchEntry entry, SettingsViewModel vm)
    {
        var key = entry.LabelKey;
        if (key == "Settings_Whitelist") return vm.Whitelist.Paths;
        if (key == "Settings_Exclusions" || key.StartsWith("Exclusions_Search", StringComparison.Ordinal))
        {
            var effect = key == "Settings_Exclusions" ? null : key["Exclusions_Search".Length..];
            return Join([vm.Exclusions.BulkText, vm.Exclusions.NewRuleText,
                Join(vm.Exclusions.Rules.Where(item => effect == null || item.Effect.ToString() == effect)
                    .Select(item => Join([item.IsEditing ? item.EditValue : item.Value, item.EffectText, item.KindText, Text(item.AlwaysTop)])))]);
        }
        var tab = entry.TargetElementName?.Split('/')[0];
        return tab switch
        {
            "TabLocal" => Join(vm.LocalDrive.LocalDrives.Select(item => Join([item.Drive, item.Name, item.Kind, item.Strategy, item.State, item.ItemCount, Text(item.IsEnabled)]))),
            "TabNetwork" => Join(vm.NetworkDrive.NetworkDrives.Select(item => Join([item.Drive, item.RefreshModeText, item.State, item.ItemCount, Text(item.IsEnabled)]))),
            "TabWsl" => Join(vm.NetworkDrive.WslDrives.Select(item => Join([item.DistroName, item.UncPath, item.RefreshModeText, item.State, item.ItemCount, Text(item.IsEnabled)]))),
            "TabFolders" => Join(vm.NetworkDrive.FolderIndexes.Select(item => Join([item.Path, item.RefreshModeText, item.State, item.ItemCount, Text(item.IsEnabled)]))),
            _ => string.Empty
        };
    }

    private static string QuickPanelText(string key, ViewModels.Settings.QuickPanel.QuickPanelSettingsViewModel vm) => key switch
    {
        "QuickPanel_Enabled" => Text(vm.Enabled),
        "QuickPanel_WorkspaceName" => Join(vm.Tabs.Select(tab => tab.Name)),
        "QuickPanel_ProcessesDesc" => Join(vm.Tabs.Select(tab => Join([tab.EffectiveName, ProcessText(tab.Processes)]))),
        "QuickPanel_Workspaces" => Join(vm.Tabs.Select(tab => Join([tab.EffectiveName, Text(tab.Enabled),
            Join(tab.Sources.Select(source => Join([source.EffectiveName, source.Path, source.FilterPattern,
                Text(source.Kind), source.KindOptions.FirstOrDefault(option => option.Value == source.Kind)?.Label,
                Text(source.MaxItems), Text(source.MaxAgeMinutes), Text(source.Recursive),
                Text(source.SortByModified), Text(source.AcceptsDrops), Text(source.ShowAsList), Text(source.IsVisible)])))]))),
        "QuickPanel_PluginTabs" => Join(vm.PluginTabs.Select(tab => Join([tab.Name, Text(tab.IsOpen), Text(tab.ShowAsList)]))),
        "Settings_QuickPanel" => Join([Text(vm.ThumbnailIconSize), vm.ThumbnailIconSizeOptions.FirstOrDefault(option => option.Value == vm.ThumbnailIconSize)?.Label]),
        _ => string.Empty
    };

    private static string DisplayText(string name) => string.IsNullOrEmpty(name)
        ? TranslationManager.Instance["General_DisplayFollowMouse"] : name;

    private static string OrderText(IEnumerable<OrderItemBase> items) => Join(items.Select(item => Join([item.DisplayName, item.Id])));
    private static string ProcessText(ProcessBlacklistEditorViewModel vm) => Join([vm.NewProcessName, vm.BulkText, Join(vm.Items.Select(item => item.Value))]);
    private static string Join(IEnumerable<string?> values) => string.Join("\n", values.Where(value => !string.IsNullOrWhiteSpace(value)));
    private static string Text(object? value) => value switch
    {
        null => string.Empty,
        bool enabled => $"{enabled} {TranslationManager.Instance[enabled ? "Common_Yes" : "Common_No"]}",
        IFormattable number => number.ToString(null, CultureInfo.CurrentCulture),
        _ => value.ToString() ?? string.Empty
    };
}
