using UxtuMini.Core;
using UxtuMini.Core.Intel;

public static partial class IntelCases
{
    private sealed class Journal : IWriteJournal
    {
        public int Starts, Completions;
        public bool Uncertain;
        public string? BlockReason() => null;
        public void Begin(CpuIdentity cpu, TuneRequest? request) => Starts++;
        public void Complete(bool uncertain, IReadOnlyList<OperationResult> results)
        {
            Completions++;
            Uncertain = uncertain;
        }
    }

    private static void PackageSensorChecks()
    {
        foreach (int model in new[] { 0xB5, 0xBD, 0xCC, 0xD5, 0xBE })
        {
            var id = new CpuIdentity("GenuineIntel", 6, model, 1, "fixture");
            var reads = new List<uint>();
            ulong target = (1UL << 31) | (25UL << 24) | (105UL << 16);
            ulong status = 35UL << 16;
            ulong Read(uint address)
            {
                reads.Add(address);
                return address switch
                {
                    0x1A2 => target,
                    0x1B1 => status,
                    _ => throw new Exception($"Unexpected package sensor register {address:X}")
                };
            }
            static void NoWrite(uint _, ulong __) => throw new Exception("Sensor access must be read-only.");
            using var missing = new IntelAdapter(id, Read, NoWrite);
            using var unknown = new IntelAdapter(id with { Model = 0xFF }, Read, NoWrite, true);
            Check(missing.ReadPackageTemperature() == null && unknown.ReadPackageTemperature() == null &&
                reads.Count == 0, "package feature and CPU gates");
            using var cpu = new IntelAdapter(id, Read, NoWrite, true);
            Check(cpu.ReadPackageTemperature() == 70 && reads.SequenceEqual([0x1A2u, 0x1B1u]),
                "package sensor uses factory reference even with a locked 80 °C target");
            status = 1;
            Check(cpu.ReadPackageTemperature() == 105, "package thermal status at the factory target");
            foreach (ulong invalid in new[] { 0UL, 106UL << 16, 1UL << 23, ulong.MaxValue })
            {
                status = invalid;
                Check(cpu.ReadPackageTemperature() == null, "invalid package sample");
            }
            target = 0;
            Check(cpu.ReadPackageTemperature() == null, "missing reference temperature");
            using var denied = new IntelAdapter(id, _ => throw new IOException("denied"), NoWrite, true);
            Check(denied.ReadPackageTemperature() == null, "package read failure");
        }
    }

    private static void FullTargetRange()
    {
        int count = 0;
        foreach (int model in Enumerable.Range(0, 256).Where(IntelModels.SupportsTccOffset))
        {
            // Start away from either boundary. Include Tau, reserved and upper bits.
            const ulong fixedFields = 0xA1234567006E20B7UL;
            var registers = new Device { Target = fixedFields | (1UL << 24) };
            using var adapter = registers.Create(model);
            for (int offset = 0; offset <= 63; offset++)
            {
                var outcome = adapter.Apply(new(110 - offset)).Single();
                Check(outcome.Status == Outcome.Verified && registers.Target == (fixedFields | ((ulong)offset << 24)) &&
                    registers.NoMailboxAccess, $"thermal round trip on 06_{model:X2}, offset {offset}");
                count++;
            }
        }
        Check(count == 31 * 64, "all Intel TCC models and encodings exercised");
    }

    private static void ExtendedThermalChecks()
    {
        PackageSensorChecks();
        FullTargetRange();
        // Synthetic CPUID leaf 1 signatures. No brand-name matching or host CPUID.
        foreach (var (model, signature) in new[]
        {
            (0xB5, 0xB0651), (0xBD, 0xB06D1), (0xCC, 0xC06C1), (0xD5, 0xD0651),
            (0xBE, 0xB06E1), (0x66, 0x60661), (0x7D, 0x706D1), (0x7E, 0x706E1),
            (0x8A, 0x806A1), (0x9C, 0x906C1), (0x96, 0x90661), (0x3D, 0x306D1), (0x47, 0x40671)
        })
        {
            var cpu = CpuDetection.FromSignature("GenuineIntel", signature, "fixture");
            bool voltage = model is 0x3D or 0x47;
            bool ambiguous = model is 0xB5 or 0xBD or 0xCC or 0xD5;
            Check(cpu is { Family: 6, Stepping: 1 } && cpu.Model == model &&
                IntelModels.SupportsTccOffset(model) && IntelModels.SupportsFlatOffsets(model) == voltage &&
                !IntelModels.SupportsCurve(model), $"capabilities for 06_{model:X2}");

            // 105 °C factory, 5 °C offset. Exercise preservation of high bits, Tau and bit 30
            // where the layout explicitly defines a six-bit field.
            ulong preserved = 0xABCD12340069A57FUL | (ambiguous ? 0UL : 1UL << 30);
            ulong before = preserved | (5UL << 24);
            var d = new Device { Target = before };
            using var adapter = d.Create(cpu);
            var caps = adapter.Probe();
            Check(caps.Temperature == new ControlRange(42, 105, 100) &&
                caps.Core.Available == voltage && caps.Cache.Available == voltage && d.Writes.Count == 0,
                $"full probe for 06_{model:X2}");
            var journal = new Journal();
            var session = new TuningSession(adapter, cpu, journal, () => null);
            if (!voltage)
            {
                int reads = d.Reads;
                foreach (var bad in new TuneRequest[] { new(Core: -1), new(Cache: 0), new(80, -1, -1), new(80, null, 0) })
                {
                    Invalid(() => adapter.Apply(bad));
                    Check(session.Execute(bad).Single().Status == Outcome.NotSent &&
                        journal.Starts == 0 && d.Reads == reads && d.Writes.Count == 0 && d.NoMailboxAccess,
                        $"reject unsupported batch before any I/O on 06_{model:X2}: {bad}");
                }
            }

            Check(session.Execute(new(41)).Single().Status == Outcome.NotSent && journal.Starts == 0 &&
                d.Writes.Count == 0, $"reject 64 °C offset on 06_{model:X2}");
            Check(session.Execute(new(42)).Single().Status == Outcome.Verified && session.CanRestore &&
                d.Target == (preserved | (63UL << 24)) && d.Writes.SequenceEqual([-1]),
                $"six-bit boundary on 06_{model:X2}");
            Check(session.Execute(null).Single().Status == Outcome.Verified && !session.CanRestore &&
                journal is { Starts: 2, Completions: 2, Uncertain: false } &&
                d.Target == before && d.Writes.SequenceEqual([-1, -1]), $"restore on 06_{model:X2}");

            d.Platform = 0;
            Unavailable("not programmable");
            d.Platform = 1UL << 30;
            d.Target = before | (1UL << 31);
            Unavailable("locked");
            d.Target = 0;
            Unavailable("missing factory temperature");
            d.Target = 255UL << 16;
            Unavailable("invalid factory temperature");
            if (ambiguous)
            {
                d.Target = before | (1UL << 30);
                Unavailable("ambiguous bit 30");
                d.Target = before;
                d.TemperatureWriteXor = 1UL << 30;
                Check(session.Execute(new(80)).Single().Status == Outcome.Unknown && journal.Uncertain &&
                    !session.CanRestore && session.Execute(new(80)).Single().Status == Outcome.NotSent &&
                    d.Writes.Count == 3, $"bit 30 appears on verification on 06_{model:X2}");
            }
            if (!voltage) Check(d.NoMailboxAccess, $"no MSR 0x150 reads or commands on 06_{model:X2}");

            void Unavailable(string reason)
            {
                Check(!adapter.ProbeFor(new(80)).Temperature.Available &&
                    adapter.Apply(new(80)).Single().Status == Outcome.NotSent && d.Writes.Count == 2,
                    $"{reason} on 06_{model:X2}");
            }
        }
    }

    private static void SelectiveSessionChecks()
    {
        foreach (int model in new[] { 0x9E, 0xC5, 0xC6, 0x3D, 0x47 })
        {
            var cpu = new CpuIdentity("GenuineIntel", 6, model, 1, "fixture");
            var d = new Device();
            using var adapter = d.Create(cpu);
            var session = new TuningSession(adapter, cpu, new Journal(), () => null);
            var caps = adapter.ProbeFor(new(80));
            Check(caps.Temperature.Available && !caps.Core.Available && !caps.Cache.Available &&
                session.Execute(new(80)).Single().Status == Outcome.Verified &&
                d.Target == 0x14641234 && session.Execute(null).Single().Status == Outcome.Verified &&
                d.Writes.SequenceEqual([-1, -1]) && d.NoMailboxAccess, $"thermal-only session on 06_{model:X2}");

            foreach (int domain in new[] { 0, 2 })
            {
                var volts = new Device();
                using var offset = volts.Create(cpu);
                var single = new TuningSession(offset, cpu, new Journal(), () => null);
                var request = domain == 0 ? new TuneRequest(Core: -20) : new TuneRequest(Cache: -20);
                var ranges = offset.ProbeFor(request);
                Check(!ranges.Temperature.Available && ranges.Core.Available == (domain == 0) &&
                    ranges.Cache.Available == (domain == 2) &&
                    single.Execute(request).Single().Status == Outcome.Verified &&
                    single.Execute(null).Single().Status == Outcome.Verified &&
                    volts.Writes.SequenceEqual([domain, domain]) && volts.ThermalReads == 0 &&
                    volts.MailboxDomains.All(id => id == domain), $"domain {domain} only on 06_{model:X2}");
            }
        }

        var known = new CpuIdentity("GenuineIntel", 6, 0xCC, 1, "Intel Core Ultra");
        foreach (var cpu in new[] { known with { Model = 0xFF }, known with { Vendor = "AuthenticAMD" },
            known with { Family = 15 }, known with { Stepping = -1 }, known with { Stepping = 16 } })
        {
            var d = new Device();
            using var adapter = d.Create(cpu);
            var journal = new Journal();
            var session = new TuningSession(adapter, cpu, journal, () => null);
            Invalid(() => adapter.Apply(new(80)));
            Check(!adapter.Probe().Temperature.Available && session.Execute(new(80)).Single().Status == Outcome.NotSent &&
                journal.Starts == 0 && d.Reads == 0 && d.Writes.Count == 0 && d.NoMailboxAccess,
                $"unknown CPU stays untouched: {cpu}");
        }
    }
}
