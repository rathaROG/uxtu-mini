using System.Windows;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Core.Amd;
using UxtuMini.Platform;
using static Program;

internal static partial class PeriodicReapplyCases
{
    internal static void Run()
    {
        foreach (var scenario in new[] { "once", "skip", "quiet skip", "quiet", "repeat", "manual",
            "pause", "edit", "suspend", "maintenance", "changed", "driver", "failed", "error", "interval", "initial busy",
            "pause during check", "interval during check", "deselect during write", "interval during rejection",
            "pause with lost readings", "add with lost readings", "startup during check", "startup during write",
            "startup during rejection", "startup interrupted", "startup refused", "initial conflict", "once conflict",
            "initial rejection" })
            Exercise(scenario);
        foreach (var scenario in new[] { "locked", "desktop lost", "after begin", "firmware busy", "conflict",
            "writer busy", "reset cancel", "reset accept", "reset suspend", "partial", "unknown", "later unknown",
            "changed while locked", "driver unavailable" })
            Interruption(scenario);
        LaterBusy(new(84), 2);
        LaterBusy(new(84, -8), 2);
        LaterBusy(new(84, -8), 3, changeInterval: true);
        LaterBusy(new(84, -8), 2, duringSignIn: true);
        LaterBusy(new(84, -8), 3, duringSignIn: true);
        Rejection(1, duringSignIn: true, seconds: 0);
        Rejection(3, duringSignIn: true, seconds: 0);
        foreach (bool duringSignIn in new[] { true, false })
        {
            foreach (int failedStep in new[] { 1, 2, 3 }) Rejection(failedStep, duringSignIn);
            foreach (var selection in new TuneRequest[] { new(84), new(Core: -8), new(84, -8) })
                CorrectRejection(selection, duringSignIn);
            foreach (bool intel in new[] { true, false }) ExitBeforeDispatch(intel, duringSignIn);
        }
        InterruptDuringDispatch(exit: true);
        InterruptDuringDispatch(exit: false);
        foreach (string scenario in new[] { "recheck", "link", "discard", "sleep", "sleep with edit", "manual" })
            IntelDrift(scenario);
        CacheUnavailableAfterSleep();
        PauseAndExit();
        foreach (bool paused in new[] { false, true })
            foreach (bool interrupted in new[] { false, true })
                RemoveStartup(paused, interrupted);
        IntelReadback();
        TransientReads();
    }

    // Completing a pending delay fires exactly one tick, even if a cancelled
    // timer callback was already queued on the UI thread.
    private sealed class Clock
    {
        private readonly Queue<(TaskCompletionSource Tick, CancellationToken Token)> pending = new();
        public readonly List<int> Delays = [];
        public Task Wait(int seconds, CancellationToken token)
        {
            Check(seconds > 0 && !token.IsCancellationRequested, "Only live, positive intervals can wait");
            Delays.Add(seconds);
            var tick = new TaskCompletionSource();
            pending.Enqueue((tick, token));
            return tick.Task;
        }
        public void Tick() => pending.Dequeue().Tick.SetResult();

        // A schedule can replace its timer when the user confirms a new
        // value or Windows resumes. Flush any stale callback first.
        public void NextInterval()
        {
            while (pending.TryPeek(out var item) && item.Token.IsCancellationRequested) Tick();
            Check(pending.Count == 1, "Exactly one live repeat timer");
            Tick();
        }
    }

    private static void CorrectRejection(TuneRequest selection, bool duringSignIn)
    {
        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var journal = SessionJournal.Simulated();
        bool temperature = selection.Core == null;
        bool reject = false;
        var calls = new List<AmdCommand>();
        var adapter = AmdAdapter.Simulate(cpu, command =>
        {
            calls.Add(command);
            // Reject only the curve or the second half of a temperature pair.
            return reject && (temperature ? calls.Count == 2 : command.Message == 0x07) ? 0xFFu : 1u;
        });
        new TuningSession(adapter, cpu, journal, () => null).Execute(selection);
        SignInPlan.Approve(journal, cpu, selection, adapter.Probe(), "first", reapplySeconds: 5);
        var clock = new Clock();
        var services = new SignInServices(() => "next", () => true, () => new("unknown", "test", "test"),
            (_, _, _) => Task.FromResult(true)) { WaitForRepeat = clock.Wait };
        var w = new MainWindow(new Preferences(), true, cpu, adapter, simulatedJournal: journal, simulatedSignIn: services);
        try
        {
            w.SignIn.IsChecked = true;
            calls.Clear();
            reject = duringSignIn;
            w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
            if (!duringSignIn)
            {
                reject = true;
                calls.Clear();
                clock.NextInterval();
            }
            bool both = selection is { Temperature: not null, Core: not null };
            string expectedStatus = both ? "Running" : "Stopped";
            Check(w.RepeatStatus.Text == expectedStatus, "Only a rejected control stops repeating");
            void Apply(string value)
            {
                var row = temperature ? w.ThermalRow : w.VoltageRow;
                ((DraftField)row.DataContext).Text = value;
                calls.Clear();
                w.ApplyDraftAsync().GetAwaiter().GetResult();
            }
            Apply(temperature ? "83" : "-7");
            Check(calls.Count == (temperature ? 2 : 1) && w.RepeatStatus.Text == expectedStatus &&
                journal.ApprovedFor(cpu)?.Targets == selection, "A failed manual correction cannot resume that control");
            reject = false;
            if (both)
            {
                ((DraftField)w.ThermalRow.DataContext).Text = "82";
                w.ApplyDraftAsync().GetAwaiter().GetResult();
                selection = selection with { Temperature = 82 };
                calls.Clear();
                clock.NextInterval();
                Check(calls.Count == 2 && calls.All(c => c.Argument == 82),
                    "A successful manual limit cannot rearm a rejected voltage");
            }
            Apply(temperature ? "81" : "-6");
            var corrected = temperature ? selection with { Temperature = 81 } : selection with { Core = -6 };
            Check(journal.ApprovedFor(cpu)?.Targets == corrected && w.RepeatStatus.Text == "Running",
                $"A successful manual correction restarts the selected control ({selection}, initial={duringSignIn})");
            calls.Clear();
            clock.NextInterval();
            Check(calls.Select(c => c.Argument).SequenceEqual(temperature ? [81u, 81u] :
                both ? [82u, 82u, 0xFFFFAu] : [0xFFFFAu]), "The next tick sends exactly the corrected selection");
        }
        finally { w.Exit(); }
    }

    private static void Exercise(string scenario)
    {
        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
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
            if (scenario == "initial busy" && calls.Count == 1) return 0xFCu;
            bool rejectRepeat = scenario is "error" or "interval during rejection" or "startup during rejection";
            return scenario is "failed" or "initial rejection" || rejectRepeat && calls.Count > 1 ? 0xFFu : 1u;
        });
        int seconds = scenario is "once" or "once conflict" or "failed" ? 0 : 5;
        SignInPlan.Approve(journal, cpu, target, adapter.Probe(), "first", reapplySeconds: seconds);
        bool quiet = scenario.StartsWith("quiet");
        int prompts = 0, silent = 0;
        var clock = new Clock();
        bool startup = true;
        var taskChanges = new List<bool>();
        string? conflict = scenario is "initial conflict" or "once conflict" ? "GHelper.exe is busy." : null;
        var services = new SignInServices(() => "next", () => startup, () => new("A", "test", "test"),
            (summary, _, _) =>
            {
                prompts++;
                Check(seconds > 0 ? summary.Contains($"Reapply every {seconds} s") : !summary.Contains("Reapply every"),
                    "The reminder identifies recurring requests");
                return Task.FromResult(scenario != "skip");
            })
        {
            BeforeAutomaticCheck = () => checking?.Invoke(),
            Conflict = () => conflict,
            WaitForShift = (_, _) => { silent++; return Task.FromResult(scenario != "quiet skip"); },
            WaitForRepeat = clock.Wait,
            SetTaskEnabled = enabled =>
            {
                taskChanges.Add(enabled);
                if (scenario == "startup refused") throw new UnauthorizedAccessException("Cannot delete startup task.");
                startup = enabled;
            },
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
            if (scenario is "initial busy" or "initial conflict")
            {
                int attempted = conflict == null ? 1 : 0;
                Check(calls.Count == attempted && clock.Delays is [5] && notices.Count == 0 &&
                    w.RepeatStatus.Text == "Waiting" && journal.ApprovedFor(cpu)?.Targets == target &&
                    (conflict == null || w.RepeatBadge.ToolTip.ToString()!.Contains("GHelper.exe")),
                    $"A temporary {scenario} defers the initial dispatch without losing the selection");
                conflict = null;
                clock.Tick();
                Check(calls.Count == attempted + 1 && clock.Delays is [5, 5] && prompts == 1 &&
                    w.RepeatStatus.Text == "Running", $"The next interval recovers from {scenario} without a second countdown");
                return;
            }
            if (scenario is "skip" or "quiet skip" or "once" or "failed" or "initial rejection" or "once conflict")
            {
                bool rejected = scenario is "failed" or "initial rejection";
                Check(calls.Count == (scenario == "once" || rejected ? 1 : 0) && clock.Delays.Count == 0 &&
                    journal.ApprovedFor(cpu)?.Targets == target && SignInPlan.Reserve(journal, cpu, "next") == null,
                    $"No repeat or second sign-in attempt after {scenario}, with the choice preserved");
                if (rejected)
                    Check(notices.Count == 1 && !notices[0].Contains("is off") &&
                        (seconds == 0 || w.RepeatStatus.Text == "Stopped"), "A rejection stops the affected control for this sign-in");
                if (scenario == "once conflict")
                    Check(w.StartupNotice.Text.Contains("GHelper.exe"), "A one-shot conflict names the competing app");
                return;
            }
            Check(calls.Count == 1 && clock.Delays is [5] && prefs.ReapplySeconds == 5 &&
                w.RepeatStatus.Text == "Running" && notices.Count == 0,
                $"The completed sign-in countdown arms {scenario}");
            if (scenario == "repeat") Draw(w, "reapply-running", width: 460);
            switch (scenario)
            {
                case "startup during check":
                case "startup during write":
                case "startup during rejection":
                case "startup interrupted":
                case "startup refused":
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
                    if (scenario == "startup refused")
                    {
                        checking = null;
                        Check(deferred && calls.Count == 1 && taskChanges is [false] && startup && w.SignIn.IsChecked == true &&
                            w.StartupError.Text.Contains("Cannot delete startup task.") && journal.ApprovedFor(cpu)?.Targets == target,
                            "A rejected Windows startup change vetoes only the current check and keeps the selection");
                        clock.NextInterval();
                        Check(calls.Count == 2 && w.RepeatStatus.Text == "Running",
                            "A failed startup change during a repeat leaves the schedule running");
                        return;
                    }
                    Check(deferred && calls.Count == (sent ? 2 : 1) && (interrupted || clock.Delays is [5]) &&
                        notices.Count == (scenario == "startup during rejection" ? 1 : 0),
                        $"A Windows startup change vetoes unsent work and waits for active writes ({scenario})");
                    Check(w.SignIn.IsEnabled && w.SignIn.IsChecked == interrupted && startup == interrupted &&
                        (interrupted ? taskChanges.Count == 0 && journal.ApprovedFor(cpu)?.Targets == target :
                            taskChanges is [false] && journal.ApprovedFor(cpu) == null && journal.PausedFor(cpu) == null),
                        $"Startup and approval reflect the completed change or a cancelled save ({scenario})");
                    if (interrupted)
                        Check(w.RepeatStatus.Text is "Running" or "Waiting", "Interrupted startup change keeps the original timer");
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
                        journal.ApprovedFor(cpu)?.ReapplySeconds == 10 && w.ReapplySeconds.SelectedIndex == 2 &&
                        w.RepeatStatus.Text == "Stopped" && w.ReapplySwitch.IsChecked == true,
                        "A rejected control keeps its new interval for the next sign-in without retrying this one");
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
                    Check(calls.Count == 2 && w.ReapplyPanel.IsEnabled &&
                        (pause ? journal.PausedFor(cpu) == target && w.ReapplySwitch.IsChecked == false && clock.Delays is [5] :
                            journal.ApprovedFor(cpu)?.Targets == target && w.ReapplyTemperature.IsChecked == false &&
                            w.RepeatStatus.Text is "Waiting" or "Running" && w.StartupNotice.Visibility == Visibility.Visible),
                        $"Losing a reading allows a pause and cannot change an active selection ({scenario})");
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
            if (scenario == "suspend") clock.NextInterval();
            else clock.Tick();
            if (scenario is "edit" or "suspend" or "driver")
            {
                if (scenario == "driver")
                {
                    Check(calls.Count == 1 && w.RepeatStatus.Text == "Waiting" && journal.ApprovedFor(cpu)?.Targets == target,
                        "An inactive driver preserves the schedule and waits");
                    driver = DriverState.Ready;
                    clock.Tick();
                }
                Check(calls.Count == 2 && calls.All(c => c.Argument == 0xFFFF8) &&
                    w.RepeatStatus.Text == "Running" && journal.ApprovedFor(cpu)?.Targets == target && notices.Count == 0,
                    $"Only the chosen AMD curve repeats after {scenario}");
                if (scenario == "edit")
                    Check(w.ThermalRow.DataContext is DraftField { Change: 81 } && journal.SavedFor(cpu)?.Temperature == 84,
                        "An edit to an unselected limit stays out of the running request and saved targets");
            }
            else if (scenario is "quiet" or "repeat")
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
                bool failed = scenario is "error" or "changed";
                Check(notices.Count == (failed ? 1 : 0) && (!failed ||
                    w.RepeatStatus.Text == "Stopped" && notices[0] == w.StartupNotice.Text),
                    $"Only failures emit a single stopped notification ({scenario})");
                if (scenario == "error")
                {
                    Check(!notices[0].Contains("is off") && journal.ApprovedFor(cpu)?.Targets == target &&
                        w.ReapplySwitch.IsChecked == true && w.ReapplyVoltage.IsChecked == true,
                        "A firmware rejection only stops the current sign-in and preserves the user's choice");
                    Draw(w, "reapply-stopped", width: 460);
                }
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
        SignInPlan.Approve(journal, cpu, selected, device.Probe(), "first", reapplySeconds: 10);
        var clock = new Clock();
        var notices = new List<string>();
        var services = new SignInServices(() => "next", () => true, () => new("unknown", "test", "test"),
            (_, _, _) => Task.FromResult(true))
        {
            Conflict = () => interrupt && scenario == "conflict" ? "GHelper.exe is active." : null,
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
            if (scenario.StartsWith("reset"))
            {
                w.ResetAsync().GetAwaiter().GetResult();
                if (scenario != "reset cancel")
                {
                    clock.Tick();
                    Check(calls == 2 && notices.Count == 0 &&
                        restarts == (scenario == "reset accept" ? 1 : 0) &&
                        (journal.ApprovedFor(cpu) == null) == (scenario == "reset accept"),
                        $"A queued callback cannot dispatch during {scenario}");
                    if (scenario == "reset suspend")
                    {
                        w.HandlePowerChangeAsync(PowerModes.Resume).GetAwaiter().GetResult();
                        clock.NextInterval();
                        Check(calls == 4 && w.RepeatStatus.Text == "Running", "Cancelled Reset keeps the schedule through sleep");
                    }
                    return;
                }
            }
            else clock.Tick();
            if (scenario is "partial" or "unknown" or "later unknown")
            {
                Check(calls == (scenario is "partial" or "later unknown" ? 4 : scenario == "unknown" ? 3 : 2) &&
                    clock.Delays.Count == 1 && notices.Count == 1 && !notices[0].Contains("is off") &&
                    w.RepeatStatus.Text == "Stopped" && w.StartupNotice.Visibility == Visibility.Visible,
                    $"A {scenario} result stops this schedule and explains why");
                if (scenario is "unknown" or "later unknown") Check(journal.BlockReason() != null && notices[0].Contains("Restart Windows"),
                    "Unknown repeat retains the restart guard and explains recovery");
                if (scenario == "partial") Check(journal.BlockReason() == null && journal.PartialFor(cpu),
                    "A rejected second temperature command is partial, without an uncertain-write lockout");
                marker = Guid.NewGuid().ToString("N");
                Check(journal.BlockReason() == null && journal.ApprovedFor(cpu) == claim &&
                    SignInPlan.Reserve(journal, cpu, "later")?.Targets == selected,
                    $"A new boot allows the original choice after {scenario}");
                return;
            }
            int expected = scenario == "firmware busy" ? 3 : 2;
            Check(calls == expected && clock.Delays is [10, 10] && notices.Count == 0 && journal.ApprovedFor(cpu) == claim &&
                journal.ResetToken(cpu) == before && ((DraftField)w.ThermalRow.DataContext).Result?.Status == Outcome.Accepted &&
                w.RepeatStatus.Text == (scenario == "reset cancel" ? "Running" : "Waiting"),
                $"Deferring {scenario} preserves the exact prior state and does not alert");
            if (scenario == "after begin") Check(samples == 4, "Desktop loss after the pending record recovers the prior approval");
            if (scenario == "conflict")
                Check(w.RepeatBadge.ToolTip.ToString()!.Contains("GHelper.exe"),
                    "A repeat delayed by another tuning app identifies it");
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

    private static void LaterBusy(TuneRequest target, int busyStep, bool changeInterval = false, bool duringSignIn = false)
    {
        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var journal = SessionJournal.Simulated();
        int busyAt = 0;
        var calls = new List<AmdCommand>();
        var device = AmdAdapter.Simulate(cpu, command =>
        {
            calls.Add(command);
            return calls.Count == busyAt ? 0xFCu : 1u;
        });
        new TuningSession(device, cpu, journal, () => null).Execute(target);
        var initial = calls.ToArray();
        calls.Clear();
        if (duringSignIn) busyAt = busyStep;
        SignInPlan.Approve(journal, cpu, target, device.Probe(), "first", reapplySeconds: 5);
        var clock = new Clock();
        var notices = new List<string>();
        var services = new SignInServices(() => "next", () => true,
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
            Check(calls.SequenceEqual(initial) && claim?.Targets == target, "AMD sign-in dispatches the selected controls");
            if (!duringSignIn)
            {
                var before = journal.ResetToken(cpu);
                calls.Clear();
                busyAt = busyStep;
                clock.Tick();
                Check(journal.ResetToken(cpu) == before && journal.LastFor(cpu) == target && !journal.PartialFor(cpu) &&
                    ((DraftField)w.ThermalRow.DataContext).Result?.Status == Outcome.Accepted,
                    "A busy repeat of known values preserves prior success, badges and the journal");
            }
            Check(calls.SequenceEqual(initial) && notices.Count == 0 && journal.ApprovedFor(cpu) == claim &&
                journal.SavedFor(cpu) == target && w.RepeatStatus.Text == "Waiting" &&
                w.RepeatBadge.ToolTip.ToString()!.Contains("Firmware busy"),
                $"AMD busy on command {busyStep}/{initial.Length} defers only that control (initial={duringSignIn})");
            clock.Tick();
            Check(calls.Skip(initial.Length).SequenceEqual(initial) && notices.Count == 0 &&
                journal.ApprovedFor(cpu) == claim && w.RepeatStatus.Text == "Running" &&
                clock.Delays.Last() == claim!.ReapplySeconds, "Next interval repeats the full approved sequence once");
        }
        finally { w.Exit(); }
    }

    private static void IntelReadback()
    {
        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        var journal = SessionJournal.Simulated();
        var device = new IntelDevice();
        var selected = new TuneRequest(Core: -21);
        journal.Begin(cpu, selected);
        journal.Complete(false, [new("Core", Outcome.Verified, "ok", VoltageDomain.Core)]);
        SignInPlan.Approve(journal, cpu, selected, device.Probe(), "first", reapplySeconds: 30);
        var clock = new Clock();
        int logons = 0, scheduler = 0, diagnostics = 0, conflicts = 0;
        var services = new SignInServices(() => { logons++; return "next"; }, () => { scheduler++; return true; },
            () => { diagnostics++; return new("A", "test", "test"); }, (_, _, _) => Task.FromResult(true))
        {
            Conflict = () => { conflicts++; return null; },
            WaitForRepeat = clock.Wait
        };
        var w = new MainWindow(new Preferences(), true, cpu, device, simulatedJournal: journal, simulatedSignIn: services);
        try
        {
            w.RunSignInAsync().GetAwaiter().GetResult();
            var token = journal.ResetToken(cpu);
            logons = scheduler = diagnostics = conflicts = 0;
            device.BusyProbe = true;
            clock.Tick();
            Check(device.Requests.Count == 1 && clock.Delays is [30, 30] && token == journal.ResetToken(cpu) &&
                w.RepeatStatus.Text == "Waiting", "A single busy MSR probe cannot fall through to a second probe");
            clock.Tick();
            Check(device.Requests.Count == 1 && clock.Delays.Count == 3 && token == journal.ResetToken(cpu) &&
                w.RepeatStatus.Text == "Running" && conflicts == 0,
                "Exact Intel readback avoids another dispatch, conflict scan and journal write");
            device.Exact = false;
            device.BusyApply = true;
            clock.Tick();
            Check(w.RepeatStatus.Text == "Waiting" && journal.ResetToken(cpu) == token && clock.Delays.Count == 4,
                "Intel contention during apply restores the last confirmed state");
            clock.Tick();
            Check(device.Requests.SequenceEqual([selected, selected]) && clock.Delays.Count == 5 && conflicts > 0,
                "A rounded Intel offset requires reapplying only the approved domain");
            Check((logons, scheduler, diagnostics) == (0, 0, 0),
                "Neither matched nor drifted repeats poll the Windows logon, scheduler or BIOS");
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
