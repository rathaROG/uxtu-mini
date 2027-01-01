using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using UxtuMini;
using static Program;

internal static class ReapplyNotificationCases
{
    internal static void Run()
    {
        var application = Application.Current;
        var main = application.MainWindow;
        var shutdown = application.ShutdownMode;
        var timer = new DispatcherTimer();
        var notification = new ReapplyNotification(timer);
        var area = new Rect(10, 30, 1280, 680);
        int shown = 0, closed = 0;
        ReapplyPopup? card = null;
        bool Present(ReapplyPopup popup)
        {
            shown++;
            card = popup;
            popup.Closed += (_, _) => closed++;
            // Exercise the Win32 click-through and no-activation flags without
            // ever displaying the test notification on the user's desktop.
            return new WindowInteropHelper(popup).EnsureHandle() != 0 && !popup.IsVisible;
        }

        try
        {
            Check(!notification.Show("Locked", () => Rect.Empty, Present) && shown == 0 && !timer.IsEnabled,
                "A missing desktop leaves failure feedback to the tray");
            Check(!notification.Show("Failed", () => area, popup =>
            {
                popup.Closed += (_, _) => closed++;
                throw new InvalidOperationException("Simulated display failure");
            }) && closed == 1 && !timer.IsEnabled, "A failed presentation closes the window and allows tray fallback");

            const string reason = "Apply at sign-in is off. Firmware rejected the change.";
            foreach (string theme in new[] { "Dark", "Light" })
            {
                Theme.Apply(theme);
                Check(notification.Show(reason, () => area, Present), $"{theme} notification can be presented");
                var popup = card!;
                Check(timer.IsEnabled && timer.Interval == TimeSpan.FromSeconds(3) && popup is
                    { Topmost: true, ShowActivated: false, ShowInTaskbar: false, Focusable: false,
                      IsHitTestVisible: false, AllowsTransparency: true, Owner: null, IsVisible: false },
                    "The three-second notification can appear independently without taking focus or accepting input");
                Check(popup.Heading.Text == "Reapply failed" && popup.Detail.Text == reason &&
                    AutomationProperties.GetName(popup).Contains(reason) &&
                    AutomationProperties.GetLiveSetting(popup.Detail) == AutomationLiveSetting.Assertive,
                    "A screen reader can identify the failure and the reason");
                popup.Surface.Measure(new Size(popup.Width, double.PositiveInfinity));
                int height = (int)Math.Ceiling(popup.Surface.DesiredSize.Height);
                DrawElement(popup.Surface, Brushes.Transparent, "reapply-failed-" + theme.ToLowerInvariant(),
                    height, (int)popup.Width);
                // Windows rounds HWND coordinates to the closest physical pixel.
                var dpi = VisualTreeHelper.GetDpi(popup);
                Check(Math.Abs(popup.Top - (area.Top + 16)) * dpi.DpiScaleY <= .501 &&
                    Math.Abs(popup.Left + popup.Width / 2 - (area.Left + area.Width / 2)) * dpi.DpiScaleX <= .501 &&
                    height is > 55 and < 130 && popup.Detail.ActualWidth > 250 &&
                    popup.Surface.Background == application.FindResource("CardBrush"),
                    $"The {theme} notification fits at the top. Position {popup.Left},{popup.Top}, size {popup.Width}x{height}, " +
                    $"text width {popup.Detail.ActualWidth}, background {popup.Surface.Background}");
            }

            Check(notification.Show(new string('x', 400), () => new Rect(0, 0, 320, 180), Present) &&
                shown == 1 && card!.Width <= 320 && card.Detail.Text.Length == 400 && timer.IsEnabled,
                "Another failure replaces the existing card instead of stacking windows");
            card!.Surface.Measure(new Size(card.Width, double.PositiveInfinity));
            Check(card.Surface.DesiredSize.Height < 140, "Long errors remain compact on a narrow desktop");

            // Exercise the real timer callback without waiting three seconds.
            var frame = new DispatcherFrame();
            var guard = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            card.Closed += (_, _) => frame.Continue = false;
            guard.Tick += (_, _) => frame.Continue = false;
            timer.Interval = TimeSpan.FromMilliseconds(1);
            guard.Start();
            try { Dispatcher.PushFrame(frame); }
            finally { guard.Stop(); }
            Check(closed == 2 && !timer.IsEnabled, "Expiry closes the notification and stops its timer");
            Check(notification.Show("", () => area, Present) && shown == 2 && card.Detail.Text == "Open Mini for details.",
                "A new failure after expiry creates a fresh card with a reason fallback");
            notification.Close();
            notification.Close();
            Check(closed == 3 && !timer.IsEnabled && application.MainWindow == main && application.ShutdownMode == shutdown,
                "Teardown is idempotent and preserves the main window and shutdown mode");
        }
        finally
        {
            notification.Close();
            Theme.Apply("Dark");
        }
    }
}
