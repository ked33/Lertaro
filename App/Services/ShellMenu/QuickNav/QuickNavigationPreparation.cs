using System.Windows.Threading;
using Lertaro.App.Services.Plugin;
using Lertaro.App.Services.ShellMenu.ActionFlyout;
using Lertaro.App.Services.Theme;
using Lertaro.Core;
using Lertaro.PluginSdk.Abstractions.Plugins.WindowAdapters;
using Lertaro.PluginSdk.Services;
using Application = System.Windows.Application;

namespace Lertaro.App.Services.ShellMenu.QuickNav;

// One parked root owns its provider handles until it is handed to a single press.
// Settings and history notifications can arrive on workers. Only the dispatcher touches the root.
internal sealed class QuickNavigationPreparation
{
    private static QuickNavigationPreparation? _next;
    private static int _revision;
    private readonly int _version;
    internal QuickNavigationProviderSession Session { get; }
    internal AppSearchResult Result { get; }
    internal QuickNavigationSurface? Menu { get; private set; }

    private QuickNavigationPreparation(IQuickNavigationProvider[] providers, int version)
    {
        _version = version;
        Session = new(providers);
        Result = Session.CreateResult();
    }

    internal static void Initialize()
    {
        RecentFoldersStore.Instance.Changed += Invalidate;
        SearchHistoryStore.Changed += Invalidate;
        PluginManager.Instance.ComponentsRefreshed += Invalidate;
        PluginSettingsService.SettingChanged += (_, _) => Invalidate();
        ThemeManager.Instance.ThemeChanged += Invalidate;
        TranslationManager.Instance.PropertyChanged += (_, _) => Invalidate();
        Invalidate();
    }

    internal static void Invalidate()
    {
        var version = Interlocked.Increment(ref _revision);
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (version != Volatile.Read(ref _revision)) return;
            Discard();
            if (!QuickNavigationMenu.HasSession && UserSettings.Load().Hotkeys.QuickNavTriggerOnMiddleClick)
                _ = PrepareAsync(version);
        }, DispatcherPriority.ApplicationIdle);
    }

    private static async Task PrepareAsync(int version)
    {
        QuickNavigationPreparation? next = null;
        try
        {
            var providers = PluginManager.Instance.QuickNavigationProviders.ToArray();
            if (providers.Length == 0) return;
            next = new(providers, version);
            _next = next;
            var loading = next.Session.LoadAsync(next.Result, prepare: true);
            await Task.Run(() => ShellIcons.ShellIconHelper.GetIconForPath("dummy_folder", true));
            var groups = await loading;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (_next != next || version != Volatile.Read(ref _revision)
                || !groups.Any(group => group is { Pending: false })) return;

            var menu = QuickNavigationMenu.TakeSurface();
            next.Menu = menu;
            var closed = next.Session.Closed;
            QuickNavigationRootMenu.Populate(menu, next.Result, default, groups, () => !closed.IsCancellationRequested);
            MenuHelperWindow.Prewarm(menu, System.Windows.Forms.Cursor.Position);
        }
        catch (Exception ex)
        {
            if (_next == next) Discard();
            Logger.Log($"[QuickNavigation] Prewarm failed: {ex.Message}", LogLevel.Warn);
        }
    }

    internal static QuickNavigationPreparation? Take(IQuickNavigationProvider[] providers)
    {
        if (_next == null) return null;
        if (_next._version != Volatile.Read(ref _revision) || !_next.Session.Matches(providers))
        {
            Discard();
            return null;
        }

        var next = _next;
        _next = null;
        return next;
    }

    internal static void Discard()
    {
        if (_next == null) return;
        var old = _next;
        _next = null;
        if (old.Menu != null) QuickNavigationMenu.RecycleParked(old.Menu);
        _ = old.Session.CloseAsync();
    }
}
