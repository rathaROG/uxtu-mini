using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using UxtuMini.Overlay;
using UxtuMini.Platform;

internal static class OverlayHudCases
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            checks++;
        }

        var monitor = new RectPx { Right = 1920, Bottom = 1080 };
        var work = new RectPx { Right = 1920, Bottom = 1032 };
        var full = OverlayHud.PlacementArea(monitor, work, monitor);
        Check(OverlayHud.Coordinates(Corner.BottomCenter, full, monitor, 700, 52, 16)
            == (610, 1012), "A fullscreen client leaves 16 pixels below the overlay, even with a 48px taskbar");
        var desktop = OverlayHud.PlacementArea(monitor, work, default);
        foreach (var (margin, y) in new[] { (16, 964), (0, 980), (-20, 1000), (-48, 1028), (-50, 1028), (-100, 1028) })
            Check(OverlayHud.Coordinates(Corner.BottomCenter, desktop, monitor, 700, 52, margin) == (610, y),
                $"A {margin} px margin uses only the available 48 px below the work area");
        Check(OverlayHud.Coordinates(Corner.BottomCenter, full, monitor, 700, 52, -100) == (610, 1028),
            "A negative margin stays flush with the screen in fullscreen");
        Check(OverlayHud.Coordinates(Corner.BottomLeft, desktop, monitor, 400, 40, -44) == (16, 1036),
            "A 40 px HUD can sit inside a 48 px taskbar with 4 px above and below");
        var tallBar = work with { Bottom = 960 };
        Check(OverlayHud.Coordinates(Corner.BottomCenter, tallBar, monitor, 700, 52, -100) == (610, 1008),
            "A 120 px taskbar allows the full 100 px overlap");
        foreach (var client in new[] { default(RectPx), work, new RectPx { Top = 1, Right = 1920, Bottom = 1080 },
                     new RectPx { Left = 1, Right = 1921, Bottom = 1080 } })
            Check(OverlayHud.PlacementArea(monitor, work, client).Equals(work),
                "Missing, windowed and maximized clients respect the desktop work area");
        var secondary = new RectPx { Left = -1920, Top = -1080 };
        var sideBar = new RectPx { Left = -1872, Top = -1080 };
        Check(OverlayHud.PlacementArea(secondary, sideBar, new RectPx { Left = -1920, Top = -1080, Right = 1920 })
            .Equals(secondary), "Covering the whole secondary monitor ignores a side taskbar");
        Check(OverlayHud.PlacementArea(secondary, sideBar, sideBar).Equals(sideBar),
            "Moving back into a window restores the side taskbar inset");
        Check(OverlayHud.Coordinates(Corner.BottomLeft, sideBar, secondary, 700, 52, -100) == (-1856, -52),
            "A side taskbar retains its horizontal inset with a negative vertical margin");
        var topBar = secondary with { Top = -1020 };
        Check(OverlayHud.Coordinates(Corner.TopRight, topBar, secondary, 700, 52, -50) == (-716, -1070) &&
            OverlayHud.Coordinates(Corner.TopRight, topBar, secondary, 700, 52, -100) == (-716, -1080),
            "A top taskbar permits overlap up to the secondary monitor's top edge");

        // Only a real first Show exercises the native minimum window size. Measure
        // the strip inside the transparent window, with no live sensors or keys.
        Check(MonitorBounds.TryGet(0, out var primary), "Read the primary work area for HUD placement");
        const Metric row = Metric.Default | Metric.CpuClock | Metric.CpuPower | Metric.GpuClock |
            Metric.GpuPower | Metric.Vram | Metric.Memory;
        CheckStartup(64, row);
        CheckStartup(55, row);
        CheckStartup(55, Metric.Fps);

        void CheckStartup(int scale, Metric readings)
        {
            var display = new OverlayOptions { Position = Corner.BottomLeft, EdgeMarginPx = -52,
                MaxWidthPercent = 80, ScalePercent = scale, Readings = readings };
            var window = new OverlayHud { Opacity = 0 };
            var content = (Viewbox)window.Content;
            int left = primary.Work.Left + 16;
            int bottom = Math.Min(primary.Work.Bottom + 52, primary.Monitor.Bottom);

            void Show(string stage, SensorData sensors, bool sample = false)
            {
                window.Update(display, sensors, null, null, sample);
                if (!window.IsVisible) window.Show();
                window.Place(0);
                window.UpdateLayout();
                window.Place(0);
                var edge = content.PointToScreen(new Point(0, content.ActualHeight));
                Check(Math.Round(edge.X) == left && Math.Round(edge.Y) == bottom,
                    $"{scale}% HUD at {stage}: expected strip edge {left},{bottom}, got {edge}");
            }

            try
            {
                Show("startup", SensorData.Empty);
                window.Hide();
                Show("visibility toggle", SensorData.Demo);
                Show("editor preview", SensorData.Demo, sample: true);
                Show("return to live readings", SensorData.Demo);
            }
            finally { window.Close(); }
        }

        var hud = new OverlayHud("Intel Core Ultra 7 258V");
        var view = (Viewbox)hud.Content;
        var bar = (Border)view.Child;
        var strip = (Panel)((StackPanel)bar.Child).Children[0];
        var data = new FrameSample(144, 6.94, 122, 91);
        var options = new OverlayOptions { Readings = Metric.Default | Metric.CpuLoad | Metric.GpuLoad |
            Metric.CpuPower | Metric.GpuPower };
        var backdrop = new LinearGradientBrush(Color.FromRgb(32, 44, 56), Color.FromRgb(249, 251, 253), 0);

        Size Layout(double dpi = 1)
        {
            hud.FitToDisplay(1920, 1920, 1032, new DpiScale(dpi, dpi));
            view.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            view.Arrange(new Rect(view.DesiredSize));
            view.UpdateLayout();
            return view.DesiredSize;
        }
        static TextBlock First(Border cell) => (TextBlock)((Panel)cell.Child).Children[0];
        static double Row(Border cell) => LayoutInformation.GetLayoutSlot(cell).Y;
        void CheckStableReadings(OverlayOptions display, double dpi, int samples)
        {
            // Drive the same WPF strip through digit boundaries, including group
            // joins and real row breaks. Width alone can hide a moving second row.
            VisualTreeHelper.SetRootDpi(view, new DpiScale(dpi, dpi));
            var random = new Random(42);
            Size previous = default;
            Rect[] slots = [];
            int widthChanges = 0, rowChanges = 0, slotChanges = 0;
            for (int i = 0; i < samples; i++)
            {
                var sensors = new SensorData
                {
                    MemoryTotal = 128, VramTotal = 24, Charging = i % 2 == 0,
                    Values =
                    {
                        [Metric.CpuTemperature] = random.Next(35, 102), [Metric.CpuLoad] = random.Next(1, 101),
                        [Metric.CpuPower] = random.Next(5, 120), [Metric.CpuClock] = random.Next(600, 5700),
                        [Metric.GpuTemperature] = random.Next(50, 90), [Metric.GpuLoad] = i % 2 == 0 ? 99 : 100,
                        [Metric.GpuPower] = random.Next(80, 310), [Metric.GpuClock] = random.Next(300, 2400),
                        [Metric.Charge] = i % 2 == 0 ? 100 : 9, [Metric.BatteryTime] = i % 2 == 0 ? 37000 : 500,
                        [Metric.BatteryPower] = random.Next(5, 170), [Metric.Memory] = random.Next(5, 128),
                        [Metric.Vram] = random.Next(1, 24)
                    }
                };
                int fps = random.Next(48, 165);
                var frame = i == 0 ? new FrameSample(1, 1200, 1, 1) :
                    new FrameSample(fps, 1000d / fps, random.Next(9, fps), random.Next(1, fps));
                hud.Update(display, sensors, frame, i % 2 == 0 ? "DXGI" : "D3D9");
                var current = Layout(dpi);
                var positions = Positions();
                if (i > 0)
                {
                    if (current.Width != previous.Width) widthChanges++;
                    if (current.Height != previous.Height) rowChanges++;
                    if (!positions.SequenceEqual(slots)) slotChanges++;
                }
                previous = current;
                slots = positions;
            }
            Check(widthChanges == 0 && rowChanges == 0 && slotChanges == 0,
                $"{samples} updates at {dpi:P0} DPI and {display.MaxWidthPercent}% width: {widthChanges} width, {rowChanges} height and {slotChanges} cell position/size changes");
            Check(strip.Children.Cast<Border>().Select(LayoutInformation.GetLayoutSlot).All(rect =>
                    rect.Bottom <= strip.ActualHeight + 1 && rect.Left >= -1 && rect.Right <= strip.ActualWidth + 1),
                $"Rounding at {dpi:P0} keeps every group inside the measured strip");
            if (display == options)
                Check(strip.Children.Cast<Border>().Select(Row).Distinct().Count() == 1,
                    $"Eight readings at {dpi:P0} fit in one row ({previous})");
            hud.Update(display, SensorData.Empty, null, null);
            Check(Layout(dpi) == previous && Positions().SequenceEqual(slots),
                "Missing sensor and frame readings keep the same slots as live values");

            Rect[] Positions() => strip.Children.Cast<Border>()
                .SelectMany(c => ((Panel)c.Child).Children.Cast<FrameworkElement>().Prepend(c))
                .Select(LayoutInformation.GetLayoutSlot).ToArray();
        }
        try
        {
            // Ten minutes at the default 500 ms refresh on a 1080p display.
            CheckStableReadings(options with { MaxWidthPercent = 49 }, 1.25, 80);
            CheckStableReadings(options, 1.25, 1200);
            var numeric = options with { Readings = options.Readings | Metric.OnePercent | Metric.PointOnePercent |
                Metric.CpuClock | Metric.GpuClock | Metric.Memory | Metric.Vram | Metric.Battery | Metric.Api };
            foreach (double dpi in new[] { 1, 1.25, 1.5, 1.75, 2 })
                CheckStableReadings(numeric, dpi, 16);
            // Return from a high-DPI screen. Rounding the desired width down
            // during arrange must not push the GPU onto an unmeasured row.
            VisualTreeHelper.SetRootDpi(view, new DpiScale(1, 1));
            hud.Update(options, SensorData.Demo, data, "DXGI");
            var size = Layout();
            var cells = strip.Children.Cast<Border>().ToArray();
            Check(cells.Length == 8 && cells.Select(Row).Distinct().Count() == 1 && size.Width < 768,
                $"Eight common readings fit one grouped row at 1080p ({size}, rows {string.Join(", ", cells.Select(Row))})");
            Check(First(cells[2]).Text.Trim() == "CPU" && First(cells[5]).Text.Trim() == "GPU" &&
                cells.Where((_, i) => i is 3 or 4 or 6 or 7).All(c =>
                    First(c).Visibility == Visibility.Collapsed && c.BorderBrush == null),
                "CPU and GPU each use one label with no internal dividers");
            Program.DrawElement(view, backdrop, "overlay-grouped", (int)Math.Ceiling(size.Height), (int)Math.Ceiling(size.Width));
            var peak = SensorData.Demo with { Values = new(SensorData.Demo.Values)
            {
                [Metric.GpuLoad] = 100, [Metric.CpuLoad] = 100, [Metric.CpuPower] = 105, [Metric.GpuPower] = 289
            } };
            hud.Update(options, peak, new FrameSample(60, 16.67, 45, 28), "DXGI");
            var peakSize = Layout(1.25);
            Check(cells.Select(Row).Distinct().Count() == 1 && Math.Abs(peakSize.Width - size.Width) <= 1,
                "Full CPU and GPU load still fits the same grouped row at 125% DPI");
            var load = (TextBlock)((Panel)cells[6].Child).Children[1];
            Check(new System.Windows.Documents.TextRange(load.ContentStart, load.ContentEnd).Text == "100",
                "A stable GPU load slot still shows the new three-digit value");
            Program.DrawElement(view, backdrop, "overlay-grouped-peak", (int)Math.Ceiling(peakSize.Height), (int)Math.Ceiling(peakSize.Width));
            hud.Update(options, SensorData.Demo, data, "DXGI");
            Layout(1.5);
            Check(Row(cells[4]) != Row(cells[5]) && Row(cells[5]) == Row(cells[7]) && cells[5].BorderBrush == null,
                "The entire GPU group moves to a new row when it fits there");
            hud.Update(options with { MaxWidthPercent = 10, OpacityPercent = 25 }, SensorData.Demo, data, "DXGI");
            Layout();
            Check(cells.Skip(2).GroupBy(Row).All(row => First(row.First()).Visibility == Visibility.Visible),
                "A group wider than a row repeats its device label after wrapping");
            Check(hud.Opacity == 1 && bar.Opacity == 1 && bar.Background.Opacity == (SystemParameters.HighContrast ? 1 : .25)
                && cells.All(c => c.Opacity == 1), "Minimum background opacity does not fade the readings");
            var background = (SolidColorBrush)bar.Background;
            var label = (SolidColorBrush)First(cells[2]).Foreground;
            hud.ApplyPalette(25, highContrast: true);
            Check(background.Opacity == 1 && background.Color == SystemColors.WindowColor &&
                label.Color == SystemColors.WindowTextColor, "Entering high contrast updates the existing overlay");
            hud.ApplyPalette(25, highContrast: false);
            Check(background.Opacity == .25 && background.Color == Color.FromRgb(10, 17, 25) &&
                label.Color == Color.FromRgb(224, 235, 245), "Leaving high contrast restores the selected background and bright labels");
            hud.Update(options, SensorData.Demo, data, "DXGI");
            Check(Layout() == size, "Expanding the overlay regroups the same controls");

            var graph = options with { Readings = Metric.FrameGraph, RefreshMs = 5000 };
            double[] peaks = [16, 16, 100, 16, 16];
            hud.Update(graph, SensorData.Empty, data with { PeakFrameTimesMs = peaks }, "DXGI");
            var chart = (Grid)((StackPanel)((Border)strip.Children[0]).Child).Children[1];
            var line = (Polyline)chart.Children[0];
            Check(line.Points.Count == 5 && line.Points[2].Y < line.Points[0].Y - 15,
                "A single slow render plots every intervening second including a stutter");
            hud.Update(graph, SensorData.Empty, data with { PeakFrameTimesMs = [8, 20] }, "DXGI");
            Check(line.Points.Count == 2 && line.Points[1].Y < line.Points[0].Y,
                "A refresh replaces frame history immediately without accumulating duplicate peaks");
            hud.Update(graph, SensorData.Empty, null, null);
            Check(line.Points == null && chart.Children[1].Visibility == Visibility.Visible,
                "Losing frame data clears old peaks even within a second");

            var demo = options with { Readings = options.Readings | Metric.FrameGraph };
            hud.Update(demo, SensorData.Demo, data with { PeakFrameTimesMs = peaks }, "DXGI", sample: true);
            size = Layout();
            Check(strip.Children.OfType<Border>().Any(b => b.Child is TextBlock { Text: "SAMPLE" }),
                "Synthetic readings always carry a sample label");
            Program.DrawElement(view, backdrop, "overlay-sample", (int)Math.Ceiling(size.Height), (int)Math.Ceiling(size.Width));
            hud.Update(demo, SensorData.Empty, null, null);
            Layout();
            var fps = First((Border)strip.Children[0]);
            var fpsText = new System.Windows.Documents.TextRange(fps.ContentStart, fps.ContentEnd).Text;
            Check(strip.Children.OfType<Border>().All(b => b.Child is not TextBlock) && fpsText == "—",
                $"Live missing data never retains demo numbers or the sample label (FPS '{fpsText}')");
            var power = options with { Readings = Metric.CpuGraph | Metric.GpuGraph };
            IEnumerable<Polyline> Lines() => strip.Children.OfType<Border>().Select(b => b.Child).OfType<StackPanel>()
                .SelectMany(p => p.Children.OfType<Grid>()).SelectMany(g => g.Children.OfType<Polyline>());
            hud.Update(power, SensorData.Demo, null, null, sample: true);
            Check(Lines().Count(l => l.Points.Count >= 2) == 2, "Both power graphs show examples immediately while editing");
            hud.Update(power, SensorData.Demo, null, null);
            Check(Lines().Count(l => l.Points == null) == 2, "Power histories start fresh on returning to real data");
        }
        finally { hud.Close(); }
        return checks;
    }
}
