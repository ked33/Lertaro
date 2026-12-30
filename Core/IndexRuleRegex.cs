using System.Text.RegularExpressions;

namespace Lertaro.Core;

/// <summary>One path regex shared by the search workers for the lifetime of a rule set.</summary>
internal sealed class IndexRuleRegex(string pattern)
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly TimeSpan RetryTimeout = TimeSpan.FromSeconds(1);

    private Regex? _regex = new(pattern, Options | RegexOptions.Compiled, TimeSpan.FromMilliseconds(50));

    public string Pattern { get; } = pattern;

    public bool IsMatch(ReadOnlySpan<char> text)
    {
        while (Volatile.Read(ref _regex) is { } regex)
        {
            try
            {
                return regex.IsMatch(text);
            }
            catch (RegexMatchTimeoutException)
            {
                // Even a suffix check can hit 50 ms under load. Retry the same input before deciding
                // whether to exclude it. Only the worker that retires the rule logs the failure.
                var next = regex.MatchTimeout == RetryTimeout ? null : CreateRetry();
                if (Interlocked.CompareExchange(ref _regex, next, regex) == regex && next == null)
                    Logger.Log($"[ExclusionRuleSet] Regex '{Pattern}' timed out again and is disabled for this rule set.", LogLevel.Warn);
            }
        }

        return false;
    }

    private Regex CreateRetry()
    {
        // Keep the linear-time matcher for later entries so one bad pattern cannot stall a drive scan.
        try
        {
            return new(Pattern, Options | RegexOptions.NonBacktracking, RetryTimeout);
        }
        catch (NotSupportedException)
        {
            // Lookarounds and backreferences require the original engine.
            return new(Pattern, Options | RegexOptions.Compiled, RetryTimeout);
        }
    }
}
