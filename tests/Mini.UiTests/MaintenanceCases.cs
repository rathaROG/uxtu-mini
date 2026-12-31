using System.Windows;
using System.Windows.Threading;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Core.Amd;
using UxtuMini.Platform;

internal static class MaintenanceCases
{
    // Exercise the same callback as the installer listener, without publishing
    // or signalling any named event. Every window, adapter and journal is local.
    internal static int Run()
    {
        int checks = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            checks++;
        }

        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var target = new TuneRequest(83);
        SessionJournal Saved()
        {
            var journal = SessionJournal.Simulated();
            journal.Begin(cpu, target);
            journal.Complete(false, [new("Tctl", Outcome.Accepted, "ok"), new("cHTC", Outcome.Accepted, "ok")]);
            return journal;
        }

        async Task HiddenTray()
        {
            var journal = Saved();
            int writes = 0;
            var device = AmdAdapter.Simulate(cpu, _ => { writes++; return 1; });
            var now = new SignInEvidence("first", "a", true, null);
            var approval = SignInPlan.Approve(journal, cpu, target, device.Probe(), now, "bios");
            now = now with { Logon = "b" };
            var prompt = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken countdown = default;
            var services = new SignInServices(() => now, () => true, () => new("bios", "test", "test"),
                (_, token, _) => { countdown = token; return prompt.Task; });
            var prefs = new Preferences { StartInTray = true, CloseMode = "Tray" };
            var window = new MainWindow(prefs, true, cpu, device, simulatedJournal: journal, simulatedSignIn: services);
            bool closed = false;
            window.Closed += (_, _) => closed = true;
            window.Start();
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (!window.TrayAvailable) await Task.Delay(10, timeout.Token);
                Check(!window.IsVisible && countdown.CanBeCanceled, "Hidden tray launch entered a simulated countdown");
                await Task.Run(window.CloseForMaintenance);
                while (!closed) await Task.Delay(10, timeout.Token);
                prompt.SetResult(true);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(!window.TrayAvailable && countdown.IsCancellationRequested && writes == 0,
                    "Maintenance bypasses tray minimization and vetoes even a late countdown approval");
                Check(journal.ApprovedFor(cpu)?.Revision == approval.Revision && journal.SavedFor(cpu) == target &&
                    prefs.StartInTray && prefs.CloseMode == "Tray", "Closing preserves sign-in consent and preferences");
            }
            finally
            {
                prompt.TrySetResult(false);
                if (!closed) window.Exit();
            }
        }

        var frame = new DispatcherFrame();
        Exception? failure = null;
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async () =>
        {
            try { await HiddenTray(); }
            catch (Exception ex) { failure = ex; }
            finally { frame.Continue = false; }
        }));
        Dispatcher.PushFrame(frame);
        if (failure != null) throw new InvalidOperationException("Hidden maintenance exit", failure);

        // Simulate a click racing the worker notification, then a notification
        // arriving inside the modal. Even a late true result must be ignored.
        foreach (bool duringDialog in new[] { false, true })
        {
            var journal = Saved();
            int prompts = 0, restarts = 0, writes = 0;
            bool closed = false, dismissed = false;
            var reset = new ResetServices(owner =>
            {
                prompts++;
                var dialog = new ResetDialog
                {
                    Owner = owner, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -30000, Top = -30000, ShowActivated = false, Opacity = 0
                };
                dialog.Loaded += (_, _) => dialog.Dispatcher.InvokeAsync(() =>
                {
                    ((MainWindow)owner).CloseForMaintenance();
                    dismissed = !dialog.IsVisible;
                    if (!dismissed) dialog.Close();
                });
                dialog.ShowDialog();
                return true;
            }, () => { restarts++; return Task.CompletedTask; });
            var window = new MainWindow(new Preferences(), false, cpu,
                AmdAdapter.Simulate(cpu, _ => { writes++; return 1; }), simulatedJournal: journal, simulatedReset: reset)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Top = -30000, Left = -30000,
                ShowInTaskbar = false, ShowActivated = false, Opacity = 0
            };
            window.Closed += (_, _) => closed = true;
            window.Show();
            window.RefreshAsync().GetAwaiter().GetResult();
            ((DraftField)window.ThermalRow.DataContext).Text = "81";
            if (!duringDialog)
            {
                // Keep the dispatcher occupied until the callback has marked the window as stopping.
                Task.Run(window.CloseForMaintenance).GetAwaiter().GetResult();
                window.ApplyDraftAsync().GetAwaiter().GetResult();
            }
            window.ResetAsync().GetAwaiter().GetResult();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Check(closed && prompts == (duringDialog ? 1 : 0) && (!duringDialog || dismissed) &&
                restarts == 0 && writes == 0 && journal.SavedFor(cpu) == target,
                "A queued or modal confirmation cannot change CPU settings, clear values or restart during maintenance");
        }

        // Once the first thermal command is dispatched, the matching command
        // and journal completion must both finish before the adapter is released.
        {
            var journal = SessionJournal.Simulated();
            MainWindow? window = null;
            int writes = 0;
            bool closed = false, finished = false;
            var device = AmdAdapter.Simulate(cpu, _ =>
            {
                if (++writes == 1) window!.CloseForMaintenance();
                return 1;
            });
            window = new MainWindow(new Preferences(), false, cpu, device, simulatedJournal: journal);
            window.Closed += (_, _) =>
            {
                closed = true;
                finished = writes == 2 && journal.Successful(cpu) && journal.SavedFor(cpu) == target;
            };
            window.RefreshAsync().GetAwaiter().GetResult();
            ((DraftField)window.ThermalRow.DataContext).Text = "83";
            window.ApplyDraftAsync().GetAwaiter().GetResult();
            Check(closed && finished && writes == 2, "Maintenance exits exactly after the dispatched request completes");
        }
        return checks;
    }
}
