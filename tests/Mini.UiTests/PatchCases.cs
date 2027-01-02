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
        var first = "a";
        var second = "b";
        var third = "c";
        var now = first;
        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var target = new TuneRequest(83, -8);
        var j = new SessionJournal(null, () => marker, () => user);
        int writes = 0;
        using var device = AmdAdapter.Simulate(cpu, _ =>
        {
            Check(!j.CanReapply(cpu), "A pending manual write blocks reapplication");
            writes++;
            return 1;
        });
        var session = new TuningSession(device, cpu, j, () => null);
        void Apply(TuneRequest request) =>
            Check(session.Execute(request).All(r => r.Status == Outcome.Accepted), "Fixture must accept the request");
        void Boot(string logon)
        {
            marker = Guid.NewGuid().ToString("N");
            now = logon;
            Check(j.BlockReason() == null, "Fixture reboot should release the restart interlock");
        }

        Apply(target);
        var full = SignInPlan.Approve(j, cpu, target, device.Probe(), first);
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
        Apply(new(82));
        Check(j.ApprovedFor(cpu)?.Targets == new TuneRequest(82, -8), "A new limit updates only temperature");
        Apply(target);
        SignInPlan.Approve(j, cpu, new(83), device.Probe(), first);
        Apply(target);
        Check(j.ApprovedFor(cpu)?.Targets == new TuneRequest(83), "A manual voltage change never selects voltage");

        foreach (var outcome in new[] { Outcome.Failed, Outcome.Unknown, Outcome.NotSent })
        {
            SignInPlan.Approve(j, cpu, target, device.Probe(), now);
            j.Begin(cpu, target);
            j.Complete(outcome == Outcome.Unknown, [new("Tctl", Outcome.Accepted, "ok"),
                new("cHTC", outcome, "stopped"), new("Curve", Outcome.Skipped, "stopped", VoltageDomain.Core)]);
            Check(j.SavedFor(cpu) == target, "Incomplete replay cannot replace the last approved settings");
            if (outcome == Outcome.Unknown)
            {
                Check(j.BlockReason() != null, "Uncertain replay keeps restart protection");
                Boot(second);
                Check(j.ApprovedFor(cpu)?.Targets == target, "A new boot recovers only the original approval");
            }
            Apply(target);
        }

        // Real UI state, simulated driver refusal after the journal is Pending.
        var plan = SignInPlan.Approve(j, cpu, target, device.Probe(), now);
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
            j = new(null, () => marker, () => user);
            session = new(device, cpu, j, () => null);
            Apply(target);
            plan = SignInPlan.Approve(j, cpu, target, device.Probe(), now);
            Boot(second);
            int prompts = 0;
            var failure = services with
            {
                TaskEnabled = () => scheduler ? throw new TimeoutException("scheduler busy") : true,
                Diagnostics = () => scheduler ? new("A", "test", "test") : throw new TimeoutException("diagnostics busy"),
                Countdown = (_, _, _, _) => { prompts++; return Task.FromResult(true); }
            };
            window = new MainWindow(new Preferences { StartInTray = scheduler }, true, cpu,
                AmdAdapter.Simulate(cpu, _ => 1), simulatedJournal: j, simulatedSignIn: failure);
            window.RunSignInAsync(loadControls: !scheduler).GetAwaiter().GetResult();
            Check(prompts == 1 && j.LastFor(cpu) == target && j.ApprovedFor(cpu)?.Logon == second &&
                SignInPlan.Reserve(j, cpu, now) == null, "Scheduler and BIOS failures cannot veto a countdown");
            window.Close();
            Boot(third);
            Check(SignInPlan.Reserve(j, cpu, now)?.Revision == plan.Revision,
                "The next sign-in remains eligible");
        }

        // Automatic sign-in, wake and Apply saved sequence from the AMD review.
        Boot("d");
        before = writes;
        window = new MainWindow(new Preferences { StartInTray = true }, true, cpu,
            AmdAdapter.Simulate(cpu, _ => { writes++; return 1; }), simulatedJournal: j, simulatedSignIn: services);
        window.RunSignInAsync().GetAwaiter().GetResult();
        Check(writes == before + 3 && !window.ApplyButton.IsEnabled && j.ApprovedFor(cpu)?.Logon == now,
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

        foreach (var why in new string?[] { null, "The user changed settings." })
        {
            Boot(now + "-next");
            var skip = services with
            {
                Countdown = (_, _, _, reason) => { reason(why); return Task.FromResult(false); }
            };
            window = new MainWindow(new Preferences { StartInTray = true }, true, cpu,
                AmdAdapter.Simulate(cpu, _ => { writes++; return 1; }),
                simulatedJournal: j, simulatedSignIn: skip);
            window.RunSignInAsync().GetAwaiter().GetResult();
            Check(window.StartupNotice.Text.Contains(why ?? "You skipped") && writes == before + 6 &&
                j.ApprovedFor(cpu)?.Logon == now, "Skip and automatic cancellation have distinct feedback");
            window.Close();
        }

        user = "other";
        Check(j.ApprovedFor(cpu) == null && j.SavedFor(cpu) == null, "No cross-account recovery data");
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
