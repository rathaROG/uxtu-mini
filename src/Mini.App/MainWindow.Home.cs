using System;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using UxtuMini.Core;
using UxtuMini.Platform;

namespace UxtuMini;

public partial class MainWindow
{
    private void ShowAvailability(DriverState state, Capabilities caps)
    {
        currentDriver = state;
        bool driverReady = state == DriverState.Ready;
        controlsUnavailable = !driverReady ||
            !(caps.Core.Available || caps.Cache.Available || caps.Temperature.Available);
        DriverStatus.Text = state.Describe();
        MissingDriver.Visibility = ShowIf(state == DriverState.Missing);
        RetryCheck.Visibility = ShowIf(state != DriverState.Missing);
        DriverPanel.Visibility = MonitoringBar.Visibility = ShowIf(controlsUnavailable);
        Footer.Visibility = ShowIf(!controlsUnavailable && Home.Visibility == Visibility.Visible);
        DriverLink.Visibility = ShowIf(state is DriverState.Missing or DriverState.Inactive);
        DriverHeading.Text = driverReady ? "CPU controls unavailable" : DriverStatus.Text;
        DriverAdvice.Text = state switch
        {
            DriverState.Missing => "Mini needs the PawnIO driver for CPU controls. You can still use the game overlay.",
            DriverState.Ready when controlsUnavailable => string.Join(" ", new[]
                { caps.Core.Unavailable, caps.Cache.Unavailable, caps.Temperature.Unavailable }
                .Where(reason => !string.IsNullOrWhiteSpace(reason)).Distinct()),
            _ => ""
        };
        DriverAdvice.Visibility = ShowIf(DriverAdvice.Text.Length > 0);
    }

    private void ShowFields(Draft fields)
    {
        // A failed or uncertain write can disable the control it belongs to.
        // Keep its outcome visible until the usual refresh rules clear it.
        bool voltage = fields.Voltage.Range.Available || fields.Voltage.HasResult;
        bool thermal = fields.Thermal.Range.Available || fields.Thermal.HasResult;
        VoltageRow.Visibility = ShowIf(voltage);
        ThermalRow.Visibility = ShowIf(thermal);
        FieldDivider.Visibility = ShowIf(voltage && thermal);
        EditPanel.Visibility = ShowIf(voltage || thermal);
        UnavailableNote.Text = controlsUnavailable ? "" :
            !voltage ? fields.Voltage.Note : !thermal ? fields.Thermal.Note : "";
        UnavailableNote.Visibility = ShowIf(!string.IsNullOrWhiteSpace(UnavailableNote.Text));
    }

    // Keep the footer still while typing. Only page and section changes affect
    // the preferred size. Once resized by hand the window uses its scrollbars.
    private const double CompactHeight = 522;
    private double automaticHeight = CompactHeight;

    private void RefreshWindowHeight(bool enteringScreen = false)
    {
        if (Stopping || WindowState != WindowState.Normal || Math.Abs(Height - automaticHeight) > 1) return;
        bool expanded = ReapplyOptions.Visibility == Visibility.Visible;
        double target = CompactHeight;
        if (Detail.Visibility == Visibility.Visible) target = 652;
        else if (controlsUnavailable && EditPanel.Visibility != Visibility.Visible &&
                 ReapplyPanel.Visibility != Visibility.Visible) target = MinHeight;
        else
        {
            if (expanded && (!intel || FieldDivider.Visibility == Visibility.Visible))
                target = intel ? 652 : 690;
            if (CachePanel.Visibility == Visibility.Visible) target += 100;
        }
        if (!enteringScreen && target == automaticHeight) return;

        if (IsVisible && !simulated && MonitorBounds.TryGet(new WindowInteropHelper(this).Handle, out var screen))
        {
            var fit = FitToWorkArea(screen.Work, VisualTreeHelper.GetDpi(this).DpiScaleY, Top, target, MinHeight);
            if ((enteringScreen || fit.Height > Height) && double.IsFinite(Top) && fit.Top != Top) Top = fit.Top;
            target = fit.Height;
        }
        Height = automaticHeight = target;
    }

    // Work-area coordinates are physical pixels, including negative positions
    // on displays above the primary screen. Window dimensions are logical units.
    internal static (double Top, double Height) FitToWorkArea(RectPx work, double scale, double top,
        double desiredHeight, double minimum)
    {
        double start = work.Top / scale, end = work.Bottom / scale;
        double height = Math.Min(desiredHeight, Math.Max(minimum, Math.Floor(end - start)));
        return (Math.Clamp(top, start, Math.Max(start, end - height)), height);
    }
}
