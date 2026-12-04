using System.Text.Json;
using Lertaro.App.ViewModels.Settings.Plugins;
using Lertaro.Core;
using Lertaro.PluginSdk.Abstractions;

namespace Lertaro.App.Tests.ViewModels.Settings.Plugins;

[TestClass]
[DoNotParallelize]
public sealed class PluginConfigActivationOrderTests
{
    private static Dictionary<string, object> Row(string name, bool shown = false, object? order = null) => new()
    {
        ["Name"] = name, ["ShowAsRow"] = shown, ["Enabled"] = true,
        ["ShowAsRowOrder"] = order ?? 0L, ["UnknownMetadata"] = "discard me"
    };

    private static PluginConfigFieldViewModel Field(UserSettings settings, params Dictionary<string, object>[] rows)
    {
        settings.SetPluginSetting("plugin", "Rows", JsonSerializer.SerializeToElement(rows));
        return NewField(settings);
    }

    private static PluginConfigFieldViewModel NewField(UserSettings settings, bool optIn = true) => new("plugin", new()
    {
        Key = "Rows", FieldType = ConfigFieldType.Array, DefaultValue = new[] { Row("default", true) },
        ActivationOrderField = optIn ? "ShowAsRow" : null, AllowEntryTransfer = true,
        SubFields =
        [
            new() { Key = "Name", FieldType = ConfigFieldType.Text, DefaultValue = "" },
            new() { Key = "Enabled", FieldType = ConfigFieldType.Boolean, DefaultValue = true },
            new() { Key = "ShowAsRow", FieldType = ConfigFieldType.Boolean, DefaultValue = false }
        ]
    }, settings, pluginVersion: "1.0.0");

    private static void Show(PluginConfigArrayItemViewModel item, bool value) =>
        item.Children.Single(child => child.SchemaField.Key == "ShowAsRow").Value = value;

    private static string[] NamesInOrder(PluginConfigFieldViewModel field) => field.ArrayItems
        .Where(item => item.IsActivationEnabled).OrderBy(item => item.ActivationOrder)
        .Select(item => (string)item.Children.Single(child => child.SchemaField.Key == "Name").Value!).ToArray();

    [TestMethod]
    public void ActivationOrder_RecordsClickOrderAndReenableAppendsBeforeSave()
    {
        var field = Field(new UserSettings(), Row("a"), Row("b"), Row("c"));
        Show(field.ArrayItems[2], true);
        Show(field.ArrayItems[0], true);
        Show(field.ArrayItems[1], true);
        CollectionAssert.AreEqual(new[] { "c", "a", "b" }, NamesInOrder(field));
        var unchanged = field.ArrayItems[0].ActivationOrder;
        Show(field.ArrayItems[0], true);
        Assert.AreEqual(unchanged, field.ArrayItems[0].ActivationOrder);

        Show(field.ArrayItems[2], false);
        Assert.AreEqual(0L, field.ArrayItems[2].ActivationOrder);
        Show(field.ArrayItems[2], true);
        CollectionAssert.AreEqual(new[] { "a", "b", "c" }, NamesInOrder(field));
    }

    [TestMethod]
    public void LoadingLegacyAndInvalidOrders_IsStableAndDoesNotPersistOrMarkDirty()
    {
        var settings = new UserSettings();
        var field = Field(settings, Row("numbered", true, 20L), Row("legacy", true), Row("bad", true, "bad"),
            Row("negative", true, -8L), Row("disabled", false, 30L));
        var saved = settings.GetPluginSetting<JsonElement>("plugin", "Rows", default).GetRawText();

        CollectionAssert.AreEqual(new[] { "legacy", "bad", "negative", "numbered" }, NamesInOrder(field));
        Assert.AreEqual(0L, field.ArrayItems[4].ActivationOrder);
        Assert.IsFalse(field.IsDirty);
        Assert.AreEqual(saved, settings.GetPluginSetting<JsonElement>("plugin", "Rows", default).GetRawText());
        var value = (Dictionary<string, object?>)field.ArrayItems[0].GetValue()!;
        Assert.IsTrue(value.ContainsKey("ShowAsRowOrder"));
        Assert.IsFalse(value.ContainsKey("UnknownMetadata"));
        var pending = Assert.IsInstanceOfType<List<object?>>(field.SearchValue);
        Assert.HasCount(5, pending);
        Assert.AreEqual(4L, ((Dictionary<string, object?>)pending[0]!)["ShowAsRowOrder"]);
    }

    [TestMethod]
    public void ReorderRenameAndEnableSwitch_DoNotChangeOrder_CommitSurvivesReload()
    {
        var settings = new UserSettings();
        var field = Field(settings, Row("a", true, 2L), Row("b", true, 1L));
        var a = field.ArrayItems[0];
        _ = field.ArrayItems;
        a.Children.Single(child => child.SchemaField.Key == "Name").Value = "renamed";
        a.Children.Single(child => child.SchemaField.Key == "Enabled").Value = false;
        a.Children.Single(child => child.SchemaField.Key == "Enabled").Value = true;
        field.ArrayItems.Move(0, 1);
        field.Commit();

        CollectionAssert.AreEqual(new[] { "b", "renamed" }, NamesInOrder(NewField(settings)));
    }

    [TestMethod]
    public void ResetDiscardsPendingActivationAndEmptyArrayStaysEmpty()
    {
        var settings = new UserSettings();
        var field = Field(settings, Row("a"), Row("b"));
        Show(field.ArrayItems[1], true);
        field.ResetChildrenAndArrayItems();
        Assert.IsEmpty(NamesInOrder(field));
        Assert.IsEmpty(Field(new UserSettings()).ArrayItems);
    }

    [TestMethod]
    public void CopyAndImportAppendWithoutExportingLocalOrderMetadata()
    {
        var field = Field(new UserSettings(), Row("a", true, 1L), Row("b", true, 2L));
        field.SelectedArrayItem = field.ArrayItems[0];
        field.DuplicateCommand.Execute(null);
        var duplicate = field.SelectedArrayItem!;
        Assert.AreEqual(3L, duplicate.ActivationOrder);
        var bytes = field.ExportEntry();
        using var exported = JsonDocument.Parse(bytes);
        Assert.IsFalse(exported.RootElement.GetProperty("item").TryGetProperty("ShowAsRowOrder", out _));
        field.ImportEntry(bytes);
        Assert.AreEqual(4L, field.SelectedArrayItem!.ActivationOrder);
        CollectionAssert.AreEqual(new[] { "a", "b", "a", "a" }, NamesInOrder(field));
    }

    [TestMethod]
    public void AppendingAtLongLimitRenumbersWithoutChangingRelativeOrder()
    {
        var field = Field(new UserSettings(), Row("a", true, 1L), Row("b"));
        field.ArrayItems[0].ActivationOrder = long.MaxValue;
        Show(field.ArrayItems[1], true);
        CollectionAssert.AreEqual(new[] { "a", "b" }, NamesInOrder(field));
        Assert.AreEqual(1L, field.ArrayItems[0].ActivationOrder);
        Assert.AreEqual(2L, field.ArrayItems[1].ActivationOrder);
    }

    [TestMethod]
    public void OrdinaryArraysDoNotPreserveOrInterpretOrderMetadata()
    {
        var settings = new UserSettings();
        settings.SetPluginSetting("plugin", "Rows", new[] { Row("a", true, 99L) });
        var field = NewField(settings, optIn: false);
        Assert.IsFalse(((Dictionary<string, object?>)field.ArrayItems[0].GetValue()!).ContainsKey("ShowAsRowOrder"));
        Assert.AreEqual(0L, field.ArrayItems[0].ActivationOrder);
    }
}
