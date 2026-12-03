using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Lertaro.App.Helpers;
using Lertaro.App.ViewModels.Settings;
using Lertaro.Core;

namespace Lertaro.App;

// Captures editor values on the UI thread in short batches; only immutable text is ranked off-thread.
// One snapshot lives for a search session, while obsolete queries are canceled before they can repaint.
internal sealed class SettingsWindowSearchController(SettingsWindow window)
{
    private readonly SemaphoreSlim _rankingGate = new(1, 1);
    private CancellationTokenSource? _session;
    private CancellationTokenSource? _query;
    private Task<List<SettingsSearchResultItem>>? _snapshot;

    internal async void Refresh()
    {
        var queryText = window.TxtSettingsSearch.Text?.Trim() ?? string.Empty;
        if (queryText.Length == 0)
        {
            _query?.Cancel();
            _query = null;
            HideResults();
            return;
        }

        _query?.Cancel();
        var request = new CancellationTokenSource();
        _query = request;
        var token = request.Token;
        var session = _session ??= new CancellationTokenSource();
        // Stale rows must not remain clickable while a newer query is pending.
        HideResults();
        try
        {
            await Task.Delay(120, token);
            token.ThrowIfCancellationRequested();
            if (window.DataContext is not SettingsViewModel vm) return;
            _snapshot ??= CaptureSnapshotAsync(vm, session.Token);
            var entries = await _snapshot.WaitAsync(token);
            await _rankingGate.WaitAsync(token);
            List<SettingsSearchResultItem> results;
            try
            {
                results = await Task.Run(() => SettingsWindowSearchExtensions.RankSearchResults(queryText, entries, token), token);
            }
            finally { _rankingGate.Release(); }

            token.ThrowIfCancellationRequested();
            if (!window.IsVisible) return;
            window.LstSearchResults.ItemsSource = results;
            window.LstSearchResults.Visibility = results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            window.TxtSearchNoResults.Visibility = results.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            window.SearchResultsPopup.IsOpen = true;
            window.LstSearchResults.SelectedIndex = results.Count > 0 ? 0 : -1;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || session.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // Never include the query or searchable values in diagnostics.
            Logger.Log($"[SettingsSearch] Search failed: {ex.GetType().Name}", LogLevel.Warn);
            if (ReferenceEquals(_query, request)) _snapshot = null;
        }
        finally
        {
            if (ReferenceEquals(_query, request)) _query = null;
            request.Dispose();
        }
    }

    internal void Close()
    {
        _query?.Cancel();
        _query = null;
        _session?.Cancel();
        _session?.Dispose();
        _session = null;
        _snapshot = null;
        HideResults();
    }

    private void HideResults()
    {
        window.SearchResultsPopup.IsOpen = false;
        window.LstSearchResults.ItemsSource = null;
        window.TxtSearchNoResults.Visibility = Visibility.Collapsed;
    }

    private static async Task<List<SettingsSearchResultItem>> CaptureSnapshotAsync(SettingsViewModel vm, CancellationToken token)
    {
        // A search opened before the plugin page must await the same in-flight scan as that page.
        await vm.Plugins.LoadAsync().WaitAsync(token);
        return await CaptureEntriesAsync(SettingsWindowSearchExtensions.EnumerateEntries(vm), token);
    }

    internal static async Task<List<SettingsSearchResultItem>> CaptureEntriesAsync(
        IEnumerable<SettingsSearchResultItem> entries, CancellationToken token)
    {
        var snapshot = new List<SettingsSearchResultItem>();
        var slice = Stopwatch.StartNew();
        token.ThrowIfCancellationRequested();
        using var iterator = entries.GetEnumerator();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!iterator.MoveNext()) break;
            snapshot.Add(iterator.Current);
            if (slice.ElapsedMilliseconds < 4) continue;
            // Yield below input/render priority without constructing pages or reading VMs on a worker.
            await Dispatcher.Yield(DispatcherPriority.Background);
            token.ThrowIfCancellationRequested();
            slice.Restart();
        }
        token.ThrowIfCancellationRequested();
        return snapshot;
    }
}
