using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Core.Amd;
using UxtuMini.Platform;

internal static class ResetRestartCases
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            count++;
        }

        // Inspect arguments only. Never start a process or call the Windows restart service.
        var command = ResetServices.RestartCommand();
        Check(command.FileName == Path.Combine(Environment.SystemDirectory, "shutdown.exe") &&
            command.ArgumentList.SequenceEqual(["/r", "/t", "0"]) && !command.UseShellExecute &&
            command.CreateNoWindow && command.Arguments.Length == 0,
            "The Windows restart uses a fixed system path and no force-close flag or implied force timeout");

        // This isolated dialog only returns a bool. Exercise both real buttons off-screen.
        foreach (bool accept in new[] { false, true })
        {
            var dialog = new ResetDialog
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -30000, Top = -30000, ShowActivated = false
            };
            bool fallback = false;
            dialog.Loaded += (_, _) =>
            {
                var button = accept ? dialog.RebootButton : dialog.CancelButton;
                ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
                dialog.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                {
                    if (dialog.IsVisible) { fallback = true; dialog.Close(); }
                }));
            };
            Check((dialog.ShowDialog() == true) == accept && !fallback,
                "The modal returns approval only through Reboot and reset");
        }

        foreach (var scenario in new[] { "cancel", "stale", "blocked", "accepted", "declined", "countdown" })
        {
            int prompts = 0, restarts = 0, writes = 0;
            bool clearedFirst = false;
            var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
            var journal = SessionJournal.Simulated();
            var target = new TuneRequest(83, -8);
            var now = new SignInEvidence("first", "a", true, null);
            var device = AmdAdapter.Simulate(cpu, _ => { writes++; return 1; });
            journal.Begin(cpu, target);
            journal.Complete(false, [new("Temperature", Outcome.Accepted, "ok"),
                new("Curve", Outcome.Accepted, "ok", VoltageDomain.Core)]);
            var plan = SignInPlan.Approve(journal, cpu, target, device.Probe(), now, "A");
            var reset = new ResetServices(_ =>
            {
                prompts++;
                if (scenario == "stale") journal.PauseReapply(cpu);
                if (scenario == "blocked") journal.Begin(cpu, new(80));
                return scenario != "cancel";
            }, () =>
            {
                restarts++;
                clearedFirst = journal.BlockReason() == null && journal.SavedFor(cpu) == null &&
                    journal.ApprovedFor(cpu) == null && journal.PausedFor(cpu) == null && journal.LastFor(cpu) == null;
                return scenario == "declined" ? Task.FromException(new InvalidOperationException("Restart refused.")) :
                    Task.CompletedTask;
            });
            MainWindow? window = null;
            var services = new SignInServices(() => now, () => true, () => new("A", "test", "test"),
                (_, _, _) =>
                {
                    window!.ResetAsync().GetAwaiter().GetResult();
                    return Task.FromResult(true);
                });
            window = new MainWindow(new Preferences(), scenario == "countdown", cpu, device,
                simulatedJournal: journal, simulatedSignIn: services, simulatedReset: reset);
            window.SignIn.IsChecked = true;
            if (scenario == "countdown")
            {
                now = now with { Logon = "b" };
                window.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
            }
            else
            {
                window.RefreshAsync().GetAwaiter().GetResult();
                ((DraftField)window.ThermalRow.DataContext).Text = "81";
                window.ResetAsync().GetAwaiter().GetResult();
            }
            Check(prompts == 1 && writes == 0 && window.SignIn.IsChecked == true,
                $"{scenario} confirms once without tuning or changing startup");
            if (scenario == "cancel")
                Check(restarts == 0 && journal.ApprovedFor(cpu) == plan && journal.SavedFor(cpu) == target &&
                    window.DiscardButton.IsEnabled && window.ResetButton.IsEnabled,
                    "Cancel preserves saved targets, reapply and pending edits");
            else if (scenario is "stale" or "blocked")
                Check(restarts == 0 && journal.SavedFor(cpu) == target &&
                    (scenario == "stale" ? journal.PausedFor(cpu) == target : journal.BlockReason() != null) &&
                    window.StartupNotice.Text.Contains("Couldn’t reset"), "Never request a reboot after a failed reset");
            else
            {
                Check(restarts == 1 && clearedFirst && !window.ResetButton.IsEnabled && !window.ApplyButton.IsEnabled &&
                    window.ReapplySwitch.IsChecked == false && window.StartupNotice.Text.Contains("cleared"),
                    $"{scenario} clears the journal before requesting one reboot and leaves no stale approval");
                if (scenario == "declined")
                    Check(window.StartupNotice.Text.Contains("Restart Windows manually") &&
                        window.StartupNotice.Text.Contains("Restart refused"), "Restart refusal is visible after a successful reset");
                window.ResetAsync().GetAwaiter().GetResult();
                Check(prompts == 1 && restarts == 1, "An already cleared journal cannot trigger a second reboot");
            }
            window.Close();
        }

        foreach (var scenario in new[] { "pending", "unknown", "completed", "changed" })
        {
            var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
            string marker = Guid.NewGuid().ToString("N");
            var now = new SignInEvidence("first", "a", true, null);
            var journal = new SessionJournal(null, () => marker, () => "tester") { Evidence = () => now };
            if (scenario != "pending")
            {
                journal.Begin(cpu, new(83, -8));
                journal.Complete(false, [new("Temperature", Outcome.Accepted, "ok"),
                    new("Curve", Outcome.Accepted, "ok", VoltageDomain.Core)]);
            }
            if (scenario != "completed")
            {
                journal.Begin(cpu, new(Core: -12));
                if (scenario == "unknown")
                    journal.Complete(true, [new("Curve", Outcome.Unknown, "timeout", VoltageDomain.Core)]);
            }

            int prompts = 0, restarts = 0, writes = 0;
            bool clearedFirst = false;
            var reset = new ResetServices(_ =>
            {
                prompts++;
                if (scenario == "changed") journal.Begin(cpu, new(81));
                return true;
            }, () =>
            {
                restarts++;
                clearedFirst = journal.BlockReason() == null && journal.SavedFor(cpu) == null &&
                    journal.InterruptedVoltage(cpu) == null && !journal.VoltageNeedsReview(cpu) && journal.OffsetsCleared(cpu);
                return scenario == "unknown" ? Task.FromException(new InvalidOperationException("Restart refused.")) :
                    Task.CompletedTask;
            });
            var services = new SignInServices(() => now, () => true, () => new("A", "test", "test"),
                (_, _, _) => throw new InvalidOperationException("Unexpected countdown"));
            var window = new MainWindow(new Preferences(), false, cpu,
                AmdAdapter.Simulate(cpu, _ => { writes++; return 1; }),
                simulatedJournal: journal, simulatedSignIn: services, simulatedReset: reset);
            if (scenario != "completed")
            {
                window.RefreshAsync().GetAwaiter().GetResult();
                Check(window.ResetButton.ToolTip is string reason && reason.Contains("Restart Windows"),
                    "Disabled Reset explains the same-boot restart requirement");
                window.ResetAsync().GetAwaiter().GetResult();
                Check(!window.ResetButton.IsEnabled && prompts == 0 && restarts == 0 && journal.BlockReason() != null,
                    "A same-boot interrupted request cannot be reset even by invoking the handler directly");
            }
            marker = Guid.NewGuid().ToString("N");
            now = new("second", "b", false, now.Boot);
            window.RefreshAsync().GetAwaiter().GetResult();
            Check(window.ResetButton.IsEnabled && window.VoltageWarning.Visibility == Visibility.Visible &&
                journal.VoltageNeedsReview(cpu) && writes == 0, $"{scenario} offers Reset after the crash");
            window.ResetAsync().GetAwaiter().GetResult();
            if (scenario == "changed")
                Check(prompts == 1 && restarts == 0 && journal.BlockReason() != null &&
                    window.StartupNotice.Text.Contains("Couldn’t reset") && writes == 0,
                    "A new same-boot write invalidates recovery consent and prevents the restart");
            else
            {
                Check(prompts == 1 && restarts == 1 && clearedFirst && writes == 0 &&
                    !window.ResetButton.IsEnabled && !window.ApplyButton.IsEnabled &&
                    window.VoltageWarning.Visibility == Visibility.Collapsed &&
                    window.VoltageRow.Number.Text == "" && window.ThermalRow.Number.Text == "",
                    $"{scenario} clears the review before requesting a restart without applying a value");
                if (scenario == "unknown")
                    Check(window.StartupNotice.Text.Contains("Restart refused."), "A restart failure cannot revive the warning");
                marker = Guid.NewGuid().ToString("N");
                now = new("third", "c", true, now.Boot);
                window.RefreshAsync().GetAwaiter().GetResult();
                Check(!journal.VoltageNeedsReview(cpu) && window.VoltageWarning.Visibility == Visibility.Collapsed &&
                    !window.ResetButton.IsEnabled && !window.ApplyButton.IsEnabled && writes == 0,
                    "The review stays cleared on a later clean startup");
            }
            window.Close();
        }
        return count;
    }
}
