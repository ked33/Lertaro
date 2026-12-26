namespace Lertaro.App.ViewModels.Search;

// Owns the one-level folder listings for one inline-search window, so the walk that scales with the
// folder's size happens once per folder instead of once per keystroke (and per streaming paint).
//
// A walk survives individual keystrokes but ends when the host session is released.
internal sealed class DirectChildrenListingCache
{
    // Deliberately small. Each listing holds up to DirectChildrenLocator.MaxExaminedEntries names with
    // full paths, so a large folder is megabytes; this bounds the window's retention while still covering
    // the handful of folders a user steps back and forth through. Least-recently-added is evicted.
    private const int MaxFolders = 4;

    private readonly object _gate = new();
    private CancellationTokenSource? _session;
    private readonly Dictionary<string, Task<List<DirectChildrenLocator.Entry>>> _listings = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _insertionOrder = new();

    /// <summary>
    /// The listing for <paramref name="directory"/>, walked at most once and shared by every caller.
    /// </summary>
    /// <remarks>
    /// Sharing the in-flight walk matters on the first demanded query: the search pump can ask for the
    /// snapshot while the walk it triggered is still running, and both must see the same one rather than
    /// starting a second. The task is tied to the window session rather than a query token, so a superseded
    /// keystroke does not abandon a walk the next one is waiting on. Clear cancels it when the card parks.
    /// </remarks>
    public Task<List<DirectChildrenLocator.Entry>> GetAsync(string directory)
    {
        lock (_gate)
        {
            if (_listings.TryGetValue(directory, out var existing))
                return existing;

            var token = (_session ??= new()).Token;
            var started = Task.Run(() => DirectChildrenLocator.Enumerate(directory, token));
            _listings[directory] = started;
            _insertionOrder.Enqueue(directory);

            while (_insertionOrder.Count > MaxFolders)
                _listings.Remove(_insertionOrder.Dequeue());

            return started;
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _session?.Cancel();
            _session?.Dispose();
            _session = null;
            _listings.Clear();
            _insertionOrder.Clear();
        }
    }

    /// <summary>Starts the walk for a folder without waiting on it, so a later search finds it warm.</summary>
    public void Prewarm(string? directory)
    {
        if (!string.IsNullOrWhiteSpace(directory))
            _ = GetAsync(directory);
    }

    /// <summary>
    /// Drops the listing for <paramref name="directory"/>, so the next search walks it again. The window
    /// keeps a folder as fixed only while nothing reports a change in it: a directory watcher calls this
    /// when Explorer or another app creates, deletes or renames an item in the folder on screen.
    /// </summary>
    public void Invalidate(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return;

        lock (_gate)
        {
            if (!_listings.Remove(directory))
                return;
            // Keep the insertion-order queue in step: an entry left behind would evict a live folder when
            // it reaches the front of the queue (the queue is what bounds MaxFolders, the dictionary alone
            // does not). The queue is tiny -- rewriting it is cheaper than tracking a second structure.
            var kept = _insertionOrder.Where(d => !d.Equals(directory, StringComparison.OrdinalIgnoreCase)).ToArray();
            _insertionOrder.Clear();
            foreach (var d in kept)
                _insertionOrder.Enqueue(d);
        }
    }
}
