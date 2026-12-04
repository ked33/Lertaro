using Lertaro.PluginSdk.Helpers;
using System.Text.Json;

namespace Lertaro.PluginSdk.Tests.Helpers;

[TestClass]
public sealed class FileTypeFilterTests
{
    [TestMethod]
    public void ExtensionFilter_ExcludesDirectoriesAndMatchesCaseInsensitively()
    {
        var filter = new FileTypeFilter("lnk; *.pdf");
        Assert.IsTrue(filter.Matches("Example.LNK", false));
        Assert.IsTrue(filter.Matches("Example.pdf", false));
        Assert.IsFalse(filter.Matches("Example.lnk", true));
        Assert.IsFalse(filter.Matches("Example.lnk.exe", false));
    }

    [TestMethod]
    public void ExplicitFolderAndFileRulesRetainTheirMeaning()
    {
        Assert.IsTrue(new FileTypeFilter("folder; *.lnk").Matches("Docs", true));
        Assert.IsTrue(new FileTypeFilter("file").Matches("LICENSE", false));
        Assert.IsFalse(new FileTypeFilter("file").Matches("Docs", true));
        Assert.IsFalse(new FileTypeFilter("").Matches("Example.lnk", false));
        Assert.IsFalse(new FileTypeFilter("*.*").Matches("LICENSE", false));
    }

    [TestMethod]
    [DataRow("report.pdf", false, true)]
    [DataRow("report.docx", false, false)]
    [DataRow("report.txt", false, false)]
    [DataRow("report.pdf", true, false)]
    public void Intersection_PreservesOrWithinRulesAndAndBetweenRules(string name, bool directory, bool expected)
    {
        var rule = FileTypeFilter.IntersectRules("*.pdf; *.docx", "*.pdf; *.txt");

        Assert.IsNotNull(rule);
        Assert.AreEqual(expected, new FileTypeFilter(rule).Matches(name, directory));
    }

    [TestMethod]
    public void Intersection_ClearingCategoryPreservesTheSessionAndEmptyRulesStayEmpty()
    {
        Assert.IsNull(FileTypeFilter.IntersectRules(null, null));
        Assert.AreEqual("*.pdf", FileTypeFilter.IntersectRules(null, "*.pdf"));
        Assert.AreEqual("*.pdf", FileTypeFilter.IntersectRules("*.pdf", null));
        Assert.IsFalse(new FileTypeFilter(FileTypeFilter.IntersectRules("", "file; folder")!).Matches("report.pdf", false));
        Assert.IsFalse(new FileTypeFilter(FileTypeFilter.IntersectRules("file; folder", " ")!).Matches("Docs", true));
        Assert.IsFalse(new FileTypeFilter(FileTypeFilter.IntersectRules(null, "")!).Matches("report.pdf", false));
    }

    [TestMethod]
    public void Intersection_FileAndFolderRulesStayIndependent()
    {
        var files = new FileTypeFilter(FileTypeFilter.IntersectRules("folder; *.pdf", "file")!);
        Assert.IsTrue(files.Matches("report.pdf", false));
        Assert.IsFalse(files.Matches("report.txt", false));
        Assert.IsFalse(files.Matches("Docs", true));
        var folders = new FileTypeFilter(FileTypeFilter.IntersectRules("folder; *.pdf", "folder")!);
        Assert.IsTrue(folders.Matches("Docs", true));
        Assert.IsFalse(folders.Matches("report.pdf", false));
    }

    [TestMethod]
    public void Intersection_FlattensRepeatedCompositionAndPreservesLiteralCharacters()
    {
        var first = FileTypeFilter.IntersectRules("*a&b*; folder", "*.pdf; folder");
        var combined = FileTypeFilter.IntersectRules(first, "file");
        var filter = new FileTypeFilter(combined!);

        Assert.IsTrue(filter.Matches("a&b.pdf", false));
        Assert.IsFalse(filter.Matches("a&b.txt", false));
        Assert.IsFalse(filter.Matches("other.pdf", false));
        Assert.IsFalse(filter.Matches("Docs", true));
        Assert.AreEqual(combined, FileTypeFilter.IntersectRules(combined, "file"));
    }

    [TestMethod]
    public void Intersection_InvalidNestedAndOversizedEnvelopesMatchNothing()
    {
        const string prefix = "\0Lertaro.FileTypeFilter.All:";
        var nested = prefix + JsonSerializer.Serialize(new[] { prefix + "[\"file\"]" });
        var invalid = new[]
        {
            prefix + "not json",
            prefix + "null",
            prefix + "[]",
            prefix + "[null]",
            prefix + "[[[\"file\"]]]",
            nested,
            prefix + JsonSerializer.Serialize(Enumerable.Repeat("file", 33)),
            prefix + JsonSerializer.Serialize(new[] { new string('*', 65_536) })
        };

        foreach (var rule in invalid)
        {
            var filter = new FileTypeFilter(rule);
            Assert.IsFalse(filter.Matches("report.pdf", false));
            Assert.IsFalse(filter.Matches("Docs", true));
            Assert.AreEqual(string.Empty, FileTypeFilter.IntersectRules(rule, "file"));
        }
    }

    [TestMethod]
    public void Intersection_BoundsFlattenedRuleCountAndEncodedLength()
    {
        string? combined = null;
        for (var index = 0; index < 32; index++)
            combined = FileTypeFilter.IntersectRules(combined, $"*; *.type{index}");
        Assert.IsTrue(new FileTypeFilter(combined!).Matches("report.pdf", false));
        Assert.AreEqual(string.Empty, FileTypeFilter.IntersectRules(combined, "*.overflow"));
        Assert.AreEqual(string.Empty, FileTypeFilter.IntersectRules(new string('*', 65_537), "file"));
        Assert.AreEqual(string.Empty, FileTypeFilter.IntersectRules(new string('文', 12_000), "file"));
    }
}
