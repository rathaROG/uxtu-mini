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
        return count;
    }
}
