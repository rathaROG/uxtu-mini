using System;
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
    // Only the process that completed the sign-in request can start a timer.
    private SignInPlan? appliedAtSignIn;
    private CancellationTokenSource? repeatDelay;
    private bool checkingRepeat, linkChangedDuringRepeat;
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
        if (countdown != null) CancelCountdown("The skip reminder changed.");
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
        if (approval != null) return ("Scheduled", "SecondaryBrush", "Starts after Mini applies these values at your next sign-in.");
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

        // A paused one-time request still has a selection. A failed repeat
        // may have lost approval, collapsing the row containing its status.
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

    private void StartRepeating(SignInPlan plan)
    {
        StopRepeating();
        if (Stopping || suspended || approval != plan || signInServices == null) return;
        appliedAtSignIn = plan;
        repeatStoppedReason = null;
        if (plan.ReapplySeconds == 0)
        {
            DescribeRepeat();
            tray?.SetReapplyStatus(plan.Unverified ? TrayReapplyStatus.Accepted : TrayReapplyStatus.Applied);
            return;
        }
        repeatDelay = new CancellationTokenSource();
        SetRepeatProgress(null);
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
                if (token.IsCancellationRequested || Stopping || suspended) return;
                if (approval != plan || DiscardButton.IsEnabled)
                {
                    StopRepeating("The selected CPU settings changed.");
                    return;
                }
                if (confirmingReset || busy || checkingStartup || updatingReapply || ReapplySeconds.IsDropDownOpen) continue;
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
                try { completed = await SubmitAsync(plan.Targets, plan, token, repeating: true); }
                finally
                {
                    checkingRepeat = false;
                    linkChangedDuringRepeat = false;
                    var change = pendingReapplyChange;
                    pendingReapplyChange = null;
                    change?.Invoke();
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
            // A rejected write can remove approval. The user's request to
            // change Windows startup still stands in that case.
            bool samePlan = approval == plan || changingStartup && approval == null;
            if (!Stopping && !suspended && !busy && !checkingStartup && powerGeneration == generation &&
                samePlan && (offered == null || OfferedTargets() == offered && !DiscardButton.IsEnabled))
                save();
            else
            {
                if (!Stopping && repeatDelay != null)
                {
                    const string reason = "Mini couldn’t save the sign-in change. Check your selection and try again.";
                    StopRepeating(reason);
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
        CancelCountdown("The reapply interval changed.");
        repeatStoppedReason = null;
        DescribeRepeat();
        if (previous == null)
        {
            // The interval is only a draft until a target is explicitly selected.
            Save();
            return;
        }
        int generation = powerGeneration;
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
            Save();
            if (reschedule && generation == powerGeneration) StartRepeating(updated);
        }
        catch (Exception ex)
        {
            prefs.ReapplySeconds = previous.ReapplySeconds;
            if (reschedule) repeatStoppedReason = "Mini could not save the new interval. " + ex.Message;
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

    private static bool AlreadyApplied(TuneRequest targets, Capabilities caps)
    {
        static bool Matches(int? target, ControlRange control) => target is not int value ||
            control.Allows(value) && control.Current == value && (value >= 0 || control.ExactOffset);
        return Matches(targets.Core, caps.Core) && Matches(targets.Cache, caps.Cache) &&
            Matches(targets.Temperature, caps.Temperature);
    }
}
