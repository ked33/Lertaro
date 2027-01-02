using Lertaro.PluginSdk.Helpers;

namespace Lertaro.App.Services.ShellMenu.QuickNav;

// One cache per open menu. Workers never touch provider handles or the dispatcher.
// Hold process-wide slots until the synchronous I/O actually returns, even after timeout.
internal sealed class FolderSnapshots
{
    private static readonly SemaphoreSlim Slots = new(2, 2);
    private static readonly SemaphoreSlim Network = new(1, 1);
    private readonly Dictionary<string, Read> _pending = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Path, FolderEntry[] Rows)> _recent = new();
    private int _count;

    private sealed class Read(string path, FolderTiming? timing)
    {
        internal readonly CancellationTokenSource Stop = new();
        private Task<FolderEntry[]>? _task;
        internal Task<FolderEntry[]> Task => _task ??= ReadAsync(path, Stop.Token, timing);
        internal int Clients;
    }

    internal async Task<FolderEntry[]> GetAsync(string path, CancellationToken token, FolderTiming? timing = null)
    {
        token.ThrowIfCancellationRequested();
        Read read;
        Task<FolderEntry[]> task;
        lock (_pending)
        {
            for (var node = _recent.First; node != null; node = node.Next)
            {
                if (node.Value.Path != path) continue;
                _recent.Remove(node);
                _recent.AddFirst(node);
                timing?.Mark("hit");
                return node.Value.Rows;
            }
            if (!_pending.TryGetValue(path, out var current))
                _pending.Add(path, current = new(path, timing));
            read = current;
            read.Clients++;
            task = read.Task;
        }

        try
        {
            var rows = await task.WaitAsync(TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            lock (_pending)
            {
                if (rows.Length <= 20_000 && !_recent.Any(x => x.Path == path))
                {
                    _recent.AddFirst((path, rows));
                    _count += rows.Length;
                    while (_recent.Count > 8 || _count > 20_000)
                    {
                        _count -= _recent.Last!.Value.Rows.Length;
                        _recent.RemoveLast();
                    }
                }
            }
            return rows;
        }
        finally
        {
            lock (_pending)
            {
                if (--read.Clients == 0)
                {
                    _pending.Remove(path);
                    read.Stop.Cancel();
                    read.Stop.Dispose();
                }
            }
        }
    }

    private static async Task<FolderEntry[]> ReadAsync(string path, CancellationToken token, FolderTiming? timing)
    {
        var network = path.StartsWith(@"\\", StringComparison.Ordinal);
        if (network) await Network.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await Slots.WaitAsync(token).ConfigureAwait(false);
            try
            {
                return await Task.Run(() =>
                {
                    timing?.Mark("read");
                    var rows = FolderEntry.Read(path, token, () => timing?.Mark("enumerated"));
                    timing?.Mark("sorted");
                    return rows;
                }, token).ConfigureAwait(false);
            }
            finally { Slots.Release(); }
        }
        finally { if (network) Network.Release(); }
    }
}
