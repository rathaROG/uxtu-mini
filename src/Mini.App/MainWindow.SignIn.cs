using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using UxtuMini.Core;
using UxtuMini.Platform;

namespace UxtuMini;

internal sealed record SignInServices(Func<string> Logon, Func<bool> TaskEnabled,
    Func<PlatformDiagnostics> Diagnostics, Func<string, CancellationToken, bool, Action<string?>, Task<bool>> Countdown)
{
    internal SignInServices(Func<string> logon, Func<bool> enabled, Func<PlatformDiagnostics> diagnostics,
        Func<string, CancellationToken, bool, Task<bool>> countdown)
        : this(logon, enabled, diagnostics, (targets, token, unverified, _) => countdown(targets, token, unverified)) { }

    // Simulations supply their own scheduler, desktop state and clock.
    internal Action<bool> SetTaskEnabled { get; init; } =
        static _ => throw new InvalidOperationException("Sign-in startup is unavailable.");
    internal Func<bool> DesktopReady { get; init; } = static () => true;
    internal Func<CancellationToken, Task> WaitForNextCheck { get; init; } =
        static token => Task.Delay(TimeSpan.FromSeconds(1), token);
    internal Func<CancellationToken, Action<string?>, Task<bool>> WaitForShift { get; init; } =
        static (_, _) => Task.FromResult(false);
    internal Func<int, CancellationToken, Task> WaitForRepeat { get; init; } =
        static (seconds, token) => Task.Delay(TimeSpan.FromSeconds(seconds), token);
    internal Action<string>? SimulatedNotification { get; init; }

    internal Action? BeforeAutomaticCheck { get; init; }
    internal Func<string?>? Conflict { get; init; }

    internal static SignInServices Windows { get; } = new(SignInIdentity.Read, StartupTask.IsEnabled,
        SystemInfo.Diagnostics, (targets, token, unverified, skipped) =>
            SignInCountdown.RunAsync(targets, token, unverified, skipped))
        { SetTaskEnabled = StartupTask.SetEnabled, DesktopReady = SignInCountdown.DesktopReady,
            WaitForShift = SignInCountdown.WaitForShiftAsync };
}

public partial class MainWindow
{
    private readonly bool startupLaunch;
    private readonly SignInServices? signInServices;
    private CancellationTokenSource? countdown;
    private SignInPlan? countdownPlan;
    private SignInPlan? approval;
    private ReapplyChoices eligible = new(new());
    private bool signInChecked, updatingReapply, choosingReapply;
    private TuneRequest? pausedReapply;
    private TuneRequest? PausedTargets => approval == null ? pausedReapply : null;

    private string? Conflict() => simulated ? signInServices?.Conflict?.Invoke() : SystemInfo.Conflict(cpu);

    private string? countdownReason;
    private void CancelCountdown(string reason)
    {
        StopRepeating(reason);
        if (countdown is not { IsCancellationRequested: false } current) return;
        countdownReason = reason;
        current.Cancel();
    }

    private void Notice(string? message)
    {
        StartupNotice.Text = message;
        StartupNotice.Visibility = ShowIf(!string.IsNullOrEmpty(message));
    }

    private void ReapplyOff(string reason)
    {
        Notice(reason);
        tray?.SetReapplyStatus(TrayReapplyStatus.Disabled, reason);
    }

    private void ReportResume(Capabilities caps, TuneRequest saved)
    {
        var changed = new List<string>();
        void Compare(string name, int? expected, ControlRange control)
        {
            if (expected is int value && (control.Current != value || value < 0 && !control.ExactOffset)) changed.Add(name);
        }
        Compare("temperature", saved.Temperature, caps.Temperature);
        if (saved.Core < 0) Compare("core voltage", saved.Core, caps.Core);
        if (saved.Cache < 0) Compare("cache voltage", saved.Cache, caps.Cache);
        if (changed.Count == 0) return;
        string message = intel
            ? $"Check {string.Join(" and ", changed)} after sleep. The saved values could not be confirmed."
            : "AMD settings may have reset during sleep. Mini did not reapply them.";
        Notice(message);
        tray?.SetReapplyStatus(TrayReapplyStatus.Check, message);
    }

    private readonly ReapplyNotification reapplyNotification = new();

    private void ReportAutomaticFailure(TrayReapplyStatus status, string message)
    {
        if (Stopping) return;
        Notice(message);
        bool shown = false;
        if (simulated) signInServices?.SimulatedNotification?.Invoke(message);
        else if (!suspended) shown = reapplyNotification.Show(message);
        // A popup covers ordinary failures. TrayFeedback also queues a hidden
        // warning when approval is lost or Windows needs a restart.
        tray?.SetReapplyStatus(status, message, notify: !shown);
    }

    private TuneRequest OfferedTargets()
    {
        var active = approval?.Targets ?? PausedTargets;
        var offsets = active?.Core != null || active?.Cache != null ? active! : eligible.Targets;
        return offsets with { Temperature = active?.Temperature ?? eligible.Targets.Temperature };
    }

    private bool StartupReady => SignIn.IsChecked == true && (simulated || schedulerAvailable);

    private bool CanStartReapply(TuneRequest targets) =>
        signInServices != null && !controlsUnavailable && !DiscardButton.IsEnabled && targets != new TuneRequest();

    private string OffsetSummary(TuneRequest targets)
    {
        if (targets.Core is int core)
        {
            if (!intel) return $"{DraftField.Format(core)} steps";
            if (targets.Cache == core && draft?.Split == false) return $"{DraftField.Format(core)} mV";
        }
        // A single domain or a split pair must remain explicit, even when
        // the user has since changed Link cache in the editor.
        return SignInPlan.Describe(targets with { Temperature = null }, intel);
    }

    private string PausedSummary(TuneRequest selected)
    {
        var parts = new List<string>();
        if (selected.Core != null || selected.Cache != null) parts.Add(OffsetSummary(selected));
        if (selected.Temperature is int temperature) parts.Add($"{temperature} °C");
        parts.Add(prefs.ReapplySeconds > 0 ? $"Every {prefs.ReapplySeconds} seconds" : "Once");
        return string.Join("  ·  ", parts);
    }

    private void ReapplySaveError(string message)
    {
        ReapplyStatus.Text = message;
        ReapplyStatus.Visibility = ReapplyPanel.Visibility = Visibility.Visible;
    }

    private void ShowReapply()
    {
        if (!ready) return;
        var active = approval?.Targets;
        var shown = active ?? PausedTargets;
        bool thermal = shown?.Temperature != null;
        bool voltage = shown?.Core != null || shown?.Cache != null;
        var targets = OfferedTargets();
        bool available = targets != new TuneRequest();
        bool unlocked = (!busy || checkingRepeat) && !suspended && !checkingStartup && !updatingReapply;
        bool canEnable = StartupReady && !controlsUnavailable && !DiscardButton.IsEnabled;
        bool enabled = active != null || choosingReapply;
        // Keep consent visible and removable if the driver or a capability
        // disappears. Only PausedTargets can be restored by the master switch.
        var paused = enabled ? null : PausedTargets ?? (controlsUnavailable ? pausedReapply : null);
        ReapplyOptions.Visibility = ShowIf(enabled);
        ReapplyHeader.MinHeight = enabled ? 39 : 53;
        ReapplySummary.Text = paused == null ? "" : PausedSummary(paused);
        ReapplySummary.Visibility = ShowIf(paused != null);
        ReapplyTemperature.Visibility = ShowIf(thermal || capabilities?.Temperature.Available == true);
        ReapplyVoltage.Visibility = ShowIf(voltage || capabilities?.Core.Available == true || capabilities?.Cache.Available == true);
        // Keep the user's click visible until the journal confirms or rejects it.
        if (!updatingReapply && pendingReapplyChange == null)
        {
            ReapplySwitch.IsChecked = enabled;
            ReapplyTemperature.IsChecked = thermal;
            ReapplyVoltage.IsChecked = voltage;
        }
        ResetButton.IsEnabled = !busy && unlocked && resetToken != null;
        ResetButton.ToolTip = resetToken == null ? resetBlockedReason ?? "No saved CPU settings to clear." :
            "Clear Mini’s saved CPU values and sign-in selections, then restart Windows.";
        ReapplySwitch.IsEnabled = unlocked && (enabled || CanStartReapply(targets));
        ReapplyTemperature.IsEnabled = unlocked && enabled && (thermal || canEnable && targets.Temperature != null);
        ReapplyVoltage.IsEnabled = unlocked && enabled && (voltage || canEnable && (targets.Core != null || targets.Cache != null));
        ShowSkipReminder.IsEnabled = unlocked && enabled;
        ReapplyInterval.IsEnabled = unlocked && enabled && resetBlockedReason == null;
        ReapplySecondsLabel.Opacity = ReapplySeconds.Opacity = ReapplyInterval.IsEnabled ? 1 : .5;
        DescribeRepeat();
        ReapplyTemperatureValue.Text = targets.Temperature is int t ? $"{t} °C" : "";
        ReapplyVoltageLabel.Text = intel ? "Voltage offset" : "Curve Optimizer";
        ReapplyVoltageValue.Text = OffsetSummary(targets);
        ReapplyHelp.Text = controlsUnavailable ? "No tuning controls are currently available." :
            checkingStartup ? "Checking Windows sign-in…" :
            DiscardButton.IsEnabled ? "Apply or discard your changes first." :
            !StartupReady && enabled ? "Check Windows sign-in in Settings." :
            !StartupReady && available ? "Turning this on also starts Mini with Windows." :
            paused != null ? "" :
            targets.Temperature == null && SavedLimitAction != null ? "Confirm the saved limit to use it at sign-in." :
            eligible.Inexact ? "Mini can’t reproduce the current voltage exactly. Apply a supported offset first." :
            eligible.FromReadback ? "Voltage is read from the CPU. Select it only if you’ve tested these offsets." :
            !available ? "Apply your values manually before selecting them here." :
            choosingReapply && active == null ? "Mini will start with Windows. Select only values you’ve tested for stability." :
            enabled && !voltage && ReapplyVoltage.IsEnabled ? "Select voltage only after testing its stability." : "";
        ReapplyHelp.Visibility = ShowIf(ReapplyHelp.Text.Length > 0);
        System.Windows.Automation.AutomationProperties.SetHelpText(ReapplySwitch,
            string.Join(" ", new[] { ReapplySummary.Text, ReapplyHelp.Text }.Where(text => text.Length > 0)));
        ReapplyStatus.Visibility = Visibility.Collapsed;
        SignIn.IsEnabled = unlocked && pendingReapplyChange == null && (simulated || schedulerAvailable);
    }

    private bool schedulerAvailable;
    private void SetReapply(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { IsEnabled: true } toggle)
            SaveWhenReady(() => SaveReapply(toggle == ReapplySwitch), addingTarget: toggle.IsChecked == true);
        else ShowReapply();
    }

    private async void SaveReapply(bool master)
    {
        if (closed || maintenanceRequested || signInServices == null || updatingReapply || busy || suspended || checkingStartup)
        {
            ShowReapply();
            return;
        }
        bool pausing = master && ReapplySwitch.IsChecked != true;
        bool starting = master && !pausing;
        var targets = OfferedTargets();
        if ((starting && (approval != null || !CanStartReapply(targets))) ||
            (!master && approval == null && !choosingReapply))
        {
            ShowReapply();
            return;
        }

        bool running = appliedAtSignIn != null && appliedAtSignIn == approval;
        CancelCountdown("Sign-in settings changed.");
        int generation = powerGeneration;
        bool canAdd = StartupReady && !DiscardButton.IsEnabled;
        bool refreshOnFailure = false;
        updatingReapply = true;
        Busy(true, "Saving sign-in settings…");
        string? failure = null;
        try
        {
            // Only an explicit switch-on may register Mini. Pausing and editing
            // individual selections never change the Windows startup task.
            if (starting && !StartupReady)
            {
                failure = await UpdateStartupAsync(true);
                if (Stopping || failure != null) return;
                if (suspended || generation != powerGeneration)
                    throw new InvalidOperationException("Power changed. Check again.");
            }
            if (master && approval == null && (pausing || PausedTargets == null))
            {
                // Starting Mini alone does not authorize either CPU setting.
                choosingReapply = !pausing;
                repeatStoppedReason = null;
                return;
            }

            var selected = master
                ? (pausing ? new TuneRequest() : PausedTargets!)
                : new TuneRequest(ReapplyTemperature.IsChecked == true ? targets.Temperature : null,
                    ReapplyVoltage.IsChecked == true ? targets.Core : null,
                    ReapplyVoltage.IsChecked == true ? targets.Cache : null);
            bool adding = selected != new TuneRequest() && !SignInPlan.Matches(approval?.Targets, selected);
            if (adding && !master && !canAdd) return;
            bool fromReadback = eligible.FromReadback && (selected.Core != null || selected.Cache != null);
            refreshOnFailure = fromReadback || master;
            var previous = approval;
            SignInPlan? SaveSelection()
            {
                string? block = journal.BlockReason();
                if (block != null && adding) throw new InvalidOperationException(block);
                var saved = journal.ApprovedFor(cpu);
                if (block == null && saved?.ApprovalProblem(journal, cpu) != null) saved = null;
                if (saved != previous) throw new InvalidOperationException("The saved request changed. Check again.");
                if (pausing)
                {
                    journal.PauseReapply(cpu);
                    return null;
                }
                if (!adding)
                {
                    var reduced = selected == new TuneRequest() ? null :
                        previous! with { Revision = Guid.NewGuid(), Targets = selected };
                    journal.SetApproval(cpu, reduced);
                    return reduced;
                }
                if (master && journal.PausedFor(cpu) != selected)
                    throw new InvalidOperationException("The saved selection changed. Check again.");
                if (!signInServices.TaskEnabled() || driverCheck() != DriverState.Ready)
                    throw new InvalidOperationException("Check startup and PawnIO before enabling Apply at sign-in.");
                if (Conflict() is string conflict) throw new InvalidOperationException(conflict);
                var added = SignInPlan.Added(previous?.Targets, selected);
                var caps = fromReadback ? device.Probe() : device.ProbeFor(added);
                if (generation != powerGeneration) throw new InvalidOperationException("Power changed. Check again.");
                return SignInPlan.Approve(journal, cpu, selected, caps, signInServices.Logon(), fromReadback,
                    prefs.ReapplySeconds);
            }

            // Reducing or pausing a selection never needs a sensor or driver.
            (SignInPlan? Plan, string? Token) SaveAndCapture() => (SaveSelection(), journal.ResetToken(cpu));
            (approval, resetToken) = adding ? await RunExclusive(SaveAndCapture) : await WithJournal(SaveAndCapture);
            pausedReapply = pausing ? previous?.Targets : null;
            choosingReapply = approval == null && !pausing;
            repeatStoppedReason = null;
            tray?.SetReapplyStatus(approval == null ? TrayReapplyStatus.Off : TrayReapplyStatus.Enabled);
            if (fromReadback) eligible = eligible with { FromReadback = false };
            Notice(null);
        }
        catch (Exception ex) { failure = ex.Message; }
        finally
        {
            updatingReapply = false;
            Busy(false);
            ShowReapply();
            if ((refreshOnFailure && failure != null || recheckPending) && !Stopping)
                await RefreshAsync(keepEdits: true);
            if (running && approval != null && !Stopping) StartRepeating(approval);
            if (failure != null && !Stopping)
                ReapplySaveError(approval == null ? failure :
                    $"{failure} Still selected: {SignInPlan.Describe(approval.Targets, intel)}.");
        }
    }

    private async Task DisableReapplyAsync()
    {
        CancelCountdown(SignInPlan.DisabledMessage);
        resetToken = await WithJournal(() =>
        {
            // Removing consent is allowed even with an unresolved write.
            // SetApproval leaves the restart guard and the attempted request intact.
            journal.BlockReason();
            if (journal.ApprovedFor(cpu) != null || journal.PausedFor(cpu) != null)
                journal.SetApproval(cpu, null);
            return journal.ResetToken(cpu);
        });
        approval = null;
        repeatStoppedReason = null;
        pausedReapply = null;
        choosingReapply = false;
        tray?.SetReapplyStatus(TrayReapplyStatus.Off);
    }

    // The protected journal shares the machine-wide writer mutex. Reserving
    // a logon does not probe a device or wait for the local sensor reader.
    private Task<T> WithJournal<T>(Func<T> work) => simulated
        ? Task.FromResult(work()) : Task.Run(() => SystemInfo.Exclusive(work));

    // No repeat interval is trusted until we have the protected selection.
    // Wait outside the writer mutex and retry only sharing/lock contention.
    private async Task<T> WithSignInJournal<T>(Func<T> work, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return await WithJournal(work); }
            catch (Exception ex) when (SessionJournal.Busy(ex))
            {
                tray?.SetReapplyStatus(TrayReapplyStatus.Waiting);
                await signInServices!.WaitForNextCheck(token);
            }
        }
    }

    private string CountdownSummary(SignInPlan plan)
    {
        var summary = SignInPlan.Describe(plan.Targets, intel);
        return plan.ReapplySeconds > 0 ? $"{summary}  ·  Reapply every {plan.ReapplySeconds} s" : summary;
    }

    internal async Task RunSignInAsync(bool loadControls = false)
    {
        if (!startupLaunch || signInChecked || signInServices == null || Stopping || suspended) return;
        signInChecked = true;
        using var source = new CancellationTokenSource();
        countdownReason = null;
        countdown = source;
        var token = source.Token;
        SignInPlan? currentApproval = null;
        try
        {
            var plan = await WithSignInJournal(() =>
            {
                if (journal.BlockReason() is string block) throw new InvalidOperationException(block);
                if (journal.ApprovedFor(cpu) == null) return null;
                try { return SignInPlan.Reserve(journal, cpu, signInServices.Logon()); }
                finally { currentApproval = journal.ApprovedFor(cpu); }
            }, token);
            if (Stopping || countdown != source) return;
            countdownPlan = plan;
            // Windows can launch the logon task while Welcome still owns input.
            // Keep this reservation without holding a lock, starting the clock
            // or sending a request against a locked desktop.
            if (plan != null && !signInServices.DesktopReady())
            {
                approval = plan;
                Notice("Waiting for your Windows desktop before starting the countdown.");
                tray?.SetReapplyStatus(TrayReapplyStatus.Waiting);
                do
                {
                    await signInServices.WaitForNextCheck(token);
                    token.ThrowIfCancellationRequested();
                } while (!signInServices.DesktopReady());
                Notice(null);
                tray?.SetReapplyStatus(TrayReapplyStatus.Enabled);
            }
            if (loadControls)
            {
                loadControls = false;
                await RefreshAsync();
                if (Stopping || countdown != source) return;
            }
            if (plan == null)
            {
                if (StartupNotice.Visibility != Visibility.Visible)
                    tray?.SetReapplyStatus(currentApproval == null ? TrayReapplyStatus.Off : TrayReapplyStatus.Enabled);
                return;
            }
            // A locked journal can delay this check past an interval edit.
            // Revalidate the revision we saved without adopting outside edits.
            bool Interrupted() => token.IsCancellationRequested || Stopping;
            bool stillSelected;
            do
            {
                if (Interrupted() || countdownPlan == null) return;
                plan = countdownPlan;
                stillSelected = await WithSignInJournal(() => journal.BlockReason() == null &&
                    journal.ApprovedFor(cpu) == plan, token);
                while (!Interrupted() && updatingReapply) await signInServices.WaitForNextCheck(token);
            } while (plan != countdownPlan);
            if (!stillSelected || Interrupted()) return;
            approval = plan;
            ShowReapply();

            string? reason = null;
            bool proceed = !Interrupted() && (prefs.ShowSkipReminder
                ? await signInServices.Countdown(CountdownSummary(plan), token, plan.Unverified, cause => reason = cause)
                : await signInServices.WaitForShift(token, cause => reason = cause));
            if (!proceed || Interrupted())
            {
                if (Stopping || countdown != source) return;
                if (Interrupted()) reason = countdownReason ?? "Mini was interrupted.";
                string message = reason == null ? "You skipped this sign-in request." : "Mini skipped the sign-in request. " + reason;
                Notice(message);
                tray?.SetReapplyStatus(reason == null ? TrayReapplyStatus.UserSkipped : TrayReapplyStatus.Skipped, message);
                return;
            }
            // Wait for any interval save, recheck or wake. Only a protected
            // interval edit by this window can advance the reserved revision.
            while (!Interrupted() && (busy || suspended || !signInServices.DesktopReady()))
                await signInServices.WaitForNextCheck(token);
            if (!Interrupted() && countdownPlan is { } selected &&
                await SubmitAsync(selected.Targets, selected, token) && !token.IsCancellationRequested)
                StartRepeating(selected, repeatWaitingReason);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (Stopping || countdown != source) return;
            string message = "Mini skipped the sign-in request. " + (countdownReason ?? "Mini was interrupted.");
            Notice(message);
            tray?.SetReapplyStatus(TrayReapplyStatus.Skipped, message);
        }
        catch (Exception ex)
        {
            if (Stopping || countdown != source) return;
            approval = countdownPlan ?? currentApproval;
            ShowReapply();
            if (approval == null && ex.Message.StartsWith(SignInPlan.DisabledMessage, StringComparison.Ordinal))
                ReportAutomaticFailure(TrayReapplyStatus.Disabled, ex.Message);
            else if (approval != null && !token.IsCancellationRequested)
                ReportAutomaticFailure(TrayReapplyStatus.Skipped, "Mini skipped the sign-in request. " + ex.Message);
            else
            {
                Notice("Mini skipped the sign-in request. " + ex.Message);
                tray?.SetReapplyStatus(TrayReapplyStatus.Skipped, ex.Message);
            }
        }
        finally
        {
            countdownPlan = null;
            if (countdown == source)
            {
                countdown = null;
                if (loadControls && !Stopping) await RefreshAsync();
            }
        }
    }

}
