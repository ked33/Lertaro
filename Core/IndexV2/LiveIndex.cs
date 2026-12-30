using System.Diagnostics;
using Lertaro.Core.IndexV2.Delta;
using Lertaro.Core.IndexV2.Persistence;
using Lertaro.Core.IndexV2.Search;

namespace Lertaro.Core.IndexV2;

// Maintenance serializes mapping owners. Read and Mutate take only the reader/writer lock,
// so they keep using the old immutable mapping throughout the merge, flush and verification.
public sealed class LiveIndex : IDisposable
{
    private readonly object _maintenance = new();
    private readonly ReaderWriterLockSlim _lock = new(LockRecursionPolicy.NoRecursion);
    private Snapshot? _snapshot;
    private DeltaOverlay? _delta;
    private CompactionStamp? _recoveryStamp;
    private long _revision;
    internal QueryPageCache SearchPages { get; } = new();

    public LiveIndex(Snapshot snapshot)
    {
        _snapshot = snapshot;
        _delta = new DeltaOverlay(snapshot);
    }

    public string SourceKey => _snapshot?.SourceKey ?? throw new ObjectDisposedException(nameof(LiveIndex));

    private void EnsureUsable()
    {
        if (_snapshot == null)
            throw new ObjectDisposedException(nameof(LiveIndex));
    }
    public long Revision => Interlocked.Read(ref _revision);

    // A failed compaction discarded the delta. Even a save queued before that failure must not stamp
    // beyond this recovery point. Readable while the index is unusable, until its owner replaces it.
    internal CompactionStamp? RecoveryStamp
    {
        get
        {
            _lock.EnterReadLock();
            try { return _recoveryStamp; }
            finally { _lock.ExitReadLock(); }
        }
    }

    private int _unusableReported;

    // Whether a loss found on this index still needs a recovery request. Always for a usable one: each
    // failed save of a reopened snapshot is reported by its own caller. Once for an unusable one: it never
    // changes again, so the first recovery asked for it covers every later reader that finds it unusable
    // (another idle pass, the catch-up save). A disposed index counts as unusable.
    internal bool ClaimRecoveryReport()
    {
        try
        {
            _lock.EnterReadLock();
        }
        catch (ObjectDisposedException)
        {
            return Interlocked.Exchange(ref _unusableReported, 1) == 0;
        }
        try { return _snapshot != null || Interlocked.Exchange(ref _unusableReported, 1) == 0; }
        finally { _lock.ExitReadLock(); }
    }

    // The scan-completeness marker recorded when this snapshot was written. DeltaOverlay never changes
    // it, so this reads straight off the base snapshot rather than merging through ToStore().
    public bool IsComplete => Read((snapshot, _) => snapshot.IsComplete);

    // Runs `read` under the read lock with a consistent (Snapshot, DeltaOverlay) pair -- multiple
    // searches run concurrently, but never overlap a mutation or a compaction swap.
    public T Read<T>(Func<Snapshot, DeltaOverlay, T> read)
    {
        _lock.EnterReadLock();
        try
        {
            EnsureUsable();
            return read(_snapshot!, _delta!);
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    // Runs `mutate` under the write lock -- USN/watcher batches call in here so their whole batch is
    // atomic with respect to concurrent searches (a search never sees half an update batch applied).
    public void Mutate(Action<Snapshot, DeltaOverlay> mutate)
    {
        _lock.EnterWriteLock();
        try
        {
            EnsureUsable();
            mutate(_snapshot!, _delta!);
        }
        finally
        {
            // A cancelled/failed batch may already have changed rows. Invalidate revision-based
            // readers even when the caller will replay the batch from its previous USN watermark.
            Interlocked.Increment(ref _revision);
            _lock.ExitWriteLock();
        }
    }

    public int PendingChangeCount => Read((_, delta) => delta.PendingChangeCount);

    // Current live state (base+delta merged) as a FileRecordStore -- e.g. for a network/WSL/folder
    // drive's next scan pass to use as its TreeDiffBaseline input (NetworkIndex.ToStore()).
    public FileRecordStore ToStore() => Read((snapshot, delta) => Compaction.BuildMergedStore(snapshot, delta));

    // Live totals = the base snapshot's frozen counts plus every visibility change the overlay has
    // made since -- O(1), safe to poll frequently (status bar, etc.) without rescanning the drive.
    public (int Files, int Dirs) GetCounts() => Read((snapshot, delta) =>
        (Math.Max(0, snapshot.TotalFiles + delta.FileCountDelta), Math.Max(0, snapshot.TotalDirs + delta.DirCountDelta)));

    // Capture the watermark before the data. A later batch is carried in the next overlay and
    // its watermark must never be attributed to the frozen file.
    public bool Compact(string path, CompactionStamp stamp = default, bool force = false)
    {
        lock (_maintenance)
        lock (SnapshotWriter.GetPathLock(path))
        {
            var started = Stopwatch.GetTimestamp();
            FrozenDelta frozen;
            long revision;
            _lock.EnterWriteLock();
            var entered = Stopwatch.GetTimestamp();
            try
            {
                EnsureUsable();
                if (!force && _delta!.PendingChangeCount == 0) return false;
                if (_recoveryStamp is { } pinned && stamp.JournalId.HasValue)
                    stamp = stamp with
                    {
                        JournalId = pinned.JournalId,
                        NextUsn = stamp.JournalId == pinned.JournalId && stamp.NextUsn.HasValue
                            ? Math.Min(stamp.NextUsn.Value, pinned.NextUsn!.Value) : pinned.NextUsn
                    };
                frozen = new FrozenDelta(_delta!);
                revision = Revision;
            }
            finally { _lock.ExitWriteLock(); }
            var held = Stopwatch.GetElapsedTime(entered);

            var temp = path + ".tmp";
            var store = Compaction.CreateStore(frozen.Snapshot, stamp);
            string? backup = null;
            var replacing = false;
            long bytes;
            try
            {
                bytes = SnapshotWriter.Stage(store, frozen, temp);
                // Verify before publication. Close the candidate for ReplaceFile on Windows.
                using (var candidate = Snapshot.Open(temp))
                    if (candidate.Length != bytes || candidate.Count != frozen.Count)
                        throw new InvalidDataException("Staged snapshot does not match the merge.");

                // The old mapping shares delete, which permits rename. Defer deleting its
                // backup until the last reader has exited and the mapping has been released.
                replacing = true;
                FileRecordStoreReplaceHelper.ReplaceWithRetry(temp, path, saved => backup = saved);
                var next = Snapshot.Open(path);
                try
                {
                    _lock.EnterWriteLock();
                    entered = Stopwatch.GetTimestamp();
                    try
                    {
                        var overlay = revision == Revision ? new DeltaOverlay(next) : frozen.Rebase(_delta!, next);
                        _snapshot = next;
                        _delta = overlay;
                        Interlocked.Increment(ref _revision);
                    }
                    finally { _lock.ExitWriteLock(); }
                    held += Stopwatch.GetElapsedTime(entered);
                }
                catch
                {
                    next.Dispose();
                    throw;
                }
            }
            catch (Exception error)
            {
                if (backup != null)
                {
                    try { File.Replace(backup, path, null, ignoreMetadataErrors: true); }
                    catch (Exception rollback)
                    {
                        Logger.Log($"[LiveIndex] Could not restore the backup: {rollback.Message}", LogLevel.Error);
                    }
                }
                SnapshotWriterOps.TryDelete(temp);
                RecoverPublication(path, revision, error, replacing);
                throw;
            }

            frozen.Snapshot.Dispose();
            if (backup != null) SnapshotWriterOps.TryDelete(backup);
            LastCompactionLockTime = held;
            Logger.Log($"[LiveIndex] Compacted {store.SourceKey} rows={frozen.Count} bytes={bytes} " +
                $"elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1} writeLockMs={held.TotalMilliseconds:F2}");
            return true;
        }
    }

    internal TimeSpan LastCompactionLockTime { get; private set; }

    private void RecoverPublication(string path, long revision, Exception error, bool replacing)
    {
        // Staging can fail before a rename is attempted, e.g. when the cache directory is
        // blocked. The watcher still needs the same recovery signal if no baseline can open.
        Snapshot? recovered = null;
        try { recovered = Snapshot.Open(path); }
        catch (Exception reopen)
        {
            Logger.Log($"[LiveIndex] Could not reopen snapshot: {reopen.Message}", LogLevel.Error);
        }

        _lock.EnterWriteLock();
        try
        {
            // A failed stage did not change the file. Keep all pending changes in that case,
            // and never replace a newer live batch with an older readable snapshot.
            if (recovered != null && (!replacing || Revision != revision))
            {
                recovered.Dispose();
                return;
            }
            _recoveryStamp ??= new CompactionStamp(_snapshot!.JournalId, _snapshot.NextUsn);
            Interlocked.Increment(ref _revision);
            _snapshot!.Dispose();
            _snapshot = recovered;
            _delta = recovered == null ? null : new DeltaOverlay(recovered);
            if (recovered == null)
                throw new ObjectDisposedException(nameof(LiveIndex), error);
        }
        finally { _lock.ExitWriteLock(); }
    }

    public void SwapSnapshot(Snapshot newSnapshot)
    {
        lock (_maintenance)
        {
            _lock.EnterWriteLock();
            try
            {
                EnsureUsable();
                var old = _snapshot;
                _snapshot = newSnapshot;
                _delta = new DeltaOverlay(newSnapshot);
                _recoveryStamp = null;
                Interlocked.Increment(ref _revision);
                old?.Dispose();
            }
            finally { _lock.ExitWriteLock(); }
        }
    }

    public void Dispose()
    {
        lock (_maintenance) ReleaseSnapshot();
    }

    private void ReleaseSnapshot()
    {
        try
        {
            _lock.EnterWriteLock();
        }
        catch (ObjectDisposedException)
        {
            return; // disposed already: a second Dispose must not throw either, see below
        }
        try
        {
            _snapshot?.Dispose();
            _snapshot = null;
            _delta = null;
        }
        finally
        {
            _lock.ExitWriteLock();
        }
        // Never throws: a monitor thread that is still inside Mutate()/Read() on this lock must not turn a
        // service stop into a process death -- see LiveIndexLockTeardown for the field failure this covers.
        LiveIndexLockTeardown.TryDispose(_lock);
    }
}
