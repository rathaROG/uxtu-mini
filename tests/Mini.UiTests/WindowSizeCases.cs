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
}
