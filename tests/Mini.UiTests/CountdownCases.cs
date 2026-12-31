using System;
using UxtuMini;

internal static class CountdownCases
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool success, string description)
        {
            if (!success) throw new InvalidOperationException(description);
            checks++;
        }

        // Both early exits complete synchronously before creating any window.
        var reasons = new List<string?>();
        Check(SignInCountdown.RunAsync("80 °C", new CancellationToken(true), false, reasons.Add)
            is { IsCompletedSuccessfully: true, Result: false } && reasons is [not null],
            "A cancelled request reports exactly one reason");
        Check(SignInCountdown.RunAsync("", CancellationToken.None, true, reasons.Add)
            is { IsCompletedSuccessfully: true, Result: false } && reasons is [not null, not null] &&
            reasons[0] != reasons[1], "Missing targets are distinct from a cancelled request");

        // Exercise only the clock. No WPF window, hooks, user input, or real waiting.
        static SignInCountdown.CountdownClock Advance(int durationMs, int firstFrame = 1200)
        {
            var clock = new SignInCountdown.CountdownClock();
            for (int ms = 0; ms < durationMs; ms += 100)
                if (clock.Sample(firstFrame + ms, true, false).HasValue)
                    throw new InvalidOperationException("The sign-in decision arrived too early.");
            return clock;
        }

        Check(Advance(10000, 300_000).Sample(310_000, true, false) == true,
            "Five minutes at Welcome cannot shorten the visible countdown");

        var automatic = Advance(10000);
        Check(!automatic.Due(11199) && automatic.Due(11200), "Recheck the interactive session at expiry");
        Check(automatic.Sample(11199, true, false) == null && automatic.RemainingMs == 1, "Ten full visible seconds");
        Check(automatic.Sample(11200, true, false) == true, "AMD and Intel both complete without a click");
        Check(Advance(10000, 4800).Sample(14800, true, false) == true, "Pre-render waiting cannot shorten the countdown");
        var lastShift = Advance(10000);
        Check(lastShift.Sample(11200, true, true) == false && lastShift.SkipReason == null,
            "Shift wins on the last tick without a warning");
        var covered = Advance(10000);
        Check(covered.Sample(11200, false, false) == false && covered.SkipReason?.Contains("visible") == true,
            "Losing visibility explains the automatic skip");
        var stalled = Advance(9500);
        Check(stalled.Sample(11200, true, false) == false && stalled.SkipReason?.Contains("interrupted") == true &&
            stalled.SkipReason != covered.SkipReason, "A stalled dispatcher has a distinct warning");
        Check(Advance(1000).Sample(1900, true, false) == false, "Non-monotonic time fails closed");

        var tap = Advance(1000);
        Check(tap.Sample(2200, true, true) == null && tap.Sample(2300, true, false) == null &&
            tap.Sample(2400, true, true) == null && tap.Sample(2500, true, false) == null,
            "Typing capital letters does not cancel the countdown");
        var hold = Advance(1000);
        Check(hold.Sample(2200, true, true) == null && hold.Sample(2700, true, true) == null &&
            hold.Sample(3200, true, true) == false && hold.Sample(3300, true, false) == false && hold.SkipReason == null,
            "Hold Shift for one second to cancel without a warning");
        var interrupted = Advance(3000);
        Check(interrupted.Sample(4200, false, false) == false && interrupted.Sample(11200, true, true) == false &&
            interrupted.SkipReason == covered.SkipReason, "A late Shift cannot hide the earlier visibility failure");

        // The quiet path samples simulated input and a virtual clock. Its last
        // desktop check must run even between regular one-second session checks.
        bool Quiet(string scenario, out int ms)
        {
            using var cancel = new CancellationTokenSource();
            int now = 0;
            reasons.Clear();
            var decision = SignInCountdown.WaitForShiftAsync(cancel.Token, reasons.Add, () => now,
                checkSession => scenario switch
                {
                    "desktop" => now < 300,
                    "locked" => !checkSession || now < 10_000,
                    "error" => throw new InvalidOperationException("Simulated desktop failure"),
                    _ => true
                },
                () => scenario switch
                {
                    "hold" => now >= 100,
                    "tap" => now == 100,
                    "expiry" => now >= 10_000,
                    _ => false
                },
                token =>
                {
                    now += scenario switch { "stall" => 501, "locked" => 120, _ => 100 };
                    if (scenario == "cancel") cancel.Cancel();
                    return token.IsCancellationRequested ? Task.FromCanceled(token) : Task.CompletedTask;
                });
            if (!decision.IsCompleted) throw new InvalidOperationException("The virtual clock should finish synchronously.");
            ms = now;
            return decision.Result;
        }

        Check(Quiet("tap", out int ms) && ms == 10_000 && reasons.Count == 0,
            "Hiding the reminder keeps the full ten seconds and ignores a Shift tap");
        Check(!Quiet("hold", out ms) && ms == 1100 && reasons is [null],
            "One second of Shift skips without a reminder or a warning");
        Check(!Quiet("expiry", out ms) && ms == 10_000 && reasons is [null],
            "Shift at expiry vetoes a quiet reapply");
        Check(!Quiet("desktop", out ms) && ms == 300 && reasons is [not null] &&
            !Quiet("locked", out ms) && ms == 10_080 && reasons is [not null],
            "Quiet countdown checks desktop every tick and session at expiry");
        foreach (string failure in new[] { "cancel", "stall", "error" })
            Check(!Quiet(failure, out ms) && ms < 1000 && reasons is [not null],
                $"Quiet countdown stops with one explanation on {failure}");
        return checks;
    }
}
