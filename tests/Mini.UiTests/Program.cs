extern alias MiniStart;

using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Core.Amd;
using UxtuMini.Core.Intel;
using UxtuMini.Overlay;
using UxtuMini.Platform;

internal static class Program
{
    private static int checks;
    private static string? output;
    internal static void Check(bool success, string name)
    {
        if (!success) throw new InvalidOperationException(name);
        checks++;
    }

    [STAThread]
    public static void Main(string[] args)
    {
        // Check the process-local Shell identity before creating any windows.
        // The installed MSI and ZIP shortcuts are checked separately.
        Check(TaskbarIdentity.Id == "UXTUMini.Desktop" && TaskbarIdentity.Id == MiniStart::UxtuMini.TaskbarIdentity.Id,
            "Both processes use the stable Start shortcut ID");
        TaskbarIdentity.Apply();
        Check(GetCurrentProcessExplicitAppUserModelID(out var id) == 0 && id == TaskbarIdentity.Id,
            "The Windows shell reports Mini's explicit taskbar identity");
        output = args.FirstOrDefault();
        if (output != null) Directory.CreateDirectory(output);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources = new ResourceDictionary
            { Source = new Uri("/UXTU Mini;component/Styles.xaml", UriKind.Relative) };
        Theme.Apply("Dark");
        Check(!App.SupportsWindows(new Version(10,0,17134)), "Unsupported earlier Windows 10 build");
        foreach (var build in new[] { 17763, 19044, 19045, 22000, 22621, 26100 })
            Check(App.SupportsWindows(new Version(10,0,build,0)), $"Windows build {build} passes startup");
        var supported = typeof(App).Assembly.GetCustomAttributes(
            typeof(System.Runtime.Versioning.SupportedOSPlatformAttribute), false);
        Check(supported is [System.Runtime.Versioning.SupportedOSPlatformAttribute { PlatformName: "Windows10.0.17763.0" }],
            "The API compatibility analyzer uses the Windows 10 minimum");
        Persistence();
        SessionHistory();
        LauncherCases.Run();
        StartupWindows();
        DriverAndAmd();
        DriverNotice();
        CompactHome();
        AmdTemperatureOnly();
        InterruptedRequests();
        Intel();
        SkylakeCore();
        CoffeeLakeVoltageFailure();
        SavedThermalAfterVoltageFailure();
        ManualSavedValues();
        AmdSavedSelection();
        IntelTemperatureOnly();
        TemperatureWithoutHistory();
        SignInFlow();
        WelcomeScreen();
        CloseDuringCountdown();
        IntelUpgrade();
        Frames();
        Hud();
        ColorVibes();
        checks += SettingsDesignCases.Run();
        checks += FieldDesignCases.Run();
        checks += OverlayOrderCases.Run();
        checks += OverlayMasterCases.Run();
        checks += OverlayModeCases.Run();
        checks += OverlayHudCases.Run();
        checks += FrameTimingCases.Run();
        checks += TrayStatusCases.Run();
        checks += ReviewCases.Run();
        checks += PatchCases.Run();
        checks += DedicatedGpuCases.Run();
        checks += GpuReadingsCases.Run();
        checks += PlatformCases.Run();
        checks += FrameOwnerCases.Run();
        checks += SavedInputsCases.Run();
        checks += CountdownCases.Run();
        checks += LegacyUpgradeCases.Run();
        checks += SignInPlanCases.Run();
        checks += ApprovalUpgradeCases.Run();
        checks += ReadbackCases.Run();
        IntelReopenCases.Run();
        ReapplyOptionsCases.Run();
        PeriodicReapplyCases.Run();
        RepeatLinkCases.Run();
        RepeatFocusCases.Run();
        RepeatBadgeCases.Run();
        ReapplyNotificationCases.Run();
        checks += ReportDetailsCases.Run();
        checks += ResetJournalCases.Run();
        checks += ResetRestartCases.Run();
        checks += MaintenanceCases.Run();
        foreach (var theme in new[] { "Dark", "Light" })
        {
            Theme.Apply(theme);
            var prompt = new ResetDialog();
            prompt.Surface.Measure(new Size(prompt.Width, double.PositiveInfinity));
            DrawElement(prompt.Surface, prompt.Background, "reset-dialog-" + theme.ToLowerInvariant(),
                (int)Math.Ceiling(prompt.Surface.DesiredSize.Height), (int)prompt.Width);
            Check(prompt.CancelButton.IsDefault && prompt.CancelButton.IsCancel && !prompt.RebootButton.IsDefault &&
                prompt.CancelButton.Content is "Cancel" && prompt.RebootButton.Content is "Reboot and reset" &&
                prompt.RebootButton.ActualWidth >= 148 && prompt.CancelButton.ActualHeight == prompt.RebootButton.ActualHeight,
                "The reset dialog defaults to Cancel, with an explicit restart action");
            prompt.Close();
        }
        Console.WriteLine($"PASS {checks} offline WPF, driver-state, persistence and overlay checks");
        app.Shutdown();
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int GetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] out string appId);

    // Exercise the real WPF window, dispatcher, chrome and Show/Hide sequence.
    // Windows stay off-screen. Tray registration and hardware are simulated.
    private static void StartupWindows()
    {
        var frame = new DispatcherFrame();
        Exception? failure = null;
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                await ExerciseWindow(true, true);
                await ExerciseWindow(true, true, showOverlay: true, resizeTo: 560);
                await ExerciseWindow(true, false);
                await ExerciseWindow(false, true);
                await ExerciseWindow(false, false, startHiddenOverlay: true);
                await WindowSizeCases.Run();
            }
            catch (Exception ex) { failure = ex; }
            finally { frame.Continue = false; }
        }));
        Dispatcher.PushFrame(frame);
        if (failure != null) throw new InvalidOperationException("Startup regression", failure);
    }

    private static async Task ExerciseWindow(bool signIn, bool tray, bool showOverlay = false,
        bool startHiddenOverlay = false, int? resizeTo = null)
    {
        int registrations = 0, probes = 0, shown = 0, loaded = 0, rendered = 0;
        bool hidden = signIn && tray;
        bool delayExplorer = hidden && !showOverlay;
        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        var adapter = new IntelStub();
        bool overlayEnabled = showOverlay || startHiddenOverlay;
        var prefs = new Preferences { Theme = "Dark", StartInTray = tray,
            Overlay = new OverlayOptions { Enabled = overlayEnabled, ShowOnStartup = showOverlay } };
        var w = new MainWindow(prefs, signIn, cpu, adapter,
            () => { probes++; return DriverState.Ready; },
            () => Interlocked.Increment(ref registrations) > (delayExplorer ? 1 : 0))
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Top = -20000, Left = -20000,
            ShowInTaskbar = false, ShowActivated = false, Opacity = 0
        };
        bool exited = false;
        w.Closed += (_, _) => exited = true;
        w.Loaded += (_, _) => loaded++;
        w.IsVisibleChanged += (_, _) => { if (w.IsVisible) shown++; };
        w.ContentRendered += (_, _) => rendered++;
        try
        {
            w.Start();
            var handle = new WindowInteropHelper(w).Handle;
            Check(handle != 0, "Tray and hotkeys have a native handle");
            if (hidden)
            {
                Check(!w.IsVisible && !IsWindowVisible(handle) && shown == 0, "Sign-in never shows the main HWND");
                await Until(() => w.TrayAvailable);
                Check(registrations == (delayExplorer ? 2 : 1) && !IsWindowVisible(handle), "Remain hidden through Explorer registration");
                Check(probes == 0 && loaded == 0 && rendered == 0 && shown == 0, "No hidden first frame or hardware probe");
                w.Open();
            }
            await Until(() => rendered > 0 && probes > 0 && w.TrayAvailable);
            Check(w.IsVisible && IsWindowVisible(handle) && shown == 1, "First visible frame");
            Check(w.Surface.ActualWidth > 400 && w.ApplyButton.ActualWidth > 0 && w.VoltageRow.ValuePanel.Visibility == Visibility.Visible,
                "Controls laid out after first open");
            Check(w.VersionBadge.IsVisible && w.BuildLabel.Text == OperationReport.Version && !w.ExitButton.IsVisible &&
                !w.OverlayMaster.IsVisible, "Home shows the version number without detail-page actions");
            Check(probes == 1 && adapter.Count == 0, "Probe once without applying");
            if (resizeTo is int height)
            {
                w.Height = height;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            double homeHeight = w.ActualHeight;
            Check(Math.Abs(homeHeight - (resizeTo ?? 680)) <= 1,
                "The visible window uses the default height or the user's chosen size");
            Click(w.OverlayButton);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(w.ActualHeight == homeHeight, "Opening Game overlay keeps the measured Home height");
            var editor = (OverlayEditor)w.EditorHost.Content;
            Check(w.OverlayMaster.IsVisible && w.OverlayMaster.IsChecked == overlayEnabled &&
                w.EditorHost.IsEnabled == overlayEnabled && editor.OverlaySwitch.IsVisible &&
                editor.OverlaySwitch.IsChecked == showOverlay && editor.AtStartup.IsChecked == showOverlay &&
                editor.Enable.IsChecked == true && prefs.Overlay.Enabled == overlayEnabled,
                "Opening the overlay editor reflects independent master, startup and visibility settings");
            Check(w.VersionBadge.IsVisible && !w.ExitButton.IsVisible, "Overlay keeps the version badge without the exit action");
            Check(w.OverlayButton.TranslatePoint(new Point(), w.Surface).X < w.Gear.TranslatePoint(new Point(), w.Surface).X,
                "Overlay button sits left of the settings gear");
            if (!overlayEnabled) CheckOverlayDisabled(w, editor);
            if (startHiddenOverlay)
            {
                CheckOverlayShortcuts(w, editor, prefs);
                Click(editor.WindowKey);
                Check(editor.WindowKey.Content is "Press keys…", "A second edit starts before turning shortcuts off");
                Set(editor.Enable, false);
                Check(editor.WindowKey.Content is "F13", "Turning shortcuts off cancels an unfinished recording");
                Check(prefs.Overlay is { Enabled: true, ShowOnStartup: false, GlobalShortcuts: false } &&
                    editor.OverlaySwitch.IsChecked == false && editor.AtStartup.IsEnabled &&
                    editor.WindowRow.Visibility == Visibility.Collapsed && editor.ContentsRow.Visibility == Visibility.Collapsed &&
                    editor.OverlaySwitch.IsEnabled && editor.FindName("PreviewButton") == null,
                    "Disabling shortcuts keeps a single visibility control and independent startup choice");
                Set(editor.AtStartup, true);
                Check(prefs.Overlay is { Enabled: true, ShowOnStartup: true, GlobalShortcuts: false } &&
                    editor.OverlaySwitch.IsChecked == false, "Choosing next startup does not show the current HUD");
                Set(editor.AtStartup, false);
                var shortcutsOff = prefs.Overlay;
                Set(editor.OverlaySwitch, true);
                Check(editor.OverlaySwitch.IsChecked == true && prefs.Overlay == shortcutsOff,
                    "Show overlay works without enabling shortcuts or saving settings");
                Set(editor.OverlaySwitch, false);
                Check(editor.OverlaySwitch.IsChecked == false && prefs.Overlay == shortcutsOff,
                    "Hiding the overlay keeps shortcuts and startup visibility off");
                Set(editor.Enable, true);
                var hiddenOptions = prefs.Overlay;
                Check(hiddenOptions is { Enabled: true, GlobalShortcuts: true, ShowOnStartup: false,
                        VisibilityShortcut: "F13", ContentsShortcut: "F14" } && editor.OverlaySwitch.IsChecked == false &&
                    editor.WindowRow.IsVisible && editor.ContentsRow.IsVisible &&
                    editor.WindowKey.Content is "F13" && editor.ContentsKey.Content is "F14",
                    "Enabling shortcuts restores both bindings without showing the HUD");
                Set(editor.OverlaySwitch, true);
                Check(editor.OverlaySwitch.IsChecked == true && prefs.Overlay == hiddenOptions,
                    "Showing the HUD does not change the saved startup choice");
                Set(editor.OverlaySwitch, false);
                Check(editor.OverlaySwitch.IsChecked == false && w.OverlayMaster.IsChecked == true &&
                    prefs.Overlay == hiddenOptions, "Hiding the HUD leaves the master and global shortcuts on");
                Set(w.OverlayMaster, false);
                CheckOverlayDisabled(w, editor);
                Set(w.OverlayMaster, true);
                Check(editor.OverlaySwitch.IsChecked == true && prefs.Overlay == hiddenOptions,
                    "Enabling the master shows the HUD now even with Show on startup off");
            }
            if (showOverlay)
            {
                var readings = ReadingGroups(editor).SelectMany(g => g.Children.OfType<CheckBox>());
                var gpu = readings.Single(c => System.Windows.Automation.AutomationProperties.GetName(c) == "GPU Temperature");
                Check(gpu.IsChecked == true && readings.Count(c => c.IsChecked == true) == 4, "GPU temperature checked by default");
                var cpuName = readings.Single(c => c.Content.ToString() == "CPU name");
                var gpuName = readings.Single(c => c.Content.ToString() == "GPU name");
                Check(readings.Single(c => c.Content is "1% low FPS").ToolTip is "1% low FPS over the last 5 seconds" &&
                    readings.Single(c => c.Content is "0.1% low FPS").ToolTip is "0.1% low FPS over the last 30 seconds" &&
                    readings.Single(c => c.Content is "Frame graph").ToolTip is string help && help.Contains("slowest frame each second"),
                    "Frame tooltips distinguish both low FPS windows and per-second peaks");
                Check(cpuName.IsChecked == false && gpuName.IsChecked == false && editor.DedicatedGpu.IsChecked == false,
                    "Both names default off and Auto is selected");
                var card = (Border)((StackPanel)editor.Groups.Parent).Parent;
                double originalWidth = w.Width;
                foreach (int width in new[] { 460, 576 })
                {
                    w.Width = width;
                    w.UpdateLayout();
                    w.DetailScroll.ScrollToVerticalOffset(editor.ShowPanel.ActualHeight);
                    w.UpdateLayout();
                    string suffix = width == 460 ? "-compact" : "";
                    Draw(w, "overlay-readings-page" + suffix, width: width);
                    CheckReadingLayout(editor, card, width);
                    DrawElement(card, w.Background, "overlay-readings" + suffix,
                        (int)Math.Ceiling(card.DesiredSize.Height), (int)Math.Round(card.ActualWidth));
                }
                w.Width = originalWidth;
                w.DetailScroll.ScrollToHome();
                w.UpdateLayout();
                Set(cpuName, true);
                Check(prefs.Overlay.Readings == (Metric.Default | Metric.CpuName) && editor.ViewHint.Visibility == Visibility.Collapsed,
                    "Adding CPU name makes the compact shortcut available");
                Set(editor.OverlaySwitch, false);
                Check(editor.ViewHint.Text == "Show overlay to use" && editor.ContentsKey.IsEnabled,
                    "A hidden HUD explains how to activate the compact shortcut while allowing rebinding");
                Set(editor.OverlaySwitch, true);
                Set(gpuName, true);
                editor.DedicatedGpu.IsChecked = true;
                editor.DedicatedGpu.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(prefs.Overlay.Readings == (Metric.Default | Metric.CpuName | Metric.GpuName) && prefs.Overlay.DedicatedGpuOnly,
                    "GPU source is independent of name visibility");
                DrawElement(card, w.Background, "overlay-readings-on", (int)Math.Ceiling(card.DesiredSize.Height),
                    (int)Math.Round(card.ActualWidth));
                Check(editor.DedicatedLabel.Text == "Dedicated only" &&
                    editor.DedicatedLabel.TranslatePoint(new Point(editor.DedicatedLabel.ActualWidth, 0), card).X <
                    editor.DedicatedGpu.TranslatePoint(new Point(), card).X, "Dedicated only label precedes the switch");
                gpu.IsChecked = false;
                gpu.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!prefs.Overlay.Readings.HasFlag(Metric.GpuTemperature), "GPU temperature can be deselected");
                Click(editor.ResetReadingsButton);
                Check(gpu.IsChecked == true && prefs.Overlay.Readings == Metric.Default && editor.ViewHint.IsVisible &&
                    editor.ViewHint.Text == "Needs custom readings" && editor.ContentsKey.IsEnabled,
                    "Reset readings restores all four defaults and explains when the compact shortcut is available");
                Check(cpuName.IsChecked == false && gpuName.IsChecked == false && prefs.Overlay.DedicatedGpuOnly,
                    "Reset readings hides both names without switching GPU");
                editor.DedicatedGpu.IsChecked = false;
                editor.DedicatedGpu.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!prefs.Overlay.DedicatedGpuOnly, "Return to Auto");
                var positions = editor.Corners.Children.OfType<Button>().ToArray();
                Check(positions.Select(b => (Corner)b.Tag).SequenceEqual(new[] { Corner.TopLeft, Corner.TopCenter,
                    Corner.TopRight, Corner.BottomLeft, Corner.BottomCenter, Corner.BottomRight }),
                    "All six overlay positions follow their screen locations");
                var beforePosition = prefs.Overlay;
                foreach (var button in positions)
                {
                    Click(button);
                    Check(prefs.Overlay == (beforePosition with { Position = (Corner)button.Tag }) &&
                        positions.Single(b => System.Windows.Automation.AutomationProperties.GetItemStatus(b) == "Selected") == button,
                        $"Only {button.Content} is selected and saved");
                }
                Click(positions[4]);
                Check(prefs.Overlay.Position == Corner.BottomCenter && editor.Alpha.Value == 70 &&
                    System.Windows.Automation.AutomationProperties.GetName(editor.Alpha) == "Background opacity in percent",
                    "Bottom center and the default background opacity appear in the editor");
                Check(editor.WidthLimit is { Minimum: 10, Maximum: 100, Value: 50, SmallChange: 1 } &&
                    editor.EdgeMargin is { Minimum: -100, Maximum: 500, Value: 16, SmallChange: 1 },
                    "Display sliders use the full width and edge margin ranges with fine adjustment");
                var beforeSize = prefs.Overlay;
                editor.WidthLimit.Value = 70;
                Check(prefs.Overlay == (beforeSize with { MaxWidthPercent = 70 }), "Changing max width saves only the width");
                editor.EdgeMargin.Value = 48;
                Check(prefs.Overlay == (beforeSize with { MaxWidthPercent = 70, EdgeMarginPx = 48 }),
                    "Changing edge margin preserves the width and all other settings");
                editor.EdgeMargin.Value = -100;
                Check(prefs.Overlay == (beforeSize with { MaxWidthPercent = 70, EdgeMarginPx = -100 }),
                    "The display slider allows a 100 px overlap without changing the saved position");
                foreach (int width in new[] { 460, 576 })
                {
                    w.Width = width;
                    w.UpdateLayout();
                    w.DetailScroll.ScrollToEnd();
                    w.UpdateLayout();
                    Draw(w, width == 460 ? "overlay-display-controls-compact" : "overlay-display-controls", width: width);
                }
                w.Width = originalWidth;
                w.DetailScroll.ScrollToHome();
                w.UpdateLayout();
                editor.Alpha.Value = 78;
                Check(prefs.Overlay.OpacityPercent == 78, "Change opacity");
                Set(editor.Enable, false);
                var savedOverlay = prefs.Overlay;
                Check(savedOverlay is { Enabled: true, ShowOnStartup: true, GlobalShortcuts: false } &&
                    editor.OverlaySwitch.IsChecked == true, "Disabling shortcuts leaves an active HUD visible");
                Set(w.OverlayMaster, false);
                CheckOverlayDisabled(w, editor);
                Check(prefs.Overlay == (savedOverlay with { Enabled = false }) && editor.AtStartup.IsChecked == true &&
                    editor.Enable.IsChecked == false, "Disabling the master changes only the overlay enabled preference");
                Set(w.OverlayMaster, true);
                Check(prefs.Overlay == savedOverlay && editor.OverlaySwitch.IsChecked == true &&
                    editor.WidthLimit is { Value: 70, IsEnabled: true } && editor.EdgeMargin is { Value: -100, IsEnabled: true } &&
                    editor.Alpha.Value == 78 && editor.Enable.IsChecked == false,
                    "Re-enabling restores display options and keeps shortcuts off");
                Click(editor.ResetDisplayButton);
                Check(prefs.Overlay is { Position: Corner.TopLeft, OpacityPercent: 70, Enabled: true,
                    MaxWidthPercent: 50, EdgeMarginPx: 16, ShowOnStartup: true, GlobalShortcuts: false } &&
                    editor.WidthLimit.Value == 50 && editor.EdgeMargin.Value == 16 && editor.Alpha.Value == 70,
                    "Reset display restores the position and sliders while keeping visibility preferences");
            }
            Click(w.OverlayButton);
            Check(!editor.OverlaySwitch.IsVisible && !w.OverlayMaster.IsVisible && w.Home.IsVisible && adapter.Count == 0,
                "No overlay switch on CPU page");
            Check(w.CloseChoice.SelectedIndex == 0 &&
                w.CloseChoice.Items.Cast<ComboBoxItem>().Select(item => item.Content)
                    .SequenceEqual(new[] { "Minimize to tray", "Exit" }), "Tray is the default of two close choices");
            w.Close();
            Check(!exited && !w.IsVisible && !IsWindowVisible(handle), "Default close returns to tray");
            w.Open();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(IsWindowVisible(handle) && shown == 2 && probes == 1 && adapter.Count == 0 && w.ActualHeight == homeHeight,
                "Tray reopen keeps the window size and reuses the populated window without applying or probing again");
            if (delayExplorer)
            {
                w.Close();
                await LauncherCases.ReopenWindow(w);
                Check(!exited && shown == 4 && probes == 1 && adapter.Count == 0,
                    "Start reuses the sign-in window without probing or applying again");
            }
            w.CloseChoice.SelectedIndex = 1;
            Check(prefs.CloseMode == "Exit", "Exit choice is saved");
            w.CloseChoice.SelectedIndex = 0;
            Check(prefs.CloseMode == "Tray", "Minimize to tray choice is saved");
            if (showOverlay)
            {
                Click(w.Gear);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(w.ActualHeight == homeHeight, "Opening Settings keeps the measured Home height");
                Check(w.VersionBadge.IsVisible && w.ExitButton.IsVisible && !w.OverlayMaster.IsVisible && w.DeviceDetails.IsVisible &&
                    w.DeviceSummary.IsVisible && !w.DeviceInfo.IsVisible && w.DetailsToggle.IsVisible &&
                    w.RetryCheck.IsVisible, "Settings exposes the device summary and Exit while keeping diagnostics folded");
                Click(w.ExitButton);
                Check(exited && prefs.CloseMode == "Tray", "Exit Mini closes the process window even with tray close selected");
            }
            else
            {
                w.CloseChoice.SelectedIndex = 1;
                w.Close();
                Check(exited, "Exit preference closes Mini even with a registered tray icon");
            }
        }
        finally { if (!exited) w.Exit(); }
    }

    internal static async Task Until(Func<bool> done)
    {
        long deadline = Environment.TickCount64 + 6000;
        while (!done())
        {
            if (Environment.TickCount64 >= deadline) throw new TimeoutException("Timed out waiting for startup");
            await Task.Delay(20);
        }
    }

    private static void CheckOverlayShortcuts(MainWindow window, OverlayEditor editor, Preferences prefs)
    {
        // Route only to the offscreen WPF editor. No OS key injection or global registration.
        static void Press(Button button, Key key)
        {
            var source = PresentationSource.FromVisual(button) ?? throw new InvalidOperationException("No editor presentation source");
            var input = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            button.RaiseEvent(input);
            Check(input.Handled, $"Shortcut editor handles {key}");
        }

        var original = prefs.Overlay;
        foreach (var combination in new[] { "F1", "Shift+F5", "F12", "Ctrl+F1", "Alt+F5", "Ctrl+Shift+F10", "F13" })
            Check(Shortcut.TryParse(combination, out var key) && key.RequiresConfirmation ==
                (combination is "F1" or "Shift+F5" or "F12"), $"Global shortcut warning policy for {combination}");
        Check(editor.WindowKey.IsVisible && editor.ContentsKey.IsVisible &&
            Equals(editor.WindowKey.Content, original.VisibilityShortcut) && Equals(editor.ContentsKey.Content, original.ContentsShortcut),
            "The two shortcut buttons show the stored combinations as plain text");
        Click(editor.WindowKey);
        Draw(window, "overlay-shortcut-recording");
        Check(editor.WindowKey.Content is "Press keys…", "The visibility shortcut button enters recording mode");
        Press(editor.WindowKey, Key.F5);
        Check(editor.ShortcutError.Visibility == Visibility.Visible && editor.ShortcutError.Text.Contains("global") &&
            prefs.Overlay == original, "A common function key needs confirmation before becoming global");
        Press(editor.WindowKey, Key.Escape);
        Check(editor.ShortcutError.Visibility == Visibility.Collapsed && prefs.Overlay == original,
            "Cancelling the shortcut warning preserves both bindings");
        Click(editor.WindowKey);
        Press(editor.WindowKey, Key.F5);
        Check(prefs.Overlay == original, "Confirmation does not survive cancelling recording");
        Press(editor.WindowKey, Key.F5);
        Check(prefs.Overlay == (original with { VisibilityShortcut = "F5" }), "A second F5 confirms the shortcut");
        Click(editor.WindowKey);
        Press(editor.WindowKey, Key.F13);
        var rebound = original with { VisibilityShortcut = "F13" };
        Check(prefs.Overlay == rebound && editor.WindowKey.Content is "F13" &&
            Equals(editor.ContentsKey.Content, original.ContentsShortcut), "Recording F13 changes only visibility");

        Click(editor.ContentsKey);
        Check(editor.ContentsKey.Content is "Press keys…" && editor.ViewHint.Text == "Needs custom readings",
            "The compact shortcut can be recorded with the default readings selected");
        Press(editor.ContentsKey, Key.F13);
        Check(editor.ShortcutError.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(editor.ShortcutError.Text) &&
            prefs.Overlay == rebound, "A duplicate shortcut explains the conflict without saving it");
        Press(editor.ContentsKey, Key.Escape);
        Check(editor.ShortcutError.Visibility == Visibility.Collapsed && Equals(editor.ContentsKey.Content, original.ContentsShortcut) &&
            prefs.Overlay == rebound && window.EditorHost.IsVisible, "Escape restores the shortcut without closing the editor");
        Click(editor.ContentsKey);
        Press(editor.ContentsKey, Key.F14);
        Check(prefs.Overlay == (rebound with { ContentsShortcut = "F14" }) && editor.ContentsKey.Content is "F14" &&
            window.OverlayMaster.IsChecked == true && editor.AtStartup.IsChecked == false && editor.OverlaySwitch.IsChecked == false,
            "Rebinding both shortcuts leaves the master, startup choice and hidden HUD alone");
    }

    private static UniformGrid[] ReadingGroups(OverlayEditor editor) =>
        [editor.FrameFields, editor.CpuFields, editor.GpuFields, editor.SystemFields];

    private static void CheckReadingLayout(OverlayEditor editor, Border card, int width)
    {
        var groups = ReadingGroups(editor);
        Check(groups.Length == 4 && groups.Sum(g => g.Children.Count) == 23 && card.ActualHeight < 460,
            $"All 23 readings fit the compact card at {width}");
        var gpuHeader = (FrameworkElement)editor.DedicatedGpu.Parent;
        var cpuFrame = (Border)editor.CpuFields.Parent;
        Check(gpuHeader.TranslatePoint(new Point(), cpuFrame).Y >= cpuFrame.ActualHeight &&
            gpuHeader.TranslatePoint(new Point(0, gpuHeader.ActualHeight), editor.GpuFields).Y <= 0,
            $"Dedicated only clears the CPU border and GPU checkboxes at {width}");
        foreach (var group in groups)
        {
            Check(group.Parent is Border { BorderBrush: not null } frame &&
                frame.BorderThickness == new Thickness(1) && frame.ActualWidth > group.ActualWidth &&
                frame.ActualHeight > group.ActualHeight, $"A separate border surrounds {group.Name} at {width}");
            Check(group.Columns == 3 && group.Children.Count >= 3, $"Three columns for {group.Name} at {width}");
            for (int i = 0; i < group.Children.Count; i++)
            {
                var field = (CheckBox)group.Children[i];
                var slot = LayoutInformation.GetLayoutSlot(field);
                var mark = (Border)field.Template.FindName("Mark", field);
                var box = mark.TransformToAncestor(group).TransformBounds(new Rect(mark.RenderSize));
                Check(slot.Height is >= 24 and <= 30 && box.Width is >= 14 and <= 16.5 &&
                    Math.Abs(slot.Left - (i % 3) * group.ActualWidth / 3) <= 1 &&
                    Math.Abs(slot.Top - (i / 3) * slot.Height) <= 2,
                    $"{width}: {field.Content} has a compact marker and aligned click area");
                var text = new TextBlock { Text = field.Content.ToString(), FontFamily = field.FontFamily,
                    FontSize = field.FontSize, FontWeight = field.FontWeight };
                text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var label = (ContentPresenter)((DockPanel)mark.Parent).Children[1];
                Check(text.DesiredSize.Width <= label.ActualWidth + 1,
                    $"{width}: {field.Content} fits its column ({text.DesiredSize.Width} vs {label.ActualWidth})");
            }
        }
    }

    private static void CheckOverlayDisabled(MainWindow window, OverlayEditor editor)
    {
        Check(window.OverlayMaster.IsEnabled && window.OverlayMaster.IsChecked == false &&
            !window.EditorHost.IsEnabled && !editor.OverlaySwitch.IsEnabled && editor.OverlaySwitch.IsChecked == false &&
            !editor.Enable.IsEnabled && !editor.AtStartup.IsEnabled && !editor.Corners.IsEnabled &&
            !editor.WidthLimit.IsEnabled && !editor.EdgeMargin.IsEnabled &&
            !editor.Scale.IsEnabled && !editor.Alpha.IsEnabled && !editor.Refresh.IsEnabled &&
            !editor.Groups.IsEnabled && !editor.DedicatedGpu.IsEnabled && !editor.WindowKey.IsEnabled && !editor.ContentsKey.IsEnabled,
            "The disabled master stops the HUD and locks the whole editor");
    }

    internal static void Draw(MainWindow w, string name, int? height = null, int width = 576)
    {
        DrawElement(w.Surface, w.Background, name, height ?? (int)w.Height, width);
        // Off-screen renders have no visible HWND. Measure arranged controls
        // relative to the same surface, excluding collapsed or unavailable rows.
        double Left(FrameworkElement element) => element.TranslatePoint(new Point(), w.Surface).X;
        double Right(FrameworkElement element) => Left(element) + element.ActualWidth;
        double Middle(FrameworkElement element) =>
            element.TranslatePoint(new Point(0, element.ActualHeight / 2), w.Surface).Y;
        void CheckTextAction(Button button, bool right)
        {
            var row = (FrameworkElement)button.Parent;
            var frame = (Border)button.Template.FindName("Frame", button);
            var label = ((Grid)frame.Child).Children.OfType<ContentPresenter>().Single();
            double edge = right ? Right(row) - Right(label) : Left(label) - Left(row);
            Check(label.ActualWidth > 0 && Left(label) - Left(frame) >= 8 && Right(frame) - Right(label) >= 8 &&
                Math.Abs(edge) <= 1.5 && Left(frame) >= 0 && Right(frame) <= width,
                $"{name}: {button.Content} keeps its text aligned and inset from the focus and hover edges");
        }
        if (width == 460)
            Check(w.VersionBadge.Visibility == Visibility.Visible && w.VersionBadge.IsAncestorOf(w.BuildLabel) &&
                w.BuildLabel.Text == OperationReport.Version && w.BuildLabel.ActualWidth > 0 &&
                Left(w.VersionBadge) >= 0 && Left(w.VersionBadge) + w.VersionBadge.ActualWidth <= Left(w.OverlayButton) + 0.5,
                $"{name}: the version number fits before the overlay button at minimum width");
        if (w.Detail.Visibility == Visibility.Visible && w.SettingsPane.Visibility == Visibility.Visible)
        {
            CheckTextAction(w.ExitButton, right: true);
            CheckTextAction(w.DetailsToggle, right: false);
            CheckTextAction(w.CopyDetailsButton, right: true);
            CheckTextAction(w.ResetButton, right: true);
            if (w.RetryCheck.Visibility == Visibility.Visible) CheckTextAction(w.RetryCheck, right: true);
            if (w.MissingDriver.Visibility == Visibility.Visible) CheckTextAction(w.SettingsDriverLink, right: false);
            Check(w.SignIn.GetType() == typeof(ToggleButton) && w.StartTray.GetType() == typeof(ToggleButton) &&
                w.SignIn.Content is "Start Mini with Windows" && w.StartTray.Content is "Start in tray at sign-in" &&
                w.SignIn.Style == w.FindResource("Switch") && w.StartTray.Style == w.SignIn.Style &&
                w.SignIn.Template.FindName("Rail", w.SignIn) is Border { ActualWidth: > 0 } signInRail &&
                w.StartTray.Template.FindName("Rail", w.StartTray) is Border { ActualWidth: > 0 } trayRail &&
                Math.Abs(Right(signInRail) - Right(trayRail)) <= 0.5 &&
                Math.Abs(Right(signInRail) - Right(w.CloseChoice)) <= 2 &&
                Math.Abs(Right(trayRail) - Right(w.CloseChoice)) <= 2,
                $"{name}: labelled startup switches align with the right edge of the close choice");
            Check(w.ExitButton.Visibility == Visibility.Visible && w.ExitButton.Content is "Exit Mini" &&
                w.OverlayMaster.Visibility == Visibility.Collapsed &&
                System.Windows.Automation.AutomationProperties.GetName(w.ExitButton) == "Exit Mini" &&
                Math.Abs(Middle(w.ExitButton) - Middle(w.DetailTitle)) <= 1 &&
                Left(w.ExitButton) >= Left(w.DetailTitle) + w.DetailTitle.ActualWidth - 0.5,
                $"{name}: Settings exit action is labelled and aligned with its title");
        }
        if (w.Detail.Visibility == Visibility.Visible && w.EditorHost.Visibility == Visibility.Visible)
        {
            Check(w.OverlayMaster.Visibility == Visibility.Visible && w.ExitButton.Visibility == Visibility.Collapsed &&
                Math.Abs(Middle(w.OverlayMaster) - Middle(w.DetailTitle)) <= 1 &&
                Left(w.OverlayMaster) >= Left(w.DetailTitle) + w.DetailTitle.ActualWidth - 0.5 &&
                Left(w.OverlayMaster) + w.OverlayMaster.ActualWidth <= width,
                $"{name}: the overlay master fits to the right of the page title");
            var editor = (OverlayEditor)w.EditorHost.Content;
            CheckTextAction(editor.ResetReadingsButton, right: true);
            CheckTextAction(editor.ResetDisplayButton, right: false);
            Check(Middle(editor.ShowPanel) < Middle(editor.ReadingsSummary) &&
                Middle(editor.SystemFields) < Middle(editor.Corners) && editor.ResetReadingsButton.Content is "Reset readings",
                $"{name}: readings sit between the visibility controls and display options");
            var positions = editor.Corners.Children.OfType<Button>().ToArray();
            Check(editor.Corners is { Rows: 2, Columns: 3 } && positions.Length == 6 &&
                positions.All(b => b.ActualHeight >= 39 && Math.Abs(b.ActualWidth - positions[0].ActualWidth) <= 1) &&
                Enumerable.Range(0, 3).All(i => Math.Abs(Left(positions[i]) - Left(positions[i + 3])) <= 1 &&
                    Math.Abs(Middle(positions[i]) - Middle(positions[0])) <= 1 &&
                    Math.Abs(Middle(positions[i + 3]) - Middle(positions[3])) <= 1) &&
                Middle(positions[3]) > Middle(positions[0]) + 39 &&
                Left(positions[0]) >= Left(editor.ShowPanel) && Right(positions[5]) <= Right(editor.ShowPanel),
                $"{name}: six positions fit in two aligned rows at {width}");
            Slider[] sliders = [editor.WidthLimit, editor.EdgeMargin, editor.Scale, editor.Alpha, editor.Refresh];
            Check(sliders.All(slider => slider.ActualWidth > 0 && Math.Abs(Left(slider) - Left(editor.Scale)) <= 1 &&
                Math.Abs(Right(slider) - Right(editor.Scale)) <= 1), $"{name}: all display sliders align");
            var display = (Grid)editor.WidthLimit.Parent;
            foreach (var (slider, title, expected) in new[]
            {
                (editor.WidthLimit, "Max width", $"{editor.WidthLimit.Value:0}%"),
                (editor.EdgeMargin, "Edge margin", $"{editor.EdgeMargin.Value:0} px"),
                (editor.Alpha, "Background", $"{editor.Alpha.Value:0}%")
            })
            {
                var texts = display.Children.OfType<TextBlock>().Where(t => Grid.GetRow(t) == Grid.GetRow(slider));
                var label = texts.Single(t => Grid.GetColumn(t) == 0);
                var value = texts.Single(t => Grid.GetColumn(t) == 2);
                Check(label.Text == title && value.Text == expected && Right(label) <= Left(slider) + 1 &&
                    Right(slider) <= Left(value) + 1 && Math.Abs(Right(value) - Right(display)) <= 1 &&
                    Math.Abs(Middle(slider) - Middle(value)) <= 1, $"{name}: {title} shows {expected} beside its slider");
            }
            ToggleButton[] switches = [editor.OverlaySwitch, editor.Enable, editor.AtStartup];
            Check(switches.All(toggle => editor.ShowPanel.IsAncestorOf(toggle) &&
                toggle.GetType() == typeof(ToggleButton) && toggle.Style == w.FindResource("Switch")) &&
                editor.Enable.Content is "Enable global shortcuts" && editor.AtStartup.Content is "Show when Mini starts" &&
                editor.OverlaySwitch.Template.FindName("Rail", editor.OverlaySwitch) is Border { ActualWidth: > 0 } showRail &&
                editor.Enable.Template.FindName("Rail", editor.Enable) is Border { ActualWidth: > 0 } shortcutRail &&
                editor.AtStartup.Template.FindName("Rail", editor.AtStartup) is Border { ActualWidth: > 0 } startupRail &&
                Math.Abs(Right(shortcutRail) - Right(showRail)) <= 0.5 && Math.Abs(Right(startupRail) - Right(showRail)) <= 0.5,
                $"{name}: all three Show overlay switches share the same right edge");
            bool shortcuts = editor.Enable.IsChecked == true;
            Check(editor.ShowPanel.IsAncestorOf(editor.WindowRow) && editor.ShowPanel.IsAncestorOf(editor.ContentsRow) &&
                editor.WindowRow.IsAncestorOf(editor.WindowKey) && editor.ContentsRow.IsAncestorOf(editor.ContentsKey) &&
                editor.WindowRow.Visibility == (shortcuts ? Visibility.Visible : Visibility.Collapsed) &&
                editor.ContentsRow.Visibility == editor.WindowRow.Visibility,
                $"{name}: both shortcut rows follow the global shortcut setting in Show overlay");
            if (shortcuts)
            {
                Check(editor.WindowRow.Children.OfType<TextBlock>().Any(label => label.Text == "Show or hide overlay") &&
                    ((StackPanel)editor.ViewHint.Parent).Children.OfType<TextBlock>().Any(label => label.Text == "Toggle compact view") &&
                    Middle(editor.OverlaySwitch) < Middle(editor.Enable) && Middle(editor.Enable) < Middle(editor.WindowKey) &&
                    Middle(editor.WindowKey) < Middle(editor.ContentsKey) && Middle(editor.ContentsKey) < Middle(editor.AtStartup),
                    $"{name}: both labelled shortcut buttons sit below global shortcuts and above the startup switch");
                foreach (var button in new[] { editor.WindowKey, editor.ContentsKey })
                    Check(button.Style == w.FindResource(typeof(Button)) && button.Content is string &&
                        button.MinWidth == 166 && button.MinHeight == 40 && button.ActualWidth >= button.MinWidth - 1 &&
                        button.ActualHeight >= button.MinHeight - 1 && DockPanel.GetDock(button) == Dock.Right &&
                        Math.Abs(Right(button) - Right(editor.WindowRow)) <= 1,
                        $"{name}: {button.Name} uses the standard right-aligned shortcut button");
            }
        }
        if (w.Home.Visibility != Visibility.Visible) return;
        if (w.DriverPanel.Visibility == Visibility.Visible && w.DriverLink.Visibility == Visibility.Visible)
            CheckTextAction(w.DriverLink, right: false);
        if (w.MonitoringBar.Visibility == Visibility.Visible) CheckTextAction(w.MonitoringOverlay, right: true);
        if (width == 460 && w.Footer.Visibility == Visibility.Visible)
            Check(w.SettingsPane.IsAncestorOf(w.ResetButton) && !w.Footer.IsAncestorOf(w.ResetButton) &&
                w.ApplyButton.ActualWidth > 0 && Right(w.ApplyButton) <= width &&
                (w.DiscardButton.Visibility == Visibility.Visible) == w.DiscardButton.IsEnabled &&
                (!w.DiscardButton.IsEnabled || Right(w.DiscardButton) <= Left(w.ApplyButton) &&
                    Math.Abs(Middle(w.DiscardButton) - Middle(w.ApplyButton)) <= 1),
                $"{name}: Apply stays in the compact footer and Discard appears for pending edits");
        FrameworkElement[]? baseline = null;
        foreach (var row in new[] { w.VoltageRow, w.ThermalRow, w.CacheRow })
        {
            if (row.Visibility != Visibility.Visible || row.ValuePanel.Visibility != Visibility.Visible ||
                (row == w.CacheRow && w.CachePanel.Visibility != Visibility.Visible)) continue;
            FrameworkElement[] columns = [row.MinimumLabel, row.Track, row.MaximumLabel, row.InputBox];
            Check(row.MinimumLabel.TextAlignment == TextAlignment.Right &&
                row.MaximumLabel.TextAlignment == TextAlignment.Left, $"{name}: {row.Name} limits face the slider");
            Check(row.Track.ActualWidth > 100 && columns.All(c => c.ActualWidth > 0 &&
                Math.Abs(Middle(c) - Middle(row.Track)) < 1), $"{name}: {row.Name} controls share a centerline");
            if (baseline == null) { baseline = columns; continue; }
            for (int i = 0; i < columns.Length; i++)
                Check(Math.Abs(Left(columns[i]) - Left(baseline[i])) <= 0.5 &&
                    Math.Abs(columns[i].ActualWidth - baseline[i].ActualWidth) <= 0.5,
                    $"{name}: {row.Name}.{columns[i].Name} column position and width");
        }
    }

    internal static void DrawElement(FrameworkElement surface, Brush fill, string name, int height, int width)
    {
        surface.Measure(new Size(width, height));
        surface.Arrange(new Rect(0,0,width,height));
        surface.UpdateLayout();
        if (output == null) return;
        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var ctx = background.RenderOpen()) ctx.DrawRectangle(fill, null, new Rect(0,0,width,height));
        target.Render(background);
        target.Render(surface);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(target));
        using var file = File.Create(Path.Combine(output, name + ".png"));
        png.Save(file);
    }

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static string SelectDetails(MainWindow w)
    {
        if (w.DeviceInfo.Visibility != Visibility.Visible) Click(w.DetailsToggle);
        w.Surface.UpdateLayout();
        Check(w.DeviceInfo.Visibility == Visibility.Visible, "Show details reveals the selectable report");
        w.DeviceInfo.SelectAll();
        string selected = w.DeviceInfo.SelectedText;
        w.DeviceInfo.Select(0, 0);
        Check(w.DeviceInfo.IsReadOnly && w.DeviceInfo.TextWrapping == TextWrapping.Wrap &&
            selected == w.DeviceInfo.Text && selected.Contains("Last request") &&
            selected.Contains($"UXTU Mini {OperationReport.Version}") && w.DetailScroll.ScrollableWidth == 0,
            "The complete device and request details can be selected together without horizontal scrolling");
        return selected;
    }

    internal static bool ShowsBadge(FieldView row, string status) =>
        row.ResultBadge.Visibility == Visibility.Visible && row.BadgeText.Text == status;

    // Test the production JSON and atomic writes using one disposable file, never ProgramData.
    private static void Persistence()
    {
        string file = Path.GetTempFileName();
        try
        {
            Check(new Preferences().CloseMode == "Tray", "New installations minimize to the tray on close");
            File.WriteAllText(file, "{");
            Check(Preferences.ReadFrom(file) is { Theme:"System", StartInTray:false, CloseMode:"Tray", Overlay.Enabled:false },
                "Truncated preferences");
            File.WriteAllText(file, """{"CloseMode":"Automatic","Theme":"Dark"}""");
            Check(Preferences.ReadFrom(file) is { CloseMode: "Tray", Theme: "Dark" },
                "Migrate Automatic to tray and preserve unrelated preferences");
            foreach (string mode in new[] { "Tray", "Exit" })
            {
                AtomicFile.Write(file, new Preferences { CloseMode = mode });
                Check(Preferences.ReadFrom(file).CloseMode == mode, "Keep explicit close preference " + mode);
            }
            File.WriteAllText(file, """{"Overlay":{"Position":1,"OpacityPercent":95,"Readings":67}}""");
            Check(Preferences.ReadFrom(file).CloseMode == "Tray", "Missing close preference defaults to tray");
            Check(Preferences.ReadFrom(file).Overlay is { Position: Corner.TopRight, OpacityPercent: 95, Readings: (Metric)67 },
                "Preserve existing display preferences and saved selection");
            Check(Preferences.ReadFrom(file).Overlay is { MaxWidthPercent: 50, EdgeMarginPx: 16 },
                "Preferences without width and margin receive the display defaults");
            File.WriteAllText(file, """{"Overlay":{"MaxWidthPercent":-1,"EdgeMarginPx":501}}""");
            Check(Preferences.ReadFrom(file).Overlay is { MaxWidthPercent: 10, EdgeMarginPx: 500 },
                "Clamp narrow widths and large margins independently");
            File.WriteAllText(file, """{"Overlay":{"MaxWidthPercent":101,"EdgeMarginPx":0}}""");
            Check(Preferences.ReadFrom(file).Overlay is { MaxWidthPercent: 100, EdgeMarginPx: 0 },
                "Clamp wide widths while preserving a zero edge margin");
            File.WriteAllText(file, """{"Overlay":{"EdgeMarginPx":-101}}""");
            Check(Preferences.ReadFrom(file).Overlay.EdgeMarginPx == -100, "Clamp an excessive taskbar overlap");
            Check(Preferences.ReadFrom(file).ColorVibe == "Mint Aura", "Original colors on upgrade");
            File.WriteAllText(file, """{"Theme":"Dark","ColorVibe":"unknown"}""");
            Check(Preferences.ReadFrom(file) is { Theme: "Dark", ColorVibe: "Mint Aura" }, "Unknown palette fallback");
            foreach (var vibe in Theme.Vibes)
            {
                AtomicFile.Write(file, new Preferences { Theme = "Light", ColorVibe = vibe.Name });
                var saved = Preferences.ReadFrom(file);
                Check(saved.Theme == "Light" && saved.ColorVibe == vibe.Name, "Persist " + vibe.Name);
            }
            File.WriteAllText(file, """{"Overlay":{"Position":4}}""");
            Check(Preferences.ReadFrom(file).Overlay is { Position: Corner.TopCenter, OpacityPercent: 70 }, "Load top center and default background opacity");
            File.WriteAllText(file, """{"Overlay":{"Position":3,"OpacityPercent":50}}""");
            Check(Preferences.ReadFrom(file).Overlay is { Position: Corner.BottomRight, OpacityPercent: 50 },
                "Existing bottom right and explicitly saved 50% opacity survive an upgrade");
            File.WriteAllText(file, """{"Overlay":{"Position":5,"OpacityPercent":1}}""");
            Check(Preferences.ReadFrom(file).Overlay is { Position: Corner.BottomCenter, OpacityPercent: 25 },
                "Bottom center has a new stable value and background opacity is clamped");
            File.WriteAllText(file, """{"Overlay":{"Position":6,"OpacityPercent":110}}""");
            Check(Preferences.ReadFrom(file).Overlay is { Position: Corner.TopLeft, OpacityPercent: 100 },
                "Unknown positions and excessive opacity use safe display values");
            Check(Preferences.ReadFrom(file).Overlay is { Readings: Metric.Default, DedicatedGpuOnly: false, GlobalShortcuts: true },
                "Existing preferences start with names off, Auto and global shortcuts selected");
            var names = new OverlayOptions { Readings = Metric.GpuName | Metric.CpuName, DedicatedGpuOnly = true,
                Enabled = false, GlobalShortcuts = false, ShowOnStartup = true, MaxWidthPercent = 73, EdgeMarginPx = 127 };
            AtomicFile.Write(file, new Preferences { Overlay = names });
            Check(Preferences.ReadFrom(file).Overlay == names,
                "Names, GPU source, display sliders, shortcuts and startup choices survive a restart with the overlay off");
            var overlap = names with { Position = Corner.BottomCenter, EdgeMarginPx = -50 };
            AtomicFile.Write(file, new Preferences { Overlay = overlap });
            Check(Preferences.ReadFrom(file).Overlay == overlap, "Negative edge margins survive a restart");
            File.WriteAllText(file, """{"Theme":"bogus","CloseMode":"bad","AutoApply":true,"Overlay":{"RefreshMs":-30}}""");
            Check(Preferences.ReadFrom(file) is { Theme:"System", CloseMode:"Tray", Overlay.RefreshMs:100 }, "Normalize preferences");
            var one = Guid.NewGuid().ToString("N");
            var two = Guid.NewGuid().ToString("N");
            SessionJournal NewJournal(string boot) => new(() => file, () => boot == "boot-one" ? one : two, () => "fake-user");
            var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "simulated");
            var first = NewJournal("boot-one");
            Check(first.BlockReason() != null, "Unknown recovery schema");
            File.WriteAllText(file, "{");
            Check(first.BlockReason() != null, "Truncated recovery state");
            File.Delete(file);
            Check(first.BlockReason() == null, "Initial startup");
            first.Begin(cpu, new TuneRequest(Core:-10));
            Check(NewJournal("boot-one").BlockReason() != null, "Interrupted dispatch survives reopen");
            first.Complete(true, [new("Core", Outcome.Unknown, "timeout", VoltageDomain.Core)]);
            Check(NewJournal("boot-one").BlockReason() != null, "Uncertain dispatch survives reopen");
            var second = NewJournal("boot-two");
            Check(second.BlockReason() == null, "Different Windows boot");
            second.Begin(cpu, null);
            second.Complete(false, [new("Core", Outcome.Verified, "restored", VoltageDomain.Core)]);
            Check(NewJournal("boot-two").BlockReason() == null, "Completed restore");
            File.WriteAllText(file, """{"Boot":"old-WMI-timestamp","State":"Unknown"}""");
            Check(first.BlockReason() != null && NewJournal("boot-one").BlockReason() != null,
                "Earlier unresolved dispatch requires a restart even after a clock change");
            Check(NewJournal("boot-two").BlockReason() == null, "Release migrated guard only on fresh boot");
            File.WriteAllText(file, """{"Schema":2,"Boot":"corrupt","State":"Pending"}""");
            Check(NewJournal("boot-two").BlockReason() != null, "Malformed token must not unlock writes");
        }
        finally { File.Delete(file); }
    }

    private static void SessionHistory()
    {
        string file = Path.Combine(Path.GetTempPath(), $"mini-journal-{Guid.NewGuid():N}.json");
        try
        {
            string? token = null;
            int creates = 0;
            SessionJournal NewJournal(string account = "account-A") => new(() => file, () =>
            {
                if (token != null) return token;
                creates++;
                return token = Guid.NewGuid().ToString("N");
            }, () => account, () => token);
            var first = NewJournal();
            var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "simulated");
            Check(first.BlockReason() == null && creates == 0, "Passive check never creates a marker");
            first.Begin(cpu, new TuneRequest(Core:-8, Cache:-16));
            Check(creates == 1 && NewJournal("account-B").BlockReason() != null, "Pending interlock spans accounts");
            first.Complete(false, [new("Core", Outcome.Verified, "Observed", VoltageDomain.Core),
                new("Cache", Outcome.Verified, "Observed", VoltageDomain.Cache)]);
            var second = NewJournal();
            Check(second.BlockReason() == null && second.LastFor(cpu) == new TuneRequest(Core:-8, Cache:-16) &&
                second.LastFor(cpu with { Stepping = 1 }) == null, "History is bound to the exact CPU");
            second.Begin(cpu, new TuneRequest(Core:0, Cache:0));
            second.Complete(false, [new("Core", Outcome.Verified, "Observed", VoltageDomain.Core),
                new("Cache", Outcome.Failed, "rejected", VoltageDomain.Cache)]);
            Check(second.LastFor(cpu) == new TuneRequest(Core:0, Cache:-16), "Preserve failed domain separately");
            second.Begin(cpu, new TuneRequest(Temperature:82));
            second.Complete(false, [new("Temperature", Outcome.Verified, "82 °C")]);
            var reopen = NewJournal();
            Check(reopen.BlockReason() == null && reopen.LastFor(cpu) == new TuneRequest(82, 0, -16),
                "Thermal command preserves both domain histories on disk");
            reopen.Begin(cpu, new TuneRequest(Core:-5));
            string raw = File.ReadAllText(file);
            var entry = System.Text.Json.Nodes.JsonNode.Parse(raw)!;
            entry["Time"] = "1900-01-01T00:00:00Z";
            File.WriteAllText(file, entry.ToJsonString());
            Check(NewJournal().BlockReason() != null, "Wall-clock changes do not clear a pending record");
            token = null;
            var fresh = NewJournal();
            Check(fresh.BlockReason() == null && fresh.LastFor(cpu) == null && creates == 1,
                "Absent volatile marker clears previous boot without re-creating it");
            File.Delete(file);
            var sample = new OperationReport(DateTimeOffset.UtcNow, cpu, "Intel", new("demo", "10.0.19045", "2.1.0"),
                "Ready", new TuneRequest(Core:-20), [new("Core", Outcome.Failed, "Ignored", VoltageDomain.Core)]);
            var readback = new IntelOffsetReadback(0x1234, 0xFD801234, 0x1234);
            var traced = sample with { Results = [sample.Results[0] with { IntelOffset = readback }] };
            var copy = traced.Format();
            Check(copy.Contains("before 0x00001234 · requested 0xFD801234 · read back 0x00001234") &&
                !sample.Format().Contains("mailbox"), "Intel reports include offset evidence only when available");
            Check(copy.Contains("BIOS demo") && copy.Contains("PawnIO package 2.1.0") && copy.Contains("-20 mV") &&
                copy.Contains("Failed") && !copy.Contains("account-A"), "Copyable report with no account or boot ID");
            AtomicFile.Write(file, Enumerable.Repeat(sample, 64).ToArray());
            (traced with { Platform = "Latest" }).Save(file);
            using var log = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            Check(log.RootElement.GetArrayLength() == 64 && log.RootElement[63].GetProperty("Platform").GetString() == "Latest" &&
                log.RootElement[63].GetProperty("Results")[0].GetProperty("Status").GetString() == "Failed" &&
                log.RootElement[63].GetProperty("Results")[0].GetProperty("IntelOffset").GetProperty("Requested").GetUInt32() == readback.Requested,
                "Bounded report history includes requested values and per-step outcomes");
        }
        finally { File.Delete(file); }
    }

    private static string SampleDeviceDetails() =>
        "PawnIO package 2.2.0  ·  BIOS simulated\n" + SystemInfo.FormatSecurityStatus(0, []);

    private static void CompactHome()
    {
        Theme.Apply("Dark");
        Check(MainWindow.FitAxis(0, 1020, 1.25, 230, 680, 560) == (136, 680, 560) &&
            MainWindow.FitAxis(0, 1020, 1.25, 20, 790, 560) == (20, 790, 560),
            "The default and user-resized heights fit above the taskbar at 125 percent scaling");
        Check(MainWindow.FitAxis(0, 1020, 1.25, 20, 560, 560) == (20, 560, 560) &&
            MainWindow.FitAxis(0, 1020, 1.25, 20, 615, 560) == (20, 615, 560),
            "Showing a smaller window preserves its height below the default");
        Check(MainWindow.FitAxis(-1080, -60, 1.5, -525, 790, 560) == (-720, 680, 560) &&
            MainWindow.FitAxis(0, 900, 1.5, 20, 680, 560) == (0, 600, 560),
            "A shorter work area limits the height while leaving room to resize");
        Check(MainWindow.FitAxis(0, 600, 2, 20, 680, 560) == (0, 300, 300) &&
            MainWindow.FitAxis(0, 1020, 1.25, -720, 300, 560) == (0, 560, 560),
            "Only work areas shorter than the minimum lower it, and taller displays restore it");
        Check(MainWindow.FitAxis(-1200, 0, 1.5, -600, 1024, 460) == (-800, 800, 460) &&
            MainWindow.FitAxis(0, 1920, 1.25, 1250, 576, 460) == (960, 576, 460),
            "The saved width and horizontal position fit a different monitor's work area");
        var cpu = new CpuIdentity("GenuineIntel", 6, 94, 3, "Intel Core i7-6700HQ");
        var adapter = new IntelStub();
        var w = new MainWindow(new Preferences { Theme = "Dark" }, false, cpu, adapter);
        try
        {
            w.RefreshAsync().GetAwaiter().GetResult();
            Draw(w, "home-ready-compact", width: 460);
            Check(w.Width == 460 && w.MinWidth == 460 && w.Height == 680 && w.MinHeight == 560 &&
                w.ResizeMode == ResizeMode.CanResize && w.Home.ScrollableHeight == 0 &&
                w.Footer.Visibility == Visibility.Visible && w.DiscardButton.Visibility == Visibility.Collapsed &&
                w.FieldDivider.Visibility == Visibility.Visible, "Linked Intel opens compactly with only Apply in the footer");
            Check(w.SensorLabel.Text == "Now" && w.Temperature.Text == "62 °C" &&
                w.LiveTemperature.ToolTip is "Tctl" &&
                System.Windows.Automation.AutomationProperties.GetName(w.Temperature).Contains("Tctl"),
                "The simulator's live sensor has a tooltip and accessible source separate from the limit");
            w.VoltageRow.Number.Text = "-50";
            w.ThermalRow.Number.Text = "85";
            Click(w.ApplyButton);
            Draw(w, "home-applied-compact", width: 460);
            double footer = w.Footer.TranslatePoint(new Point(), w.Surface).Y;
            Check(ShowsBadge(w.VoltageRow, "Verified") && ShowsBadge(w.ThermalRow, "Verified") &&
                w.DiscardButton.Visibility == Visibility.Collapsed, "Applied values do not need Discard");
            w.ThermalRow.Number.Text = "80";
            Draw(w, "home-edit-compact", width: 460);
            Check(w.ThermalRow.CurrentText.Text == "Current limit 85 °C" && ShowsBadge(w.VoltageRow, "Verified") &&
                w.DiscardButton.Visibility == Visibility.Visible && w.Status.Text == "1 change" &&
                w.Home.ScrollableHeight == 0 && w.Footer.TranslatePoint(new Point(), w.Surface).Y == footer,
                "A pending limit keeps the voltage badge and stable footer");
            w.ThermalRow.Number.Text = "120";
            Check(w.DiscardButton.IsEnabled && !w.ApplyButton.IsEnabled && w.Status.Text == "Check your values",
                "Invalid edits can still be discarded");
            Click(w.DiscardButton);
            Check(w.ThermalRow.Number.Text == "85" && w.DiscardButton.Visibility == Visibility.Collapsed &&
                ShowsBadge(w.ThermalRow, "Verified") && adapter.Count == 2, "Discard restores the applied limit locally");
            w.VoltageRow.LinkSwitch.IsChecked = false;
            Draw(w, "home-split-compact", width: 460);
            Check(w.Height == 680 && w.Home.ScrollableHeight == 0 && w.CachePanel.Visibility == Visibility.Visible,
                "Unlinking shows Cache without growing the window");
            w.VoltageRow.LinkSwitch.IsChecked = true;
            Check(w.Height == 680, "Relinking keeps the same height");

            void CheckLastAction(Button action)
            {
                w.DetailScroll.ScrollToBottom();
                w.Surface.UpdateLayout();
                double y = action.TranslatePoint(new Point(), w.DetailScroll).Y;
                Check(w.DetailScroll.VerticalOffset > 0 && action.ActualHeight > 0 && y >= 0 &&
                    y + action.ActualHeight <= w.DetailScroll.ActualHeight + 1,
                    $"{action.Name} is reachable at minimum height");
            }

            foreach (int height in new[] { 680, 560, 845 })
            {
                w.Height = height;
                if (height == 560)
                {
                    Draw(w, "home-window-560", width: 460);
                    Check(w.Home.ScrollableHeight == 0 && w.Home.ScrollableWidth == 0 &&
                        w.Footer.Visibility == Visibility.Visible, "Linked Home fits at minimum height");
                }
                w.Navigate("Game overlay");
                Draw(w, $"overlay-window-{height}", width: 460);
                Check(w.Height == height && w.DetailScroll.ScrollableHeight > 0 && w.DetailScroll.ScrollableWidth == 0,
                    $"The overlay editor scrolls inside the {height} pixel window");
                if (height == 560) CheckLastAction(((OverlayEditor)w.EditorHost.Content).ResetDisplayButton);
                w.Navigate("Settings");
                Click(w.DetailsToggle);
                Draw(w, $"settings-window-{height}", width: 460);
                Check(w.Height == height && w.Footer.Visibility == Visibility.Collapsed &&
                    w.DeviceInfoFrame.Visibility == Visibility.Visible && w.DetailScroll.ScrollableWidth == 0 &&
                    (height > 680 || w.DetailScroll.ScrollableHeight > 0),
                    $"Settings and device details preserve the {height} pixel window");
                if (height == 560) CheckLastAction(w.ResetButton);
                Click(w.DetailsToggle);
                w.Navigate(null);
                w.VoltageRow.LinkSwitch.IsChecked = false;
                Check(w.Height == height && w.Footer.Visibility == Visibility.Visible && adapter.Count == 2,
                    $"Returning Home and splitting preserves the {height} pixel window");
                w.VoltageRow.LinkSwitch.IsChecked = true;
            }
        }
        finally { w.Close(); }

        const string reason = "This CPU has no supported tuning controls.";
        var monitor = new MainWindow(new Preferences(), false, cpu, new MonitorOnly(reason));
        try
        {
            monitor.RefreshAsync().GetAwaiter().GetResult();
            Draw(monitor, "monitoring-only-compact", width: 460);
            Check(monitor.DriverAdvice.Text == reason && monitor.DriverLink.Visibility == Visibility.Collapsed &&
                monitor.DriverHeading.Text == "CPU controls unavailable" && monitor.EditPanel.Visibility == Visibility.Collapsed &&
                monitor.Home.ScrollableHeight == 0, "One explanation for an unsupported CPU with a working driver");
        }
        finally { monitor.Close(); }
    }

    private static void DriverNotice()
    {
        Theme.Apply("Dark", "Ice Cool");
        var cpu = new CpuIdentity("GenuineIntel", 6, 0xBD, 1, "Intel Core Ultra 7 258V");
        var state = DriverState.Inactive;
        var window = new MainWindow(new Preferences { Theme = "Dark", ColorVibe = "Ice Cool" },
            false, cpu, new MonitorOnly(""), () => state);
        try
        {
            foreach (var driver in new[] { DriverState.Inactive, DriverState.Missing })
            {
                state = driver;
                window.RefreshAsync().GetAwaiter().GetResult();
                // Simulate unavailable Intel telemetry instead of the default AMD sample.
                window.Temperature.Text = "—";
                foreach (int width in new[] { 576, 460 })
                {
                    var name = driver == DriverState.Inactive ? "pawnio-inactive" : "pawnio-missing";
                    Draw(window, width == 460 ? name + "-compact" : name, width: width);
                    Check(window.MonitoringBar.Visibility == Visibility.Visible &&
                        window.EditPanel.Visibility == Visibility.Collapsed && window.Footer.Visibility == Visibility.Collapsed &&
                        window.ReapplyPanel.Visibility == Visibility.Collapsed && window.Home.ScrollableHeight == 0,
                        $"{name} at {width}: No empty controls, sign-in choices or footer");
                    var panel = window.DriverPanel;
                    var button = window.DriverRecheck;
                    var corner = button.TranslatePoint(new Point(), panel);
                    double inset = panel.Padding.Right + panel.BorderThickness.Right;
                    Check(button.ActualWidth > 0 && Math.Abs(corner.X + button.ActualWidth + inset - panel.ActualWidth) <= 1 &&
                        window.DriverLink.TranslatePoint(new Point(window.DriverLink.ActualWidth, 0), panel).X <= corner.X - 10,
                        $"{name} at {width}: Check again is right aligned beside the driver link");
                    foreach (var item in new FrameworkElement[] { window.DriverHeading, window.DriverAdvice })
                        if (item.Visibility == Visibility.Visible)
                            Check(item.TranslatePoint(new Point(0, item.ActualHeight), panel).Y <= corner.Y,
                                $"{name} at {width}: advice stays above recovery actions");
                }
            }
            Click(window.MonitoringOverlay);
            Check(window.EditorHost.Visibility == Visibility.Visible && window.OverlayMaster.IsChecked == false,
                "Monitoring only opens the overlay editor without enabling it");
            window.Navigate(null);
            Check(window.Footer.Visibility == Visibility.Collapsed && window.Height == 680,
                "Driver recovery keeps the same height after returning from the overlay");
        }
        finally { window.Close(); Theme.Apply("Dark"); }
    }

    private static void DriverAndAmd()
    {
        Check(PawnStatus.Detect(_ => 0, () => throw new Exception()) == DriverState.Ready, "Open device");
        Check(PawnStatus.Detect(path => path.StartsWith(@"\\.\") ? 0 : 2, () => false) == DriverState.Ready, "Legacy path");
        Check(PawnStatus.Detect(_ => 2, () => false) == DriverState.Missing, "No device or service");
        Check(PawnStatus.Detect(_ => 3, () => true) == DriverState.Inactive, "Installed without a device");
        Check(PawnStatus.Detect(_ => 5, () => false) == DriverState.Denied, "Device permission");
        Check(PawnStatus.Detect(_ => 32, () => true) == DriverState.Unavailable, "Device busy");
        Check(PawnStatus.Detect(_ => 2, () => throw new UnauthorizedAccessException()) == DriverState.Denied, "Registry permission");
        DriverState driver = DriverState.Missing;
        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX 16-Core Processor");
        var calls = new List<AmdCommand>();
        var fake = AmdAdapter.Simulate(cpu, c => { calls.Add(c); return 1; });
        var journal = SessionJournal.Simulated();
        var prefs = new Preferences { Theme = "Dark" };
        var w = new MainWindow(prefs, false, cpu, fake, () => driver, simulatedJournal: journal,
            simulatedDeviceDetails: () => driver == DriverState.Missing
                ? "PawnIO package unknown  ·  BIOS simulated\n" + SystemInfo.FormatSecurityStatus(0, [])
                : SampleDeviceDetails());
        foreach (var state in new[] { DriverState.Denied, DriverState.Inactive, DriverState.Unavailable, DriverState.Missing })
        {
            driver = state;
            w.RefreshAsync().GetAwaiter().GetResult();
            Draw(w, "pawnio");
            Check(w.DriverPanel.Visibility == Visibility.Visible && w.DriverHeading.Text == state.Describe(), "Driver state");
            Check((w.DriverLink.Visibility == Visibility.Visible) == (state is DriverState.Missing or DriverState.Inactive),
                "Home offers the PawnIO homepage for a missing or inactive driver");
            Check((w.MissingDriver.Visibility == Visibility.Visible) == (state == DriverState.Missing) &&
                w.DriverAdvice.Visibility == w.MissingDriver.Visibility, "Only missing PawnIO shows installation advice");
            Check(!w.ApplyButton.IsEnabled && w.VoltageRow.ValuePanel.Visibility == Visibility.Collapsed &&
                w.ThermalRow.ValuePanel.Visibility == Visibility.Collapsed, "Driver gate");
        }
        Check(PawnStatus.Homepage == "https://pawnio.eu/", "Only the official PawnIO homepage");
        w.Navigate("Settings");
        Draw(w, "settings-pawnio", width: 460);
        Check(w.MissingDriver.Visibility == Visibility.Visible && w.RetryCheck.Visibility == Visibility.Collapsed &&
            w.DeviceDetails.Visibility == Visibility.Visible, "The missing-driver panel supplies the only recheck button");
        w.Navigate(null);
        Click(w.OverlayButton);
        var editor = (OverlayEditor)w.EditorHost.Content;
        Draw(w, "overlay-off");
        Draw(w, "overlay-off-compact", width: 460);
        CheckOverlayDisabled(w, editor);
        Check(w.EditorHost.Visibility == Visibility.Visible && !prefs.Overlay.Enabled && prefs.Overlay.GlobalShortcuts,
            "Title button opens overlay settings without enabling it");
        Set(w.OverlayMaster, true);
        Draw(w, "overlay-enabled");
        Draw(w, "overlay-enabled-compact", width: 460);
        Check(w.EditorHost.IsEnabled && editor.OverlaySwitch.IsChecked == true &&
            prefs.Overlay is { Enabled: true, ShowOnStartup: false, GlobalShortcuts: true } && calls.Count == 0,
            "The master immediately shows the overlay without PawnIO");
        Set(editor.OverlaySwitch, false);
        Check(editor.OverlaySwitch.IsChecked == false && w.OverlayMaster.IsChecked == true &&
            prefs.Overlay.Enabled && prefs.Overlay.GlobalShortcuts, "Hiding the overlay does not disable it");
        Set(editor.OverlaySwitch, true);
        Set(editor.Enable, false);
        Set(editor.AtStartup, true);
        Set(w.OverlayMaster, false);
        Draw(w, "overlay-off-retained", width: 460);
        CheckOverlayDisabled(w, editor);
        Check(prefs.Overlay is { Enabled: false, ShowOnStartup: true, GlobalShortcuts: false } && calls.Count == 0,
            "Turning the overlay off retains the shortcut and startup choices");
        Click(w.OverlayButton);
        Check(w.Home.Visibility == Visibility.Visible && w.OverlayMaster.Visibility == Visibility.Collapsed,
            "Second click returns to CPU controls without the overlay master");
        driver = DriverState.Ready;
        w.RefreshAsync().GetAwaiter().GetResult();
        Draw(w, "home");
        Check(w.DriverPanel.Visibility == Visibility.Collapsed && w.DriverStatus.Text == driver.Describe(), "Recheck");
        Check(!w.ApplyButton.IsEnabled && !w.DiscardButton.IsEnabled && !w.ResetButton.IsEnabled,
            "No changes or saved settings by default");
        Check(w.VoltageRow.Track.Minimum == -50 && w.ThermalRow.Track.Maximum == 100, "Limits");
        Check(w.Temperature.Text.Contains("°C"), "Simulated telemetry");
        Check(w.ThermalRow.Number.Text == "" && !w.DiscardButton.IsEnabled, "AMD temperature starts blank");
        Check(w.VoltageRow.LinkSwitch.Visibility == Visibility.Collapsed && w.VoltageRow.ModeLabel.Text == "All cores",
            "AMD has a passive all-core label");
        w.VoltageRow.Track.Value = -1;
        Check(w.ApplyButton.IsEnabled && w.DiscardButton.IsEnabled, "A single slider move enables Apply");
        w.VoltageRow.Track.Value = 0;
        w.ApplyDraftAsync().GetAwaiter().GetResult();
        Check(calls.Count == 0 && !w.ApplyButton.IsEnabled && !w.DiscardButton.IsEnabled, "Reverted edit sends nothing");
        w.ThermalRow.Number.Text = "85";
        Check(w.ApplyButton.IsEnabled, "Typing a valid temperature enables Apply");
        w.ThermalRow.Number.Text = "";
        Check(!w.ApplyButton.IsEnabled && !w.DiscardButton.IsEnabled, "Clearing a first AMD target cancels the edit");
        w.VoltageRow.Number.Text = "-51";
        Check(!w.ApplyButton.IsEnabled && w.DiscardButton.IsEnabled, "Invalid offset");
        w.VoltageRow.Number.Text = "-12";
        w.ThermalRow.Track.Value = 85;
        Check(w.ApplyButton.IsEnabled && w.Status.Text.Contains("2") && !w.ResetButton.IsEnabled,
            "Two edits enable Apply but do not create saved settings");
        Draw(w, "preview");
        w.Navigate("Settings");
        Draw(w, "settings");
        Draw(w, "settings-compact", width: 460);
        Check(w.Home.Visibility == Visibility.Collapsed && w.SettingsPane.Visibility == Visibility.Visible &&
            !w.SettingsPane.IsAncestorOf(w.ReapplyPanel), "Settings keeps the startup preference separate from home reapply");
        Check(w.MissingDriver.Visibility == Visibility.Collapsed && w.DriverLink.Visibility == Visibility.Collapsed &&
            w.DeviceDetails.Visibility == Visibility.Visible && w.RetryCheck.Visibility == Visibility.Visible &&
            w.DeviceInfo.IsReadOnly && w.DeviceInfo.TextWrapping == TextWrapping.Wrap &&
            w.DeviceInfo.Text.Contains(w.CpuName.Text) && !w.DeviceInfo.Text.Contains("Last request"),
            "Settings shows selectable CPU details with no report for pending edits");
        Click(w.OverlayButton);
        CheckOverlayDisabled(w, editor);
        Set(w.OverlayMaster, true);
        Draw(w, "overlay-settings");
        Draw(w, "overlay-settings-compact", width: 460);
        Draw(w, "editor", 750);
        Check(editor.OverlaySwitch.IsChecked == true && editor.AtStartup.IsChecked == true &&
            editor.Enable.IsChecked == false &&
            prefs.Overlay is { Enabled: true, GlobalShortcuts: false, ShowOnStartup: true },
            "Reopening and enabling restores the startup and shortcut choices");
        w.Navigate(null);
        Check(calls.Count == 0 && w.ApplyButton.IsEnabled, "Navigation preserves pending changes without applying");
        Click(w.DiscardButton);
        Check(!w.ApplyButton.IsEnabled && w.VoltageRow.Track.Value == 0 && w.ThermalRow.Number.Text == "" &&
            !w.DiscardButton.IsEnabled, "Discard");
        w.VoltageRow.Track.Value = -12;
        w.ThermalRow.Number.Text = "85";
        w.ApplyDraftAsync().GetAwaiter().GetResult();
        Draw(w, "amd-result");
        Draw(w, "amd-result-compact", width: 460);
        Check(w.Home.ScrollableHeight == 0 && w.ThermalRow.NoteText.ActualHeight > 0,
            "Both unverified results fit at the minimum width and default height");
        Check(calls.Count == 3 && calls[0].Argument == 85 && calls[1].Argument == 85, "Both AMD temperature commands first");
        Check(ShowsBadge(w.VoltageRow, "Accepted") && ShowsBadge(w.ThermalRow, "Accepted") &&
            w.VoltageRow.NoteText.Text.Contains("Unverified") && w.ThermalRow.NoteText.Text.Contains("Unverified"),
            "Both AMD controls show firmware acceptance without claiming verification");
        Check(!w.ApplyButton.IsEnabled && w.ResetButton.IsEnabled, "AMD saved targets enable Reset");
        Check(w.VoltageRow.Number.Text == "-12" &&
            w.ThermalRow.Number.Text == "85" && !w.DiscardButton.IsEnabled &&
            ((DraftField)w.ThermalRow.DataContext).Note!.Contains("85 °C"),
            "Historical targets labelled separately from pending values");
        w.Navigate("Settings");
        Draw(w, "amd-diagnostics", 975);
        string diagnostic = SelectDetails(w);
        Check(diagnostic.Contains("Target 85 °C") && diagnostic.Contains("Core -12 steps") &&
            diagnostic.Contains("All-core curve · Accepted (unverified)") && diagnostic.Contains("payload 0xFFFF4") &&
            calls.Count == 3, "Settings includes AMD firmware replies without resending the request");
        w.Navigate(null);
        w.ThermalRow.Number.Text = "82";
        w.ApplyDraftAsync().GetAwaiter().GetResult();
        Check(calls.Count == 5 && w.ResetButton.IsEnabled && journal.SavedFor(cpu) == new TuneRequest(82, -12),
            "Temperature-only apply preserves the saved curve");
        w.Close();
        fake = AmdAdapter.Simulate(cpu, c => { calls.Add(c); return 1; });
        w = new MainWindow(new Preferences(), false, cpu, fake, simulatedJournal: journal);
        w.RefreshAsync().GetAwaiter().GetResult();
        Draw(w, "history");
        Check(w.VoltageRow.ResultBadge.Visibility == Visibility.Collapsed &&
            w.ThermalRow.ResultBadge.Visibility == Visibility.Collapsed &&
            w.ResetButton.IsEnabled &&
            w.ApplyButton.IsEnabled && w.ApplyButton.Content.Equals("Apply saved") && calls.Count == 5,
            "Reopen retains AMD recovery without replaying settings or showing old result badges");
        w.VoltageRow.Number.Text = "0";
        Check(w.ApplyButton.IsEnabled && w.ApplyButton.Content.Equals("Apply") && calls.Count == 5,
            "Entering a zero curve creates a pending change without sending it");
        Click(w.ApplyButton);
        Check(calls.Count == 6 && calls.Last().Argument == 0 && w.ResetButton.IsEnabled &&
            journal.LastFor(cpu) == new TuneRequest(82, 0), "Manual zero preserves temperature history");
        w.Close();
    }

    private static void AmdTemperatureOnly()
    {
        var cpu = new CpuIdentity("AuthenticAMD", 26, 96, 0, "AMD Ryzen AI 7 450 w/ Radeon 860M");
        var target = new TuneRequest(82);
        AmdCommand[] thermal = [new("MP1", 0x19, 82), new("MP1", 0x63, 82)];
        var calls = new List<AmdCommand>();
        string boot = Guid.NewGuid().ToString("N");
        var journal = new SessionJournal(null, () => boot, () => "tester");
        var evidence = "logon A";
        int prompts = 0;
        var services = new SignInServices(() => evidence, () => true, () => new("bios", "windows", "package"),
            (summary, _, unverified) =>
            {
                prompts++;
                Check(unverified && summary == "82 °C", "Ryzen AI countdown identifies the unverified limit alone");
                return Task.FromResult(true);
            });
        MainWindow Open(bool startup)
        {
            var adapter = AmdAdapter.Simulate(cpu, command => { calls.Add(command); return 1; });
            var window = new MainWindow(new Preferences(), startup, cpu, adapter,
                simulatedJournal: journal, simulatedSignIn: services);
            window.SignIn.IsChecked = true;
            window.RefreshAsync().GetAwaiter().GetResult();
            return window;
        }

        var w = Open(false);
        Draw(w, "ryzen-ai-450", width: 460);
        Check(w.CpuName.Text == "AMD Ryzen AI 7 450" && (string)w.CpuName.ToolTip == cpu.Name,
            "Keep the model visible and the complete CPU identity in the tooltip");
        Check(w.ThermalRow.ValuePanel.Visibility == Visibility.Visible && w.ThermalRow.Track.Minimum == 60 &&
            w.ThermalRow.Track.Maximum == 100 && w.ThermalRow.Number.Text == "" && calls.Count == 0,
            "Ryzen AI exposes a blank 60–100 °C target without sending any command");
        Check(w.VoltageRow.ValuePanel.Visibility == Visibility.Collapsed &&
            ((DraftField)w.VoltageRow.DataContext) is { Range.Available: false, HasNote: true } &&
            w.CachePanel.Visibility == Visibility.Collapsed && !((DraftField)w.CacheRow.DataContext).Range.Available,
            "Ryzen AI explains unavailable Curve Optimizer and offers no cache control");
        w.ThermalRow.Number.Text = "82";
        Check(w.ApplyButton.IsEnabled, "Ryzen AI temperature can be applied independently");
        Click(w.ApplyButton);
        Check(calls.SequenceEqual(thermal) && journal.SavedFor(cpu) == target && journal.ApprovedFor(cpu) == null &&
            w.ResetButton.IsEnabled, "Both thermal commands were accepted without a curve or auto-approval");
        EnableReapply(w);
        Check(w.ReapplyTemperature.IsEnabled && !w.ReapplyVoltage.IsEnabled, "Only Ryzen AI temperature is eligible");
        Set(w.ReapplyTemperature, true);
        Check(journal.ApprovedFor(cpu)?.Targets == target && calls.SequenceEqual(thermal), "Approval alone sends nothing");
        w.Close();

        calls.Clear();
        w = Open(false);
        Draw(w, "ryzen-ai-450-reopened", width: 460);
        Check(w.ApplyButton.IsEnabled && w.ApplyButton.Content.Equals("Apply 82 °C") &&
            w.ReapplySwitch.IsChecked == true && !w.ReapplyVoltage.IsEnabled &&
            w.ReapplyTemperature.IsChecked == true && calls.Count == 0,
            "Reopening an AMD temperature-only system offers the target without sending it");
        Click(w.ApplyButton);
        Check(calls.SequenceEqual(thermal) && !w.ApplyButton.IsEnabled && prompts == 0 &&
            journal.ApprovedFor(cpu)?.Targets == target && w.ReapplyTemperature.IsChecked == true,
            "Replaying an identical approved temperature on the same boot preserves sign-in approval");
        w.Close();

        calls.Clear();
        boot = Guid.NewGuid().ToString("N");
        evidence = "logon B";
        w = Open(true);
        Draw(w, "ryzen-ai-450-saved", width: 460);
        Check(w.ThermalRow.Number.Text == "82" && calls.Count == 0, "Ryzen AI remembers the target before sign-in replay");
        w.RunSignInAsync().GetAwaiter().GetResult();
        Check(prompts == 1 && calls.SequenceEqual(thermal) && journal.LastFor(cpu) == target &&
            journal.ApprovedFor(cpu)?.Targets == target, "Ryzen AI sign-in reapplies only Tctl and cHTC");
        w.Close();
    }

    private static void InterruptedRequests()
    {
        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX 16-Core Processor");
        foreach (var reply in new uint[] { 0xFF, 0 })
        {
            int calls = 0;
            using var fake = AmdAdapter.Simulate(cpu, _ => ++calls == 2 ? reply : 1u);
            var w = new MainWindow(new Preferences { Theme = "Dark" }, false, cpu, fake);
            w.RefreshAsync().GetAwaiter().GetResult();
            Draw(w, "home");
            w.VoltageRow.Number.Text = "-10";
            w.ThermalRow.Number.Text = "85";
            w.ApplyDraftAsync().GetAwaiter().GetResult();
            Draw(w, reply == 0 ? "amd-unknown" : "amd-partial", 720, 460);
            Check(calls == (reply == 0 ? 2 : 3) && w.ResetButton.IsEnabled == (reply != 0), "A definite temperature rejection allows independent voltage");
            Check(ShowsBadge(w.VoltageRow, reply == 0 ? "Skipped" : "Accepted") && ShowsBadge(w.ThermalRow, reply == 0 ? "Unknown" : "Failed") &&
                w.ThermalRow.NoteText.Text.Contains("part", StringComparison.OrdinalIgnoreCase),
                "AMD voltage proceeds only after a definite temperature result");
            if (reply == 0)
                Check(w.DriverAdvice.Visibility == Visibility.Visible && w.DriverAdvice.Text.Contains("Restart Windows") &&
                    !w.ThermalRow.NoteText.Text.Contains("Restart Windows") &&
                    !w.VoltageRow.NoteText.Text.Contains("Restart Windows") &&
                    w.ThermalRow.NoteText.Text.Contains("Invalid firmware response"),
                    "Explain the restart once while retaining the specific AMD firmware failure");
            w.RefreshAsync().GetAwaiter().GetResult();
            Check((w.ThermalRow.ValuePanel.Visibility == Visibility.Visible) == (reply != 0), "Recheck keeps unknown write blocked");
            if (reply != 0) Check(w.ThermalRow.NoteText.Text.Contains("part", StringComparison.OrdinalIgnoreCase) &&
                w.ThermalRow.Number.Text == "", "Partially accepted temperature has no claimed target");
            w.Close();
        }
    }

    // Real WPF bindings, draft, session, journal and Intel adapter. The i7-6700HQ
    // register transport lives entirely in memory. Start with a nonzero Cache.
    private static void SkylakeCore()
    {
        var cpu = new CpuIdentity("GenuineIntel", 6, 0x5E, 3, "Intel Core i7-6700HQ");
        const uint cache = 0xF9A05678; // -50 mV, with unrelated payload bits
        uint core = 0xF9A01234, reply = 0;
        var writes = new List<ulong>();
        bool ignore = false;
        ulong Read(uint address) => address switch
        {
            0x150 => reply, 0xCE => 1UL << 30, 0x1A2 => 100UL << 16,
            _ => throw new InvalidOperationException($"Unexpected register {address:X}")
        };
        void Write(uint address, ulong value)
        {
            if (address != 0x150) throw new InvalidOperationException($"Unexpected write {address:X}");
            switch (value >> 32)
            {
                case 0x80000010: reply = core; break;
                case 0x80000210: reply = cache; break;
                case 0x80000011:
                    writes.Add(value);
                    if (!ignore) core = (uint)value;
                    reply = 0;
                    break;
                default: throw new InvalidOperationException($"Unexpected mailbox command {value:X}");
            }
        }
        var journal = SessionJournal.Simulated();
        var w = new MainWindow(new Preferences { Theme = "Light" }, false, cpu,
            new IntelAdapter(cpu, Read, Write), simulatedJournal: journal);
        w.RefreshAsync().GetAwaiter().GetResult();
        Draw(w, "skylake-linked");
        var link = w.VoltageRow.LinkSwitch;
        Check(link.IsChecked == true && w.VoltageRow.Number.Text == "-50", "6700HQ equal live offsets");
        link.IsChecked = false;
        Draw(w, "skylake-split", 825);
        Check(w.CacheRow.Number.Text == "-50" && !w.ApplyButton.IsEnabled, "Unlink alone makes no edits");
        w.VoltageRow.Track.SetCurrentValue(Slider.ValueProperty, -40d);
        Check(w.VoltageRow.Number.Text == "-40" && w.CacheRow.Number.Text == "-50" &&
            w.ApplyButton.IsEnabled && w.Status.Text == "1 change", "6700HQ Core slider edits only Core");
        Click(w.ApplyButton);
        Check(writes.SequenceEqual([0x80000011FAE01234UL]) && journal.LastFor(cpu) == new TuneRequest(Core: -40),
            "6700HQ writes Core alone and preserves the payload");
        Check(link.IsChecked == false && w.VoltageRow.Track.Value == -40 && w.CacheRow.Track.Value == -50 &&
            !w.ApplyButton.IsEnabled && ShowsBadge(w.VoltageRow, "Verified") &&
            w.CacheRow.ResultBadge.Visibility == Visibility.Collapsed,
            "6700HQ readback stays split and the cache stays untouched");
        w.VoltageRow.Number.SetCurrentValue(TextBox.TextProperty, "-150");
        Check(w.VoltageRow.Track.Value == -150 && w.CacheRow.Number.Text == "-50" && w.ApplyButton.IsEnabled,
            "6700HQ typed Core value updates the slider");
        Click(w.ApplyButton);
        Check(writes.SequenceEqual([0x80000011FAE01234UL, 0x80000011ECC01234UL]) &&
            journal.SavedFor(cpu) == new TuneRequest(Core: -150) && w.CacheRow.Track.Value == -50 &&
            ((DraftField)w.VoltageRow.DataContext).Range.Current == -150 && ((DraftField)w.CacheRow.DataContext).Range.Current == -50,
            "6700HQ typed offset reaches only Core");
        Draw(w, "skylake-core", 825);
        ignore = true;
        w.VoltageRow.Number.SetCurrentValue(TextBox.TextProperty, "-35");
        Click(w.ApplyButton);
        Check(writes.Count == 3 && journal.SavedFor(cpu) == new TuneRequest(Core: -150) &&
            ShowsBadge(w.VoltageRow, "Failed") && w.CacheRow.ResultBadge.Visibility == Visibility.Collapsed &&
            w.VoltageRow.Track.Value == -150 && w.CacheRow.Track.Value == -50, "Ignored Core write is visible and never saved");
        w.Close();
    }

    // GS65 symptom: the thermal target sticks, but a successful mailbox
    // response leaves the Core offset at zero. No real registers are used.
    private static void CoffeeLakeVoltageFailure()
    {
        var cpu = new CpuIdentity("GenuineIntel", 6, 0x9E, 10, "Intel Core i7-8750H");
        var journal = SessionJournal.Simulated();
        ulong target = 100UL << 16;
        var writes = new List<string>();
        var adapter = new IntelAdapter(cpu, reg => reg switch
        {
            0x150 => 0, 0xCE => 1UL << 30, 0x1A2 => target,
            _ => throw new InvalidOperationException()
        }, (reg, value) =>
        {
            if (reg == 0x1A2) { target = value; writes.Add("Temperature"); }
            else if (reg == 0x150 && value >> 32 == 0x80000011) writes.Add("Core");
            else if (reg != 0x150 || (byte)(value >> 32) != 0x10) throw new InvalidOperationException();
        });
        int detailReads = 0;
        var w = new MainWindow(new Preferences { Theme = "Light" }, false, cpu, adapter, simulatedJournal: journal,
            simulatedDeviceDetails: () =>
            {
                detailReads++;
                return "PawnIO package 2.1.0  ·  BIOS simulated\n" + SystemInfo.FormatSecurityStatus(2, detailReads == 1 ? [1] : [2]);
            });
        w.RefreshAsync().GetAwaiter().GetResult();
        Draw(w, "coffee-lake");
        w.VoltageRow.Number.Text = "-20";
        w.ThermalRow.Number.Text = "85";
        Click(w.ApplyButton);
        Draw(w, "coffee-lake-readback", width: 460);
        string note = w.VoltageRow.NoteText.Text;
        Check(writes.SequenceEqual(["Temperature", "Core"]) && w.CachePanel.Visibility == Visibility.Collapsed &&
            ShowsBadge(w.ThermalRow, "Verified") && ShowsBadge(w.VoltageRow, "Failed") &&
            note.Contains("Cache skipped", StringComparison.OrdinalIgnoreCase),
            "Ignored Core stops linked Cache without retrying");
        Check(note.Contains("−20 mV") && note.Contains("Still at 0 mV") &&
            !note.Contains("locked", StringComparison.OrdinalIgnoreCase),
            "Voltage failure reports the actual offset without assuming a lock");
        Check(journal.SavedFor(cpu) == new TuneRequest(85) && w.ThermalRow.Number.Text == "85" &&
            w.VoltageRow.Number.Text == "0" && journal.ApprovedFor(cpu) == null && w.ResetButton.IsEnabled,
            "Retain the temperature without saving or approving a failed offset");
        w.VoltageRow.LinkSwitch.IsChecked = false;
        Draw(w, "coffee-lake-split", 855, 460);
        Check(w.CachePanel.Visibility == Visibility.Visible && ShowsBadge(w.VoltageRow, "Failed") &&
            ShowsBadge(w.CacheRow, "Skipped") && ShowsBadge(w.ThermalRow, "Verified") && writes.Count == 2,
            "Splitting a linked failure shows individual Core and Cache outcomes without writing");
        w.VoltageRow.LinkSwitch.IsChecked = true;
        w.Surface.UpdateLayout();
        Check(w.CachePanel.Visibility == Visibility.Collapsed && ShowsBadge(w.VoltageRow, "Failed") &&
            w.VoltageRow.NoteText.Text == note && !w.DiscardButton.IsEnabled && writes.Count == 2,
            "Relinking restores the combined failure and leaves the CPU untouched");
        Check(detailReads == 0, "Home does not request Windows security details");
        w.Navigate("Settings");
        Draw(w, "coffee-lake-diagnostics", 980);
        string diagnostic = SelectDetails(w);
        Check(diagnostic.Contains("Target 85 °C") && diagnostic.Contains("Temperature · Verified") &&
            diagnostic.Contains("Core · Failed") && diagnostic.Contains("Cache · Skipped") &&
            diagnostic.Contains("Core mailbox · before 0x00000000") && diagnostic.Contains("read back 0x00000000"),
            "The same selection includes the successful limit and linked voltage failure with its raw reply");
        Check(detailReads == 1 && w.DeviceDetails.Visibility == Visibility.Visible &&
            w.DeviceInfo.ActualHeight > w.DeviceInfo.FontSize * 2 && w.DeviceInfo.TextWrapping == TextWrapping.Wrap &&
            w.DeviceInfo.IsReadOnly && w.DeviceInfo.Text.Contains(cpu.Name) &&
            w.DeviceInfo.Text.Contains("PawnIO package 2.1.0") && w.DeviceInfo.Text.Contains("Credential Guard") &&
            writes.Count == 2, "Opening Settings shows wrapped security details without retrying the failed voltage request");
        Click(w.RetryCheck);
        Check(detailReads == 2 && w.DeviceInfo.Text.Contains("Memory integrity on") &&
            !w.DeviceInfo.Text.Contains("Credential Guard") && w.DeviceInfo.Text.Contains("Core · Failed") && writes.Count == 2,
            "Check again updates device details without changing the CPU settings");
        w.Close();
    }

    private static void SavedThermalAfterVoltageFailure()
    {
        Theme.Apply("Dark", "Frost Nova");
        var cpu = new CpuIdentity("GenuineIntel", 6, 0x9E, 10, "Intel Core i7-8750H");
        var journal = SessionJournal.Simulated();
        journal.Begin(cpu, new(80));
        journal.Complete(false, [new("Temperature", Outcome.Verified, "80 °C")]);
        var hardware = new List<string>();
        ulong thermal = (100UL << 16) | (5UL << 24); // Firmware now reports a 95 °C target.
        var adapter = new IntelAdapter(cpu, reg => reg switch
        {
            0x150 => 0x000185DD, 0xCE => 1UL << 30, 0x1A2 => thermal, _ => throw new InvalidOperationException()
        }, (reg, value) =>
        {
            if (reg == 0x1A2) { thermal = value; hardware.Add("Temperature"); }
            else if (reg == 0x150 && value == 0x80000011F34185DDUL) hardware.Add("Core");
            else if (reg != 0x150 || (byte)(value >> 32) != 0x10) throw new InvalidOperationException();
        });
        var services = new SignInServices(() => "logon", () => true,
            () => new("E16Q4IMS.118", "windows", "2.2.0.0"), (_, _, _) => throw new InvalidOperationException());
        var w = new MainWindow(new Preferences { Theme = "Dark", ColorVibe = "Frost Nova" }, false, cpu,
            adapter, simulatedJournal: journal, simulatedSignIn: services,
            simulatedDeviceDetails: () => "PawnIO package 2.2.0.0  ·  BIOS E16Q4IMS.118\n" + SystemInfo.FormatSecurityStatus(2, [0]));
        w.SignIn.IsChecked = true;
        w.RefreshAsync().GetAwaiter().GetResult();
        Draw(w, "gs65-before");
        w.VoltageRow.Number.Text = "-100";
        Check(w.ApplyButton.Content.Equals("Apply") && w.Status.Text == "1 change",
            "A voltage edit does not queue a remembered thermal limit");
        Click(w.ApplyButton);
        Draw(w, "gs65-saved-limit", 710);
        Check(hardware.SequenceEqual(["Core"]) && !w.DiscardButton.IsEnabled &&
            w.ThermalRow.Number.Text == "80" && w.ApplyButton.Content.Equals("Apply 80 °C") &&
            w.ApplyButton.IsEnabled && w.Status.Text.Contains("95 °C"),
            "A failed voltage request leaves an explicit temperature-only action for the saved 80 °C");
        EnableReapply(w);
        Check(w.ReapplyTemperature.IsEnabled && !w.ReapplyVoltage.IsEnabled,
            "A failed voltage request cannot remove the previously verified limit");
        w.Navigate("Settings");
        Draw(w, "gs65-queries-compact", width: 460);
        string diagnostic = SelectDetails(w);
        Check(diagnostic.Contains("Core -100 mV") && diagnostic.Contains("Core · Failed") &&
            diagnostic.Contains("before 0x000185DD · requested 0xF34185DD · read back 0x000185DD") &&
            !diagnostic.Contains("Target 80 °C"), "The failed request shows its raw reply and excludes the saved temperature");
        Draw(w, "gs65-queries", 1040, 460);
        Check(w.DeviceDetails.Visibility == Visibility.Visible && w.DeviceInfo.IsReadOnly &&
            w.DeviceInfo.Text.Contains("BIOS E16Q4IMS.118") && w.DeviceInfo.Text.Contains("Memory integrity off") &&
            w.DeviceInfo.Text.Contains("Core   0x00000000000185DD → 0x00000000000185DD") &&
            w.DeviceInfo.Text.Contains("Cache   0x00000000000185DD → 0x00000000000185DD") &&
            hardware.Count == 1, "Opening Settings shows the BIOS, security and existing query samples without tuning");
        w.Navigate(null);
        w.VoltageRow.Number.Text = "5";
        Check(!w.ApplyButton.IsEnabled, "An invalid edit prevents applying the saved limit");
        Click(w.DiscardButton);
        Draw(w, "gs65-compact", 695, 460);
        Click(w.ApplyButton);
        Check(hardware.SequenceEqual(["Core", "Temperature"]) && thermal == ((100UL << 16) | (20UL << 24)) &&
            !w.ApplyButton.IsEnabled && journal.SavedFor(cpu) == new TuneRequest(80) &&
            journal.ApprovedFor(cpu) == null, "Confirm 80 alone, without retrying Core, writing Cache or auto-approving");
        EnableReapply(w);
        Check(w.ReapplyTemperature.IsEnabled && !w.ReapplyVoltage.IsEnabled &&
            w.ReapplyTemperature.IsChecked == false, "Successful temperature-only apply restores just its opt-in");
        w.VoltageRow.Number.Text = "-100";
        Click(w.ApplyButton);
        Check(hardware.SequenceEqual(["Core", "Temperature", "Core"]) && !w.ApplyButton.IsEnabled,
            "A later voltage failure does not force the user to confirm an unchanged temperature");
        EnableReapply(w);
        Check(!w.ApplyButton.IsEnabled && hardware.Count == 3 && w.ReapplyTemperature.IsEnabled,
            "An already matching limit is verified without another hardware change");
        Set(w.ReapplyTemperature, true);
        Check(journal.ApprovedFor(cpu)?.Targets == new TuneRequest(80) && hardware.Count == 3,
            "Sign-in opt-in excludes failed Core and skipped Cache");
        w.Close();
        Theme.Apply("Light");
    }

    private static void ManualSavedValues()
    {
        var caps = new Capabilities("Intel", new(-250, 0, -80) { ExactOffset = true },
            new(-250, 0, 0), new(40, 100, 82));
        var split = new Draft(caps, true, saved: new(82, -80, -60));
        Check(split.SavedRequest(false) == new TuneRequest(Cache: -60),
            "A matching Core is left untouched when only Cache differs");
        split.Split = false;
        Check(split.SavedRequest(false) == null, "Relinking cannot send a different hidden Cache offset");
        var cacheOnly = new Draft(caps with { Core = ControlRange.Disabled("locked") }, true, saved: new(82, -80, -60));
        Check(cacheOnly.SavedRequest(false) == new TuneRequest(Cache: -60),
            "A disabled Core cannot prevent or join a saved Cache request");
        var zero = new Draft(caps, true, saved: new(81, 0));
        Check(zero.SavedRequest(false) == new TuneRequest(81),
            "A past manual zero cannot overwrite a BIOS offset alongside temperature");

        foreach (bool intel in new[] { true, false })
        {
            var cpu = intel ? new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H")
                : new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX 16-Core Processor");
            string boot = Guid.NewGuid().ToString("N");
            var journal = new SessionJournal(null, () => boot, () => "tester");
            var calls = new List<AmdCommand>();
            var adapter = new IntelStub();
            MainWindow Open()
            {
                var window = new MainWindow(new Preferences(), false, cpu,
                    intel ? adapter : AmdAdapter.Simulate(cpu, command => { calls.Add(command); return 1; }),
                    simulatedJournal: journal);
                window.RefreshAsync().GetAwaiter().GetResult();
                return window;
            }

            var w = Open();
            Draw(w, intel ? "intel-before-save" : "amd-before-save", width: 460);
            w.VoltageRow.Number.Text = "-10";
            w.ThermalRow.Number.Text = "82";
            Click(w.ApplyButton);
            var saved = new TuneRequest(82, -10, intel ? -10 : null);
            Check(journal.SavedFor(cpu) == saved && !w.ApplyButton.IsEnabled,
                $"Successful apply should have no pending action ({cpu.Name}, saved {journal.SavedFor(cpu)}, status {w.Status.Text})");
            if (intel)
            {
                Draw(w, "linked-success", width: 460);
                Check(w.VoltageRow.NoteText.Visibility == Visibility.Collapsed &&
                    w.ThermalRow.NoteText.Visibility == Visibility.Collapsed &&
                    w.VoltageRow.ResultBadge.ToolTip.ToString()!.Contains("Cache"),
                    "Confirmed values are not repeated in notes and linked details cover both domains");
                Check(w.VoltageRow.LinkSwitch.IsChecked == true && w.CachePanel.Visibility == Visibility.Collapsed &&
                    ShowsBadge(w.VoltageRow, "Verified") && ShowsBadge(w.ThermalRow, "Verified") &&
                    w.ResetButton.IsEnabled, "Linked success shows both outcomes and enables Reset");
                w.VoltageRow.Number.SetCurrentValue(TextBox.TextProperty, "-15");
                w.Surface.UpdateLayout();
                Check(w.VoltageRow.ResultBadge.Visibility == Visibility.Collapsed && ShowsBadge(w.ThermalRow, "Verified"),
                    "Editing a linked voltage hides only its own previous verification");
                Click(w.DiscardButton);
                w.Surface.UpdateLayout();
                Check(w.VoltageRow.Number.Text == "-10" && ShowsBadge(w.VoltageRow, "Verified") &&
                    ShowsBadge(w.ThermalRow, "Verified") && adapter.Count == 2,
                    "Discard restores the linked result without writing again");
                w.ThermalRow.Number.SetCurrentValue(TextBox.TextProperty, "83");
                w.Surface.UpdateLayout();
                Check(w.ThermalRow.ResultBadge.Visibility == Visibility.Collapsed && ShowsBadge(w.VoltageRow, "Verified"),
                    "Editing temperature leaves the linked voltage result visible");
                Click(w.DiscardButton);
                w.Surface.UpdateLayout();
                Check(w.ThermalRow.Number.Text == "82" && ShowsBadge(w.ThermalRow, "Verified") &&
                    ShowsBadge(w.VoltageRow, "Verified") && !w.ApplyButton.IsEnabled && adapter.Count == 2,
                    "Discard restores the temperature result without a pending edit");
            }
            var original = calls.ToArray();
            w.Close();

            if (!intel)
            {
                calls.Clear();
                w = Open();
                Draw(w, "amd-reopen", width: 460);
                Check(w.ApplyButton.IsEnabled && w.ApplyButton.Content.Equals("Apply saved") &&
                    w.ResetButton.IsEnabled && calls.Count == 0,
                    "A fresh Mini process offers saved AMD values even with an unchanged boot marker");
                Click(w.ApplyButton);
                w.RefreshAsync().GetAwaiter().GetResult();
                Check(calls.SequenceEqual(original) && !w.ApplyButton.IsEnabled,
                    "After manual replay, rechecking in the same process does not offer a duplicate");
                w.Close();
            }

            boot = Guid.NewGuid().ToString("N");
            adapter = new IntelStub();
            calls.Clear();
            w = Open();
            Draw(w, intel ? "intel-saved" : "amd-saved", width: 460);
            Check(w.ApplyButton.IsEnabled && w.ApplyButton.Content.Equals("Apply saved") &&
                w.Status.Text.Contains("Voltage") && w.Status.Text.Contains("82 °C") &&
                !w.DiscardButton.IsEnabled && w.ResetButton.IsEnabled && calls.Count == 0 && adapter.Count == 0,
                "Saved values after restart are an explicit action, not pending edits");
            if (!intel)
            {
                w.HandlePowerChangeAsync(PowerModes.Suspend).GetAwaiter().GetResult();
                w.HandlePowerChangeAsync(PowerModes.Resume).GetAwaiter().GetResult();
                Check(w.StartupNotice.Visibility == Visibility.Collapsed && w.ApplyButton.IsEnabled &&
                    w.ResetButton.IsEnabled && calls.Count == 0,
                    "A wake without a prior AMD dispatch does not warn about a lost setting");
            }
            Click(w.ApplyButton);
            Check(!w.ApplyButton.IsEnabled && journal.LastFor(cpu) == saved &&
                (intel ? adapter.Count == 2 && adapter.Last == saved : calls.SequenceEqual(original)),
                "One manual click after restart restores the exact saved domains");

            w.HandlePowerChangeAsync(PowerModes.Suspend).GetAwaiter().GetResult();
            w.HandlePowerChangeAsync(PowerModes.Resume).GetAwaiter().GetResult();
            Check(w.ApplyButton.IsEnabled && w.ApplyButton.Content.Equals("Apply saved") &&
                w.StartupNotice.Visibility == Visibility.Visible &&
                w.ResetButton.IsEnabled &&
                (intel ? adapter.Count == 2 : calls.SequenceEqual(original) &&
                    ((DraftField)w.VoltageRow.DataContext).Note!.Contains("unknown")),
                "Resume reports a lost or uncertain target without reapplying");
            w.ThermalRow.Number.Text = "120";
            w.ApplyDraftAsync().GetAwaiter().GetResult();
            Check(!w.ApplyButton.IsEnabled && (intel ? adapter.Count == 2 : calls.SequenceEqual(original)),
                "Invalid edits never fall back to saved values");
            w.ThermalRow.Number.Text = "83";
            Check(w.ApplyButton.Content.Equals("Apply") && w.Status.Text == "1 change",
                "A pending temperature edit takes priority over both saved targets");
            Click(w.ApplyButton);
            Check((intel ? adapter.Count == 3 && adapter.LastRequest == new TuneRequest(83) :
                calls.Count == 5 && calls.Skip(3).All(c => c.Argument == 83)) &&
                w.ApplyButton.Content.Equals("Apply saved") && !w.Status.Text.Contains("°C"),
                "Temperature alone is sent and the saved voltage remains available separately");
            Click(w.ApplyButton);
            Check(intel ? adapter.Count == 4 && adapter.LastRequest == new TuneRequest(Core: -10, Cache: -10) :
                calls.Count == 6 && calls[^1] == original[^1] && !w.ApplyButton.IsEnabled,
                "Reapplying voltage leaves the newly confirmed temperature alone");
            w.Close();
        }
    }

    private static void AmdSavedSelection()
    {
        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX 16-Core Processor");
        string boot = Guid.NewGuid().ToString("N");
        var journal = new SessionJournal(null, () => boot, () => "tester");
        var saved = new TuneRequest(83, -8);
        journal.Begin(cpu, saved);
        journal.Complete(false, [new("Tctl", Outcome.Accepted, "83"), new("cHTC", Outcome.Accepted, "83"),
            new("Curve", Outcome.Accepted, "-8", VoltageDomain.Core)]);
        boot = Guid.NewGuid().ToString("N");
        var services = new SignInServices(() => "logon", () => true,
            () => new("bios", "windows", "package"), (_, _, _) => throw new InvalidOperationException());
        var calls = new List<AmdCommand>();
        var adapter = AmdAdapter.Simulate(cpu, command => { calls.Add(command); return 1; });
        var overlay = new OverlayOptions { ShowOnStartup = true, GlobalShortcuts = false, OpacityPercent = 75 };
        var prefs = new Preferences { StartInTray = true, Theme = "Dark", ColorVibe = "Frost Nova", Overlay = overlay };
        var w = new MainWindow(prefs, false, cpu, adapter,
            simulatedJournal: journal, simulatedSignIn: services);
        w.SignIn.IsChecked = true;
        w.RefreshAsync().GetAwaiter().GetResult();
        Draw(w, "amd-saved-selection", 725, 460);
        Check(w.VoltageRow.Number.Text == "-8" && w.ThermalRow.Number.Text == "83" &&
            w.ApplyButton.IsEnabled && calls.Count == 0, "A new boot keeps saved values without sending them");
        Click(w.ApplyButton);
        EnableReapply(w);
        Check(calls.Count == 3 && w.ReapplyVoltage.IsEnabled && w.ReapplyTemperature.IsEnabled,
            "The two confirmed controls remain selectable");
        Set(w.ReapplyTemperature, true);
        Set(w.ReapplyVoltage, true);
        Set(w.ReapplySwitch, false);
        Check(journal.PausedFor(cpu) == saved && w.ResetButton.IsEnabled, "A paused pair can be cleared");
        w.ThermalRow.Number.Text = "81";
        Check(w.DiscardButton.IsEnabled && w.ResetButton.IsEnabled, "Reset can also discard pending edits");
        Click(w.ResetButton);
        Draw(w, "amd-reset", width: 460);
        Check(calls.Count == 3 && journal.SavedFor(cpu) == null && journal.LastFor(cpu) == null &&
            journal.PausedFor(cpu) == null && journal.ApprovedFor(cpu) == null &&
            w.ReapplySwitch.IsChecked == false && w.ReapplyTemperature.IsChecked == false &&
            w.ReapplyVoltage.IsChecked == false && !w.ResetButton.IsEnabled && !w.DiscardButton.IsEnabled &&
            !w.ApplyButton.IsEnabled && w.ThermalRow.Number.Text == "" && w.VoltageRow.Number.Text == "",
            "Reset forgets both paused AMD targets and the edit without sending a zero curve or a limit");
        Check(w.SignIn.IsChecked == true && w.StartTray.IsChecked == true && prefs.StartInTray &&
            prefs.Theme == "Dark" && prefs.ColorVibe == "Frost Nova" && prefs.Overlay == overlay,
            "Reset preserves startup, tray, appearance and overlay settings");
        w.RefreshAsync().GetAwaiter().GetResult();
        Check(!w.ApplyButton.IsEnabled && !w.ResetButton.IsEnabled && !w.ReapplySwitch.IsEnabled && calls.Count == 3,
            "Rechecking cannot recover the cleared AMD selection");
        w.Close();

        boot = Guid.NewGuid().ToString("N");
        w = new MainWindow(prefs, true, cpu, AmdAdapter.Simulate(cpu, command => { calls.Add(command); return 1; }),
            simulatedJournal: journal, simulatedSignIn: services);
        w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
        Draw(w, "amd-after-restart");
        Check(w.VoltageRow.Number.Text == "" && w.ThermalRow.Number.Text == "" && !w.ApplyButton.IsEnabled &&
            !w.ResetButton.IsEnabled && !w.ReapplySwitch.IsEnabled && calls.Count == 3,
            "An AMD restart leaves unreadable targets blank and sends no commands");
        w.VoltageRow.Number.Text = "0";
        Check(w.ApplyButton.IsEnabled && calls.Count == 3, "A new zero requires explicit input even after Reset");
        Click(w.DiscardButton);
        Check(w.VoltageRow.Number.Text == "" && !w.ApplyButton.IsEnabled, "Discard returns to an unknown curve");
        w.Close();
    }

    // The entire transport is in memory. Even a read of the OC mailbox is
    // unexpected on a temperature-only processor, including during sign-in.
    private static void TemperatureWithoutHistory()
    {
        var cpu = new CpuIdentity("GenuineIntel", 6, 0xBD, 1, "Intel Core Ultra 7 258V");
        string boot = Guid.NewGuid().ToString("N");
        string logon = "user";
        var journal = new SessionJournal(null, () => boot, () => "tester");
        const ulong factory = 100UL << 16;
        ulong target = factory;
        int unexpected = 0, writes = 0, prompts = 0, diagnostics = 0;
        var services = new SignInServices(() => logon, () => true,
            () => { diagnostics++; throw new IOException("No firmware information"); },
            (summary, _, _) => { prompts++; return Task.FromResult(summary == "85 °C"); });
        MainWindow Open(bool startup)
        {
            var device = new IntelAdapter(cpu, reg =>
            {
                if (reg == 0xCE) return 1UL << 30;
                if (reg == 0x1A2) return target;
                unexpected++;
                throw new InvalidOperationException("Unexpected voltage access");
            }, (reg, value) =>
            {
                if (reg != 0x1A2) unexpected++;
                writes++;
                target = value;
            });
            var window = new MainWindow(new Preferences(), startup, cpu, device,
                simulatedJournal: journal, simulatedSignIn: services);
            window.SignIn.IsChecked = true;
            return window;
        }

        var w = Open(false);
        w.RefreshAsync().GetAwaiter().GetResult();
        ((DraftField)w.ThermalRow.DataContext).Text = "85";
        w.ApplyDraftAsync().GetAwaiter().GetResult();
        EnableReapply(w);
        Set(w.ReapplyTemperature, true);
        Check(journal.ApprovedFor(cpu)?.Targets == new TuneRequest(85) && writes == 1 && diagnostics == 1,
            "The 258V can approve a verified 85 °C limit with unreadable BIOS information");
        w.Close();

        // No shutdown events or previous startup records exist in this fixture.
        // Cover another sign-in, missed boots, and a lost reply on the previous boot.
        foreach (var scenario in new[] { "sign out", "restart", "missed boots", "power loss", "no token" })
        {
            if (scenario == "power loss") journal.Begin(cpu, new(88));
            if (scenario != "sign out") boot = Guid.NewGuid().ToString("N");
            if (scenario == "missed boots")
            {
                Check(journal.BlockReason() == null, "A boot without a sign-in leaves the selection alone");
                boot = Guid.NewGuid().ToString("N");
            }
            logon = scenario == "no token" ? "" : scenario;
            target = factory;
            w = Open(true);
            w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
            Draw(w, "lunar-lake-no-history-" + scenario.Replace(' ', '-'), width: 460);
            Check(w.ReapplyTemperature.IsChecked == true && ShowsBadge(w.ThermalRow, "Verified") &&
                journal.ApprovedFor(cpu)?.Targets == new TuneRequest(85) && target == (factory | (15UL << 24)) &&
                unexpected == 0 && diagnostics == 1 && writes == prompts + 1,
                $"Lunar Lake keeps the original selection without log, BIOS or voltage access after {scenario}");
            w.Exit();
        }
        Check(prompts == 5 && writes == 6, "Exactly one 258V request per countdown");
    }

    private static void IntelTemperatureOnly()
    {
        Theme.Apply("Light", "Ice Cool");
        var cpu = new CpuIdentity("GenuineIntel", 6, 0xBD, 1, "Intel Core Ultra 7 258V");
        const ulong factory = (100UL << 16) | 0x1234;
        const ulong limited = factory | (20UL << 24);
        ulong target = factory;
        var writes = new List<ulong>();
        int unexpected = 0, prompts = 0;
        ulong Read(uint reg)
        {
            if (reg == 0xCE) return 1UL << 30;
            if (reg == 0x1A2) return target;
            unexpected++;
            throw new InvalidOperationException($"Unexpected register read {reg:X}");
        }
        void Write(uint reg, ulong value)
        {
            if (reg != 0x1A2) { unexpected++; throw new InvalidOperationException($"Unexpected write {reg:X}"); }
            writes.Add(value);
            target = value;
        }

        string boot = Guid.NewGuid().ToString("N");
        var now = "logon A";
        var journal = new SessionJournal(null, () => boot, () => "tester");
        // Stale inputs from an older boot must never enable voltage.
        journal.Begin(cpu, new(Core: -30, Cache: -40));
        journal.Complete(false, [new("Core", Outcome.Verified, "-30", VoltageDomain.Core),
            new("Cache", Outcome.Verified, "-40", VoltageDomain.Cache)]);
        boot = Guid.NewGuid().ToString("N");
        var services = new SignInServices(() => now, () => true, () => new("bios", "windows", "package"),
            (summary, _, unverified) =>
            {
                prompts++;
                Check(!unverified && summary == "80 °C", "Lunar Lake countdown contains only the approved target");
                return Task.FromResult(true);
            });
        MainWindow Open(bool startup)
        {
            var window = new MainWindow(new Preferences { Theme = "Light", ColorVibe = "Ice Cool" }, startup,
                cpu, new IntelAdapter(cpu, Read, Write), simulatedJournal: journal, simulatedSignIn: services,
                simulatedDeviceDetails: SampleDeviceDetails);
            window.SignIn.IsChecked = true;
            window.RefreshAsync().GetAwaiter().GetResult();
            return window;
        }

        var w = Open(false);
        Draw(w, "lunar-lake", width: 460);
        Check(w.VoltageRow.Visibility == Visibility.Collapsed && w.FieldDivider.Visibility == Visibility.Collapsed &&
            w.UnavailableNote.Visibility == Visibility.Visible && w.UnavailableNote.Text.Contains("Lunar Lake"),
            "Lunar Lake gives one reason for unavailable voltage under the temperature control");
        var voltage = (DraftField)w.VoltageRow.DataContext;
        Check(w.VoltageRow.ValuePanel.Visibility == Visibility.Collapsed && voltage.Saved == null &&
            !string.IsNullOrWhiteSpace(voltage.Note) && w.VoltageRow.LinkSwitch.Visibility == Visibility.Collapsed &&
            w.CachePanel.Visibility == Visibility.Collapsed && !w.ApplyButton.IsEnabled,
            "Explain unavailable voltage without offering stale offsets");
        w.Navigate("Settings");
        Draw(w, "lunar-lake-settings", width: 460);
        Check(w.DeviceInfo.Text.Contains(cpu.Name) && !w.DeviceInfo.Text.Contains("Latest Intel check") && unexpected == 0,
            "Temperature-only diagnostics show CPU identity without a mailbox section or voltage query");
        w.Navigate(null);
        Check(w.ThermalRow.ValuePanel.Visibility == Visibility.Visible && w.ThermalRow.Number.Text == "100" &&
            !w.ApplyButton.IsEnabled && writes.Count == 0, "Lunar Lake exposes an independent thermal control");
        w.ThermalRow.Track.SetCurrentValue(Slider.ValueProperty, 80d);
        Check(w.Status.Text == "1 change" && w.ApplyButton.IsEnabled, "Thermal editing needs no voltage input");
        Click(w.ApplyButton);
        Draw(w, "lunar-lake-applied");
        Check(writes.SequenceEqual([limited]) && journal.LastFor(cpu) == new TuneRequest(80) &&
            journal.SavedFor(cpu)?.Temperature == 80 && journal.ApprovedFor(cpu) == null &&
            ShowsBadge(w.ThermalRow, "Verified") && w.VoltageRow.ResultBadge.Visibility == Visibility.Collapsed,
            "Apply and remember only the verified thermal target");
        EnableReapply(w);
        Check(w.ReapplyTemperature.IsEnabled && !w.ReapplyVoltage.IsEnabled &&
            w.ReapplyVoltage.IsChecked == false && w.ReapplyVoltageValue.Text == "" &&
            w.ReapplyVoltage.Visibility == Visibility.Collapsed,
            "Only temperature is offered for sign-in despite stale saved offsets");
        Set(w.ReapplyTemperature, true);
        Draw(w, "lunar-lake-signin");
        Draw(w, "lunar-lake-signin-compact", width: 460);
        Check(w.Height == 680 && w.Home.ScrollableHeight == 0 && w.ReapplyVoltage.Visibility == Visibility.Collapsed,
            "Temperature-only Home fits the expanded sign-in options at the default size");
        Check(journal.ApprovedFor(cpu)?.Targets == new TuneRequest(80) && writes.Count == 1,
            "Temperature opt-in does not send anything");
        w.Close();

        target = factory;
        boot = Guid.NewGuid().ToString("N");
        now = "logon B";
        w = Open(true);
        w.RunSignInAsync().GetAwaiter().GetResult();
        Check(prompts == 1 && writes.SequenceEqual([limited, limited]) && journal.LastFor(cpu) == new TuneRequest(80) &&
            w.ResetButton.IsEnabled && w.ReapplyTemperature.IsChecked == true,
            "Reapply just the saved limit after a simulated restart");
        Click(w.ResetButton);
        Draw(w, "lunar-lake-reset", width: 460);
        Check(writes.Count == 2 && target == limited && journal.ApprovedFor(cpu) == null &&
            journal.SavedFor(cpu) == null && journal.LastFor(cpu) == null && !w.ResetButton.IsEnabled &&
            !w.ApplyButton.IsEnabled && w.SignIn.IsChecked == true && w.ReapplySwitch.IsChecked == false &&
            w.ReapplyTemperature.IsChecked == false && w.ThermalRow.Number.Text == "80" &&
            ((DraftField)w.ThermalRow.DataContext).Range.Current == 80 &&
            w.ThermalRow.ResultBadge.Visibility == Visibility.Collapsed,
            "Reset revokes the approval but keeps Windows startup and the running 80 °C limit");
        w.Close();

        const ulong configured = factory | (7UL << 24);
        target = configured;
        boot = Guid.NewGuid().ToString("N");
        now = "logon C";
        w = Open(true);
        w.RunSignInAsync().GetAwaiter().GetResult();
        Draw(w, "lunar-lake-after-restart");
        Check(prompts == 1 && writes.Count == 2 && target == configured && w.ThermalRow.Number.Text == "93" &&
            !w.ApplyButton.IsEnabled && !w.ResetButton.IsEnabled,
            "The next sign-in has no countdown or saved CPU request after Reset");
        w.Close();

        target = factory | (1UL << 31);
        w = Open(false);
        Draw(w, "lunar-lake-locked");
        Check(w.Status.Text == "Monitoring only" && !w.ApplyButton.IsEnabled &&
            w.ThermalRow.ValuePanel.Visibility == Visibility.Collapsed && ((DraftField)w.ThermalRow.DataContext).HasNote &&
            !w.ReapplyVoltage.IsEnabled && !w.ReapplyTemperature.IsEnabled && writes.Count == 2,
            "A firmware lock leaves both controls unavailable and blocks both sign-in choices");
        Check(unexpected == 0, "Lunar Lake never probes or writes the voltage mailbox");
        w.Close();
        Theme.Apply("Light");
    }

    private static void Intel()
    {
        Theme.Apply("Light");
        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel(R) Core(TM) i7-8750H CPU @ 2.20GHz");
        var fake = new IntelStub();
        string boot = Guid.NewGuid().ToString("N");
        var journal = new SessionJournal(null, () => boot, () => "tester");
        var w = new MainWindow(new Preferences { Theme = "Light" }, true, cpu, fake, simulatedJournal: journal);
        w.RefreshAsync().GetAwaiter().GetResult();
        Draw(w, "intel");
        var link = w.VoltageRow.LinkSwitch;
        Check(link.Visibility == Visibility.Visible && link.IsChecked == true &&
            w.CachePanel.Visibility == Visibility.Collapsed && !w.ApplyButton.IsEnabled, "Linked Intel default");
        link.IsChecked = false;
        Check(w.CachePanel.Visibility == Visibility.Visible && w.VoltageRow.Label.Text == "Core offset" &&
            !w.ApplyButton.IsEnabled && fake.Count == 0, "Switch exposes both fields without selecting either");
        link.IsChecked = true;
        Check(w.CachePanel.Visibility == Visibility.Collapsed && !w.ApplyButton.IsEnabled && fake.Count == 0,
            "Switch relinks without tuning");
        w.VoltageRow.Number.Text = "-30";
        w.ThermalRow.Number.Text = "101";
        w.ApplyDraftAsync().GetAwaiter().GetResult();
        Check(fake.Count == 0, "No hardware calls on invalid temperature");
        w.ThermalRow.Number.Text = "100";
        Check(w.ApplyButton.IsEnabled && w.Status.Text == "1 change", "Reverting only temperature keeps voltage pending");
        w.ApplyDraftAsync().GetAwaiter().GetResult();
        Check(fake.LastRequest == new TuneRequest(Core:-30, Cache:-30), "Linked excludes unchanged thermal");
        Draw(w, "intel-before-reset");
        Check(w.ResetButton.IsEnabled, "Intel linked voltage enables Reset");
        Click(w.ResetButton);
        Check(!fake.Restored && fake.Count == 1 && !w.ResetButton.IsEnabled && !w.ApplyButton.IsEnabled &&
            w.VoltageRow.Number.Text == "-30" && w.CacheRow.Number.Text == "-30",
            "Reset keeps both linked readings and invokes neither a write nor a restore");
        w.Close();

        boot = Guid.NewGuid().ToString("N");
        fake = new IntelStub { Last = new(94, -65, -50) };
        w = new MainWindow(new Preferences { Theme = "Light" }, true, cpu, fake, simulatedJournal: journal,
            simulatedSignIn: new(() => "test", () => true, () => new("A", "B", "C"),
                (_, _, _) => throw new InvalidOperationException("Unexpected reapply")));
        w.SignIn.IsChecked = true;
        w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
        Draw(w, "intel-after-restart", 790);
        link = w.VoltageRow.LinkSwitch;
        Check(fake.Count == 0 && !fake.Restored && link.IsChecked == false && w.VoltageRow.Number.Text == "-65" &&
            w.CacheRow.Number.Text == "-50" && w.ThermalRow.Number.Text == "94" && !w.ApplyButton.IsEnabled &&
            !w.ResetButton.IsEnabled && !w.ReapplySwitch.IsEnabled && journal.SavedFor(cpu) == null,
            "Nonzero firmware offsets and a custom target display without importing them for sign-in");
        link.IsChecked = true;
        w.VoltageRow.Number.Text = "0";
        Click(w.ApplyButton);
        Check(fake.Count == 1 && fake.LastRequest == new TuneRequest(Core: 0, Cache: 0),
            "Manually applying zero clears both linked offsets");
        link.IsChecked = false;
        Check(w.CachePanel.Visibility == Visibility.Visible, "Split");
        w.CacheRow.Track.SetCurrentValue(Slider.ValueProperty, -10d);
        Draw(w, "split", 825);
        w.ApplyDraftAsync().GetAwaiter().GetResult();
        Check(fake.LastRequest == new TuneRequest(Cache:-10), "Cache alone");
        Check(link.IsChecked == false && w.CachePanel.Visibility == Visibility.Visible,
            "Unequal Intel readbacks keep separate controls");
        w.CacheRow.Track.SetCurrentValue(Slider.ValueProperty, 0d);
        Click(w.ApplyButton);
        Check(fake.Count == 3 && fake.LastRequest == new TuneRequest(Cache:0), "Manual zero targets only the adjusted domain");
        w.Close();
    }

    private static void EnableReapply(MainWindow window)
    {
        Check(window.Home.Visibility == Visibility.Visible && window.ReapplyPanel.Visibility == Visibility.Visible,
            "Apply at sign-in is available on the home screen");
        if (window.ReapplySwitch.IsChecked != true) Set(window.ReapplySwitch, true);
        Check(window.ReapplySwitch.IsChecked == true, "Reapply switch stays on");
    }

    private static void Set(ToggleButton box, bool enabled)
    {
        Check(box.IsEnabled, $"Selection is available for {box.Content}");
        box.IsChecked = enabled;
        box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void IntelUpgrade()
    {
        Theme.Apply("Light");
        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        string boot = Guid.NewGuid().ToString("N");
        var now = "logon A";
        var journal = new SessionJournal(null, () => boot, () => "tester");
        journal.Begin(cpu, new(82));
        journal.Complete(false, [new("Temperature", Outcome.Verified, "82")]);
        var thermalApproval = new SignInPlan(Guid.NewGuid(), "0.2.1", new(82), now, false, boot);
        journal.SetApproval(cpu, thermalApproval);
        int prompts = 0, writes = 0, cacheSteps = -64;
        uint reply = 0;
        var adapter = new IntelAdapter(cpu, reg => reg switch
        {
            0x150 => reply, 0x1A2 => (100UL << 16) | (18UL << 24), 0xCE => 1UL << 30,
            _ => throw new InvalidOperationException()
        }, (reg, command) =>
        {
            if (reg != 0x150 || (byte)(command >> 32) != 0x10) { writes++; return; }
            reply = unchecked((uint)(((byte)(command >> 40) == 0 ? -82 : cacheSteps) << 21));
        });
        var services = new SignInServices(() => now, () => true, () => new("bios", "windows", "package"),
            (summary, _, unverified) =>
            {
                prompts++;
                Check(!unverified && summary == "Core −80 mV  ·  Cache −60 mV", "Countdown shows just the confirmed pair");
                return Task.FromResult(true);
            });
        MainWindow Open(ICpuAdapter device, bool startup = false)
        {
            var window = new MainWindow(new Preferences(), startup, cpu, device,
                simulatedJournal: journal, simulatedSignIn: services);
            window.SignIn.IsChecked = true;
            window.RefreshAsync().GetAwaiter().GetResult();
            return window;
        }
        var w = Open(adapter);
        Check(w.ReapplySwitch.IsChecked == true && w.ReapplyTemperature.IsChecked == true &&
            w.ReapplyVoltage.IsChecked == false && journal.ApprovedFor(cpu) == thermalApproval &&
            w.StartupNotice.Visibility == Visibility.Collapsed && prompts == 0 && writes == 0,
            "A manual upgrade preserves the exact 0.2.1 temperature approval without adopting live voltages");
        Check(w.ReapplyTemperature.IsEnabled && !w.ReapplyVoltage.IsEnabled &&
            w.ReapplyHelp.Text.Contains("exactly"), "Inexact live offset explained");
        cacheSteps = -61;
        w.RefreshAsync().GetAwaiter().GetResult();
        EnableReapply(w);
        Draw(w, "readback-intel", 870, 460);
        Check(w.ReapplyVoltage.IsEnabled && w.ReapplyVoltage.IsChecked == false &&
            w.ReapplyVoltageValue.Text == "Core −80 mV  ·  Cache −60 mV" &&
            w.ReapplyHelp.Text.Contains("read from") && !w.ApplyButton.IsEnabled, "Live pair offered without pending edits");
        Set(w.ReapplyTemperature, false);
        Check(journal.ApprovedFor(cpu) == null, "A retained approval can be turned off after an upgrade");
        Set(w.ReapplyTemperature, true);
        Check(journal.SavedFor(cpu) == new TuneRequest(82) && journal.ApprovedFor(cpu)?.Targets == new TuneRequest(82),
            "Selecting temperature alone never saves the readback");
        cacheSteps = -70;
        Set(w.ReapplyVoltage, true);
        Check(journal.ApprovedFor(cpu)?.Targets == new TuneRequest(82) && w.ReapplyVoltage.IsChecked == false &&
            w.ReapplyStatus.Text.Contains("changed") && w.ReapplyVoltageValue.Text.Contains("−68 mV"),
            "A changed offset refreshes the UI and retains temperature approval");
        cacheSteps = -61;
        w.RefreshAsync().GetAwaiter().GetResult();
        Set(w.ReapplyVoltage, true);
        var offsets = new TuneRequest(Core: -80, Cache: -60);
        Check(journal.SavedFor(cpu) == new TuneRequest(82, -80, -60) && journal.LastFor(cpu) == new TuneRequest(82)
            && w.ResetButton.IsEnabled, "Consent preserves prior temperature history and permits clearing saved values");
        Set(w.ReapplyTemperature, false);
        Check(writes == 0 && prompts == 0 && journal.ApprovedFor(cpu)?.Targets == offsets,
            "Choosing the readback only issues mailbox queries");
        w.Close();

        boot = Guid.NewGuid().ToString("N");
        now = "logon B";
        var reset = new IntelStub();
        w = Open(reset, true);
        w.RunSignInAsync().GetAwaiter().GetResult();
        Check(prompts == 1 && reset.Count == 1 && reset.Last == offsets && journal.SavedFor(cpu)?.Temperature == 82,
            "After a simulated reset only the two confirmed offsets are reapplied");
        w.Close();
    }

    private static void SignInFlow()
    {
        foreach (bool intel in new[] { true, false })
        {
            Theme.Apply(intel ? "Light" : "Dark");
            string vendor = intel ? "intel" : "amd";
            var cpu = intel ? new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H")
                : new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX 16-Core Processor");
            string boot = Guid.NewGuid().ToString("N");
            var evidence = "logon-one";
            int prompts = 0, inspections = 0;
            bool skip = false, startupEnabled = true;
            var taskChanges = new List<bool>();
            bool denyTask = false, ignoreTask = false, timeout = false;
            var calls = new List<AmdCommand>();
            var adapter = new IntelStub();
            string prompt = "";
            var journal = new SessionJournal(null, () => boot, () => "tester");
            var simulation = new SignInServices(() => evidence, () => timeout ? throw new TimeoutException() : startupEnabled,
                () => { inspections++; return new PlatformDiagnostics("test-bios", "test-windows", "test-package"); },
                (summary, token, unverified) =>
                {
                    Check(unverified == !intel && !token.IsCancellationRequested, "Correct countdown and readback mode");
                    prompts++;
                    prompt = summary;
                    return Task.FromResult(!skip);
                })
            {
                SetTaskEnabled = enabled =>
                {
                    taskChanges.Add(enabled);
                    if (denyTask) throw new UnauthorizedAccessException("Cannot create the task.");
                    if (!ignoreTask) startupEnabled = enabled;
                }
            };
            MainWindow NewWindow(bool startup)
            {
                var app = new MainWindow(new Preferences { StartInTray = true }, startup, cpu,
                    intel ? adapter : AmdAdapter.Simulate(cpu, c => { calls.Add(c); return 1; }),
                    simulatedJournal: journal, simulatedSignIn: simulation, simulatedDeviceDetails: SampleDeviceDetails);
                app.SignIn.IsChecked = startupEnabled;
                return app;
            }
            void Reboot(string name)
            {
                boot = Guid.NewGuid().ToString("N");
                evidence = name + "-logon";
                adapter = new IntelStub();
                calls.Clear();
            }
            var w = NewWindow(true);
            w.RunSignInAsync().GetAwaiter().GetResult();
            w.RefreshAsync().GetAwaiter().GetResult();
            Draw(w, "compact-" + vendor, width: 460);
            Check(w.Home.IsAncestorOf(w.ReapplyPanel) &&
                w.ReapplyPanel.TranslatePoint(new Point(), w.Surface).Y >=
                w.ThermalRow.TranslatePoint(new Point(0, w.ThermalRow.ActualHeight), w.Surface).Y,
                "The reapply panel sits below the sliders on home");
            Check(w.ReapplySwitch.IsChecked == false && !w.ReapplyTemperature.IsEnabled &&
                !w.ReapplyVoltage.IsEnabled && prompts == 0, "Empty profile stays off");
            w.ThermalRow.Number.Text = "82";
            w.VoltageRow.Number.Text = "-10";
            w.ApplyDraftAsync().GetAwaiter().GetResult();
            Check(w.ReapplySwitch.IsChecked == false && !w.ReapplyTemperature.IsEnabled && !w.ReapplyVoltage.IsEnabled &&
                w.ReapplyTemperature.IsChecked == false && w.ReapplyVoltage.IsChecked == false &&
                journal.ApprovedFor(cpu) == null, "Manual apply alone never authorizes logon");
            int writesBeforeSelection = adapter.Count + calls.Count;
            Draw(w, "signin-off-" + vendor);
            w.SignIn.IsChecked = startupEnabled = false;
            w.Navigate("Settings");
            Set(w.StartTray, false);
            w.Navigate(null);
            w.RefreshAsync().GetAwaiter().GetResult();
            Draw(w, "signin-startup-off-" + vendor, width: 460);
            Check(w.ReapplySwitch.IsEnabled && !w.ReapplyTemperature.IsEnabled && !w.ReapplyVoltage.IsEnabled &&
                journal.ApprovedFor(cpu) == null && taskChanges.Count == 0, "Home offers reapply without registering on its own");
            denyTask = true;
            Set(w.ReapplySwitch, true);
            Check(w.ReapplySwitch.IsChecked == false && w.SignIn.IsChecked == false &&
                w.ReapplyStatus.Visibility == Visibility.Visible && w.ReapplyStatus.Text == "Cannot create the task." &&
                !w.ReapplyTemperature.IsEnabled && !w.ReapplyVoltage.IsEnabled && journal.ApprovedFor(cpu) == null,
                "Failed task registration keeps reapply off and explains why on Home");
            denyTask = false;
            ignoreTask = true;
            Set(w.ReapplySwitch, true);
            Check(w.ReapplySwitch.IsChecked == false && w.SignIn.IsChecked == false && journal.ApprovedFor(cpu) == null &&
                w.ReapplyStatus.Text.Contains("did not save"), "Verify registration even when the setter reports success");
            timeout = true;
            Set(w.ReapplySwitch, true);
            Check(w.ReapplySwitch.IsChecked == false && w.SignIn.IsChecked == false && journal.ApprovedFor(cpu) == null &&
                w.ReapplyStatus.Text.Contains("did not respond"), "A scheduler timeout cannot authorize a value");
            timeout = ignoreTask = false;
            taskChanges.Clear();
            EnableReapply(w);
            w.Navigate("Settings");
            Draw(w, "settings-startup-on-" + vendor);
            Check(startupEnabled && w.SignIn.IsChecked == true && w.StartupError.Text == "" &&
                w.StartTray.IsChecked == false && taskChanges is [true],
                "Master enables Windows startup once and leaves the separate start-in-tray preference alone");
            w.Navigate(null);
            Check(w.ReapplyTemperature.IsEnabled && w.ReapplyVoltage.IsEnabled &&
                w.ReapplyTemperature.IsChecked == false && w.ReapplyVoltage.IsChecked == false &&
                journal.ApprovedFor(cpu) == null, "Turning on the switch does not approve any unselected value");
            Set(w.ReapplyTemperature, true);
            Check(w.ReapplyTemperature.IsChecked == true && w.ReapplyVoltage.IsChecked == false &&
                journal.ApprovedFor(cpu)?.Targets == new TuneRequest(82), "Temperature can be authorized on its own");
            Set(w.ReapplyVoltage, true);
            Check(w.ReapplyTemperature.IsChecked == true && w.ReapplyVoltage.IsChecked == true &&
                w.ReapplyStatus.Visibility == Visibility.Collapsed &&
                journal.ApprovedFor(cpu)?.Targets == new TuneRequest(82, -10, intel ? -10 : null),
                "Selecting voltage adds only remembered domains");
            Set(w.ReapplyTemperature, false);
            Check(w.ReapplyVoltage.IsChecked == true && w.ReapplySwitch.IsChecked == true &&
                w.SignIn.IsChecked == true && taskChanges is [true] &&
                journal.ApprovedFor(cpu)?.Targets == new TuneRequest(null, -10, intel ? -10 : null),
                "Clearing temperature leaves voltage, master and startup alone");
            Set(w.ReapplyVoltage, false);
            Check(w.ReapplyTemperature.IsChecked == false && w.ReapplySwitch.IsChecked == true &&
                w.SignIn.IsChecked == true && taskChanges is [true] && journal.ApprovedFor(cpu) == null,
                "Turning off the last target switch keeps the master and Windows startup on with nothing authorized");
            Set(w.ReapplySwitch, false);
            Check(w.ReapplySwitch.IsChecked == false && w.SignIn.IsChecked == true && taskChanges is [true] &&
                !w.ReapplyTemperature.IsEnabled && !w.ReapplyVoltage.IsEnabled,
                "Switching off with no choices leaves Windows startup alone");
            EnableReapply(w);
            Set(w.ReapplyVoltage, true);
            Check(w.ReapplyTemperature.IsChecked == false && w.ReapplySwitch.IsChecked == true &&
                w.SignIn.IsChecked == true && taskChanges is [true], "Adding voltage alone leaves the other controls alone");
            Set(w.ReapplyTemperature, true);
            Draw(w, "signin-" + vendor);
            Draw(w, "signin-compact-" + vendor, width: 460);
            Set(w.ReapplySwitch, false);
            Draw(w, "signin-paused-" + vendor, width: 460);
            Check(w.ReapplySwitch.IsChecked == false && !w.ReapplyTemperature.IsEnabled && !w.ReapplyVoltage.IsEnabled &&
                w.ReapplyTemperature.IsChecked == true && w.ReapplyVoltage.IsChecked == true &&
                journal.ApprovedFor(cpu) == null && startupEnabled && w.SignIn.IsChecked == true &&
                w.StartTray.IsChecked == false && taskChanges is [true],
                "Pausing preserves startup and the disabled selections without approval");
            w.Close();
            w = NewWindow(true);
            w.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
            Check(w.ReapplySwitch.IsChecked == false && w.ReapplyTemperature.IsChecked == true &&
                w.ReapplyVoltage.IsChecked == true && !w.ReapplyTemperature.IsEnabled && !w.ReapplyVoltage.IsEnabled &&
                prompts == 0 && adapter.Count + calls.Count == writesBeforeSelection,
                "A paused pair survives reopening without starting a countdown or applying either value");
            // Simulate the task disappearing after the home screen checked it.
            startupEnabled = false;
            Set(w.ReapplySwitch, true);
            Check(w.ReapplySwitch.IsChecked == false && w.ReapplyStatus.Visibility == Visibility.Visible &&
                journal.ApprovedFor(cpu) == null && w.ReapplyTemperature.IsChecked == true &&
                w.ReapplyVoltage.IsChecked == true, "Failed startup validation leaves the selection paused");
            w.SignIn.IsChecked = false;
            EnableReapply(w);
            Check(startupEnabled && w.SignIn.IsChecked == true && taskChanges is [true, true],
                "Resuming can re-enable startup after Windows reports the task missing");
            Check(w.ReapplyTemperature.IsEnabled && w.ReapplyVoltage.IsEnabled &&
                w.ReapplyStatus.Visibility == Visibility.Collapsed &&
                journal.ApprovedFor(cpu)?.Targets == new TuneRequest(82, -10, intel ? -10 : null),
                "Resuming a pair restores both selected values");
            Set(w.ReapplyVoltage, false);
            Check(w.ReapplyTemperature.IsChecked == true && w.ReapplyVoltage.IsChecked == false &&
                journal.ApprovedFor(cpu)?.Targets == new TuneRequest(82), "Can revoke just voltage");
            Set(w.ReapplySwitch, false);
            Check(journal.ApprovedFor(cpu) == null && w.ReapplyTemperature.IsChecked == true &&
                w.ReapplyVoltage.IsChecked == false, "Pausing preserves just the remaining temperature choice");
            int beforeResume = inspections;
            EnableReapply(w);
            Check(inspections == beforeResume && journal.ApprovedFor(cpu)?.Targets == new TuneRequest(82) &&
                w.ReapplyTemperature.IsChecked == true && w.ReapplyVoltage.IsChecked == false,
                "Resuming approves only the selected temperature without a BIOS check");
            Check(taskChanges is [true, true], "No task changes from individual choices, pause or resume with startup on");
            w.Navigate("Settings");
            Set(w.SignIn, false);
            w.Navigate(null);
            Check(w.ReapplySwitch.IsChecked == false && !startupEnabled && journal.ApprovedFor(cpu) == null &&
                !w.ReapplyTemperature.IsEnabled && !w.ReapplyVoltage.IsEnabled && taskChanges is [true, true, false],
                "Explicitly disabling startup in Settings still revokes approval");
            EnableReapply(w);
            Set(w.ReapplyTemperature, true);
            Check(prompts == 0 && adapter.Count + calls.Count == writesBeforeSelection,
                "Changing or pausing sign-in choices does not run a countdown or write CPU settings");
            w.Close();

            Reboot("second");
            w = NewWindow(false);
            w.RefreshAsync().GetAwaiter().GetResult();
            w.RunSignInAsync().GetAwaiter().GetResult();
            Draw(w, "remembered-" + vendor);
            Check(w.ThermalRow.Number.Text == "82" && w.VoltageRow.Number.Text == "-10" &&
                w.ReapplySwitch.IsChecked == true && w.ReapplyTemperature.IsChecked == true &&
                w.ReapplyVoltage.IsChecked == false &&
                !w.DiscardButton.IsEnabled && w.ResetButton.IsEnabled &&
                w.ApplyButton.IsEnabled && w.ApplyButton.Content.Equals("Apply saved") &&
                calls.Count == 0 && adapter.Count == 0 && prompts == 0, "Normal launch remembers without reapplying");
            w.Close();

            w = NewWindow(true);
            w.RunSignInAsync().GetAwaiter().GetResult();
            Check(prompts == 1 && prompt == "82 °C" && journal.ApprovedFor(cpu)?.Targets == new TuneRequest(82),
                "Only approved temperature in startup countdown");
            Check(intel ? adapter.Last == new TuneRequest(82) && adapter.Count == 1 :
                calls.Count == 2 && calls.All(c => c.Argument == 82), "Temperature-only logon dispatch");
            Check(journal.SavedFor(cpu)?.Core == -10 && journal.LastFor(cpu)?.Core == null, "Unselected offset remains saved only");
            w.Close();
            w = NewWindow(true);
            w.RunSignInAsync().GetAwaiter().GetResult();
            Check(prompts == 1 && adapter.Count + calls.Count == (intel ? 1 : 2), "Repeated startup cannot replay");
            w.Close();

            Reboot("third");
            skip = true;
            for (int i = 0; i < 2; i++)
            {
                w = NewWindow(true);
                w.RunSignInAsync().GetAwaiter().GetResult();
                w.Close();
            }
            Check(prompts == 2 && calls.Count + adapter.Count == 0, "Skip survives a second startup in this logon");
            Reboot("fourth");
            skip = false;
            w = NewWindow(true);
            w.RunSignInAsync().GetAwaiter().GetResult();
            Check(prompts == 3 && journal.ApprovedFor(cpu)?.Targets == new TuneRequest(82) &&
                calls.Count + adapter.Count == (intel ? 1 : 2), "The next sign-in proceeds after a skipped one");
            w.Close();
        }
    }

    private static void Frames()
    {
        var history = new FrameHistory();
        Check(history.Snapshot(0) == null, "No data");
        for (int i = 0; i <= 200; i++)
        {
            history.Add(i * 10, 1);
            if (i % 5 == 0) history.Add(i * 10 + 1, 2);
        }
        Check(history.Snapshot(2001) is { Fps:100, FrameTimeMs:10 }, "Primary swap chain");
        history.Add(2050, 1);
        Check(history.Snapshot(2050) is { OnePercentLow:<100, PointOnePercentLow:20 }, "Low FPS");
        Check(history.Snapshot(4000) == null, "Stale");
        history.Clear();
        Check(history.Snapshot(2001) == null, "Reset");
        history.Present(0, 1, "DXGI");
        history.Present(2, 1, null);
        history.Present(10, 1, "DXGI");
        Check(history.Snapshot(10)?.Fps == 100 && history.Api == "DXGI", "Ignore duplicate kernel frame");
        history.Present(1520, 1, null);
        history.Present(1540, 1, null);
        Check(history.Snapshot(1540)?.Fps == 50 && history.Api == null, "Kernel-only after renderer reset");
        history.Present(1541, 1, "D3D9");
        Check(history.Snapshot(1541) == null && history.Api == "D3D9", "Renderer transition clears prior samples");
        var options = new OverlayOptions { VisibilityShortcut = "Bogus", ScalePercent = 1, RefreshMs = 0 }.Normalize();
        Check(options is { VisibilityShortcut:"Ctrl+Shift+F9", ScalePercent:50, RefreshMs:100 }, "Corrupt options");
    }

    private static void ColorVibes()
    {
        var prefs = new Preferences { Theme = "Dark", ColorVibe = "Ice Cool" };
        Theme.Apply(prefs.Theme, prefs.ColorVibe);
        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        var adapter = new IntelStub();
        var w = new MainWindow(prefs, false, cpu, adapter, simulatedDeviceDetails: SampleDeviceDetails);
        w.RefreshAsync().GetAwaiter().GetResult();
        Draw(w, "ice-cool", width: 480);
        w.VoltageRow.Number.Text = "-45";
        w.ThermalRow.Number.Text = "85";
        w.Navigate("Settings");
        Check(w.ColorChoice.SelectedItem?.ToString() == "Ice Cool" &&
            w.ColorChoice.Items.Cast<Theme.Vibe>().Select(v => v.Name).SequenceEqual(["Mint Aura", "Ice Cool", "Frost Nova"]),
            "Accent color dropdown restores the saved selection");

        var hud = new OverlayHud();
        hud.Update(new OverlayOptions { Readings = Metric.Fps | Metric.GpuGraph }, SensorData.Demo, null, null);
        var strip = (Panel)((StackPanel)((Border)((Viewbox)hud.Content).Child).Child).Children[0];
        var fps = (TextBlock)((StackPanel)((Border)strip.Children[0]).Child).Children[0];
        var graph = (Grid)((StackPanel)((Border)strip.Children[1]).Child).Children[1];
        var line = (System.Windows.Shapes.Polyline)graph.Children[0];
        var preview = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
        foreach (var mode in new[] { "Dark", "Light" })
        {
            string prior = prefs.ColorVibe;
            w.ThemeChoice.SelectedIndex = mode == "Dark" ? 1 : 2;
            Check(prefs.ColorVibe == prior && prefs.Theme == mode, "Appearance keeps the palette");
            foreach (var vibe in Theme.Vibes)
            {
                w.Navigate("Settings");
                w.ColorChoice.SelectedItem = vibe;
                var palette = mode == "Dark" ? vibe.Dark : vibe.Light;
                var accent = SystemParameters.HighContrast ? SystemColors.HighlightColor : (Color)ColorConverter.ConvertFromString(palette.Accent);
                var overlay = SystemParameters.HighContrast ? SystemColors.HotTrackColor : (Color)ColorConverter.ConvertFromString(vibe.Overlay);
                Check(prefs.ColorVibe == vibe.Name && prefs.Theme == mode && ((SolidColorBrush)w.Gear.Foreground).Color == accent,
                    $"Live {vibe.Name} settings in {mode}");
                Check(((SolidColorBrush)fps.Foreground).Color == overlay && ((SolidColorBrush)line.Stroke).Color == overlay,
                    $"Open overlay follows {vibe.Name} without a rebuild");
                if (vibe.Name == "Ice Cool" && mode == "Dark") Draw(w, "ice-cool-settings", 680, 460);
                w.Navigate(null);
                Check(w.ApplyButton.IsEnabled && adapter.Count == 0 && w.VoltageRow.Number.Text == "-45" &&
                    ((SolidColorBrush)w.ApplyButton.Background).Color == accent,
                    $"Pending edits preserved in {mode} with {vibe.Name}");
                if (output == null) continue;

                const int width = 480, height = 472;
                w.Surface.Measure(new Size(width, height));
                w.Surface.Arrange(new Rect(0, 0, width, height));
                w.Surface.UpdateLayout();
                var snapshot = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                snapshot.Render(w.Surface);
                var panel = new StackPanel { Margin = new Thickness(8), Background = w.Background };
                panel.Children.Add(new TextBlock { Text = vibe.Name, Foreground = w.ApplyButton.Background, FontSize = 17,
                    FontWeight = FontWeights.SemiBold, Margin = new Thickness(22, 16, 0, 4) });
                panel.Children.Add(new Image { Source = snapshot });
                preview.Children.Add(panel);
            }
        }
        if (output != null) DrawElement(preview, new SolidColorBrush(Color.FromRgb(49, 56, 67)), "color-vibes", 1064, 1488);
        hud.Close();
        w.Close();
        Theme.Apply("Dark");
    }

    private static void Hud()
    {
        var monitor = new RectPx { Right = 1920, Bottom = 1080 };
        var work = new RectPx { Right = 1920, Bottom = 1040 };
        var secondary = new RectPx { Left = -2560, Top = -1440 };
        Check(OverlayHud.Coordinates(Corner.TopCenter, work, monitor, 350, 52, 16) == (785, 16), "Center HUD");
        Check(OverlayHud.Coordinates(Corner.TopCenter, work, monitor, 740, 52, 16) == (590, 16), "Recenter wider HUD");
        Check(OverlayHud.Coordinates(Corner.TopCenter, secondary, secondary, 400, 80, 16) == (-1480, -1424), "Negative monitor origin");
        Check(OverlayHud.Coordinates(Corner.BottomRight, work, monitor, 350, 52, 16) == (1554, 972), "Existing corner");
        var hud = new OverlayHud("Intel Core i7-8750H");
        var bar = (Border)((Viewbox)hud.Content).Child;
        hud.Update(new OverlayOptions(), SensorData.Demo, new FrameSample(144, 6.94, 122, 91), "DXGI");
        Check(hud.Opacity == 1 && bar.Opacity == 1 && bar.Background.Opacity == (SystemParameters.HighContrast ? 1 : 0.7),
            "The default 70% opacity applies to the background alone and high contrast remains opaque");
        bar.Measure(new Size(1000,300));
        Check(new OverlayOptions().Readings == (Metric.Fps | Metric.FrameTime | Metric.CpuTemperature | Metric.GpuTemperature),
            "Default metric set");
        Check(bar.DesiredSize.Width is > 400 and < 520 && bar.DesiredSize.Height is > 32 and < 90, "Compact HUD size");
        DrawElement(bar, Brushes.Transparent, "overlay", (int)Math.Ceiling(bar.DesiredSize.Height), (int)Math.Ceiling(bar.DesiredSize.Width));
        var labels = ((WrapPanel)((StackPanel)bar.Child).Children[1]).Children.OfType<TextBlock>().ToArray();
        Check(labels.All(t => t.Visibility == Visibility.Collapsed), "No name row by default even with GPU temperature");
        var branded = new OverlayOptions { Readings = Metric.Default | Metric.CpuName | Metric.GpuName, DedicatedGpuOnly = true };
        var data = SensorData.Demo with { GpuName = "NVIDIA GeForce RTX 2080 Max-Q" };
        hud.Update(branded, data, new FrameSample(144, 6.94, 122, 91), "DXGI");
        bar.Measure(new Size(820, 300));
        static string Text(TextBlock t) => new System.Windows.Documents.TextRange(t.ContentStart, t.ContentEnd).Text;
        Check(labels.All(t => t.Visibility == Visibility.Visible) && Text(labels[0]).Contains("Intel Core i7-8750H") &&
            Text(labels[1]).Contains(data.GpuName), "Branding matches the CPU and selected GPU");
        DrawElement(bar, Brushes.Transparent, "overlay-names", (int)Math.Ceiling(bar.DesiredSize.Height), (int)Math.Ceiling(bar.DesiredSize.Width));
        hud.Update(branded with { Readings = Metric.GpuName }, SensorData.Empty, null, null);
        bar.Measure(new Size(320, 100));
        Check(labels[0].Visibility == Visibility.Collapsed && labels[1].Visibility == Visibility.Visible &&
            Text(labels[1]) == "GPU  —" && bar.DesiredSize.Height > 30, "Name-only mode clears stale GPU names");
        hud.Update(branded with { Readings = Metric.CpuName }, SensorData.Empty, null, null);
        Check(labels[0].Visibility == Visibility.Visible && labels[1].Visibility == Visibility.Collapsed,
            "CPU name available independently of telemetry");
        hud.Update(new OverlayOptions { Readings = Metric.Frames | Metric.Sensors }, SensorData.Empty, null, null);
        bar.Measure(new Size(576, 1000));
        Check(bar.DesiredSize.Height > 100, "Optional readings and missing values");
        hud.Close();
        HudLayout();
    }

    private static void HudLayout()
    {
        var monitor = new RectPx { Left = -1920, Top = -1080 };
        var work = monitor with { Bottom = -40 };
        var small = new RectPx { Right = 1024, Bottom = 600 };
        foreach (var corner in Enum.GetValues<Corner>())
        {
            bool bottom = corner is Corner.BottomLeft or Corner.BottomCenter or Corner.BottomRight;
            int expectedX = corner is Corner.TopCenter or Corner.BottomCenter ? -1160 :
                corner is Corner.TopRight or Corner.BottomRight ? -416 : -1904;
            foreach (int margin in new[] { 0, 5, 16, 48, 500 })
            {
                var point = OverlayHud.Coordinates(corner, work, monitor, 400, 80, margin);
                Check(point == (expectedX, bottom ? -120 - margin : -1080 + margin),
                    $"{corner} uses a {margin}px vertical margin and independent horizontal alignment");
            }
            var atEdge = OverlayHud.Coordinates(corner, work, monitor, 400, 80, -100);
            Check(atEdge == (expectedX, bottom ? -80 : -1080), $"{corner} stays on its monitor with a negative margin");
            var limited = OverlayHud.Coordinates(corner, small, small, 400, 480, 500);
            Check(limited.Y == (bottom ? 0 : 120), "A large margin cannot push the HUD past the opposite edge");
        }

        Theme.Apply("Dark", "Ice Cool");
        var hud = new OverlayHud("Intel Core Ultra 7 258V");
        var surface = (Viewbox)hud.Content;
        var options = new OverlayOptions { Position = Corner.TopCenter, OpacityPercent = 100,
            Readings = Metric.Default | Metric.CpuLoad | Metric.GpuLoad };
        Size Layout(OverlayOptions display, int monitorWidth, int workWidth, int workHeight, double dpi = 1)
        {
            hud.Update(display, SensorData.Demo, new FrameSample(144, 6.94, 122, 91), "DXGI");
            hud.FitToDisplay(monitorWidth, workWidth, workHeight, new DpiScale(dpi, dpi));
            // Let WPF propagate a new WrapPanel size through the existing visual tree.
            surface.UpdateLayout();
            surface.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = surface.DesiredSize;
            surface.Arrange(new Rect(size));
            surface.UpdateLayout();
            Check(size.Width > 0 && size.Height > 0 &&
                  size.Width * dpi <= Math.Min(workWidth - 32, monitorWidth * display.MaxWidthPercent / 100d) + 1 &&
                  size.Height * dpi <= workHeight + 1,
                $"Overlay fits at {monitorWidth}px, {dpi} DPI scale, {display.MaxWidthPercent}% width, {display.ScalePercent}% scale");
            return size;
        }
        try
        {
            var wide = Layout(options with { MaxWidthPercent = 70 }, 1280, 1280, 720);
            var narrow = Layout(options with { MaxWidthPercent = 30 }, 1280, 1280, 720);
            Check(narrow.Height > wide.Height && narrow.Width < wide.Width, $"Narrowing the limit wraps readings: {wide} to {narrow}");
            var strip = (Panel)((StackPanel)((Border)surface.Child).Child).Children[0];
            var rows = strip.Children.OfType<Border>().GroupBy(cell => LayoutInformation.GetLayoutSlot(cell).Y);
            foreach (var row in rows)
            {
                var left = LayoutInformation.GetLayoutSlot(row.First()).Left;
                var right = LayoutInformation.GetLayoutSlot(row.Last()).Right;
                Check(Math.Abs(left + right - strip.ActualWidth) < 1.5 && row.First().BorderBrush == null &&
                    row.Skip(1).All(item => (item.BorderBrush == null) ==
                        (((StackPanel)item.Child).Children[0].Visibility == Visibility.Collapsed)),
                    "Wrapped rows are centered with dividers only between groups");
            }
            Check(Layout(options with { MaxWidthPercent = 100 }, 3440, 3440, 1440) == wide,
                "A larger display limit does not stretch a short row");
            var all = options with { Readings = Metric.Frames | Metric.Sensors };
            Check(Layout(all, 3440, 3440, 1440).Width > 820, "Ultrawide displays can use wider rows");
            foreach (int scale in new[] { 50, 100, 200 })
            foreach (int limit in new[] { 10, 50, 100 })
            foreach (double dpi in new[] { 1, 1.25, 1.75, 2 })
            {
                var test = all with { ScalePercent = scale, MaxWidthPercent = limit };
                Layout(test, 1920, 1840, 1040, dpi);
                Layout(test, 1024, 1024, 560, dpi);
            }
            Check(Layout(options with { MaxWidthPercent = 70 }, 1280, 1280, 720) == wide,
                "The full size returns after moving back to a larger work area");
            if (output == null) return;
            // Screen-edge crops of the WPF HUD on a simulated 1280 x 720 display.
            var screen = new RectPx { Right = 1280, Bottom = 720 };
            foreach (var display in new[] { options with { MaxWidthPercent = 70, EdgeMarginPx = 16 },
                                           options with { MaxWidthPercent = 30, EdgeMarginPx = 48 },
                                           options with { Position = Corner.BottomLeft, ScalePercent = 75, EdgeMarginPx = -44 } })
            {
                bool taskbar = display.Position == Corner.BottomLeft;
                var area = taskbar ? screen with { Bottom = 672 } : screen;
                var size = Layout(display, screen.Right, area.Right, area.Bottom);
                int width = (int)Math.Ceiling(size.Width), height = (int)Math.Ceiling(size.Height);
                var (x, y) = OverlayHud.Coordinates(display.Position, area, screen, width, height, display.EdgeMarginPx);
                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(surface);
                var crop = new Canvas();
                if (taskbar)
                {
                    var bar = new Border { Width = 1280, Height = 48, Background = new SolidColorBrush(Color.FromRgb(32, 32, 36)) };
                    Canvas.SetBottom(bar, 0);
                    crop.Children.Add(bar);
                }
                var image = new Image { Source = bitmap };
                Canvas.SetLeft(image, x);
                Canvas.SetTop(image, taskbar ? y - (screen.Bottom - 180) : y);
                crop.Children.Add(image);
                DrawElement(crop, new SolidColorBrush(Color.FromRgb(51, 65, 81)),
                    taskbar ? "overlay-taskbar" : $"overlay-width-{display.MaxWidthPercent}", 180, 1280);
            }
        }
        finally { hud.Close(); Theme.Apply("Dark"); }
    }

    // Drive the real sign-in path with a virtual Windows desktop and clock.
    // No OS session calls, real delays or physical CPU access.
    private static void WelcomeScreen()
    {
        foreach (var (delay, result, tray) in new[]
        {
            (0, "apply", false), (5, "apply", true), (11, "apply", false), (30, "apply", true),
            (3600, "apply", true), (15, "skip", false), (20, "suspend", true), (30, "lock", true),
            (22, "revoked", false)
        })
        {
            var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
            var target = new TuneRequest(80, -10, -10);
            string marker = Guid.NewGuid().ToString("N");
            var now = "before";
            var journal = new SessionJournal(null, () => marker, () => "tester");
            using var seed = new IntelStub();
            new TuningSession(seed, cpu, journal, () => null).Execute(target);
            var original = SignInPlan.Approve(journal, cpu, target, seed.Probe(), now);
            marker = Guid.NewGuid().ToString("N");
            now = "this-logon";
            int waited = 0, prompts = 0, inspections = 0, visibleMs = 0;
            bool lockedAgain = false, premature = false;
            var adapter = new IntelStub();
            MainWindow window = null!;
            var services = new SignInServices(() => now, () => true,
                () => { inspections++; return new("BIOS", "test", "test"); },
                (summary, token, unverified) =>
                {
                    prompts++;
                    Check(waited == delay && !token.IsCancellationRequested && adapter.Count == 0 &&
                        summary == SignInPlan.Describe(target, true), "Prompt waits for the user's interactive desktop");
                    if (result == "skip") return Task.FromResult(false);
                    var clock = new SignInCountdown.CountdownClock();
                    bool? decision = null;
                    for (int ms = 0; ms <= 10_000 && decision == null; ms += 100)
                    {
                        visibleMs = ms;
                        decision = clock.Sample(waited * 1000L + ms, true, false);
                    }
                    Check(visibleMs == 10_000 && decision == true && adapter.Count == 0,
                        "The entire ten seconds must be visible after Welcome");
                    lockedAgain = result == "lock";
                    return Task.FromResult(decision == true);
                })
            {
                DesktopReady = () => waited >= delay && !lockedAgain,
                WaitForNextCheck = token =>
                {
                    if (lockedAgain) { lockedAgain = false; return Task.CompletedTask; }
                    if (waited >= delay) throw new InvalidOperationException("Unexpected wait after unlock");
                    premature |= adapter.Count != 0 || prompts != 0 || inspections != 0 ||
                        journal.ApprovedFor(cpu)?.Logon != now ||
                        !window.StartupNotice.Text.Contains("Waiting");
                    waited++;
                    if (waited == 12 && result == "suspend")
                        window.HandlePowerChangeAsync(PowerModes.Suspend).GetAwaiter().GetResult();
                    if (waited == 14 && result == "suspend")
                        window.HandlePowerChangeAsync(PowerModes.Resume).GetAwaiter().GetResult();
                    if (waited == delay && result == "revoked") journal.SetApproval(cpu, null);
                    return Task.CompletedTask;
                }
            };
            window = new MainWindow(new Preferences { StartInTray = tray }, true, cpu, adapter,
                simulatedJournal: journal, simulatedSignIn: services);
            window.RunSignInAsync(loadControls: !tray).GetAwaiter().GetResult();
            window.RunSignInAsync().GetAwaiter().GetResult();
            Check(!premature && waited == delay && prompts == (result == "revoked" ? 0 : 1),
                $"One reserved sign-in after {delay}s ({result})");
            bool applied = result is "apply" or "lock" or "suspend";
            Check(adapter.Count == (applied ? 2 : 0) && adapter.Last == (applied ? target : null),
                $"Only approved values after a visible countdown ({delay}s, {result})");
            Check(result == "revoked" ? journal.ApprovedFor(cpu) == null :
                journal.ApprovedFor(cpu)?.Revision == original.Revision &&
                SignInPlan.Reserve(journal, cpu, now) == null,
                "Waiting for Welcome cannot renew consent or authorize a second attempt");
            window.Close();
        }
    }

    private static void CloseDuringCountdown()
    {
        foreach (var action in new[] { "hide", "exit", "edit" })
        {
            var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
            var target = new TuneRequest(80);
            var journal = SessionJournal.Simulated();
            using var seed = new IntelStub();
            new TuningSession(seed, cpu, journal, () => null).Execute(target);
            var now = "a";
            var original = SignInPlan.Approve(journal, cpu, target, seed.Probe(), now);
            now = "b";
            var adapter = new IntelStub();
            MainWindow window = null!;
            bool opened = false, closed = false, cancelled = false;
            var services = new SignInServices(() => now, () => true, () => new("BIOS", "test", "test"),
                (_, token, _) =>
                {
                    window.Open();
                    opened = window.IsVisible && window.TrayAvailable;
                    if (action == "edit")
                    {
                        window.RefreshAsync().GetAwaiter().GetResult();
                        ((DraftField)window.ThermalRow.DataContext).Text = "81";
                    }
                    else window.Close();
                    cancelled = token.IsCancellationRequested;
                    return Task.FromResult(true); // A late countdown completion must respect cancellation.
                });
            var prefs = new Preferences { StartInTray = true };
            if (action == "exit") prefs.CloseMode = "Exit";
            window = new MainWindow(prefs, true, cpu, adapter, simulatedJournal: journal, simulatedSignIn: services)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Top = -30000, Left = -30000,
                ShowInTaskbar = false, ShowActivated = false, Opacity = 0
            };
            window.Closed += (_, _) => closed = true;
            try
            {
                window.Start();
                Check(opened && closed == (action == "exit") && window.IsVisible == (action == "edit"),
                    $"Tray and exit honor close mode during countdown ({action})");
                Check(cancelled == (action == "exit") && adapter.Count == (action == "exit" ? 0 : 1) &&
                    adapter.Last == (action == "exit" ? null : target), $"Only explicit exit cancels the countdown ({action})");
                Check(journal.ApprovedFor(cpu)?.Revision == original.Revision &&
                    SignInPlan.Reserve(journal, cpu, now) == null, "Closing cannot grant a second attempt");
                if (action == "edit")
                {
                    var field = (DraftField)window.ThermalRow.DataContext;
                    Check(field.Change == 81, "A countdown does not send or discard edits");
                    Check(!field.HasResult, "A sign-in request for 80 must not verify an unsent edit of 81");
                    field.Text = "80";
                    Check(field.Result?.Status == Outcome.Verified, "Returning to the sign-in target restores its badge");
                }
            }
            finally { if (!closed) window.Exit(); }
        }
    }

    internal sealed class IntelStub : ICpuAdapter
    {
        public TuneRequest? Last, LastRequest;
        public int Count;
        public bool Restored;
        public Capabilities Probe() => new("Intel",
            new(-250,0,Last?.Core ?? 0) { ExactOffset = Last?.Core < 0 },
            new(-250,0,Last?.Cache ?? 0) { ExactOffset = Last?.Cache < 0 },
            new(40,100,Last?.Temperature ?? 100));
        public IReadOnlyList<OperationResult> Apply(TuneRequest request)
        {
            LastRequest = request;
            Last = new(request.Temperature ?? Last?.Temperature, request.Core ?? Last?.Core, request.Cache ?? Last?.Cache);
            Count++;
            var results = new List<OperationResult>();
            if (request.Temperature != null) results.Add(new("Temperature", Outcome.Verified, "Observed"));
            if (request.Core != null) results.Add(new("Core", Outcome.Verified, "Observed", VoltageDomain.Core));
            if (request.Cache != null) results.Add(new("Cache", Outcome.Verified, "Observed", VoltageDomain.Cache));
            return results;
        }
        public bool CanRestore => Last != null;
        public IReadOnlyList<OperationResult> Restore()
        {
            Restored = true;
            Last = null;
            return [new("Core", Outcome.Verified, "Restored", VoltageDomain.Core),
                new("Cache", Outcome.Verified, "Restored", VoltageDomain.Cache)];
        }
        public void Invalidate() => Last = null;
        public void Dispose() { }
    }
}
