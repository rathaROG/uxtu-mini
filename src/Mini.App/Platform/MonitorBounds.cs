using System;
using System.Runtime.InteropServices;

namespace UxtuMini.Platform;

[StructLayout(LayoutKind.Sequential)]
internal struct RectPx { public int Left, Top, Right, Bottom; }

// Both the editor and HUD must use the work area of the window's own display.
[StructLayout(LayoutKind.Sequential)]
internal struct MonitorBounds
{
    private int size;
    internal RectPx Monitor, Work;
    private uint flags;

    internal static bool TryGet(IntPtr window, out MonitorBounds bounds)
    {
        bounds = new MonitorBounds { size = Marshal.SizeOf<MonitorBounds>() };
        return GetMonitorInfo(MonitorFromWindow(window, 1 /* MONITOR_DEFAULTTOPRIMARY */), ref bounds);
    }

    // Keep virtual-desktop positions in screen pixels. WPF sizes are logical
    // units and the new window can start out on a different DPI monitor.
    internal static (int Left, int Top)? Position(IntPtr window) =>
        GetWindowRect(window, out var rect) ? (rect.Left, rect.Top) : null;

    internal static bool RestorePosition(IntPtr window, int left, int top)
    {
        const uint keepSizeOrderAndFocus = 0x0001 | 0x0004 | 0x0010;
        if (MonitorFromPoint(new System.Drawing.Point(left, top), 0 /* MONITOR_DEFAULTTONULL */) == IntPtr.Zero)
            return false;
        return SetWindowPos(window, IntPtr.Zero, left, top, 0, 0, keepSizeOrderAndFocus);
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(System.Drawing.Point point, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out RectPx rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y,
        int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorBounds info);
}
