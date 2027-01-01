using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using UxtuMini.Overlay;
using RectPx = UxtuMini.Overlay.OverlayHud.RectPx;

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
        Check(OverlayHud.Coordinates(Corner.BottomCenter, full.Left, full.Top, full.Right, full.Bottom, 700, 52, 16)
            == (610, 1012), "A fullscreen client leaves 16 pixels below the overlay, even with a 48px taskbar");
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
        try
        {
            hud.Update(options, SensorData.Demo, data, "DXGI");
            var size = Layout();
            var cells = strip.Children.Cast<Border>().ToArray();
            Check(cells.Length == 8 && cells.Select(Row).Distinct().Count() == 1 && size.Width < 768,
                "Eight common readings fit one grouped row at 1080p");
            Check(First(cells[2]).Text.Trim() == "CPU" && First(cells[5]).Text.Trim() == "GPU" &&
                cells.Where((_, i) => i is 3 or 4 or 6 or 7).All(c =>
                    First(c).Visibility == Visibility.Collapsed && c.BorderBrush == null),
                "CPU and GPU each use one label with no internal dividers");
            Program.DrawElement(view, backdrop, "overlay-grouped", (int)Math.Ceiling(size.Height), (int)Math.Ceiling(size.Width));
            Layout(1.25);
            Check(cells.Select(Row).Distinct().Count() == 1, "Grouped readings also fit at 125% DPI");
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
