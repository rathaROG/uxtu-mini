using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace UxtuMini.Overlay;

public sealed class OverlayController : IDisposable
{
    private static readonly FrameSample DemoFrames = new(144, 1000d / 144, 110, 93)
    {
        PeakFrameTimesMs = [7.1, 7.3, 7, 7.2, 8.5, 7, 7.3, 7, 10.8, 7.4, 7, 7.2]
    };
    private readonly Window _owner;
    private readonly WindowInteropHelper _ownerWindow;
    private readonly string _cpuName;
    private readonly bool _simulation;
    private readonly DispatcherTimer _timer;
    private readonly SensorMonitor? _sensors;
    private readonly FrameMonitor? _frames;
    private Shortcuts? _shortcuts;
    private OverlayHud? _hud;
    private string? _shortcutError;
    private bool _mainVisible, _editorVisible, _started, _disposed, _capturing;
    private OverlayOptions? _compactView;
    private long _nextRender;
    private IntPtr _foreground;

    public OverlayOptions Options { get; private set; }
    public bool IsVisible { get; private set; }
    internal bool IsCompactView => _compactView != null;
    internal bool CanToggleView => Options.Readings != Metric.Default;
    internal bool ViewShortcutEnabled => IsVisible && Options.ShortcutsEnabled && CanToggleView && !_capturing;
    internal OverlayOptions DisplayOptions => _compactView ?? Options;
    internal bool IsSample { get; private set; }
    internal Metric LiveReadings => IsVisible && !IsSample ? DisplayOptions.Readings : Metric.None;
    public string TemperatureLabel { get; private set; } = "CPU";
    public string TemperatureText { get; private set; } = "—";
    public string? Error { get; private set; }
    public event Action? Changed;
    public event Action? SettingsChanged;

    internal Action<CancellationToken> SimulatedTraceStart
    {
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_simulation) _frames = new FrameMonitor(value);
        }
    }

    public OverlayController(Window owner, OverlayOptions options, bool simulation, string cpuName)
    {
        _owner = owner;
        _ownerWindow = new WindowInteropHelper(owner);
        _cpuName = cpuName;
        Options = options.Normalize();
        _simulation = simulation;
        if (!simulation)
        {
            _sensors = new SensorMonitor();
            _frames = new FrameMonitor();
        }

        _timer = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher);
        _timer.Tick += Tick;
        _owner.Activated += OwnerActivationChanged;
        _owner.Deactivated += OwnerActivationChanged;
    }

    public void Start()
    {
        if (_started || _disposed) return;
        _started = true;
        _frames?.ReclaimOrphan();

        IsVisible = Options.Enabled && Options.ShowOnStartup;
        Configure();
    }

    public UserControl CreateEditor() => new OverlayEditor(this);

    internal void SetPackageTemperature(Func<int?>? read)
    {
        if (_sensors != null) _sensors.PackageTemperature = read;
    }

    internal void RecheckSensors()
    {
        if (_disposed) return;
        _sensors?.Request(Metric.None);
        Schedule();
    }

    public void SetMainVisible(bool visible)
    {
        if (_disposed || visible == _mainVisible) return;
        _mainVisible = visible;
        Schedule();
    }

    internal void SetEditorVisible(bool visible)
    {
        if (_disposed || _editorVisible == visible) return;
        _editorVisible = visible;
        if (IsVisible) Schedule();
    }

    private void OwnerActivationChanged(object? sender, EventArgs e)
    {
        // Clear sample values immediately on Alt+Tab, even at a five-second refresh.
        if (!_disposed && IsVisible && _editorVisible) Schedule();
    }

    internal bool ShouldSample(IntPtr foreground) =>
        IsVisible && _mainVisible && _editorVisible && foreground != IntPtr.Zero &&
        foreground == _ownerWindow.Handle && (_simulation || _owner.IsActive);

    internal void SetEnabled(bool enabled) => SetOptions(Options with { Enabled = enabled });

    public void Toggle()
    {
        if (_disposed || !Options.Enabled) return;
        IsVisible = !IsVisible;
        _compactView = null;
        Configure();
    }

    internal void ToggleView()
    {
        if (_disposed || !ViewShortcutEnabled) return;
        // Switching views never edits the saved selection or affects visibility.
        _compactView = IsCompactView ? null : Options with { Readings = Metric.Default };
        Configure(registerKeys: false);
    }

    internal void SetOptions(OverlayOptions requested)
    {
        if (_disposed) return;
        var previous = Options;
        bool viewShortcut = ViewShortcutEnabled;
        Options = requested.Normalize();
        if (previous == Options) return;
        if (previous.Enabled != Options.Enabled)
        {
            // Explicit enable shows the HUD now. ShowOnStartup only governs the next launch.
            IsVisible = Options.Enabled;
            _capturing = false;
        }
        if (IsCompactView)
            _compactView = Options.ShortcutsEnabled && previous.Readings == Options.Readings
                ? Options with { Readings = Metric.Default } : null;
        SettingsChanged?.Invoke();
        Configure(viewShortcut != ViewShortcutEnabled || previous.ShortcutsEnabled != Options.ShortcutsEnabled ||
                  previous.VisibilityShortcut != Options.VisibilityShortcut ||
                  previous.ContentsShortcut != Options.ContentsShortcut);
    }

    internal void CaptureShortcut(bool capturing)
    {
        if (_disposed || !Options.Enabled || _capturing == capturing) return;
        _capturing = capturing;
        if (capturing) _shortcuts?.Clear();
        else Configure();
    }

    private void Configure(bool registerKeys = true)
    {
        if (!_started || _disposed) return;
        if (registerKeys && !_simulation && !_capturing)
        {
            if (Options.ShortcutsEnabled)
            {
                _shortcuts ??= new Shortcuts(_owner, Toggle, ToggleView);
                _shortcutError = _shortcuts.Register(Options, ViewShortcutEnabled);
            }
            else
            {
                _shortcuts?.Dispose();
                _shortcuts = null;
                _shortcutError = null;
            }
        }
        Schedule();
        Changed?.Invoke();
    }

    private void Schedule()
    {
        if (!_started) return;
        _timer.Stop();
        if (!IsVisible)
        {
            _hud?.Hide();
            _hud?.ResetFrames();
            _foreground = IntPtr.Zero;
        }
        _nextRender = 0;
        Tick(null, EventArgs.Empty);
        if (!IsVisible && !_mainVisible) return;
        if (!IsVisible) _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Start();
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (_disposed) return;
        var foreground = !IsVisible ? IntPtr.Zero : _simulation ? _ownerWindow.Handle : GetForegroundWindow();
        bool sample = ShouldSample(foreground);
        if (sample != IsSample)
        {
            // Updating the sample badge rebuilds the strip, clearing all graph histories.
            IsSample = sample;
            _nextRender = 0;
        }
        Metric selected = LiveReadings;
        bool showFrames = IsVisible && (DisplayOptions.Readings & Metric.Frames) != 0;
        bool needsFrames = showFrames && !sample;
        _frames?.SetEnabled(showFrames, sample);
        _sensors?.Request(selected | (_mainVisible ? Metric.CpuTemperature : Metric.None), Options.DedicatedGpuOnly);
        SensorData sensors = _simulation ? SensorData.Demo : _sensors!.Latest;
        string? error = !Options.Enabled ? null :
            _shortcutError ?? (showFrames ? _frames?.Error : null) ?? _sensors?.Error;
        var (label, temperature) = sensors[Metric.CpuTemperature] is double t
            ? (sensors.CpuLabel, $"{t:0} °C") : ("CPU", "—");
        if (Error != error || TemperatureLabel != label || TemperatureText != temperature)
        {
            Error = error;
            TemperatureLabel = label;
            TemperatureText = temperature;
            Changed?.Invoke();
        }
        if (!IsVisible) return;

        _hud ??= new OverlayHud(_cpuName);
        if (_foreground != foreground)
        {
            _foreground = foreground;
            _frames?.SetForeground(0);
            _hud.ResetFrames();
            _nextRender = 0;
        }
        if (needsFrames && !_simulation)
        {
            GetWindowThreadProcessId(foreground, out int pid);
            _frames!.SetForeground(pid == Environment.ProcessId ? 0 : pid);
        }

        if (Environment.TickCount64 >= _nextRender)
        {
            _nextRender = Environment.TickCount64 + Options.RefreshMs;
            string? api = null;
            FrameSample? frames = null;
            if (sample || _simulation) { frames = DemoFrames; api = "DXGI"; }
            else if (needsFrames) frames = _frames!.Snapshot(out api, selected);
            _hud.Update(DisplayOptions, sample ? SensorData.Demo : sensors, frames, api, sample);
            if (!_simulation && !_hud.IsVisible) _hud.Show();
        }
        if (!_simulation) _hud.Place(foreground);
        // Check for Alt+Tab and monitor changes promptly, including with a long display interval.
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_nextRender - Environment.TickCount64, 16, 250));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _owner.Activated -= OwnerActivationChanged;
        _owner.Deactivated -= OwnerActivationChanged;
        _timer.Stop();
        _timer.Tick -= Tick;
        _shortcuts?.Dispose();
        _hud?.Close();
        _frames?.Dispose();
        _sensors?.Dispose();
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out int pid);
}
