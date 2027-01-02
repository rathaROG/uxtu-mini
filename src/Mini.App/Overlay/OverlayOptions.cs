using System;

namespace UxtuMini.Overlay;

[Flags]
public enum Metric
{
    None = 0,
    Fps = 1 << 0, FrameTime = 1 << 1, OnePercent = 1 << 2, PointOnePercent = 1 << 3,
    Api = 1 << 4, FrameGraph = 1 << 5,
    CpuTemperature = 1 << 6, CpuLoad = 1 << 7, CpuClock = 1 << 8, CpuPower = 1 << 9,
    CpuGraph = 1 << 10,
    GpuTemperature = 1 << 11, GpuLoad = 1 << 12, GpuClock = 1 << 13, GpuPower = 1 << 14,
    Vram = 1 << 15, GpuGraph = 1 << 16,
    Memory = 1 << 17, Charge = 1 << 18, BatteryTime = 1 << 19, BatteryPower = 1 << 20,
    CpuName = 1 << 21, GpuName = 1 << 22,

    Default = Fps | FrameTime | CpuTemperature | GpuTemperature,
    Frames = Fps | FrameTime | OnePercent | PointOnePercent | Api | FrameGraph,
    Cpu = CpuTemperature | CpuLoad | CpuClock | CpuPower | CpuGraph | CpuName,
    Gpu = GpuTemperature | GpuLoad | GpuClock | GpuPower | Vram | GpuGraph | GpuName,
    Battery = Charge | BatteryTime | BatteryPower,
    Sensors = Cpu | Gpu | Memory | Battery
}

// Position is stored numerically in preferences.json. Keep existing values stable.
public enum Corner { TopLeft = 0, TopRight = 1, BottomLeft = 2, BottomRight = 3, TopCenter = 4, BottomCenter = 5 }

public sealed record OverlayOptions
{
    // Older profiles used Enabled for shortcuts and startup visibility together.
    public bool Enabled { get; init; }
    public bool GlobalShortcuts { get; init; } = true;
    internal bool ShortcutsEnabled => Enabled && GlobalShortcuts;
    public bool ShowOnStartup { get; init; }
    public string VisibilityShortcut { get; init; } = "Ctrl+Shift+F9";
    public string ContentsShortcut { get; init; } = "Ctrl+Shift+F10";
    public int RefreshMs { get; init; } = 500;
    public int MaxWidthPercent { get; init; } = 50;
    public int EdgeMarginPx { get; init; } = 16;
    public int ScalePercent { get; init; } = 100;
    public int OpacityPercent { get; init; } = 70;
    public Corner Position { get; init; }
    public Metric Readings { get; init; } = Metric.Default;
    public bool DedicatedGpuOnly { get; init; }

    public OverlayOptions Normalize()
    {
        bool valid = Shortcut.TryParse(VisibilityShortcut, out var first)
            && Shortcut.TryParse(ContentsShortcut, out var second) && first != second;
        var readings = Readings & (Metric.Frames | Metric.Sensors);
        return this with
        {
            VisibilityShortcut = valid ? VisibilityShortcut : "Ctrl+Shift+F9",
            ContentsShortcut = valid ? ContentsShortcut : "Ctrl+Shift+F10",
            RefreshMs = Math.Clamp(RefreshMs, 100, 5000),
            MaxWidthPercent = Math.Clamp(MaxWidthPercent, 10, 100),
            EdgeMarginPx = Math.Clamp(EdgeMarginPx, -100, 500),
            ScalePercent = Math.Clamp(ScalePercent, 50, 200),
            OpacityPercent = Math.Clamp(OpacityPercent, 25, 100),
            Position = Enum.IsDefined(Position) ? Position : Corner.TopLeft,
            Readings = readings == Metric.None ? Metric.Default : readings
        };
    }
}
