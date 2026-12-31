using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace UxtuMini.Overlay;

public sealed class OverlayController : IDisposable
{
    private readonly Window _owner;
    private readonly string _cpuName;
    private readonly bool _simulation;
    private readonly DispatcherTimer _timer;
    private readonly SensorMonitor? _sensors;
    private readonly FrameMonitor? _frames;
    private Shortcuts? _shortcuts;
    private OverlayHud? _hud;
    private string? _shortcutError;
    private bool _mainVisible, _started, _disposed, _capturing;
    private long _nextRender;
    private IntPtr _foreground;

    public OverlayOptions Options { get; private set; }
    public bool IsVisible { get; private set; }
    public bool ContentsHidden { get; private set; }
    public string TemperatureText { get; private set; } = "CPU  ·  —";
    public string? Error { get; private set; }
    public event Action? Changed;
    public event Action? SettingsChanged;

    public OverlayController(Window owner, OverlayOptions options, bool simulation, string cpuName)
    {
        _owner = owner;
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

    internal void SetEnabled(bool enabled) => SetOptions(Options with { Enabled = enabled });

    public void Toggle() => Preview(!IsVisible);

    internal void Preview(bool visible)
    {
        if (_disposed || !Options.Enabled) return;
        IsVisible = visible;
        ContentsHidden = false;
        Configure();
    }

    internal void ToggleContents()
    {
        if (_disposed || !Options.Enabled || !IsVisible) return;
        ContentsHidden = !ContentsHidden;
        Configure();
    }

    internal void SetOptions(OverlayOptions requested)
    {
        if (_disposed) return;
        var previous = Options;
        Options = requested.Normalize();
        if (previous == Options) return;
        if (previous.Enabled != Options.Enabled)
        {
            // Explicit enable shows the HUD now. ShowOnStartup only governs the next launch.
            IsVisible = Options.Enabled;
            ContentsHidden = false;
            _capturing = false;
        }
        SettingsChanged?.Invoke();
        Configure(previous.ShortcutsEnabled != Options.ShortcutsEnabled ||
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
                _shortcuts ??= new Shortcuts(_owner, Toggle, ToggleContents);
                _shortcutError = _shortcuts.Register(Options, IsVisible);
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

    private bool ShowData => Options.Enabled && IsVisible && !ContentsHidden;
    private bool NeedsFrames => ShowData && (Options.Readings & Metric.Frames) != 0;

    private void Schedule()
    {
        if (!_started) return;
        _timer.Stop();
        if (!ShowData)
        {
            _hud?.Hide();
            _hud?.ResetFrames();
            _foreground = IntPtr.Zero;
        }
        _frames?.SetEnabled(NeedsFrames);
        _nextRender = 0;
        Tick(null, EventArgs.Empty);
        if (!ShowData && !_mainVisible) return;
        if (!ShowData) _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Start();
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (_disposed) return;
        Metric selected = ShowData ? Options.Readings : Metric.None;
        _sensors?.Request(selected | (_mainVisible ? Metric.CpuTemperature : Metric.None), Options.DedicatedGpuOnly);
        SensorData sensors = _simulation ? SensorData.Demo : _sensors!.Latest;
        string? error = !Options.Enabled ? null :
            _shortcutError ?? (NeedsFrames ? _frames?.Error : null) ?? _sensors?.Error;
        string temperature = sensors[Metric.CpuTemperature] is double t ? $"{sensors.CpuLabel}  ·  {t:0} °C" : "CPU  ·  —";
        if (Error != error || TemperatureText != temperature)
        {
            Error = error;
            TemperatureText = temperature;
            Changed?.Invoke();
        }
        if (!ShowData) return;

        var foreground = _simulation ? new WindowInteropHelper(_owner).Handle : GetForegroundWindow();
        _hud ??= new OverlayHud(_cpuName);
        if (_foreground != foreground)
        {
            _foreground = foreground;
            _frames?.SetForeground(0);
            _hud.ResetFrames();
            _nextRender = 0;
        }
        if (NeedsFrames && !_simulation)
        {
            GetWindowThreadProcessId(foreground, out int pid);
            _frames!.SetForeground(pid == Environment.ProcessId ? 0 : pid);
        }

        if (Environment.TickCount64 >= _nextRender)
        {
            _nextRender = Environment.TickCount64 + Options.RefreshMs;
            string? api = null;
            FrameSample? frames = null;
            if (_simulation) { frames = new FrameSample(144, 1000d / 144, 110, 93); api = "DXGI"; }
            else if (NeedsFrames) frames = _frames!.Snapshot(out api);
            _hud.Update(Options, sensors, frames, api);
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
