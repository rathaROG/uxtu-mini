using System;
using System.Collections.Generic;
using System.Numerics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace UxtuMini.Overlay;

public partial class OverlayEditor : UserControl
{
    private readonly OverlayController _controller;
    private readonly Dictionary<Metric, CheckBox> _fields = new();
    private Button? _recording;
    private Shortcut? _pendingConfirmation;
    private bool _syncing = true, _previewing;
    private OverlayOptions Current => _controller.Options;

    internal OverlayEditor(OverlayController controller)
    {
        _controller = controller;
        InitializeComponent();
        foreach (var corner in new[] { Corner.TopLeft, Corner.TopCenter, Corner.TopRight, Corner.BottomLeft, Corner.BottomRight })
        {
            var button = new Button
            {
                Content = corner switch
                {
                    Corner.TopLeft => "Top left", Corner.TopCenter => "Top center", Corner.TopRight => "Top right",
                    Corner.BottomLeft => "Bottom left", _ => "Bottom right"
                },
                Tag = corner, Margin = new Thickness(0, 3, 7, 3), Padding = new Thickness(9, 6, 9, 6),
                MinHeight = 40, FontSize = 13
            };
            button.Click += (_, _) => _controller.SetOptions(Current with { Position = corner });
            Corners.Children.Add(button);
        }

        Group(FrameFields, "Frames", (Metric.Fps, "FPS"), (Metric.OnePercent, "1% low FPS"), (Metric.PointOnePercent, "0.1% low FPS"),
            (Metric.FrameTime, "Frame time"), (Metric.Api, "Graphics API"), (Metric.FrameGraph, "Frame graph"));
        Group(CpuFields, "CPU", (Metric.CpuName, "CPU name"), (Metric.CpuTemperature, "Temperature"), (Metric.CpuLoad, "Usage"),
            (Metric.CpuClock, "Average clock"), (Metric.CpuPower, "Power"), (Metric.CpuGraph, "Power graph"));
        Group(GpuFields, "GPU", (Metric.GpuName, "GPU name"), (Metric.GpuTemperature, "Temperature"), (Metric.GpuLoad, "Usage"),
            (Metric.GpuClock, "Clock"), (Metric.GpuPower, "Power"), (Metric.Vram, "VRAM"), (Metric.GpuGraph, "Power graph"));
        Group(SystemFields, "System", (Metric.Memory, "RAM"), (Metric.Charge, "Battery charge"),
            (Metric.BatteryTime, "Time left"), (Metric.BatteryPower, "Battery power"));
        // The window keeps one editor for the controller's lifetime, even
        // while another page is open or the main window is in the tray.
        _controller.Changed += Status;
        _controller.SettingsChanged += Sync;
        IsEnabledChanged += (_, _) => { if (!IsEnabled) EndRecording(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) EndRecording(); };
        Sync();
    }

    private void Group(Panel row, string name, params (Metric Metric, string Label)[] fields)
    {
        foreach (var (metric, label) in fields)
        {
            var field = new CheckBox { Content = label };
            string? detail = metric switch
            {
                Metric.OnePercent or Metric.PointOnePercent => $"{label} over the last 5 seconds",
                Metric.FrameGraph => "Frame time graph",
                Metric.BatteryTime => "Estimated battery time left",
                _ => null
            };
            field.ToolTip = detail;
            AutomationProperties.SetName(field, detail ?? (metric is Metric.CpuName or Metric.GpuName ? label : $"{name} {label}"));
            field.Click += (_, _) =>
            {
                var selected = field.IsChecked == true ? Current.Readings | metric : Current.Readings & ~metric;
                if (selected == Metric.None) { field.IsChecked = true; return; }
                _controller.SetOptions(Current with { Readings = selected });
            };
            row.Children.Add(field);
            _fields[metric] = field;
        }
    }

    private void SelectGpu(object sender, RoutedEventArgs e) =>
        _controller.SetOptions(Current with { DedicatedGpuOnly = DedicatedGpu.IsChecked == true });

    private void Status()
    {
        bool shown = _controller.IsVisible && !_controller.ContentsHidden;
        int count = BitOperations.PopCount((uint)Current.Readings);
        ReadingsSummary.Text = $"Readings  ·  {count}";
        OverlaySwitch.IsChecked = shown;
        if (!shown || Current.GlobalShortcuts) _previewing = false;
        PreviewButton.Visibility = Current.Enabled && !Current.GlobalShortcuts && (!shown || _previewing)
            ? Visibility.Visible : Visibility.Collapsed;
        PreviewButton.Content = _previewing ? "End preview" : "Preview";
        Feedback.Text = _controller.Error ?? "";
        Feedback.Visibility = _controller.Error == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Sync()
    {
        _syncing = true;
        Enable.IsChecked = Current.GlobalShortcuts;
        AtStartup.IsChecked = Current.ShowOnStartup;
        DedicatedGpu.IsChecked = Current.DedicatedGpuOnly;
        if (!Current.ShortcutsEnabled) EndRecording();
        WindowRow.Visibility = ContentsRow.Visibility = Current.GlobalShortcuts ? Visibility.Visible : Visibility.Collapsed;
        UpdateShortcut(WindowKey);
        UpdateShortcut(ContentsKey);
        WidthLimit.Value = Current.MaxWidthPercent;
        EdgeMargin.Value = Current.EdgeMarginPx;
        Scale.Value = Current.ScalePercent;
        Alpha.Value = Current.OpacityPercent;
        Refresh.Value = Current.RefreshMs;
        foreach (Button button in Corners.Children)
        {
            bool selected = (Corner)button.Tag == Current.Position;
            button.SetResourceReference(StyleProperty, selected ? "Primary" : typeof(Button));
            AutomationProperties.SetItemStatus(button, selected ? "Selected" : "");
        }
        foreach (var (metric, field) in _fields) field.IsChecked = Current.Readings.HasFlag(metric);
        _syncing = false;
        Status();
    }

    private void Preview(object sender, RoutedEventArgs e)
    {
        _previewing = !_previewing;
        _controller.Preview(_previewing);
    }

    private void ToggleOverlay(object sender, RoutedEventArgs e)
    {
        if (_controller.ContentsHidden) _controller.ToggleContents();
        else _controller.Toggle();
        Sync();
    }

    private void ChangeBehavior(object sender, RoutedEventArgs e) =>
        _controller.SetOptions(Current with { GlobalShortcuts = Enable.IsChecked == true, ShowOnStartup = AtStartup.IsChecked == true });

    private void Adjust(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing) return;
        _controller.SetOptions(Current with
        {
            MaxWidthPercent = (int)Math.Round(WidthLimit.Value),
            EdgeMarginPx = (int)Math.Round(EdgeMargin.Value),
            ScalePercent = (int)Math.Round(Scale.Value),
            OpacityPercent = (int)Math.Round(Alpha.Value),
            RefreshMs = (int)Math.Round(Refresh.Value)
        });
    }

    private void Compact(object sender, RoutedEventArgs e) => _controller.SetOptions(Current with { Readings = Metric.Default });

    private void ResetDisplay(object sender, RoutedEventArgs e)
    {
        EndRecording();
        var defaults = new OverlayOptions();
        _controller.SetOptions(Current with
        {
            Position = defaults.Position, ScalePercent = defaults.ScalePercent,
            MaxWidthPercent = defaults.MaxWidthPercent, EdgeMarginPx = defaults.EdgeMarginPx,
            OpacityPercent = defaults.OpacityPercent, RefreshMs = defaults.RefreshMs
        });
    }

    private void UpdateShortcut(Button button)
    {
        string text = button == _recording ? "Press keys…" :
            button == WindowKey ? Current.VisibilityShortcut : Current.ContentsShortcut;
        button.Content = text;
        AutomationProperties.SetItemStatus(button, text);
    }

    private void Record(object sender, RoutedEventArgs e)
    {
        if (!Current.ShortcutsEnabled) return;
        var button = (Button)sender;
        if (_recording == button) { EndRecording(); return; }
        // Moving focus raises LostKeyboardFocus on the previous shortcut synchronously.
        if (!button.Focus()) return;
        _recording = button;
        _controller.CaptureShortcut(true);
        UpdateShortcut(button);
    }

    private void CancelRecording(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender == _recording) EndRecording();
    }

    private void EndRecording()
    {
        if (_recording is not { } button) return;
        _recording = null;
        _pendingConfirmation = null;
        ShortcutError.Visibility = Visibility.Collapsed;
        UpdateShortcut(button);
        _controller.CaptureShortcut(false);
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (_recording != sender) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        e.Handled = key != Key.Tab;
        if (key is Key.Escape or Key.Tab) { EndRecording(); return; }
        // Auto-repeat must never count as a second press. Allow re-pressing
        // Shift between two Shift+Fn combinations.
        if (e.IsRepeat || key is Key.LeftShift or Key.RightShift) return;
        var pending = _pendingConfirmation;
        _pendingConfirmation = null;
        ShortcutError.Visibility = Visibility.Collapsed;
        var shortcut = new Shortcut(Keyboard.Modifiers, key);
        if (!shortcut.IsAllowed) return;
        bool window = sender == WindowKey;
        Shortcut.TryParse(window ? Current.ContentsShortcut : Current.VisibilityShortcut, out var other);
        if (shortcut == other)
        {
            ShortcutError.Text = "Choose two different shortcuts.";
            ShortcutError.Visibility = Visibility.Visible;
            return;
        }
        if (shortcut.RequiresConfirmation && shortcut != pending)
        {
            _pendingConfirmation = shortcut;
            ShortcutError.Text = $"{shortcut} will be global. Press it again to confirm, or add Ctrl or Alt.";
            ShortcutError.Visibility = Visibility.Visible;
            return;
        }
        _controller.SetOptions(window
            ? Current with { VisibilityShortcut = shortcut.ToString() }
            : Current with { ContentsShortcut = shortcut.ToString() });
        EndRecording();
    }
}
