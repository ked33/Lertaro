using System.Globalization;
using System.IO;
using System.Text;
using Lertaro.Core;

namespace Lertaro.App.Helpers.App;

/// <summary>
/// Keeps one tiny runtime marker so a hard process termination can be reported by the next launch.
/// </summary>
/// <remarks>
/// Managed exception events cannot observe every native crash, FailFast, or forced termination. The marker
/// is written once after the single-instance check and held open for the process lifetime. A clean shutdown
/// changes it to a clean state. If the process disappears first, the next launch appends the unclean state
/// to app.log. This avoids synchronous disk work on normal application hot paths.
/// </remarks>
internal sealed class AppCrashJournal : IDisposable
{
    private const string MarkerFileName = ".app-running";
    private readonly object _gate = new();
    private FileStream? _marker;
    private bool _clean;

    private AppCrashJournal(FileStream marker)
    {
        _marker = marker;
    }

    public static AppCrashJournal? Start()
    {
        var logDirectory = Logger.LogDir;
        if (string.IsNullOrWhiteSpace(logDirectory)) return null;

        var markerPath = Path.Combine(logDirectory, MarkerFileName);
        string? previous = null;
        try
        {
            if (File.Exists(markerPath))
                previous = File.ReadAllText(markerPath);
        }
        catch (Exception ex)
        {
            Logger.Log($"[CrashRecovery] Could not read the previous run marker: {ex.Message}", LogLevel.Warn);
        }

        FileStream? marker = null;
        try
        {
            marker = new FileStream(markerPath, FileMode.Create, FileAccess.ReadWrite, FileShare.Read,
                bufferSize: 256, options: FileOptions.WriteThrough);
            var journal = new AppCrashJournal(marker);
            journal.WriteMarker("running");

            if (IsUncleanMarker(previous))
            {
                Logger.Log($"[CrashRecovery] Previous run did not exit cleanly. {FormatMarker(previous)}", LogLevel.Error);
                Logger.Flush();
            }

            AppDomain.CurrentDomain.ProcessExit += journal.OnProcessExit;
            return journal;
        }
        catch (Exception ex)
        {
            try { marker?.Dispose(); }
            catch { }
            Logger.Log($"[CrashRecovery] Could not create the run marker: {ex.Message}", LogLevel.Warn);
            return null;
        }
    }

    internal static bool IsUncleanMarker(string? marker) =>
        marker?.Contains("status=running", StringComparison.Ordinal) == true;

    internal static string FormatMarker(string? marker)
    {
        if (string.IsNullOrWhiteSpace(marker)) return "run marker was present";
        return marker.Replace('\r', ' ').Replace('\n', ' ').Trim();
    }

    public void MarkCleanExit()
    {
        lock (_gate)
        {
            if (_clean) return;
            _clean = true;
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;

            try
            {
                WriteMarker("clean");
            }
            catch (Exception ex)
            {
                // The marker is only a recovery hint. The normal shutdown must still complete when the
                // log directory was removed or became unwritable while the app was running.
                Logger.Log($"[CrashRecovery] Could not close the run marker cleanly: {ex.Message}", LogLevel.Warn);
            }
            finally
            {
                DisposeMarker();
            }
        }
    }

    public void Dispose() => MarkCleanExit();

    private void DisposeMarker()
    {
        try { _marker?.Dispose(); }
        catch { }
        _marker = null;
    }

    private void OnProcessExit(object? sender, EventArgs args)
    {
        lock (_gate)
        {
            if (_clean) return;
            Logger.Log("[CrashRecovery] ProcessExit occurred before a clean application shutdown.", LogLevel.Error);
            Logger.Flush();
        }
    }

    private void WriteMarker(string status)
    {
        var marker = _marker ?? throw new ObjectDisposedException(nameof(AppCrashJournal));
        var content = $"status={status}\npid={Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}\nutc={DateTimeOffset.UtcNow:O}\n";
        var bytes = Encoding.UTF8.GetBytes(content);
        marker.Position = 0;
        marker.SetLength(0);
        marker.Write(bytes, 0, bytes.Length);
        marker.Flush(flushToDisk: true);
    }
}
