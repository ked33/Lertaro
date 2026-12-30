using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using Lertaro.Plugins.Arke.Win32;
using Lertaro.PluginSdk;
using Lertaro.PluginSdk.Helpers;
using Microsoft.Win32;

namespace Lertaro.Plugins.Arke;

// External "Show in folder" requests have no host window. Only the selected folder handler
// may take them, even if another file manager happens to have a window open.
internal static class ArkeFolderLocator
{
    private const string ArkeDelegate = "{8F3B6C21-4E7A-4D2B-9C5E-A1D04F7E3340}";

    internal static bool TryLocate(string path, string? configuredManager)
    {
        var exe = configuredManager == null ? RegisteredManager(path) : ArkeExecutable(configuredManager);
        if (exe == null || !File.Exists(exe) || (!File.Exists(path) && !Directory.Exists(path)))
            return false;

        var window = OpenFolderWindowEnumerator.FindVisibleWindows(hwnd =>
        {
            if (!ArkeIpcClient.IsArkeWindow(hwnd)) return false;
            using var process = Process.GetProcessById((int)ArkeIpcClient.GetProcessId(hwnd));
            return string.Equals(process.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase);
        }).FirstOrDefault();
        return Dispatch(path, exe, window, ArkeIpcClient.SendLocate, Start);
    }

    private static string? RegisteredManager(string path)
    {
        // A specific Directory or Drive open verb takes precedence over Folder.
        var parent = Path.GetDirectoryName(path);
        var kind = Path.GetPathRoot(parent) == parent ? "Drive" : "Directory";
        using var command = Registry.ClassesRoot.OpenSubKey($@"{kind}\shell\open\command")
            ?? Registry.ClassesRoot.OpenSubKey(@"Folder\shell\open\command");
        return ParseRegistration(command?.GetValue(null) as string, command?.GetValue("DelegateExecute") as string);
    }

    // Match only the exact command written by Arke. Its COM mode sets DelegateExecute to
    // Arke's class and its command mode sets it to an empty string. Never run registry arguments.
    internal static string? ParseRegistration(string? command, string? handler)
    {
        const string suffix = "\" \"%1\"";
        if (handler != "" && !string.Equals(handler, ArkeDelegate, StringComparison.OrdinalIgnoreCase))
            return null;
        if (command == null || command.Length <= suffix.Length + 1 || command[0] != '"'
            || !command.EndsWith(suffix, StringComparison.Ordinal))
            return null;

        return ArkeExecutable(command[1..^suffix.Length]);
    }

    private static string? ArkeExecutable(string exe) =>
        Path.IsPathFullyQualified(exe) && !exe.Any(c => c < ' ' || c is '"' or '<' or '>' or '|')
        && Path.GetFileName(exe).Equals("arke.exe", StringComparison.OrdinalIgnoreCase) ? exe : null;

    internal static bool Dispatch(string path, string exe, IntPtr window,
        Func<IntPtr, string, bool> send, Func<ProcessStartInfo, bool> start)
    {
        // A new tab preserves the current folder. Arke reuses a matching tab when configured
        // for one tab per folder. Always select the leaf, including for a directory target.
        var request = ArkeProtocol.BuildOpenRequestJson(path, isDirectory: false, locate: true, newTab: true);
        if (request == null) return false;
        if (window != IntPtr.Zero) return send(window, request);

        return start(new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "--api", request }
        });
    }

    private static bool Start(ProcessStartInfo info)
    {
        // The handler comes from user-writable settings. Never launch it with an elevated token.
        using var identity = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return false;

        using var process = Process.Start(info);
        if (process == null) return false;
        if (process.WaitForExit(5000)) return process.ExitCode == 0;

        // The CLI can still be starting the resident instance. A second reveal would race it.
        Logger.Log("[Arke] Locate is still pending after 5 seconds.", LogLevel.Warn);
        return true;
    }
}
