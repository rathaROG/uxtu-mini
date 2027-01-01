using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using UxtuMini.Overlay;

internal static class OverlayModeCases
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            checks++;
        }

        // No real foreground changes, global shortcuts, sensor reads or frame capture.
        var owner = new Window
        {
            ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -30000, Top = -30000, Width = 460, Height = 652
        };
        try
        {
            var handle = new WindowInteropHelper(owner).EnsureHandle();
            var options = new OverlayOptions
            {
                Enabled = true, ShowOnStartup = true, DedicatedGpuOnly = true,
                VisibilityShortcut = "Ctrl+F7", ContentsShortcut = "Alt+F8", RefreshMs = 5000
            };
            using var controller = new OverlayController(owner, options, true, "Demo CPU");
            var editor = (OverlayEditor)controller.CreateEditor();
            int saves = 0;
            controller.SettingsChanged += () => saves++;
            controller.Start();
            controller.ToggleView();
            Check(!controller.CanToggleView && !controller.ViewShortcutEnabled && !controller.IsCompactView &&
                controller.IsVisible && editor.OverlaySwitch.IsChecked == true && saves == 0,
                "The default selection does not claim a redundant view shortcut");

            var custom = options with { Readings = Metric.GpuPower | Metric.GpuName };
            controller.SetOptions(custom);
            Check(controller.ViewShortcutEnabled && controller.LiveReadings == custom.Readings && saves == 1,
                "Custom readings make the saved second binding available");
            controller.CaptureShortcut(true);
            controller.ToggleView();
            Check(!controller.ViewShortcutEnabled && !controller.IsCompactView, "Recording suspends the view shortcut");
            controller.CaptureShortcut(false);
            controller.ToggleView();
            Check(controller.IsVisible && controller.IsCompactView && controller.LiveReadings == Metric.Default &&
                controller.DisplayOptions == (custom with { Readings = Metric.Default }) &&
                controller.Options == custom && saves == 1 && editor.OverlaySwitch.IsChecked == true &&
                editor.ViewHint.Text == "Compact view active",
                "Compact view requests the four defaults without changing custom choices or GPU source");
            controller.ToggleView();
            Check(!controller.IsCompactView && controller.IsVisible && controller.LiveReadings == custom.Readings &&
                controller.DisplayOptions == custom && saves == 1, "The same key restores custom readings");

            controller.ToggleView();
            controller.Toggle();
            controller.ToggleView();
            Check(!controller.IsVisible && !controller.ViewShortcutEnabled && !controller.IsCompactView &&
                controller.LiveReadings == Metric.None && editor.OverlaySwitch.IsChecked == false,
                "One visibility command hides compact view and suspends the view shortcut");
            editor.OverlaySwitch.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(controller.IsVisible && controller.LiveReadings == custom.Readings &&
                editor.OverlaySwitch.IsChecked == true && saves == 1,
                "The editor restores custom view with one click and keeps launch settings");
            controller.ToggleView();
            editor.OverlaySwitch.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            controller.Toggle();
            Check(controller.IsVisible && !controller.IsCompactView && controller.DisplayOptions == custom &&
                saves == 1, "The tray or visibility key restores a hidden overlay with one command");

            controller.ToggleView();
            var moved = custom with { Position = Corner.BottomCenter, ScalePercent = 120 };
            controller.SetOptions(moved);
            Check(controller.IsCompactView && controller.DisplayOptions == (moved with { Readings = Metric.Default }) &&
                controller.Options == moved && saves == 2, "Compact view follows display edits without saving its mask");
            var edited = moved with { Readings = Metric.FrameGraph | Metric.CpuGraph };
            controller.SetOptions(edited);
            Check(!controller.IsCompactView && controller.LiveReadings == edited.Readings && saves == 3,
                "Editing the saved readings leaves compact view immediately");

            controller.SetMainVisible(true);
            Check(!controller.ShouldSample(handle) && !controller.IsSample, "Home never uses editor samples");
            owner.Content = editor;
            owner.Show();
            Check(controller.IsSample && controller.ShouldSample(handle) && controller.LiveReadings == Metric.None &&
                !controller.ShouldSample(IntPtr.Zero) && !controller.ShouldSample(handle + 1),
                "Only the foreground editor can show sample data, with live HUD demand suspended");
            editor.Visibility = Visibility.Collapsed;
            Check(!controller.IsSample && controller.LiveReadings == edited.Readings,
                "Leaving the editor restores real readings immediately even with slow refresh");
            editor.Visibility = Visibility.Visible;
            controller.SetMainVisible(false);
            Check(!controller.IsSample && !controller.ShouldSample(handle) && controller.LiveReadings == edited.Readings,
                "A minimized or hidden main window cannot keep showing samples");
            controller.SetMainVisible(true);
            controller.Toggle();
            Check(!controller.IsSample && controller.LiveReadings == Metric.None && saves == 3,
                "Hiding the HUD while editing ends the sample without saving");
            controller.Toggle();
            controller.ToggleView();
            Check(controller.IsSample && controller.IsCompactView && controller.LiveReadings == Metric.None,
                "Compact view can also be inspected with sample readings");
            owner.Hide();
            Check(!controller.IsSample && controller.LiveReadings == Metric.Default && controller.Options == edited &&
                saves == 3, "The selected view resumes after editing without altering preferences");
            controller.SetOptions(edited with { Readings = Metric.Default });
            Check(!controller.ViewShortcutEnabled && !controller.IsCompactView &&
                controller.Options.ContentsShortcut == options.ContentsShortcut && saves == 4,
                "Resetting readings releases the second key but preserves the binding");
        }
        finally { owner.Close(); }
        return checks;
    }
}
