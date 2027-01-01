using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using LibreHardwareMonitor.Hardware;
using UxtuMini.Core;

namespace UxtuMini.Overlay;

internal sealed record SensorData
{
    internal string CpuLabel { get; init; } = "CPU";
    internal string? GpuName { get; init; }
    internal string? GpuId { get; init; }
    internal double? MemoryTotal { get; init; }
    internal double? VramTotal { get; init; }
    internal bool Charging { get; init; }
    internal Dictionary<Metric, double?> Values { get; init; } = new();
    internal double? this[Metric metric] => Values.GetValueOrDefault(metric);

    internal static readonly SensorData Empty = new();
    internal static readonly SensorData Demo = new()
    {
        CpuLabel = "Tctl", GpuName = "Demo GPU", GpuId = "demo", MemoryTotal = 32, VramTotal = 8,
        Values =
        {
            [Metric.CpuTemperature] = 62, [Metric.CpuLoad] = 43, [Metric.CpuPower] = 36,
            [Metric.CpuClock] = 3875, [Metric.GpuTemperature] = 66, [Metric.GpuLoad] = 92,
            [Metric.GpuPower] = 104, [Metric.GpuClock] = 1850, [Metric.Vram] = 5.2,
            [Metric.Memory] = 14.6, [Metric.Charge] = 68, [Metric.BatteryTime] = 4840,
            [Metric.BatteryPower] = 23
        }
    };
}

/// <summary>One worker accesses LibreHardwareMonitor. No UI dispatch while holding the tuning gate.</summary>
internal sealed class SensorMonitor : IDisposable
{
    private Computer? _computer;
    private Task _worker = Task.CompletedTask;
    internal volatile Func<int?>? PackageTemperature;
    private sealed record Selection(Metric Groups, bool DedicatedOnly, bool Temperature = false);
    private sealed record Sample(Selection Selection, SensorData Data, long Time);
    private volatile Selection _requested = new(Metric.None, false);
    private volatile Sample? _last;
    private readonly Dictionary<IHardware, bool> _dedicated = new(ReferenceEqualityComparer.Instance);
    private volatile string? _error;
    private long _nextPoll;

    // A previous poll can finish while the user is switching the GPU source.
    public SensorData Latest => _last is { } sample && ReferenceEquals(sample.Selection, _requested) &&
        Environment.TickCount64 - sample.Time <= 3000 ? sample.Data : SensorData.Empty;
    public string? Error => _error;

    public void Request(Metric readings, bool dedicatedOnly = false)
    {
        Metric groups = Metric.None;
        if ((readings & Metric.Cpu & ~Metric.CpuName) != 0) groups |= Metric.Cpu;
        if ((readings & Metric.Gpu) != 0) groups |= Metric.Gpu;
        if ((readings & Metric.Memory) != 0) groups |= Metric.Memory;
        if ((readings & Metric.Battery) != 0) groups |= Metric.Battery;

        dedicatedOnly &= (groups & Metric.Gpu) != 0;
        var selection = _requested;
        bool temperature = readings.HasFlag(Metric.CpuTemperature);
        if (selection.Groups != groups || selection.DedicatedOnly != dedicatedOnly || selection.Temperature != temperature)
        {
            _requested = selection = new(groups, dedicatedOnly, temperature);
            _nextPoll = 0;
            _error = null;
            if (groups == Metric.None)
            {
                _last = null;
                _worker = _worker.ContinueWith(_ => Read(selection), TaskScheduler.Default);
            }
        }

        if (groups == Metric.None || !_worker.IsCompleted || Environment.TickCount64 < _nextPoll) return;
        _nextPoll = Environment.TickCount64 + (_error == null ? 1000 : 5000);
        _worker = Task.Run(() => Read(selection));
    }

    private void Read(Selection selection)
    {
        var groups = selection.Groups;
        if (groups == Metric.None) HardwareAccess.Gate.Wait();
        else if (!HardwareAccess.Gate.Wait(0)) return;
        try
        {
            if (groups == Metric.None)
            {
                Close();
                return;
            }
            if (!ReferenceEquals(_requested, selection)) return;
            bool cpu = groups.HasFlag(Metric.Cpu), gpu = groups.HasFlag(Metric.Gpu),
                memory = groups.HasFlag(Metric.Memory), battery = groups.HasFlag(Metric.Battery);
            // LHM 0.9.6 discovers Intel graphics through its CPU group.
            bool discoverCpu = cpu || gpu;
            if (_computer == null || _computer.IsCpuEnabled != discoverCpu || _computer.IsGpuEnabled != gpu ||
                _computer.IsMemoryEnabled != memory || _computer.IsBatteryEnabled != battery)
            {
                Close();
                _computer = new Computer
                {
                    IsCpuEnabled = discoverCpu, IsGpuEnabled = gpu, IsMemoryEnabled = memory, IsBatteryEnabled = battery
                };
                _computer.Open();
            }

            var available = new List<IHardware>();
            bool failed = false;
            foreach (var hardware in _computer.Hardware)
            {
                if (!cpu && hardware.HardwareType == HardwareType.Cpu) continue;
                try
                {
                    hardware.Update();
                    available.Add(hardware);
                }
                catch (Exception ex) { failed = true; Trace.WriteLine(ex.Message); }
            }

            var data = ReadValues(available, battery, selection.DedicatedOnly, IsDedicated,
                selection.Temperature ? PackageTemperature : null);
            if (!ReferenceEquals(_requested, selection)) return;
            _last = new(selection, data, Environment.TickCount64);
            _error = failed ? "Some hardware readings are unavailable." : null;
        }
        catch (Exception ex)
        {
            Trace.WriteLine(ex.Message);
            Close();
            _last = null;
            if (!ReferenceEquals(_requested, selection)) return;
            _error = "Sensors unavailable. Check hardware monitoring access.";
            // LHM may fail while opening an unrelated device. Keep a read-only
            // package sample available to the UI without retaining stale GPU data.
            if (selection.Temperature && PackageTemperature is { } read)
            {
                var data = ReadValues([], false, false, _ => false, read);
                if (data[Metric.CpuTemperature] != null && ReferenceEquals(_requested, selection))
                {
                    _last = new(selection, data, Environment.TickCount64);
                    _error = "Some hardware readings are unavailable.";
                }
            }
        }
        finally { HardwareAccess.Gate.Release(); }
    }

    private bool IsDedicated(IHardware gpu)
    {
        if (!_dedicated.TryGetValue(gpu, out bool result))
            _dedicated[gpu] = result = DedicatedGpu.IsDedicated(gpu);
        return result;
    }

    internal static SensorData ReadValues(List<IHardware> hardware, bool battery,
        bool dedicatedOnly, Func<IHardware, bool> isDedicated, Func<int?>? packageTemperature = null)
    {
        var cpu = hardware.Find(h => h.HardwareType == HardwareType.Cpu);
        var ram = hardware.Find(h => h.HardwareType == HardwareType.Memory);
        var pack = hardware.Find(h => h.HardwareType == HardwareType.Battery);
        // Rank and display the same validated sample. An idle card outranks missing load.
        var (gpu, gpuLoad) = hardware.Where(h => h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
            .Where(h => !dedicatedOnly || isDedicated(h))
            .Select(h => (Card: h, Load: Value(h, SensorType.Load, "GPU Core", "D3D 3D")))
            .OrderByDescending(sample => sample.Load).FirstOrDefault();

        var (label, temperature) = Temperature(cpu?.Sensors ?? []);
        // Some new Intel models are still unknown to LHM 0.9.6.
        if (temperature == null && packageTemperature?.Invoke() is int degrees and > 0 and < 150)
            (label, temperature) = ("Package", degrees);
        double? memoryUsed = Value(ram, SensorType.Data, "Memory Used");
        PowerStatus status = default;
        bool present = battery && GetSystemPowerStatus(out status) && status.BatteryFlag != 255 &&
            (status.BatteryFlag & 128) == 0;
        double? rate = Value(pack, SensorType.Power, "Discharge Rate", "Charge Rate", "Power");
        return new SensorData
        {
            CpuLabel = label,
            GpuName = gpu?.Name,
            GpuId = gpu?.Identifier.ToString(),
            VramTotal = Value(gpu, SensorType.SmallData, "GPU Memory Total", "D3D Dedicated Memory Total") / 1024,
            MemoryTotal = memoryUsed + Value(ram, SensorType.Data, "Memory Available"),
            Charging = present && (status.BatteryFlag & 8) != 0,
            Values =
            {
                [Metric.CpuTemperature] = temperature,
                [Metric.CpuLoad] = Value(cpu, SensorType.Load, "CPU Total", "Total"),
                [Metric.CpuPower] = Value(cpu, SensorType.Power, "CPU Package", "Package", "CPU PPT", "Package (SMU)", "CPU PPT (SMU)"),
                [Metric.CpuClock] = cpu?.Sensors.Where(s => s.SensorType == SensorType.Clock &&
                    s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase) && s.Value is > 0 and < float.PositiveInfinity)
                    .Average(s => (double?)s.Value),
                [Metric.GpuTemperature] = Value(gpu, SensorType.Temperature, "GPU Core", "Core", "GPU", "GPU Temperature"),
                [Metric.GpuLoad] = gpuLoad,
                [Metric.GpuPower] = Value(gpu, SensorType.Power, "GPU Package", "GPU Power", "GPU Core",
                    "GPU Board Power", "GPU Total", "GPU PPT"),
                [Metric.GpuClock] = Value(gpu, SensorType.Clock, "GPU Core", "Core"),
                [Metric.Vram] = Value(gpu, SensorType.SmallData, "GPU Memory Used", "D3D Dedicated Memory Used") / 1024,
                [Metric.Memory] = memoryUsed,
                [Metric.Charge] = present && status.Percent <= 100 ? status.Percent : null,
                [Metric.BatteryTime] = present && status.SecondsLeft > 0 ? status.SecondsLeft : null,
                [Metric.BatteryPower] = present && rate.HasValue ? Math.Abs(rate.Value) : null
            }
        };
    }

    private static (string Label, double? Temperature) Temperature(ISensor[] sensors)
    {
        var values = sensors.Where(s => s.SensorType == SensorType.Temperature && s.Value is > 0 and < 150).ToArray();
        var tctl = values.FirstOrDefault(s => s.Name.Contains("Tctl", StringComparison.OrdinalIgnoreCase));
        if (tctl != null) return ("Tctl", tctl.Value);
        var package = values.FirstOrDefault(s => s.Name is "CPU Package" or "Package");
        if (package != null) return ("Package", package.Value);
        var die = values.FirstOrDefault(s => s.Name.Equals("Core (Tdie)", StringComparison.OrdinalIgnoreCase));
        if (die != null) return ("Tdie", die.Value);
        double? hottest = values.Where(s => s.Name is "Core Max" || s.Name.StartsWith("CPU Core #", StringComparison.Ordinal)
                || s.Name.StartsWith("Core #", StringComparison.Ordinal))
            .Where(s => !s.Name.Contains("Distance", StringComparison.OrdinalIgnoreCase))
            .Max(s => (double?)s.Value);
        return hottest.HasValue ? ("Hottest core", hottest) : ("CPU", null);
    }

    private static double? Value(IHardware? component, SensorType type, params string[] labels)
    {
        if (component == null) return null;
        var sensors = component.Sensors;
        foreach (var label in labels)
        foreach (var sensor in sensors)
        {
            if (sensor.SensorType != type || !sensor.Name.Equals(label, StringComparison.OrdinalIgnoreCase)
                || sensor.Value is not float value || !float.IsFinite(value)) continue;

            // D3D samples GPU time and wall time separately. Allow up to 10% counter
            // skew at saturation, but never let an overshoot outrank a true 100%.
            if (type == SensorType.Load && label == "D3D 3D" && value is > 100 and <= 110) return 100;
            if (Valid(value)) return value;
        }
        return null;

        // A bad first sensor must not hide a valid fallback on the same device.
        bool Valid(float value) => type switch
        {
            SensorType.Load => value is >= 0 and <= 100,
            SensorType.Temperature => value is > 0 and < 150,
            SensorType.Clock => value > 0,
            SensorType.Power when component.HardwareType == HardwareType.Battery => true, // Signed charge rate.
            _ => value >= 0
        };
    }

    private void Close()
    {
        _dedicated.Clear();
        try { _computer?.Close(); }
        catch (Exception ex) { Trace.WriteLine(ex.Message); }
        _computer = null;
    }

    public void Dispose()
    {
        Request(Metric.None);
        _worker.Wait(TimeSpan.FromSeconds(2));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte Ac, BatteryFlag, Percent, Saver;
        public int SecondsLeft, SecondsFull;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);
}
