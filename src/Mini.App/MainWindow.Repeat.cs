using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using UxtuMini.Core;
using UxtuMini.Platform;

namespace UxtuMini;

public partial class MainWindow
{
    // Only the process that completed the countdown can start a timer.
    private SignInPlan? appliedAtSignIn;
    private CancellationTokenSource? repeatDelay;
    private bool checkingRepeat, rejectedTemperature, rejectedVoltage;
    private Action? pendingReapplyChange;
    private const string DesktopUnavailable = "Waiting for the Windows desktop to unlock.";
    private string? repeatWaitingReason, repeatStoppedReason;

    private void InitializeReapplyOptions()
    {
        ShowSkipReminder.IsChecked = prefs.ShowSkipReminder;
        foreach (int seconds in SignInPlan.RepeatIntervals)
            ReapplySeconds.Items.Add(seconds == 0 ? "None" : $"{seconds} seconds");
        RefreshReapplySeconds();
        DescribeRepeat();
    }

    private void RefreshReapplySeconds() =>
        ReapplySeconds.SelectedIndex = SignInPlan.RepeatIntervals.IndexOf(prefs.ReapplySeconds);

    private void ChangeSkipReminder(object sender, RoutedEventArgs e)
    {
        if (!ShowSkipReminder.IsEnabled || Stopping) return;
        // Choose the next countdown's visibility without interrupting this one.
        prefs.ShowSkipReminder = ShowSkipReminder.IsChecked == true;
        Save();
    }

    private (string Label, string Brush, string Tip) RepeatFeedback()
    {
        if (prefs.ReapplySeconds == 0)
            return ("", "SecondaryBrush", "Apply once at sign-in. Select an interval to repeat afterward.");
        if (repeatDelay != null)
            return repeatWaitingReason != null
                ? ("Waiting", "WarningBrush", repeatWaitingReason + " Mini will check again at the next interval.")
                : ("Running", "AccentBrush", "Periodic reapply is running. Choose None to stop.");
        if (repeatStoppedReason != null) return ("Stopped", "WarningBrush", repeatStoppedReason);
        if (approval != null) return ("Scheduled", "SecondaryBrush", "Starts after the countdown at your next sign-in.");
        if (PausedTargets != null) return ("Paused", "SecondaryBrush", "Turn on Apply at sign-in to resume at your next sign-in.");
        return ("Off", "SecondaryBrush", "Select the values to apply at sign-in first.");
    }

    private void DescribeRepeat()
    {
        var (label, brush, tip) = RepeatFeedback();
        bool expanded = ReapplyOptions.Visibility == Visibility.Visible;
        RepeatBadge.Visibility = ShowIf(expanded && label.Length > 0);
        RepeatStatus.Text = label;
        RepeatStatus.SetResourceReference(ForegroundProperty, brush);
        RepeatBadge.ToolTip = ReapplySeconds.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetItemStatus(ReapplySeconds, label);

        // A paused one-time request still has a selection.
        string header = expanded ? "" : label == "Stopped" ? label :
            ReapplySummary.Visibility == Visibility.Visible ? "Paused" : "";
        ReapplyHeaderBadge.Visibility = ShowIf(header.Length > 0);
        ReapplyHeaderStatus.Text = header;
        ReapplyHeaderStatus.SetResourceReference(ForegroundProperty, header == "Stopped" ? "WarningBrush" : "SecondaryBrush");
        ReapplyHeaderBadge.ToolTip = header == "Stopped" ? tip : null;
        System.Windows.Automation.AutomationProperties.SetItemStatus(ReapplySwitch, header);
        ReapplyPanel.Visibility = ShowIf(!controlsUnavailable || expanded || header.Length > 0);
    }

    private void SetRepeatProgress(string? waiting)
    {
        if (repeatDelay == null) return;
        repeatWaitingReason = waiting;
        DescribeRepeat();
        tray?.SetReapplyStatus(waiting == null ? TrayReapplyStatus.RepeatRunning : TrayReapplyStatus.RepeatWaiting);
    }

    private void StopRepeating(string? reason = null)
    {
        appliedAtSignIn = null;
        var pending = repeatDelay;
        repeatDelay = null;
        if (pending == null) return;
        repeatWaitingReason = null;
        repeatStoppedReason = reason;
        pending?.Cancel();
        DescribeRepeat();
        if (reason != null && !Stopping) tray?.SetReapplyStatus(TrayReapplyStatus.RepeatIdle);
    }

    private void FailRepeat(string reason)
    {
        StopRepeating();
        repeatStoppedReason = reason;
        DescribeRepeat();
        var message = reason.StartsWith(SignInPlan.DisabledMessage, StringComparison.Ordinal)
            ? reason : "Periodic reapply stopped. " + reason;
        ReportAutomaticFailure(TrayReapplyStatus.RepeatStopped, message);
    }

    private TuneRequest RepeatTargets(SignInPlan plan) => new(
        rejectedTemperature ? null : plan.Targets.Temperature,
        rejectedVoltage ? null : plan.Targets.Core,
        rejectedVoltage ? null : plan.Targets.Cache);

    // Only a confirmed manual success for the selected control lifts its
    // rejection. A partial AMD temperature pair must stay stopped.
    private void ResumeCorrectedControls(TuneRequest selected, IReadOnlyList<OperationResult> results)
    {
        static bool Succeeded(OperationResult step) => step.Status is Outcome.Verified or Outcome.Accepted;
        if (rejectedTemperature && selected.Temperature != null)
        {
            var thermal = results.Where(r => r.Domain == null && !FieldResult.IsGeneral(r));
            if (thermal.Any() && thermal.All(Succeeded)) rejectedTemperature = false;
        }
        if (rejectedVoltage && results.Any(r => r.Domain == VoltageDomain.Core && selected.Core != null ||
            r.Domain == VoltageDomain.Cache && selected.Cache != null) && results.Where(r => r.Domain != null).All(Succeeded))
            rejectedVoltage = false;
    }

    private static bool OnlyWaiting(IReadOnlyList<OperationResult> results) =>
        results.Any(r => r.TransientBusy) &&
        results.All(r => r.TransientBusy || r.Status is Outcome.Accepted or Outcome.Verified or Outcome.Skipped);

    private void ReportSignIn(SignInPlan plan, TuneRequest request, IReadOnlyList<OperationResult> results, bool repeating)
    {
        if (plan.MatchesResults(request, results))
        {
            if (repeating) SetRepeatProgress(null);
            return;
        }

        // Suppress a rejected control only in this process. A busy reply can
        // wait. An unknown write blocks both controls in the journal as well.
        var problem = results.FirstOrDefault(r => r.Status == Outcome.Unknown);
        bool unknown = problem != null;
        foreach (var step in results.Where(r => !r.TransientBusy && r.Status is Outcome.NotSent or Outcome.Failed))
        {
            problem ??= step;
            if (FieldResult.IsGeneral(step)) rejectedTemperature = rejectedVoltage = true;
            else if (step.Domain == null) rejectedTemperature = true;
            else rejectedVoltage = true;
        }
        if (unknown || problem == null && !results.Any(r => r.TransientBusy))
            rejectedTemperature = rejectedVoltage = true;
        problem ??= results.FirstOrDefault(r => r.TransientBusy);
        var reason = unknown ? "The write could not be confirmed. Restart Windows before trying again." :
            problem?.Message ?? problem?.Detail ?? "Mini could not confirm the requested settings.";
        if (plan.ReapplySeconds == 0)
        {
            ReportAutomaticFailure(SignInPlan.NothingSent(results) ? TrayReapplyStatus.Skipped : TrayReapplyStatus.Failed,
                (SignInPlan.NothingSent(results) ? "Mini skipped the sign-in request. " : "") + reason);
        }
        else if (RepeatTargets(plan) == new TuneRequest())
        {
            bool canCorrect = !unknown && problem != null && !FieldResult.IsGeneral(problem);
            FailRepeat(canCorrect ? reason + " Apply a working value manually to resume." : reason);
            // A field rejection ends the timer, but the countdown completed.
            // A manual correction can restart it without a second sign-in.
            if (canCorrect) appliedAtSignIn = plan;
        }
        else
        {
            string control = rejectedTemperature ? "Temperature" : "Voltage";
            ReportAutomaticFailure(TrayReapplyStatus.Failed,
                $"{control} stopped. {reason} The other setting will continue.");
            var waiting = results.FirstOrDefault(r => r.TransientBusy)?.Detail;
            if (repeating) SetRepeatProgress(waiting);
            else repeatWaitingReason = waiting;
        }
    }

    private void StartRepeating(SignInPlan plan, string? waiting = null)
    {
        StopRepeating();
        if (Stopping || approval != plan || signInServices == null) return;
        appliedAtSignIn = plan;
        if (RepeatTargets(plan) == new TuneRequest())
        {
            repeatStoppedReason ??= "Apply a working value manually to resume repeats.";
            DescribeRepeat();
            tray?.SetReapplyStatus(TrayReapplyStatus.RepeatStopped);
            return;
        }
        repeatStoppedReason = null;
        if (plan.ReapplySeconds == 0)
        {
            DescribeRepeat();
            tray?.SetReapplyStatus(plan.Unverified ? TrayReapplyStatus.Accepted : TrayReapplyStatus.Applied);
            return;
        }
        repeatDelay = new CancellationTokenSource();
        SetRepeatProgress(waiting);
        _ = RepeatAsync(plan, repeatDelay);
    }

    private async Task RepeatAsync(SignInPlan plan, CancellationTokenSource source)
    {
        var token = source.Token;
        try
        {
            // Wait after completion. Slow operations never overlap or accumulate
            // a backlog of requests while the dispatcher is unavailable.
            while (true)
            {
                await signInServices!.WaitForRepeat(plan.ReapplySeconds, token);
                if (token.IsCancellationRequested || Stopping) return;
                if (suspended || confirmingApply || confirmingReset || busy || checkingStartup || updatingReapply || ReapplySeconds.IsDropDownOpen) continue;
                if (approval != plan)
                {
                    StopRepeating("The selected CPU settings changed.");
                    return;
                }
                if (!signInServices.DesktopReady())
                {
                    SetRepeatProgress(DesktopUnavailable);
                    continue;
                }
                // CPU inputs and sign-in controls stay enabled throughout.
                // Other actions such as Reset can be temporarily disabled.
                var focused = IsKeyboardFocusWithin ? Keyboard.FocusedElement as UIElement : null;
                bool completed;
                checkingRepeat = true;
                try { completed = await SubmitAsync(RepeatTargets(plan), plan, token, repeating: true); }
                finally
                {
                    checkingRepeat = false;
                    var change = pendingReapplyChange;
                    pendingReapplyChange = null;
                    change?.Invoke();
                    FinishMaintenance();
                }
                if (!token.IsCancellationRequested && !Stopping && !suspended && IsActive &&
                    focused is { IsEnabled: true, IsVisible: true } &&
                    (Keyboard.FocusedElement == null || Keyboard.FocusedElement == this))
                    focused.Focus();
                if (!completed)
                {
                    if (!token.IsCancellationRequested && !Stopping && !suspended)
                        FailRepeat("Mini could not confirm the saved sign-in settings.");
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && !Stopping) FailRepeat(ex.Message);
        }
        finally
        {
            if (repeatDelay == source)
            {
                repeatDelay = null;
                appliedAtSignIn = null;
                DescribeRepeat();
            }
            source.Dispose();
        }
    }

    // Keep keyboard focus during the check. If the user actually changes
    // consent, veto any unsent request and serialize the save after completion.
    private void SaveWhenReady(Action save, bool addingTarget = false, bool changingStartup = false)
    {
        if (!checkingRepeat)
        {
            save();
            return;
        }
        if (pendingReapplyChange != null) return;
        var plan = approval;
        // A newly selected value must still be the one the user saw. Losing
        // an unrelated reading must never prevent pausing or removing consent.
        var offered = addingTarget ? OfferedTargets() : null;
        int generation = powerGeneration;
        pendingReapplyChange = () =>
        {
            ReapplyPanel.IsEnabled = true;
            bool samePlan = approval == plan || changingStartup && approval == null;
            // Finish a queued opt-out even when Exit follows it immediately.
            if (!closed && !maintenanceRequested && (!exitRequested || !addingTarget) &&
                !suspended && !busy && !checkingStartup && powerGeneration == generation &&
                samePlan && (offered == null || OfferedTargets() == offered && !DiscardButton.IsEnabled))
                save();
            else
            {
                if (!Stopping && repeatDelay != null)
                {
                    const string reason = "Mini couldn’t save the sign-in change. Check your selection and try again.";
                    if (approval == plan && plan != null) StartRepeating(plan);
                    else StopRepeating(reason);
                    Notice(reason);
                }
                RefreshReapplySeconds();
                if (changingStartup && !Stopping) _ = UpdateStartupAsync();
                ShowReapply();
            }
        };
        ReapplyPanel.IsEnabled = SignIn.IsEnabled = false;
        repeatDelay?.Cancel();
    }

    private void ChangeInterval(object sender, SelectionChangedEventArgs e)
    {
        int index = ReapplySeconds.SelectedIndex;
        if (!ready || Stopping || index < 0 || !ReapplySeconds.IsEnabled) return;
        int seconds = SignInPlan.RepeatIntervals[index];
        if (prefs.ReapplySeconds != seconds) SaveWhenReady(() => SaveInterval(seconds));
    }

    private async void SaveInterval(int seconds)
    {
        prefs.ReapplySeconds = seconds;
        var previous = approval;
        bool reschedule = previous != null && previous == appliedAtSignIn;
        StopRepeating("The reapply interval changed.");
        if (previous == null || RepeatTargets(previous) != new TuneRequest()) repeatStoppedReason = null;
        DescribeRepeat();
        if (previous == null)
        {
            // The interval is only a draft until a target is explicitly selected.
            Save();
            return;
        }
        var updated = previous with { Revision = Guid.NewGuid(), ReapplySeconds = prefs.ReapplySeconds };
        updatingReapply = true;
        Busy(true, "Saving sign-in settings…");
        string? failure = null;
        try
        {
            resetToken = await WithJournal(() =>
            {
                if (journal.BlockReason() is string block) throw new InvalidOperationException(block);
                if (journal.ApprovedFor(cpu) != previous)
                    throw new InvalidOperationException("The saved request changed. Check again.");
                journal.SetApproval(cpu, updated);
                return journal.ResetToken(cpu);
            });
            approval = updated;
            if (countdownPlan == previous && countdown is { IsCancellationRequested: false } current)
            {
                countdownPlan = updated;
                SignInCountdown.UpdateSummary(current.Token, CountdownSummary(updated));
            }
            Save();
            if (reschedule) StartRepeating(updated);
        }
        catch (Exception ex)
        {
            prefs.ReapplySeconds = previous.ReapplySeconds;
            // The old interval remains protected. Recheck it under the writer
            // lock at the next tick, unless the user asked to stop repeating.
            if (reschedule && seconds > 0 && SessionJournal.Busy(ex))
                StartRepeating(previous, ex.Message);
            else if (reschedule) repeatStoppedReason = "Mini could not save the new interval. " + ex.Message;
            RefreshReapplySeconds();
            failure = ex.Message;
        }
        finally
        {
            updatingReapply = false;
            Busy(false);
            if (recheckPending && !suspended) await RefreshAsync();
            if (failure != null && !Stopping)
            {
                ReapplySaveError(failure);
            }
        }
    }

    private TuneRequest ChangedIntelTargets(TuneRequest targets)
    {
        static bool Matches(int? target, ControlRange control) => target is not int value ||
            control.Allows(value) && control.Current == value && (value >= 0 || control.ExactOffset);
        Capabilities probe;
        try { probe = device.ProbeFor(targets); }
        catch (Exception ex) when (ex is not HardwareBusyException &&
            ex is System.IO.IOException or TimeoutException or InvalidOperationException)
        {
            // The combined drift check failed. Independent validation will
            // still require a readable control before sending either target.
            return targets;
        }
        if (probe.AccessBusy) throw new HardwareBusyException(probe.Temperature.Unavailable ?? "CPU interface busy.");
        return new(Matches(targets.Temperature, probe.Temperature) ? null : targets.Temperature,
            Matches(targets.Core, probe.Core) ? null : targets.Core,
            Matches(targets.Cache, probe.Cache) ? null : targets.Cache);
    }
}
