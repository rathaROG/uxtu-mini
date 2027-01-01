using System.Text.RegularExpressions;
using UxtuMini.Core;
using UxtuMini.Core.Intel;

// A strict register fake. Any access outside the three MSRs, flat domains or
// expected mailbox commands fails the test instead of silently returning zero.
public static partial class IntelCases
{
    private static int checks;
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception($"Intel: {message}");
        checks++;
    }

    private static void Invalid(Action action)
    {
        try { action(); }
        catch (ArgumentException) { checks++; return; }
        throw new Exception("Intel: invalid request accepted");
    }

    private sealed class Device
    {
        public ulong Target = (100UL << 16) | 0x1234;
        public ulong Platform = 1UL << 30;
        public readonly Dictionary<int, uint> Voltages = new() { [0] = 0x1234, [2] = 0x5678 };
        public readonly List<int> Writes = [];
        public readonly List<int> MailboxDomains = [];
        public int Reads, ThermalReads;
        public int? RejectRead, RejectWrite, DropWrite, LoseResponse, RejectVerification;
        public uint NextVoltageXor;
        public ulong TemperatureWriteXor;
        public bool Busy, DropTemperature, Denied;
        private ulong reply;

        public IntelAdapter Create(int model = 0x9E, string vendor = "GenuineIntel", int family = 6) =>
            Create(new CpuIdentity(vendor, family, model, 1, "Intel test"));

        public IntelAdapter Create(CpuIdentity cpu) => new(cpu, Read, Write);
        public bool NoMailboxAccess => Reads == ThermalReads && MailboxDomains.Count == 0;

        private ulong Read(uint address)
        {
            Reads++;
            if (Denied) throw new UnauthorizedAccessException("Access denied");
            if (address is 0x1A2 or 0xCE) ThermalReads++;
            return address switch
            {
                0x1A2 => Target,
                0xCE => Platform,
                0x150 => Busy ? 1UL << 63 : reply,
                _ => throw new Exception($"Unexpected register read {address:X}")
            };
        }

        private void Write(uint address, ulong value)
        {
            if (address == 0x1A2)
            {
                Writes.Add(-1);
                if (!DropTemperature) Target = value ^ TemperatureWriteXor;
                return;
            }
            int domain = (byte)(value >> 40), command = (byte)(value >> 32);
            if (address != 0x150 || value >> 48 != 0x8000 || domain is not (0 or 2) ||
                command is not (0x10 or 0x11))
                throw new Exception($"Unexpected register or command {address:X}, {value:X}");
            MailboxDomains.Add(domain); // Include read requests, which also write MSR 0x150.
            if (command == 0x10)
            {
                if ((uint)value != 0) throw new Exception("Unexpected query payload");
                reply = domain == RejectRead || (domain == RejectVerification && Writes.Contains(domain))
                    ? 5UL << 32 : Voltages[domain];
                return;
            }
            Writes.Add(domain);
            reply = domain == RejectWrite ? 5UL << 32 : 0;
            if (domain != DropWrite && domain != RejectWrite)
            {
                // Simulate firmware changing a field before the first verification query.
                Voltages[domain] = (uint)value ^ NextVoltageXor;
                NextVoltageXor = 0;
            }
            if (domain == LoseResponse) Busy = true;
        }
    }

    public static void Run()
    {
        checks = 0;
        ModelChecks();
        TemperatureChecks();
        ExtendedThermalChecks();
        SelectiveSessionChecks();
        OffsetChecks();
        ExactOffsetChecks();
        MailboxSamples();
        VoltageReadbackChecks();
        FailureChecks();
        RestoreChecks();
        Console.WriteLine($"PASS Intel adapter ({checks} offline checks)");
    }

    private static void ModelChecks()
    {
        var ids = Enumerable.Range(0, 256);
        Check(ids.Count(IntelModels.SupportsTccOffset) == 31 && ids.Count(IntelModels.SupportsCurve) == 10 &&
            ids.Count(IntelModels.SupportsFlatOffsets) == 26, "thermal, V/F and flat offset model counts");
        foreach (int id in new[] { 0x5E, 0x4E, 0x9E, 0xA5 })
        {
            var device = new Device();
            var caps = device.Create(id).Probe();
            Check(caps.Core.Available && caps.Cache.Available && caps.Temperature.Available &&
                IntelModels.SupportsCurve(id) == (id == 0xA5) && device.Writes.Count == 0, $"probe {id:X}");
        }

        var legacy = new Device();
        var haswell = legacy.Create(0x3C);
        var support = haswell.Probe();
        Check(support.Core.Available && !support.Temperature.Available && legacy.ThermalReads == 0, "legacy gate");
        Invalid(() => haswell.Apply(new(Temperature: 80)));
        var unknown = new Device();
        foreach (var adapter in new[] { unknown.Create(0xFF), unknown.Create(vendor: "AuthenticAMD"), unknown.Create(family: 15) })
        {
            Check(!adapter.Probe().Core.Available, "unknown identity");
            Invalid(() => adapter.Apply(new(Core: -1)));
        }
        Check(unknown.Reads == 0 && unknown.Writes.Count == 0, "unknown CPU must never reach the transport");
    }

    private static void TemperatureChecks()
    {
        var d = new Device();
        var cpu = d.Create();
        Check(cpu.Probe().Temperature == new ControlRange(40, 100, 100), "factory ceiling and minimum");
        d.Target = (95UL << 16) | (1UL << 30) | 0x1234;
        var result = cpu.Apply(new(Temperature: 85));
        Check(result.Single().Status == Outcome.Verified && d.Target == 0x4A5F1234,
            "fresh 95 °C target, preserve bit 30 on narrow field");
        d.Target |= 1UL << 31;
        Check(!cpu.Probe().Temperature.Available && cpu.Probe().Core.Available, "lock limited to TCC");
        var locked = cpu.Apply(new(85, -20, -20));
        Check(locked[0].Status == Outcome.NotSent && locked.Skip(1).All(r => r.Status == Outcome.Skipped) &&
            d.Writes.Count == 1, "locked TCC preflight");
        d.Platform = 0;
        Check(!cpu.Probe().Temperature.Available, "programmability gate");
        foreach (int id in new[] { 0xAA, 0xAC, 0xC5, 0xC6 })
        {
            var wide = new Device { Target = 0x405F1234 };
            Check(wide.Create(id).Apply(new(84)).Single().Status == Outcome.Verified &&
                wide.Target == 0x0B5F1234, $"wide mask {id:X}");
        }
        var high = new Device { Target = 110UL << 16 };
        var thermal = high.Create();
        Check(thermal.Probe().Temperature.Min == 47, "maximum offset is 63");
        Check(thermal.Apply(new(46)).Single().Status == Outcome.NotSent &&
            thermal.Apply(new(111)).Single().Status == Outcome.NotSent && high.Writes.Count == 0,
            "unrepresentable or above stock");
        Check(thermal.Apply(new(47)).Single().Status == Outcome.Verified, "offset boundary");
        Invalid(() => thermal.Apply(new(39)));
    }

    private static void OffsetChecks()
    {
        var d = new Device();
        var cpu = d.Create();
        Invalid(() => cpu.Apply(new()));
        Invalid(() => cpu.Apply(new(85, 1, 0)));
        Invalid(() => cpu.Apply(new(85, -20, -251)));
        Check(d.Writes.Count == 0 && d.Reads == 0, "all-value validation before dispatch");
        var request = new TuneRequest(85, -20, -20);
        Check(cpu.Apply(request).All(x => x.Status == Outcome.Verified) &&
            d.Writes.SequenceEqual([-1, 0, 2]), "temperature before Core then Cache");
        Check(d.Target == 0x0F641234 && d.Voltages[0] == 0xFD801234 && d.Voltages[2] == 0xFD805678,
            "preserve non-offset payload bits");
        Check(cpu.Apply(request).All(x => x.Status == Outcome.Verified) && d.Writes.Count == 3, "idempotence");
        Check(cpu.Apply(new(Cache: 0)).Single().Status == Outcome.Verified &&
            d.Voltages[0] == 0xFD801234 && d.Voltages[2] == 0x5678 && d.Writes.Count == 4, "explicit zero vs omitted");
        Check(cpu.Apply(new(Core: -250)).Single().Status == Outcome.Verified &&
            d.Voltages[0] == 0xE0001234 && cpu.Probe().Core.Current == -250, "negative boundary");
    }

    private static void ExactOffsetChecks()
    {
        static uint Raw(int steps) => unchecked((uint)(steps << 21)) | 0x1234u;
        var d = new Device();
        using var cpu = d.Create();
        // All six collisions in the permitted range, including the two half-mV ties.
        foreach (var (rounded, exact, mv) in new[]
        {
            (-21, -22, -21), (-64, -63, -62), (-107, -106, -104),
            (-149, -150, -146), (-192, -193, -188), (-235, -234, -229)
        })
        {
            d.Voltages[0] = Raw(rounded);
            d.Voltages[2] = Raw(exact);
            int reads = d.Reads;
            var pair = cpu.Probe();
            Check(pair.Core.Current == mv && pair.Cache.Current == mv &&
                !pair.Core.ExactOffset && pair.Cache.ExactOffset, $"distinguish raw offsets at {mv} mV");
            Check(d.Reads - reads == 6 && d.Writes.Count == 0, "offset precision uses only existing probe reads");
        }

        d.Voltages[0] = Raw(-256);
        d.Voltages[2] = Raw(0);
        var bounds = cpu.Probe();
        Check(bounds.Core is { Current: -250, ExactOffset: true } && !bounds.Cache.ExactOffset &&
            !bounds.Temperature.ExactOffset, "minimum voltage is exact, zero and temperature are excluded");
        d.Voltages[0] = Raw(-257);
        d.Voltages[2] = Raw(1);
        var outside = cpu.Probe();
        Check(!outside.Core.ExactOffset && !outside.Cache.ExactOffset, "out-of-range and positive offsets excluded");
        d.Voltages[0] = Raw(-1);
        d.RejectRead = 2;
        var single = cpu.Probe();
        Check(single.Core is { Current: -1, ExactOffset: true } &&
            single.Cache is { Available: false, ExactOffset: false }, "one readable domain can be exact independently");
    }

    private static void MailboxSamples()
    {
        int reads = 0;
        var queries = new List<ulong>();
        const ulong initial = 0x00000000000185DD, core = 0x00000000F34185DD, cache = 0x00000200000185DD;
        ulong reply = initial;
        using var cpu = new IntelAdapter(new("GenuineIntel", 6, 0x9E, 10, "Coffee Lake-H"), reg =>
        {
            if (reg == 0x150) { reads++; return reply; }
            return reg switch { 0xCE => 1UL << 30, 0x1A2 => 100UL << 16, _ => throw new Exception() };
        }, (reg, value) =>
        {
            if (reg != 0x150) throw new Exception("Unexpected tuning operation");
            queries.Add(value);
            reply = value switch
            {
                0x8000001000000000 => core, 0x8000021000000000 => cache,
                _ => throw new Exception("Unexpected mailbox request")
            };
        });
        var caps = cpu.Probe();
        Check(reads == 4 && queries.Count == 2 && caps.Core.Mailbox == new IntelMailboxSample(initial, core) &&
            caps.Cache.Mailbox == new IntelMailboxSample(core, cache) && caps.Temperature.Mailbox == null,
            "retain complete replies from the existing two queries without added I/O");
        Check(caps.Core.Current == -100 && caps.Cache.Current == 0, "upper bits do not affect decoded offsets");
        var blocked = new Device { RejectRead = 0 }.Create().Probe();
        Check(!blocked.Core.Available && blocked.Core.Mailbox == null && blocked.Cache.Mailbox.HasValue,
            "rejected queries have no successful sample");
    }

    private static void VoltageReadbackChecks()
    {
        var d = new Device { NextVoltageXor = 1 };
        // The original −21 steps would become −22 if restored via whole mV.
        d.Voltages[0] = 0xFD601234;
        using var cpu = d.Create(0x9E);
        var result = cpu.Apply(new(Core: -20)).Single();
        Check(result is { Status: Outcome.Verified, Domain: VoltageDomain.Core } &&
            d.Voltages[0] == 0xFD801235 && d.Writes.SequenceEqual([0]) && cpu.CanRestore,
            "a changed low byte does not invalidate the retained flat offset");
        Check(result.IntelOffset == new IntelOffsetReadback(0xFD601234, 0xFD801234, 0xFD801235),
            "capture the actual post-write payload including changed low bits");
        Check(cpu.Restore().Single().Status == Outcome.Verified &&
            d.Voltages[0] == 0xFD601235 && d.Writes.SequenceEqual([0, 0]) && !cpu.CanRestore,
            "restore the original offset bits while retaining the observed low byte");

        d.NextVoltageXor = 1;
        Check(cpu.Apply(new(Cache: -20)).Single().Status == Outcome.Verified && cpu.CanRestore,
            "Cache also accepts a retained offset with a changed low byte");
        d.Voltages[2] ^= 2; // An additional external change after verification.
        Check(cpu.Restore().Single().Status == Outcome.NotSent &&
            !cpu.CanRestore && d.Writes.SequenceEqual([0, 0, 2]),
            "post-verification drift still blocks restore before any write");

        d.NextVoltageXor = 1u << 21;
        result = cpu.Apply(new(Core: -21)).Single();
        Check(result.Status == Outcome.Failed && d.Voltages[0] == 0xFD601235 &&
            result.IntelOffset == new IntelOffsetReadback(0xFD601235, 0xFD401235, 0xFD601235) &&
            cpu.Probe().Core.Current == -21 && !cpu.CanRestore && d.Writes.SequenceEqual([0, 0, 2, 0]),
            "a different raw offset fails even when both offsets display as −21 mV");
    }

    private static void FailureChecks()
    {
        var d = new Device { RejectRead = 2 };
        var cpu = d.Create();
        var probe = cpu.Probe();
        Check(probe.Core.Available && !probe.Cache.Available && probe.Temperature.Available, "domain isolation");
        Check(cpu.Apply(new(85, -20, -20))[2].Status == Outcome.NotSent && d.Writes.Count == 0,
            "unreadable Cache prevents entire batch");
        d = new Device { Denied = true };
        Check(!d.Create().Probe().Core.Available && d.Create().Apply(new(Core: -20))[0].Status == Outcome.NotSent,
            "driver unavailable");
        d = new Device { DropTemperature = true };
        var results = d.Create().Apply(new(85, -20));
        Check(results[0].Status == Outcome.Failed && results[1].Status == Outcome.Skipped &&
            d.Writes.SequenceEqual([-1]), "failed thermal readback blocks voltage");
        d = new Device { RejectWrite = 0 };
        Check(d.Create().Apply(new(Core: -20))[0].Status == Outcome.Failed, "explicit rejection");
        d = new Device { DropWrite = 0 };
        cpu = d.Create();
        results = cpu.Apply(new(85, -20, -20));
        Check(results[0].Status == Outcome.Verified && d.Target == 0x0F641234 &&
            results[1] is { Status: Outcome.Failed, Domain: VoltageDomain.Core } &&
            results[2] is { Status: Outcome.Skipped, Domain: VoltageDomain.Cache } &&
            d.Writes.SequenceEqual([-1, 0]) && d.Voltages[0] == 0x1234 && d.Voltages[2] == 0x5678,
            "a dropped Core write preserves temperature and skips linked Cache without retrying");
        Check(results[1].IntelOffset == new IntelOffsetReadback(0x1234, 0xFD801234, 0x1234) &&
            results[0].IntelOffset == null && results[2].IntelOffset == null,
            "record offset diagnostics only for completed voltage readbacks");
        string detail = results[1].Detail.Replace('−', '-');
        Check(Regex.IsMatch(detail, @"-20\s*mV\b") && Regex.IsMatch(detail, @"(?<![\d.-])0\s*mV\b") &&
            !Regex.IsMatch(detail, @"\bBIOS\s+(?:is\s+|has\s+)?(?:locked|blocked)\b", RegexOptions.IgnoreCase),
            "report requested and observed offsets without diagnosing a BIOS lock");
        Check(cpu.CanRestore && cpu.Restore().Single().Status == Outcome.Verified &&
            d.Target == 0x641234 && d.Writes.SequenceEqual([-1, 0, -1]),
            "only the successful thermal change is eligible for restore");
        d = new Device { RejectVerification = 0 };
        Check(d.Create().Apply(new(Core: -20))[0].Status == Outcome.Unknown, "unreadable verification");
        var id = new CpuIdentity("GenuineIntel", 6, 0x9E, 1, "Intel test");
        using var held = new IntelAdapter(id, _ => throw new HardwareBusyException("Intel MSR interface busy."),
            (_, _) => throw new Exception("Unexpected tuning while busy"));
        probe = held.ProbeFor(new(Core: -20));
        Check(probe.AccessBusy && !probe.Core.Available && !probe.Temperature.Available,
            "a busy interface is distinct from a disabled Intel control");
        results = held.Apply(new(85, -20));
        Check(TuningSession.IsTransientBusy(results) && results[0].Status == Outcome.NotSent &&
            results[1].Status == Outcome.Skipped, "pre-dispatch MSR contention leaves the whole batch unsent");
        d = new Device { Busy = true };
        Check(d.Create().Apply(new(Core: -20))[0].Status == Outcome.NotSent && d.Writes.Count == 0,
            "timeout before dispatch");
        d = new Device { LoseResponse = 0 };
        cpu = d.Create();
        results = cpu.Apply(new(85, -20, -20));
        Check(!TuningSession.IsTransientBusy(results) &&
            results[0].Status == Outcome.Verified && results[1].Status == Outcome.Unknown &&
            results[2].Status == Outcome.Skipped && !cpu.CanRestore && d.Writes.SequenceEqual([-1, 0]),
            "ambiguous dispatch stops remaining changes without retry");
    }

    private static void RestoreChecks()
    {
        var d = new Device();
        d.Voltages[0] = 0xFCA01234; // Preserve exact hardware encoding on restore.
        var cpu = d.Create();
        var request = new TuneRequest(85, -20, -25);
        cpu.Apply(request);
        Check(cpu.CanRestore && cpu.Restore().All(x => x.Status == Outcome.Verified) &&
            d.Target == 0x641234 && d.Voltages[0] == 0xFCA01234 && d.Voltages[2] == 0x5678 &&
            !cpu.CanRestore, "exact baseline restore");
        cpu.Apply(request);
        d.Voltages[2] = 0x1234;
        int writes = d.Writes.Count;
        Check(cpu.Restore().Any(x => x.Status == Outcome.NotSent) && !cpu.CanRestore &&
            d.Writes.Count == writes, "drift in final field rejects restore before first change");
        cpu.Apply(new(Core: -35));
        cpu.Invalidate();
        Check(!cpu.CanRestore && cpu.Restore()[0].Status == Outcome.NotSent, "stale snapshot");
        d = new Device { RejectWrite = 2 };
        cpu = d.Create();
        cpu.Apply(request);
        Check(cpu.CanRestore && cpu.Restore().Count == 2 && d.Target == 0x641234 &&
            d.Voltages[0] == 0x1234, "restore verified portion of partially successful batch");
        d.Voltages[0] = 0x00201234;
        cpu.Apply(new(Core: -1));
        Check(!cpu.CanRestore, "restore may not set a positive offset");
    }
}
