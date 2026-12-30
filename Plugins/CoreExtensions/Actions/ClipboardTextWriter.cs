using Lertaro.PluginSdk;
using Lertaro.PluginSdk.Abstractions;
using Lertaro.PluginSdk.Services;

namespace Lertaro.Plugins.CoreExtensions.Actions;

internal static class ClipboardTextWriter
{
    internal static async Task CopyAsync(ISearchResultAction action, string text)
    {
        try
        {
            if (ClipboardService.SetTextAsyncFunc is { } write)
                await write(text);
            else
                System.Windows.Clipboard.SetText(text);
        }
        catch (Exception ex)
        {
            Logger.Log($"[{action.GetType().Name}] Clipboard write failed (0x{ex.HResult:X8}): {ex.Message}", LogLevel.Error);
            PluginNotificationService.Show(action.DisplayName, TranslationService.Get("Action_CopyTextFailed"));
        }
    }
}
