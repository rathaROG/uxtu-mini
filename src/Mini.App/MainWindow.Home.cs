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
    private (int Left, int Top)? lastPosition;
    private (RectPx Work, DpiScale Dpi)? fittedDisplay;
    private bool fitting, awaitingRestore;
    internal Func<IntPtr, RectPx?>? ScreenWorkArea { get; init; }

    private void InitializeWindowPlacement()
    {
        if (prefs.WindowWidth is double width) Width = width;
        if (prefs.WindowHeight is double height) Height = height;
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            // A hidden sign-in window gets its handle before Show. Prevent WPF
            // from centering it again on its first visible frame.
            if (prefs.WindowLeft is int left && prefs.WindowTop is int top &&
                MonitorBounds.RestorePosition(handle, left, top))
                WindowStartupLocation = WindowStartupLocation.Manual;
            HwndSource.FromHwnd(handle).AddHook(TrackWindowPlacement);
        };
        ContentRendered += (_, _) => lastPosition ??= MonitorBounds.Position(new WindowInteropHelper(this).Handle);
    }

    // A move can change the DPI and a resize can move the top or left edge.
    // Only WM_SIZING indicates a manual size choice. Save once per gesture.
    private IntPtr TrackWindowPlacement(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmEnterSizeMove = 0x0231, WmSizing = 0x0214, WmExitSizeMove = 0x0232;
        if (message == WmEnterSizeMove)
            lastPosition ??= MonitorBounds.Position(hwnd);
        if (message == WmSizing)
            resizeStart ??= new Size(Width, Height);
        if (message != WmExitSizeMove) return IntPtr.Zero;
        var start = resizeStart;
        resizeStart = null;
        if (Stopping || !IsVisible || WindowState != WindowState.Normal) return IntPtr.Zero;

        // A width-only drag on a short display must preserve the preferred height.
        bool widthChanged = start.HasValue && Width != start.Value.Width && Width >= MinimumWidth;
        bool heightChanged = start.HasValue && Height != start.Value.Height && Height >= MinimumHeight;
        if (widthChanged) prefs.WindowWidth = Width;
        if (heightChanged) prefs.WindowHeight = Height;
        SaveWindowPlacement(widthChanged || heightChanged);
        return IntPtr.Zero;
    }

    private void SaveWindowPlacement(bool resized = false)
    {
        if (closed || maintenanceRequested || WindowState != WindowState.Normal || (!resized && lastPosition == null)) return;
        var position = MonitorBounds.Position(new WindowInteropHelper(this).Handle);
        bool moved = lastPosition.HasValue && position.HasValue && lastPosition != position;
        if (!moved && !resized) return;
        if (position is { } point && (moved || prefs.WindowLeft == null || prefs.WindowTop == null))
        {
            lastPosition = point;
            prefs.WindowLeft = point.Left;
            prefs.WindowTop = point.Top;
        }
        Save();
    }

    // Windows can report the restored location before WPF has replaced the
    // maximized or minimized dimensions. Wait for both before fitting again.
    private void FinishRestore()
    {
        if (!awaitingRestore || WindowState != WindowState.Normal) return;
        awaitingRestore = false;
        FitWindowToScreen();
    }

    // Pages scroll within the user's window. Only display constraints can
    // change its size when showing, restoring or moving between monitors.
    private void FitWindowToScreen(bool moving = false)
    {
        if (fitting || awaitingRestore || resizeStart.HasValue || Stopping || !IsVisible ||
            WindowState != WindowState.Normal || ScreenWorkArea?.Invoke(new WindowInteropHelper(this).Handle) is not RectPx work)
            return;
        var dpi = VisualTreeHelper.GetDpi(this);
        // A work-area limit is temporary. On a new display, start with the
        // user's logical size instead of carrying over a previous reduction.
        bool changed = !fittedDisplay.HasValue || !fittedDisplay.Value.Equals((work, dpi));
        fittedDisplay = (work, dpi);
        var x = FitAxis(work.Left, work.Right, dpi.DpiScaleX, Left,
            changed ? prefs.WindowWidth ?? MinimumWidth : Width, MinimumWidth);
        var y = FitAxis(work.Top, work.Bottom, dpi.DpiScaleY, Top,
            changed ? prefs.WindowHeight ?? DefaultHeight : Height, MinimumHeight);
        if (moving && MinWidth == x.Minimum && MinHeight == y.Minimum && Height == y.Length && Width == x.Length) return;
        fitting = true;
        try
        {
            if (MinWidth != x.Minimum) MinWidth = x.Minimum;
            if (MinHeight != y.Minimum) MinHeight = y.Minimum;
            if (Height != y.Length) Height = y.Length;
            if (Width != x.Length) Width = x.Length;
            if (double.IsFinite(Top) && y.Position != Top) Top = y.Position;
            if (double.IsFinite(Left) && x.Position != Left) Left = x.Position;
        }
        finally { fitting = false; }
    }

    // Work-area coordinates are physical pixels, including negative positions
    // on displays above the primary screen. Window dimensions are logical units.
    internal static (double Position, double Length, double Minimum) FitAxis(int first, int last,
        double scale, double position, double desired, double minimum)
    {
        double start = first / scale;
        double available = Math.Floor((last - first) / scale);
        minimum = Math.Min(minimum, available);
        double length = Math.Clamp(desired, minimum, available);
        // WPF rounds the origin and size independently. Reserve the full pixel
        // when a fractional size would otherwise cross the work-area edge.
        double latest = (last - Math.Ceiling(length * scale)) / scale;
        return (Math.Clamp(position, start, Math.Max(start, latest)), length, minimum);
    }
}
