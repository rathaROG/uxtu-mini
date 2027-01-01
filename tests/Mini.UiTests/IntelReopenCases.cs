using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Core.Intel;
using UxtuMini.Platform;
using static Program;

internal static class IntelReopenCases
{
    internal static void Run()
    {
        HistoryScope();
        foreach (bool ignoreCore in new[] { false, true })
        {
            string path = Path.Combine(Path.GetTempPath(), $"mini-reopen-{Guid.NewGuid():N}.json");
            try { Reopen(path, ignoreCore); }
            finally { File.Delete(path); }
        }
    }

    private static void HistoryScope()
    {
        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        string user = "tester", boot = Guid.NewGuid().ToString("N");
        string? current = boot;
        var journal = new SessionJournal(null, () => boot, () => user, () => current);
        journal.Begin(cpu, new(85, -21, -21));
        Check(journal.BlockReason() != null && journal.PreviousIntelRequestFor(cpu) == null,
            "A pending dispatch has no display history");
        journal.Complete(false, [new("Temperature", Outcome.Verified, "85 °C"),
            new("Core", Outcome.Verified, "−21 mV", VoltageDomain.Core),
            new("Cache", Outcome.Verified, "−21 mV", VoltageDomain.Cache)]);
        Check(journal.BlockReason() == null && journal.PreviousIntelRequestFor(cpu) != null &&
            journal.PreviousIntelRequestFor(cpu with { Stepping = 11 }) == null, "History requires the full CPU identity");
        user = "other";
        Check(journal.PreviousIntelRequestFor(cpu) == null, "History belongs to the requesting account");
        user = "tester";
        foreach (var marker in new[] { null, Guid.NewGuid().ToString("N") })
        {
            current = marker;
            Check(journal.BlockReason() == null && journal.SavedFor(cpu) != null &&
                journal.PreviousIntelRequestFor(cpu) == null, "A fresh or missing boot marker hides the previous request");
        }
        current = boot;
        Check(journal.BlockReason() == null, "Return to the matching boot");
        var saved = journal.SavedFor(cpu);
        var history = journal.PreviousIntelRequestFor(cpu);
        var exact = new ControlRange(-250, 0, -21) { ExactOffset = true };
        var caps = new Capabilities("Intel", exact, exact, new(40, 100, 85));
        Draft Display(Capabilities probe, bool review = false)
        {
            var draft = new Draft(probe, true, saved: saved, reviewVoltage: review);
            draft.ShowResults(null, false, history);
            return draft;
        }
        // Mailbox steps -21 and -22 both display as -21 mV.
        var rounded = Display(caps with { Cache = exact with { ExactOffset = false } });
        Check(!rounded.Split && !rounded.Voltage.HasResult && rounded.Thermal.HasResult,
            "An inexact Cache readback cannot verify a linked pair");
        rounded.Split = true;
        Check(rounded.Voltage.HasResult && !rounded.Cache.HasResult,
            "Splitting a rounded pair exposes only the exactly matching domain");
        var drift = Display(caps with { Core = exact with { Current = -22 }, Temperature = new(40, 100, 80) });
        Check(!drift.Voltage.HasResult && drift.Cache.HasResult && !drift.Thermal.HasResult,
            "A changed measurement hides only its own previous verification");
        var blank = Display(caps, review: true);
        Check(!blank.Voltage.HasResult && !blank.Cache.HasResult && blank.Thermal.HasResult,
            "Blank voltage controls awaiting review never inherit a badge");
        journal.Begin(cpu, new(Core: 0));
        journal.Complete(false, [new("Core", Outcome.Verified, "0 mV", VoltageDomain.Core)]);
        var zero = new Draft(caps with { Core = new(-250, 0, 0) }, true, saved: journal.SavedFor(cpu));
        zero.ShowResults(null, false, journal.PreviousIntelRequestFor(cpu));
        Check(zero.Voltage.HasResult && !zero.Cache.HasResult && !zero.Thermal.HasResult,
            "Explicit zero can match, but saved values carried over from other requests get no result");
        journal.Begin(cpu, new(82));
        journal.Complete(true, [new("Temperature", Outcome.Unknown, "Timeout")]);
        Check(journal.BlockReason() != null && journal.PreviousIntelRequestFor(cpu) == null,
            "An uncertain request blocks tuning without restoring the previous success");
    }

    private static void Reopen(string path, bool ignoreCore)
    {
        string name = ignoreCore ? "intel-reopen-failure" : "intel-reopen";
        string status = ignoreCore ? "Failed" : "Verified";
        string marker = Guid.NewGuid().ToString("N");
        var driver = DriverState.Ready;
        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        var services = new SignInServices(() => new("boot", "logon", true, null), () => false,
            () => new("bios", "windows", "package"), (_, _, _) => throw new InvalidOperationException("Unexpected countdown"));

        // Only the fake registers and the on-disk journal survive closing Mini.
        ulong temperature = 100UL << 16;
        uint core = 0, cache = 0, reply = 0;
        int writes = 0;
        ulong Read(uint address) => address switch
        {
            0x150 => reply, 0xCE => 1UL << 30, 0x1A2 => temperature,
            _ => throw new InvalidOperationException($"Unexpected register {address:X}")
        };
        void Write(uint address, ulong value)
        {
            if (address == 0x1A2) { writes++; temperature = value; return; }
            if (address != 0x150) throw new InvalidOperationException($"Unexpected register {address:X}");
            switch (value >> 32)
            {
                case 0x80000010: reply = core; return;
                case 0x80000210: reply = cache; return;
                case 0x80000011: if (!ignoreCore) core = (uint)value; break;
                case 0x80000211: cache = (uint)value; break;
                default: throw new InvalidOperationException($"Unexpected mailbox command {value:X}");
            }
            writes++;
            reply = 0;
        }

        MainWindow Open()
        {
            var journal = new SessionJournal(() => path, () => marker, () => "tester");
            var window = new MainWindow(new Preferences(), false, cpu, new IntelAdapter(cpu, Read, Write),
                simulatedDriver: () => driver, simulatedJournal: journal, simulatedSignIn: services);
            window.RefreshAsync().GetAwaiter().GetResult();
            return window;
        }

        var w = Open();
        ((DraftField)w.VoltageRow.DataContext).Text = "-20";
        ((DraftField)w.ThermalRow.DataContext).Text = "85";
        w.ApplyDraftAsync().GetAwaiter().GetResult();
        Draw(w, name + "-before");
        int initialWrites = writes;
        Check(initialWrites == (ignoreCore ? 2 : 3) && ShowsBadge(w.VoltageRow, status) &&
            ShowsBadge(w.ThermalRow, "Verified"), $"{name}: actual request before maintenance");
        string record = File.ReadAllText(path);
        bool closed = false;
        w.Closed += (_, _) => closed = true;
        w.CloseForMaintenance();
        Check(closed, $"{name}: the installer callback closes the original window");

        w = Open();
        Draw(w, name);
        Draw(w, name + "-compact", width: 460);
        Check(w.VoltageRow.LinkSwitch.IsChecked == true && ShowsBadge(w.VoltageRow, status) &&
            ShowsBadge(w.ThermalRow, "Verified") && w.ThermalRow.Number.Text == "85" &&
            w.VoltageRow.Number.Text == (ignoreCore ? "0" : "-20"), $"{name}: restore results alongside fresh readbacks");
        Check(w.ThermalRow.NoteText.Visibility == Visibility.Collapsed &&
            w.ThermalRow.ResultBadge.ToolTip.ToString()!.Contains("Previous request") &&
            w.VoltageRow.ResultBadge.ToolTip.ToString()!.Contains("Previous request"),
            $"{name}: badge details identify the previous request without repeating a verified value");
        if (ignoreCore)
            Check(w.VoltageRow.NoteText.Text.Contains("Previous request") &&
                w.VoltageRow.NoteText.Text.Contains("Core −20 mV failed. Still at 0 mV. Cache skipped."),
                "The failed request identifies the attempted offset separately from the live zero");
        w.VoltageRow.Number.SetCurrentValue(TextBox.TextProperty, "-15");
        w.Surface.UpdateLayout();
        Check(w.VoltageRow.ResultBadge.Visibility == Visibility.Collapsed && ShowsBadge(w.ThermalRow, "Verified"),
            $"{name}: editing hides just the historical voltage result");
        w.DiscardButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        w.Surface.UpdateLayout();
        Check(ShowsBadge(w.VoltageRow, status) && !w.DiscardButton.IsEnabled, $"{name}: discard restores the badge");
        w.VoltageRow.LinkSwitch.IsChecked = false;
        w.Surface.UpdateLayout();
        Check(ShowsBadge(w.VoltageRow, status) && ShowsBadge(w.CacheRow, ignoreCore ? "Skipped" : "Verified"),
            $"{name}: unlinking reveals the individual recorded outcomes");
        if (ignoreCore) Check(w.CacheRow.NoteText.Text.Contains("−20 mV"), "Skipped Cache identifies its own target");

        w.Navigate("Settings");
        Check(w.RequestSummary.Text.StartsWith("Previous request") &&
            w.RequestSummary.Text.Contains(ignoreCore ? "Core failed" : "verified") &&
            w.DeviceInfo.Visibility == Visibility.Collapsed,
            "Settings summarizes the previous request and its failures while folded");
        w.DetailsToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Draw(w, name + "-details", 980);
        string details = w.DeviceInfo.Text;
        Check(details.Contains("Previous request") && !details.Contains("Last request") &&
            details.Contains("85 °C") && details.Contains("Core -20 mV") && details.Contains("Cache -20 mV") &&
            details.Contains("Core · " + status) && details.Contains(ignoreCore ? "Cache · Skipped" : "Cache · Verified"),
            $"{name}: device details identify the earlier request and all its targets");
        w.Exit();

        w = Open();
        Draw(w, name + "-restart");
        Check(ShowsBadge(w.VoltageRow, status) && ShowsBadge(w.ThermalRow, "Verified") &&
            writes == initialWrites && File.ReadAllText(path) == record,
            $"{name}: maintenance and ordinary relaunches preserve the journal without reapplying");
        driver = DriverState.Unavailable;
        w.RefreshAsync().GetAwaiter().GetResult();
        Check(!((DraftField)w.VoltageRow.DataContext).HasResult && !((DraftField)w.ThermalRow.DataContext).HasResult,
            $"{name}: unavailable controls do not display historical badges");
        driver = DriverState.Ready;
        w.RefreshAsync().GetAwaiter().GetResult();
        w.Surface.UpdateLayout();
        Check(ShowsBadge(w.VoltageRow, status) && ShowsBadge(w.ThermalRow, "Verified"),
            $"{name}: a successful recheck restores eligible badges");
        w.HandlePowerChangeAsync(PowerModes.Suspend).GetAwaiter().GetResult();
        w.HandlePowerChangeAsync(PowerModes.Resume).GetAwaiter().GetResult();
        w.RefreshAsync().GetAwaiter().GetResult();
        w.Navigate("Settings");
        Check(!w.DeviceInfo.Text.Contains("Previous request") && !((DraftField)w.VoltageRow.DataContext).HasResult &&
            !((DraftField)w.ThermalRow.DataContext).HasResult && writes == initialWrites,
            $"{name}: wake clears history and rechecking does not bring it back");
        w.Exit();

        w = Open();
        if (ignoreCore)
        {
            ((DraftField)w.ThermalRow.DataContext).Text = "84";
            w.ApplyDraftAsync().GetAwaiter().GetResult();
            w.Navigate("Settings");
            Check(w.DeviceInfo.Text.Contains("Last request") && !w.DeviceInfo.Text.Contains("Previous request") &&
                !((DraftField)w.VoltageRow.DataContext).HasResult && writes == initialWrites + 1,
                "A new temperature request replaces the old failure and does not retry voltage");
        }
        else
        {
            w.ResetAsync().GetAwaiter().GetResult();
            w.RefreshAsync().GetAwaiter().GetResult();
            w.Navigate("Settings");
            Check(!w.DeviceInfo.Text.Contains("Previous request") && !((DraftField)w.VoltageRow.DataContext).HasResult &&
                !((DraftField)w.ThermalRow.DataContext).HasResult && writes == initialWrites,
                "Simulated Reset clears history even when registers still match");
        }
        w.Exit();
    }
}
