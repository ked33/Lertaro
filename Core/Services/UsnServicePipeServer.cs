using System.IO.Pipes;
using System.Threading.Channels;

using Lertaro.Core.Services.HookLaunch;

using Lertaro.Core.Services.Pipe;

using Lertaro.Core.Services.Search;

using Lertaro.Core.Services.Update;

using Lertaro.Core.Wire;
namespace Lertaro.Core.Services;

using Lertaro.Core;

public sealed class UsnServicePipeServer : IDisposable
{
    private SearchEngine? _engine;
    private CancellationTokenSource? _pipeCts;
    private Action? _stopService;

    public void Start(SearchEngine engine, Action? stopService = null)
    {
        _engine = engine;
        _stopService = stopService;
        var cts = _pipeCts = new CancellationTokenSource();
        Task.Run(() => PipeServerLoop(cts.Token));
    }

    public void Stop()
    {
        // Cancel only, no Dispose: the pipe loops still reference this token and will register on it
        // again (Task.Delay in the listen loop), which throws ObjectDisposedException on a disposed
        // CTS. A CTS without timers holds no unmanaged resources, so skipping Dispose is safe.
        _pipeCts?.Cancel();
        _pipeCts = null;
        _engine = null;
    }

    private async Task PipeServerLoop(CancellationToken token)
    {
        Logger.Log("[PipeServer] Pipe server loop started.", LogLevel.Debug);
        var pipeSecurity = PipeSecurityFactory.Create() ?? throw new UnauthorizedAccessException("The service pipe security descriptor could not be created.");

        // Pre-create 2 parallel listener loops to serve as a connection pool
        var listeners = Enumerable.Range(0, 2)
            .Select(_ => Task.Run(() => ListenLoopAsync(pipeSecurity, token), token))
            .ToArray();

        await Task.WhenAll(listeners).ConfigureAwait(false);
        Logger.Log("[PipeServer] Pipe server loop stopped.");
    }

    private async Task ListenLoopAsync(PipeSecurity pipeSecurity, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? pipeServer = null;
            try
            {
                pipeServer = NamedPipeServerStreamAcl.Create(
                        "LertaroPipe",
                        PipeDirection.InOut,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous,
                        65536, 65536,
                        pipeSecurity
                    );

                await pipeServer.WaitForConnectionAsync(token).ConfigureAwait(false);
                var accepted = Environment.TickCount64;
                _ = Task.Run(() => HandleClientAsync(pipeServer, token, accepted));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                pipeServer?.Dispose();
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                pipeServer?.Dispose();
                Logger.Log($"[PipeServer] Server connection failed: {ex.Message}", LogLevel.Error);
                await Task.Delay(1000, token).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken token, long accepted)
    {
        using (pipe)
        {
            // Measure only the handoff after accept. Idle time waiting for a client is expected.
            var queuedMs = Environment.TickCount64 - accepted;
            if (queuedMs >= 1000 && !token.IsCancellationRequested)
                Logger.Log($"[PipeServer] Slow dispatch: queuedMs={queuedMs} workers={ThreadPool.ThreadCount} pending={ThreadPool.PendingWorkItemCount}", LogLevel.Warn);
            Logger.Log("[PipeServer] Client connected to pipe.", LogLevel.Debug);

            // Who is asking, for every reply below that carries paths. Once per connection, after the first
            // request: impersonating the client needs a message read from it first.
            CallerVisibility? visibility = null;
            try
            {
                while (!token.IsCancellationRequested && pipe.IsConnected)
                {
                    var request = await SearchRequestBinarySerializer.ReadSearchRequestAsync(pipe, token);
                    visibility ??= CallerVisibility.ForClient(pipe);
                    var verboseLog = request.Id != SearchRequestId.Search && request.Id != SearchRequestId.SearchDir;
                    if (verboseLog)
                        Logger.Log($"[PipeServer] Request received: {request.Id}", LogLevel.Debug);

                    if (request.Id is SearchRequestId.Search or SearchRequestId.SearchDir or SearchRequestId.EnumerateDir)
                    {
                        await SearchStreamPump.RunAsync(_engine, request, pipe, visibility, token);
                        if (verboseLog)
                            Logger.Log("[PipeServer] Response sent.", LogLevel.Debug);
                        continue;
                    }

                    if (request.Id == SearchRequestId.SubscribeStatus)
                    {
                        await StreamStatusUpdatesAsync(pipe, token).ConfigureAwait(false);
                        continue;
                    }

                    if (request.Id == SearchRequestId.SubscribeDirectoryChanges)
                    {
                        await DirectoryChangeSubscription.ServeAsync(pipe, _engine, request.Directories, visibility, token).ConfigureAwait(false);
                        continue;
                    }

                    if (request.Id == SearchRequestId.LaunchHook)
                    {
                        var hookResponse = HookLaunchRequestHandler.Handle(pipe, request.RequestElevation);
                        await WriteControlResponseAsync(pipe, hookResponse, token);
                        if (verboseLog)
                            Logger.Log("[PipeServer] Response sent.", LogLevel.Debug);
                        continue;
                    }

                    if (request.Id == SearchRequestId.ApplyUpdate)
                    {
                        var updateResponse = UpdateApplyRequestHandler.Handle(pipe, request.UpdateSourceDir);
                        await WriteControlResponseAsync(pipe, updateResponse, token);
                        continue;
                    }

                    if (request.Id == SearchRequestId.StopService)
                    {
                        await HandleStopRequestAsync(pipe, _stopService, token);
                        break;
                    }

                    if (!pipe.IsConnected)
                    {
                        break;
                    }

                    var response = await UsnServicePipeRequestProcessor.ProcessAsync(_engine, request, token, pipe, visibility).ConfigureAwait(false);

                    if (verboseLog)
                        Logger.Log($"[PipeServer] Sending response: {response.Kind}...", LogLevel.Debug);
                    await WriteControlResponseAsync(pipe, response, token);
                    if (verboseLog)
                        Logger.Log("[PipeServer] Response sent.", LogLevel.Debug);
                }
            }
            catch (Exception ex) when (IsClientDisconnect(ex))
            {
            }
            catch (Exception ex)
            {
                Logger.Log($"[PipeServer] Client connection handler error: {ex.Message}", LogLevel.Error);
            }
            finally
            {
                visibility?.Dispose();
                try
                {
                    GC.Collect(1, GCCollectionMode.Optimized, blocking: false, compacting: false);
                }
                catch { }
            }
        }

        Logger.Log("[PipeServer] Client disconnected from pipe.", LogLevel.Debug);
    }

    internal static async Task HandleStopRequestAsync(NamedPipeServerStream pipe, Action? stopService, CancellationToken token)
    {
        // Clean exit is available to every genuine App, including standard accounts. SCM STOP remains
        // restricted; no arbitrary PID/path is accepted and no UAC round trip is needed.
        if (stopService == null || !PipeClientIdentity.IsAuthorizedApp(pipe))
        {
            await PipeResponseBinarySerializer.WriteErrorAsync(pipe, "Unauthorized caller or shutdown unavailable.", token);
            return;
        }
        await PipeResponseBinarySerializer.WriteOkAsync(pipe, token);
        stopService();
    }

    private async Task StreamStatusUpdatesAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        // Held in a local for the whole subscription. This loop lives as long as the client stays
        // subscribed and spends nearly all of it parked on the wait below, while Stop() cancels the
        // token and then clears the field -- so by the time the wait resumes on a pool thread, the
        // field is routinely already null. Reading it again after any await, and above all in the
        // finally that every exit path runs through, made shutting the service down terminate it with
        // a NullReferenceException instead. The subscription belongs to the engine it was made on
        // anyway, not to whatever the field happens to hold when it is torn down.
        var engine = _engine;
        if (engine == null)
            return;

        // A notification means "send the latest status", not "replay one historical status".
        // Keep at most one pending send when a slow client falls behind a file-change burst.
        var signal = CreateStatusSignalChannel();

        void Handler(Indexer.Usn.UsnIndexer.IndexerStatus _)
        {
            // Nonblocking and exception-free even for a full buffer or a late callback after stop.
            signal.Writer.TryWrite(true);
        }

        try
        {
            engine.StatusChanged += Handler;
            await PipeResponseBinarySerializer.WriteStatusAsync(pipe, engine.GetStatus(), token).ConfigureAwait(false);

            while (!token.IsCancellationRequested && pipe.IsConnected)
            {
                await signal.Reader.ReadAsync(token).ConfigureAwait(false);
                // The initial status above is immediate. Subsequent snapshots need at most 5 Hz;
                // this bounds status rebuilding/serialization even when the client reads quickly.
                await Task.Delay(200, token).ConfigureAwait(false);
                signal.Reader.TryRead(out _);
                if (!pipe.IsConnected)
                    break;

                await PipeResponseBinarySerializer.WriteStatusAsync(pipe, engine.GetStatus(), token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (IsClientDisconnect(ex) || ex is OperationCanceledException)
        {
        }
        finally
        {
            engine.StatusChanged -= Handler;
            signal.Writer.TryComplete();
        }
    }

    internal static Channel<bool> CreateStatusSignalChannel() => Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropWrite,
            AllowSynchronousContinuations = false,
        });

    private static Task WriteControlResponseAsync(Stream stream, PipeResponse response, CancellationToken token) => response.Kind switch
    {
        PipeResponseKind.Ok => PipeResponseBinarySerializer.WriteOkAsync(stream, token),
        PipeResponseKind.Error => PipeResponseBinarySerializer.WriteErrorAsync(stream, response.Message, token),
        PipeResponseKind.Status => PipeResponseBinarySerializer.WriteStatusAsync(stream, response.Status ?? new Indexer.Usn.UsnIndexer.IndexerStatus { State = "error" }, token),
        PipeResponseKind.MachineSettings => PipeResponseBinarySerializer.WriteMachineSettingsAsync(stream, response.MachineSettings ?? new MachineSettings(), token),
        PipeResponseKind.FileMetadata => PipeResponseBinarySerializer.WriteFileMetadataAsync(stream, response.FileMetadata ?? new Dictionary<string, FileMetadataEntry>(), token),
        PipeResponseKind.RecentFiles => RecentFilesResponseCodec.WriteRecentFilesAsync(stream, response.RecentFiles ?? new List<SearchResult>(), token),
        PipeResponseKind.HookLaunched => PipeResponseBinarySerializer.WriteHookLaunchAsync(stream, response.Pid, token),
        PipeResponseKind.SpaceEntries => PipeResponseBinarySerializer.WriteSpaceEntriesAsync(stream, response.SpaceEntries ?? Array.Empty<IndexV2.Space.SpaceIndexEntry>(), token),
        PipeResponseKind.ServiceLog => PipeResponseBinarySerializer.WriteAsync(stream, response, token),
        _ => PipeResponseBinarySerializer.WriteErrorAsync(stream, "Unknown response kind", token)
    };

    private static bool IsClientDisconnect(Exception ex) => ex is EndOfStreamException ||
               ex is IOException ||
               ex.InnerException != null && IsClientDisconnect(ex.InnerException);

    public void Dispose() => Stop();
}
