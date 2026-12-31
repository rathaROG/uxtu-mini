using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace UxtuMini;

internal partial class SignInCountdown : Window
{
    private readonly TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Stopwatch elapsed = new();
    private readonly DispatcherTimer timer;
    private readonly CancellationToken cancellation;
    private readonly CountdownClock clock = new();
    private nint handle;
    private bool shown, rendered, approve, sampledShift;
    private const string Cancelled = "The sign-in countdown was cancelled.";
    private const string DesktopChanged = "The Windows session or input desktop changed during the countdown.";
    private string? skipReason = "The countdown closed before it finished.";
    private long nextSessionCheck;
    private int displayedSeconds;

    // Always called on Mini's UI thread. The caller owns sign-in suppression and the final pre-write checks.
    internal static Task<bool> RunAsync(string targets, CancellationToken token, bool unverified = false) =>
        RunAsync(targets, token, unverified, null);

    // On a negative decision, null specifically means the user chose Skip or held Shift.
    internal static async Task<bool> RunAsync(string targets, CancellationToken token, bool unverified,
        Action<string?>? recordSkip)
    {
        if (token.IsCancellationRequested || string.IsNullOrWhiteSpace(targets))
        {
            recordSkip?.Invoke(token.IsCancellationRequested ? Cancelled : "No sign-in settings were selected.");
            return false;
        }
        SignInCountdown? prompt = null;
        bool apply;
        try
        {
            if (Application.Current is { } app && app.Dispatcher.CheckAccess() && !app.Dispatcher.HasShutdownStarted &&
                Environment.UserInteractive)
            {
                prompt = new SignInCountdown(targets, token, unverified);
                prompt.Check();
                if (!prompt.completion.Task.IsCompleted) prompt.timer.Start();
                apply = await prompt.completion.Task;
            }
            else apply = false;
        }
        catch (Exception ex)
        {
            Trace.WriteLine(ex.Message);
            prompt?.Finish(false, "Mini could not show the sign-in countdown.");
            apply = false;
        }
        if (!apply) recordSkip?.Invoke(prompt == null ? "Mini could not start the sign-in countdown." : prompt.skipReason);
        return apply;
    }

    // With the reminder off, leave the same ten seconds to hold Shift without
    // creating a window. The input desktop must remain active throughout.
    internal static Task<bool> WaitForShiftAsync(CancellationToken token, Action<string?> recordSkip)
    {
        var elapsed = Stopwatch.StartNew();
        return WaitForShiftAsync(token, recordSkip, () => elapsed.ElapsedMilliseconds,
            checkSession => Application.Current is { } app && app.Dispatcher.CheckAccess() &&
                !app.Dispatcher.HasShutdownStarted && Environment.UserInteractive && HasInputDesktop() &&
                (!checkSession || SessionUnlocked() && HasInputDesktop()),
            static () => GetAsyncKeyState(0x10) < 0, static cancellation => Task.Delay(20, cancellation));
    }

    internal static async Task<bool> WaitForShiftAsync(CancellationToken token, Action<string?> recordSkip,
        Func<long> milliseconds, Func<bool, bool> desktopReady, Func<bool> shiftDown, Func<CancellationToken, Task> nextTick)
    {
        var clock = new CountdownClock();
        long nextSessionCheck = 0;
        string? reason = Cancelled;
        try
        {
            while (!token.IsCancellationRequested)
            {
                long now = milliseconds();
                bool checkSession = now >= nextSessionCheck || clock.Due(now);
                if (!desktopReady(checkSession)) { reason = DesktopChanged; break; }
                if (checkSession)
                {
                    now = milliseconds();
                    nextSessionCheck = now + 1000;
                }
                if (clock.Sample(now, true, shiftDown()) is bool apply)
                {
                    if (token.IsCancellationRequested) break;
                    if (apply) return true;
                    reason = clock.SkipReason == null ? null : "The ten-second wait for Shift was interrupted.";
                    break;
                }
                await nextTick(token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Trace.WriteLine(ex.Message);
            reason = "Mini could not verify the sign-in countdown.";
        }
        recordSkip(reason);
        return false;
    }

    private SignInCountdown(string targets, CancellationToken token, bool unverified)
    {
        InitializeComponent();
        cancellation = token;
        Targets.Text = targets;
        AmdNotice.Visibility = unverified ? Visibility.Visible : Visibility.Collapsed;
        UpdateClock();

        timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) => Check();
        ContentRendered += (_, _) => rendered = true;
        Closed += (_, _) =>
        {
            timer.Stop();
            Dispatcher.ShutdownStarted -= Shutdown;
            completion.TrySetResult(approve && !token.IsCancellationRequested && !Dispatcher.HasShutdownStarted);
        };
        Dispatcher.ShutdownStarted += Shutdown;
    }

    private bool Position()
    {
        Rect work = SystemParameters.WorkArea;
        const int margin = 16;
        Width = Math.Min(576, work.Width - 2 * margin);
        if (Width < 360) return false;
        Body.Measure(new Size(Width, double.PositiveInfinity));
        double height = Math.Ceiling(Body.DesiredSize.Height);
        if (height + 2 * margin > work.Height) return false;
        // Avoid the usual Windows notification corner during sign-in.
        Left = work.Left + (work.Width - Width) / 2;
        Top = work.Top + margin;
        return true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        handle = new WindowInteropHelper(this).Handle;
        const int extended = -20, styles = 0x08000000 | 0x80; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
        SetWindowLongW(handle, extended, GetWindowLongW(handle, extended) | styles);
        if ((GetWindowLongW(handle, extended) & styles) != styles)
            throw new InvalidOperationException("The sign-in prompt could not be shown without activation.");
        HwndSource.FromHwnd(handle).AddHook(PreventActivation);
    }

    private static nint PreventActivation(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x0021) return 0; // WM_MOUSEACTIVATE
        handled = true;
        return 3; // MA_NOACTIVATE still delivers the button press.
    }

    private void SkipClick(object sender, RoutedEventArgs e) => Finish(false, null);
    private void Shutdown(object? sender, EventArgs e) => Finish(false, Cancelled);

    private void Check()
    {
        if (completion.Task.IsCompleted) return;
        try
        {
            if (cancellation.IsCancellationRequested || Dispatcher.HasShutdownStarted)
            {
                Finish(false, Cancelled);
                return;
            }
            if (!shown)
            {
                // The initial desktop wait is complete. A subsequent lock or
                // desktop switch cancels this attempt instead of restarting it.
                if (!DesktopReady()) { Finish(false, DesktopChanged); return; }
                if (!Position()) { Finish(false, "The countdown did not fit on the screen."); return; }
                if (cancellation.IsCancellationRequested) { Finish(false, Cancelled); return; }
                shown = true;
                elapsed.Start(); // Render deadline only. Visible time starts at the first exposed frame.
                Show();
                return;
            }
            if (!HasInputDesktop()) { Finish(false, DesktopChanged); return; }
            if (!rendered)
            {
                if (elapsed.ElapsedMilliseconds > 5000) Finish(false, "The countdown did not appear within five seconds.");
                return;
            }

            // The input desktop can change during UAC or lock. Also reject disconnected sessions.
            long now = elapsed.ElapsedMilliseconds;
            if (now >= nextSessionCheck || clock.Due(now))
            {
                if (!SessionUnlocked() || !HasInputDesktop()) { Finish(false, DesktopChanged); return; }
                now = elapsed.ElapsedMilliseconds;
                nextSessionCheck = now + 1000;
            }

            // Account for wrapping and DPI differences between pre-measure and the actual window.
            if (!sampledShift)
            {
                var area = SystemParameters.WorkArea;
                Left = area.Left + (area.Width - ActualWidth) / 2;
                Top = area.Top + 16;
            }
            bool available = IsVisible && IsEnabled && !IsActive && WindowState == WindowState.Normal && Topmost &&
                SystemParameters.WorkArea.Contains(new Rect(Left, Top, ActualWidth, ActualHeight)) &&
                Exposed(Seconds) && Exposed(Targets) && Exposed(SkipButton) &&
                (AmdNotice.Visibility == Visibility.Collapsed || Exposed(AmdNotice));
            // Ignore incidental Shift taps while typing. A held key still vetoes
            // the final tick, even when pressed just before the deadline.
            bool shift = GetAsyncKeyState(0x10) < 0;
            // Start the ten seconds only after confirming the first rendered position and Skip hit target.
            if (!sampledShift) now = elapsed.ElapsedMilliseconds;
            sampledShift = true;
            bool? result = clock.Sample(now, available, shift);
            if (result.HasValue) { Finish(result.Value, clock.SkipReason); return; }
            UpdateClock();
        }
        catch (Exception ex)
        {
            Trace.WriteLine(ex.Message);
            Finish(false, "Mini could not verify the sign-in countdown.");
        }
    }

    private bool Exposed(FrameworkElement element)
    {
        if (!element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0) return false;
        var point = element.PointToScreen(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
        return WindowFromPoint(new ScreenPoint { X = (int)point.X, Y = (int)point.Y }) == handle;
    }

    private void UpdateClock()
    {
        int seconds = (int)Math.Ceiling(clock.RemainingMs / 1000d);
        if (seconds == displayedSeconds) return;
        displayedSeconds = seconds;
        Seconds.Text = $"{seconds} s";
        // Stroke lengths are measured in units of the three-pixel pen.
        Arc.StrokeDashArray = new DoubleCollection { Math.PI * 17 * seconds / CountdownClock.DurationSeconds, 54 };
    }

    private void Finish(bool apply, string? reason)
    {
        if (completion.Task.IsCompleted) return;
        approve = apply;
        // A cancellation can still veto an approval while the window closes.
        skipReason = apply ? Cancelled : reason;
        try { Close(); }
        catch (Exception ex)
        {
            Trace.WriteLine(ex.Message);
            timer.Stop();
            Dispatcher.ShutdownStarted -= Shutdown;
            completion.TrySetResult(false);
        }
    }

    // An unresponsive dispatcher or a sleep interval cannot count as visible time.
    internal sealed class CountdownClock
    {
        internal const int DurationSeconds = 10;
        private long first = -1, last, shiftSince = -1;
        private bool? decision;
        internal string? SkipReason { get; private set; }
        internal long RemainingMs { get; private set; } = DurationSeconds * 1000L;


        internal bool Due(long nowMs) => first >= 0 && nowMs - first >= DurationSeconds * 1000L;

        internal bool? Sample(long nowMs, bool visible, bool shift)
        {
            if (decision.HasValue) return decision;
            if (!visible || nowMs < last || (first >= 0 && nowMs - last > 500))
            {
                SkipReason = !visible ? "The countdown was covered or no longer fully visible."
                    : "The countdown was interrupted and could not confirm ten visible seconds.";
                return decision = false;
            }
            if (!shift) shiftSince = -1;
            else
            {
                if (shiftSince < 0) shiftSince = nowMs;
                if (nowMs - shiftSince >= 1000 || Due(nowMs)) return decision = false;
            }
            if (first < 0) first = nowMs;
            last = nowMs;
            RemainingMs = Math.Max(0, DurationSeconds * 1000L - (nowMs - first));
            if (RemainingMs == 0) return decision = true;
            return null;
        }
    }

    internal static bool DesktopReady() => HasInputDesktop() && SessionUnlocked();

    private static bool HasInputDesktop() =>
        GetUserObjectInformationW(GetThreadDesktop(GetCurrentThreadId()), 6 /* UOI_IO */,
            out int receivingInput, sizeof(int), out _) && receivingInput != 0;

    private static bool SessionUnlocked()
    {
        const int currentSession = -1, sessionInfoEx = 25;
        if (!WTSQuerySessionInformationW(0, currentSession, sessionInfoEx, out var buffer, out int bytes)) return false;
        try
        {
            // In WTSINFOEXW on x64, the level 1 union starts at offset 8, after Level and padding.
            return buffer != 0 && bytes >= 20 && Marshal.ReadInt32(buffer) == 1 &&
                   Marshal.ReadInt32(buffer, 12) == 0 &&  // WTSActive
                   Marshal.ReadInt32(buffer, 16) == 1;    // WTS_SESSIONSTATE_UNLOCK
        }
        finally { WTSFreeMemory(buffer); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct ScreenPoint { public int X, Y; }
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint threadId);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetUserObjectInformationW(nint desktop, int index, out int data, int bytes, out int needed);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern int SetWindowLongW(nint hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(ScreenPoint point);
    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern bool WTSQuerySessionInformationW(nint server, int session, int infoClass, out nint buffer, out int size);
    [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(nint buffer);
}
