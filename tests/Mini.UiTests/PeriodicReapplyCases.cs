using System.Windows;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Core.Amd;
using UxtuMini.Platform;
using static Program;

internal static class PeriodicReapplyCases
{
    internal static void Run()
    {
        foreach (var scenario in new[] { "once", "skip", "quiet skip", "quiet", "repeat", "manual",
            "pause", "edit", "locked", "suspend", "maintenance", "changed", "driver", "failed", "error", "interval" })
            Exercise(scenario);
        IntelReadback();
    }

    // Completing a pending delay fires exactly one tick, even if a cancelled
    // timer callback was already queued on the UI thread.
    private sealed class Clock
    {
        private readonly Queue<TaskCompletionSource> pending = new();
        public readonly List<int> Delays = [];
        public Task Wait(int seconds, CancellationToken token)
        {
            Check(seconds > 0 && !token.IsCancellationRequested, "Only live, positive intervals can wait");
            Delays.Add(seconds);
            var tick = new TaskCompletionSource();
            pending.Enqueue(tick);
            return tick.Task;
        }
        public void Tick() => pending.Dequeue().SetResult();
    }

    private static void Exercise(string scenario)
    {
        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var first = new SignInEvidence("boot", "first", true, null);
        var next = first with { Logon = "next" };
        var journal = SessionJournal.Simulated();
        var target = new TuneRequest(Core: -8);
        journal.Begin(cpu, new(84, -8));
        journal.Complete(false, [new("Temperature", Outcome.Accepted, "ok"),
            new("Curve", Outcome.Accepted, "ok", VoltageDomain.Core)]);
        var calls = new List<AmdCommand>();
        var adapter = AmdAdapter.Simulate(cpu, command =>
        {
            calls.Add(command);
            return scenario == "failed" || scenario == "error" && calls.Count > 1 ? 0xFFu : 1u;
        });
        int seconds = scenario == "once" ? 0 : 5;
        SignInPlan.Approve(journal, cpu, target, adapter.Probe(), first, "A", reapplySeconds: seconds);
        bool ready = true, quiet = scenario.StartsWith("quiet");
        int prompts = 0, silent = 0;
        var clock = new Clock();
        var services = new SignInServices(() => next, () => true, () => new("A", "test", "test"),
            (summary, _, _) =>
            {
                prompts++;
                Check(seconds > 0 ? summary.Contains($"Reapply every {seconds} s") : !summary.Contains("Reapply every"),
                    "The reminder identifies recurring requests");
                return Task.FromResult(scenario != "skip");
            })
        {
            WaitForShift = (_, _) => { silent++; return Task.FromResult(scenario != "quiet skip"); },
            WaitForRepeat = clock.Wait,
            DesktopReady = () => ready
        };
        // A preferences value cannot override a protected one-shot approval.
        var prefs = new Preferences { ShowSkipReminder = !quiet, ReapplySeconds = 30 };
        DriverState driver = DriverState.Ready;
        var w = new MainWindow(prefs, scenario != "manual", cpu, adapter, () => driver,
            simulatedJournal: journal, simulatedSignIn: services);
        try
        {
            w.SignIn.IsChecked = true;
            w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
            if (scenario == "manual")
            {
                w.RefreshAsync().GetAwaiter().GetResult();
                Check(calls.Count == 0 && prompts == 0 && clock.Delays.Count == 0,
                    "Opening Mini with a recurring approval cannot start a timer");
                return;
            }
            Check(prompts == (quiet ? 0 : 1) && silent == (quiet ? 1 : 0), $"One skip window for {scenario}");
            if (scenario is "skip" or "quiet skip" or "once" or "failed")
            {
                Check(calls.Count == (scenario is "once" or "failed" ? 1 : 0) && clock.Delays.Count == 0,
                    $"No repeat after {scenario}");
                return;
            }
            Check(calls.Count == 1 && clock.Delays is [5] && prefs.ReapplySeconds == 5,
                $"Only a successful sign-in arms {scenario}");
            switch (scenario)
            {
                case "interval":
                    w.ReapplySeconds.SelectedIndex = 2;
                    Check(clock.Delays is [5, 10] && calls.Count == 1, "Changing an interval restarts the delay without writing");
                    clock.Tick();
                    Check(calls.Count == 1, "An old timer cannot run after changing the interval");
                    clock.Tick();
                    Check(calls.Count == 2 && clock.Delays is [5, 10, 10], "Repeat on the new interval");
                    w.ReapplySeconds.SelectedIndex = 0;
                    clock.Tick();
                    Check(calls.Count == 2 && clock.Delays.Count == 3 && journal.ApprovedFor(cpu)?.ReapplySeconds == 0,
                        "None cancels a pending repeat and keeps the sign-in approval");
                    return;
                case "pause":
                    w.ReapplySwitch.IsChecked = false;
                    w.ReapplySwitch.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    break;
                case "edit": ((DraftField)w.ThermalRow.DataContext).Text = "81"; break;
                case "locked": ready = false; break;
                case "suspend":
                    w.HandlePowerChangeAsync(PowerModes.Suspend).GetAwaiter().GetResult();
                    w.HandlePowerChangeAsync(PowerModes.Resume).GetAwaiter().GetResult();
                    break;
                case "maintenance": w.CloseForMaintenance(); break;
                case "changed": journal.SetApproval(cpu, null); break;
                case "driver": driver = DriverState.Inactive; break;
            }
            clock.Tick();
            if (scenario is "quiet" or "repeat")
            {
                Check(calls.Count == 2 && clock.Delays is [5, 5], "Schedule the next delay after a completed repeat");
                clock.Tick();
                Check(calls.Count == 3 && calls.All(c => c == new AmdCommand("RSMU", 0x07, 0xFFFF8)) &&
                    prompts + silent == 1 && clock.Delays is [5, 5, 5],
                    $"Repeat only the selected curve, never the saved temperature ({scenario})");
                w.Exit();
                clock.Tick();
                Check(calls.Count == 3 && clock.Delays.Count == 3, "Late timer callbacks cannot write after exit");
            }
            else Check(calls.Count == (scenario == "error" ? 2 : 1) && clock.Delays.Count == 1,
                $"Stop periodic reapply without retrying after {scenario}");
        }
        finally { if (scenario is not ("maintenance" or "quiet" or "repeat")) w.Exit(); }
    }

    private static void IntelReadback()
    {
        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        var first = new SignInEvidence("boot", "first", true, null);
        var journal = SessionJournal.Simulated();
        var device = new IntelDevice();
        var selected = new TuneRequest(Core: -21);
        journal.Begin(cpu, selected);
        journal.Complete(false, [new("Core", Outcome.Verified, "ok", VoltageDomain.Core)]);
        SignInPlan.Approve(journal, cpu, selected, device.Probe(), first, "A", reapplySeconds: 30);
        var clock = new Clock();
        var services = new SignInServices(() => first with { Logon = "next" }, () => true,
            () => new("A", "test", "test"), (_, _, _) => Task.FromResult(true)) { WaitForRepeat = clock.Wait };
        var w = new MainWindow(new Preferences(), true, cpu, device, simulatedJournal: journal, simulatedSignIn: services);
        try
        {
            w.RunSignInAsync().GetAwaiter().GetResult();
            var token = journal.ResetToken(cpu);
            clock.Tick();
            Check(device.Requests.Count == 1 && clock.Delays is [30, 30] && token == journal.ResetToken(cpu),
                "Exact Intel readback avoids another dispatch and journal write");
            device.Exact = false;
            clock.Tick();
            Check(device.Requests.SequenceEqual([selected, selected]) && clock.Delays is [30, 30, 30],
                "A rounded Intel offset requires reapplying only the approved domain");
        }
        finally { w.Exit(); }
    }

    private sealed class IntelDevice : ICpuAdapter
    {
        internal bool Exact;
        internal readonly List<TuneRequest> Requests = [];
        public Capabilities Probe() => new("Intel", new(-250, 0, -21) { ExactOffset = Exact },
            new(-250, 0, 0), new(40, 100, 100));
        public IReadOnlyList<OperationResult> Apply(TuneRequest request)
        {
            Requests.Add(request);
            Exact = true;
            return [new("Core", Outcome.Verified, "ok", VoltageDomain.Core)];
        }
        public bool CanRestore => false;
        public IReadOnlyList<OperationResult> Restore() => throw new InvalidOperationException();
        public void Invalidate() { }
        public void Dispose() { }
    }
}
