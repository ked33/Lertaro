using System.Windows.Threading;

namespace Lertaro.App.Views.QuickSearchWindow.Helpers;

// Completes delayed keyboard-focus handoff to the quick search window.
internal sealed class QuickSearchWindowFocusHelper
{
    private const int AttemptTimeoutMs = 500;
    private const int AltBypassDelayMs = 120;

    private readonly Lertaro.App.QuickSearchWindow _window;

    internal QuickSearchWindowFocusHelper(Lertaro.App.QuickSearchWindow window) => _window = window;

    // What the search box's text/caret should look like once it actually has keyboard focus. Kept as a
    // decision separate from the focus call so the precedence is explicit: a clipboard handoff selects
    // everything (so the next keystroke replaces the imported text) and MUST win over a carried-over
    // query, which wants the caret parked after the text so the next keystroke appends to it.
    internal enum SearchBoxFocus { LeaveCaret, SelectAll, CaretAtEnd }

    // Escalation stages when direct SetForegroundWindow is blocked by Windows' foreground lock.
    // AttachOnly avoids synthetic input so buffered first keystrokes stay intact; AltTapBypass is a
    // delayed last resort if thread attachment alone still cannot break the lock.
    internal enum ForegroundFallback { None, AttachOnly, AltTapBypass }

    internal static SearchBoxFocus ResolveSearchBoxFocus(bool selectSearchText, bool caretAtEnd) =>
        selectSearchText ? SearchBoxFocus.SelectAll
        : caretAtEnd ? SearchBoxFocus.CaretAtEnd
        : SearchBoxFocus.LeaveCaret;

    // A null foreground handle is a transient window-switch state, not the user choosing another app.
    internal static bool CanContinueForegroundAttempt(IntPtr hwnd, bool isVisible, bool isEnabled, IntPtr origin, IntPtr foreground) =>
        hwnd != IntPtr.Zero && isVisible && isEnabled
        && (foreground == IntPtr.Zero || foreground == origin || foreground == hwnd);

    private DispatcherTimer? _timer;
    private FocusAttempt? _attempt;
    private int _activationId;

    internal static void CompleteActivation(int activationId, IntPtr hwnd)
    {
        if (activationId != 0)
            App.HookClient?.SendMessage(new Lertaro.Core.Wire.IpcMessage
            {
                Id = Lertaro.Core.Wire.IpcMessageId.CompleteSearchActivation,
                IntVal = activationId,
                Hwnd = hwnd.ToInt64()
            });
    }

    internal void Cancel()
    {
        _timer?.Stop();
        _timer = null;
        _attempt?.Cancel();
        _attempt = null;
        // A successful acknowledgement may still have replay queued in the hook. Hiding or a new
        // summon invalidates that generation too, without cancelling a newer request.
        CompleteActivation(_activationId, IntPtr.Zero);
        _activationId = 0;
    }

    internal void FocusWhenForeground(IntPtr hwnd, bool selectSearchText, bool caretAtEnd = false, int activationId = 0)
    {
        Cancel();
        _activationId = activationId;
        var origin = QuickSearchWindowNative.GetForegroundWindow();
        var startedAt = Environment.TickCount64;
        var attempt = new FocusAttempt(startedAt + AttemptTimeoutMs, success =>
        {
            if (success)
            {
                switch (ResolveSearchBoxFocus(selectSearchText, caretAtEnd))
                {
                    case SearchBoxFocus.SelectAll: _window.TxtSearch.SelectAll(); break;
                    case SearchBoxFocus.CaretAtEnd: _window.TxtSearch.CaretIndex = _window.TxtSearch.Text.Length; break;
                }
            }
            CompleteActivation(activationId, success ? hwnd : IntPtr.Zero);
        }, startedAt + AltBypassDelayMs);
        _attempt = attempt;
        var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(20) };
        _timer = timer;

        void Tick()
        {
            if (_attempt != attempt) { timer.Stop(); return; }
            var now = Environment.TickCount64;
            var foreground = QuickSearchWindowNative.GetForegroundWindow();
            var canContinue = CanContinueForegroundAttempt(hwnd, _window.IsVisible, _window.IsEnabled, origin, foreground);
            if (!attempt.Tick(now, canContinue, () =>
            {
                if (QuickSearchWindowNative.GetForegroundWindow() != hwnd)
                {
                    QuickSearchWindowNative.SetForegroundWindow(hwnd);
                    _window.Activate();
                }
                if (QuickSearchWindowNative.GetForegroundWindow() != hwnd)
                {
                    // AllowSetForegroundWindow from the background hook process can fail silently
                    // under Windows' foreground lock; escalate through the hook only when direct
                    // activation did not take foreground.
                    switch (attempt.NextFallback(now))
                    {
                        case ForegroundFallback.AttachOnly:
                            QuickSearchWindowNative.ForceForeground(hwnd, useAltTapBypass: false);
                            break;
                        case ForegroundFallback.AltTapBypass:
                            QuickSearchWindowNative.ForceForeground(hwnd, useAltTapBypass: true);
                            break;
                    }
                    return false;
                }
                if (!_window.IsActive) _window.Activate();
                _window.TxtSearch.Focus();
                System.Windows.Input.Keyboard.Focus(_window.TxtSearch);
                return _window.IsActive && _window.TxtSearch.IsKeyboardFocused
                    && QuickSearchWindowNative.GetForegroundWindow() == hwnd;
            })) return;

            timer.Stop();
            if (_attempt != attempt) return;
            if (!attempt.Succeeded && _window.IsVisible)
            {
                var finalForeground = QuickSearchWindowNative.GetForegroundWindow();
                Lertaro.Core.Logger.Log(
                    $"[SearchActivation] Search box did not acquire keyboard focus; cancelling summon. (hwnd=0x{hwnd.ToInt64():X}, fg=0x{finalForeground.ToInt64():X}, origin=0x{origin.ToInt64():X}, isActive={_window.IsActive}, isFocused={_window.TxtSearch.IsKeyboardFocused}, fallback={attempt.LastFallback})",
                    Lertaro.Core.LogLevel.Warn);
                _window.HideWindowNoRestore();
            }
        }

        timer.Tick += (_, _) => Tick();
        Tick(); // Already-foreground windows must not wait for the first timer tick.
        if (!attempt.IsCompleted) timer.Start();
    }

    // The retry's terminal state is shared by success, timeout, hide and resummon. Test it without
    // taking desktop focus in CI: a cancelled timer callback must never run activation again.
    internal sealed class FocusAttempt(long deadline, Action<bool> complete, long altBypassAt = long.MaxValue)
    {
        internal bool IsCompleted { get; private set; }
        internal bool Succeeded { get; private set; }
        internal ForegroundFallback LastFallback { get; private set; }

        internal ForegroundFallback NextFallback(long now)
        {
            if (IsCompleted) return ForegroundFallback.None;
            if (LastFallback == ForegroundFallback.None)
            {
                LastFallback = ForegroundFallback.AttachOnly;
                return ForegroundFallback.AttachOnly;
            }
            if (LastFallback == ForegroundFallback.AttachOnly && now >= altBypassAt)
            {
                LastFallback = ForegroundFallback.AltTapBypass;
                return ForegroundFallback.AltTapBypass;
            }
            return ForegroundFallback.None;
        }

        internal bool Tick(long now, bool canContinue, Func<bool> focus)
        {
            if (IsCompleted) return true;
            if (!canContinue || now >= deadline) { Cancel(); return true; }
            if (!focus()) return IsCompleted;
            // Activation can pump messages and reenter hide/resummon before Focus returns.
            if (IsCompleted) return true;
            IsCompleted = Succeeded = true;
            complete(true);
            return true;
        }
        internal void Cancel()
        {
            if (IsCompleted) return;
            IsCompleted = true;
            complete(false);
        }
    }
}
