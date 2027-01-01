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

    internal static RectPx? WorkArea(IntPtr window) => TryGet(window, out var screen) ? screen.Work : null;

    // Keep virtual-desktop positions in screen pixels. WPF sizes are logical
    // units and the new window can start out on a different DPI monitor.
    internal static (int Left, int Top)? Position(IntPtr window) =>
        GetWindowRect(window, out var rect) ? (rect.Left, rect.Top) : null;

    internal static bool RestorePosition(IntPtr window, int left, int top)
    {
        const uint keepSizeOrderAndFocus = 0x0001 | 0x0004 | 0x0010;
        if (!GetWindowRect(window, out var current)) return false;
        // A saved corner can lie outside the desktop while the rest of the
        // window is still visible. Widen before adding untrusted coordinates.
        long right = (long)left + current.Right - current.Left;
        long bottom = (long)top + current.Bottom - current.Top;
        if (right > int.MaxValue || bottom > int.MaxValue) return false;
        var saved = new RectPx { Left = left, Top = top, Right = (int)right, Bottom = (int)bottom };
        if (MonitorFromRect(ref saved, 0 /* MONITOR_DEFAULTTONULL */) == IntPtr.Zero) return false;
        return SetWindowPos(window, IntPtr.Zero, left, top, 0, 0, keepSizeOrderAndFocus);
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref RectPx rect, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out RectPx rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y,
        int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorBounds info);
}
