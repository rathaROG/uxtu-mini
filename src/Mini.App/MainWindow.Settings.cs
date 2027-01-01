using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using UxtuMini.Core;
using UxtuMini.Platform;

namespace UxtuMini;

public partial class MainWindow
{
    internal Action<string>? SimulatedCopyDetails { get; init; }
    private int copyFeedbackId;
    private DriverState? currentDriver;

    private void ShowDeviceSummary(string? issue)
    {
        // An installed package does not imply access to the driver.
        string version = Regex.Match(systemDetails, @"^PawnIO package ([\d.]+)\b").Groups[1].Value;
        string status = currentDriver == DriverState.Ready && version.Length > 0
            ? $"PawnIO {version}" : DriverStatus.Text;
        // The missing-driver card already identifies the problem and offers installation help.
        DeviceSummary.Text = currentDriver == DriverState.Missing ? CpuName.Text : $"{CpuName.Text}  ·  {status}";
        DeviceSummary.SetResourceReference(ForegroundProperty,
            currentDriver is DriverState.Inactive or DriverState.Denied or DriverState.Unavailable
                ? "WarningBrush" : "SecondaryBrush");

        var results = report?.Results ?? previousRequest?.Results;
        string title = report != null ? "Last request" : "Previous request";
        RequestSummary.Text = results == null ? "" : $"{title}  ·  {SummarizeRequest(results)}";
        RequestSummary.Visibility = ShowIf(results != null);
        RequestSummary.ToolTip = (report?.Time ?? previousRequest?.Time)?.ToLocalTime().ToString("g");
        RequestSummary.SetResourceReference(ForegroundProperty,
            results?.Any(r => r.Status is not (Outcome.Verified or Outcome.Accepted)) == true ? "WarningBrush" : "SecondaryBrush");

        DeviceWarning.Text = string.Join("\n", new[] { issue, resetBlockedReason,
            currentDriver == DriverState.Ready && controlsUnavailable ? DriverAdvice.Text : null,
            systemDetails == "System details unavailable" ? systemDetails : null }
            .Where(s => !string.IsNullOrEmpty(s) && s != StartupNotice.Text).Distinct());
        DeviceWarning.Visibility = ShowIf(DeviceWarning.Text.Length != 0);
    }

    private static string SummarizeRequest(IReadOnlyList<OperationResult> results)
    {
        if (results.Count == 0) return "No results";
        static string Status(Outcome outcome) => outcome switch
        {
            Outcome.Accepted => "accepted (unverified)",
            Outcome.NotSent => "not sent",
            _ => outcome.ToString().ToLowerInvariant()
        };

        // Preserve individual failures and partial AMD acceptance, even when folded.
        var first = results[0].Status;
        if (first is Outcome.Verified or Outcome.Accepted &&
            results.All(r => r.Status == first && !FieldResult.IsGeneral(r)))
        {
            bool voltage = results.Any(r => r.Domain != null);
            bool temperature = results.Any(r => r.Domain == null);
            string controls = voltage && temperature ? "Voltage and temperature" : voltage ? "Voltage" : "Temperature";
            return $"{controls} {Status(first)}";
        }
        return string.Join("  ·  ", results.Select(r => $"{r.Label} {Status(r.Status)}"));
    }

    private void ToggleDetails(object sender, RoutedEventArgs e) =>
        SetDetailsExpanded(DeviceInfo.Visibility != Visibility.Visible);

    private void SetDetailsExpanded(bool expanded)
    {
        DeviceInfo.Visibility = ShowIf(expanded);
        DetailsToggle.Content = expanded ? "Hide details   ▴" : "Show details   ▾";
        AutomationProperties.SetName(DetailsToggle, expanded ? "Hide details" : "Show details");
    }

    private async void CopyDetails(object sender, RoutedEventArgs e)
    {
        int id = ++copyFeedbackId;
        try
        {
            if (simulated) SimulatedCopyDetails?.Invoke(DeviceInfo.Text);
            else Clipboard.SetText(DeviceInfo.Text);
            CopyFeedback.Text = "Copied";
        }
        catch (ExternalException)
        {
            SetDetailsExpanded(true);
            DeviceInfo.Focus();
            DeviceInfo.SelectAll();
            CopyFeedback.Text = "Try Ctrl+C";
        }
        if (simulated) return;
        await Task.Delay(TimeSpan.FromSeconds(2));
        if (id == copyFeedbackId && !closed) CopyFeedback.Text = "";
    }
}
