using System.Windows;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Platform;
using static Program;

internal static class RepeatLinkCases
{
    internal static void Run()
    {
        foreach (bool linked in new[] { true, false })
        {
            Exercise(linked, afterWrite: false);
            Exercise(linked, afterWrite: true);
        }
    }

    private static void Exercise(bool linked, bool afterWrite)
    {
        var cpu = new CpuIdentity("GenuineIntel", 6, 94, 3, "Intel Core i7-6700HQ");
        var target = new TuneRequest(84, -8, linked ? -8 : -12);
        var first = new SignInEvidence("boot", "first", true, null);
        var journal = SessionJournal.Simulated();
        var device = new IntelStub();
        new TuningSession(device, cpu, journal, () => null).Execute(target);
        SignInPlan.Approve(journal, cpu, target, device.Probe(), first, "A", reapplySeconds: 5);
        var ticks = new Queue<TaskCompletionSource>();
        var services = new SignInServices(() => first with { Logon = "next" }, () => true,
            () => new("A", "test", "test"), (_, _, _) => Task.FromResult(true))
        {
            WaitForRepeat = (_, _) => { var tick = new TaskCompletionSource(); ticks.Enqueue(tick); return tick.Task; }
        };
        Action? onCheck = null;
        var w = new MainWindow(new Preferences(), true, cpu, device,
            () => { onCheck?.Invoke(); return DriverState.Ready; }, simulatedJournal: journal, simulatedSignIn: services);
        try
        {
            w.SignIn.IsChecked = true;
            w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
            w.Surface.Measure(new Size(w.Width, w.Height));
            w.Surface.Arrange(new Rect(0, 0, w.Width, w.Height));
            w.Surface.UpdateLayout();
            var link = w.VoltageRow.LinkSwitch;
            var plan = journal.ApprovedFor(cpu);
            int sent = device.Count;
            Check(link.IsEnabled && link.IsChecked == linked && plan != null && ticks.Count == 1,
                "Intel repeat starts with the expected cache mode");
            Check(w.ReapplyVoltageLabel.Text == "Voltage offset" &&
                w.ReapplyVoltageValue.Text == (linked ? "−8 mV" : "Core −8 mV  ·  Cache −12 mV"),
                "The sign-in card groups equal offsets and explicitly identifies different Intel targets");

            // Drift forces a write unless the click arrives in preflight.
            // The second driver check runs during the post-write refresh.
            var drifted = target with { Temperature = 99 };
            device.Last = drifted;
            int checks = 0;
            onCheck = () => { if (++checks == (afterWrite ? 2 : 1)) link.IsChecked = !linked; };
            ticks.Dequeue().SetResult();
            w.Surface.UpdateLayout();
            string scenario = $"{(linked ? "Unlink" : "Link")} during repeat {(afterWrite ? "refresh" : "preflight")}";
            Check(link.IsChecked == !linked && w.CachePanel.Visibility == (linked ? Visibility.Visible : Visibility.Collapsed) &&
                !w.DiscardButton.IsEnabled, $"{scenario} takes effect on the first click without editing offsets");
            Check(ticks.Count == 0 && w.RepeatStatus.Text == "Stopped" && journal.ApprovedFor(cpu) == plan &&
                journal.SavedFor(cpu) == target && device.Count == sent + (afterWrite ? 1 : 0) &&
                device.Last == (afterWrite ? target : drifted), $"{scenario} stops repeats and never writes new values");
            Check(w.ReapplyVoltageValue.Text == (linked ? "Core −8 mV  ·  Cache −8 mV" : "Core −8 mV  ·  Cache −12 mV"),
                $"{scenario} does not imply a change to the approved targets");
        }
        finally { w.Exit(); }
    }
}
