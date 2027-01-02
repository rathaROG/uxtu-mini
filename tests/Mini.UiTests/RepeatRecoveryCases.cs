using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Core.Amd;
using UxtuMini.Core.Intel;
using UxtuMini.Platform;
using static Program;

internal static partial class PeriodicReapplyCases
{
    private static void TransientReads()
    {
        foreach (bool duringSignIn in new[] { true, false })
        {
            IntelReadFault(duringSignIn, voltage: false);
            IntelReadFault(duringSignIn, voltage: true);
        }
        // After the probe, Intel captures the old value, checks it again
        // before writing, and reads back the result. Only the last is uncertain.
        foreach (int read in new[] { 2, 3, 4 })
            IntelReadFault(duringSignIn: true, voltage: false, failAt: read);
        LockedJournal();
    }

    private static void IntelReadFault(bool duringSignIn, bool voltage, int failAt = 1)
    {
        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        var target = new TuneRequest(85, voltage ? -20 : null);
        var journal = SessionJournal.Simulated();
        ulong thermal = 100UL << 16;
        uint core = 0, reply = 0;
        int reads = 0, failures = 0, limitWrites = 0, offsetWrites = 0;
        var device = new IntelAdapter(cpu, reg =>
        {
            if (reg == (voltage ? 0x150u : 0x1A2u) && failures > 0 && ++reads >= failAt)
            {
                failures--;
                throw new IOException("Temporary CPU read failure.");
            }
            return reg switch
            {
                0xCE => 1UL << 30,
                0x1A2 => thermal,
                0x150 => reply,
                _ => throw new InvalidOperationException("Unexpected register")
            };
        }, (reg, value) =>
        {
            if (reg == 0x1A2) { thermal = value; limitWrites++; return; }
            if ((byte)(value >> 32) == 0x11)
            {
                core = (uint)value;
                offsetWrites++;
            }
            reply = (byte)(value >> 40) == 0 ? core : 0;
        });
        new TuningSession(device, cpu, journal, () => null).Execute(target);
        var selected = SignInPlan.Approve(journal, cpu, target, device.Probe(), "first", reapplySeconds: 5);
        void Drift()
        {
            thermal = 100UL << 16;
            core = reply = 0;
            limitWrites = offsetWrites = 0;
        }
        Drift();
        var clock = new Clock();
        var notices = new List<string>();
        var services = new SignInServices(() => "next", () => true, () => new("unknown", "test", "test"),
            (_, _, _) => { if (duringSignIn) failures = 1; return Task.FromResult(true); })
            { WaitForRepeat = clock.Wait, SimulatedNotification = notices.Add };
        var w = new MainWindow(new Preferences(), true, cpu, device, simulatedJournal: journal, simulatedSignIn: services);
        try
        {
            w.SignIn.IsChecked = true;
            w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
            if (!duringSignIn)
            {
                Check(limitWrites == 1 && offsetWrites == (voltage ? 1 : 0), "Initial Intel request succeeded before drift");
                Drift();
                // Both the drift check and the independent dispatch probe can encounter the same outage.
                failures = 2;
                clock.NextInterval();
            }
            if (failAt == 4)
            {
                Check(limitWrites == 1 && clock.Delays.Count == 0 && notices.Count == 1 &&
                    w.RepeatStatus.Text == "Stopped" && journal.BlockReason() != null &&
                    journal.ApprovedFor(cpu)?.Targets == target,
                    "A failed read after dispatch blocks further writes without erasing the selection");
                return;
            }
            string fault = $"{(voltage ? "Voltage" : "Temperature")} read #{failAt} failure at {(duringSignIn ? "sign-in" : "repeat")}";
            Check(limitWrites == (voltage ? 1 : 0) && offsetWrites == 0 && w.RepeatStatus.Text == "Waiting" &&
                journal.ApprovedFor(cpu)?.Revision == selected.Revision && notices.Count == 0,
                $"{fault} defers only the unreadable control without treating it as rejected");
            if (voltage && duringSignIn)
                Check(((DraftField)w.ThermalRow.DataContext).Result?.Status == Outcome.Verified,
                    "The initial successful limit is visible while Mini waits for a voltage reading");
            failures = 0;
            clock.NextInterval();
            var actual = device.Probe();
            Check(limitWrites == 1 && offsetWrites == (voltage ? 1 : 0) && actual.Temperature.Current == 85 &&
                (!voltage || actual.Core is { Current: -20, ExactOffset: true }) && w.RepeatStatus.Text == "Running" &&
                journal.ApprovedFor(cpu)?.Targets == target && notices.Count == 0,
                $"{fault} recovers on the next interval and leaves matching settings untouched");
        }
        finally { w.Exit(); }
    }

    private static void LockedJournal()
    {
        string path = Path.Combine(Path.GetTempPath(), $"mini-repeat-{Guid.NewGuid():N}.json");
        string boot = Guid.NewGuid().ToString("N");
        SessionJournal Open() => new(() => path, () => boot, () => "tester");
        FileStream Lock() => File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        var target = new TuneRequest(85);
        var device = new IntelStub();
        var clock = new Clock();
        int waits = 0, countdowns = 0;
        MainWindow? w = null;
        try
        {
            var seed = Open();
            seed.Begin(cpu, target);
            seed.Complete(false, [new("Temperature", Outcome.Verified, "ok")]);
            SignInPlan.Approve(seed, cpu, target, device.Probe(), "first", reapplySeconds: 5);
            using var initialLock = Lock();
            var services = new SignInServices(() => "next", () => true, () => new("unknown", "test", "test"),
                (_, _, _) => { countdowns++; return Task.FromResult(true); })
            {
                WaitForRepeat = clock.Wait,
                WaitForNextCheck = _ =>
                {
                    Check(++waits == 1 && countdowns == 0 && device.Count == 0, "Wait for the journal before the countdown");
                    initialLock.Dispose();
                    return Task.CompletedTask;
                }
            };
            w = new MainWindow(new Preferences(), true, cpu, device, simulatedJournal: Open(), simulatedSignIn: services);
            w.SignIn.IsChecked = true;
            w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
            Check(waits == 1 && countdowns == 1 && device.Count == 1 && device.LastRequest == target,
                "A temporary journal lock delays reservation without skipping or duplicating the sign-in request");
            device.Last = new(100);
            using (Lock())
            {
                w.RefreshAsync().GetAwaiter().GetResult();
                clock.NextInterval();
            }
            Check(device.Count == 1 && w.RepeatStatus.Text == "Waiting", "No dispatch while the journal is locked");
            clock.NextInterval();
            Check(device.Count == 2 && device.LastRequest == target && w.RepeatStatus.Text == "Running" && countdowns == 1,
                "The next interval revalidates the unlocked journal and restores the selected value once");
            device.Last = new(100);
            using (Lock()) clock.NextInterval();
            var other = Open();
            Check(other.BlockReason() == null && other.ApprovedFor(cpu)?.Targets == target,
                "The journal remains intact after another locked tick");
            other.PauseReapply(cpu);
            clock.NextInterval();
            Check(device.Count == 2 && countdowns == 1, "The retry cannot use cached permission after a pause");
        }
        finally
        {
            w?.Exit();
            File.Delete(path);
        }
    }

    private static void Rejection(int failedStep, bool duringSignIn, int seconds = 5)
    {
        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var target = new TuneRequest(84, -8);
        var journal = SessionJournal.Simulated();
        var calls = new List<AmdCommand>();
        int reject = 0;
        var device = AmdAdapter.Simulate(cpu, command =>
        {
            calls.Add(command);
            return calls.Count == reject ? 0xFFu : 1u;
        });
        new TuningSession(device, cpu, journal, () => null).Execute(target);
        var original = calls.ToArray();
        Check(original.Length == 3, "This AMD fixture has two temperature commands and one curve command");
        calls.Clear();
        SignInPlan.Approve(journal, cpu, target, device.Probe(), "first", reapplySeconds: seconds);
        var clock = new Clock();
        var notices = new List<string>();
        var services = new SignInServices(() => "next", () => true, () => new("unknown", "test", "test"),
            (_, _, _) => Task.FromResult(true)) { WaitForRepeat = clock.Wait, SimulatedNotification = notices.Add };
        var w = new MainWindow(new Preferences(), true, cpu, device, simulatedJournal: journal, simulatedSignIn: services);
        try
        {
            if (duringSignIn) reject = failedStep;
            w.SignIn.IsChecked = true;
            w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
            if (!duringSignIn)
            {
                calls.Clear();
                reject = failedStep;
                clock.Tick();
            }
            string when = seconds == 0 ? "one-shot sign-in" : duringSignIn ? "sign-in" : "repeat";
            bool thermalRejected = failedStep < 3;
            w.Surface.Measure(new Size(460, 680));
            w.Surface.Arrange(new Rect(0, 0, 460, 680));
            w.Surface.UpdateLayout();
            Check(calls.SequenceEqual(failedStep == 1 ? [original[0], original[2]] : original) &&
                journal.ApprovedFor(cpu)?.Targets == target && notices.Count == 1 &&
                !notices[0].Contains("is off") && w.ReapplyVoltage.IsChecked == true && w.ReapplyTemperature.IsChecked == true,
                $"AMD command {failedStep} rejected at {when} keeps both choices and attempts the other control");
            Check(ShowsBadge(thermalRejected ? w.VoltageRow : w.ThermalRow, "Accepted") &&
                ShowsBadge(thermalRejected ? w.ThermalRow : w.VoltageRow, "Failed"),
                $"AMD command {failedStep} rejected at {when} reports the two results separately");
            if (seconds == 0)
            {
                Check(clock.Delays.Count == 0, "A one-shot sign-in never schedules retries after a rejection");
                return;
            }
            calls.Clear();
            reject = 0;
            clock.Tick();
            clock.Tick();
            var remaining = thermalRejected ? original[2..] : original[..2];
            Check(calls.SequenceEqual(remaining.Concat(remaining)) && notices.Count == 1 &&
                journal.ApprovedFor(cpu)?.Targets == target && w.RepeatStatus.Text == "Running" &&
                w.StartupNotice.Text.Contains(thermalRejected ? "Temperature" : "Voltage"),
                $"After AMD rejection {failedStep} at {when}, only the unaffected control repeats");
            Check(SignInPlan.Reserve(journal, cpu, "later")?.Targets == target,
                "Both original values are still available at the next sign-in");
        }
        finally { w.Exit(); }
    }

    private static void ExitBeforeDispatch(bool intel, bool duringSignIn)
    {
        var cpu = intel ? new CpuIdentity("GenuineIntel", 6, 0xBD, 1, "Intel Core Ultra 7 258V")
            : new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var target = new TuneRequest(85);
        var journal = SessionJournal.Simulated();
        journal.Begin(cpu, target);
        journal.Complete(false, [new("Temperature", intel ? Outcome.Verified : Outcome.Accepted, "ok")]);
        int writes = 0;
        ulong thermal = 100UL << 16;
        ICpuAdapter device = intel ? new IntelAdapter(cpu, reg => reg switch
        {
            0xCE => 1UL << 30,
            0x1A2 => thermal,
            _ => throw new InvalidOperationException("Unexpected register on the 258V")
        }, (_, value) => { writes++; thermal = value; }) : AmdAdapter.Simulate(cpu, _ => { writes++; return 1u; });
        SignInPlan.Approve(journal, cpu, target, device.Probe(), "first", reapplySeconds: 5);
        var clock = new Clock();
        Action? interrupt = null;
        var services = new SignInServices(() => "next", () => true, () => new("unknown", "test", "test"),
            (_, _, _) => Task.FromResult(true)) { WaitForRepeat = clock.Wait, BeforeAutomaticCheck = () => interrupt?.Invoke() };
        var w = new MainWindow(new Preferences(), true, cpu, device, simulatedJournal: journal, simulatedSignIn: services);
        bool closed = false, enabled = false;
        w.Closed += (_, _) => closed = true;
        void Exit()
        {
            enabled = w.ExitButton.IsEnabled;
            if (duringSignIn) w.Exit();
            else w.ExitButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }
        try
        {
            w.SignIn.IsChecked = true;
            if (duringSignIn) interrupt = Exit;
            w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
            if (!duringSignIn)
            {
                Check(writes == (intel ? 1 : 2), "Applied the initial limit before the Exit test");
                writes = 0;
                thermal = 100UL << 16;
                interrupt = Exit;
                clock.Tick();
            }
            Check(enabled && closed && writes == 0 && clock.Delays.Count == (duringSignIn ? 0 : 1) &&
                journal.BlockReason() == null && journal.ApprovedFor(cpu)?.Targets == target &&
                SignInPlan.Reserve(journal, cpu, "next") == null,
                $"{cpu.Name} Exit during {(duringSignIn ? "sign-in" : "repeat")} preflight cancels unsent work and closes");
        }
        finally { if (!closed) w.Exit(); }
    }

    private static void InterruptDuringDispatch(bool exit)
    {
        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var target = new TuneRequest(84, -8);
        var journal = SessionJournal.Simulated();
        Action? interrupt = null;
        var calls = new List<AmdCommand>();
        var device = AmdAdapter.Simulate(cpu, command => { calls.Add(command); interrupt?.Invoke(); return 1u; });
        new TuningSession(device, cpu, journal, () => null).Execute(target);
        calls.Clear();
        SignInPlan.Approve(journal, cpu, target, device.Probe(), "first", reapplySeconds: 5);
        var clock = new Clock();
        var notices = new List<string>();
        var services = new SignInServices(() => "next", () => true, () => new("unknown", "test", "test"),
            (_, _, _) => Task.FromResult(true)) { WaitForRepeat = clock.Wait, SimulatedNotification = notices.Add };
        var w = new MainWindow(new Preferences(), true, cpu, device, simulatedJournal: journal, simulatedSignIn: services);
        bool closed = false, closedDuringWrite = false;
        w.Closed += (_, _) => closed = true;
        try
        {
            w.SignIn.IsChecked = true;
            w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
            var initial = calls.ToArray();
            Check(initial.Length == 3 && clock.Delays is [5], "Two limit commands and a curve command before interruption");
            interrupt = () =>
            {
                if (calls.Count != 5) return;
                if (exit) w.Exit();
                else w.ReapplySeconds.SelectedIndex = 2;
                closedDuringWrite = closed;
            };
            clock.Tick();
            Check(calls.Skip(3).SequenceEqual(initial.Take(2)) && !closedDuringWrite && closed == exit &&
                journal.BlockReason() == null && journal.ApprovedFor(cpu)?.Targets == target && notices.Count == 0,
                "The in-flight limit finishes and the unsent curve is cancelled without reporting a rejection");
            if (exit)
            {
                Check(clock.Delays is [5], "Exit closes without another interval");
                return;
            }
            Check(clock.Delays is [5, 10] && journal.ApprovedFor(cpu)?.ReapplySeconds == 10 &&
                w.ReapplySeconds.SelectedIndex == 2 && w.RepeatStatus.Text == "Running",
                "An interval change during the second limit command starts one ten-second delay");
            clock.Tick();
            Check(calls.Skip(5).SequenceEqual(initial) && notices.Count == 0 && clock.Delays is [5, 10, 10] &&
                w.RepeatStatus.Text == "Running", "The next interval writes both selected controls exactly once");
        }
        finally { if (!closed) w.Exit(); }
    }

    private static void CacheUnavailableAfterSleep()
    {
        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        var target = new TuneRequest(85);
        var journal = SessionJournal.Simulated();
        journal.Begin(cpu, target);
        journal.Complete(false, [new("Temperature", Outcome.Verified, "ok")]);
        bool cacheAvailable = true;
        int temperatureWrites = 0, voltageWrites = 0;
        ulong thermal = 100UL << 16;
        var device = new IntelAdapter(cpu, reg => reg switch
        {
            0xCE => 1UL << 30,
            0x1A2 => thermal,
            0x150 => 0,
            _ => throw new InvalidOperationException("Unexpected register")
        }, (reg, value) =>
        {
            if (reg == 0x1A2) { thermal = value; temperatureWrites++; }
            else if ((byte)(value >> 32) != 0x10) voltageWrites++;
            else if (!cacheAvailable && (byte)(value >> 40) == 2) throw new NotSupportedException("Cache unavailable.");
        });
        SignInPlan.Approve(journal, cpu, target, device.Probe(), "first", reapplySeconds: 5);
        var clock = new Clock();
        var services = new SignInServices(() => "next", () => true, () => new("unknown", "test", "test"),
            (_, _, _) => Task.FromResult(true)) { WaitForRepeat = clock.Wait };
        var w = new MainWindow(new Preferences(), true, cpu, device, simulatedJournal: journal, simulatedSignIn: services);
        try
        {
            w.SignIn.IsChecked = true;
            w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
            Check(w.VoltageRow.LinkSwitch.Visibility == Visibility.Visible && temperatureWrites == 1,
                "Both Intel voltage domains are available before sleep");
            ((DraftField)w.ThermalRow.DataContext).Text = "82";
            w.HandlePowerChangeAsync(PowerModes.Suspend).GetAwaiter().GetResult();
            cacheAvailable = false;
            thermal = 100UL << 16;
            w.HandlePowerChangeAsync(PowerModes.Resume).GetAwaiter().GetResult();
            Check(w.VoltageRow.LinkSwitch.Visibility == Visibility.Collapsed &&
                w.ThermalRow.DataContext is DraftField { Change: 82 } && w.DiscardButton.IsEnabled,
                "Losing Cache support on wake preserves a pending limit edit");
            clock.NextInterval();
            Check(temperatureWrites == 2 && voltageWrites == 0 && journal.LastFor(cpu) == target &&
                w.ThermalRow.DataContext is DraftField { Change: 82 } && w.RepeatStatus.Text == "Running",
                "Restores the selected temperature without sending the draft or touching voltage after Cache disappears");
        }
        finally { w.Exit(); }
    }

    private static void PauseAndExit()
    {
        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        var device = new IntelStub();
        var journal = SessionJournal.Simulated();
        var target = new TuneRequest(85);
        journal.Begin(cpu, target);
        journal.Complete(false, [new("Temperature", Outcome.Verified, "ok")]);
        SignInPlan.Approve(journal, cpu, target, device.Probe(), "first", reapplySeconds: 5);
        var clock = new Clock();
        Action? checking = null;
        var services = new SignInServices(() => "next", () => true, () => new("unknown", "test", "test"),
            (_, _, _) => Task.FromResult(true)) { WaitForRepeat = clock.Wait, BeforeAutomaticCheck = () => checking?.Invoke() };
        var w = new MainWindow(new Preferences(), true, cpu, device, simulatedJournal: journal, simulatedSignIn: services);
        bool closed = false;
        w.Closed += (_, _) => closed = true;
        w.SignIn.IsChecked = true;
        w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
        device.Last = new(100);
        checking = () =>
        {
            w.ReapplySwitch.IsChecked = false;
            w.ReapplySwitch.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            w.Exit();
        };
        clock.Tick();
        Check(closed && device.Count == 1 && journal.PausedFor(cpu) == target &&
            SignInPlan.Reserve(journal, cpu, "later") == null,
            "A pause followed immediately by Exit cancels this tick and remains paused at the next sign-in");
    }

    private static void RemoveStartup(bool paused, bool interrupted)
    {
        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var target = new TuneRequest(84, -8);
        var marker = Guid.NewGuid().ToString("N");
        var journal = new SessionJournal(null, () => marker, () => "tester");
        var device = AmdAdapter.Simulate(cpu, _ => 1);
        journal.Begin(cpu, target);
        journal.Complete(false, device.Apply(target));
        var selected = SignInPlan.Approve(journal, cpu, target, device.Probe(), "first", reapplySeconds: 10);
        if (paused) journal.PauseReapply(cpu);
        if (interrupted)
        {
            journal.Begin(cpu, new(80));
            journal.Complete(true, [new("Tctl", Outcome.Unknown, "lost reply")]);
        }
        bool startup = true, refuse = true;
        var services = new SignInServices(() => "next", () => startup, () => new("unknown", "test", "test"),
            (_, _, _) => throw new InvalidOperationException("No countdown on a manual launch"))
        {
            SetTaskEnabled = enabled =>
            {
                if (refuse) throw new UnauthorizedAccessException("Cannot delete startup task.");
                startup = enabled;
            }
        };
        var w = new MainWindow(new Preferences(), false, cpu, device, simulatedJournal: journal, simulatedSignIn: services);
        try
        {
            w.SignIn.IsChecked = true;
            w.RefreshAsync().GetAwaiter().GetResult();
            w.Navigate("Settings");
            w.SignIn.IsChecked = false;
            w.SignIn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(w.SignIn.IsChecked == true && w.StartupError.Text.Contains("Cannot delete") &&
                (paused ? journal.PausedFor(cpu) == target : journal.ApprovedFor(cpu) == selected),
                "A refused startup change retains the original active or paused choice");
            refuse = false;
            w.SignIn.IsChecked = false;
            w.SignIn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(!startup && (journal.BlockReason() != null) == interrupted &&
                journal.ApprovedFor(cpu) == null && journal.PausedFor(cpu) == null,
                "Removing startup clears consent without clearing a restart guard");
            w.SignIn.IsChecked = true;
            w.SignIn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            marker = Guid.NewGuid().ToString("N");
            Check(startup && journal.BlockReason() == null && SignInPlan.Reserve(journal, cpu, "later") == null &&
                journal.SavedFor(cpu) == target, "Restoring Windows startup after a restart cannot restore removed consent");
        }
        finally { w.Exit(); }
    }

    private static void IntelDrift(string scenario)
    {
        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        var target = new TuneRequest(85);
        var journal = SessionJournal.Simulated();
        var device = new IntelStub();
        journal.Begin(cpu, target);
        journal.Complete(false, [new("Temperature", Outcome.Verified, "ok")]);
        SignInPlan.Approve(journal, cpu, target, device.Probe(), "first", reapplySeconds: 5);
        var clock = new Clock();
        bool locked = false;
        var services = new SignInServices(() => "next", () => true, () => new("unknown", "test", "test"),
            (_, _, _) => Task.FromResult(true)) { WaitForRepeat = clock.Wait, DesktopReady = () => !locked };
        var w = new MainWindow(new Preferences(), true, cpu, device, simulatedJournal: journal, simulatedSignIn: services);
        try
        {
            w.SignIn.IsChecked = true;
            w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
            w.Surface.Measure(new Size(460, 680));
            w.Surface.Arrange(new Rect(0, 0, 460, 680));
            w.Surface.UpdateLayout();
            Check(device.Count == 1 && device.LastRequest == target, $"Applied the initial limit before {scenario}");
            switch (scenario)
            {
                case "link":
                    w.VoltageRow.LinkSwitch.IsChecked = false;
                    break;
                case "recheck":
                    w.Navigate("Settings");
                    w.RetryCheck.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    w.Navigate(null);
                    break;
                case "manual":
                    w.ThermalRow.Number.Text = "83";
                    w.ApplyDraftAsync().GetAwaiter().GetResult();
                    target = new(83);
                    Check(device.LastRequest == target && journal.ApprovedFor(cpu)?.Targets == target,
                        "A confirmed manual limit updates the selected value and the scheduled value together");
                    break;
                case "discard":
                    w.ThermalRow.Number.Text = "83";
                    Check(w.DiscardButton.IsEnabled, "An unsent temperature edit is pending before Discard");
                    w.DiscardButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    break;
                case "sleep":
                case "sleep with edit":
                    if (scenario == "sleep with edit")
                    {
                        w.ThermalRow.Number.Text = "83";
                        w.VoltageRow.Number.Text = "-17";
                    }
                    locked = true;
                    w.HandlePowerChangeAsync(PowerModes.Suspend).GetAwaiter().GetResult();
                    device.Last = new(100);
                    w.HandlePowerChangeAsync(PowerModes.Resume).GetAwaiter().GetResult();
                    clock.NextInterval();
                    Check(device.Count == 1 && w.RepeatStatus.Text == "Waiting",
                        "A resumed schedule waits for unlock before restoring the limit");
                    locked = false;
                    break;
            }
            device.Last = new(100);
            int before = device.Count;
            clock.NextInterval();
            w.Surface.UpdateLayout();
            Check(device.Count == before + 1 && device.LastRequest == target &&
                journal.ApprovedFor(cpu)?.Targets == target && journal.SavedFor(cpu) == target &&
                w.RepeatStatus.Text == "Running", $"Restores only the selected Intel limit after {scenario}");
            if (scenario == "sleep with edit")
                Check(w.ThermalRow.Number.Text == "83" && w.VoltageRow.Number.Text == "-17" &&
                    w.ApplyButton.IsEnabled && w.DiscardButton.IsEnabled,
                    "Unsent temperature and voltage edits survive sleep, unlock and a repeat without being applied");
        }
        finally { w.Exit(); }
    }
}
