using Lertaro.Core.SearchIndex.Fzf;

namespace Lertaro.Core.Tests.SearchIndex.Fzf;

[TestClass]
public sealed class FzfFuzzyMatcherTests
{
    [TestMethod]
    public void FuzzyMatchV2_PreservesFullMatrixScoresAndOffsetsWhenReusingTheSlab()
    {
        var slab = new FzfSlab();
        var buffers = new FzfByteBuffers();
        var random = new Random(54213);
        foreach (var scheme in Enum.GetValues<FzfScoringScheme>())
        foreach (var sensitive in new[] { false, true })
        {
            for (var i = 0; i < 600; i++)
            {
                var alphabet = i % 3 == 0 ? "aAab_b-1 KKΣσ报告" : "aAab_b-1 /";
                var text = new string(random.GetItems(alphabet.AsSpan(), random.Next(3, 70)));
                var query = i % 2 == 0 ? text.Substring(1, random.Next(2, text.Length))
                    : new string(text.Where((_, j) => j % 3 != 1).ToArray());
                var expected = FzfFuzzyMatcher.FuzzyMatchV2(text, query, sensitive, scheme, enableFastPaths: false);
                Assert.AreEqual(expected, FzfFuzzyMatcher.FuzzyMatchV2(text, query, sensitive, scheme, slab));
                if (System.Text.Ascii.IsValid(text))
                    Assert.AreEqual(expected, FzfByteMatcher.FuzzyMatchV2(System.Text.Encoding.ASCII.GetBytes(text),
                        System.Text.Encoding.ASCII.GetBytes(query), sensitive, scheme, slab, buffers));
            }
        }
    }

    [TestMethod]
    public void FuzzyMatchV2_LateRepeatedTailStillControlsTheV1Cutoff()
    {
        var query = new string('a', 400);
        foreach (var length in new[] { 400, 625, 626, 1200 })
        {
            var text = new string('a', length);
            var expected = FzfFuzzyMatcher.FuzzyMatchV2(text, query, false, FzfScoringScheme.Default, enableFastPaths: false);
            Assert.AreEqual(expected, FzfFuzzyMatcher.FuzzyMatchV2(text, query, false, FzfScoringScheme.Default));
            Assert.AreEqual(expected, FzfByteMatcher.FuzzyMatchV2(System.Text.Encoding.ASCII.GetBytes(text),
                System.Text.Encoding.ASCII.GetBytes(query), false, FzfScoringScheme.Default, new FzfSlab(), new FzfByteBuffers()));
        }
    }

    [TestMethod]
    public void FuzzyMatchV2_MixedCallsRetainTheSameTieBreaksAndCutoffAsTheFullMatrix()
    {
        var expectedSlab = new FzfSlab();
        var actualSlab = new FzfSlab();
        var referenceBytes = new FzfByteBuffers();
        var actualBytes = new FzfByteBuffers();
        var random = new Random(93014);
        for (var i = 0; i < 7000; i++)
        {
            var alphabet = i % 3 == 0 ? "aaAA报告Σσ K123ḿ" : "Aaab_ b.z-0";
            var text = new string(random.GetItems(alphabet.AsSpan(), random.Next(3, 105)));
            var query = i % 4 == 0 ? text.Substring(1, random.Next(2, text.Length))
                : new string(text.Where(_ => random.Next(3) == 0).ToArray());
            var scheme = (FzfScoringScheme)random.Next(3);
            var sensitive = random.Next(2) == 0;
            var expected = FzfFuzzyMatcher.FuzzyMatchV2(text, query, sensitive, scheme, expectedSlab, false);
            Assert.AreEqual(expected, FzfFuzzyMatcher.FuzzyMatchV2(text, query, sensitive, scheme, actualSlab));
            if (!System.Text.Ascii.IsValid(text))
                continue;
            var bytes = System.Text.Encoding.ASCII.GetBytes(text);
            var term = System.Text.Encoding.ASCII.GetBytes(query);
            var byteResult = FzfByteMatcher.FuzzyMatchV2(bytes, term, sensitive, scheme, expectedSlab, referenceBytes, false);
            Assert.AreEqual(byteResult, FzfByteMatcher.FuzzyMatchV2(bytes, term, sensitive, scheme, actualSlab, actualBytes));
        }
    }

    [TestMethod]
    public void FuzzyMatchV2_SharedPrefixRequiresIdenticalTermCaseSchemeAndV2Budget()
    {
        var slab = new FzfSlab();
        var buffers = new FzfByteBuffers();
        var term = "report"u8.ToArray();
        foreach (var scheme in Enum.GetValues<FzfScoringScheme>())
        foreach (var sensitive in new[] { false, true })
        foreach (var text in new[] { "Project-Report-1", "Project-Report-2.txt", "Project-Report-3.report", "Project-reports" })
        {
            foreach (var first in new[] { (byte)'r', (byte)'R' })
            {
                term[0] = first;
                var repeated = System.Text.Encoding.ASCII.GetBytes(text + "-more");
                var reference = FzfFuzzyMatcher.FuzzyMatchV2(text + "-more", System.Text.Encoding.ASCII.GetString(term),
                    sensitive, scheme, enableFastPaths: false);
                Assert.AreEqual(reference, FzfByteMatcher.FuzzyMatchV2(repeated, term, sensitive, scheme, slab, buffers));
                var expected = FzfFuzzyMatcher.FuzzyMatchV2(text, System.Text.Encoding.ASCII.GetString(term), sensitive, scheme, enableFastPaths: false);
                Assert.AreEqual(expected, FzfByteMatcher.FuzzyMatchV2(System.Text.Encoding.ASCII.GetBytes(text), term,
                    sensitive, scheme, slab, buffers));
            }
        }
        var query = new string('a', 400);
        foreach (var length in new[] { 400, 625, 626, 1200, 400 })
        {
            var text = new string('a', length);
            var expected = FzfFuzzyMatcher.FuzzyMatchV2(text, query, false, FzfScoringScheme.Default, enableFastPaths: false);
            Assert.AreEqual(expected, FzfFuzzyMatcher.FuzzyMatchV2(text, query, false, FzfScoringScheme.Default, slab));
        }
    }

    [TestMethod]
    public void FuzzyMatchV2_AsciiSingleCharacterPreservesFirstBoundaryAndCase()
    {
        var slab = new FzfSlab();
        var buffers = new FzfByteBuffers();
        foreach (var scheme in Enum.GetValues<FzfScoringScheme>())
        foreach (var sensitive in new[] { true, false })
        foreach (var text in new[] { "aR-Report r", "rR", "1.2 3x", "csharp", "Project-Report", new string('a', 300) + "R" })
        foreach (var query in new[] { "R", "r", "2", "-", "a", " " })
        {
            var expected = FzfFuzzyMatcher.FuzzyMatchV2(text, query, sensitive, scheme, enableFastPaths: false);
            Assert.AreEqual(expected, FzfByteMatcher.FuzzyMatchV2(System.Text.Encoding.ASCII.GetBytes(text),
                System.Text.Encoding.ASCII.GetBytes(query), sensitive, scheme, slab, buffers));
        }
    }

    [TestMethod]
    public void FuzzyMatchV2_EmptyPattern_MatchesAtStartWithZeroScore()
    {
        var result = FzfFuzzyMatcher.FuzzyMatchV2("anything.txt", "", caseSensitive: false, FzfScoringScheme.Default);

        Assert.AreEqual(0, result.Start);
        Assert.AreEqual(0, result.End);
        Assert.AreEqual(0, result.Score);
    }

    [TestMethod]
    public void FuzzyMatchV2_PatternLongerThanText_NoMatch()
    {
        var result = FzfFuzzyMatcher.FuzzyMatchV2("abc", "abcdef", caseSensitive: false, FzfScoringScheme.Default);

        Assert.AreEqual(-1, result.Start);
        Assert.AreEqual(-1, result.End);
    }

    [TestMethod]
    public void FuzzyMatchV2_ContiguousSubstring_Matches()
    {
        var result = FzfFuzzyMatcher.FuzzyMatchV2("readme.md", "read", caseSensitive: false, FzfScoringScheme.Default);

        Assert.AreEqual(0, result.Start);
        Assert.AreEqual(4, result.End);
        Assert.IsGreaterThan(0, result.Score);
    }

    [TestMethod]
    public void FuzzyMatchV2_OutOfOrderCharacters_DoNotMatch()
    {
        // "readme.md" contains r, e, a, d in that scanning order but not "d" before "r" -- a pattern
        // requiring the letters in a different relative order than they appear should not match.
        var result = FzfFuzzyMatcher.FuzzyMatchV2("read", "dare", caseSensitive: false, FzfScoringScheme.Default);

        Assert.AreEqual(-1, result.Start);
    }

    [TestMethod]
    public void FuzzyMatchV2_ScatteredCharactersInOrder_StillMatch()
    {
        // "lertaro" contains l, r, o as a scattered subsequence at indices 0, 2, 6.
        var result = FzfFuzzyMatcher.FuzzyMatchV2("lertaro", "lro", caseSensitive: false, FzfScoringScheme.Default);

        Assert.AreEqual(0, result.Start);
        Assert.AreEqual(7, result.End);
    }

    [TestMethod]
    public void FuzzyMatchV2_CaseInsensitiveByDefault_MatchesDifferentCase()
    {
        var result = FzfFuzzyMatcher.FuzzyMatchV2("README.md", "read", caseSensitive: false, FzfScoringScheme.Default);

        Assert.AreNotEqual(-1, result.Start);
    }

    [TestMethod]
    public void FuzzyMatchV2_CaseSensitive_RejectsDifferentCase()
    {
        var result = FzfFuzzyMatcher.FuzzyMatchV2("README.md", "read", caseSensitive: true, FzfScoringScheme.Default);

        Assert.AreEqual(-1, result.Start);
    }

    [TestMethod]
    public void FuzzyMatchV2_ConsecutiveMatch_ScoresHigherThanScattered()
    {
        var consecutive = FzfFuzzyMatcher.FuzzyMatchV2("abcdef", "abc", caseSensitive: false, FzfScoringScheme.Default);
        var scattered = FzfFuzzyMatcher.FuzzyMatchV2("axbxcx", "abc", caseSensitive: false, FzfScoringScheme.Default);

        Assert.IsGreaterThan(scattered.Score, consecutive.Score);
    }
}
