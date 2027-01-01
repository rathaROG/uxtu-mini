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
            "pause", "edit", "suspend", "maintenance", "changed", "driver", "failed", "error", "interval", "initial busy",
            "pause during check", "interval during check", "deselect during write", "interval during rejection",
            "pause with lost readings", "add with lost readings", "startup during check", "startup during write",
            "startup during rejection", "startup interrupted" })
            Exercise(scenario);
        foreach (var scenario in new[] { "locked", "desktop lost", "after begin", "firmware busy", "history", "bios",
            "writer busy", "reset cancel", "reset accept", "reset suspend", "marker", "new logon", "new bios",
            "task disabled", "partial", "unknown", "later unknown", "changed while locked", "task timeout", "driver unavailable",
            "log read error" })
            Interruption(scenario);
        LaterBusy(new(84), 2);
        LaterBusy(new(84, -8), 2);
        LaterBusy(new(84, -8), 3, changeInterval: true);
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
        var notices = new List<string>();
        Action? checking = null, writing = null;
        var adapter = AmdAdapter.Simulate(cpu, command =>
        {
            calls.Add(command);
            writing?.Invoke();
            if (scenario == "initial busy") return 0xFCu;
            bool rejectRepeat = scenario is "error" or "interval during rejection" or "startup during rejection";
            return scenario == "failed" || rejectRepeat && calls.Count > 1 ? 0xFFu : 1u;
        });
        int seconds = scenario == "once" ? 0 : 5;
        SignInPlan.Approve(journal, cpu, target, adapter.Probe(), first, "A", reapplySeconds: seconds);
        bool quiet = scenario.StartsWith("quiet");
        int prompts = 0, silent = 0;
        var clock = new Clock();
        bool startup = true;
        var taskChanges = new List<bool>();
        var services = new SignInServices(() => next, () => startup,
            () => { checking?.Invoke(); return new("A", "test", "test"); },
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
            SetTaskEnabled = enabled => { taskChanges.Add(enabled); startup = enabled; },
            SimulatedNotification = notices.Add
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
                Check(calls.Count == 0 && prompts == 0 && clock.Delays.Count == 0 &&
                    w.RepeatStatus.Text == "Scheduled" && w.RepeatBadge.ToolTip.ToString()!.Contains("next sign-in"),
                    "Opening Mini with a recurring approval cannot start a timer");
                return;
            }
            Check(prompts == (quiet ? 0 : 1) && silent == (quiet ? 1 : 0), $"One skip window for {scenario}");
            if (scenario is "skip" or "quiet skip" or "once" or "failed" or "initial busy")
            {
                bool failed = scenario is "failed" or "initial busy";
                Check(calls.Count == (scenario == "once" || failed ? 1 : 0) && clock.Delays.Count == 0 &&
                    notices.Count == (failed ? 1 : 0) && (journal.ApprovedFor(cpu) == null) == (scenario == "failed"),
                    $"No repeat after {scenario}");
                if (scenario == "initial busy")
                    Check(notices.Single().Contains("busy") && !notices.Single().Contains("is off") &&
                        SignInPlan.Claim(journal, cpu, next, "A", true) == null,
                        "A busy initial request retains approval but cannot start repeats or reclaim this logon");
                return;
            }
            Check(calls.Count == 1 && clock.Delays is [5] && prefs.ReapplySeconds == 5 &&
                w.RepeatStatus.Text == "Running" && notices.Count == 0,
                $"Only a successful sign-in arms {scenario}");
            if (scenario == "repeat") Draw(w, "reapply-running", width: 460);
            switch (scenario)
            {
                case "startup during check":
                case "startup during write":
                case "startup during rejection":
                case "startup interrupted":
                    w.Navigate("Settings");
                    bool deferred = false;
                    bool interrupted = scenario == "startup interrupted";
                    bool sent = scenario is "startup during write" or "startup during rejection";
                    void DisableStartup()
                    {
                        w.SignIn.IsChecked = false;
                        w.SignIn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        deferred = taskChanges.Count == 0 && !w.SignIn.IsEnabled;
                        if (!interrupted) return;
                        w.HandlePowerChangeAsync(PowerModes.Suspend).GetAwaiter().GetResult();
                        w.HandlePowerChangeAsync(PowerModes.Resume).GetAwaiter().GetResult();
                    }
                    if (sent) writing = DisableStartup;
                    else checking = DisableStartup;
                    clock.Tick();
                    Check(deferred && calls.Count == (sent ? 2 : 1) && clock.Delays is [5] &&
                        notices.Count == (scenario == "startup during rejection" ? 1 : 0),
                        $"A Windows startup change vetoes unsent work and waits for active writes ({scenario})");
                    Check(w.SignIn.IsEnabled && w.SignIn.IsChecked == interrupted && startup == interrupted &&
                        (interrupted ? taskChanges.Count == 0 && journal.ApprovedFor(cpu)?.Targets == target :
                            taskChanges is [false] && journal.ApprovedFor(cpu) == null && journal.PausedFor(cpu) == null),
                        $"Startup and approval reflect the completed change or a cancelled save ({scenario})");
                    return;
                case "pause during check":
                    checking = () =>
                    {
                        w.ReapplySwitch.IsChecked = false;
                        w.ReapplySwitch.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    };
                    clock.Tick();
                    Check(calls.Count == 1 && clock.Delays is [5] && notices.Count == 0 &&
                        journal.PausedFor(cpu) == target && w.RepeatStatus.Text == "Paused" && w.ReapplySwitch.IsEnabled,
                        "A pause during preflight vetoes the write and saves the paused selection");
                    return;
                case "interval during check":
                    checking = () => w.ReapplySeconds.SelectedIndex = 2;
                    clock.Tick();
                    checking = null;
                    Check(calls.Count == 1 && clock.Delays is [5, 10] && notices.Count == 0 &&
                        journal.ApprovedFor(cpu)?.ReapplySeconds == 10 && w.ReapplySeconds.IsEnabled,
                        "Changing the interval during preflight replaces the pending request with one new delay");
                    clock.Tick();
                    Check(calls.Count == 2 && clock.Delays is [5, 10, 10] && w.RepeatStatus.Text == "Running",
                        "The new interval remains live after the cancelled check returns");
                    return;
                case "deselect during write":
                    writing = () =>
                    {
                        w.ReapplyVoltage.IsChecked = false;
                        w.ReapplyVoltage.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    };
                    clock.Tick();
                    Check(calls.Count == 2 && clock.Delays is [5] && notices.Count == 0 &&
                        journal.BlockReason() == null && journal.ApprovedFor(cpu) == null &&
                        w.ReapplyVoltage.IsChecked == false && w.ReapplyPanel.IsEnabled,
                        "Removing a selection during a write waits for the journal to finish before clearing consent");
                    return;
                case "interval during rejection":
                    writing = () => w.ReapplySeconds.SelectedIndex = 2;
                    clock.Tick();
                    Check(calls.Count == 2 && clock.Delays is [5] && notices.Count == 1 &&
                        journal.ApprovedFor(cpu) == null && w.ReapplySeconds.SelectedIndex == 1 &&
                        w.RepeatStatus.Text == "Stopped" && w.ReapplySwitch.IsChecked == false,
                        "A rejected write invalidates a queued interval change and cannot restart the timer");
                    return;
                case "pause with lost readings":
                case "add with lost readings":
                    bool pause = scenario == "pause with lost readings";
                    var toggle = pause ? w.ReapplySwitch : w.ReapplyTemperature;
                    Check(toggle.IsEnabled, "An unselected, saved temperature is available before the repeat");
                    writing = () =>
                    {
                        toggle.IsChecked = !pause;
                        toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        driver = DriverState.Unavailable;
                    };
                    clock.Tick();
                    Check(calls.Count == 2 && clock.Delays is [5] && w.ReapplyPanel.IsEnabled &&
                        (pause ? journal.PausedFor(cpu) == target && w.ReapplySwitch.IsChecked == false :
                            journal.ApprovedFor(cpu)?.Targets == target && w.ReapplyTemperature.IsChecked == false &&
                            w.RepeatStatus.Text == "Stopped" && w.StartupNotice.Visibility == Visibility.Visible),
                        $"Losing a reading allows a pause but blocks a new target ({scenario})");
                    return;
                case "interval":
                    w.ReapplySeconds.SelectedIndex = 2;
                    Check(clock.Delays is [5, 10] && calls.Count == 1, "Changing an interval restarts the delay without writing");
                    clock.Tick();
                    Check(calls.Count == 1, "An old timer cannot run after changing the interval");
                    clock.Tick();
                    Check(calls.Count == 2 && clock.Delays is [5, 10, 10], "Repeat on the new interval");
                    w.ReapplySeconds.SelectedIndex = 0;
                    clock.Tick();
                    Check(calls.Count == 2 && clock.Delays.Count == 3 && journal.ApprovedFor(cpu)?.ReapplySeconds == 0 &&
                        w.RepeatBadge.Visibility == Visibility.Collapsed,
                        "None cancels a pending repeat and keeps the sign-in approval");
                    return;
                case "pause":
                    w.ReapplySwitch.IsChecked = false;
                    w.ReapplySwitch.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    break;
                case "edit": ((DraftField)w.ThermalRow.DataContext).Text = "81"; break;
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
            else
            {
                Check(calls.Count == (scenario == "error" ? 2 : 1) && clock.Delays.Count == 1,
                    $"Stop periodic reapply without retrying after {scenario}");
                bool failed = scenario is "error" or "driver" or "changed";
                Check(notices.Count == (failed ? 1 : 0) && (!failed ||
                    w.RepeatStatus.Text == "Stopped" && notices[0] == w.StartupNotice.Text),
                    $"Only failures emit a single stopped notification ({scenario})");
                if (scenario == "error")
                {
                    Check(notices[0].Contains("Apply at sign-in is off.") && journal.ApprovedFor(cpu) == null,
                        "A firmware rejection makes loss of approval explicit");
                    Draw(w, "reapply-stopped", width: 460);
                }
                if (scenario == "driver")
                    Check(journal.ApprovedFor(cpu) != null && !notices[0].Contains("is off"),
                        "Missing driver stops the schedule but preserves approval");
                if (scenario == "changed")
                    Check(notices[0].StartsWith(SignInPlan.DisabledMessage),
                        "A repeat that finds approval removed reports it to the tray");
            }
        }
        finally { if (scenario is not ("maintenance" or "quiet" or "repeat")) w.Exit(); }
    }

    private static void Interruption(string scenario)
    {
        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var first = new SignInEvidence("boot", "first", true, null);
        var next = first with { Logon = "next" };
        string marker = Guid.NewGuid().ToString("N");
        var journal = new SessionJournal(null, () => marker, () => "tester");
        var selected = new TuneRequest(84);
        journal.Begin(cpu, selected);
        journal.Complete(false, [new("Tctl", Outcome.Accepted, "ok"), new("cHTC", Outcome.Accepted, "ok")]);
        bool interrupt = false;
        int calls = 0, samples = 0, restarts = 0;
        var device = AmdAdapter.Simulate(cpu, _ =>
        {
            calls++;
            if (!interrupt) return 1u;
            if (scenario == "unknown" || scenario == "later unknown" && calls == 4) return 0u;
            if (scenario == "firmware busy") return 0xFCu;
            if (scenario == "partial" && calls == 4) return 0xFFu;
            return 1u;
        });
        SignInPlan.Approve(journal, cpu, selected, device.Probe(), first, "A", reapplySeconds: 10);
        var clock = new Clock();
        var notices = new List<string>();
        var services = new SignInServices(
            () => interrupt && scenario == "log read error" ? throw new System.IO.IOException("Log unavailable.") :
                interrupt && scenario == "history" ? null : next,
            () => interrupt && scenario == "task timeout" ? throw new TimeoutException("Scheduler unavailable.") :
                !interrupt || scenario != "task disabled",
            () => new(interrupt && scenario == "bios" ? "unknown" : interrupt && scenario == "new bios" ? "B" : "A", "test", "test"),
            (_, _, _) => Task.FromResult(true))
        {
            DesktopReady = () => !interrupt || scenario switch
            {
                "locked" or "changed while locked" => false,
                "desktop lost" => ++samples < 2,
                "after begin" => ++samples < 4,
                _ => true
            },
            WaitForRepeat = clock.Wait,
            SimulatedNotification = notices.Add
        };
        var reset = new ResetServices(owner =>
        {
            clock.Tick();
            Check(calls == 2 && clock.Delays is [10, 10], "No dispatch inside the modal Reset confirmation");
            if (scenario == "reset suspend")
                ((MainWindow)owner).HandlePowerChangeAsync(PowerModes.Suspend).GetAwaiter().GetResult();
            return scenario == "reset accept";
        }, () => { restarts++; return Task.CompletedTask; });
        var w = new MainWindow(new Preferences(), true, cpu, device, () =>
            interrupt && scenario == "writer busy" ? throw new HardwareBusyException("Device busy.") :
            interrupt && scenario == "driver unavailable" ? DriverState.Unavailable : DriverState.Ready, simulatedJournal: journal,
            simulatedSignIn: services, simulatedReset: reset);
        try
        {
            w.SignIn.IsChecked = true;
            w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
            var claim = journal.ApprovedFor(cpu);
            var before = journal.ResetToken(cpu);
            Check(calls == 2 && claim != null && before != null && clock.Delays is [10], $"Sign-in before {scenario}");
            interrupt = true;
            if (scenario == "marker") marker = Guid.NewGuid().ToString("N");
            if (scenario == "new logon") next = next with { Logon = "changed" };
            if (scenario.StartsWith("reset"))
            {
                w.ResetAsync().GetAwaiter().GetResult();
                if (scenario != "reset cancel")
                {
                    clock.Tick();
                    Check(calls == 2 && clock.Delays.Count == 2 && notices.Count == 0 &&
                        restarts == (scenario == "reset accept" ? 1 : 0) &&
                        (journal.ApprovedFor(cpu) == null) == (scenario == "reset accept"),
                        $"A cancelled timer cannot return after {scenario}");
                    return;
                }
            }
            else clock.Tick();
            if (scenario is "partial" or "unknown" or "later unknown" or "marker" or "new logon" or "new bios" or "task disabled")
            {
                Check(calls == (scenario is "partial" or "later unknown" ? 4 : scenario == "unknown" ? 3 : 2) &&
                    clock.Delays.Count == 1 && journal.ApprovedFor(cpu) == null &&
                    notices.Count == 1 && notices[0].Contains("Apply at sign-in is off.") &&
                    w.RepeatStatus.Text == "Stopped", $"Stop, disarm and announce {scenario}");
                Check(w.ReapplyOptions.Visibility == Visibility.Collapsed && w.ReapplyPanel.Visibility == Visibility.Visible &&
                    w.ReapplyHeaderBadge.Visibility == Visibility.Visible && w.ReapplyHeaderStatus.Text == "Stopped" &&
                    w.ReapplyHeaderBadge.ToolTip == w.RepeatBadge.ToolTip && w.StartupNotice.Visibility == Visibility.Visible,
                    $"A collapsed card still shows the stopped badge and reason after {scenario}");
                if (scenario is "unknown" or "later unknown") Check(journal.BlockReason() != null && notices[0].Contains("Restart Windows"),
                    "Unknown repeat retains the restart guard and explains recovery");
                if (scenario == "partial") Check(notices[0].Contains("Only part") && journal.PartialFor(cpu) &&
                    journal.SavedFor(cpu)?.Temperature == null, "A rejected second temperature command is still partial");
                return;
            }
            int expected = scenario == "firmware busy" ? 3 : 2;
            Check(calls == expected && clock.Delays is [10, 10] && notices.Count == 0 && journal.ApprovedFor(cpu) == claim &&
                journal.ResetToken(cpu) == before && ((DraftField)w.ThermalRow.DataContext).Result?.Status == Outcome.Accepted &&
                w.RepeatStatus.Text == (scenario == "reset cancel" ? "Running" : "Waiting"),
                $"Deferring {scenario} preserves the exact prior state and does not alert");
            if (scenario == "after begin") Check(samples == 4, "Desktop loss after the pending record recovers the prior approval");
            if (scenario == "firmware busy")
            {
                Draw(w, "reapply-waiting", width: 460);
                Check(w.ThermalRow.BadgeText.Text == "Accepted" && w.RepeatBadge.ToolTip.ToString()!.Contains("Firmware busy"),
                    "A busy reply keeps the accepted badge and explains the wait");
            }
            if (scenario == "locked")
            {
                clock.Tick();
                Check(calls == 2 && clock.Delays.Count == 3 && notices.Count == 0, "Multiple locked intervals never dispatch");
            }
            if (scenario == "changed while locked") journal.SetApproval(cpu, null);
            interrupt = false;
            clock.Tick();
            if (scenario == "changed while locked")
                Check(calls == expected && notices.Count == 1 && clock.Delays.Count == 2,
                    "Unlock revalidates approval before any hardware request");
            else Check(calls == expected + 2 && notices.Count == 0 && w.RepeatStatus.Text == "Running" &&
                clock.Delays.Count == (scenario == "locked" ? 4 : 3) && journal.ApprovedFor(cpu) == claim,
                $"The next healthy interval after {scenario} runs exactly once");
        }
        finally { w.Exit(); }
    }

    private static void LaterBusy(TuneRequest target, int busyStep, bool changeInterval = false)
    {
        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var first = new SignInEvidence("boot", "first", true, null);
        var journal = SessionJournal.Simulated();
        int steps = target.Core == null ? 2 : 3;
        var calls = new List<AmdCommand>();
        var device = AmdAdapter.Simulate(cpu, command =>
        {
            calls.Add(command);
            return calls.Count == steps + busyStep ? 0xFCu : 1u;
        });
        new TuningSession(device, cpu, journal, () => null).Execute(target);
        calls.Clear();
        SignInPlan.Approve(journal, cpu, target, device.Probe(), first, "A", reapplySeconds: 5);
        var clock = new Clock();
        var notices = new List<string>();
        var services = new SignInServices(() => first with { Logon = "next" }, () => true,
            () => new("A", "test", "test"), (_, _, _) => Task.FromResult(true))
        {
            WaitForRepeat = clock.Wait,
            SimulatedNotification = notices.Add
        };
        var w = new MainWindow(new Preferences(), true, cpu, device, simulatedJournal: journal, simulatedSignIn: services);
        try
        {
            w.SignIn.IsChecked = true;
            w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
            if (changeInterval)
            {
                w.ReapplySeconds.SelectedIndex = 2;
                clock.Tick(); // Cancelled 5-second callback.
            }
            var claim = journal.ApprovedFor(cpu);
            var before = journal.ResetToken(cpu);
            var initial = calls.ToArray();
            Check(initial.Length == steps && claim != null && before != null, "Complete AMD sign-in before later contention");
            clock.Tick();
            Check(calls.Skip(steps).SequenceEqual(initial.Take(busyStep)) && notices.Count == 0 &&
                journal.ResetToken(cpu) == before && journal.ApprovedFor(cpu) == claim &&
                journal.SavedFor(cpu) == target && journal.LastFor(cpu) == target && !journal.PartialFor(cpu) &&
                w.RepeatStatus.Text == "Waiting" && w.RepeatBadge.ToolTip.ToString()!.Contains("Firmware busy") &&
                ((DraftField)w.ThermalRow.DataContext).Result?.Status == Outcome.Accepted,
                $"AMD busy on command {busyStep}/{steps} defers the exact repeat and preserves the successful request");
            clock.Tick();
            Check(calls.Skip(steps + busyStep).SequenceEqual(initial) && notices.Count == 0 &&
                journal.ApprovedFor(cpu) == claim && w.RepeatStatus.Text == "Running" &&
                clock.Delays.Last() == claim!.ReapplySeconds, "Next interval repeats the full approved sequence once");
        }
        finally { w.Exit(); }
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
            device.BusyProbe = true;
            clock.Tick();
            Check(device.Requests.Count == 1 && clock.Delays is [30, 30] && token == journal.ResetToken(cpu) &&
                w.RepeatStatus.Text == "Waiting", "A single busy MSR probe cannot fall through to a second probe");
            clock.Tick();
            Check(device.Requests.Count == 1 && clock.Delays.Count == 3 && token == journal.ResetToken(cpu) &&
                w.RepeatStatus.Text == "Running",
                "Exact Intel readback avoids another dispatch and journal write");
            device.Exact = false;
            device.BusyApply = true;
            clock.Tick();
            Check(w.RepeatStatus.Text == "Waiting" && journal.ResetToken(cpu) == token && clock.Delays.Count == 4,
                "Intel contention during apply restores the last confirmed state");
            clock.Tick();
            Check(device.Requests.SequenceEqual([selected, selected]) && clock.Delays.Count == 5,
                "A rounded Intel offset requires reapplying only the approved domain");
        }
        finally { w.Exit(); }
    }

    private sealed class IntelDevice : ICpuAdapter
    {
        internal bool Exact, BusyProbe, BusyApply;
        internal readonly List<TuneRequest> Requests = [];
        public Capabilities Probe()
        {
            bool busy = BusyProbe;
            BusyProbe = false;
            return new("Intel", new(-250, 0, -21) { ExactOffset = Exact && !busy },
                new(-250, 0, 0), new(40, 100, 100)) { AccessBusy = busy };
        }
        public IReadOnlyList<OperationResult> Apply(TuneRequest request)
        {
            if (BusyApply)
            {
                BusyApply = false;
                return [new("Core", Outcome.NotSent, "MSR access busy", VoltageDomain.Core) { TransientBusy = true }];
            }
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
