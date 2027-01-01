using LibreHardwareMonitor.Hardware;
using UxtuMini.Overlay;

internal static class GpuReadingsCases
{
    // Pure sensor snapshots. Nothing in these doubles can open or update a device.
    private abstract class Element : IElement
    {
        public void Accept(IVisitor visitor) => throw new NotSupportedException();
        public void Traverse(IVisitor visitor) => throw new NotSupportedException();
    }

    private sealed class Adapter(HardwareType type, string id, string name, ISensor[] sensors) : Element, IHardware
    {
        public HardwareType HardwareType => type;
        public Identifier Identifier { get; } = new("gpu-test", id);
        public string Name { get; set; } = name;
        public ISensor[] Sensors => sensors;
        public IHardware Parent => throw new NotSupportedException();
        public IHardware[] SubHardware => [];
        public IDictionary<string, string> Properties => throw new NotSupportedException();
        public event SensorEventHandler SensorAdded { add { } remove { } }
        public event SensorEventHandler SensorRemoved { add { } remove { } }
        public string GetReport() => throw new NotSupportedException();
        public void Update() => throw new NotSupportedException();
    }

    private sealed class Reading(SensorType type, string name, float? value) : Element, ISensor
    {
        public SensorType SensorType => type;
        public string Name { get; set; } = name;
        public float? Value => value;
        public IControl Control => throw new NotSupportedException();
        public IHardware Hardware => throw new NotSupportedException();
        public Identifier Identifier => throw new NotSupportedException();
        public int Index => 0;
        public bool IsDefaultHidden => false;
        public float? Max => null;
        public float? Min => null;
        public IReadOnlyList<IParameter> Parameters => [];
        public IEnumerable<SensorValue> Values => [];
        public TimeSpan ValuesTimeWindow { get; set; }
        public void ResetMin() => throw new NotSupportedException();
        public void ResetMax() => throw new NotSupportedException();
        public void ClearValues() => throw new NotSupportedException();
    }

    private static ISensor Sensor(SensorType type, string name, float? value) => new Reading(type, name, value);
    private static IHardware Card(HardwareType type, string id, string name, params ISensor[] sensors) =>
        new Adapter(type, id, name, sensors);

    internal static int Run()
    {
        int count = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            count++;
        }

        var integrated = Card(HardwareType.GpuIntel, "0", "Integrated",
            Sensor(SensorType.Load, "D3D 3D", 96),
            Sensor(SensorType.Temperature, "GPU Core", 78),
            Sensor(SensorType.Clock, "GPU Core", 1400),
            Sensor(SensorType.Power, "GPU Package", 29),
            Sensor(SensorType.SmallData, "D3D Dedicated Memory Used", 256),
            Sensor(SensorType.SmallData, "D3D Dedicated Memory Total", 512));
        var idle = Card(HardwareType.GpuNvidia, "1", "Discrete idle",
            Sensor(SensorType.Load, "GPU Core", 0),
            Sensor(SensorType.Temperature, "GPU Core", 37),
            Sensor(SensorType.Clock, "GPU Core", 210),
            Sensor(SensorType.Power, "GPU Power", 6),
            Sensor(SensorType.SmallData, "GPU Memory Used", 1024),
            Sensor(SensorType.SmallData, "GPU Memory Total", 8192));
        var busy = Card(HardwareType.GpuAmd, "2", "Discrete busy",
            Sensor(SensorType.Load, "GPU Core", 72),
            Sensor(SensorType.Temperature, "GPU Core", 65),
            Sensor(SensorType.SmallData, "GPU Memory Used", 3584),
            Sensor(SensorType.SmallData, "GPU Memory Total", 12288));
        var missing = Card(HardwareType.GpuIntel, "3", "Discrete asleep",
            Sensor(SensorType.Load, "GPU Core", null),
            Sensor(SensorType.Temperature, "GPU Core", float.NaN));

        SensorData Read(bool dedicatedOnly, params IHardware[] devices) =>
            SensorMonitor.ReadValues([.. devices], false, dedicatedOnly, h => !ReferenceEquals(h, integrated));
        static bool From(SensorData data, IHardware gpu) =>
            data.GpuId == gpu.Identifier.ToString() && data.GpuName == gpu.Name;
        static bool NoNumbers(SensorData data) =>
            data[Metric.GpuLoad] == null && data[Metric.GpuTemperature] == null &&
            data[Metric.GpuClock] == null && data[Metric.GpuPower] == null &&
            data[Metric.Vram] == null && data.VramTotal == null;

        var cpu = Card(HardwareType.Cpu, "4", "fixture", Sensor(SensorType.Temperature, "CPU Package", 56));
        var existing = SensorMonitor.ReadValues([cpu], false, false, _ => false,
            () => throw new Exception("An available LHM reading must take priority."));
        Check(existing[Metric.CpuTemperature] == 56 && existing.CpuLabel == "Package", "Prefer existing CPU temperature");
        var fallback = SensorMonitor.ReadValues([busy], false, false, _ => true, () => 68);
        Check(fallback[Metric.CpuTemperature] == 68 && fallback.CpuLabel == "Package" &&
            fallback[Metric.GpuTemperature] == 65, "Fill missing package temperature without replacing GPU data");
        Check(SensorMonitor.ReadValues([], false, false, _ => false, () => null)[Metric.CpuTemperature] == null,
            "Missing package sensor stays unavailable");

        var auto = Read(false, idle, integrated, busy);
        Check(From(auto, integrated) && auto[Metric.GpuLoad] == 96 && auto[Metric.GpuTemperature] == 78 &&
            auto[Metric.Vram] == 0.25 && auto.VramTotal == 0.5, "Auto chooses the busiest adapter including integrated graphics");

        var dedicated = Read(true, integrated, idle);
        Check(From(dedicated, idle) && dedicated[Metric.GpuLoad] == 0 && dedicated[Metric.GpuTemperature] == 37 &&
            dedicated[Metric.GpuPower] == 6 && dedicated[Metric.GpuClock] == 210 &&
            dedicated[Metric.Vram] == 1 && dedicated.VramTotal == 8, "An idle dedicated card supplies every GPU metric");

        var unavailable = Read(true, integrated);
        Check(unavailable.GpuId == null && unavailable.GpuName == null && NoNumbers(unavailable),
            "Dedicated only never falls back to integrated graphics");
        var multiple = Read(true, idle, busy, integrated);
        Check(From(multiple, busy) && multiple[Metric.GpuLoad] == 72 && multiple[Metric.GpuTemperature] == 65 &&
            multiple[Metric.Vram] == 3.5 && multiple.VramTotal == 12, "Select the busiest dedicated adapter");
        Check(multiple[Metric.GpuClock] == null && multiple[Metric.GpuPower] == null,
            "Missing metrics stay empty instead of borrowing another adapter's readings");
        Check(From(Read(true, missing, idle), idle), "A measured zero load outranks an absent sample");
        var asleep = Read(true, integrated, missing);
        Check(From(asleep, missing) && NoNumbers(asleep), "Missing and nonfinite samples do not become zero or iGPU data");
        var empty = Read(false);
        Check(empty.GpuId == null && empty.GpuName == null && NoNumbers(empty), "No available adapters clears GPU data");

        // LibreHardwareMonitor divides changes in GPU running time by elapsed wall time.
        // Exercise the previous cutoff (5 ms) and the inclusive limit (100 ms) at one second.
        var exact = Card(HardwareType.GpuNvidia, "exact", "Full load", Sensor(SensorType.Load, "GPU Core", 100));
        foreach (int skewMs in new[] { 3, 5, 10, 50, 100 })
        {
            var saturated = Card(HardwareType.GpuIntel, "igpu", "Busy integrated",
                Sensor(SensorType.Load, "D3D 3D", 100f * (1000 + skewMs) / 1000));
            Check(Read(false, saturated)[Metric.GpuLoad] == 100, $"Show full D3D load with {skewMs} ms of counter skew");
            var active = Read(false, idle, saturated);
            Check(From(active, saturated) && active[Metric.GpuLoad] == 100 && active[Metric.GpuPower] == null,
                $"Keep the busy Intel GPU and its own readings with {skewMs} ms of counter skew");
            Check(From(Read(false, exact, saturated), exact) && From(Read(false, saturated, exact), saturated),
                $"Normalize D3D before ranking and preserve ties at 100% with {skewMs} ms of counter skew");
        }
        foreach (var type in new[] { HardwareType.GpuIntel, HardwareType.GpuAmd, HardwareType.GpuNvidia })
        {
            var d3dFallback = Card(type, "fallback", "D3D fallback",
                Sensor(SensorType.Load, "GPU Core", 105), Sensor(SensorType.Load, "D3D 3D", 110));
            Check(Read(false, d3dFallback)[Metric.GpuLoad] == 100, $"Handle D3D timing jitter on {type} after an invalid core load");
        }
        foreach (float invalid in new[] { MathF.BitIncrement(110f), 135f, -0.1f, float.NaN, float.PositiveInfinity })
        {
            var outlier = Card(HardwareType.GpuIntel, "outlier", "Invalid D3D", Sensor(SensorType.Load, "D3D 3D", invalid));
            Check(Read(false, outlier)[Metric.GpuLoad] == null && From(Read(false, outlier, integrated), integrated),
                $"An invalid D3D sample ({invalid}%) cannot win adapter selection");
        }

        foreach (float invalid in new[] { -1f, 100.1f, 110f, float.NaN, float.PositiveInfinity })
        {
            var bad = Card(HardwareType.GpuAmd, "5", "Invalid",
                Sensor(SensorType.Load, "GPU Core", invalid), Sensor(SensorType.Load, "D3D 3D", -2),
                Sensor(SensorType.Temperature, "GPU Core", 0), Sensor(SensorType.Temperature, "Core", 150),
                Sensor(SensorType.Power, "GPU Package", -1), Sensor(SensorType.Clock, "GPU Core", 0),
                Sensor(SensorType.SmallData, "GPU Memory Used", -1), Sensor(SensorType.SmallData, "GPU Memory Total", -1));
            Check(From(Read(false, bad, idle), idle) && From(Read(true, bad, idle), idle),
                $"Reject {invalid}% load before ranking adapters, including against idle");
            Check(NoNumbers(Read(false, bad)), $"Invalid samples including {invalid}% load stay missing");
        }

        var recovered = Card(HardwareType.GpuIntel, "6", "Fallbacks",
            Sensor(SensorType.Load, "GPU Core", 101), Sensor(SensorType.Load, "D3D 3D", 100),
            Sensor(SensorType.Temperature, "GPU Core", -1), Sensor(SensorType.Temperature, "Core", 63),
            Sensor(SensorType.Clock, "GPU Core", -1), Sensor(SensorType.Clock, "Core", 1150),
            Sensor(SensorType.Power, "GPU Package", float.PositiveInfinity), Sensor(SensorType.Power, "GPU Total", 42));
        var valid = Read(false, integrated, recovered);
        Check(From(valid, recovered) && valid[Metric.GpuLoad] == 100 && valid[Metric.GpuTemperature] == 63 &&
            valid[Metric.GpuClock] == 1150 && valid[Metric.GpuPower] == 42,
            "Valid fallback sensors on one adapter supply both ranking and display");
        var radeon = Card(HardwareType.GpuAmd, "7", "Radeon",
            Sensor(SensorType.Temperature, "GPU Hot Spot", 94), Sensor(SensorType.Power, "GPU PPT", 20));
        var amd = Read(false, cpu, radeon);
        Check(amd[Metric.GpuPower] == 20 && amd[Metric.GpuTemperature] == null,
            "Use Radeon PPT watts without reporting hotspot or CPU temperature as GPU core");
        var nvidia = Card(HardwareType.GpuNvidia, "8", "NVIDIA",
            Sensor(SensorType.Load, "GPU Board Power", 98), Sensor(SensorType.Power, "GPU Board Power", 52),
            Sensor(SensorType.Temperature, "GPU", 67));
        var board = Read(false, nvidia);
        Check(board[Metric.GpuPower] == 52 && board[Metric.GpuLoad] == null && board[Metric.GpuTemperature] == 67,
            "Require watt sensors for board power and keep board load separate");
        var zero = Card(HardwareType.GpuIntel, "9", "Idle",
            Sensor(SensorType.Power, "GPU Total", 24), Sensor(SensorType.Power, "GPU Package", 0),
            Sensor(SensorType.Load, "D3D 3D", 99), Sensor(SensorType.Load, "GPU Core", 0));
        var first = Read(false, zero);
        Check(first[Metric.GpuPower] == 0 && first[Metric.GpuLoad] == 0 && From(Read(false, zero, busy), busy),
            "Valid zero readings retain priority over nonzero alternatives");

        foreach (string watts in new[] { "CPU PPT", "Package (SMU)", "CPU PPT (SMU)" })
        {
            var processor = Card(HardwareType.Cpu, "10", "CPU",
                Sensor(SensorType.Power, "CPU Package", -1), Sensor(SensorType.Power, watts, 25),
                Sensor(SensorType.Load, "CPU Total", 101), Sensor(SensorType.Load, "Total", 0),
                Sensor(SensorType.Temperature, "Core (Tctl)", 0), Sensor(SensorType.Temperature, "Core (Tdie)", 60));
            var readings = Read(false, processor, missing);
            Check(readings[Metric.CpuPower] == 25 && readings[Metric.CpuLoad] == 0 &&
                readings[Metric.CpuTemperature] == 60 && readings.CpuLabel == "Tdie" && NoNumbers(readings),
                $"Use {watts} and Tdie fallbacks without borrowing CPU data for the GPU");
        }
        var priority = Card(HardwareType.Cpu, "11", "CPU",
            Sensor(SensorType.Temperature, "Core (Tdie)", 60), Sensor(SensorType.Temperature, "CPU Package", 56),
            Sensor(SensorType.Power, "CPU PPT", 28), Sensor(SensorType.Power, "CPU Package", 22),
            Sensor(SensorType.Load, "CPU Total", -1));
        var package = Read(false, priority);
        Check(package[Metric.CpuTemperature] == 56 && package.CpuLabel == "Package" &&
            package[Metric.CpuPower] == 22 && package[Metric.CpuLoad] == null, "Keep CPU package priority and reject negative load");
        Check(SensorMonitor.ReadValues([], false, false, _ => false, () => 0)[Metric.CpuTemperature] == null,
            "Reject invalid Intel package temperature fallback");
        return count;
    }
}
