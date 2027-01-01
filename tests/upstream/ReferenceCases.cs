using Universal_x86_Tuning_Utility.Services;
using Universal_x86_Tuning_Utility.Scripts;
using Universal_x86_Tuning_Utility.Scripts.Intel_Backend;
using static Universal_x86_Tuning_Utility.Scripts.Family;
using System.Globalization;

// Standalone reference only. The build intentionally excludes all driver access.
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
int checks = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name);
    checks++;
}

var builder = new PresetCommandBuilder();
Identify(26, 68, "AMD Ryzen 9 9955HX 16-Core Processor");
Check(FAM == RyzenFamily.FireRange && TYPE == ProcessorType.Amd_Apu, "9955HX fixture selects FireRange APU");
var fire = new PresetHardwareContext(TYPE, FAM, true, Array.Empty<int>(), 0);
var cpu = new PresetHardwareContext(ProcessorType.Intel, RyzenFamily.Unknown, false, Array.Empty<int>(), 0);

// Full UXTU always includes a scaling flag. Keep the unfiltered line in the output.
string Cmd(State s, PresetHardwareContext h)
{
    var raw = builder.Build(s, h);
    Console.WriteLine("Upstream: " + raw);
    return string.Join(" ", raw.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Where(t => !t.StartsWith("--UXTUSR=", StringComparison.Ordinal)));
}

Check(Cmd(new State { IsAPUTempEnabled = true, APUTemp = 85, IsAllCOEnabled = true, AllCO = -8 }, fire) == "--tctl-temp=85 --cHTC-temp=85 --set-coall=1048568", "thermal pair and signed curve");
Check(Cmd(new State { IsAPUTempEnabled = true, APUTemp = 85 }, fire) == "--tctl-temp=85 --cHTC-temp=85", "temperature alone");
Check(Cmd(new State { IsAllCOEnabled = true, AllCO = 0 }, fire) == "--set-coall=0", "explicit zero");
Check(Cmd(new State(), fire) == "", "omitted inputs");
Check(Cmd(new State { IsCCD2Core1Enabled = true, CCD2Core1 = -8 }, fire) == "--set-coper=269484024", "second CCD packed value");
Identify(26, 68, "AMD Ryzen 9 9950X");
Check(FAM == RyzenFamily.GraniteRidge && TYPE == ProcessorType.Amd_Desktop_Cpu, "desktop split");
Identify(0x15, 0x60, "AMD Carrizo");
var legacy = new PresetHardwareContext(TYPE, FAM, false, [], 0);
Check(IsSmu8 && !IsZen && Cmd(new State { IsAPUTempEnabled = true, APUTemp = 85 }, legacy) == "--tctl-temp=85",
    "SMU8 temperature uses a single upstream command");

Check(IntelTuningCommands.SupportsTccOffset(0x9E) && !IntelTuningCommands.SupportsCurve(0x9E), "Coffee Lake TCC model gate, V/F unavailable");
Check(IntelTuningCommands.IsAvailable("intel-volt-cpu", 0x9E) && IntelTuningCommands.IsAvailable("intel-volt-cache", 0x9E), "flat core and cache gates");
var count = Enumerable.Range(0, 256);
Check(count.Count(IntelTuningCommands.SupportsTccOffset) == 18 && count.Count(IntelTuningCommands.SupportsCurve) == 10, "18 TCC and 10 V/F models");
var intel = new State
{
    IsIntelUVEnabled = true, IntelCoreUV = -20, IntelCacheUV = -20,
    IntelAdvancedSettings = new Dictionary<string, string> { { "intel-tcc-offset", "15" } }
};
Check(Cmd(intel, cpu) == "--intel-volt-cpu=-20 --intel-volt-cache=-20 --intel-volt-gpu=0 --intel-volt-sa=0 --intel-tcc-offset=15",
    "detect excluded writes in full builder");

// Supply only in-memory replies to IntelRegisterTuning. No native calls.
var volt = new Dictionary<byte, uint>();
ulong reply = 0, target = (100ul << 16) | 0x1234;
bool accept = true;
int writes = 0;
ulong Read(uint addr) => addr switch { 0xCE => 1ul << 30, 0x1A2 => target, 0x150 => reply, _ => throw new Exception("unexpected") };
void Write(uint addr, ulong value)
{
    if (addr == 0x1A2) { target = value; writes++; return; }
    if (addr != 0x150) throw new Exception("unexpected");
    byte domain = (byte)(value >> 40), command = (byte)(value >> 32);
    if (command == 0x11) { if (accept) volt[domain] = (uint)value; writes++; }
    reply = volt.GetValueOrDefault(domain);
}
var regs = new IntelRegisterTuning(Read, Write);
regs.SetTemperatureOffset(15, false);
Check(target == ((15ul << 24) | (100ul << 16) | 0x1234), "simulated 100 to 85 C masked field");
regs.SetDomainOffset(0, -20); regs.SetDomainOffset(2, -20);
Check(volt[0] == 0xfd800000 && volt[2] == 0xfd800000 && volt.Count == 2, "simulated Intel core/cache offsets");
regs.SetDomainOffset(2, -20);
Check(writes == 3, "idempotent cache setting");
target |= 1ul << 31;
bool locked = false; try { regs.SetTemperatureOffset(16, false); } catch (NotSupportedException) { locked = true; }
Check(locked && writes == 3 && !regs.HasWritableTemperatureOffset(), "locked TCC produces no write");
bool refused = false; accept = false; try { regs.SetDomainOffset(0, -30); } catch (InvalidOperationException) { refused = true; }
Check(refused && volt[0] == 0xfd800000, "simulated dropped voltage change detected");

foreach (var (fixture, signature, expectedModel, expectedCurve) in new (string, int, int, bool)[]
{
    ("6th gen Skylake-H", 0x506E3, 0x5E, false),
    ("6th gen Skylake-U", 0x406E3, 0x4E, false),
    ("8th gen Coffee Lake-H", 0x906EA, 0x9E, false),
    ("9th gen Coffee Lake-H", 0x906EA, 0x9E, false),
    ("10th gen Comet Lake-H alternative", 0xA0652, 0xA5, true)
})
{
    var (family, model, _) = DecodeSignature(signature);
    Check(family == 6 && model == expectedModel && IntelTuningCommands.IsAvailable("intel-volt-cpu", model) &&
        IntelTuningCommands.IsAvailable("intel-volt-cache", model) &&
        IntelTuningCommands.IsAvailable("intel-tcc-offset", model) &&
        IntelTuningCommands.IsAvailable("intel-vf-core", model) == expectedCurve &&
        IntelTuningCommands.IsAvailable("intel-vf-ring", model) == expectedCurve, fixture + " model " + model.ToString("X") + " capability comparison");
}
Check(!IntelTuningCommands.SupportsTccOffset(0x3C) && !IntelTuningCommands.SupportsCurve(0x3C), "Haswell model exclusion");
Check(!IntelTuningCommands.TryPoints("1:-20,1:-30", out _), "refuse duplicate V/F point IDs");
target = (95ul << 16) | (1ul << 30);
regs.SetTemperatureOffset(10, false);
Check((target & (1ul << 30)) != 0 && (target >> 24 & 0x3f) == 10, "95 C factory -> 85 C, preserve narrow field adjacent bit");
regs.SetTemperatureOffset(11, true);
Check((target & (1ul << 30)) == 0 && (target >> 24 & 0x7f) == 11, "wide field updates extra bit");
var before = writes;
bool invalid = false; try { regs.SetTemperatureOffset(56, false); } catch (ArgumentException) { invalid = true; }
Check(invalid && before == writes, "below 40 C on simulated 95 C CPU refused");
Console.WriteLine($"{checks} checks passed");
