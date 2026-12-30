using Lertaro.Core;
using Lertaro.Core.Indexer.NetworkDrive;
using Lertaro.Core.Indexer.Usn;

using Lertaro.Core.Services.Search;

using Lertaro.Core.Services.Network;
namespace Lertaro.App.ViewModels.Settings;

/// <summary>
/// Owns the "is the search service reachable, what's its current status" read path for the Settings
/// window: polls/subscribes to the USN indexer status and network-drive statuses, coalesces bursts of
/// pushes into at most one queued UI update, and exposes the latest snapshot for
/// <see cref="SettingsViewModel"/>'s own ApplyUiState to render. Kept separate from
/// <see cref="SettingsViewModel"/>'s write path (Apply(): persisting settings and deciding which index
/// rebuilds to trigger), which has nothing to do with this monitoring.
/// </summary>
internal sealed class SettingsStatusMonitor
{
    private readonly SearchService _searchService;
    private readonly Action _onStatusUpdated;
    private readonly System.Windows.Threading.DispatcherTimer _refreshTimer;
    private readonly object _subscriptionLock = new();
    private readonly CancellationTokenSource _statusSubscriptionCts = new();
    private Task? _statusSubscriptionTask;
    private Task _refresh = Task.CompletedTask;

    private volatile UsnIndexer.IndexerStatus _latestStatus = new() { State = "error" };
    private volatile IReadOnlyList<NetworkIndexStatus> _latestNetworkStatuses = Array.Empty<NetworkIndexStatus>();
    private volatile MachineSettings? _latestMachineSettings;

    // Keep one update queued across timer and status-stream callbacks. Clear this before rendering
    // so a newer snapshot arriving during rendering schedules the next update.
    private int _uiUpdateScheduled;

    public IReadOnlyList<NetworkIndexStatus> LatestNetworkStatuses => _latestNetworkStatuses;

    // Capture the settings reference once. A concurrent timeout must never pair a ready status
    // with default settings that the user could accidentally save.
    public (UsnIndexer.IndexerStatus Status, MachineSettings Settings) Latest =>
        Snapshot(_latestStatus, _latestMachineSettings);

    internal static (UsnIndexer.IndexerStatus Status, MachineSettings Settings) Snapshot(
        UsnIndexer.IndexerStatus status, MachineSettings? settings) =>
        settings == null ? (new UsnIndexer.IndexerStatus { State = "error" }, new MachineSettings()) : (status, settings);

    public SettingsStatusMonitor(SearchService searchService, Action onStatusUpdated)
    {
        _searchService = searchService;
        _onStatusUpdated = onStatusUpdated;

        _refreshTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5)
        };
        _refreshTimer.Tick += (s, e) => RefreshLists();
        _refreshTimer.Start();
        UserNetworkDriveSearch.StatusesChanged += OnNetworkStatusesChanged;
        EnsureStatusSubscription();
    }

    public void Dispose()
    {
        _refreshTimer.Stop();
        _statusSubscriptionCts.Cancel();
        UserNetworkDriveSearch.StatusesChanged -= OnNetworkStatusesChanged;
    }

    public void RefreshLists()
    {
        lock (_subscriptionLock)
            _refresh = RefreshIfIdle(_refresh, RefreshAsync, _statusSubscriptionCts.Token);
    }

    internal static Task RefreshIfIdle(Task current, Func<CancellationToken, Task> refresh, CancellationToken token) =>
        !current.IsCompleted || token.IsCancellationRequested ? current : Task.Run(() => refresh(token), token);

    private async Task RefreshAsync(CancellationToken token)
    {
        try
        {
            // The settings response itself proves reachability. Avoid an extra Ping and bound a stalled read.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var settings = await _searchService.GetMachineSettingsAsync(timeout.Token).ConfigureAwait(false);
            if (token.IsCancellationRequested) return;
            _latestNetworkStatuses = _searchService.GetNetworkIndexStatuses();
            _latestMachineSettings = settings;
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            if (ex is OperationCanceledException)
                Logger.Log("[SettingsStatusMonitor] GetMachineSettings timed out after 3000ms.", LogLevel.Warn);
            // Keep the last streamed status: a healthy idle service may send no new push after reconnect.
            _latestMachineSettings = null;
            _latestNetworkStatuses = Array.Empty<NetworkIndexStatus>();
        }

        EnsureStatusSubscription();
        ScheduleApplyUiState();
    }

    private void EnsureStatusSubscription()
    {
        lock (_subscriptionLock)
        {
            if (_statusSubscriptionCts.IsCancellationRequested || _statusSubscriptionTask is { IsCompleted: false })
                return;

            _statusSubscriptionTask = StartStatusSubscriptionAsync(_statusSubscriptionCts.Token);
        }
    }

    private async Task StartStatusSubscriptionAsync(CancellationToken token)
    {
        if (token.IsCancellationRequested)
            return;

        try
        {
            await SearchStatusStream.SubscribeAsync(status =>
            {
                _latestStatus = status;
                ScheduleApplyUiState();
            }, token).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private void OnNetworkStatusesChanged(IReadOnlyList<NetworkIndexStatus> statuses)
    {
        _latestNetworkStatuses = statuses;
        ScheduleApplyUiState();
    }

    private void ScheduleApplyUiState()
    {
        if (_statusSubscriptionCts.IsCancellationRequested || Interlocked.CompareExchange(ref _uiUpdateScheduled, 1, 0) != 0)
            return; // already scheduled/running -- it will pick up the latest state fields once it runs

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            Interlocked.Exchange(ref _uiUpdateScheduled, 0);
            return;
        }
        _ = dispatcher.BeginInvoke(new Action(() =>
        {
            Interlocked.Exchange(ref _uiUpdateScheduled, 0);
            if (!_statusSubscriptionCts.IsCancellationRequested) _onStatusUpdated();
        }));
    }
}
