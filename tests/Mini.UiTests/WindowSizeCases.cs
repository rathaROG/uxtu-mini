using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Platform;
using static Program;

internal static class WindowSizeCases
{
    private const int EnterSizeMove = 0x0231, Sizing = 0x0214, ExitSizeMove = 0x0232;
    private const int RightEdge = 2, BottomEdge = 6, BottomRight = 8;

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hwnd, int message, nint edge, ref RectPx rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, int flags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out RectPx rect);

    private static MainWindow Create(Preferences prefs, Action save, bool startup = false) => new(prefs, startup,
        new CpuIdentity("GenuineIntel", 6, 94, 3, "Intel Core i7-6700HQ"), new IntelStub(), simulatedSave: save)
    {
        WindowStartupLocation = WindowStartupLocation.Manual, Top = -20000, Left = -20000,
        ShowInTaskbar = false, ShowActivated = false, Opacity = 0
    };

    internal static async Task Run()
    {
        string file = Path.GetTempFileName();
        try
        {
            await Position(file);
            File.WriteAllText(file, """{"Theme":"Dark","StartInTray":true}""");
            var prefs = Preferences.ReadFrom(file);
            int writes = 0;
            void Save()
            {
                AtomicFile.Write(file, prefs);
                writes++;
            }

            var window = Create(prefs, Save);
            try
            {
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(window.Width == 460 && window.Height == 680 && writes == 0,
                    "Older preferences open at the default size without saving on launch");
                var handle = new WindowInteropHelper(window).Handle;
                var dpi = VisualTreeHelper.GetDpi(window);
                var rect = new RectPx();
                void Drag(int width, int height, int edge)
                {
                    rect.Right = (int)Math.Round(width * dpi.DpiScaleX);
                    rect.Bottom = (int)Math.Round(height * dpi.DpiScaleY);
                    SendMessage(handle, Sizing, edge, ref rect);
                    const int keepPositionOrderAndFocus = 0x16;
                    Check(SetWindowPos(handle, 0, 0, 0, rect.Right, rect.Bottom, keepPositionOrderAndFocus),
                        "Resize the off-screen window through its native handle");
                }

                SendMessage(handle, EnterSizeMove, 0, ref rect);
                Drag(520, 600, BottomRight);
                Drag(576, 612, BottomRight);
                Check(writes == 0, "Dragging the corner does not write preferences on every frame");
                SendMessage(handle, ExitSizeMove, 0, ref rect);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(writes == 1 && prefs.WindowWidth == window.Width && prefs.WindowHeight == window.Height,
                    "One completed resize saves the final logical dimensions once");
                SendMessage(handle, EnterSizeMove, 0, ref rect);
                Drag(576, 700, BottomEdge);
                Drag(576, 612, BottomEdge);
                SendMessage(handle, ExitSizeMove, 0, ref rect);
                Check(writes == 1, "Returning to the original size leaves preferences untouched");
            }
            finally { window.Exit(); }

            prefs = Preferences.ReadFrom(file);
            var next = Create(prefs, Save, startup: true);
            try
            {
                next.Start();
                Check(!next.IsVisible && prefs.StartInTray && prefs.Theme == "Dark" && writes == 1,
                    "A hidden sign-in launch retains the other settings and does not overwrite the saved size");
                next.Open();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(Math.Abs(next.Width - 576) <= 1 && Math.Abs(next.Height - 612) <= 1,
                    $"Relaunch restores the user's 576 × 612 resize (got {next.Width} × {next.Height})");

                var handle = new WindowInteropHelper(next).Handle;
                var rect = new RectPx();
                SendMessage(handle, EnterSizeMove, 0, ref rect);
                next.Height = 580; // Simulate fitting the window to a shorter work area during a move.
                SendMessage(handle, ExitSizeMove, 0, ref rect);
                next.Navigate("Settings");
                next.Navigate(null);
                Check(writes == 1, "Moving to another display and switching pages preserve the saved dimensions");

                SendMessage(handle, EnterSizeMove, 0, ref rect);
                SendMessage(handle, Sizing, RightEdge, ref rect);
                next.Width = 640;
                SendMessage(handle, ExitSizeMove, 0, ref rect);
                Check(writes == 2 && prefs.WindowWidth == next.Width && prefs.WindowHeight != next.Height,
                    "A width-only drag leaves the preferred height intact");
                next.WindowState = WindowState.Maximized;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            finally { next.Exit(); }

            prefs = Preferences.ReadFrom(file);
            var final = Create(prefs, Save);
            try
            {
                Check(writes == 2 && Math.Abs(final.Width - 640) <= 1 && Math.Abs(final.Height - 612) <= 1 &&
                    final.WindowState == WindowState.Normal, "Closing maximized preserves the last manual size");
                final.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var handle = new WindowInteropHelper(final).Handle;
                var rect = new RectPx();
                SendMessage(handle, EnterSizeMove, 0, ref rect);
                SendMessage(handle, Sizing, BottomEdge, ref rect);
                final.Height = final.MinHeight;
                SendMessage(handle, ExitSizeMove, 0, ref rect);
                Check(writes == 3 && Preferences.ReadFrom(file) is { WindowWidth: 640, WindowHeight: 560 },
                    "A height-only drag to the minimum is saved immediately and keeps the previous width");
            }
            finally { final.Exit(); }

            File.WriteAllText(file, """{"WindowWidth":1e300,"WindowHeight":-5,"Theme":"Light"}""");
            Check(Preferences.ReadFrom(file) is { WindowWidth: null, WindowHeight: null, Theme: "Light" },
                "Implausible dimensions fall back to defaults independently of other preferences");
            File.WriteAllText(file, """{"WindowWidth":450,"WindowHeight":632.5}""");
            Check(Preferences.ReadFrom(file) is { WindowWidth: null, WindowHeight: 632.5 },
                "A valid fractional logical height survives an invalid width");
        }
        finally { File.Delete(file); }
    }

    private static async Task Position(string file)
    {
        const int keepSizeOrderAndFocus = 0x15;
        int writes = 0;
        var prefs = new Preferences { StartInTray = true };
        // Let Mini choose its real startup location. Keep these windows transparent and inactive.
        MainWindow OpenWindow(bool startup) => new(prefs, startup,
            new CpuIdentity("GenuineIntel", 6, 94, 3, "Intel Core i7-6700HQ"), new IntelStub(),
            simulatedSave: () => { AtomicFile.Write(file, prefs); writes++; })
        {
            ShowInTaskbar = false, ShowActivated = false, Opacity = 0, IsHitTestVisible = false
        };

        var window = OpenWindow(false);
        RectPx moved;
        try
        {
            Check(window.WindowStartupLocation == WindowStartupLocation.CenterScreen, "First launch centers Mini");
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var handle = new WindowInteropHelper(window).Handle;
            Check(MonitorBounds.TryGet(handle, out var screen), "Read the window's work area");
            moved = new RectPx { Left = screen.Work.Left + 17, Top = screen.Work.Top + 29 };
            SendMessage(handle, EnterSizeMove, 0, ref moved);
            Check(SetWindowPos(handle, 0, moved.Left, moved.Top, 0, 0, keepSizeOrderAndFocus),
                "Move the transparent window without activating it");
            Check(writes == 0, "A drag does not save intermediate locations");
            SendMessage(handle, ExitSizeMove, 0, ref moved);
            Check(GetWindowRect(handle, out moved), "Read the final physical position");
        }
        finally { window.Exit(); }

        foreach (bool startup in new[] { false, true })
        {
            prefs = Preferences.ReadFrom(file);
            var reopened = OpenWindow(startup);
            try
            {
                reopened.Start();
                if (startup)
                {
                    Check(!reopened.IsVisible, "Restoring placement keeps a tray launch hidden");
                    reopened.Open();
                }
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var handle = new WindowInteropHelper(reopened).Handle;
                Check(GetWindowRect(handle, out var actual) && actual.Left == moved.Left && actual.Top == moved.Top,
                    $"Relaunch restores ({moved.Left}, {moved.Top}), got ({actual.Left}, {actual.Top}) with startup={startup}");
                Check(writes == 1 && prefs.WindowWidth == null && prefs.WindowHeight == null,
                    "Moving saves once without turning an automatic size into a preference");
                if (startup)
                {
                    Check(SetWindowPos(handle, 0, moved.Left + 20, moved.Top + 35, 0, 0, keepSizeOrderAndFocus),
                        "A keyboard-style move changes position outside the drag loop");
                }
            }
            finally { reopened.Exit(); }
        }

        prefs = Preferences.ReadFrom(file);
        Check(writes == 2 && prefs.WindowLeft == moved.Left + 20 && prefs.WindowTop == moved.Top + 35,
            "A full exit saves a new position even without a drag");
        var resized = OpenWindow(false);
        try
        {
            resized.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var handle = new WindowInteropHelper(resized).Handle;
            Check(GetWindowRect(handle, out var before) && before.Left == prefs.WindowLeft && before.Top == prefs.WindowTop,
                "The next launch restores the last position at exit");
            SendMessage(handle, EnterSizeMove, 0, ref before);
            SendMessage(handle, Sizing, 4, ref before); // WMSZ_TOPLEFT
            Check(SetWindowPos(handle, 0, before.Left - 12, before.Top - 16, before.Right - before.Left + 12,
                before.Bottom - before.Top + 16, 0x14), "Resize from the top left");
            SendMessage(handle, ExitSizeMove, 0, ref before);
            Check(writes == 3 && prefs.WindowLeft == before.Left - 12 && prefs.WindowTop == before.Top - 16 &&
                prefs.WindowWidth == resized.Width && prefs.WindowHeight == resized.Height,
                "A top-left resize saves position and dimensions in one write");
            resized.WindowState = WindowState.Maximized;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
        finally { resized.Exit(); }
        Check(writes == 3, "Closing maximized leaves the last normal position intact");

        prefs = new Preferences { WindowLeft = -1000000, WindowTop = -1000000, WindowWidth = 544 };
        var fallback = OpenWindow(false);
        try
        {
            fallback.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(fallback.WindowStartupLocation == WindowStartupLocation.CenterScreen && fallback.Width == 544 &&
                fallback.Left != prefs.WindowLeft && fallback.Top != prefs.WindowTop,
                "A missing monitor falls back to centered placement at the saved size");
        }
        finally { fallback.Exit(); }
        Check(writes == 3, "Temporary fallback placement does not replace the preferred position");
    }
}
