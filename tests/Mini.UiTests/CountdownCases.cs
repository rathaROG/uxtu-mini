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
            "Five minutes at Welcome cannot shorten the countdown");

        var automatic = Advance(10000);
        Check(automatic.Sample(11199, true, false) == null && automatic.RemainingMs == 1, "Ten full seconds");
        Check(automatic.Sample(11200, true, false) == true, "AMD and Intel both complete without a click");
        Check(Advance(10000, 4800).Sample(14800, true, false) == true, "Pre-render waiting cannot shorten the countdown");
        var lastShift = Advance(10000);
        Check(lastShift.Sample(11200, true, true) == false, "Shift wins on the last tick");
        var locked = Advance(10000);
        Check(locked.Sample(11200, false, false) == null && locked.Sample(311200, true, false) == null &&
            locked.RemainingMs == 100 && locked.Sample(311300, true, false) == true,
            "A lock on the final tick pauses the clock until the desktop is available again");
        var stalled = Advance(9500);
        Check(stalled.Sample(12600, true, false) == null && stalled.RemainingMs == 500,
            "A two-second stall consumes at most one small step");
        for (int tick = 12700; tick < 13100; tick += 100)
            Check(stalled.Sample(tick, true, false) == null, "A late tick cannot force early approval");
        Check(stalled.Sample(13100, true, false) == true, "The countdown still finishes after a stall");

        var tap = Advance(1000);
        Check(tap.Sample(2200, true, true) == null && tap.Sample(2300, true, false) == null &&
            tap.Sample(2400, true, true) == null && tap.Sample(2500, true, false) == null,
            "Typing capital letters does not cancel the countdown");
        var hold = Advance(1000);
        Check(hold.Sample(2200, true, true) == null && hold.Sample(2700, true, true) == null &&
            hold.Sample(3200, true, true) == false && hold.Sample(3300, true, false) == false,
            "Hold Shift for one second to skip");
        var interrupted = Advance(3000);
        Check(interrupted.Sample(4200, true, true) == null && interrupted.Sample(4300, false, false) == null &&
            interrupted.Sample(11200, true, true) == null && interrupted.Sample(12200, true, true) == false,
            "A held Shift must be sampled afresh after unlock");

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
                    "desktop" => now < 300 || now >= 1200,
                    "locked" => !checkSession || now < 10_100 || now >= 10_700,
                    "exit locked" => false,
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
                    now += (scenario, now) switch
                    {
                        ("stall", 500) => 2000, ("locked", 500) => 200, _ => 100
                    };
                    if (scenario is "cancel" or "exit locked") cancel.Cancel();
                    if (now > 20_000) throw new InvalidOperationException("The countdown never resumed.");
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
        Check(Quiet("desktop", out ms) && ms == 11_000 && reasons.Count == 0,
            "A secure desktop pauses the quiet countdown");
        Check(Quiet("locked", out ms) && ms == 10_800 && reasons.Count == 0,
            "Check the session at expiry, then resume after unlock");
        Check(Quiet("stall", out ms) && ms == 11_900 && reasons.Count == 0,
            "A stalled dispatcher extends the quiet countdown");
        foreach (string failure in new[] { "cancel", "exit locked", "error" })
            Check(!Quiet(failure, out ms) && ms < 1000 && reasons is [not null],
                $"Quiet countdown stops with one explanation on {failure}");
        return checks;
    }
}
