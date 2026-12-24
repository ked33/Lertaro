using Lertaro.Plugins.Arke.Win32;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;
using Lertaro.PluginSdk.Helpers;

namespace Lertaro.Plugins.Arke;

/// <summary>
/// Collects the active folder and all opened folders from Arke windows via its v1 JSON API.
/// </summary>
public sealed class ArkePathCollector : IActivePathCollector
{
    public string Name => "Arke";

    public string TargetName => "Arke";

    public bool CanHandle(string className) =>
        ArkeProtocol.IsArkeClassName(className);

    public bool CanHandle(IntPtr windowHwnd, string windowClassName, string processName) =>
        windowHwnd != IntPtr.Zero && ArkeProtocol.IsArkeWindow(windowClassName, processName);

    public string? TryGetPath(
        IntPtr activeHwnd,
        string activeClassName,
        IntPtr windowHwnd,
        string windowClassName,
        string processName)
    {
        var target = windowHwnd != IntPtr.Zero ? windowHwnd : activeHwnd;
        return ArkeInlineSearchAdapter.GetSearchScopeCore(target, ArkeIpcClient.QueryState);
    }

    public IReadOnlyList<OpenedFolder> GetOpenedFolders() =>
        GetOpenedFoldersCore(
            OpenFolderWindowEnumerator.FindVisibleWindows(ArkeIpcClient.IsArkeWindow),
            ArkeIpcClient.GetProcessId,
            ArkeIpcClient.QueryState);

    internal static IReadOnlyList<OpenedFolder> GetOpenedFoldersCore(
        IEnumerable<IntPtr> windows,
        Func<IntPtr, uint> getProcessId,
        Func<IntPtr, string?> queryState)
    {
        var folders = new List<OpenedFolder>();
        var queriedPids = new HashSet<uint>();

        foreach (var window in windows)
        {
            if (window == IntPtr.Zero) continue;

            // Arke's state reply covers every window in its process in Z-order, so query each
            // Arke process at most once.
            var pid = getProcessId(window);
            if (pid != 0 && !queriedPids.Add(pid))
                continue;

            folders.AddRange(ArkeProtocol.ParseOpenedFolders(queryState(window)));
        }

        return folders;
    }
}
