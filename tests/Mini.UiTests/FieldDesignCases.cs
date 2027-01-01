using System.Windows;
using System.Windows.Automation;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Platform;

internal static class FieldDesignCases
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool success, string description)
        {
            if (!success) throw new InvalidOperationException(description);
            checks++;
        }

        var exact = new ControlRange(-250, 0, -50) { ExactOffset = true };
        var caps = new Capabilities("Intel", exact, exact, new(40, 100, 85));
        var target = new TuneRequest(85, -50, -50);
        var draft = new Draft(caps, true, saved: target);
        var previous = new PreviousIntelRequest(DateTimeOffset.UtcNow, target,
            [new("Core", Outcome.Verified, "Applied", VoltageDomain.Core),
             new("Cache", Outcome.Verified, "Already set", VoltageDomain.Cache),
             new("Temperature", Outcome.Verified, "85 °C")], false);
        draft.ShowResults(null, false, previous);

        var row = new FieldView { DataContext = draft.Voltage };
        row.LinkSwitch.Visibility = row.ModeLabel.Visibility = Visibility.Visible;
        row.ModeLabel.Text = "Link cache";
        void Layout(int width)
        {
            row.Measure(new Size(width, double.PositiveInfinity));
            row.Arrange(new Rect(0, 0, width, row.DesiredSize.Height));
            row.UpdateLayout();
        }
        foreach (int width in new[] { 410, 526 })
        {
            Layout(width);
            Check(row.Label.Text == "Voltage offset" && AutomationProperties.GetName(row.Number) == row.Label.Text &&
                AutomationProperties.GetName(row.Track) == row.Label.Text, "Linked field and accessible names agree");
            double verifiedHeight = row.ActualHeight;
            Check(row.NoteText.Visibility == Visibility.Collapsed && row.CurrentText.Visibility == Visibility.Collapsed &&
                Program.ShowsBadge(row, "Verified") && Math.Abs(row.InputBox.ActualWidth - 120) <= 1 &&
                Math.Abs(row.ValuePanel.ActualHeight - 38) <= 1,
                "Verified fields retain the badge without an extra line");
            draft.Voltage.Text = "-75";
            Layout(width);
            Check(row.CurrentText.Text == "Current −50 mV" && row.CurrentText.Visibility == Visibility.Visible &&
                row.ResultBadge.Visibility == Visibility.Collapsed && Math.Abs(row.ActualHeight - verifiedHeight) <= 1 &&
                draft.Build() == new TuneRequest(Core: -75, Cache: -75),
                "An edit replaces the linked badge with the current offset in the heading");
            draft.Voltage.Discard();
        }
        draft.Split = true;
        Layout(410);
        Check(row.Label.Text == "Core offset" && AutomationProperties.GetName(row.Number) == row.Label.Text &&
            draft.Cache.Title == "Cache offset", "Split fields and accessible names identify each voltage domain");
        draft.Thermal.Text = "80";
        Check(draft.Thermal.Title == "Temperature limit" && draft.Thermal.CurrentText == "Current limit 85 °C" &&
            !draft.Thermal.HasResult && !draft.Thermal.HasNote && draft.Build() == new TuneRequest(80),
            "Editing a temperature limit distinguishes the CPU setting from the pending value");
        draft.Thermal.Text = "125";
        Check(!draft.IsValid && draft.Thermal.Note?.Contains("whole number") == true,
            "Invalid input keeps its range warning");
        draft.Thermal.Discard();
        Check(!draft.Thermal.HasCurrentText && draft.Thermal.HasResult && !draft.Thermal.HasNote,
            "Discard restores a compact verified temperature");

        var rounded = new Draft(caps with { Cache = exact with { ExactOffset = false } }, true, saved: target);
        rounded.ShowResults(null, false, previous);
        Check(!rounded.Voltage.HasResult && rounded.Voltage.Note?.Contains("Cache readback rounded") == true,
            "Linking does not hide a rounded Cache mismatch");
        rounded.Split = true;
        Check(rounded.Voltage.HasResult && !rounded.Cache.HasResult &&
            rounded.Cache.Note?.Contains("exact offset differs") == true, "Only the inexact domain warns after splitting");
        var cacheOnly = new Draft(caps with { Core = ControlRange.Disabled("No Core offset") }, true);
        Check(cacheOnly.Voltage.Title == "Cache offset" && !cacheOnly.CanLink, "Cache-only field label");

        var failed = new Draft(caps, true);
        failed.ShowResults(null, false, previous with
        {
            Request = new(Core: -45, Cache: -25),
            Results = [new("Core", Outcome.Failed, "Read back 0 mV.", VoltageDomain.Core)
                { IntelOffset = new(0, 0xFA400000, 0) },
                new("Cache", Outcome.Skipped, "Stopped.", VoltageDomain.Cache)]
        });
        Check(failed.Voltage.Note == "Previous request · Core −45 mV failed. Now at −50 mV. Cache −25 mV skipped." &&
            failed.Voltage.Result?.Tooltip.Contains("Read back 0 mV.") == true,
            "A later probe can disagree with the failed request, including two distinct targets");

        var amd = new Capabilities("AMD", new(-50, 0), ControlRange.Disabled(""), new(60, 100));
        var request = new TuneRequest(84, -8);
        var accepted = new Draft(amd, false, request, request);
        Check(accepted.Voltage.Title == "Curve Optimizer" && accepted.Voltage.Note == "Last sent −8 steps · Unverified" &&
            accepted.Thermal.Note == "Last sent 84 °C · Unverified" && !accepted.Thermal.HasCurrentText,
            "AMD values remain identified as unverified");
        var reopened = new Draft(amd, false, saved: request);
        Check(reopened.Thermal.Note?.Contains("current setting unknown") == true &&
            !reopened.Thermal.HasCurrentText, "AMD reopening never implies a live limit");
        return checks;
    }
}
