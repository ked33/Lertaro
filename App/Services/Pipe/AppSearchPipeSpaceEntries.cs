using System.IO;
using Lertaro.Core;
using Lertaro.Core.Services.Search;
using Lertaro.Core.Wire;

namespace Lertaro.App.Services.Pipe;

// Streams indexed space-analysis entries through the App search pipe.
internal static class AppSearchPipeSpaceEntries
{
    public static async Task WriteAsync(SearchService searchService, string? directory, Stream pipe,
        bool enabled)
    {
        if (!enabled)
        {
            await PipeResponseBinarySerializer.WriteErrorAsync(pipe,
                "Disk Space Analyzer is disabled. Enable it in Settings > General > Full Search Window.").ConfigureAwait(false);
            return;
        }

        try
        {
            var entries = await searchService.GetSpaceEntriesAsync(directory).ConfigureAwait(false);
            await PipeResponseBinarySerializer.WriteSpaceEntriesAsync(pipe, entries).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Log($"[AppSearchPipeService] Failed to get space entries: {ex.Message}", LogLevel.Debug);
            await PipeResponseBinarySerializer.WriteErrorAsync(pipe, "Could not read indexed space entries.").ConfigureAwait(false);
        }
    }
}
