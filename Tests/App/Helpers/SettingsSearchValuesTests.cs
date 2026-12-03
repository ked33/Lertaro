using Lertaro.App.Helpers;
using Lertaro.App.ViewModels.Settings;
using Lertaro.App.ViewModels.Settings.General;
using Lertaro.App.ViewModels.Settings.LocalSend;
using Lertaro.Core;

namespace Lertaro.App.Tests.Helpers;

[TestClass]
[DoNotParallelize]
public sealed class SettingsSearchValuesTests
{
    [TestMethod]
    public void GeneralText_UsesStagedPathAndNumericValues()
    {
        var settings = new UserSettings();
        var vm = new GeneralSettingsViewModel(settings);
        try
        {
            vm.FileManager.Path = @"C:\Tools\Manager.exe";
            vm.FileManager.Parameter = "/open {path}";
            vm.InlineSearchWindowMaxRows = 17;

            Assert.AreEqual(@"C:\Tools\Manager.exe", SettingsSearchValues.GeneralText("General_DefaultFileManagerPath", vm));
            Assert.AreEqual("/open {path}", SettingsSearchValues.GeneralText("General_DefaultFileManagerParameter", vm));
            Assert.AreEqual("17", SettingsSearchValues.GeneralText("General_InlineSearchWindowMaxRows", vm));

            vm.FileManager.Path = @"C:\Tools\Other.exe";
            Assert.AreEqual(@"C:\Tools\Other.exe", SettingsSearchValues.GeneralText("General_DefaultFileManagerPath", vm));
        }
        finally { vm.Cleanup(); }
    }

    [TestMethod]
    public void HotkeyText_UsesUnsavedBinding()
    {
        var settings = new UserSettings();
        var previous = settings.Hotkeys.QuickLookHotkey;
        var vm = new HotkeySettingsViewModel(settings, new BlacklistSettingsViewModel(settings), (_, _) => false);
        try
        {
            vm.QuickLookHotkey = "Alt+D1";

            Assert.AreEqual("Alt+D1", SettingsSearchValues.HotkeyText("Hotkeys_SelectQuickLook", vm));
            Assert.AreEqual(previous, settings.Hotkeys.QuickLookHotkey, "Searching must not apply staged edits.");
        }
        finally { vm.Cleanup(); }
    }

    [TestMethod]
    public void FavoriteText_TracksEditingRowsAndRemovals()
    {
        var vm = new FavoritesSettingsViewModel(new UserSettings());
        var item = new FavoriteItemViewModel
        {
            Name = "Old label", Path = @"C:\OldFolder", Hotkey = "Alt+D1",
            EditName = "New label", EditPath = @"C:\NewFolder", IsEditing = true
        };
        vm.Items.Add(item);

        var text = SettingsSearchValues.FavoriteText("Favorites_ListTitle", vm);
        StringAssert.Contains(text, "New label");
        StringAssert.Contains(text, @"C:\NewFolder");
        StringAssert.Contains(text, "Alt+D1");
        Assert.IsFalse(text.Contains("Old label", StringComparison.Ordinal));
        Assert.IsFalse(text.Contains(@"C:\OldFolder", StringComparison.Ordinal));

        vm.Items.Remove(item);
        Assert.AreEqual(string.Empty, SettingsSearchValues.FavoriteText("Favorites_ListTitle", vm));
    }

    [TestMethod]
    public void GeneralText_DoesNotSearchAuthenticationToken()
    {
        var vm = new GeneralSettingsViewModel(new UserSettings());
        try
        {
            vm.UpdateMirrors.GitLabToken = "test-secret-not-for-search";
            Assert.AreEqual(string.Empty, SettingsSearchValues.GeneralText("General_GitLabToken", vm));
            Assert.IsFalse(SettingsSearchValues.GeneralText("General_GitHubMirrors", vm)
                .Contains("test-secret-not-for-search", StringComparison.Ordinal));
        }
        finally { vm.Cleanup(); }
    }

    [TestMethod]
    public void LocalSendText_SearchesOrdinaryValuesButNotReceivePin()
    {
        var vm = new LocalSendSettingsViewModel(new UserSettings())
        {
            DeviceAlias = "Test device",
            Port = 53318,
            ReceivePin = "8492"
        };

        Assert.AreEqual("Test device", SettingsSearchValues.LocalSendText("Settings_LocalSend_DeviceAlias", vm));
        Assert.AreEqual("53318", SettingsSearchValues.LocalSendText("Settings_LocalSend_Port", vm));
        Assert.AreEqual(string.Empty, SettingsSearchValues.LocalSendText("Settings_LocalSend_ReceivePin", vm));
    }
}
