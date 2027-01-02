using System.Windows;
using System.Windows.Controls;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Core.Amd;
using UxtuMini.Platform;
using static Program;

internal static class RepeatBadgeCases
{
    internal static void Run()
    {
        Exercise(intel: true);
        Exercise(intel: false);
        Exercise(intel: false, duringBegin: true);
    }

    private static void Exercise(bool intel, bool duringBegin = false)
    {
        var cpu = intel ? new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H")
            : new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var target = new TuneRequest(84, -8, intel ? -8 : null);
        string marker = Guid.NewGuid().ToString("N");
        Action? edit = null;
        // The journal gets its writable boot marker just before dispatch.
        var journal = new SessionJournal(null, () => { if (duringBegin) edit?.Invoke(); return marker; },
            () => "tester", () => marker);
        var stub = new IntelStub();
        int commands = 0;
        ICpuAdapter device = intel ? stub : AmdAdapter.Simulate(cpu, _ => { commands++; return 1u; });
        int Writes() => intel ? stub.Count : commands;
        new TuningSession(device, cpu, journal, () => null).Execute(target);
        SignInPlan.Approve(journal, cpu, target, device.Probe(), "first", reapplySeconds: 5);
        stub.Last = null;
        var ticks = new Queue<TaskCompletionSource>();
        var notices = new List<string>();
        var services = new SignInServices(() => "next", () => true,
            () => new("A", "test", "test"), (_, _, _) => Task.FromResult(true))
        {
            BeforeAutomaticCheck = () => { if (!duringBegin) edit?.Invoke(); },
            WaitForRepeat = (_, _) => { var tick = new TaskCompletionSource(); ticks.Enqueue(tick); return tick.Task; },
            SimulatedNotification = notices.Add
        };
        var w = new MainWindow(new Preferences(), true, cpu, device, simulatedJournal: journal, simulatedSignIn: services);
        try
        {
            w.SignIn.IsChecked = true;
            w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
            w.Surface.Measure(new Size(w.Width, w.Height));
            w.Surface.Arrange(new Rect(0, 0, w.Width, w.Height));
            w.Surface.UpdateLayout();
            string status = intel ? "Verified" : "Accepted";
            string scenario = $"{cpu.Name} edit during {(duringBegin ? "Begin" : "preflight")}";
            string? before = journal.ResetToken(cpu);
            int sent = Writes();
            Check(before != null && ShowsBadge(w.VoltageRow, status) && ShowsBadge(w.ThermalRow, status) && ticks.Count == 1,
                $"Both sign-in badges before {scenario}");

            edit = () => w.ThermalRow.Number.Text = "81";
            ticks.Dequeue().SetResult();
            edit = null;
            w.Surface.UpdateLayout();
            int expected = sent + (intel ? 0 : 3);
            Check(w.RepeatStatus.Text == "Running" && ticks.Count == 1 && Writes() == expected &&
                journal.LastFor(cpu) == target && notices.Count == 0, $"Only approved values stay in effect after {scenario}");
            Check(w.ThermalRow.Number.Text == "81" && w.DiscardButton.IsEnabled &&
                w.ThermalRow.ResultBadge.Visibility == Visibility.Collapsed && ShowsBadge(w.VoltageRow, status),
                $"Only the edited temperature loses its badge after {scenario}");
            w.DiscardButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            w.Surface.UpdateLayout();
            Check(w.ThermalRow.Number.Text == "84" && ShowsBadge(w.ThermalRow, status) && ShowsBadge(w.VoltageRow, status) &&
                Writes() == expected && ticks.Count == 1, $"Discard restores both original badges after {scenario}");
        }
        finally { w.Exit(); }
    }
}
