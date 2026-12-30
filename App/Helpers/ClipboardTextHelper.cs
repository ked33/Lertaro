using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Lertaro.App.Helpers;

/// <summary>
/// Shares STA clipboard access between quick search and the plugin host.
/// </summary>
internal static class ClipboardTextHelper
{
    private const int ClipboardBusy = unchecked((int)0x800401D0);
    private static long _writeId;

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    internal static Task SetTextAsync(string text)
    {
        var dispatcher = System.Windows.Application.Current.Dispatcher;
        var version = (Interlocked.Increment(ref _writeId), GetClipboardSequenceNumber());
        Task WriteAsync()
        {
            var data = new System.Windows.Forms.DataObject(System.Windows.Forms.DataFormats.UnicodeText, text);
            // WPF's default clipboard retry sleeps on the STA. Use the host's zero-retry overload
            // so we can pump input and check for newer copies between attempts.
            return WriteWithRetryAsync(
                () => System.Windows.Forms.Clipboard.SetDataObject(data, copy: true, retryTimes: 0, retryDelay: 0),
                version, () => (Volatile.Read(ref _writeId), GetClipboardSequenceNumber()));
        }

        return dispatcher.CheckAccess() && SynchronizationContext.Current is DispatcherSynchronizationContext
            ? WriteAsync()
            : dispatcher.InvokeAsync(WriteAsync).Task.Unwrap();
    }

    internal static async Task WriteWithRetryAsync(Action write, (long Request, uint Sequence) version,
        Func<(long Request, uint Sequence)> current)
    {
        // A new local command supersedes this one even if it, too, is waiting for the clipboard.
        // A new system sequence protects a copy made in a different application.
        for (var attempt = 0; version == current(); attempt++)
        {
            try
            {
                write();
                return;
            }
            catch (ExternalException ex) when (ex.HResult == ClipboardBusy && version.Sequence != 0 && attempt < 5)
            {
                await Task.Delay(25 << attempt);
            }
        }
    }

    /// <summary>
    /// False is returned only when the read itself failed; a true with null text means the clipboard
    /// simply holds no text. A caller that remembers the last text it saw must keep that memory across a
    /// false, or the next successful read would look like a new clipboard copy.
    /// </summary>
    /// <remarks>
    /// Needs an STA thread -- WPF's clipboard is COM-backed. Both callers reach it from the UI thread.
    /// </remarks>
    internal static bool TryReadText(out string? text)
    {
        text = null;
        try
        {
            if (!System.Windows.Clipboard.ContainsText()) return true;
            text = System.Windows.Clipboard.GetText();
            return true;
        }
        catch (Exception)
        {
            // The clipboard can be temporarily owned by another process.
            return false;
        }
    }
}
