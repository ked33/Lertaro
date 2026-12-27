using Lertaro.Core.SearchIndex.Fzf;
using Lertaro.PluginSdk.Abstractions;

using Lertaro.Core.IndexV2.Delta;

using Lertaro.Core.IndexV2.Persistence;
namespace Lertaro.Core.IndexV2.Search;

// Converts a ranked FzfRank entry into a public SearchResult. entryIndex < Snapshot.Count is a base
// row (possibly overridden); entryIndex >= Snapshot.Count addresses delta.Added[entryIndex - Count].
internal static class ResultBuilder
{
    // A large page can cover most of a drive. Use one bit per physical row when that
    // costs less than a sparse set, and keep small searches independent of drive size.
    internal static int Publish(Snapshot snapshot, DeltaOverlay delta, List<FzfRank> ranks, int limit,
        Action<SearchResult> onResult, CancellationToken token, FzfPattern? pattern = null, bool refined = false)
    {
        var count = Math.Min(ranks.Count, limit);
        var total = (long)snapshot.Count + delta.Added.Count;
        var dense = total <= int.MaxValue && total <= 64L * count ? new System.Collections.BitArray((int)total) : null;
        var sparse = dense == null ? new HashSet<int>() : null;
        var prefixes = count >= 512 && delta.HasNoBaseChanges ? new Dictionary<int, string>() : null;
        var emitted = 0;
        foreach (var rank in ranks)
        {
            token.ThrowIfCancellationRequested();
            if (dense != null)
            {
                if (dense[rank.EntryIndex])
                    continue;
                dense[rank.EntryIndex] = true;
            }
            else if (!sparse!.Add(rank.EntryIndex))
                continue;

            var result = ToResult(snapshot, delta, rank, prefixes);
            // RefineRanks already packed the relevance key except for empty names.
            if (pattern != null && (!refined || result.Name.Length == 0))
                SearchResultRelevance.Apply(result, pattern);
            onResult(result);
            if (++emitted >= limit)
                break;
        }
        return emitted;
    }

    public static SearchResult ToResult(Snapshot snapshot, DeltaOverlay delta, FzfRank rank,
        Dictionary<int, string>? prefixes = null)
    {
        var entryIndex = rank.EntryIndex;
        if (entryIndex >= snapshot.Count)
        {
            var record = delta.Added[entryIndex - snapshot.Count];
            return new SearchResult
            {
                Name = record.Name,
                Path = delta.GetFullPath(record),
                IsDir = (record.Flags & (ushort)FileRecordFlags.Directory) != 0,
                Drive = snapshot.SourceKey,
                Attributes = FileRecordFlagsHelper.ToAttributes((FileRecordFlags)record.Flags),
                RankSortKey = rank.SortKey,
                Metadata = ToMetadata(record.Size, record.Creation, record.LastWrite, record.LastAccess),
            };
        }

        var (size, creation, lastWrite, lastAccess) = delta.MetadataOf(entryIndex);
        var flags = delta.BaseOverrides.TryGetValue(entryIndex, out var o) ? (FileRecordFlags)o.Flags : (FileRecordFlags)snapshot.Flags[entryIndex];
        var name = o != null ? o.Name : delta.Snapshot.GetName(entryIndex);
        return new SearchResult
        {
            Name = name,
            Path = BuildPath(delta, entryIndex, name, prefixes),
            IsDir = (flags & FileRecordFlags.Directory) != 0,
            Drive = snapshot.SourceKey,
            Attributes = FileRecordFlagsHelper.ToAttributes(flags),
            RankSortKey = rank.SortKey,
            Metadata = ToMetadata(size, creation, lastWrite, lastAccess),
        };
    }

    private static string BuildPath(DeltaOverlay delta, int row, string name, Dictionary<int, string>? prefixes)
    {
        if (prefixes == null || name.Length == 0)
            return DeltaPathBuilder.GetFullPath(delta, row, name);
        var parent = delta.Snapshot.ParentIndexes[row];
        if (parent < 0 || parent == row)
            return DeltaPathBuilder.GetFullPath(delta, row, name);
        if (prefixes.TryGetValue(parent, out var prefix))
            return prefix + name;

        // Slice an actual sibling path so the separator and 512-row depth limit stay exact.
        // ponytail: cap the query-local cache at 256 prefixes of at most 4096 UTF-16 units.
        var path = DeltaPathBuilder.GetFullPath(delta, row, name);
        if (prefixes.Count < 256 && path.Length - name.Length <= 4096)
            prefixes.Add(parent, path[..^name.Length]);
        return path;
    }

    private static FileMetadata ToMetadata(long size, uint creation, uint lastWrite, uint lastAccess) => new(
        size,
        FileTimeHelper.FromUnixSeconds(creation).ToLocalTime(),
        FileTimeHelper.FromUnixSeconds(lastWrite).ToLocalTime(),
        FileTimeHelper.FromUnixSeconds(lastAccess).ToLocalTime());
}
