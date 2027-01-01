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

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorBounds info);
}
