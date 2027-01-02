using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Lertaro.Core;
using Lertaro.Core.Wire;

namespace Lertaro.App.Services.ShellMenu.QuickNav;

// Stopwatch uses the same performance counter in the Hook and the App. Rendering is
// WPF's frame boundary, not confirmation of a physical display refresh by the compositor.
internal sealed class QuickNavigationTiming
{
    private static int _opens;
    private readonly long _start;
    private readonly List<(string Stage, long Ticks)> _stages = [];

    private QuickNavigationTiming(MiddleClickInfo info, long received)
    {
        _start = info.Started;
        _stages.Add(("hit", info.Tested));
        _stages.Add(("ipc", received));
    }

    internal static QuickNavigationTiming? Start(MiddleClickInfo info)
    {
        var now = Stopwatch.GetTimestamp();
        return info.ArkeWindow != 0 && info.Started > 0 && info.Started <= info.Tested && info.Tested <= now
            && Logger.IsEnabled(LogLevel.Info) ? new(info, now) : null;
    }

    internal void Mark(string stage) => _stages.Add((stage, Stopwatch.GetTimestamp()));

    internal void WatchFrame(QuickNavigationSurface menu, string cache)
    {
        var number = ++_opens;
        Mark("interactive");
        CompositionTarget.Rendering += Rendering;
        menu.Closed += Closed;

        void Closed(object? sender, RoutedEventArgs e)
        {
            CompositionTarget.Rendering -= Rendering;
            menu.Closed -= Closed;
        }

        void Rendering(object? sender, EventArgs e)
        {
            Closed(null, new());
            Mark("render");
            menu.Dispatcher.BeginInvoke(new Action(() =>
            {
                var stages = string.Join(" ", _stages.Select(s =>
                    FormattableString.Invariant($"{s.Stage}={Stopwatch.GetElapsedTime(_start, s.Ticks).TotalMilliseconds:F1}")));
                Logger.Log($"[QuickNavigation] Arke open={number} cache={cache} ms {stages}");
            }), DispatcherPriority.Background);
        }
    }

    internal static void Provider(string name, long started, bool prepare)
    {
        if (Logger.IsEnabled(LogLevel.Debug))
            Logger.Log($"[QuickNavigation] provider={name} prepare={prepare} ms={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}",
                LogLevel.Debug);
    }
}
