using System.Windows;
using System.Windows.Input;
using Lertaro.App.Services.AppWindow;
using Lertaro.App.ViewModels.Search;
using Lertaro.Core;

namespace Lertaro.App.Helpers;

internal static class SearchFilterHotkeySupport
{
    internal static SearchFilterSession? GetSession(object? context) => context switch
    {
        QuickSearchViewModel vm when !vm.IsInlineSearchContext => vm.FilterSession,
        SearchViewModel vm => vm.FilterSession,
        _ => null
    };

    internal static bool TryHandle(System.Windows.Input.KeyEventArgs e, ISearchWindow window)
    {
        if (window.IsInActionsMode || window is not Window { IsActive: true } host
            || GetSession(host.DataContext) == null || Keyboard.Modifiers == ModifierKeys.None)
            return false;
        var key = WpfUiHelper.GetActualKey(e);
        // A newly introduced All binding must remain usable when an older filter used the same key.
        var clearHotkey = SearchFilterSession.GetClearHotkeys()
            .FirstOrDefault(hotkey => WpfUiHelper.MatchesHotkey(hotkey, Keyboard.Modifiers, key));
        if (clearHotkey != null && SearchFilterShortcutValidation.FindReservedOwner(clearHotkey, UserSettings.Load().Hotkeys) == null)
        {
            if (!e.IsRepeat)
            {
                if (host.DataContext is QuickSearchViewModel quick) quick.ClearFilterShortcut();
                else if (host.DataContext is SearchViewModel full) full.ClearFilterShortcut();
            }
            e.Handled = true;
            return true;
        }
        var shortcuts = SearchFilterSession.GetShortcuts();
        var match = SearchFilterSession.FindShortcut(key, Keyboard.Modifiers, shortcuts);
        if (match == null || SearchFilterShortcutValidation.FindReservedOwner(match.Hotkey, UserSettings.Load().Hotkeys) != null)
            return false;
        if (!e.IsRepeat)
        {
            if (host.DataContext is QuickSearchViewModel quick) quick.ToggleFilterShortcut(match);
            else if (host.DataContext is SearchViewModel full) full.ToggleFilterShortcut(match);
        }
        e.Handled = true;
        return true;
    }
}
