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

    public const double MinimumWidth = 460;
    public const double DefaultHeight = 680;
    public const double MinimumHeight = 560;

    private Size? resizeStart;

    private void InitializeWindowSize()
    {
        if (prefs.WindowWidth is double width) Width = width;
        if (prefs.WindowHeight is double height) Height = height;
        SourceInitialized += (_, _) =>
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(TrackResize);
    }

    // WM_SIZING precedes the user's first size change. WM_EXITSIZEMOVE also
    // fires for moves, so only commit after a resize, once per gesture.
    private IntPtr TrackResize(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmSizing = 0x0214, WmExitSizeMove = 0x0232;
        if (message == WmSizing)
            resizeStart ??= new Size(Width, Height);
        if (message != WmExitSizeMove || resizeStart is not Size start) return IntPtr.Zero;
        resizeStart = null;
        if (Stopping || !IsVisible || WindowState != WindowState.Normal) return IntPtr.Zero;

        // A width-only drag on a short display must preserve the preferred height.
        bool widthChanged = Width != start.Width && Width >= MinimumWidth;
        bool heightChanged = Height != start.Height && Height >= MinimumHeight;
        if (widthChanged) prefs.WindowWidth = Width;
        if (heightChanged) prefs.WindowHeight = Height;
        if (widthChanged || heightChanged) Save();
        return IntPtr.Zero;
    }

    // Pages scroll within the user's window. Only display constraints can
    // change its size when showing, restoring or moving between monitors.
    private void FitWindowToScreen(bool moving = false)
    {
        if (simulated || Stopping || !IsVisible || WindowState != WindowState.Normal ||
            !MonitorBounds.TryGet(new WindowInteropHelper(this).Handle, out var screen)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var work = screen.Work;
        var x = FitAxis(work.Left, work.Right, dpi.DpiScaleX, Left, Width, MinimumWidth);
        var y = FitAxis(work.Top, work.Bottom, dpi.DpiScaleY, Top, Height, MinimumHeight);
        if (moving && MinWidth == x.Minimum && MinHeight == y.Minimum && Height == y.Length && Width == x.Length) return;
        if (MinWidth != x.Minimum) MinWidth = x.Minimum;
        if (MinHeight != y.Minimum) MinHeight = y.Minimum;
        if (Height != y.Length) Height = y.Length;
        if (Width != x.Length) Width = x.Length;
        if (double.IsFinite(Top) && y.Position != Top) Top = y.Position;
        if (double.IsFinite(Left) && x.Position != Left) Left = x.Position;
    }

    // Work-area coordinates are physical pixels, including negative positions
    // on displays above the primary screen. Window dimensions are logical units.
    internal static (double Position, double Length, double Minimum) FitAxis(int first, int last,
        double scale, double position, double desired, double minimum)
    {
        double start = first / scale, end = last / scale;
        double available = Math.Floor((last - first) / scale);
        minimum = Math.Min(minimum, available);
        double length = Math.Clamp(desired, minimum, available);
        return (Math.Clamp(position, start, Math.Max(start, end - length)), length, minimum);
    }
}
