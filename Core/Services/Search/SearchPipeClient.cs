using System.Diagnostics;
using System.IO.Pipes;
using Lertaro.Core.Indexer.Usn;

using Lertaro.Core.Wire;
namespace Lertaro.Core.Services.Search;

/// <summary>
/// Thin named-pipe RPC client to the elevated search service: each method wraps one request/response
/// round trip over the "LertaroPipe" named pipe. Kept separate from <see cref="SearchService"/>,
/// which owns multi-source search orchestration (merging pipe results with in-process network-drive
/// and live-directory search) -- that's a different responsibility from "talk to the service process."
/// </summary>
internal sealed class SearchPipeClient
{
    private const int ConnectTimeoutMs = 2000;
    private const int ProbeTimeoutMs = 3000;

    public async Task<UsnIndexer.IndexerStatus> GetStatusAsync(CancellationToken token = default)
    {
        var (_, status) = await GetStatusForReadinessAsync(token).ConfigureAwait(false);
        return status ?? new UsnIndexer.IndexerStatus { State = "error" };
    }

    internal async Task<(bool Connected, UsnIndexer.IndexerStatus? Status)> GetStatusForReadinessAsync(
        CancellationToken token = default)
    {
        var resp = await SendPipeCommandAsync(new SearchRequestMessage { Id = SearchRequestId.Status }, token).ConfigureAwait(false);
        if (resp.Kind == PipeResponseKind.Status && resp.Status != null)
            return (true, resp.Status);

        if (!resp.IsTransportError)
            Logger.Log($"[SearchService] STATUS failed: {resp.Message}", LogLevel.Error);
        return (!resp.IsTransportError, null);
    }

    public async Task<bool> PingAsync(CancellationToken token = default)
    {
        var resp = await SendPipeCommandAsync(new SearchRequestMessage { Id = SearchRequestId.Ping }, token).ConfigureAwait(false);
        return resp.Kind == PipeResponseKind.Ok;
    }

    // Asks the already-running --service instance to spawn the hook process directly into this caller's
    // own session (see HookProcessBroker) -- the App itself never launches the hook process anymore, so
    // it never has a "runas" UAC prompt of its own to show. requestElevation is honored server-side only
    // when that session's user is genuinely an administrator; a session with no administrator refuses the
    // request outright, and the caller decides whether to ask again without it (see HookLaunchBroker).
    public async Task<(bool Ok, int Pid, string? Error)> RequestHookLaunchAsync(bool requestElevation, CancellationToken token = default)
    {
        var resp = await SendPipeCommandAsync(new SearchRequestMessage { Id = SearchRequestId.LaunchHook, RequestElevation = requestElevation }, token).ConfigureAwait(false);
        return resp.Kind == PipeResponseKind.HookLaunched ? (true, resp.Pid, null) : (false, 0, resp.Message);
    }

    // Asks the service to install a staged update package (see UpdateApplyRequestHandler): it verifies the
    // signature itself, unpacks the payload somewhere the caller can't write, and hands it to an elevated
    // process in this session. Ok means "the updater is running and this process should quit now" -- the
    // update itself is no longer this process's to report on.
    public async Task<(bool Ok, string? Error)> RequestApplyUpdateAsync(string sourceDir, CancellationToken token = default)
    {
        var resp = await SendPipeCommandAsync(new SearchRequestMessage { Id = SearchRequestId.ApplyUpdate, UpdateSourceDir = sourceDir }, token).ConfigureAwait(false);
        return resp.Kind == PipeResponseKind.Ok ? (true, null) : (false, resp.Message);
    }

    // Fire-and-forget, called whenever a search window closes/hides (mirrors ShellIconHelper.ClearCache()'s
    // existing trigger points). The local-drive leg is a no-op since IndexV2: Snapshot.GetFullPath rebuilds
    // each path from mmap reads, so there is no per-row memo left to reclaim (see UsnIndexer.ClearAllPathCaches).
    public async Task ClearPathCachesAsync(CancellationToken token = default)
    {
        var resp = await SendPipeCommandAsync(new SearchRequestMessage { Id = SearchRequestId.ClearPathCaches }, token).ConfigureAwait(false);
        if (resp.Kind == PipeResponseKind.Error) Logger.Log($"[SearchService] CLEAR_PATH_CACHES failed: {resp.Message}", LogLevel.Error);
    }

    public async Task<PipeResponse> SendPipeCommandAsync(SearchRequestMessage msg, CancellationToken token)
    {
        var response = await SendWithProbeRetryAsync(msg, SendPipeCommandOnceAsync, token).ConfigureAwait(false);
        if (response.IsTransportError && msg.Id is SearchRequestId.Ping or SearchRequestId.Status)
        {
            // Log one exhausted probe, not a warning for each retry during startup or a restart.
            var level = ServicePipeReadinessGate.Instance.IsColdStart(Environment.TickCount64) ? LogLevel.Debug : LogLevel.Warn;
            if (Logger.IsEnabled(level))
                Logger.Log($"[PipeClient] {msg.Id} failed: {response.Message} {ServicePipe.DescribeState()}", level);
        }
        return response;
    }

    // Only idempotent health probes may be replayed. A connection alone is not readiness:
    // a stopping service can accept it and then close before writing even the response header.
    internal static async Task<PipeResponse> SendWithProbeRetryAsync(SearchRequestMessage msg,
        Func<SearchRequestMessage, CancellationToken, Task<PipeResponse>> send, CancellationToken token,
        int probeTimeoutMs = ProbeTimeoutMs, int retryDelayMs = 200)
    {
        var started = Stopwatch.GetTimestamp();
        var isProbe = msg.Id is SearchRequestId.Ping or SearchRequestId.Status;
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (isProbe) timeout.CancelAfter(probeTimeoutMs);
            PipeResponse response;
            try
            {
                response = await send(msg, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (isProbe && !token.IsCancellationRequested && timeout.IsCancellationRequested)
            {
                response = new PipeResponse { Kind = PipeResponseKind.Error, IsTransportError = true,
                    Message = $"Service probe timed out after {probeTimeoutMs}ms." };
            }
            token.ThrowIfCancellationRequested();
            if (!isProbe || !response.IsTransportError) return response;
            if (attempt >= 2)
                return response with { Message = $"{response.Message} attempts={attempt + 1} elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0}" };
            await Task.Delay(retryDelayMs, token).ConfigureAwait(false);
        }
    }

    private static async Task<PipeResponse> SendPipeCommandOnceAsync(SearchRequestMessage msg, CancellationToken token)
    {
        var stage = "connect";
        try
        {
            var verboseLog = msg.Id != SearchRequestId.Search && msg.Id != SearchRequestId.SearchDir;
            if (verboseLog)
                Logger.Log($"[PipeClient] Connecting to pipe for command: {msg.Id}...", LogLevel.Debug);
            using var pipe = await ServicePipe.ConnectAsync(ConnectTimeoutMs, token).ConfigureAwait(false);
            stage = "write";
            if (verboseLog)
                Logger.Log("[PipeClient] Connected. Writing command...", LogLevel.Debug);
            await SearchRequestBinarySerializer.WriteSearchRequestAsync(pipe, msg, token).ConfigureAwait(false);
            if (verboseLog)
                Logger.Log("[PipeClient] Command written. Reading response...", LogLevel.Debug);
            stage = "read";
            var resp = await PipeResponseBinarySerializer.ReadAsync(pipe, token).ConfigureAwait(false);
            ServicePipeReadinessGate.Instance.MarkConnected();
            if (verboseLog)
                Logger.Log($"[PipeClient] Response received: {resp.Kind}.", LogLevel.Debug);
            return resp;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested && msg.Id is SearchRequestId.Ping or SearchRequestId.Status)
        {
            // The outer loop checks the caller's token before returning or retrying.
            return new PipeResponse { Kind = PipeResponseKind.Error, IsTransportError = true,
                Message = $"Service probe timed out after {ProbeTimeoutMs}ms (stage={stage})." };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var detail = $"stage={stage} {ex.GetType().Name} (0x{ex.HResult:X8}): {ex.Message}";
            var probe = msg.Id is SearchRequestId.Ping or SearchRequestId.Status;
            var level = probe || ServicePipeReadinessGate.Instance.IsColdStart(Environment.TickCount64)
                ? LogLevel.Debug : LogLevel.Warn;
            Logger.Log($"[PipeClient] SendPipeCommand failed for {msg.Id}: {detail}", level);
            return new PipeResponse { Kind = PipeResponseKind.Error, Message = probe ? detail : ex.Message, IsTransportError = true };
        }
    }

    // Response buffer for the streaming read below. Large enough that one read covers several hundred
    // results, small enough to stay off the large object heap.
    private const int ResponseReadBufferSize = 64 * 1024;

    public static async Task SendSearchPipeCommandAsync(SearchRequestMessage msg, Action<SearchResult> onResult, CancellationToken token, Action? onNotIndexed = null)
    {
        var started = Stopwatch.GetTimestamp();
        var stage = "connect";
        try
        {
            using var pipe = await ServicePipe.ConnectAsync(ConnectTimeoutMs, token).ConfigureAwait(false);
            stage = "write";
            await SearchRequestBinarySerializer.WriteSearchRequestAsync(pipe, msg, token).ConfigureAwait(false);
            stage = "read";
            await ReadResultsAsync(pipe, msg, onResult, token, onNotIndexed).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException($"{ex.Message} stage={stage} elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} {ServicePipe.DescribeState()}", ex);
        }
    }

    private static async Task ReadResultsAsync(NamedPipeClientStream pipe, SearchRequestMessage msg,
        Action<SearchResult> onResult, CancellationToken token, Action? onNotIndexed)
    {
        // Read through a buffer, because SearchResponseBinarySerializer.ReadAsync reads a result's magic,
        // frame type, payload length and payload as four separate calls. Straight onto the pipe -- whose
        // own buffer is 4KB -- that is four syscalls per result and it dominated everything: measured
        // over 200k results with the service's real write path, 6.0 seconds against 0.41 with this
        // buffer, 30us a result against 2.1. For a search returning every match on a drive that was
        // twenty seconds of the wall clock.
        //
        // Reading ahead past the End frame is safe here specifically because ServicePipe.ConnectAsync hands back a
        // brand new connection per request and it is disposed on the way out of this method -- nothing
        // else ever reads from it, so there are no following bytes to steal. Buffering only affects how
        // the bytes are fetched, never what they are, so a new client still talks to an old service.
        // The request above is deliberately written to the raw pipe rather than through this, so the two
        // directions cannot interleave in one buffer.
        await using var buffered = new BufferedStream(pipe, ResponseReadBufferSize);

        var perfStart = SearchPerf.Start();
        var received = 0;
        var gcBefore = GC.GetTotalPauseDuration();
        var gen2Before = GC.CollectionCount(2);
        await SearchResponseBinarySerializer.ReadAsync(buffered, result =>
        {
            token.ThrowIfCancellationRequested();
            received++;
            onResult(result);
        }, token, onNotIndexed).ConfigureAwait(false);
        ServicePipeReadinessGate.Instance.MarkConnected();
        var gcMs = (GC.GetTotalPauseDuration() - gcBefore).TotalMilliseconds;
        SearchPerf.Log($"[pipe.read] id={msg.Id} results={received} {SearchPerf.Ms(perfStart):F0}ms gc={gcMs:F0}ms gen2=+{GC.CollectionCount(2) - gen2Before}");
    }
}
