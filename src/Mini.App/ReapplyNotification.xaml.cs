using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Interop;
using System.Windows.Threading;

namespace UxtuMini;

// Independent of the optional game overlay and of the main window's tray visibility.
internal sealed class ReapplyNotification
{
    private ReapplyPopup? popup;
    private readonly DispatcherTimer timer;

    internal ReapplyNotification(DispatcherTimer? expiry = null)
    {
        timer = expiry ?? new DispatcherTimer();
        timer.Interval = TimeSpan.FromSeconds(3);
        timer.Tick += (_, _) => Close();
    }

    internal bool Show(string message) => Show(message,
        static () => SignInCountdown.DesktopReady() ? SystemParameters.WorkArea : Rect.Empty,
        static window => { window.Show(); return window.IsVisible; });

    // The test presenter lays out the real card without showing a desktop window.
    internal bool Show(string message, Func<Rect> workArea, Func<ReapplyPopup, bool> present)
    {
        try
        {
            if (timer.Dispatcher.HasShutdownStarted) return false;
            var work = workArea();
            if (work.Width < 320 || work.Height < 160) return false;
            timer.Stop();
            bool first = popup == null;
            if (popup == null)
            {
                popup = new ReapplyPopup();
                popup.Closed += (_, _) => { timer.Stop(); popup = null; };
            }
            popup.Width = Math.Min(400, work.Width - 32);
            popup.Left = work.Left + (work.Width - popup.Width) / 2;
            popup.Top = work.Top + 16;
            popup.Detail.Text = string.IsNullOrWhiteSpace(message) ? "Open Mini for details." : message.Trim();
            AutomationProperties.SetName(popup, popup.Title + ". " + popup.Detail.Text);
            if (first && !present(popup))
            {
                Close();
                return false;
            }
            if (popup == null) return false;
            timer.Start();
            if (popup is { IsVisible: true } visible && AutomationPeer.ListenerExists(AutomationEvents.Notification))
                UIElementAutomationPeer.CreatePeerForElement(visible)?.RaiseNotificationEvent(
                    AutomationNotificationKind.ActionAborted, AutomationNotificationProcessing.ImportantMostRecent,
                    AutomationProperties.GetName(visible), "UXTUMini.ReapplyFailed");
            return true;
        }
        catch (Exception ex)
        {
            // A notification problem must never change the request outcome.
            Trace.WriteLine(ex.Message);
            if (timer.IsEnabled && popup?.IsVisible == true) return true;
            Close();
            return false;
        }
    }

    internal void Close()
    {
        timer.Stop();
        try { popup?.Close(); }
        catch (Exception ex) { Trace.WriteLine(ex.Message); }
        finally { popup = null; }
    }
}

internal partial class ReapplyPopup : Window
{
    internal ReapplyPopup() => InitializeComponent();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        // A layered, transparent tool window passes clicks to the application below.
        const int extended = -20, transparent = 0x20, layered = 0x80000, tool = 0x80, noActivate = 0x08000000;
        const int required = transparent | layered | tool | noActivate;
        SetWindowLongW(handle, extended, GetWindowLongW(handle, extended) | required);
        if ((GetWindowLongW(handle, extended) & required) != required)
            throw new InvalidOperationException("The reapply notification could not be shown without intercepting input.");
    }

    [DllImport("user32.dll", ExactSpelling = true)] private static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern int SetWindowLongW(nint hwnd, int index, int value);
}
