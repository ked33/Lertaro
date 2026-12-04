using System.Text.Json;
using Lertaro.App.ViewModels.Settings.Plugins;
using Lertaro.Core;
using Lertaro.PluginSdk.Abstractions;

namespace Lertaro.App.Tests.ViewModels.Settings.Plugins;

[TestClass]
[DoNotParallelize]
public sealed class PluginConfigValidationTests
{
    [TestMethod]
    public void ValidatePending_UsesStagedNestedValuesWithoutLoadingUnvisitedEditors()
    {
        var settings = new UserSettings();
        var raw = JsonSerializer.SerializeToElement(new[] { new { Rule = "*.lnk" } });
        settings.SetPluginSetting("plugin", "Rows", raw);
        var prefix = new PluginConfigFieldViewModel("plugin", new()
        {
            Key = "Tokens", FieldType = ConfigFieldType.Group,
            SubFields = [new() { Key = "Prefix", FieldType = ConfigFieldType.Text, DefaultValue = "@" }]
        }, settings);
        var filters = new PluginConfigFieldViewModel("plugin", new()
        {
            Key = "Filters", FieldType = ConfigFieldType.Group,
            SubFields = [new() { Key = "Rows", FieldType = ConfigFieldType.Array, DefaultValue = Array.Empty<object>() }]
        }, settings);
        prefix.Children[0].Value = "!";
        var calls = 0;
        var plugin = new PluginInfoViewModel("Test", "1", "plugin.dll", "1", [], [prefix, filters],
            validateConfig: values =>
            {
                calls++;
                Assert.AreEqual("!", values["Prefix"]);
                Assert.AreEqual(raw.GetRawText(), Assert.IsInstanceOfType<JsonElement>(values["Rows"]).GetRawText());
                return "invalid rule";
            });

        Assert.AreEqual("invalid rule", PluginConfigValidation.ValidatePending([plugin]));
        Assert.AreEqual(1, calls);
        Assert.IsFalse(filters.HasLoadedChildren);
    }

    [TestMethod]
    public void ValidatePending_LoadedArrayUsesDraggedOrderBeforeCommit()
    {
        var field = new PluginConfigFieldViewModel("plugin", new()
        {
            Key = "Rows", FieldType = ConfigFieldType.Array, DefaultValue = new[] { "first", "second", "third" }
        }, new UserSettings());
        var rows = field.ArrayItems;
        // DragReorder uses IList removal/insertion, without the editor buttons' serialization callback.
        var moved = rows[0];
        rows.RemoveAt(0);
        rows.Insert(2, moved);
        var calls = 0;
        var plugin = new PluginInfoViewModel("Test", "1", "plugin.dll", "1", [], [field],
            validateConfig: values =>
            {
                calls++;
                var pending = Assert.IsInstanceOfType<IEnumerable<object?>>(values["Rows"]);
                CollectionAssert.AreEqual(new[] { "second", "third", "first" }, pending.Cast<string>().ToArray());
                return null;
            });

        Assert.IsNull(PluginConfigValidation.ValidatePending([plugin]));
        Assert.AreEqual(1, calls);
        Assert.IsTrue(field.IsDirty, "Validation must not commit or clear the pending edit.");
        Assert.IsNull(field.Settings.GetPluginSetting<object?>("plugin", "Rows", null));
    }

    [TestMethod]
    public void ValidatePending_UnloadedArrayKeepsRawValueWhenSiblingWasEdited()
    {
        var settings = new UserSettings();
        var raw = JsonSerializer.SerializeToElement(new[] { new { Rule = "*.png" } });
        settings.SetPluginSetting("plugin", "Rows", raw);
        var rows = new PluginConfigFieldViewModel("plugin", new()
        {
            Key = "Rows", FieldType = ConfigFieldType.Array, DefaultValue = Array.Empty<object>()
        }, settings);
        var sibling = new PluginConfigFieldViewModel("plugin", new()
        {
            Key = "Prefix", FieldType = ConfigFieldType.Text, DefaultValue = "@"
        }, settings);
        sibling.Value = "!";
        var plugin = new PluginInfoViewModel("Test", "1", "plugin.dll", "1", [], [rows, sibling],
            validateConfig: values =>
            {
                Assert.AreEqual(raw.GetRawText(), Assert.IsInstanceOfType<JsonElement>(values["Rows"]).GetRawText());
                return "checked";
            });

        Assert.AreEqual("checked", PluginConfigValidation.ValidatePending([plugin]));
        Assert.IsFalse(rows.HasLoadedArrayItems, "Validation must not construct unvisited array editors.");
    }

    [TestMethod]
    public void ValidatePending_LoadedObjectIncludesEditedChildValues()
    {
        var settings = new UserSettings();
        var field = new PluginConfigFieldViewModel("plugin", new()
        {
            Key = "Options", FieldType = ConfigFieldType.Object,
            SubFields = [new() { Key = "Prefix", FieldType = ConfigFieldType.Text, DefaultValue = "@" }]
        }, settings);
        field.Children[0].Value = "!";
        var plugin = new PluginInfoViewModel("Test", "1", "plugin.dll", "1", [], [field],
            validateConfig: values =>
            {
                var pending = Assert.IsInstanceOfType<IReadOnlyDictionary<string, object?>>(values["Options"]);
                Assert.AreEqual("!", pending["Prefix"]);
                return "checked";
            });

        Assert.AreEqual("checked", PluginConfigValidation.ValidatePending([plugin]));
        Assert.IsTrue(field.IsDirty);
        Assert.IsNull(settings.GetPluginSetting<object?>("plugin", "Options", null));
    }

    [TestMethod]
    public void ValidatePending_DoesNotValidateUneditedPlugin()
    {
        var plugin = new PluginInfoViewModel("Test", "1", "plugin.dll", "1", [], [],
            validateConfig: _ => throw new InvalidOperationException("An untouched plugin must not be validated."));
        Assert.IsNull(PluginConfigValidation.ValidatePending([plugin]));
        Assert.IsNull(PluginConfigValidation.ValidatePending(null));
    }
}
