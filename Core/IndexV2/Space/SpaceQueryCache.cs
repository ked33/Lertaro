namespace Lertaro.Core.IndexV2.Space;

// Caches space-query results for live tree traversal.
internal sealed class SpaceQueryCache
{
    // A live index can outlast every analyzer window. Let the GC reclaim even the last
    // revision's directory listings when no caller needs them.
    private readonly WeakReference<Dictionary<string, SpaceQueryResult>> _entries = new(null!);
    private long _revision = -1;

    public bool TryGet(long revision, string key, out SpaceQueryResult result)
    {
        lock (_entries)
        {
            if (revision == _revision && _entries.TryGetTarget(out var entries))
                return entries.TryGetValue(key, out result);
            result = default;
            return false;
        }
    }

    public void Store(long revision, string key, SpaceQueryResult result)
    {
        lock (_entries)
        {
            if (!_entries.TryGetTarget(out var entries))
            {
                entries = new(StringComparer.OrdinalIgnoreCase);
                _entries.SetTarget(entries);
            }
            if (_revision != revision || entries.Count >= 64)
            {
                entries.Clear();
                _revision = revision;
            }
            entries[key] = result;
        }
    }
}
