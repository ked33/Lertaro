using System.IO;
using Lertaro.Plugins.Arke.Automation;
using Lertaro.Plugins.Arke.Win32;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;
using Lertaro.PluginSdk.Services;

namespace Lertaro.Plugins.Arke;

/// <summary>
/// Inline-search and Quick Navigation integration for Arke (ArkeWindow).
/// Reads active folders and drives navigation through Arke's v1 WM_COPYDATA JSON API.
/// </summary>
public sealed class ArkeInlineSearchAdapter : IQuickNavigationTabAdapter, IFolderLocateAdapter
{
    public string Name => "Arke";

    public bool IsFileExplorer => true;

    public bool CanHandle(IntPtr hwnd, string className, string processName) =>
        PluginSettingsService.GetSetting(ArkePlugin.PluginId, "EnableInlineSearch", true)
        && CanRecognizeHost(hwnd, className, processName);

    public bool CanRecognizeHost(IntPtr hwnd, string className, string processName) =>
        hwnd != IntPtr.Zero && ArkeProtocol.IsArkeWindow(className, processName);

    public bool CanTrigger(IntPtr focusedHwnd, string className) =>
        focusedHwnd != IntPtr.Zero && !UiaFocusTracker.IsFocusedElementEditable();

    public bool CanShowQuickNav(IntPtr hwndUnderCursor, string classNameUnderCursor) =>
        PluginSettingsService.GetSetting(ArkePlugin.PluginId, "EnableQuickNav", true)
        && CanTrigger(hwndUnderCursor, classNameUnderCursor);

    public bool CanShowQuickNav(IntPtr hwndUnderCursor, string classNameUnderCursor, int screenX, int screenY) =>
        PluginSettingsService.GetSetting(ArkePlugin.PluginId, "EnableQuickNav", true)
        && UiaFocusTracker.IsFileListPoint(screenX, screenY);

    public string? GetSearchScope(IntPtr hwnd) =>
        GetSearchScopeCore(hwnd, ArkeIpcClient.QueryState);

    // Arke's open request only selects files in their parent. Let the App launch them instead.
    public bool HandlesInlineResult(bool isDirectory) => isDirectory;

    public bool ExecuteItem(IntPtr hwnd, string path, string searchInput) =>
        ExecuteItemCore(hwnd, path, ArkeIpcClient.SendOpen);

    public bool OpenQuickNavItem(IntPtr hwnd, string path, bool isDirectory, bool newTab) =>
        ArkeIpcClient.IsArkeWindow(hwnd)
        && ExecuteItemCore(hwnd, path, ArkeIpcClient.SendOpen, isDirectory, newTab);

    public bool LocateItem(IntPtr hwnd, string path) =>
        LocateItemCore(hwnd, path, ArkeIpcClient.SendOpen);

    public bool TryLocateAsDefault(string path, string? configuredManager) =>
        ArkeFolderLocator.TryLocate(path, configuredManager);

    public bool GetDockBounds(IntPtr hwnd, out AdapterRect rect) =>
        ArkeIpcClient.TryGetDockBounds(hwnd, out rect);

    public bool CanEnterActionsMode(IntPtr hwnd) => true;

    internal static string? GetSearchScopeCore(IntPtr hwnd, Func<IntPtr, string?> queryState) =>
        hwnd == IntPtr.Zero ? null : ArkeProtocol.TryGetActiveFolder(queryState(hwnd), hwnd);

    internal static bool ExecuteItemCore(IntPtr hwnd, string path, Func<IntPtr, string, bool> sendOpen,
        bool? isDirectory = null, bool newTab = false)
    {
        if (hwnd == IntPtr.Zero || string.IsNullOrEmpty(path))
            return false;

        try
        {
            var isDir = isDirectory ?? Path.EndsInDirectorySeparator(path);
            var request = ArkeProtocol.BuildOpenRequestJson(path, isDir, locate: false, newTab: newTab);
            return request != null && sendOpen(hwnd, request);
        }
        catch
        {
            return false;
        }
    }

    internal static bool LocateItemCore(IntPtr hwnd, string path, Func<IntPtr, string, bool> sendOpen)
    {
        if (hwnd == IntPtr.Zero || string.IsNullOrEmpty(path))
            return false;

        try
        {
            var isDir = Path.EndsInDirectorySeparator(path);
            var request = ArkeProtocol.BuildOpenRequestJson(path, isDirectory: isDir, locate: true);
            return request != null && sendOpen(hwnd, request);
        }
        catch
        {
            return false;
        }
    }
}
