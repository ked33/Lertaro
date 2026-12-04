using Lertaro.Plugins.CoreExtensions.Models;
using Lertaro.Plugins.CoreExtensions.Providers.QueryTokens;

namespace Lertaro.Plugins.CoreExtensions.Tests.Providers.QueryTokens;

[TestClass]
public sealed class CustomFilterRuleResolverTests
{
    [TestMethod]
    public void Expand_UnknownReferenceRejectsTheWholeRuleIncludingOtherwiseValidPatterns()
    {
        var result = new CustomFilterRuleResolver([], "@").Expand("*.txt; @missing", out var error);

        Assert.AreEqual(string.Empty, result);
        Assert.AreEqual("CoreExtensions_CustomFilter_RuleMissingReference", error);
    }

    [TestMethod]
    public void Expand_CycleRejectsTheWholeRule()
    {
        var filters = new List<CustomFilterItem>
        {
            new() { Keyword = "a", Rule = "*.txt; @b" }, new() { Keyword = "b", Rule = "@a" }
        };
        var result = new CustomFilterRuleResolver(filters, "@").Expand("@a", out var error);

        Assert.AreEqual(string.Empty, result);
        Assert.AreEqual("CoreExtensions_CustomFilter_RuleCycle", error);
    }

    [TestMethod]
    public void Expand_DeepChainStopsBeforeStackGrowth()
    {
        var filters = Enumerable.Range(0, 40).Select(index => new CustomFilterItem
        {
            Keyword = "f" + index, Rule = index == 39 ? "*.txt" : "@f" + (index + 1)
        }).ToList();

        Assert.AreEqual(string.Empty, new CustomFilterRuleResolver(filters, "@").Expand("@f0", out var error));
        Assert.AreEqual("CoreExtensions_CustomFilter_RuleTooComplex", error);
    }

    [TestMethod]
    public void Expand_RepeatedBranchingReferencesAreVisitedOnce()
    {
        var filters = Enumerable.Range(0, 28).Select(index => new CustomFilterItem
        {
            Keyword = "f" + index, Rule = index == 27 ? "*.txt" : $"@f{index + 1}; @f{index + 1}"
        }).ToList();

        Assert.AreEqual("*.txt", new CustomFilterRuleResolver(filters, "@").Expand("@f0", out var error));
        Assert.IsNull(error);
    }

    [TestMethod]
    public void Expand_ExcessiveInputOrTokenCountFailsClosed()
    {
        var resolver = new CustomFilterRuleResolver([], "@");
        foreach (var rule in new[] { new string('x', 65_537), string.Join(';', Enumerable.Repeat("*.txt", 4097)) })
        {
            Assert.AreEqual(string.Empty, resolver.Expand(rule, out var error));
            Assert.AreEqual("CoreExtensions_CustomFilter_RuleTooComplex", error);
        }
    }

    [TestMethod]
    public void Expand_DisabledReferenceRetainsTheDistinctRowAndKeywordPolicies()
    {
        var filters = new List<CustomFilterItem> { new() { Keyword = "off", Rule = "*.lnk", Enabled = false } };

        Assert.AreEqual(string.Empty, new CustomFilterRuleResolver(filters, "@").Expand("@off", out var error));
        Assert.AreEqual("CoreExtensions_CustomFilter_RuleEmpty", error);
        Assert.AreEqual("*.lnk", new CustomFilterRuleResolver(filters, "@", true).Expand("@off", out error));
        Assert.IsNull(error);
        Assert.AreEqual("*.txt", new CustomFilterRuleResolver(filters, "@").Expand("@off; *.txt", out error));
        Assert.IsNull(error);
    }

    [TestMethod]
    public void Expand_EnabledKeywordTakesPrecedenceOverDisabledDraftRegardlessOfOrder()
    {
        var filters = new List<CustomFilterItem>
        {
            new() { Keyword = "base", Rule = "*.lnk", Enabled = false },
            new() { Keyword = "BASE", Rule = "*.url" }
        };
        for (var pass = 0; pass < 2; pass++)
        {
            Assert.AreEqual("*.url", new CustomFilterRuleResolver(filters, "@").Expand("@base", out var error));
            Assert.IsNull(error);
            Assert.AreEqual("*.url", new CustomFilterRuleResolver(filters, "@", true).Expand("@base", out error));
            Assert.IsNull(error);
            filters.Reverse();
        }
    }
}
