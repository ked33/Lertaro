using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;
using Lertaro.Core;

namespace Lertaro.App.Services.ShellMenu.QuickNav;

// Record the first frame containing real items, excluding the loading placeholder.
internal sealed class FolderTiming
{
    private readonly long _start = Stopwatch.GetTimestamp();
    private readonly List<(string Name, long At)> _marks = [];
    private readonly string _input;

    private FolderTiming(string input) => _input = input;

    internal static FolderTiming? Start(bool hover) =>
        Logger.IsEnabled(LogLevel.Info) ? new(hover ? "hover" : "keyboard") : null;

    internal void Mark(string name)
    {
        lock (_marks) _marks.Add((name, Stopwatch.GetTimestamp()));
    }

    internal void WatchFrame(FolderMenuItem parent, CancellationToken token, int count, int canceled)
    {
        Mark("bound");
        CancellationTokenRegistration registration = default;
        CompositionTarget.Rendering += Render;
        registration = token.Register(() => CompositionTarget.Rendering -= Render);

        void Render(object? sender, EventArgs args)
        {
            if (token.IsCancellationRequested || !parent.IsSubmenuOpen) return;
            if (count > 0 && parent.RealizedCount == 0) return;
            CompositionTarget.Rendering -= Render;
            registration.Dispose();
            Mark("render");
            var realized = parent.RealizedCount;
            parent.Dispatcher.BeginInvoke(new Action(() =>
            {
                string stages;
                lock (_marks)
                    stages = string.Join(" ", _marks.Select(m =>
                        FormattableString.Invariant($"{m.Name}={Stopwatch.GetElapsedTime(_start, m.At).TotalMilliseconds:F1}")));
                Logger.Log($"[QuickNavigation] folder={_input} count={count} realized={realized} canceled={canceled} ms {stages}");
            }), DispatcherPriority.Background);
        }
    }
}
