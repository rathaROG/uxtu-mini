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

internal sealed record SignInServices(Func<SignInEvidence?> Evidence, Func<bool> TaskEnabled,
    Func<PlatformDiagnostics> Diagnostics, Func<string, CancellationToken, bool, Action<string?>, Task<bool>> Countdown)
{
    internal SignInServices(Func<SignInEvidence?> evidence, Func<bool> enabled, Func<PlatformDiagnostics> diagnostics,
        Func<string, CancellationToken, bool, Task<bool>> countdown)
        : this(evidence, enabled, diagnostics, (targets, token, unverified, _) => countdown(targets, token, unverified)) { }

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

    // Limit this to read-only Windows queries. A timeout once the CPU adapter
    // starts must go through the journal's normal failure and recovery path.
    internal static T ReadSystemInfo<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is TimeoutException or System.Runtime.InteropServices.COMException or System.IO.IOException)
        {
            throw new SignInInfoUnavailableException(ex.Message);
        }
    }

    internal static SignInServices Windows { get; } = new(SignInEvidence.Read, StartupTask.IsEnabled,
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
    private SignInPlan? approval;
    private ReapplyChoices eligible = new(new());
    private bool signInChecked, updatingReapply, choosingReapply;
    private TuneRequest? pausedReapply;
    // A paused choice is a hint, never a dispatch plan. If any value or
    // capability changed, require a fresh selection instead of substituting it.
    private TuneRequest? PausedTargets => approval == null && SignInPlan.Matches(eligible.Targets, pausedReapply)
        ? pausedReapply : null;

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

    private void ReportSignIn(SignInPlan plan, IReadOnlyList<OperationResult> results, bool repeating)
    {
        if (plan.MatchesResults(plan.Targets, results))
        {
            if (repeating) SetRepeatProgress(null);
            else tray?.SetReapplyStatus(plan.Unverified ? TrayReapplyStatus.Accepted : TrayReapplyStatus.Applied);
            return;
        }
        bool unchanged = SignInPlan.NothingSent(results) || TuningSession.IsTransientBusy(results);
        var first = results.FirstOrDefault(r => r.Label == "Recovery") ??
            results.FirstOrDefault(r => r.Status == Outcome.Unknown) ??
            results.FirstOrDefault(r => r.Status is Outcome.NotSent or Outcome.Failed);
        string reason = first?.Message ?? first?.Detail ?? "Check the last request in Mini.";
        if (first?.Status == Outcome.Unknown && !reason.Contains("Restart Windows", StringComparison.OrdinalIgnoreCase))
            reason = "The write could not be confirmed. Restart Windows before trying again.";
        else if (results.Any(r => r.Status is Outcome.Accepted or Outcome.Verified))
            reason = "Only part of the request succeeded. " + reason;
        if (!unchanged) reason = SignInPlan.DisabledMessage + " " + reason;
        if (repeating)
        {
            FailRepeat(reason);
            return;
        }
        if (!unchanged) ReportAutomaticFailure(TrayReapplyStatus.Failed, reason);
        else if (reason.StartsWith(SignInPlan.DisabledMessage, StringComparison.Ordinal))
            ReportAutomaticFailure(TrayReapplyStatus.Disabled, reason);
        else ReportAutomaticFailure(TrayReapplyStatus.Skipped, "Mini skipped the sign-in request. " + reason);
    }

    private TuneRequest OfferedTargets()
    {
        var active = approval?.Targets ?? PausedTargets;
        var offsets = active?.Core != null || active?.Cache != null ? active! : eligible.Targets;
        return offsets with { Temperature = active?.Temperature ?? eligible.Targets.Temperature };
    }

    private bool StartupReady => SignIn.IsChecked == true && (simulated || schedulerAvailable);

    private bool CanStartReapply(TuneRequest targets) =>
        signInServices != null && !DiscardButton.IsEnabled && targets != new TuneRequest();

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
        RefreshWindowHeight();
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
        bool canEnable = StartupReady && !DiscardButton.IsEnabled;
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
        ReapplyInterval.IsEnabled = ShowSkipReminder.IsEnabled = unlocked && enabled;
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
            legacyVoltageReview ? "Apply voltage manually once after the upgrade to make it available here." :
            voltageNeedsReview ? "The last shutdown could not be verified. Apply voltage manually before enabling it here." :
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
        RefreshWindowHeight();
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
        if (Stopping || signInServices == null || updatingReapply || busy || suspended || checkingStartup)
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
                if (journal.BlockReason() is string block) throw new InvalidOperationException(block);
                if (journal.ApprovedFor(cpu) != previous) throw new InvalidOperationException("The saved request changed. Check again.");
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
                if (!simulated && SystemInfo.Conflict() is string conflict) throw new InvalidOperationException(conflict);
                var caps = fromReadback ? device.Probe() : device.ProbeFor(selected);
                var evidence = signInServices.Evidence();
                var diagnostics = signInServices.Diagnostics();
                if (generation != powerGeneration) throw new InvalidOperationException("Power changed. Check again.");
                return SignInPlan.Approve(journal, cpu, selected, caps, evidence, diagnostics.Bios, fromReadback,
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
            if (failure != null && !Stopping)
            {
                if ((refreshOnFailure || recheckPending) && !DiscardButton.IsEnabled) await RefreshAsync();
                ReapplySaveError(failure);
            }
        }
    }

    private async Task DisableReapplyAsync()
    {
        CancelCountdown(SignInPlan.DisabledMessage);
        resetToken = await WithJournal(() =>
        {
            if (journal.BlockReason() != null) return null;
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
            var plan = await WithJournal(() =>
            {
                if (journal.BlockReason() is string block) throw new InvalidOperationException(block);
                try
                {
                    if (journal.ApprovedFor(cpu) == null)
                    {
                        journal.CheckShutdown(cpu, signInServices.Evidence);
                        return null;
                    }
                    return SignInPlan.Reserve(journal, cpu, signInServices.Evidence());
                }
                finally { currentApproval = journal.ApprovedFor(cpu); }
            });
            if (Stopping || countdown != source) return;
            // Windows can launch the logon task while Welcome still owns input.
            // Keep this reservation without holding a lock, starting the clock
            // or running the time-limited preflight against a locked desktop.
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
            // RPC failures consume this sign-in but don't erase consent. A
            // confirmed missing task or changed BIOS still disarms the plan.
            (string Bios, bool Enabled, string? Conflict) Inspect() =>
                (signInServices.Diagnostics().Bios, signInServices.TaskEnabled(), simulated ? null : SystemInfo.Conflict());
            (string Bios, bool Enabled, string? Conflict) checks;
            try
            {
                checks = simulated ? Inspect() : await Task.Run(Inspect).WaitAsync(TimeSpan.FromSeconds(30), token);
            }
            catch (TimeoutException) when (!simulated)
            {
                throw new TimeoutException("Windows didn’t finish checking the sign-in task and BIOS in time.");
            }
            if (Stopping || countdown != source) return;
            await WithJournal(() =>
            {
                if (journal.BlockReason() is string block) throw new InvalidOperationException(block);
                try { plan.CheckEnvironment(journal, cpu, checks.Bios, checks.Enabled); }
                finally { currentApproval = journal.ApprovedFor(cpu); }
                return true;
            });
            if (Stopping || countdown != source) return;
            approval = plan;
            ShowReapply();
            if (checks.Conflict != null) throw new InvalidOperationException(checks.Conflict);

            bool Interrupted() => token.IsCancellationRequested || busy || suspended || Stopping || DiscardButton.IsEnabled;
            string? reason = null;
            var summary = SignInPlan.Describe(plan.Targets, intel);
            if (plan.ReapplySeconds > 0) summary += $"  ·  Reapply every {plan.ReapplySeconds} s";
            bool proceed = !Interrupted() && (prefs.ShowSkipReminder
                ? await signInServices.Countdown(summary, token, plan.Unverified, cause => reason = cause)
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
            if (await SubmitAsync(plan.Targets, plan, token) && !token.IsCancellationRequested)
                StartRepeating(plan);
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
            approval = currentApproval;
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
            if (countdown == source)
            {
                countdown = null;
                if (loadControls && !Stopping) await RefreshAsync();
            }
        }
    }

    private IReadOnlyList<OperationResult>? ApplyAtSignIn(SignInPlan plan, PlatformDiagnostics info,
        DriverState startupDriver, Func<bool> allowed, bool repeating)
    {
        if (journal.BlockReason() is string block) throw new InvalidOperationException(block);
        var savedPlan = journal.ApprovedFor(cpu);
        if (savedPlan == null) throw new InvalidOperationException(SignInPlan.DisabledMessage + " Sign-in settings changed.");
        if (savedPlan != plan) throw new InvalidOperationException("Sign-in settings changed.");
        var evidence = SignInServices.ReadSystemInfo(signInServices!.Evidence);
        string? reason = journal.CurrentBoot() != plan.Marker ||
            evidence != null && (evidence.Boot != plan.Boot || evidence.Logon != plan.Logon)
            ? "Windows session information changed." : plan.ApprovalProblem(journal, cpu);
        if (reason != null)
        {
            journal.SetApproval(cpu, null);
            throw new InvalidOperationException(SignInPlan.DisabledMessage + " " + reason);
        }
        if (evidence == null) throw new SignInInfoUnavailableException("Windows startup history is unavailable.");
        plan.CheckEnvironment(journal, cpu, info.Bios, SignInServices.ReadSystemInfo(signInServices.TaskEnabled));
        if (!allowed()) throw new InvalidOperationException("Cancelled before dispatch.");
        if (startupDriver == DriverState.Unavailable)
            throw new SignInInfoUnavailableException(startupDriver.Describe());
        if (startupDriver != DriverState.Ready)
            throw new InvalidOperationException(startupDriver.Describe());
        if (repeating && intel)
        {
            if (!simulated && SystemInfo.Conflict() is string conflict) throw new InvalidOperationException(conflict);
            var probe = device.ProbeFor(plan.Targets);
            if (probe.AccessBusy) throw new HardwareBusyException("Intel MSR interface busy.");
            if (AlreadyApplied(plan.Targets, probe)) return null;
        }
        return journal.DispatchApproved(cpu, plan, () => session.Execute(plan.Targets, allowed), repeating);
    }
}
