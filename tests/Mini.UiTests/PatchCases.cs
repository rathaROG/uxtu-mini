using Microsoft.Win32;
using System.Windows;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Core.Amd;
using UxtuMini.Platform;

internal static class PatchCases
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            count++;
        }

        string marker = Guid.NewGuid().ToString("N");
        string user = "fixture";
        var first = new SignInEvidence("first", "a", true, null);
        var second = new SignInEvidence("second", "b", true, "first");
        var third = new SignInEvidence("third", "c", true, "second");
        var now = first;
        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var target = new TuneRequest(83, -8);
        var j = new SessionJournal(null, () => marker, () => user) { Evidence = () => now };
        int writes = 0;
        using var device = AmdAdapter.Simulate(cpu, _ =>
        {
            Check(j.ApprovedFor(cpu) == null, "Pending manual writes must be disarmed");
            writes++;
            return 1;
        });
        var session = new TuningSession(device, cpu, j, () => null);
        void Apply(TuneRequest request) =>
            Check(session.Execute(request).All(r => r.Status == Outcome.Accepted), "Fixture must accept the request");
        void Boot(SignInEvidence evidence)
        {
            marker = Guid.NewGuid().ToString("N");
            now = evidence;
            Check(j.BlockReason() == null, "Fixture reboot should release the restart interlock");
        }

        Apply(target);
        var full = SignInPlan.Approve(j, cpu, target, device.Probe(), first, "A");
        foreach (var request in new[] { target, new(83), new(Core: -8) })
        {
            Apply(request);
            Check(j.ApprovedFor(cpu) == full && j.SavedFor(cpu) == target,
                "Exact replay and approved subsets keep only the original consent");
        }
        int before = writes;
        int guard = 0;
        var refusal = session.Execute(new(80), () => ++guard == 1);
        Check(writes == before && SignInPlan.NothingSent(refusal) && j.ApprovedFor(cpu) == full &&
            j.LastFor(cpu) == target && j.SavedFor(cpu) == target, "Post-Begin cancellation leaves both consent and history alone");
        Check(!full.CoversManual(null) && !full.CoversManual(new(Core: 0)) && !full.CoversManual(new(80)) &&
            !full.CoversManual(new(Cache: -8)), "Restore, zero and unapproved domains are never a manual replay");
        Apply(new(82));
        Check(j.ApprovedFor(cpu) == null, "A changed limit revokes consent");
        Apply(target);
        SignInPlan.Approve(j, cpu, new(83), device.Probe(), first, "A");
        Apply(target);
        Check(j.ApprovedFor(cpu) == null, "An unapproved domain cannot piggyback on approved temperature");
        SignInPlan.Approve(j, cpu, target, device.Probe(), first, "A");
        j.ManualBios = "B";
        Apply(target);
        Check(j.ApprovedFor(cpu) == null, "Never retain approval across a firmware change");
        j.ManualBios = "A";

        foreach (var outcome in new[] { Outcome.Failed, Outcome.Unknown, Outcome.NotSent })
        {
            SignInPlan.Approve(j, cpu, target, device.Probe(), now, "A");
            j.Begin(cpu, target);
            j.Complete(outcome == Outcome.Unknown, [new("Tctl", Outcome.Accepted, "ok"),
                new("cHTC", outcome, "stopped"), new("Curve", Outcome.Skipped, "stopped", VoltageDomain.Core)]);
            Check(j.ApprovedFor(cpu) == null, "Incomplete replay cannot keep consent");
            if (outcome == Outcome.Unknown)
            {
                Check(j.BlockReason() != null, "Uncertain replay keeps restart protection");
                Boot(second);
                j.CheckShutdown(cpu, () => now);
            }
            Apply(target);
        }

        // Real UI state, simulated driver refusal after the journal is Pending.
        var plan = SignInPlan.Approve(j, cpu, target, device.Probe(), now, "A");
        var services = new SignInServices(() => now, () => true, () => new("A", "test", "test"),
            (_, _, _) => Task.FromResult(true));
        var window = new MainWindow(new Preferences(), false, cpu, new Refusing(device.Probe()),
            simulatedJournal: j, simulatedSignIn: services);
        window.SignIn.IsChecked = true;
        window.RefreshAsync().GetAwaiter().GetResult();
        ((DraftField)window.ThermalRow.DataContext).Text = "81";
        window.ApplyDraftAsync().GetAwaiter().GetResult();
        window.Surface.Measure(new Size(window.Width, window.Height));
        window.Surface.Arrange(new Rect(0, 0, window.Width, window.Height));
        window.Surface.UpdateLayout();
        Check(window.ReapplyTemperature.IsChecked == true && window.ReapplyVoltage.IsChecked == true &&
            j.ApprovedFor(cpu) == plan && ((DraftField)window.ThermalRow.DataContext).Text == "81" &&
            window.ThermalRow.Number.Text == "81" && window.DiscardButton.IsEnabled &&
            window.ThermalRow.ResultBadge.Visibility == Visibility.Visible && window.ThermalRow.BadgeText.Text == "Not sent",
            "Manual NotSent refreshes the actual approval and retains the unsent edit");
        window.Close();

        // Simulate transient scheduler/diagnostic failures before countdown.
        foreach (bool scheduler in new[] { true, false })
        {
            now = first;
            j = new(null, () => marker, () => user) { Evidence = () => now };
            session = new(device, cpu, j, () => null);
            Apply(target);
            plan = SignInPlan.Approve(j, cpu, target, device.Probe(), now, "A");
            Boot(second);
            int prompts = 0;
            var failure = services with
            {
                TaskEnabled = () => scheduler ? throw new TimeoutException("scheduler busy") : true,
                Diagnostics = () => scheduler ? new("A", "test", "test") : throw new TimeoutException("diagnostics busy"),
                Countdown = (_, _, _, _) => { prompts++; return Task.FromResult(true); }
            };
            bool reservedBeforeProbe = false;
            window = new MainWindow(new Preferences { StartInTray = scheduler }, true, cpu,
                AmdAdapter.Simulate(cpu, _ => throw new InvalidOperationException("Unexpected request")),
                () =>
                {
                    reservedBeforeProbe = j.ApprovedFor(cpu)?.Boot == second.Boot;
                    throw new TimeoutException("sensor busy");
                }, simulatedJournal: j, simulatedSignIn: failure);
            window.RunSignInAsync(loadControls: !scheduler).GetAwaiter().GetResult();
            if (!scheduler) Check(reservedBeforeProbe && window.ReapplyVoltage.IsChecked == true,
                "A visible sign-in reserves the logon before waiting for sensors and loads approval after probe failure");
            Check(prompts == 0 && window.StartupNotice.Text.Contains("busy") && j.ApprovedFor(cpu)?.Boot == second.Boot &&
                SignInPlan.Claim(j, cpu, now, "A", true) == null, "Transient failure consumes this logon without prompting");
            window.Close();
            Boot(third);
            Check(SignInPlan.Claim(j, cpu, now, "A", true)?.Revision == plan.Revision,
                "Next clean sign-in is eligible after a transient fault");
        }

        // Automatic sign-in, wake and Apply saved sequence from the AMD review.
        Boot(new("fourth", "d", true, now.Boot));
        before = writes;
        window = new MainWindow(new Preferences { StartInTray = true }, true, cpu,
            AmdAdapter.Simulate(cpu, _ => { writes++; return 1; }), simulatedJournal: j, simulatedSignIn: services);
        window.RunSignInAsync().GetAwaiter().GetResult();
        Check(writes == before + 3 && !window.ApplyButton.IsEnabled && j.ApprovedFor(cpu)?.Boot == now.Boot,
            "Successful AMD sign-in sent both domains once");
        window.HandlePowerChangeAsync(PowerModes.Suspend).GetAwaiter().GetResult();
        window.HandlePowerChangeAsync(PowerModes.Resume).GetAwaiter().GetResult();
        Check(writes == before + 3 && window.ApplyButton.IsEnabled && j.ApprovedFor(cpu)?.Revision == plan.Revision,
            "Waking after Mini applies settings at sign-in performs no automatic dispatch");
        window.ApplyDraftAsync().GetAwaiter().GetResult();
        Check(writes == before + 6 && j.ApprovedFor(cpu)?.Revision == plan.Revision &&
            window.ReapplyTemperature.IsChecked == true && window.ReapplyVoltage.IsChecked == true,
            "Post-wake Apply saved leaves both approvals intact");
        window.Close();

        foreach (var why in new string?[] { null, "Another window covered the countdown." })
        {
            Boot(new(now.Boot + "-next", "test", true, now.Boot));
            var skip = services with
            {
                Countdown = (_, _, _, reason) => { reason(why); return Task.FromResult(false); }
            };
            window = new MainWindow(new Preferences { StartInTray = true }, true, cpu,
                AmdAdapter.Simulate(cpu, _ => { writes++; return 1; }),
                simulatedJournal: j, simulatedSignIn: skip);
            window.RunSignInAsync().GetAwaiter().GetResult();
            Check(window.StartupNotice.Text.Contains(why ?? "You skipped") && writes == before + 6 &&
                j.ApprovedFor(cpu)?.Boot == now.Boot, "Skip and automatic cancellation have distinct feedback");
            window.Close();
        }

        // If a temperature command times out before voltage, its explicit
        // Skipped result rules out an interrupted curve dispatch.
        j.Begin(cpu, new(80, -12));
        j.Complete(true, [new("Tctl", Outcome.Unknown, "timeout"),
            new("Curve", Outcome.Skipped, "stopped", VoltageDomain.Core)]);
        Boot(new("after-timeout", "test", true, now.Boot));
        j.CheckShutdown(cpu, () => now);
        Check(j.InterruptedVoltage(cpu) == null && !j.VoltageNeedsReview(cpu),
            "An explicitly skipped curve isn't blamed for an unknown thermal result");

        var intel = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        OperationResult core = new("Core", Outcome.Verified, "ok", VoltageDomain.Core);
        OperationResult cache = new("Cache", Outcome.Verified, "ok", VoltageDomain.Cache);
        now = first;
        j = new(null, () => marker, () => user) { Evidence = () => now };
        j.Begin(intel, new(Core: -80));
        j.Complete(false, [core]);
        Boot(second);
        j.CheckShutdown(intel, () => now);
        j.Begin(intel, new(Cache: -40));
        j.Complete(false, [cache]);
        Boot(third with { Clean = false });
        j.CheckShutdown(intel, () => now);
        Check(!j.ReviewFor(intel, VoltageDomain.Core) && j.ReviewFor(intel, VoltageDomain.Cache),
            "An unrelated later crash cannot taint an earlier cleanly ended Core request");
        j.Begin(intel, new(Core: -150));
        Check(j.BlockReason() != null, "Power loss during Apply requires a Windows restart");
        Boot(new("fourth", "d", false, "third"));
        j.CheckShutdown(intel, () => now);
        Check(j.InterruptedVoltage(intel) == new TuneRequest(Core: -150) && j.SavedFor(intel)?.Core == -80 &&
            j.ReviewFor(intel, VoltageDomain.Core) && j.ReviewFor(intel, VoltageDomain.Cache),
            "Show the attempted offset separately from the prior successful value");
        j.Begin(intel, new(80));
        j.Complete(false, [new("Limit", Outcome.Verified, "ok")]);
        Check(j.InterruptedVoltage(intel)?.Core == -150, "Temperature cannot erase a failed voltage attempt");
        j.Begin(intel, new(Core: -20));
        j.Complete(false, [core]);
        Check(j.InterruptedVoltage(intel) == null && !j.ReviewFor(intel, VoltageDomain.Core) &&
            j.ReviewFor(intel, VoltageDomain.Cache), "Retest clears only the explicitly tested domain");

        now = first;
        j = new(null, () => marker, () => user) { Evidence = () => now };
        j.Begin(intel, new(Core: -150));
        Boot(second);
        j.CheckShutdown(intel, () => now);
        Check(j.InterruptedVoltage(intel)?.Core == -150 && j.VoltageNeedsReview(intel) && j.SavedFor(intel)?.Core == null,
            "Unfinished first request is visible even without any earlier saved value");

        now = first;
        j = new(null, () => marker, () => user) { Evidence = () => now };
        j.Begin(intel, new(Core: -80));
        j.Complete(false, [core]);
        Boot(third);
        j.CheckShutdown(intel, () => now);
        Check(j.VoltageNeedsReview(intel), "A recent clean boot does not prove an unobserved earlier boot ended cleanly");
        now = first;
        j = new(null, () => marker, () => user) { Evidence = () => now };
        j.Begin(intel, new(Core: -80));
        j.Complete(false, [core]);
        Boot(first);
        j.CheckShutdown(intel, () => now);
        Check(j.VoltageNeedsReview(intel), "A stale event ID cannot conceal a changed kernel boot marker");
        user = "other";
        Check(!j.VoltageNeedsReview(intel) && j.SavedFor(intel) == null, "No cross-account recovery data");
        return count;
    }

    private sealed class Refusing(Capabilities caps) : ICpuAdapter
    {
        public Capabilities Probe() => caps;
        public IReadOnlyList<OperationResult> Apply(TuneRequest request) =>
            [new("CPU", Outcome.NotSent, "busy"), new("Curve", Outcome.Skipped, "stopped", VoltageDomain.Core)];
        public bool CanRestore => false;
        public IReadOnlyList<OperationResult> Restore() => throw new InvalidOperationException();
        public void Invalidate() { }
        public void Dispose() { }
    }
}
