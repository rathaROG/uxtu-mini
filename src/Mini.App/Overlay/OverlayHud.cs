using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace UxtuMini.Overlay;

/// <summary>Independent of the main window so minimizing Mini cannot minimize the game display.</summary>
internal sealed class OverlayHud : Window
{
    private const int SideInsetPx = 16;
    private readonly Viewbox _fit = new() { StretchDirection = StretchDirection.DownOnly };
    private readonly ReadingStrip _strip;
    private readonly Border _border;
    private readonly WrapPanel _names = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _cpuName, _gpuName;
    private readonly Run _gpuModel = new();
    private string? _gpuId;
    private readonly Dictionary<Metric, Run> _values = new();
    private readonly Dictionary<Metric, Graph> _graphs = new();
    private readonly Brush _text = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : ColorBrush(243, 246, 250);
    private readonly Brush _label = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : ColorBrush(182, 198, 212);
    private const string AccentKey = "OverlayAccentBrush";
    private readonly Brush _line = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : ColorBrush(56, 68, 79);
    private OverlayOptions? _options;
    private IntPtr _handle;
    private readonly OverlayOrder _order = new();
    private long _nextGraph;

    private static Brush ColorBrush(byte red, byte green, byte blue) =>
        new SolidColorBrush(Color.FromRgb(red, green, blue));

    public OverlayHud(string? cpuName = null)
    {
        Title = "UXTU Mini · Game overlay";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        Topmost = true;
        ShowInTaskbar = false;
        IsVisibleChanged += (_, _) => _order.Invalidate();
        SizeToContent = SizeToContent.WidthAndHeight;
        Focusable = false;
        IsHitTestVisible = false;
        UseLayoutRounding = true;
        FontFamily = new FontFamily("Segoe UI");
        FontWeight = FontWeights.SemiBold;
        Typography.SetNumeralAlignment(this, FontNumeralAlignment.Tabular);
        _cpuName = AddName("CPU", new Run(string.IsNullOrWhiteSpace(cpuName) ? "—" : cpuName));
        _gpuName = AddName("GPU", _gpuModel);
        _strip = new ReadingStrip(_line);
        _border = new Border
        {
            Background = SystemParameters.HighContrast ? SystemColors.WindowBrush : ColorBrush(10, 17, 25),
            BorderBrush = _line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(6),
            Child = new StackPanel { Children = { _strip, _names } }
        };
        _fit.Child = _border;
        Content = _fit;
    }

    private TextBlock AddName(string label, Run model)
    {
        var text = new TextBlock
        {
            Foreground = _text, FontSize = 13, Margin = new Thickness(12, 3, 12, 5),
            TextTrimming = TextTrimming.CharacterEllipsis, Visibility = Visibility.Collapsed
        };
        text.Inlines.Add(new Run(label + "  ") { Foreground = _label });
        text.Inlines.Add(model);
        _names.Children.Add(text);
        return text;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_handle).AddHook(OnDisplayMessage);
        const int exStyle = -20, transparent = 0x20, layered = 0x80000, tool = 0x80, noActivate = 0x08000000;
        int style = GetWindowLong(_handle, exStyle);
        SetWindowLong(_handle, exStyle, style | transparent | layered | tool | noActivate);
    }

    private IntPtr OnDisplayMessage(IntPtr hwnd, int message, IntPtr wp, IntPtr lp, ref bool handled)
    {
        // WM_DISPLAYCHANGE and WM_DPICHANGED can arrive before the game finishes
        // rebuilding its swap chain. Recheck on the next UI tick and after settling.
        if (message is 0x007E or 0x02E0) _order.Invalidate();
        return IntPtr.Zero;
    }

    internal void Update(OverlayOptions options, SensorData sensors, FrameSample? frames, string? api)
    {
        if (_options?.Readings != options.Readings)
        {
            BuildStrip(options.Readings);
            _cpuName.Visibility = options.Readings.HasFlag(Metric.CpuName) ? Visibility.Visible : Visibility.Collapsed;
            _gpuName.Visibility = options.Readings.HasFlag(Metric.GpuName) ? Visibility.Visible : Visibility.Collapsed;
        }
        if (_gpuId != sensors.GpuId || _options?.DedicatedGpuOnly != options.DedicatedGpuOnly)
        {
            _gpuId = sensors.GpuId;
            if (_graphs.TryGetValue(Metric.GpuGraph, out var graph)) graph.Add(null);
        }
        if (_options?.ScalePercent != options.ScalePercent)
            _border.LayoutTransform = new ScaleTransform(options.ScalePercent / 100d, options.ScalePercent / 100d);
        _options = options;
        Opacity = SystemParameters.HighContrast ? 1 : options.OpacityPercent / 100d;
        foreach (var (metric, run) in _values)
        {
            string value = metric switch
            {
                Metric.Fps => frames?.Fps.ToString("0"),
                Metric.FrameTime => frames?.FrameTimeMs.ToString("0.0"),
                Metric.OnePercent => frames?.OnePercentLow.ToString("0"),
                Metric.PointOnePercent => frames?.PointOnePercentLow.ToString("0"),
                Metric.Api => api,
                Metric.Vram => Memory(sensors[metric], sensors.VramTotal),
                Metric.Memory => Memory(sensors[metric], sensors.MemoryTotal),
                Metric.BatteryTime when sensors[metric] is double seconds =>
                    $"~{(int)(seconds / 3600)}h {(int)(seconds / 60) % 60:00}",
                Metric.Charge when sensors.Charging && sensors[metric] is double charge => $"+{charge:0}",
                _ => sensors[metric]?.ToString("0")
            } ?? "—";
            if (run.Text != value) run.Text = value;
        }

        var model = string.IsNullOrWhiteSpace(sensors.GpuName) ? "—" : sensors.GpuName;
        if (_gpuModel.Text != model) _gpuModel.Text = model;

        if (Environment.TickCount64 < _nextGraph) return;
        _nextGraph = Environment.TickCount64 + 1000;
        foreach (var (metric, graph) in _graphs)
            graph.Add(metric switch
            {
                Metric.FrameGraph => frames?.FrameTimeMs,
                Metric.CpuGraph => sensors[Metric.CpuPower],
                _ => sensors[Metric.GpuPower]
            });
    }

    private static string? Memory(double? used, double? total) => used == null ? null :
        total == null ? $"{used:0.0}" : $"{used:0.0}/{total:0.#}";

    internal void ResetFrames()
    {
        if (_graphs.TryGetValue(Metric.FrameGraph, out var graph)) graph.Add(null);
    }

    private void BuildStrip(Metric selected)
    {
        _strip.Children.Clear();
        _values.Clear();
        _graphs.Clear();
        _nextGraph = 0;
        Add(Metric.Fps, "", "FPS");
        Add(Metric.FrameTime, "", "ms");
        Add(Metric.OnePercent, "1% low", "FPS");
        Add(Metric.PointOnePercent, "0.1% low", "FPS");
        Add(Metric.Api, "", "API");
        Add(Metric.FrameGraph, "ms");
        Add(Metric.CpuTemperature, "CPU", "°C");
        Add(Metric.CpuLoad, "CPU", "%");
        Add(Metric.CpuClock, "CPU", "MHz");
        Add(Metric.CpuPower, "CPU", "W");
        Add(Metric.CpuGraph, "CPU W");
        Add(Metric.GpuTemperature, "GPU", "°C");
        Add(Metric.GpuLoad, "GPU", "%");
        Add(Metric.GpuClock, "GPU", "MHz");
        Add(Metric.GpuPower, "GPU", "W");
        Add(Metric.GpuGraph, "GPU W");
        Add(Metric.Vram, "VRAM", "GB");
        Add(Metric.Memory, "RAM", "GB");
        Add(Metric.Charge, "Battery", "%");
        Add(Metric.BatteryTime, "Left");
        Add(Metric.BatteryPower, "Battery", "W");

        void Add(Metric metric, string label, string unit = "")
        {
            if (!selected.HasFlag(metric)) return;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            if (label.Length > 0) panel.Children.Add(Label(label + "  "));
            if (metric is Metric.FrameGraph or Metric.CpuGraph or Metric.GpuGraph)
            {
                var graph = _graphs[metric] = new Graph(_label);
                panel.Children.Add(graph.View);
            }
            else
            {
                var value = new TextBlock
                {
                    FontSize = 21, VerticalAlignment = VerticalAlignment.Center
                };
                if (metric == Metric.Fps) value.SetResourceReference(TextBlock.ForegroundProperty, AccentKey);
                else value.Foreground = _text;
                value.Inlines.Add(_values[metric] = new Run("—"));
                panel.Children.Add(value);
                if (unit.Length > 0) panel.Children.Add(Label("  " + unit));
            }

            _strip.Children.Add(new Border
            {
                BorderThickness = new Thickness(1, 0, 0, 0),
                MinWidth = metric is Metric.Fps or Metric.FrameTime ? 106 : 125,
                Padding = new Thickness(14, 0, 14, 0),
                Margin = new Thickness(0, 5, 0, 5),
                Child = panel
            });
        }

        TextBlock Label(string text) => new()
        {
            Text = text, Foreground = _label, FontSize = 14, VerticalAlignment = VerticalAlignment.Center
        };
    }

    // Measure each value at its natural width. Wrap whole readings, center
    // short rows and draw a divider only between neighbours in the same row.
    private sealed class ReadingStrip(Brush divider) : Panel
    {
        private double _limit = double.PositiveInfinity;
        internal double LineWidth
        {
            set
            {
                if (_limit == value) return;
                _limit = value;
                InvalidateMeasure();
            }
        }

        protected override Size MeasureOverride(Size available)
        {
            var unbounded = new Size(double.PositiveInfinity, double.PositiveInfinity);
            foreach (UIElement item in Children) item.Measure(unbounded);
            return Rows(Math.Min(_limit, available.Width), arrange: false);
        }

        protected override Size ArrangeOverride(Size size)
        {
            Rows(size.Width, arrange: true);
            return size;
        }

        private Size Rows(double limit, bool arrange)
        {
            double widest = 0, y = 0;
            for (int first = 0; first < Children.Count;)
            {
                double width = 0, height = 0;
                int end = first;
                while (end < Children.Count)
                {
                    var item = Children[end].DesiredSize;
                    if (end > first && width + item.Width > limit + 0.001) break;
                    width += item.Width;
                    height = Math.Max(height, item.Height);
                    end++;
                }
                if (arrange)
                {
                    double x = (limit - width) / 2;
                    for (int index = first; index < end; index++)
                    {
                        var cell = (Border)Children[index];
                        cell.BorderBrush = index == first ? null : divider;
                        cell.Arrange(new Rect(x, y, cell.DesiredSize.Width, height));
                        x += cell.DesiredSize.Width;
                    }
                }
                widest = Math.Max(widest, width);
                y += height;
                first = end;
            }
            return new Size(widest, y);
        }
    }

    // Win32 supplies physical pixels. WPF lays out the readings in logical
    // units before the user's scale transform and the monitor's DPI transform.
    internal void FitToDisplay(int displayWidthPx, int workWidthPx, int workHeightPx, DpiScale dpi)
    {
        if (_options == null) return;
        int requested = (int)(displayWidthPx * (double)_options.MaxWidthPercent / 100);
        int available = Math.Max(1, workWidthPx - 2 * SideInsetPx);
        double width = Math.Clamp(requested, 1, available) / dpi.DpiScaleX;
        // The Viewbox only shrinks a row if one reading cannot fit at the
        // requested scale or if all the wrapped rows are taller than the screen.
        double scale = _options.ScalePercent / 100d;
        double inset = 2 * (_border.Padding.Left + _border.BorderThickness.Left);
        double lineWidth = Math.Max(1, width / scale - inset);
        _strip.LineWidth = lineWidth;
        _names.MaxWidth = Math.Max(125, lineWidth);
        _cpuName.MaxWidth = _gpuName.MaxWidth = _names.MaxWidth - 24;
        _fit.MaxWidth = width;
        _fit.MaxHeight = Math.Max(1, workHeightPx - 2 * SideInsetPx) / dpi.DpiScaleY;
    }

    internal void Place(IntPtr foreground, long? now = null)
    {
        if (_handle == IntPtr.Zero || _options == null) return;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(foreground, 1), ref info)) return;
        var area = info.Work;
        FitToDisplay(info.Monitor.Right - info.Monitor.Left, area.Right - area.Left, area.Bottom - area.Top,
            VisualTreeHelper.GetDpi(this));

        if (!GetWindowRect(_handle, out var window)) return;
        var (x, y) = Coordinates(_options.Position, area.Left, area.Top, area.Right, area.Bottom,
            window.Right - window.Left, window.Bottom - window.Top, _options.EdgeMarginPx);
        GetWindowRect(foreground, out var game);
        bool move = x != window.Left || y != window.Top;
        if (!_order.NeedsPlacement(now ?? Environment.TickCount64, foreground,
            (game.Left, game.Top, game.Right, game.Bottom), move, IsObscured)) return;

        const int noSize = 0x01, noMove = 0x02, noActivate = 0x10, noOwnerOrder = 0x200;
        int flags = noSize | noActivate | noOwnerOrder | (move ? 0 : noMove);
        if (!SetWindowPos(_handle, new IntPtr(-1), x, y, 0, 0, flags)) _order.Invalidate();
    }

    private bool IsObscured(IntPtr game)
    {
        const int exStyle = -20, topmost = 0x08;
        if ((GetWindowLong(_handle, exStyle) & topmost) == 0) return true;
        if (game == IntPtr.Zero || (GetWindowLong(game, exStyle) & topmost) == 0) return false;
        return OverlayOrder.IsAbove(_handle, game, static window => GetWindow(window, 3 /* GW_HWNDPREV */));
    }

    // Both rectangles come from Win32 in physical pixels, including negative
    // origins on secondary displays. Recalculate using the current HUD size.
    internal static (int X, int Y) Coordinates(Corner position, int left, int top, int right, int bottom,
        int width, int height, int edgeMarginPx)
    {
        int spareX = Math.Max(0, right - left - width);
        int spareY = Math.Max(0, bottom - top - height);
        int side = Math.Min(SideInsetPx, spareX);
        int edge = Math.Clamp(edgeMarginPx, 0, spareY);
        int x = position switch
        {
            Corner.TopCenter => spareX / 2,
            Corner.TopRight or Corner.BottomRight => spareX - side,
            _ => side
        };
        int y = position is Corner.BottomLeft or Corner.BottomRight ? spareY - edge : edge;
        return (left + x, top + y);
    }

    private sealed class Graph
    {
        private readonly Queue<double> _history = new();
        private readonly Polyline _line = new() { StrokeThickness = 1.5 };
        private readonly TextBlock _missing = new()
        {
            Text = "—", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        public Grid View { get; } = new() { Width = 96, Height = 24, VerticalAlignment = VerticalAlignment.Center };

        public Graph(Brush label)
        {
            _line.SetResourceReference(Shape.StrokeProperty, AccentKey);
            _missing.Foreground = label;
            View.Children.Add(_line);
            View.Children.Add(_missing);
        }

        public void Add(double? sample)
        {
            if (!sample.HasValue)
            {
                _history.Clear();
                _line.Points = null;
                _missing.Visibility = Visibility.Visible;
                return;
            }
            _history.Enqueue(sample.Value);
            if (_history.Count == 1) return;
            _missing.Visibility = Visibility.Collapsed;
            if (_history.Count > 60) _history.Dequeue();
            double high = Math.Max(1, _history.Max());
            int x = 60 - _history.Count;
            var points = new PointCollection();
            foreach (var value in _history)
                points.Add(new Point(x++ * 95d / 59, 23 - Math.Clamp(value / high, 0, 1) * 22));
            points.Freeze();
            _line.Points = points;
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct RectPx { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public RectPx Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RectPx rect);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, int flags);
}
