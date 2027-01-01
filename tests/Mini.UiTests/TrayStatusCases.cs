using System.Reflection;
using System.Runtime.InteropServices;
using UxtuMini.Platform;

internal static class TrayStatusCases
{
    // No tray, HWND, shell calls or live notifications.
    internal static int Run()
    {
        int checks = 0;
        void Check(bool success, string name)
        {
            if (!success) throw new InvalidOperationException("Tray feedback: " + name);
            checks++;
        }

        var feedback = new TrayFeedback();
        Check(feedback.Tip == "UXTU Mini" && feedback.Warning(true) == null, "startup");
        var tips = new HashSet<string>();
        foreach (var status in Enum.GetValues<TrayReapplyStatus>())
        {
            var item = new TrayFeedback();
            item.Update(status, "Boot changed.", hidden: true);
            Check(tips.Add(item.Tip) && item.Tip.StartsWith("UXTU Mini") && item.Tip.Length < 64,
                $"distinct tooltip fits balloon title for {status}");
            if (status is TrayReapplyStatus.Off or TrayReapplyStatus.Enabled or TrayReapplyStatus.Disabled)
                Check(item.Tip.Contains("Apply at sign-in"), $"tray status names the sign-in switch for {status}");
            bool warning = status is TrayReapplyStatus.Skipped or TrayReapplyStatus.Failed or
                TrayReapplyStatus.Disabled or TrayReapplyStatus.Check or TrayReapplyStatus.RepeatStopped;
            Check(item.Warning(true) == (warning ? "Boot changed." : null), $"only hidden problems notify for {status}");
            Check(item.Warning(false) == null && item.Warning(true) == null,
                $"opening Mini cancels a pending warning for {status}");
            item.Update(status, "Other issue.", hidden: false);
            Check(item.Warning(true) == null, $"visible result stays silent when minimized for {status}");
        }

        feedback.Update(TrayReapplyStatus.Accepted, null, true);
        Check(feedback.Tip.Contains("unverified"), "firmware acceptance is labelled unverified");
        feedback.Update(TrayReapplyStatus.UserSkipped, null, true);
        Check(feedback.Tip.Contains("You skipped") && feedback.Warning(true) == null,
            "a deliberate Skip or Shift is tooltip only");
        feedback.Update(TrayReapplyStatus.Skipped, "Countdown cancelled.", true);
        string tip = feedback.Tip;
        Check(feedback.Warning(true) == "Countdown cancelled." && feedback.Warning(true) == "Countdown cancelled.",
            "retry while Explorer is starting");
        int first = feedback.Generation;
        feedback.Published(first);
        Check(feedback.Warning(true) == null && feedback.Tip == tip &&
            !feedback.Update(TrayReapplyStatus.Skipped, "Countdown cancelled.", true),
            "Explorer restart or duplicate result retains only the tip");
        feedback.Update(TrayReapplyStatus.Check, "Protection changed.", true);
        Check(feedback.Warning(true) == null && feedback.Tip != tip, "at most one ordinary warning while continuously hidden");
        feedback.Opened();
        Check(feedback.Warning(true) == null, "opening and hiding does not replay a past warning");
        feedback.Update(TrayReapplyStatus.Check, "Check temperature after sleep.", true);
        feedback.Published(first);
        Check(feedback.Warning(true) == "Check temperature after sleep.",
            "a late shell reply cannot consume the next warning after opening Mini");
        feedback.Published(feedback.Generation);
        feedback.Update(TrayReapplyStatus.Check, "Another wake.", true);
        Check(feedback.Warning(true) == null, "a second warning waits for another open");

        var pending = new TrayFeedback();
        pending.Update(TrayReapplyStatus.Failed, null, true);
        Check(!string.IsNullOrEmpty(pending.Warning(true)), "fallback message");
        pending.Opened();
        Check(pending.Warning(true) == null, "opening Mini clears pending messages before a tray retry");
        pending.Update(TrayReapplyStatus.Failed, "  A\0B\nC\rD  ", true);
        Check(pending.Warning(true) == "A B C D", "single-line shell message");
        pending.Update(TrayReapplyStatus.Failed, new string('x', 253) + "🔧 more", true);
        Check(pending.Warning(true) == new string('x', 253) + "…", "no split UTF-16 surrogate pair");
        pending.Update(TrayReapplyStatus.Enabled, null, true);
        Check(pending.Warning(true) == null, "fresh approval supersedes an unsent warning");

        foreach (var (status, reason) in new[]
        {
            (TrayReapplyStatus.Failed, "Firmware rejected the request."),
            (TrayReapplyStatus.Disabled, "The BIOS changed."),
            (TrayReapplyStatus.RepeatStopped, SignInPlan.DisabledMessage + " Firmware rejected the request."),
            (TrayReapplyStatus.RepeatStopped, "Periodic reapply stopped. Restart Windows before another change."),
            (TrayReapplyStatus.Skipped, "Previous write status unknown. Restart Windows before another change.")
        })
        {
            var alerts = new TrayFeedback();
            alerts.Update(TrayReapplyStatus.RepeatStopped, "Driver unavailable.", hidden: true, notify: false);
            Check(alerts.Warning(true) == null, "a normal popup suppresses the balloon");
            alerts.Update(TrayReapplyStatus.Check, "Check after sleep.", hidden: true);
            alerts.Published(alerts.Generation);
            alerts.Update(status, reason, hidden: true, notify: false);
            Check(alerts.Warning(true) == reason && alerts.Warning(true) == reason,
                $"a hidden urgent {status} survives an earlier warning, popup and shell retry");
            alerts.Published(alerts.Generation);
            alerts.Update(status, reason, hidden: true);
            Check(alerts.Warning(true) == null, $"no duplicate urgent balloon for {status}");
            alerts.Update(TrayReapplyStatus.Check, "Less urgent.", hidden: true);
            Check(alerts.Warning(true) == null, "a published urgent warning also suppresses lesser warnings");
            alerts.Opened();
            alerts.Update(status, reason, hidden: false);
            Check(alerts.Warning(true) == null, "visible failures never produce a delayed balloon");
            alerts.Update(status, reason, hidden: true);
            Check(alerts.Warning(true) == reason, "opening the window resets urgent suppression");
        }

        var race = new TrayFeedback();
        race.Update(TrayReapplyStatus.Skipped, "Conflict.", hidden: true);
        int earlier = race.Generation;
        race.Update(TrayReapplyStatus.RepeatStopped, SignInPlan.DisabledMessage, hidden: true, notify: false);
        string title = race.Tip;
        race.Published(earlier);
        race.Update(TrayReapplyStatus.Check, "Check after sleep.", hidden: true);
        Check(race.Tip == title && race.Warning(true) == SignInPlan.DisabledMessage,
            "a late shell reply and routine warning cannot replace a queued urgent failure");
        race.Opened();
        Check(race.Warning(true) == null, "opening Mini cancels even a queued urgent balloon");
        foreach (var status in new[] { TrayReapplyStatus.UserSkipped, TrayReapplyStatus.RepeatWaiting, TrayReapplyStatus.Applied })
        {
            race.Update(status, "Restart Windows.", hidden: true);
            Check(race.Warning(true) == null, $"urgency cannot turn {status} into a warning");
        }

        var layout = typeof(Tray).GetNestedType("NotifyIconData", BindingFlags.NonPublic)!;
        Check(Marshal.SizeOf(layout) == 976 && Marshal.OffsetOf(layout, "Info") == 304 &&
            Marshal.OffsetOf(layout, "InfoTitle") == 820 && Marshal.OffsetOf(layout, "InfoFlags") == 948,
            "x64 NOTIFYICONDATAW layout");
        return checks;
    }
}
