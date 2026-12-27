using System.Runtime.InteropServices;

namespace Lertaro.Core.SearchIndex.Fzf;

internal sealed class FzfSlab
{
    private char[] _chars = Array.Empty<char>();
    private short[] _bonus = Array.Empty<short>();
    private int[] _first = Array.Empty<int>();
    private short[] _scores = Array.Empty<short>();
    private short[] _consecutive = Array.Empty<short>();

    // Only the most recent V2 matrix is reusable. Identical inputs through the first
    // complete match write exactly the same cells, including the same gaps left untouched
    // by backtracking. Any other matrix writer (including position recovery) invalidates it.
    private byte[] _key = [];
    private int _prefixLength;
    private int _patternLength;
    private bool _bytes;
    private bool _caseSensitive;
    private FzfScoringScheme _scheme;
    private FzfMatchResult _last;

    public bool TryReuse<T>(ReadOnlySpan<T> text, ReadOnlySpan<T> pattern, bool caseSensitive,
        FzfScoringScheme scheme, out FzfMatchResult result) where T : unmanaged
    {
        result = _last;
        if (_prefixLength == 0 || _prefixLength > text.Length || _patternLength != pattern.Length
            || _bytes != (typeof(T) == typeof(byte)) || _caseSensitive != caseSensitive || _scheme != scheme
            || (long)text.Length * pattern.Length > FzfAlgorithm.MaxV2Cells)
            return false;

        var prefix = MemoryMarshal.AsBytes(text[.._prefixLength]);
        var term = MemoryMarshal.AsBytes(pattern);
        return prefix.SequenceEqual(_key.AsSpan(0, prefix.Length))
            && term.SequenceEqual(_key.AsSpan(prefix.Length, term.Length));
    }

    public void Remember<T>(ReadOnlySpan<T> prefix, ReadOnlySpan<T> pattern, bool caseSensitive,
        FzfScoringScheme scheme, FzfMatchResult result) where T : unmanaged
    {
        // ponytail: cap the key at 4 KiB per worker. Longer prefixes use the ordinary matcher.
        if (prefix.Length > 1024)
            return;
        var text = MemoryMarshal.AsBytes(prefix);
        var term = MemoryMarshal.AsBytes(pattern);
        if (_key.Length < text.Length + term.Length)
            _key = new byte[Grow(text.Length + term.Length)];
        text.CopyTo(_key);
        term.CopyTo(_key.AsSpan(text.Length));
        _prefixLength = prefix.Length;
        _patternLength = pattern.Length;
        _bytes = typeof(T) == typeof(byte);
        _caseSensitive = caseSensitive;
        _scheme = scheme;
        _last = result;
    }

    public char[] Chars(int length)
    {
        if (_chars.Length < length)
            _chars = new char[Grow(length)];
        return _chars;
    }

    public short[] Bonus(int length)
    {
        if (_bonus.Length < length)
            _bonus = new short[Grow(length)];
        return _bonus;
    }

    public int[] First(int length)
    {
        if (_first.Length < length)
            _first = new int[Grow(length)];
        return _first;
    }

    public short[] Scores(int length)
    {
        if (_scores.Length < length)
            _scores = new short[Grow(length)];
        return _scores;
    }

    public short[] Consecutive(int length)
    {
        _prefixLength = 0;
        if (_consecutive.Length < length)
            _consecutive = new short[Grow(length)];
        return _consecutive;
    }

    private static int Grow(int length)
    {
        var size = 256;
        while (size < length)
            size *= 2;
        return size;
    }
}
