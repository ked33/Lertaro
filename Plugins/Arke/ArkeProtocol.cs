using System.Buffers;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;

namespace Lertaro.Plugins.Arke;

/// <summary>
/// Pure JSON protocol helpers for Arke's v1 WM_COPYDATA integration API.
/// </summary>
internal static class ArkeProtocol
{
    internal const string WindowClass = "ArkeWindow";
    internal const string ProcessName = "arke";

    // ASCII "ARKE" in little-endian, matching Arke's COPYDATA_ID.
    internal const int CopyDataTag = 0x454B5241;

    internal const string StateRequestJson = """{"v":1,"cmd":"state","selection":false}""";

    internal static bool IsArkeClassName(string? className) =>
        !string.IsNullOrEmpty(className)
        && className.Equals(WindowClass, StringComparison.OrdinalIgnoreCase);

    internal static bool IsArkeWindow(string? className, string? processName) =>
        IsArkeClassName(className)
        && !string.IsNullOrEmpty(processName)
        && processName.Equals(ProcessName, StringComparison.OrdinalIgnoreCase);

    internal static bool TryParseHwnd(string? text, out IntPtr hwnd)
    {
        hwnd = IntPtr.Zero;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var span = text.AsSpan().Trim();
        if (span.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            span = span[2..];

        if (span.IsEmpty || !ulong.TryParse(span, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value) || value == 0)
            return false;

        hwnd = unchecked((IntPtr)(long)value);
        return true;
    }

    internal static string? TryGetActiveFolder(string? stateJson, IntPtr targetHwnd)
    {
        if (string.IsNullOrWhiteSpace(stateJson) || targetHwnd == IntPtr.Zero)
            return null;

        try
        {
            using var doc = JsonDocument.Parse(stateJson);
            if (!doc.RootElement.TryGetProperty("windows", out var windows) || windows.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var window in windows.EnumerateArray())
            {
                if (!TryReadWindowHwnd(window, out var hwnd) || hwnd != targetHwnd)
                    continue;

                if (!window.TryGetProperty("tabs", out var tabs) || tabs.ValueKind != JsonValueKind.Array)
                    return null;

                foreach (var tab in tabs.EnumerateArray())
                {
                    if (!IsTrueProperty(tab, "active"))
                        continue;

                    if (!tab.TryGetProperty("panes", out var panes) || panes.ValueKind != JsonValueKind.Array)
                        return null;

                    foreach (var pane in panes.EnumerateArray())
                    {
                        if (IsTrueProperty(pane, "active"))
                            return TryExtractFolderPath(pane);
                    }

                    return null;
                }

                return null;
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    internal static IReadOnlyList<OpenedFolder> ParseOpenedFolders(string? stateJson)
    {
        if (string.IsNullOrWhiteSpace(stateJson))
            return [];

        var folders = new List<OpenedFolder>();
        var seen = new HashSet<(IntPtr Window, string Path)>();

        try
        {
            using var doc = JsonDocument.Parse(stateJson);
            if (!doc.RootElement.TryGetProperty("windows", out var windows) || windows.ValueKind != JsonValueKind.Array)
                return folders;

            foreach (var window in windows.EnumerateArray())
            {
                if (!TryReadWindowHwnd(window, out var windowHwnd))
                    continue;

                if (!window.TryGetProperty("tabs", out var tabs) || tabs.ValueKind != JsonValueKind.Array)
                    continue;

                // Emit the active tab first, then inactive tabs, preserving Arke's Z-order.
                CollectTabs(tabs, activeOnly: true, windowHwnd, folders, seen);
                CollectTabs(tabs, activeOnly: false, windowHwnd, folders, seen);
            }
        }
        catch (JsonException)
        {
            return [];
        }

        return folders;
    }

    /// <summary>
    /// Builds an Arke v1 "open" JSON payload. Folders are entered directly when executing;
    /// files and any locate request open the parent directory with the item selected.
    /// </summary>
    internal static string? BuildOpenRequestJson(string targetPath, bool isDirectory, bool locate, bool newTab = false)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            return null;

        var clean = Path.TrimEndingDirectorySeparator(targetPath);
        if (string.IsNullOrEmpty(clean) || !Path.IsPathFullyQualified(clean))
            return null;

        string folderPath;
        string? selectName = null;

        if (isDirectory && !locate)
        {
            folderPath = clean;
        }
        else
        {
            var parent = Path.GetDirectoryName(clean);
            var leaf = Path.GetFileName(clean);
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(leaf))
                return null;

            folderPath = parent;
            selectName = leaf;
        }

        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        writer.WriteNumber("v", 1);
        writer.WriteString("cmd", "open");
        writer.WriteString("path", folderPath);
        if (newTab)
            writer.WriteBoolean("new_tab", true);
        if (selectName != null)
        {
            writer.WriteStartArray("select");
            writer.WriteStringValue(selectName);
            writer.WriteEndArray();
        }
        writer.WriteEndObject();
        writer.Flush();

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    internal static bool IsOkResponse(string? replyJson)
    {
        if (string.IsNullOrWhiteSpace(replyJson))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(replyJson);
            return IsTrueProperty(doc.RootElement, "ok");
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static void CollectTabs(
        JsonElement tabs,
        bool activeOnly,
        IntPtr windowHwnd,
        List<OpenedFolder> folders,
        HashSet<(IntPtr Window, string Path)> seen)
    {
        foreach (var tab in tabs.EnumerateArray())
        {
            if (IsTrueProperty(tab, "active") != activeOnly)
                continue;

            if (!tab.TryGetProperty("panes", out var panes) || panes.ValueKind != JsonValueKind.Array)
                continue;

            CollectPanes(panes, activeOnly: true, windowHwnd, folders, seen);
            CollectPanes(panes, activeOnly: false, windowHwnd, folders, seen);
        }
    }

    private static void CollectPanes(
        JsonElement panes,
        bool activeOnly,
        IntPtr windowHwnd,
        List<OpenedFolder> folders,
        HashSet<(IntPtr Window, string Path)> seen)
    {
        foreach (var pane in panes.EnumerateArray())
        {
            if (IsTrueProperty(pane, "active") != activeOnly)
                continue;

            var path = TryExtractFolderPath(pane);
            if (path != null && seen.Add((windowHwnd, path.ToUpperInvariant())))
                folders.Add(new OpenedFolder(path, windowHwnd));
        }
    }

    private static bool TryReadWindowHwnd(JsonElement window, out IntPtr hwnd)
    {
        hwnd = IntPtr.Zero;
        return window.ValueKind == JsonValueKind.Object
            && window.TryGetProperty("hwnd", out var hwndElement)
            && hwndElement.ValueKind == JsonValueKind.String
            && TryParseHwnd(hwndElement.GetString(), out hwnd);
    }

    private static bool IsTrueProperty(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(propertyName, out var prop)
        && prop.ValueKind == JsonValueKind.True;

    private static string? TryExtractFolderPath(JsonElement pane)
    {
        if (pane.ValueKind != JsonValueKind.Object
            || !pane.TryGetProperty("location", out var location)
            || location.ValueKind != JsonValueKind.Object)
            return null;

        if (!location.TryGetProperty("kind", out var kind)
            || kind.ValueKind != JsonValueKind.String
            || !string.Equals(kind.GetString(), "folder", StringComparison.Ordinal))
            return null;

        if (!location.TryGetProperty("path", out var pathElement) || pathElement.ValueKind != JsonValueKind.String)
            return null;

        var path = pathElement.GetString();
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return null;

        return Path.TrimEndingDirectorySeparator(path);
    }
}
