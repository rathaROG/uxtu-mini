using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Core.Amd;
using UxtuMini.Core.Intel;
using UxtuMini.Platform;
using static Program;

internal static class ReapplyOptionsCases
{
    internal static void Run()
    {
        var prefs = new Preferences();
        Check(prefs is { ShowSkipReminder: true, ReapplySeconds: 0 }, "New preferences show the reminder with repetition off");
        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var services = new SignInServices(() => "logon", () => true, () => new("bios", "windows", "pawn"),
            (_, _, _) => throw new InvalidOperationException("Unexpected countdown"));
        var journal = SessionJournal.Simulated();
        var targets = new TuneRequest(84, -8);
        journal.Begin(cpu, targets);
        journal.Complete(false, [new("Tctl", Outcome.Accepted, "ok"), new("cHTC", Outcome.Accepted, "ok"),
            new("Curve", Outcome.Accepted, "ok", VoltageDomain.Core)]);
        int writes = 0;
        var device = AmdAdapter.Simulate(cpu, _ => { writes++; return 1; });
        var plan = SignInPlan.Approve(journal, cpu, targets, device.Probe(), services.Logon());
        var driver = DriverState.Ready;
        var w = new MainWindow(prefs, false, cpu, device, () => driver, simulatedJournal: journal, simulatedSignIn: services);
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
            MinimumHeight(w);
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
            driver = DriverState.Missing;
            w.RefreshAsync().GetAwaiter().GetResult();
            Check(w.ReapplyPanel.Visibility == Visibility.Visible && w.ReapplyOptions.Visibility == Visibility.Visible &&
                w.ReapplyVoltage.Visibility == Visibility.Visible && w.ReapplyTemperature.Visibility == Visibility.Visible &&
                w.ReapplyVoltage.IsEnabled && w.ReapplyTemperature.IsEnabled && w.ReapplySwitch.IsEnabled &&
                w.ReapplyVoltageValue.Text == "−8 steps" && w.ReapplyTemperatureValue.Text == "84 °C",
                "Driver loss cannot hide active approvals or their revocation controls");
            w.ReapplyVoltage.IsChecked = false;
            Click(w.ReapplyVoltage);
            Check(journal.ApprovedFor(cpu)?.Targets == new TuneRequest(84) &&
                w.ReapplyVoltage.Visibility == Visibility.Collapsed && w.ReapplyTemperature.IsEnabled,
                "Only the remaining approved target stays visible without a driver");
            w.ReapplySwitch.IsChecked = false;
            Click(w.ReapplySwitch);
            Check(w.ReapplyPanel.Visibility == Visibility.Visible && w.ReapplyOptions.Visibility == Visibility.Collapsed &&
                w.ReapplyHeaderStatus.Text == "Paused" && w.ReapplySummary.Text == "84 °C  ·  Once" &&
                !w.ReapplySwitch.IsEnabled && journal.ApprovedFor(cpu) == null && writes == 0,
                "Pausing without a driver shows just the one-time selection and cannot reauthorize it");
            driver = DriverState.Ready;
            w.RefreshAsync().GetAwaiter().GetResult();
            Check(w.ReapplySwitch.IsEnabled && w.ReapplySummary.Text == "84 °C  ·  Once" &&
                w.ReapplyHeaderStatus.Text == "Paused" && journal.ApprovedFor(cpu) == null && writes == 0,
                "Restoring controls makes the remembered choice available without resuming automatically");
        }
        finally { w.Close(); }
        CacheOnly(services);
        foreach (string change in new[] { "hide", "show", "every", "none", "skip", "shift", "exit", "replaced" })
            DuringCountdown(change);
        IntervalWhileLocked();
    }

    private static void IntervalWhileLocked()
    {
        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        bool locked = false;
        var journal = new SessionJournal(null,
            () => locked ? throw new IOException("Journal busy", unchecked((int)0x80070020)) : "12345678901234567890123456789012",
            () => "fixture");
        var target = new TuneRequest(84);
        using var seed = new IntelStub();
        new TuningSession(seed, cpu, journal, () => null).Execute(target);
        SignInPlan.Approve(journal, cpu, target, seed.Probe(), "first", reapplySeconds: 5);
        var delays = new List<int>();
        TaskCompletionSource tick = null!;
        int waits = 0, prompts = 0;
        MainWindow w = null!;
        var services = new SignInServices(() => "next", () => true, () => new("bios", "test", "test"),
            (summary, _, _) => { prompts++; return Task.FromResult(summary.Contains("Reapply every 10 s")); })
        {
            // Hold the journal between the initial refresh and the protected
            // selection check. Save an interval edit before the retry runs.
            Conflict = () => { if (waits == 0) locked = true; return null; },
            WaitForNextCheck = _ =>
            {
                if (++waits > 1) throw new InvalidOperationException("Unexpected wait.");
                locked = false;
                w.ReapplySeconds.SelectedIndex = 2;
                return Task.CompletedTask;
            },
            WaitForRepeat = (seconds, _) => { delays.Add(seconds); tick = new(); return tick.Task; }
        };
        var adapter = new IntelStub();
        w = new MainWindow(new Preferences(), true, cpu, adapter, simulatedJournal: journal, simulatedSignIn: services);
        try
        {
            w.SignIn.IsChecked = true;
            w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
            Check(waits == 1 && prompts == 1 && adapter.Count == 1 && delays is [10],
                "An interval saved while waiting for the journal reaches one countdown and one timer");
            locked = true;
            w.ReapplySeconds.SelectedIndex = 3;
            Check(w.ReapplySeconds.SelectedIndex == 2 && w.RepeatStatus.Text == "Waiting" && delays is [10, 10] &&
                w.ReapplyStatus.Text.Contains("Journal busy"), "A locked interval save keeps the previous schedule");
            locked = false;
            adapter.Last = null;
            tick.SetResult();
            Check(adapter.Count == 2 && adapter.Last == target && delays is [10, 10, 10] && w.RepeatStatus.Text == "Running",
                "The next tick revalidates the old interval and restores the approved limit");
            locked = true;
            w.ReapplySeconds.SelectedIndex = 0;
            locked = false;
            tick.SetResult();
            Check(adapter.Count == 2 && delays.Count == 3 && w.RepeatStatus.Text == "Stopped" &&
                w.ReapplyStatus.Text.Contains("Journal busy"), "A failed None save still stops the current timer");
        }
        finally { w.Exit(); }
    }

    private static void DuringCountdown(string change)
    {
        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        var journal = SessionJournal.Simulated();
        var target = new TuneRequest(84);
        using var seed = new IntelStub();
        new TuningSession(seed, cpu, journal, () => null).Execute(target);
        int initial = change == "every" ? 0 : 5;
        SignInPlan.Approve(journal, cpu, target, seed.Probe(), "first", reapplySeconds: initial);

        var finish = new TaskCompletionSource<bool>();
        var prefs = new Preferences { ShowSkipReminder = change is not ("show" or "shift") };
        int visible = 0, hidden = 0;
        var delays = new List<int>();
        CancellationToken pending = default;
        var services = new SignInServices(() => "next", () => true, () => new("bios", "test", "test"),
            (_, token, _) => { visible++; pending = token; return finish.Task; })
        {
            WaitForShift = (token, _) => { hidden++; pending = token; return finish.Task; },
            WaitForRepeat = (seconds, token) => { delays.Add(seconds); return Task.Delay(Timeout.Infinite, token); }
        };
        var adapter = new IntelStub();
        var w = new MainWindow(prefs, true, cpu, adapter, simulatedJournal: journal, simulatedSignIn: services);
        bool closed = false;
        w.Closed += (_, _) => closed = true;
        try
        {
            w.SignIn.IsChecked = true;
            var signIn = w.RunSignInAsync(loadControls: true);
            Check(!signIn.IsCompleted && visible + hidden == 1 && (visible == 1) == prefs.ShowSkipReminder,
                $"One pending sign-in countdown before {change}");
            if (change is "hide" or "show" or "skip" or "shift")
            {
                bool before = prefs.ShowSkipReminder;
                w.ShowSkipReminder.IsChecked = !before;
                Click(w.ShowSkipReminder);
                Check(prefs.ShowSkipReminder != before, $"The reminder preference changed during {change}");
            }
            int seconds = initial;
            if (change is not ("hide" or "show"))
            {
                w.ReapplySeconds.SelectedIndex = 3;
                w.ReapplySeconds.SelectedIndex = change == "none" ? 0 : 2;
                seconds = change == "none" ? 0 : 10;
            }
            Check(!pending.IsCancellationRequested && !signIn.IsCompleted && adapter.Count == 0 &&
                journal.ApprovedFor(cpu)?.ReapplySeconds == seconds && delays.Count == 0,
                $"The {change} edit keeps the countdown and writes nothing early");
            if (change == "replaced") journal.SetApproval(cpu, null);
            if (change == "exit") w.Exit();
            finish.SetResult(change is not ("skip" or "shift"));
            signIn.GetAwaiter().GetResult();
            bool apply = change is "hide" or "show" or "every" or "none";
            Check(visible + hidden == 1 && adapter.Count == (apply ? 1 : 0) && adapter.Last == (apply ? target : null) &&
                (apply && seconds > 0 ? delays.SequenceEqual([seconds]) : delays.Count == 0) &&
                closed == (change == "exit"), $"The last protected interval and cancellation take effect after {change}");
        }
        finally { if (!closed) w.Close(); }
    }

    private static void CacheOnly(SignInServices services)
    {
        var cpu = new CpuIdentity("GenuineIntel", 6, 94, 3, "Intel Core i7-6700HQ");
        var target = new TuneRequest(Cache: -25);
        var journal = SessionJournal.Simulated();
        journal.Begin(cpu, target);
        journal.Complete(false, [new("Cache", Outcome.Verified, "ok", VoltageDomain.Cache)]);
        // The CPU reports no programmable thermal offset. Allow only mailbox queries.
        var device = new IntelAdapter(cpu, _ => 0, (reg, command) =>
        {
            if (reg != 0x150 || (byte)(command >> 32) != 0x10)
                throw new InvalidOperationException("Unexpected CPU write");
        });
        SignInPlan.Approve(journal, cpu, target, device.Probe(), services.Logon());
        var w = new MainWindow(new Preferences(), false, cpu, device, simulatedJournal: journal, simulatedSignIn: services);
        try
        {
            w.SignIn.IsChecked = true;
            w.RefreshAsync().GetAwaiter().GetResult();
            Check(w.ReapplyVoltage.Visibility == Visibility.Visible && w.ReapplyVoltage.IsChecked == true &&
                w.ReapplyVoltageValue.Text == "Cache −25 mV" && w.ReapplyTemperature.Visibility == Visibility.Collapsed,
                "A cache-only approval never implies consent to change Core or an unsupported temperature");
            w.ReapplySwitch.IsChecked = false;
            Click(w.ReapplySwitch);
            Check(w.ReapplySummary.Text == "Cache −25 mV  ·  Once" && journal.PausedFor(cpu) == target,
                "The paused summary names the one approved Intel domain");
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

    private static void MinimumHeight(MainWindow w)
    {
        double height = w.Height, offset = w.Home.VerticalOffset;
        var size = w.Surface.RenderSize;
        double Top(FrameworkElement element) => element.TranslatePoint(new Point(), w.Surface).Y;
        try
        {
            w.Height = w.MinHeight;
            Draw(w, "reapply-options-minimum-top", width: 460);
            double footer = Top(w.Footer);
            Check(w.Height == 560 && w.Home.ScrollableHeight > 0 && w.Home.ScrollableWidth == 0 &&
                Top(w.ReapplySeconds) + w.ReapplySeconds.ActualHeight > footer,
                "At minimum height the expanded options scroll vertically above the footer");

            w.Home.ScrollToEnd();
            w.Surface.UpdateLayout();
            Draw(w, "reapply-options-minimum-bottom", width: 460);
            Check(w.Home.VerticalOffset > offset && w.ReapplySeconds.IsEnabled &&
                Top(w.ReapplyInterval) >= Top(w.Home) && Top(w.ReapplyInterval) + w.ReapplyInterval.ActualHeight <= footer &&
                w.Height == 560 && w.Footer.Visibility == Visibility.Visible && Top(w.Footer) == footer &&
                footer + w.Footer.ActualHeight <= w.Surface.ActualHeight + 1,
                "Scrolling reveals the entire interval row without moving the footer or growing the window");
        }
        finally
        {
            w.Height = height;
            w.Home.ScrollToVerticalOffset(offset);
            w.Surface.Measure(size);
            w.Surface.Arrange(new Rect(size));
            w.Surface.UpdateLayout();
        }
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
            if (!enabled)
            {
                Check(w.ReapplyOptions.Visibility == Visibility.Collapsed &&
                    w.ReapplyHeaderBadge.Visibility == Visibility.Visible && w.ReapplyHeaderStatus.Text == "Paused" &&
                    AutomationProperties.GetItemStatus(w.ReapplySwitch) == "Paused" &&
                    w.ReapplySummary.Visibility == Visibility.Visible &&
                    w.ReapplySummary.Text == "−8 steps  ·  84 °C  ·  Every 60 seconds" &&
                    AutomationProperties.GetHelpText(w.ReapplySwitch).Contains(w.ReapplySummary.Text) &&
                    w.ReapplySwitch.IsEnabled && !w.ReapplySeconds.IsEnabled && switches.Skip(1).All(t => !t.IsEnabled) &&
                    w.ReapplyPanel.ActualHeight < 90 && Right(w.ReapplySummary) <= Left(master),
                    $"{name}: the collapsed header shows the selected targets and interval alongside the master switch");
                continue;
            }
            Check(w.ReapplyOptions.Visibility == Visibility.Visible && w.ReapplyHeaderBadge.Visibility == Visibility.Collapsed &&
                w.ReapplySummary.Visibility == Visibility.Collapsed && w.ReapplyVoltageLabel.Text == "Curve Optimizer" &&
                w.ReapplyVoltageValue.Text == "−8 steps" && w.ReapplyTemperatureValue.Text == "84 °C" &&
                AutomationProperties.GetItemStatus(w.ReapplyVoltage) == "−8 steps" &&
                AutomationProperties.GetItemStatus(w.ReapplyTemperature) == "84 °C",
                $"{name}: expanded target switches show the values to be applied");
            Check(switches.All(toggle => toggle.GetType() == typeof(ToggleButton) &&
                toggle.Style == w.FindResource("Switch") && toggle.Visibility == Visibility.Visible &&
                toggle.IsEnabled &&
                toggle.Template.FindName("Rail", toggle) is Border { ActualWidth: > 0 } rail &&
                Math.Abs(Right(rail) - Right(master)) <= 0.5),
                $"{name}: the four switches share one style and aligned rails");
            Check(AutomationProperties.GetName(w.ShowSkipReminder) == "Show reminder" &&
                AutomationProperties.GetHelpText(w.ShowSkipReminder).Contains("Hold Shift") &&
                w.ReapplySecondsLabel is { Text: "Reapply every", Visibility: Visibility.Visible, ActualWidth: > 0 } &&
                w.Height == 680 && w.Home.ScrollableHeight == 0 && w.Home.ScrollableWidth == 0 &&
                Right(w.ReapplySecondsLabel) <= Left(w.ReapplySeconds) + 1,
                $"{name}: the expanded options fit at the default height with room for the interval label");
            ComboBox interval = w.ReapplySeconds;
            string status = state == "default" ? "" : "Scheduled";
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
