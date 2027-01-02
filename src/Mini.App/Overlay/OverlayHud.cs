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
using UxtuMini.Platform;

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
    private readonly SolidColorBrush _text = new(), _label = new(), _line = new(), _background = new();
    private const string AccentKey = "OverlayAccentBrush";
    private OverlayOptions? _options;
    private bool _sample;
    private IntPtr _handle;
    private readonly OverlayOrder _order = new();
    private long _nextGraph;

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
        IsVisibleChanged += (_, _) =>
        {
            // Enabling auto-sizing before the first Show can leave a small strip
            // centered in a minimum-sized native window until the readings change.
            if (IsVisible) SizeToContent = SizeToContent.WidthAndHeight;
            _order.Invalidate();
        };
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
            Background = _background,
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

    // The HUD can outlive a Windows contrast theme change. Keep our brushes
    // mutable and apply opacity only to the fill, never to the window.
    internal void ApplyPalette(int opacityPercent, bool highContrast)
    {
        _background.Color = highContrast ? SystemColors.WindowColor : Color.FromRgb(10, 17, 25);
        _background.Opacity = highContrast ? 1 : opacityPercent / 100d;
        _text.Color = highContrast ? SystemColors.WindowTextColor : Color.FromRgb(243, 246, 250);
        _label.Color = highContrast ? SystemColors.WindowTextColor : Color.FromRgb(224, 235, 245);
        _line.Color = highContrast ? SystemColors.WindowTextColor : Color.FromRgb(88, 102, 117);
    }

    internal void Update(OverlayOptions options, SensorData sensors, FrameSample? frames, string? api, bool sample = false)
    {
        if (_options?.Readings != options.Readings || _sample != sample)
        {
            _sample = sample;
            BuildStrip(options.Readings);
            _cpuName.Visibility = options.Readings.HasFlag(Metric.CpuName) ? Visibility.Visible : Visibility.Collapsed;
            _gpuName.Visibility = options.Readings.HasFlag(Metric.GpuName) ? Visibility.Visible : Visibility.Collapsed;
        }
        if (_gpuId != sensors.GpuId || _options?.DedicatedGpuOnly != options.DedicatedGpuOnly)
        {
            _gpuId = sensors.GpuId;
            if (!sample && _graphs.TryGetValue(Metric.GpuGraph, out var graph)) graph.Add(null);
        }
        if (_options?.ScalePercent != options.ScalePercent)
            _border.LayoutTransform = new ScaleTransform(options.ScalePercent / 100d, options.ScalePercent / 100d);
        _options = options;
        ApplyPalette(options.OpacityPercent, SystemParameters.HighContrast);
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

        // Frame peaks follow the capture clock. Even a five-second redraw must
        // show every intervening second rather than one point per redraw.
        if (_graphs.TryGetValue(Metric.FrameGraph, out var frameGraph))
            frameGraph.Plot(frames?.PeakFrameTimesMs, sample);
        if (sample) return;
        if (Environment.TickCount64 < _nextGraph) return;
        _nextGraph = Environment.TickCount64 + 1000;
        if (_graphs.TryGetValue(Metric.CpuGraph, out var cpu)) cpu.Add(sensors[Metric.CpuPower]);
        if (_graphs.TryGetValue(Metric.GpuGraph, out var gpu)) gpu.Add(sensors[Metric.GpuPower]);
    }

    private static string? Memory(double? used, double? total) => used == null ? null :
        total == null ? $"{used:0.0}" : $"{used:0.0}/{total:0.#}";

    internal void ResetFrames()
    {
        if (_graphs.TryGetValue(Metric.FrameGraph, out var graph)) graph.Plot(null);
    }

    private void BuildStrip(Metric selected)
    {
        _strip.Children.Clear();
        _values.Clear();
        _graphs.Clear();
        _nextGraph = 0;
        if (_sample)
        {
            var sample = Label("SAMPLE");
            sample.SetResourceReference(TextBlock.ForegroundProperty, AccentKey);
            _strip.Children.Add(new Border { Child = sample, Padding = new Thickness(12, 5, 12, 5) });
        }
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
        Add(Metric.BatteryTime, "Battery");
        Add(Metric.BatteryPower, "Battery", "W");

        void Add(Metric metric, string label, string unit = "")
        {
            if (!selected.HasFlag(metric)) return;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            if (label.Length > 0) panel.Children.Add(Label(label + "  "));
            bool frameValue = metric is Metric.Fps or Metric.FrameTime;
            _strip.Children.Add(new ReadingCell(label)
            {
                BorderThickness = new Thickness(1, 0, 0, 0),
                MinWidth = frameValue ? 106 : 125,
                // Allow the extra leading digit in the two unlabeled frame readings.
                Padding = frameValue ? new Thickness(6, 0, 18, 0) : new Thickness(12, 0, 12, 0),
                Margin = new Thickness(0, 5, 0, 5),
                Child = panel
            });
            if (metric is Metric.FrameGraph or Metric.CpuGraph or Metric.GpuGraph)
            {
                var graph = _graphs[metric] = new Graph(_label);
                panel.Children.Add(graph.View);
                if (_sample && metric == Metric.CpuGraph)
                    graph.Plot([21, 28, 27, 35, 29, 32, 24, 35, 41, 28, 34, 36], sample: true);
                if (_sample && metric == Metric.GpuGraph)
                    graph.Plot([80, 84, 100, 95, 116, 102, 104, 98, 102, 108, 95, 104], sample: true);
            }
            else
            {
                var value = new TextBlock
                {
                    FontSize = 21, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right
                };
                if (metric == Metric.Fps) value.SetResourceReference(TextBlock.ForegroundProperty, AccentKey);
                else value.Foreground = _text;
                panel.Children.Add(value);
                // Measure once with the HUD's font and tabular digits. Reserve
                // space inside each cell so joined readings and units stay put.
                // Unusually large values can still grow instead of being clipped.
                string example = metric switch
                {
                    Metric.FrameTime => 8888.8.ToString("0.0"),
                    Metric.Fps or Metric.OnePercent or Metric.PointOnePercent or
                        Metric.CpuClock or Metric.GpuClock => "8888",
                    Metric.Api => "D3D9",
                    Metric.Memory or Metric.Vram => Memory(888.8, 888.8)!,
                    Metric.Charge => "+100",
                    Metric.BatteryTime => "~88h 88",
                    _ => "888"
                };
                value.Inlines.Add(_values[metric] = new Run(example));
                value.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                value.MinWidth = Math.Ceiling(value.DesiredSize.Width);
                if (unit.Length > 0) panel.Children.Add(Label("  " + unit));
            }
        }

        TextBlock Label(string text) => new()
        {
            Text = text, Foreground = _label, FontSize = 14, VerticalAlignment = VerticalAlignment.Center
        };
    }

    // Consecutive readings with the same device share a label and divider.
    // Keep individual values intact when even the device is wider than a row.
    private sealed class ReadingCell(string label) : Border
    {
        internal string? Device { get; } = label is "CPU" or "GPU" or "Battery" ? label : null;
        internal bool Joined { get; private set; }

        internal void Join(bool joined)
        {
            if (Joined == joined) return;
            Joined = joined;
            ((StackPanel)Child).Children[0].Visibility = joined ? Visibility.Collapsed : Visibility.Visible;
            MinWidth = joined ? 0 : 125;
            Padding = new Thickness(joined ? 0 : 12, 0, 12, 0);
        }
    }

    // Wrap whole groups, center short rows and draw dividers only between groups.
    private sealed class ReadingStrip(Brush divider) : Panel
    {
        private double _limit = double.PositiveInfinity;
        private double _wrapWidth;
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
            _wrapWidth = Math.Min(_limit, available.Width);
            double groupWidth = 0;
            string? device = null;
            foreach (UIElement item in Children)
            {
                var cell = item as ReadingCell;
                cell?.Join(device != null && device == cell.Device);
                item.Measure(unbounded);
                if (cell is { Joined: true } && groupWidth + item.DesiredSize.Width > _wrapWidth + 0.001)
                {
                    cell.Join(false);
                    cell.Measure(unbounded);
                }
                device = cell?.Device;
                groupWidth = (cell is { Joined: true } ? groupWidth : 0) + item.DesiredSize.Width;
            }
            return Rows();
        }

        protected override Size ArrangeOverride(Size size)
        {
            // DPI rounding can make the final width a fraction smaller than
            // requested. Reflowing now could add a row with no measured height.
            Rows(size.Width);
            return size;
        }

        private Size Rows(double? arrangedWidth = null)
        {
            double widest = 0, y = 0;
            for (int first = 0; first < Children.Count;)
            {
                double width = 0, height = 0;
                int end = first;
                while (end < Children.Count)
                {
                    int next = end;
                    double groupWidth = 0, groupHeight = 0;
                    do
                    {
                        var item = Children[next++].DesiredSize;
                        groupWidth += item.Width;
                        groupHeight = Math.Max(groupHeight, item.Height);
                    } while (next < Children.Count && Children[next] is ReadingCell { Joined: true });
                    if (end > first && width + groupWidth > _wrapWidth + 0.001) break;
                    width += groupWidth;
                    height = Math.Max(height, groupHeight);
                    end = next;
                }
                if (arrangedWidth is double rowWidth)
                {
                    double x = (rowWidth - width) / 2;
                    for (int index = first; index < end; index++)
                    {
                        var cell = (Border)Children[index];
                        cell.BorderBrush = index == first || cell is ReadingCell { Joined: true } ? null : divider;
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
        if (!MonitorBounds.TryGet(foreground, out var info)) return;
        var area = PlacementArea(info.Monitor, info.Work, ForegroundClient(foreground));
        FitToDisplay(info.Monitor.Right - info.Monitor.Left, area.Right - area.Left, area.Bottom - area.Top,
            VisualTreeHelper.GetDpi(this));

        if (!GetWindowRect(_handle, out var window)) return;
        var (x, y) = Coordinates(_options.Position, area, info.Monitor,
            window.Right - window.Left, window.Bottom - window.Top, _options.EdgeMarginPx);
        GetWindowRect(foreground, out var game);
        bool move = x != window.Left || y != window.Top;
        if (!_order.NeedsPlacement(now ?? Environment.TickCount64, foreground,
            (game.Left, game.Top, game.Right, game.Bottom), move, IsObscured)) return;

        const int noSize = 0x01, noMove = 0x02, noActivate = 0x10, noOwnerOrder = 0x200;
        int flags = noSize | noActivate | noOwnerOrder | (move ? 0 : noMove);
        if (!SetWindowPos(_handle, new IntPtr(-1), x, y, 0, 0, flags)) _order.Invalidate();
    }

    internal static RectPx ForegroundClient(IntPtr foreground)
    {
        // A maximized window's resize border can extend past the taskbar.
        // Test the actual client area in monitor coordinates instead.
        if (foreground == IntPtr.Zero || foreground == GetShellWindow() || foreground == GetDesktopWindow() ||
            !GetClientRect(foreground, out var client)) return default;
        if (MapWindowPoints(foreground, IntPtr.Zero, ref client, 2) == 0 && Marshal.GetLastPInvokeError() != 0)
            return default;
        return client;
    }

    internal static RectPx PlacementArea(RectPx monitor, RectPx work, RectPx client) =>
        client.Left <= monitor.Left && client.Top <= monitor.Top &&
        client.Right >= monitor.Right && client.Bottom >= monitor.Bottom ? monitor : work;

    private bool IsObscured(IntPtr game)
    {
        const int exStyle = -20, topmost = 0x08;
        if ((GetWindowLong(_handle, exStyle) & topmost) == 0) return true;
        if (game == IntPtr.Zero || (GetWindowLong(game, exStyle) & topmost) == 0) return false;
        return OverlayOrder.IsAbove(_handle, game, static window => GetWindow(window, 3 /* GW_HWNDPREV */));
    }

    // Both rectangles come from Win32 in physical pixels, including negative
    // origins on secondary displays. Recalculate using the current HUD size.
    internal static (int X, int Y) Coordinates(Corner position, RectPx area, RectPx monitor,
        int width, int height, int edgeMarginPx)
    {
        int spareX = Math.Max(0, area.Right - area.Left - width);
        int spareY = Math.Max(0, area.Bottom - area.Top - height);
        int side = Math.Min(SideInsetPx, spareX);
        bool bottom = position is Corner.BottomLeft or Corner.BottomCenter or Corner.BottomRight;
        // Negative margins can overlap a taskbar on this edge only. In
        // fullscreen the placement area already reaches the monitor edge.
        int overlap = bottom ? monitor.Bottom - area.Bottom : area.Top - monitor.Top;
        int edge = Math.Clamp(edgeMarginPx, -Math.Max(0, overlap), spareY);
        int x = position switch
        {
            Corner.TopCenter or Corner.BottomCenter => spareX / 2,
            Corner.TopRight or Corner.BottomRight => spareX - side,
            _ => side
        };
        int y = bottom ? spareY - edge : edge;
        return (area.Left + x, area.Top + y);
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
            if (sample.HasValue) _history.Enqueue(sample.Value);
            else _history.Clear();
            if (_history.Count > 60) _history.Dequeue();
            Plot(_history);
        }

        public void Plot(IReadOnlyCollection<double>? history, bool sample = false)
        {
            if (history is not { Count: >= 2 })
            {
                _line.Points = null;
                _missing.Visibility = Visibility.Visible;
                return;
            }
            _missing.Visibility = Visibility.Collapsed;
            double high = Math.Max(1, history.Max());
            int slots = sample ? history.Count : 60;
            int x = slots - history.Count;
            var points = new PointCollection();
            foreach (var value in history)
                points.Add(new Point(x++ * 95d / (slots - 1), 23 - Math.Clamp(value / high, 0, 1) * 22));
            points.Freeze();
            _line.Points = points;
        }
    }

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RectPx rect);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out RectPx rect);
    [DllImport("user32.dll", SetLastError = true)] private static extern int MapWindowPoints(IntPtr from, IntPtr to, ref RectPx rect, uint count);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, int flags);
}
