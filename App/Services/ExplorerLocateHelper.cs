using System.Diagnostics;
using System.IO;
using Lertaro.Core;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;
using Lertaro.PluginSdk.Helpers;
using Lertaro.PluginSdk.Registries;
using MessageBox = Lertaro.App.Views.Controls.Dialogs.CustomMessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;

namespace Lertaro.App.Services;

// Locating always selects the item in its parent. Custom folder-open commands cannot promise selection.
internal static class ExplorerLocateHelper
{
    // ponytail: QTTabBar reuses the active Shell view across tabs. Serialize locate requests until
    // selection finishes; an API that identifies each extension-owned tab would remove this limit.
    private static readonly SemaphoreSlim LocateGate = new(1, 1);

    /// <summary>
    /// Opens the folder holding <paramref name="path"/> with that item selected. Returns immediately;
    /// the shell work runs on a ShellThread, which is where the reasoning for that lives.
    /// </summary>
    public static void LocateInExplorer(string path) =>
        ShellThread.Run("ExplorerLocate", () => LocateInExplorerCore(path));

    private static void LocateInExplorerCore(string path)
    {
        LocateGate.Wait();
        try
        {
            path = Path.TrimEndingDirectorySeparator(UserPathResolver.Expand(path));
            var fileManager = UserSettings.Load().DefaultFileManager;

            // A native reveal includes the selection, for both the original item and a resolved
            // shortcut target. Opening its parent first would lose that and poll for Explorer.
            if (TryLocateWithAdapter(path, fileManager, InlineSearchAdapterRegistry.GetAdapters().OfType<IFolderLocateAdapter>()))
                return;

            // One polling budget across native tabs, shell-managed tabs and /select verification.
            var deadline = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
            if (fileManager.OpenFoldersInNewExplorerTabs && FileExecutor.TryLocateInNewExplorerTab(path,
                () => TryRevealAndActivate(path, deadline), stopAt: deadline - Stopwatch.Frequency))
                return;

            RevealWithShell(path, deadline);
        }
        finally
        {
            LocateGate.Release();
        }
    }

    internal static bool TryLocateWithAdapter(string path, DefaultFileManagerSetting manager, IEnumerable<IFolderLocateAdapter> adapters)
    {
        if (manager.OpenFoldersInNewExplorerTabs || !Path.IsPathFullyQualified(path)
            || string.IsNullOrEmpty(ResolveContainingFolder(path)))
            return false;

        var configured = manager.Enabled && !string.IsNullOrWhiteSpace(manager.Path) ? manager.Path : null;
        foreach (var adapter in adapters)
        {
            try
            {
                if (adapter.TryLocateAsDefault(path, configured)) return true;
            }
            catch (Exception ex)
            {
                Logger.Log($"[ExplorerLocateHelper] {adapter.GetType().Name} failed: {ex.GetType().Name}", LogLevel.Warn);
            }
        }
        return false;
    }

    // Trim a folder's trailing separator so its parent is returned, just as for a file.
    internal static string? ResolveContainingFolder(string path)
        => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));

    /// <summary>
    /// Selects <paramref name="path"/> inside an Explorer window that is already open.
    /// </summary>
    /// <returns><see langword="false"/> when no open window could be driven, so the caller falls back.</returns>
    public static bool TryLocateInExistingExplorer(string path, IntPtr explorerHwnd)
    {
        if (explorerHwnd == IntPtr.Zero) return false;
        path = Path.TrimEndingDirectorySeparator(UserPathResolver.Expand(path));
        var fileManager = UserSettings.Load().DefaultFileManager;
        if (fileManager.OpenFoldersInNewExplorerTabs)
            return FileExecutor.TryLocateInNewExplorerTab(path, preferredExplorerWindow: explorerHwnd);

        // The parent, whatever the item is. Navigating to the item itself when it happened to be a
        // folder made "open containing folder" step INTO that folder and select nothing -- which is
        // just what "open" does, and not what the action says. A drive root has no parent to show,
        // so it falls through to LocateInExplorer rather than pretending it worked.
        var targetFolder = ResolveContainingFolder(path);
        if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder))
        {
            return false;
        }

        object? window = null;
        try
        {
            // A zero tab handle -- an Explorer window without tabs -- means "this window's only view".
            window = ExplorerShellWindowsHelper.FindShellWindowForTab(ExplorerShellWindowsHelper.GetActiveTabHandle(explorerHwnd), explorerHwnd);
            if (window == null) return false;

            // Folders get selected too, for the same reason: the gate used to be File.Exists, so a
            // located folder was never highlighted once the window arrived.
            return ExplorerShellWindowsHelper.NavigateAndSelect(window, targetFolder, Path.GetFileName(path));
        }

        catch (Exception ex)
        {
            Logger.Log($"[FileExecutor] Locate in existing explorer failed for '{path}': {ex.Message}", LogLevel.Error);
            return false;
        }
        finally
        {
            ExplorerShellWindowsHelper.ReleaseComObject(window);
        }
    }

    private static void RevealWithShell(string path, long deadline)
    {
        // Open the parent normally so shell extensions such as QTTabBar can put it in an existing
        // window's new tab. Then select in that view without navigating it again. Direct /select
        // bypasses that folder-open interception and can force a separate Explorer window.
        var parent = ResolveContainingFolder(path);
        var stopAt = deadline - Stopwatch.Frequency;
        if (Stopwatch.GetTimestamp() < stopAt && !string.IsNullOrWhiteSpace(parent) && (File.Exists(path) || Directory.Exists(path))
            && ShellOpenHelper.TryOpenFolder(parent)
            && TrySelectInOpenedFolder(parent, Path.GetFileName(path), stopAt, verifying: false))
            return;

        if (TryRevealAndActivate(path, deadline)) return;

        Logger.Log($"[FileExecutor] Locate failed for '{path}': the shell could not select the item in its parent folder.", LogLevel.Error);
        MessageBox.Show(string.Format(TranslationManager.Instance["Executor_LocateFailed"], path), TranslationManager.Instance["Service_Error"], MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private static bool TryRevealAndActivate(string path, long deadline)
    {
        if (!ShellOpenHelper.TryRevealInFolder(path)) return false;
        var parent = ResolveContainingFolder(path);
        // Explorer accepted /select. A late view must never trigger another launch.
        if (!string.IsNullOrWhiteSpace(parent))
            TrySelectInOpenedFolder(parent, Path.GetFileName(path), VerificationDeadline(deadline, Stopwatch.GetTimestamp()), verifying: true);
        return true;
    }

    internal static long VerificationDeadline(long deadline, long now) => Math.Min(deadline, now + Stopwatch.Frequency);

    private static bool TrySelectInOpenedFolder(string folder, string itemName, long stopAt, bool verifying)
    {
        var started = Stopwatch.GetTimestamp();
        var stage = "no-explorer-view";
        Exception? lastError = null;
        var delay = 50;
        while (Stopwatch.GetTimestamp() < stopAt)
        {
            var foreground = ExplorerShellWindowsHelper.GetForegroundWindow();
            // Give the foreground view a chance to finish navigating before considering a different
            // Explorer window already showing this directory. QTTabBar may replace the view meanwhile.
            var preferForeground = Stopwatch.GetElapsedTime(started).TotalMilliseconds < 150
                && ExplorerShellWindowsHelper.IsExplorerWindow(foreground);
            var selected = IntPtr.Zero;
            bool Select(object window)
            {
                var hwnd = (IntPtr)((dynamic)window).HWND;
                if ((preferForeground && hwnd != foreground) || !ExplorerShellWindowsHelper.IsExplorerWindow(hwnd))
                    return false;

                var activeTab = ExplorerShellWindowsHelper.GetActiveTabHandle(hwnd);
                if (!TrySelectActiveView(window, activeTab, folder, itemName, out var step))
                {
                    if (stage != "item-not-ready") stage = step;
                    return false;
                }
                selected = hwnd;
                return true;
            }

            object? match = null;
            try
            {
                match = ExplorerShellWindowsHelper.FindShellWindow(Select, ex => lastError = ex);
                if (match != null)
                {
                    ExplorerShellWindowsHelper.ActivateExplorerWindow(selected);
                    return true;
                }
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
            finally
            {
                ExplorerShellWindowsHelper.ReleaseComObject(match);
            }

            var remaining = (int)Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), stopAt).TotalMilliseconds;
            if (remaining <= 0) break;
            Thread.Sleep(Math.Min(delay, remaining));
            delay = Math.Min(delay * 2, 200);
        }

        var error = lastError == null ? "" : $" {lastError.GetType().Name} (0x{lastError.HResult:X8})";
        var route = verifying ? "/select unconfirmed" : "trying /select";
        Logger.Log($"[ExplorerLocateHelper] {route}: stage={stage} elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0}{error}",
            verifying ? LogLevel.Warn : LogLevel.Debug);
        return false;
    }

    internal static bool TrySelectActiveView(object window, IntPtr activeTab, string folder, string itemName, out string stage)
    {
        // An Explorer without native tabs has one view per HWND, even when it is in the background.
        stage = "tab-mismatch";
        if (activeTab != IntPtr.Zero && (!ExplorerShellWindowsHelper.TryGetTabHandle(window, out var tab) || tab != activeTab))
            return false;
        return ExplorerShellWindowsHelper.TrySelectInFolder(window, folder, itemName, out stage);
    }
}
