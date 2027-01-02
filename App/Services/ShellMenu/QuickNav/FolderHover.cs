using System.Windows;
using System.Windows.Controls;
using Lertaro.PluginSdk.Helpers;
using Point = System.Windows.Point;
using Popup = System.Windows.Controls.Primitives.Popup;

namespace Lertaro.App.Services.ShellMenu.QuickNav;

// The pointer has one pending destination. Each expanded level owns a separate
// request, so entering a child never cancels the parent that holds its rows.
internal sealed class FolderHover
{
    internal const int ReadDelay = 40;
    internal const int OpenDelay = 120;
    internal const int CrossingDelay = 300;
    private readonly FolderSnapshots _snapshots = new();
    private readonly Dictionary<ItemsControl, FolderMenuItem> _open = new();
    private FolderMenuItem? _pending;
    private Point? _previous;
    private int _canceled;

    internal void TrackPointer() => _previous = Pointer();

    private static Point Pointer()
    {
        var point = System.Windows.Forms.Cursor.Position;
        return new(point.X, point.Y);
    }

    internal static bool Approaching(Point from, Point to, Rect bounds)
    {
        if (bounds.IsEmpty) return false;
        var edge = from.X <= bounds.Left ? bounds.Left : bounds.Right;
        var span = edge - from.X;
        var dx = to.X - from.X;
        if (span * dx <= 0 || Math.Abs(dx) > Math.Abs(span)) return false;
        var y = from.Y + (to.Y - from.Y) * span / dx;
        return y >= bounds.Top - 6 && y <= bounds.Bottom + 6;
    }

    internal void Enter(FolderMenuItem row)
    {
        CancelPending();
        if (row.IsSubmenuOpen || QuickNavigationMenu.IsShowingShellMenu) return;
        var delay = OpenDelay;
        if (_previous is { } last && ItemsControl.ItemsControlFromItemContainer(row) is { } parent
            && _open.TryGetValue(parent, out var sibling)
            && sibling.Template?.FindName("PART_Popup", sibling) is Popup { Child: FrameworkElement child }
            && Approaching(last, Pointer(), QuickNavigationSubmenuKeepAlive.ScreenBounds(child)))
            delay = CrossingDelay;
        _pending = row;
        _ = ShowAsync(row, delay);
    }

    internal void Leave(FolderMenuItem row)
    {
        if (_pending == row) CancelPending();
    }

    internal void Opened(FolderMenuItem row)
    {
        CancelPending();
        if (ItemsControl.ItemsControlFromItemContainer(row) is { } parent)
            _open[parent] = row;
        if (row.Request == null) _ = ShowAsync(row, 0);
    }

    internal void Closed(FolderMenuItem row)
    {
        Leave(row);
        row.Stop();
        if (ItemsControl.ItemsControlFromItemContainer(row) is { } parent
            && _open.TryGetValue(parent, out var active) && active == row)
            _open.Remove(parent);
    }

    internal void CancelPending()
    {
        var row = _pending;
        _pending = null;
        if (row != null) { _canceled++; row.Stop(); }
    }

    internal void Cancel()
    {
        CancelPending();
        foreach (var row in _open.Values) row.Stop();
        _open.Clear();
    }

    private async Task ShowAsync(FolderMenuItem row, int delay)
    {
        var request = row.Request = new CancellationTokenSource();
        var token = request.Token;
        var timing = row.HasItems ? FolderTiming.Start(delay > 0) : null;
        try
        {
            // Both timers run from the same entry even if the dispatcher is busy.
            var deadline = Task.Delay(delay, token);
            if (delay > 0) await Task.Delay(ReadDelay, token);
            token.ThrowIfCancellationRequested();
            var read = row.HasItems ? ReadAsync(row.Target, token, timing) : null;
            if (delay > 0)
            {
                await deadline;
                if (token.IsCancellationRequested || _pending != row) return;
                if (!row.IsMouseOver || !row.IsVisible || QuickNavigationMenu.IsShowingShellMenu)
                {
                    CancelPending();
                    return;
                }
                _pending = null;
                row.Focus();
                if (!row.HasItems) { row.Stop(); return; }
                if (token.IsCancellationRequested || row.Request != request) return;
                row.IsSubmenuOpen = true;
            }
            timing?.Mark("popup");
            if (read == null) return;
            var rows = await read;
            if (token.IsCancellationRequested || !row.IsSubmenuOpen || row.Request != request) return;
            row.ShowRows(rows);
            if (rows != null) timing?.WatchFrame(row, token, rows.Length, _canceled);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Core.Logger.Log($"[QuickNavigation] Folder menu failed: {ex.GetType().Name}", Core.LogLevel.Warn);
            if (!token.IsCancellationRequested && row.IsSubmenuOpen) row.ShowRows(null);
        }
    }

    private async Task<FolderEntry[]?> ReadAsync(string path, CancellationToken token, FolderTiming? timing)
    {
        try
        {
            timing?.Mark("queued");
            var entries = await _snapshots.GetAsync(path, token, timing).ConfigureAwait(false);
            timing?.Mark("ready");
            return entries;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Core.Logger.Log($"[QuickNavigation] Folder read failed: {ex.GetType().Name}", Core.LogLevel.Warn);
        }
        return null;
    }
}
