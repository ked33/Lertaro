using System.Text;
using Lertaro.Core.IndexV2.Alias;
using Lertaro.Core.IndexV2.Delta;
using Lertaro.Core.SearchIndex;
using Lertaro.Core.SearchIndex.Fzf;

namespace Lertaro.Core.IndexV2.Persistence;

// Assign UIDs in final row order. A nonnegative source is a UID in the mapping, a negative
// one is the complement of a new string's index. Only changed names need a string dictionary.
internal sealed class SnapshotNames
{
    private readonly Snapshot? _source;
    private readonly int[] _mapped;
    private readonly List<int> _sources;
    private readonly Dictionary<string, int> _byName = new(StringComparer.Ordinal);
    private readonly List<string> _fresh = new();
    private readonly HashSet<int> _candidateHashes = new();
    internal readonly string Fingerprint = AliasProviderRegistry.ComputeProvidersFingerprint();
    internal int Count => _sources.Count;
    internal ulong[] Masks = [];
    internal uint[] Offsets = [];
    internal byte[] Blob = [];
    internal ulong[] AsciiBits = [];
    internal int[] AliasStarts = [];
    internal readonly List<uint> AliasOffsets = new() { 0 };
    internal readonly List<byte> ProviderIds = new();
    internal readonly MemoryStream AliasBlob = new();

    internal SnapshotNames(FrozenDelta? delta)
    {
        _source = delta?.Snapshot;
        var count = _source?.UniqueCount ?? 0;
        _mapped = new int[count];
        _sources = new List<int>(count);
        if (delta == null) return;
        foreach (var record in delta.Overrides.Values) Register(record.Name);
        foreach (ref readonly var record in delta.Added.AsSpan())
            if (!record.IsDeleted) Register(record.Name);
    }

    private void Register(string name)
    {
        if (_byName.TryAdd(name, -1))
            _candidateHashes.Add(Hash(SnapshotFormat.NameEncoding.GetBytes(name)));
    }

    private static int Hash(ReadOnlySpan<byte> bytes)
    {
        var hash = new HashCode();
        hash.AddBytes(bytes);
        return hash.ToHashCode();
    }

    internal uint Intern(string name)
    {
        if (_byName.TryGetValue(name, out var uid) && uid >= 0) return (uint)uid;
        _byName[name] = uid = Count;
        _sources.Add(~_fresh.Count);
        _fresh.Add(name);
        return (uint)uid;
    }

    internal uint InternBase(int original)
    {
        if (_mapped[original] != 0) return (uint)(_mapped[original] - 1);
        var uid = Count;
        // A hash hit is only a filter. Check exact ordinal equality, including when a new
        // low-ID link introduced this name before its first surviving base row.
        if (_candidateHashes.Count != 0 && _candidateHashes.Contains(Hash(_source!.UniqueNameUtf8(original))))
        {
            var name = _source!.GetUniqueName(original);
            if (_byName.TryGetValue(name, out var existing))
            {
                if (existing >= 0) uid = existing;
                else _byName[name] = uid;
            }
        }
        if (uid == Count) _sources.Add(original);
        else _sources[uid] = original;
        _mapped[original] = uid + 1;
        return (uint)uid;
    }

    internal void Build()
    {
        var reuse = _source != null && Fingerprint == _source.AliasProvidersFingerprint;
        var encoding = SnapshotFormat.NameEncoding;
        Offsets = new uint[Count + 1];
        for (var uid = 0; uid < Count; uid++)
        {
            var source = _sources[uid];
            var length = source < 0 ? encoding.GetByteCount(_fresh[~source]) : _source!.UniqueNameUtf8(source).Length;
            Offsets[uid + 1] = checked(Offsets[uid] + (uint)length);
        }
        Blob = new byte[checked((int)Offsets[Count])];
        Masks = new ulong[Count];
        AsciiBits = new ulong[(Count + 63) / 64];
        AliasStarts = new int[Count + 1];

        // Bound temporary alias storage even on volumes with millions of CJK names.
        const int batch = 8192;
        var results = new AliasGenerationUtf8.Result?[Math.Min(Count, batch)];
        var pending = new int[results.Length];
        for (var start = 0; start < Count; start += batch)
        {
            var end = Math.Min(Count, start + batch);
            var used = 0;
            for (var uid = start; uid < end; uid++)
            {
                var source = _sources[uid];
                var bytes = Blob.AsSpan((int)Offsets[uid], (int)(Offsets[uid + 1] - Offsets[uid]));
                if (source >= 0) _source!.UniqueNameUtf8(source).CopyTo(bytes);
                else encoding.GetBytes(_fresh[~source], bytes);

                if (source >= 0 && reuse)
                {
                    Masks[uid] = _source!.UniqueMasks[source];
                    if (_source.IsUniqueAscii(source)) AsciiBits[uid >> 6] |= 1UL << (uid & 63);
                }
                else if (Ascii.IsValid(bytes))
                {
                    AsciiBits[uid >> 6] |= 1UL << (uid & 63);
                    Masks[uid] = FzfAlgorithm.GetCharMaskUtf8(bytes);
                }
                else pending[used++] = uid;
            }

            if (used > 0)
                Parallel.For(0, used, i =>
                {
                    var uid = pending[i];
                    var source = _sources[uid];
                    var name = source >= 0 ? _source!.GetUniqueName(source) : _fresh[~source];
                    var mask = FzfAlgorithm.GetCharMask(name);
                    var folded = SearchTextNormalizer.Normalize(name);
                    if (!string.Equals(folded, name, StringComparison.Ordinal))
                        mask |= FzfAlgorithm.GetCharMask(folded);
                    results[uid - start] = AliasGenerationUtf8.Generate(name, ref mask);
                    Masks[uid] = mask;
                });

            for (var uid = start; uid < end; uid++)
            {
                AliasStarts[uid] = ProviderIds.Count;
                var source = _sources[uid];
                if (source >= 0 && reuse)
                {
                    var (first, last) = _source!.AliasEntryRange(source);
                    if ((uint)first > (uint)last || (uint)last > (uint)_source.Meta.AliasEntryCount)
                        throw new InvalidDataException("Invalid alias range.");
                    for (var e = first; e < last; e++)
                        Append(_source.AliasProviderId(e), _source.AliasUtf8(e));
                }
                else if (results[uid - start] is { } aliases)
                {
                    var offset = 0;
                    for (var i = 0; i < aliases.SegmentLengths.Length; i++)
                    {
                        var length = aliases.SegmentLengths[i];
                        Append(aliases.ProviderIds[i], aliases.Bytes.AsSpan(offset, length));
                        offset += length;
                    }
                    results[uid - start] = null;
                }
            }
        }
        AliasStarts[Count] = ProviderIds.Count;
    }

    private void Append(byte provider, ReadOnlySpan<byte> bytes)
    {
        AliasBlob.Write(bytes);
        AliasOffsets.Add(checked((uint)AliasBlob.Length));
        ProviderIds.Add(provider);
    }
}
