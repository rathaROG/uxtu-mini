using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Core.Amd;
using UxtuMini.Platform;
using static Program;

internal static class ReapplyOptionsCases
{
    internal static void Run()
    {
        var prefs = new Preferences();
        Check(prefs is { ShowSkipReminder: true, ReapplySeconds: 0 }, "New preferences show the reminder with repetition off");
        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var evidence = new SignInEvidence("boot", "logon", true, null);
        var services = new SignInServices(() => evidence, () => true, () => new("bios", "windows", "pawn"),
            (_, _, _) => throw new InvalidOperationException("Unexpected countdown"));
        var journal = SessionJournal.Simulated();
        journal.Evidence = services.Evidence;
        var targets = new TuneRequest(84, -8);
        journal.Begin(cpu, targets);
        journal.Complete(false, [new("Tctl", Outcome.Accepted, "ok"), new("cHTC", Outcome.Accepted, "ok"),
            new("Curve", Outcome.Accepted, "ok", VoltageDomain.Core)]);
        int writes = 0;
        var device = AmdAdapter.Simulate(cpu, _ => { writes++; return 1; });
        var plan = SignInPlan.Approve(journal, cpu, targets, device.Probe(), evidence, "bios");
        var w = new MainWindow(prefs, false, cpu, device, simulatedJournal: journal, simulatedSignIn: services);
        try
        {
            w.SignIn.IsChecked = true;
            w.RefreshAsync().GetAwaiter().GetResult();
            Check(w.ReapplySwitch.IsChecked == true && w.ReapplyVoltage.IsChecked == true &&
                w.ReapplyTemperature.IsChecked == true && w.ShowSkipReminder.IsChecked == true &&
                w.ReapplySeconds.SelectedIndex == 0 && !w.ReapplyHelp.Text.Contains("Only selected values are"),
                "The approved controls show the default options without the generic reapply message");
            var interval = w.ReapplySeconds;
            string[] labels = ["None", "5 seconds", "10 seconds", "30 seconds", "60 seconds"];
            Check(!interval.IsEditable && interval.Items.Cast<object>().SequenceEqual(labels),
                "The dropdown offers exactly the supported intervals");
            Layout(w, true, "default");
            w.ShowSkipReminder.IsChecked = false;
            Click(w.ShowSkipReminder);
            Check(!prefs.ShowSkipReminder && prefs.ReapplySeconds == 0 && journal.ApprovedFor(cpu) == plan,
                "Hiding the reminder preserves the original approval");
            void SelectInterval(int index, int seconds)
            {
                var before = journal.ApprovedFor(cpu);
                interval.SelectedIndex = index;
                Check(interval.IsEnabled && Equals(interval.SelectedItem, labels[index]) &&
                    prefs.ReapplySeconds == seconds && journal.ApprovedFor(cpu) is { } updated &&
                    updated.ReapplySeconds == seconds && updated.Revision != before?.Revision &&
                    updated.Targets == targets && journal.SavedFor(cpu) == targets && writes == 0,
                    $"Selecting {labels[index]} updates consent without changing targets or sending commands");
            }

            SelectInterval(1, 5);
            SelectInterval(2, 10);
            SelectInterval(3, 30);
            SelectInterval(4, 60);
            Layout(w, true, "on");
            Persistence(prefs);
            w.ReapplySwitch.IsChecked = false;
            Click(w.ReapplySwitch);
            Layout(w, false, "paused");
            Check(w.ReapplySwitch.IsChecked == false && w.SignIn.IsChecked == true &&
                journal.ApprovedFor(cpu) == null && journal.PausedFor(cpu) == targets &&
                w.ShowSkipReminder.IsChecked == false && interval.SelectedIndex == 4 && writes == 0,
                "Pausing keeps the options and selected values without writing or disabling startup");
            w.ReapplySwitch.IsChecked = true;
            Click(w.ReapplySwitch);
            Check(w.ReapplySwitch.IsChecked == true && w.ReapplyVoltage.IsChecked == true &&
                w.ReapplyTemperature.IsChecked == true && w.ShowSkipReminder.IsChecked == false &&
                interval.IsEnabled && interval.SelectedIndex == 4 && prefs.ReapplySeconds == 60 &&
                journal.ApprovedFor(cpu) is { ReapplySeconds: 60 } resumed && resumed.Targets == targets &&
                journal.PausedFor(cpu) == null && writes == 0, "Resuming restores the exact targets and interval");
            SelectInterval(0, 0);
            Check(w.ReapplySwitch.IsChecked == true && w.SignIn.IsChecked == true,
                "None stops repetition while keeping Apply at sign-in enabled");
        }
        finally { w.Close(); }
    }

    private static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static void Persistence(Preferences prefs)
    {
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, """{"Theme":"Dark"}""");
            Check(Preferences.ReadFrom(file) is { Theme: "Dark", ShowSkipReminder: true, ReapplySeconds: 0 },
                "Old preferences default to a visible reminder and no interval");
            foreach (int unsupported in new[] { -1, 15 })
            {
                AtomicFile.Write(file, new { ShowSkipReminder = false, ReapplySeconds = unsupported });
                Check(Preferences.ReadFrom(file) is { ShowSkipReminder: false, ReapplySeconds: 0 },
                    $"Unsupported interval {unsupported} defaults to None without resetting the reminder");
            }
            AtomicFile.Write(file, prefs);
            Check(Preferences.ReadFrom(file) is { ShowSkipReminder: false, ReapplySeconds: 60 },
                "The edited reminder and interval survive a preferences round trip");
        }
        finally { File.Delete(file); }
    }

    private static void Layout(MainWindow w, bool enabled, string state)
    {
        double Left(FrameworkElement element) => element.TranslatePoint(new Point(), w.Surface).X;
        double Right(FrameworkElement element) => Left(element) + element.ActualWidth;
        ToggleButton[] switches = [w.ReapplySwitch, w.ReapplyVoltage, w.ReapplyTemperature, w.ShowSkipReminder];
        foreach (int width in new[] { 576, 460 })
        {
            string name = $"reapply-options-{state}-{width}";
            Draw(w, name, width: width);
            Check(w.ApplyAtSignInTitle is { Text: "Apply at sign-in", Visibility: Visibility.Visible } &&
                AutomationProperties.GetName(w.ReapplySwitch) == w.ApplyAtSignInTitle.Text &&
                w.ApplyAtSignInTitle.ActualWidth >= w.ApplyAtSignInTitle.DesiredSize.Width,
                $"{name}: the switch and its visible heading both say Apply at sign-in");
            var master = (Border)w.ReapplySwitch.Template.FindName("Rail", w.ReapplySwitch);
            Check(switches.All(toggle => toggle.GetType() == typeof(ToggleButton) &&
                toggle.Style == w.FindResource("Switch") && toggle.Visibility == Visibility.Visible &&
                toggle.IsEnabled == (enabled || toggle == w.ReapplySwitch) &&
                toggle.Template.FindName("Rail", toggle) is Border { ActualWidth: > 0 } rail &&
                Math.Abs(Right(rail) - Right(master)) <= 0.5),
                $"{name}: the four switches share one style and aligned rails");
            Check(w.ShowSkipReminder.Content is "Show reminder for skip (Hold Shift)" &&
                w.ReapplySecondsLabel is { Text: "Reapply every", Visibility: Visibility.Visible, ActualWidth: > 0 } &&
                w.Home.ScrollableHeight == 0 && w.Home.ScrollableWidth == 0 &&
                Right(w.ReapplySecondsLabel) <= Left(w.ReapplySeconds) + 1,
                $"{name}: the options fit on Home with room for the interval label");
            ComboBox interval = w.ReapplySeconds;
            string status = state switch { "default" => "", "paused" => "Paused", _ => "Scheduled" };
            Check(w.RepeatStatus.Text == status && AutomationProperties.GetItemStatus(interval) == status &&
                (status == "" ? w.RepeatBadge.Visibility == Visibility.Collapsed :
                    w.RepeatBadge.Visibility == Visibility.Visible &&
                    Right(w.ReapplySecondsLabel) <= Left(w.RepeatBadge) && Right(w.RepeatBadge) < Left(interval)),
                $"{name}: the repeat status fits between the label and dropdown");
            // WPF rounds 38 logical pixels to 38.4 at 125% scaling. Compare
            // the actual sizes and positions against the rendered inputs below.
            Check(w.ReapplyPanel.IsAncestorOf(interval) && interval.Visibility == Visibility.Visible &&
                interval.IsEnabled == enabled && interval.Width == 120 && interval.Height == 38,
                $"{name}: dropdown {interval.ActualWidth} x {interval.ActualHeight}, enabled {interval.IsEnabled}, " +
                $"expected enabled {enabled}, input {w.VoltageRow.InputBox.ActualWidth} x {w.VoltageRow.InputBox.ActualHeight}");
            foreach (var row in new[] { w.VoltageRow, w.ThermalRow })
            {
                var box = row.InputBox;
                Check(box.ActualWidth == interval.ActualWidth && box.ActualHeight == interval.ActualHeight &&
                    Math.Abs(Left(box) - Left(interval)) < 0.01 && Math.Abs(Right(box) - Right(interval)) < 0.01,
                    $"{name}: the dropdown matches both edges and dimensions of {row.Name}");
            }
        }
    }
}
