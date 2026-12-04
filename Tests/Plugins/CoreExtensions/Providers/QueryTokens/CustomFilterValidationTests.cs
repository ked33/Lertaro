using System.Text.Json;
using Lertaro.Plugins.CoreExtensions.Models;
using Lertaro.Plugins.CoreExtensions.Providers.QueryTokens;
using Lertaro.PluginSdk.Services;

namespace Lertaro.Plugins.CoreExtensions.Tests.Providers.QueryTokens;

[TestClass]
[DoNotParallelize]
public sealed class CustomFilterValidationTests
{
    private Func<string, string> _previousLookup = null!;

    [TestInitialize]
    public void Initialize()
    {
        _previousLookup = TranslationService.LookupFunc;
        TranslationService.LookupFunc = key => key == "CoreExtensions_CustomFilter_RuleError" ? "{0}: {1}" : key;
        PluginSettingsService.GetSettingFunc = null;
    }

    [TestCleanup]
    public void Cleanup()
    {
        TranslationService.LookupFunc = _previousLookup;
        PluginSettingsService.GetSettingFunc = null;
    }

    [TestMethod]
    public void Validate_UsesPendingPrefixAndRawJsonWithoutSaving()
    {
        var pending = Pending([
            new() { Keyword = "base", Rule = "*.lnk", Enabled = false },
            new() { Keyword = "links", Rule = "!base", ShowAsRow = true }
        ]);
        pending[CustomFilterQueryTokenProvider.PrefixSettingKey] = "!";
        pending[CustomFilterQueryTokenProvider.SettingKey] = JsonSerializer.SerializeToElement(pending[CustomFilterQueryTokenProvider.SettingKey]);

        Assert.IsNull(CustomFilterValidation.Validate(pending));
    }

    [TestMethod]
    public void Validate_ReportsInvalidReferencesAndDuplicateKeywordsWithTheRowName()
    {
        var missing = Pending([new() { Keyword = "links", Label = "快捷方式", Rule = "@missing", ShowAsRow = true }]);
        Assert.AreEqual("快捷方式: CoreExtensions_CustomFilter_RuleMissingReference", CustomFilterValidation.Validate(missing));
        var duplicate = Pending([
            new() { Keyword = "lnk", Rule = "*.lnk" },
            new() { Keyword = " LNK ", Label = "Other", Rule = "*.url" }
        ]);
        Assert.AreEqual("Other: CoreExtensions_CustomFilter_RuleDuplicateKeyword", CustomFilterValidation.Validate(duplicate));
    }

    [TestMethod]
    public void Validate_AllowsNamedRowsWithoutKeywordsAndSkipsDisabledDraftRules() => Assert.IsNull(CustomFilterValidation.Validate(Pending([
            new() { Label = "快捷方式", Rule = "*.lnk", ShowAsRow = true },
            new() { Keyword = "links", Rule = "@missing", Enabled = false },
            new() { Keyword = "links", Rule = "*.lnk" }
        ])));

    [TestMethod]
    public void Validate_RejectsMalformedArrayAndEmptyEnabledRules()
    {
        var malformed = Pending([]);
        malformed[CustomFilterQueryTokenProvider.SettingKey] = JsonSerializer.SerializeToElement("not an array");
        Assert.AreEqual("CoreExtensions_CustomFilter_RuleInvalidConfiguration", CustomFilterValidation.Validate(malformed));
        Assert.AreEqual("links: CoreExtensions_CustomFilter_RuleEmpty",
            CustomFilterValidation.Validate(Pending([new() { Keyword = "links", Rule = "" }])));
    }

    private static Dictionary<string, object?> Pending(List<CustomFilterItem> filters) => new()
    {
        [CustomFilterQueryTokenProvider.SettingKey] = filters,
        [CustomFilterQueryTokenProvider.PrefixSettingKey] = "@"
    };
}
