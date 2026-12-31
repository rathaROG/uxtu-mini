using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using UxtuMini.Core;
using UxtuMini.Platform;

namespace UxtuMini;

public partial class MainWindow
{
    // Only the process that completed the sign-in request can start a timer.
    private SignInPlan? appliedAtSignIn;
    private CancellationTokenSource? repeatDelay;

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

    private void DescribeRepeat()
    {
        ReapplySeconds.ToolTip = repeatDelay != null
            ? "Periodic reapply is running. Choose None to stop."
            : "Repeats start after Mini applies the selected values at sign-in. Choose None to apply only once.";
    }

    private void StopRepeating()
    {
        appliedAtSignIn = null;
        var pending = repeatDelay;
        repeatDelay = null;
        pending?.Cancel();
        DescribeRepeat();
    }

    private void StartRepeating(SignInPlan plan)
    {
        StopRepeating();
        if (Stopping || suspended || approval != plan || signInServices == null) return;
        appliedAtSignIn = plan;
        if (plan.ReapplySeconds == 0) return;
        repeatDelay = new CancellationTokenSource();
        DescribeRepeat();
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
                if (token.IsCancellationRequested || Stopping || suspended || approval != plan ||
                    DiscardButton.IsEnabled || !signInServices.DesktopReady()) return;
                if (busy || checkingStartup || updatingReapply || ReapplySeconds.IsDropDownOpen) continue;
                if (!await SubmitAsync(plan.Targets, plan, token, repeating: true)) return;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && !Stopping)
            {
                string message = "Periodic reapply stopped. " + ex.Message;
                Notice(message);
                tray?.SetReapplyStatus(TrayReapplyStatus.RepeatStopped, message);
            }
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

    private async void ChangeInterval(object sender, SelectionChangedEventArgs e)
    {
        int index = ReapplySeconds.SelectedIndex;
        if (!ready || Stopping || index < 0 || !ReapplySeconds.IsEnabled) return;
        int seconds = SignInPlan.RepeatIntervals[index];
        if (prefs.ReapplySeconds == seconds) return;
        prefs.ReapplySeconds = seconds;
        var previous = approval;
        bool reschedule = previous != null && previous == appliedAtSignIn;
        CancelCountdown("The reapply interval changed.");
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
                ReapplyStatus.Text = failure;
                ReapplyStatus.Visibility = Visibility.Visible;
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
