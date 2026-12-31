using Universal_x86_Tuning_Utility.Scripts.Intel_Backend;
using UxtuMini.Core;
using UxtuMini.Core.Intel;

internal static class IntelComparison
{
    // One instance per implementation. Capture only changes, not mailbox read requests.
    private sealed class Registers(Func<uint, uint, uint>? onCommit = null, uint core = 0x21,
        bool bit30 = true)
    {
        public readonly List<(uint Address, ulong Value)> Writes = [];
        private readonly Dictionary<byte, uint> offsets = new() { [0] = core, [2] = 0x22 };
        private ulong target = (100UL << 16) | (bit30 ? 1UL << 30 : 0UL) | 0x1234;
        private ulong reply;

        public ulong Read(uint address) => address switch
        {
            0xCE => 1UL << 30, 0x1A2 => target, 0x150 => reply,
            _ => throw new Exception($"Unexpected register {address:X}")
        };

        public void Write(uint address, ulong value)
        {
            if (address == 0x1A2) target = value;
            else if (address == 0x150 && (value >> 48 & 255) == 0)
            {
                byte domain = (byte)(value >> 40);
                byte command = (byte)(value >> 32);
                if (command == 0x10) { reply = offsets[domain]; return; }
                if (command != 0x11 || domain is not (0 or 2)) throw new Exception("Unrelated mailbox write");
                offsets[domain] = onCommit?.Invoke(offsets[domain], (uint)value) ?? (uint)value;
                reply = 0;
            }
            else throw new Exception("Unexpected register write");
            Writes.Add((address, value));
        }
    }

    // Simulate firmware that acknowledges a write but either keeps the
    // previous offset or changes other fields in the mailbox response.
    private static void CoffeeLakeReadback()
    {
        foreach (byte domain in new byte[] { 0, 2 })
        foreach (bool retained in new[] { false, true })
        {
            uint Commit(uint before, uint requested) => retained ? requested ^ 1u : before;
            var full = new Registers(Commit);
            var mini = new Registers(Commit);
            var reference = new IntelRegisterTuning(full.Read, full.Write);
            bool accepted = true;
            try { reference.SetDomainOffset(domain, -20); }
            catch (InvalidOperationException) { accepted = false; }
            using var adapter = new IntelAdapter(new("GenuineIntel", 6, 0x9E, 10, "Coffee Lake-H"), mini.Read, mini.Write);
            var result = adapter.Apply(domain == 0 ? new(Core: -20) : new(Cache: -20)).Single();
            if (accepted != retained || result.Status != (accepted ? Outcome.Verified : Outcome.Failed) ||
                mini.Writes.Count != 1 || !mini.Writes.SequenceEqual(full.Writes))
                throw new Exception($"Coffee Lake-H {result.Label} readback mismatch: UXTU accepted={accepted}, Mini={result.Status}.");
        }
        Console.WriteLine("PASS Coffee Lake-H Core and Cache verification with ignored writes and changed low bytes.");
    }

    // Replay the GS65's actual low 32-bit replies on both implementations.
    // The fixture only models the observed mismatch, not its underlying cause.
    private static void CoffeeLakeUnchangedOffset()
    {
        const uint prior = 0x000185DD;
        const uint requested = 0xF34185DD;
        var full = new Registers((before, _) => before, prior);
        var mini = new Registers((before, _) => before, prior);
        var reference = new IntelRegisterTuning(full.Read, full.Write);
        bool failed = false;
        try { reference.SetDomainOffset(0, -100); }
        catch (InvalidOperationException) { failed = true; }
        using var adapter = new IntelAdapter(new("GenuineIntel", 6, 0x9E, 10, "Coffee Lake-H"), mini.Read, mini.Write);
        var result = adapter.Apply(new(Core: -100, Cache: -100));
        if (!failed || full.Writes.Count != 1 || full.Writes[0] != (0x150u, 0x80000011F34185DDUL) ||
            !mini.Writes.SequenceEqual(full.Writes) || result[0].Status != Outcome.Failed ||
            result[0].IntelOffset != new IntelOffsetReadback(prior, requested, prior) ||
            result[1].Status != Outcome.Skipped)
            throw new Exception("GS65 comparison lost the original reply or targeted another domain.");
        Console.WriteLine("PASS GS65 Core trace: Mini and UXTU both request 0xF34185DD and reject 0x000185DD.");
    }

    // The pinned UXTU model table does not enable these targets. Only compare
    // the six-bit register operation here, independently of model eligibility.
    private static void AddedThermalTrace(int model)
    {
        bool bit30 = model is not (0xB5 or 0xBD or 0xCC or 0xD5);
        var full = new Registers(bit30: bit30);
        var mini = new Registers(bit30: bit30);
        var reference = new IntelRegisterTuning(full.Read, full.Write);
        reference.SetTemperatureOffset(20, wideField: false);
        using var adapter = new IntelAdapter(new("GenuineIntel", 6, model, 1, "Intel fixture"),
            mini.Read, mini.Write);
        if (adapter.Apply(new(80)).Single().Status != Outcome.Verified ||
            mini.Writes.Count != 1 || !mini.Writes.SequenceEqual(full.Writes))
            throw new Exception($"Six-bit TCC operation mismatch on Mini extension 06_{model:X2}");
    }

    internal static void Run()
    {
        int compared = 0, added = 0;
        for (int model = 0; model <= 255; model++)
        {
            bool tcc = IntelTuningCommands.SupportsTccOffset(model);
            bool extension = model is 0x3D or 0x47 or 0x66 or 0x7D or 0x7E or 0x8A or
                0x96 or 0x9C or 0xB5 or 0xBD or 0xBE or 0xCC or 0xD5;
            // Pin Mini's original flat-offset set, including voltage-only models.
            bool voltage = model is 0x3C or 0x3D or 0x3F or 0x45 or 0x46 or 0x47 or 0x4E or 0x4F or
                0x56 or 0x5E or 0x8C or 0x8D or 0x8E or 0x97 or 0x9A or 0x9E or 0xA5 or 0xA6 or
                0xA7 or 0xAA or 0xAC or 0xB7 or 0xBA or 0xBF or 0xC5 or 0xC6;
            if ((extension && tcc) || (tcc || extension) != IntelModels.SupportsTccOffset(model) ||
                voltage != IntelModels.SupportsFlatOffsets(model) ||
                IntelTuningCommands.SupportsCurve(model) != IntelModels.SupportsCurve(model))
                throw new Exception($"Feature mismatch for CPU model {model:X2}");
            if (extension)
            {
                AddedThermalTrace(model);
                added++;
            }
            if (!voltage) continue;
            // Keep the 208 original requests intact, including the 0x3D and 0x47 cases.
            foreach (var request in new TuneRequest[] {
                new(null,-1), new(Core: -150), new(Core: -150, Cache: -50),
                new(null,null,-250), new(null,0,0), new(null,-54,-21),
                new(tcc ? 85 : null,-20,-20), new(tcc ? 40 : null,-250,-250) })
            {
                var full = new Registers();
                var mini = new Registers();
                var reference = new IntelRegisterTuning(full.Read, full.Write);
                if (request.Temperature is int target)
                    reference.SetTemperatureOffset(100 - target, model is 0xAA or 0xAC or 0xC5 or 0xC6);
                if (request.Core is int core) reference.SetDomainOffset(0,core);
                if (request.Cache is int cache) reference.SetDomainOffset(2,cache);
                using var adapter = new IntelAdapter(new("GenuineIntel",6,model,1,"Intel fixture"), mini.Read, mini.Write);
                var outcome = adapter.Apply(request);
                if (outcome.Count == 0 || outcome.Any(r => r.Status != Outcome.Verified) ||
                    !mini.Writes.SequenceEqual(full.Writes))
                    throw new Exception($"Write mismatch for model {model:X2} {request}");
                if (request.Core == -150)
                {
                    var caps = adapter.Probe();
                    if (mini.Writes.Count != (request.Cache == null ? 1 : 2) ||
                        caps.Core.Current != -150 || caps.Cache.Current != (request.Cache ?? 0))
                        throw new Exception($"Independent offset readback mismatch for model {model:X2}");
                }
                compared++;
            }
        }
        if (compared != 208 || added != 13) throw new Exception("Unexpected Intel coverage");
        CoffeeLakeReadback();
        CoffeeLakeUnchangedOffset();
        Console.WriteLine($"PASS Mini vs UXTU: 256 Intel model checks, {compared} register trace comparisons.");
        Console.WriteLine($"PASS {added} Mini-only TCC additions match UXTU's six-bit register helper.");
    }
}
