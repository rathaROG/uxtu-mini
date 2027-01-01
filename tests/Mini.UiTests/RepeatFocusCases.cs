using System.Windows;
using System.Windows.Input;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Core.Amd;
using UxtuMini.Core.Intel;
using UxtuMini.Platform;
using static Program;

internal static class RepeatFocusCases
{
    internal static void Run()
    {
        Exercise(intel: true);
        Exercise(intel: false);
        Exercise(intel: false, editDuringDispatch: true);
        Exercise(intel: true, editBeforeDispatch: true);
    }

    private static void Exercise(bool intel, bool editDuringDispatch = false, bool editBeforeDispatch = false)
    {
        var cpu = intel ? new CpuIdentity("GenuineIntel", 6, 0xBD, 1, "Intel Core Ultra 7 258V")
            : new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var target = intel ? new TuneRequest(84) : new TuneRequest(Core: -8);
        var first = new SignInEvidence("boot", "first", true, null);
        var journal = SessionJournal.Simulated();
        journal.Begin(cpu, target);
        journal.Complete(false, intel ? [new("Temperature", Outcome.Verified, "ok")]
            : [new("Curve", Outcome.Accepted, "ok", VoltageDomain.Core)]);

        int reads = 0, writes = 0;
        bool busy = false;
        Action? beforeDispatch = null, duringDispatch = null;
        ulong thermal = 100UL << 16;
        ICpuAdapter device = intel
            ? new IntelAdapter(cpu, reg =>
            {
                reads++;
                if (busy) throw new HardwareBusyException("MSR busy");
                return reg == 0xCE ? 1UL << 30 : thermal;
            }, (_, value) => { writes++; thermal = value; })
            : AmdAdapter.Simulate(cpu, _ =>
            {
                writes++;
                duringDispatch?.Invoke();
                return busy ? 0xFCu : 1u;
            });
        SignInPlan.Approve(journal, cpu, target, device.Probe(), first, "A", reapplySeconds: 5);
        var pending = new Queue<TaskCompletionSource>();
        var services = new SignInServices(() => first with { Logon = "next" }, () => true,
            () => { beforeDispatch?.Invoke(); return new("A", "test", "test"); }, (_, _, _) => Task.FromResult(true))
        {
            WaitForRepeat = (_, _) =>
            {
                var tick = new TaskCompletionSource();
                pending.Enqueue(tick);
                return tick.Task;
            }
        };
        var w = new MainWindow(new Preferences(), true, cpu, device, simulatedJournal: journal, simulatedSignIn: services);
        try
        {
            w.SignIn.IsChecked = true;
            w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
            w.Surface.Measure(new Size(w.Width, w.Height));
            w.Surface.Arrange(new Rect(0, 0, w.Width, w.Height));
            w.Surface.UpdateLayout();
            if (intel)
                Check(w.ReapplyOptions.Visibility == Visibility.Visible && w.ReapplyVoltage.Visibility == Visibility.Collapsed &&
                    w.ReapplyTemperature.Visibility == Visibility.Visible && w.ReapplyTemperatureValue.Text == "84 °C",
                    "Lunar Lake keeps the approved temperature and omits the unsupported voltage switch");
            if (!editBeforeDispatch && !editDuringDispatch)
            {
                foreach (var control in new FrameworkElement[] { w.ReapplySwitch,
                    intel ? w.ReapplyTemperature : w.ReapplyVoltage, w.ShowSkipReminder, w.ReapplySeconds, w.SignIn })
                {
                    if (control == w.SignIn) w.Navigate("Settings");
                    FocusManager.SetFocusedElement(w, control);
                    bool lost = false;
                    control.IsEnabledChanged += (_, e) => lost |= e.NewValue is false;
                    control.LostFocus += (_, _) => lost = true;
                    control.LostKeyboardFocus += (_, _) => lost = true;
                    foreach (bool contention in new[] { true, false })
                    {
                        busy = contention;
                        var before = (reads, writes);
                        pending.Dequeue().SetResult();
                        w.Surface.UpdateLayout();
                        Check(!lost && control.IsEnabled && FocusManager.GetFocusedElement(w) == control &&
                            pending.Count == 1 && (intel ? reads > before.reads : writes == before.writes + 1) &&
                            w.RepeatStatus.Text == (busy ? "Waiting" : "Running"),
                            $"{cpu.Name} keeps {control.Name} focused throughout a repeat (busy={busy})");
                    }
                }
                w.Navigate(null);
            }
            var input = (intel ? w.ThermalRow : w.VoltageRow).Number;
            string original = intel ? "84" : "-8";
            // Never activate a native window. A transient IsEnabled=false would
            // evict keyboard focus even if a tick restored it before returning.
            FocusManager.SetFocusedElement(w, input);
            input.Select(1, 1);
            bool interrupted = false;
            input.IsEnabledChanged += (_, e) => interrupted |= e.NewValue is false;
            input.LostFocus += (_, _) => interrupted = true;
            input.LostKeyboardFocus += (_, _) => interrupted = true;
            bool Focused() => !interrupted && input.IsEnabled && FocusManager.GetFocusedElement(w) == input;
            Check(Focused() && input.Text == original && pending.Count == 1,
                $"{cpu.Name} has a focused, bound input before checking the editor");

            if (editBeforeDispatch)
            {
                thermal = 100UL << 16;
                var token = journal.ResetToken(cpu);
                beforeDispatch = () => input.SelectedText = "9";
                pending.Dequeue().SetResult();
                beforeDispatch = null;
                w.Surface.UpdateLayout();
                Check(Focused() && input.Text == "89" && input.DataContext is DraftField { Change: 89, Result: null } &&
                    writes == 1 && pending.Count == 0 && journal.ResetToken(cpu) == token && w.RepeatStatus.Text == "Stopped",
                    "Typing during preflight cancels a repeat before it can restore a drifted Intel temperature");
                return;
            }

            if (editDuringDispatch)
            {
                // The approved -8 command has left Mini. Model an edit while
                // the worker is waiting for firmware to acknowledge it.
                duringDispatch = () =>
                {
                    input.SelectedText = "10";
                    input.Select(1, 2);
                };
                pending.Dequeue().SetResult();
                duringDispatch = null;
                w.Surface.UpdateLayout();
                Check(Focused() && input.Text == "-10" && input.SelectionStart == 1 && input.SelectedText == "10" &&
                    input.DataContext is DraftField { Change: -10, Result: null } &&
                    w.DiscardButton.IsEnabled && w.ApplyButton.IsEnabled,
                    "Completing an AMD repeat preserves the in-flight edit and selection without labelling it accepted");
                Check(writes == 2 && pending.Count == 0 && w.RepeatStatus.Text == "Stopped" &&
                    journal.SavedFor(cpu) == target && journal.LastFor(cpu) == target,
                    "The original request completes but the edit stops subsequent writes and stays out of the journal");
                return;
            }

            foreach (bool contention in new[] { true, false })
            {
                busy = contention;
                var before = (reads, writes);
                pending.Dequeue().SetResult();
                w.Surface.UpdateLayout();
                Check(pending.Count == 1 && w.RepeatStatus.Text == (busy ? "Waiting" : "Running") &&
                    (intel ? reads > before.reads && writes == before.writes : writes == before.writes + 1),
                    $"{cpu.Name} checks the approved setting while the editor is focused (busy={busy})");
                Check(Focused() && input.Text == original && input.SelectionStart == 1 && input.SelectionLength == 1,
                    $"{cpu.Name} repeat preserves focus and selected digit (busy={busy})");
            }

            if (intel)
            {
                thermal = 100UL << 16;
                pending.Dequeue().SetResult();
                w.Surface.UpdateLayout();
                Check(writes == 2 && pending.Count == 1 && Focused() && input.Text == original &&
                    input.SelectionStart == 1 && input.SelectedText == "4",
                    "Restoring drifted Intel temperature preserves focus and selected digit");
            }

            // Replace the selected digit through the actual two-way binding.
            // A timer callback already queued before the edit must do nothing.
            input.SelectedText = "9";
            var draft = (DraftField)input.DataContext;
            var last = (reads, writes);
            pending.Dequeue().SetResult();
            w.Surface.UpdateLayout();
            Check(Focused() && input.Text == (intel ? "89" : "-9") && input.DataContext == draft &&
                draft.Edited && draft.Text == input.Text && w.DiscardButton.IsEnabled && w.ApplyButton.IsEnabled &&
                last == (reads, writes) && pending.Count == 0 && journal.SavedFor(cpu) == target,
                $"{cpu.Name} keeps the edit and cancels queued work without touching the device or saved values");
        }
        finally { w.Exit(); }
    }
}
