using System.Runtime.InteropServices;
using System.Windows.Interop;
using UxtuMini.Overlay;

internal static class OverlayOrderCases
{
    internal static int Run()
    {
        int count = 0;
        void Require(bool good, string description)
        {
            if (!good) throw new InvalidOperationException(description);
            count++;
        }

        var order = new OverlayOrder();
        var rect = (0, 0, 1920, 1080);
        bool Lost(nint _) => true;
        bool Stable(nint _) => false;
        Require(order.NeedsPlacement(0, 10, rect, false, Stable), "First placement");
        Require(!order.NeedsPlacement(100, 10, rect, false, Stable), "Do not fight the foreground window every frame");
        Require(order.NeedsPlacement(750, 10, rect, false, Stable), "Settle after mode change");
        Require(!order.NeedsPlacement(1500, 10, rect, false, Stable), "Stable z-order");
        Require(order.NeedsPlacement(2250, 10, rect, false, Lost), "Same game handle and bounds regained topmost");
        Require(!order.NeedsPlacement(2300, 10, rect, false, Lost), "Rate-limit repairs");
        Require(order.NeedsPlacement(2310, 11, rect, false, Stable), "Game recreated window");
        Require(order.NeedsPlacement(2320, 11, (0,0,1280,720), false, Stable), "Game resized");
        order.Invalidate();
        Require(order.NeedsPlacement(2330, 11, (0,0,1280,720), false, Stable), "Display reset");
        Require(order.NeedsPlacement(2340, 11, (0,0,1280,720), true, Stable), "Move to new monitor");
        Require(OverlayOrder.IsAbove(1, 4, h => h + 1), "Game above HUD");
        Require(!OverlayOrder.IsAbove(1, 4, _ => 0), "No window above");
        Require(!OverlayOrder.IsAbove(1, 4, h => h == 2 ? 3 : 2), "Bounded stale handles");

        // Real Win32 ordering on two invisible, nonactivating test windows only.
        // No game, live trace, sensors, hotkeys or simulated keyboard input.
        using var game = new HwndSource(new HwndSourceParameters("Mini simulated foreground")
        {
            WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080,
            Width = 640, Height = 480
        });
        var hud = new OverlayHud();
        try
        {
            // A client at (0, 0) maps successfully even when MapWindowPoints returns zero.
            const int noZOrderOrActivation = 0x04 | 0x10 | 0x200;
            Require(SetWindowPos(game.Handle, 0, 0, 0, 1920, 1080, noZOrderOrActivation) &&
                OverlayHud.ForegroundClient(game.Handle) is { Left: 0, Top: 0, Right: 1920, Bottom: 1080 },
                "A borderless client at the primary origin maps to its full screen rect");
            Require(SetWindowPos(game.Handle, 0, -900, -20, 640, 480, noZOrderOrActivation) &&
                OverlayHud.ForegroundClient(game.Handle) is { Left: -900, Top: -20, Right: -260, Bottom: 460 },
                "Windowed client coordinates map to physical pixels including negative offsets");
            var handle = new WindowInteropHelper(hud).EnsureHandle();
            hud.Update(new OverlayOptions(), SensorData.Demo, null, null);
            hud.Place(game.Handle);
            bool Behind() => OverlayOrder.IsAbove(handle, game.Handle, h => GetWindow(h, 3));
            Require(SetWindowPos(game.Handle, -1, 0, 0, 0, 0, 0x213) && Behind(), "Reproduce a game rising above an existing HUD");
            // WM_DISPLAYCHANGE, without changing focus, size, coordinates or handles.
            SendMessage(handle, 0x007e, 32, (1080 << 16) | 1920);
            hud.Place(game.Handle, 0);
            Require(!Behind() && GetWindowLong(handle, -20) is var style && (style & 0x08000028) == 0x08000028,
                "Restore order while retaining topmost, no-activate and click-through");
            hud.Place(game.Handle, 750); // delayed placement has already run
            Require(SetWindowPos(game.Handle, -1, 0, 0, 0, 0, 0x213) && Behind(), "Silent game reorder");
            hud.Place(game.Handle, 1500);
            Require(!Behind(), "Recover silently without toggling or changing focus");
            hud.Place(0, 1600);
            hud.Place(game.Handle, 1700);
            Require(SetWindowPos(game.Handle, -1, 0, 0, 0, 0, 0x213) && Behind(), "Late game reorder after Alt+Tab");
            hud.Place(game.Handle, 2450);
            Require(!Behind(), "Settle above game on return without toggling");
        }
        finally { hud.Close(); }
        return count;
    }

    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, int flags);
}
