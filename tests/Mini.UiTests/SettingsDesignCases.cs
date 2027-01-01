using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Core.Amd;
using UxtuMini.Platform;

internal static class SettingsDesignCases
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            count++;
        }

        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        const string details = "PawnIO package 2.2.0  ·  BIOS simulated\nMemory integrity off";
        var cpu = new CpuIdentity("GenuineIntel", 6, 94, 3, "Intel(R) Core(TM) i7-6700HQ CPU @ 2.60GHz");
        var adapter = new Program.IntelStub();
        var prefs = new Preferences { Theme = "Dark", StartInTray = true };
        int reads = 0, prompts = 0, restarts = 0;
        string copied = "";
        bool clipboardBusy = false, confirm = false;
        var driver = DriverState.Ready;
        var window = new MainWindow(prefs, false, cpu, adapter, () => driver,
            simulatedDeviceDetails: () => { reads++; return details; },
            simulatedReset: new ResetServices(_ => { prompts++; return confirm; }, () =>
            {
                restarts++;
                return Task.FromException(new InvalidOperationException("Restart refused."));
            }))
        {
            SimulatedCopyDetails = text =>
            {
                if (clipboardBusy) throw new COMException("Clipboard unavailable");
                copied = text;
            }
        };
        try
        {
            Theme.Apply("Dark");
            window.RefreshAsync().GetAwaiter().GetResult();
            window.SignIn.IsChecked = true;
            window.Navigate("Settings");
            Check(window.RequestSummary.Visibility == Visibility.Collapsed &&
                window.DeviceSummary.Text == "Intel Core i7-6700HQ  ·  PawnIO 2.2.0" && !window.ResetButton.IsEnabled,
                "Without a request the folded card identifies the CPU and accessible driver");
            Check(window.SettingsPane.IsAncestorOf(window.ResetButton) && window.ResetButton.Content is "Reset and restart…" &&
                window.ExitButton.Content is "Exit Mini" && AutomationProperties.GetName(window.ThemeChoice) == "Theme" &&
                AutomationProperties.GetName(window.ColorChoice) == "Accent color",
                "Settings separates Exit from the explicitly named reset and restart action");
            window.Navigate(null);
            ((DraftField)window.VoltageRow.DataContext).Text = "-50";
            ((DraftField)window.ThermalRow.DataContext).Text = "80";
            window.ApplyDraftAsync().GetAwaiter().GetResult();
            window.Navigate("Settings");
            foreach (int width in new[] { 460, 576 })
            {
                Program.Draw(window, $"settings-summary-{width}", width: width);
                Check(window.DetailScroll.ScrollableWidth == 0 && window.DetailScroll.ScrollableHeight == 0 &&
                    window.DeviceInfoFrame.Visibility == Visibility.Collapsed &&
                    window.DeviceInfo.Visibility == Visibility.Collapsed && window.ResetButton.IsEnabled &&
                    window.RequestSummary.Text == "Last request  ·  Voltage and temperature verified",
                    $"All folded Settings actions and the successful request fit at {width}");
            }

            Click(window.CopyDetailsButton);
            Check(copied == window.DeviceInfo.Text && copied.Contains("BIOS simulated") && copied.Contains("Core -50 mV") &&
                copied.Contains("Target 80 °C") && window.CopyFeedback.Text == "Copied" &&
                window.DeviceInfo.Visibility == Visibility.Collapsed,
                "Copy details includes the full report without expanding it or touching the system clipboard");
            Click(window.DetailsToggle);
            var frame = window.DeviceInfoFrame;
            foreach (var (theme, width) in new[] { ("Dark", 460), ("Light", 576) })
            {
                Theme.Apply(theme);
                Program.Draw(window, $"settings-expanded-{width}", 980, width);
                var inset = window.DeviceInfo.TranslatePoint(new Point(), frame);
                Check(frame.Visibility == Visibility.Visible && frame.BorderThickness == new Thickness(1) &&
                    frame.BorderBrush == window.FindResource("TrackBrush") && frame.Background == window.FindResource("InputBrush") &&
                    inset.X >= 8 && inset.Y >= 6 && frame.ActualWidth - window.DeviceInfo.ActualWidth - inset.X >= 8 &&
                    frame.ActualHeight - window.DeviceInfo.ActualHeight - inset.Y >= 6 && window.DetailScroll.ScrollableWidth == 0,
                    $"Expanded device details have a complete, padded border at {width} in {theme}");
            }
            Theme.Apply("Dark");
            Check(window.DeviceInfo.Visibility == Visibility.Visible && window.DeviceInfo.IsReadOnly &&
                window.DeviceInfo.ActualHeight > 100 && AutomationProperties.GetName(window.DetailsToggle) == "Hide details",
                "Show details exposes the full selectable report");
            Click(window.DetailsToggle);
            Check(frame.Visibility == Visibility.Collapsed, "Hide details leaves no empty border");
            clipboardBusy = true;
            Click(window.CopyDetailsButton);
            Program.Draw(window, "settings-copy-busy-460", 980, 460);
            Check(window.CopyFeedback.ActualHeight is > 0 and <= 32 &&
                window.CopyFeedback.TranslatePoint(new Point(), window.DetailsToggle).X >= window.DetailsToggle.ActualWidth &&
                window.CopyFeedback.TranslatePoint(new Point(window.CopyFeedback.ActualWidth, 0), window.CopyDetailsButton).X <= 0,
                "The manual copy shortcut fits between both actions at minimum width");
            Check(frame.Visibility == Visibility.Visible && window.DeviceInfo.Visibility == Visibility.Visible &&
                window.DeviceInfo.SelectedText == copied &&
                window.CopyFeedback.Text.Contains("Ctrl+C") && reads == 2 && adapter.Count == 1,
                "A busy clipboard offers a manual copy without rechecking the device or reapplying");
            Click(window.DetailsToggle);
            driver = DriverState.Denied;
            Click(window.RetryCheck);
            Check(window.DeviceSummary.Text.Contains("access denied") && window.DeviceInfo.Text.Contains("access denied")
                && window.CopyFeedback.Text == "" && adapter.Count == 1,
                "Access failures stay visible even when the installed package has a version");
            driver = DriverState.Missing;
            Click(window.RetryCheck);
            Check(window.MissingDriver.Visibility == Visibility.Visible && window.DeviceSummary.Text == window.CpuName.Text &&
                window.DeviceInfo.Text.Contains("PawnIO not detected"), "The installation card explains the missing driver once");
            driver = DriverState.Ready;
            window.RefreshAsync().GetAwaiter().GetResult();
            Click(window.ResetButton);
            Check(prompts == 1 && restarts == 0 && window.ResetButton.IsEnabled && adapter.Count == 1,
                "Cancelling Reset in Settings keeps the saved values");
            confirm = true;
            Click(window.ResetButton);
            Program.Draw(window, "settings-restart-refused", 700, 460);
            Check(prompts == 2 && restarts == 1 && !window.ResetButton.IsEnabled && adapter.Count == 1 &&
                window.RequestSummary.Visibility == Visibility.Collapsed && !window.DeviceInfo.Text.Contains("Last request") &&
                window.SettingsNotice.Visibility == Visibility.Visible && window.SettingsNotice.Text.Contains("Restart refused"),
                "After a declined restart Settings clears the stale report and shows the restart error");
        }
        finally { window.Close(); }

        var monitor = new MainWindow(new Preferences(), false, cpu, new MonitorOnly("CPU tuning unavailable."),
            simulatedDeviceDetails: () => details);
        try
        {
            monitor.RefreshAsync().GetAwaiter().GetResult();
            monitor.Navigate("Settings");
            Check(monitor.DeviceSummary.Text.Contains("PawnIO 2.2.0") && monitor.DeviceWarning.Text.Contains("CPU tuning unavailable.") &&
                monitor.DeviceInfo.Text.Contains("CPU tuning unavailable."),
                "The driver version and device restriction remain visible together");
        }
        finally { monitor.Close(); }

        var amd = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var amdWindow = new MainWindow(new Preferences(), false, amd, AmdAdapter.Simulate(amd, _ => 1),
            simulatedDeviceDetails: () => details);
        try
        {
            amdWindow.RefreshAsync().GetAwaiter().GetResult();
            ((DraftField)amdWindow.ThermalRow.DataContext).Text = "84";
            amdWindow.ApplyDraftAsync().GetAwaiter().GetResult();
            amdWindow.Navigate("Settings");
            Check(amdWindow.RequestSummary.Text == "Last request  ·  Temperature accepted (unverified)",
                "Two AMD temperature commands have one explicitly unverified summary");
        }
        finally { amdWindow.Close(); }
        return count;
    }
}
