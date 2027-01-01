using UxtuMini.Core;

// Offline only. No CPUID reads, device handles, WPF, or installed applications.
IntelCases.Run();
AmdCases.Run();
AmdSkuCases.Run();
SessionCases.Run();
if (args is ["--support-catalog", var path]) SupportCatalog.Write(path);
Console.WriteLine("All offline Mini suites passed.");

internal static class SessionCases
{
    private static readonly CpuIdentity Cpu = new("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
    private static readonly TuneRequest Request = new(85, -8);
    private static int checks;

    private static void Check(bool success, string name)
    {
        if (!success) throw new InvalidOperationException("Session test failed: " + name);
        checks++;
    }

    public static void Run()
    {
        Signatures();
        Console.WriteLine($"PASS {checks} CPU signature checks");
        checks = 0;
        NormalLifecycle();
        BeforeDispatch();
        TransientBusy();
        foreach (int abortAt in new[] { 1, 2 })
        {
            using var rig = new Fixture();
            int attempt = 0;
            var results = rig.Session().Execute(Request, () => ++attempt < abortAt);
            Check(results.Single().Status == Outcome.NotSent && !rig.Events.Contains("apply") && !rig.Pending &&
                rig.Events.Contains("begin") == (abortAt == 2), "cancellation before or after persisting intent");
        }
        AfterDispatch();
        Console.WriteLine($"PASS {checks} tuning session checks");
    }

    private static void Signatures()
    {
        foreach (var (vendor, signature, family, model, stepping) in new (string, int, int, int, int)[]
        {
            ("AuthenticAMD", 0x00B40F40, 26, 68, 0),   // Fire Range or Granite Ridge
            ("AuthenticAMD", 0x00A60F12, 25, 97, 2),   // Dragon Range or Raphael
            ("AuthenticAMD", 0x00870F10, 23, 113, 0),
            ("AuthenticAMD", 0x00B20F40, 26, 36, 0),
            ("AuthenticAMD", 0x00B60F00, 26, 96, 0),
            ("AuthenticAMD", 0x00B60F81, 26, 104, 1),
            ("AuthenticAMD", 0x00B70F00, 26, 112, 0),
            ("GenuineIntel", 0x000B0650, 6, 0xB5, 0),
            ("GenuineIntel", 0x000B06D1, 6, 0xBD, 1),
            ("GenuineIntel", 0x000C0652, 6, 0xC5, 2),
            ("GenuineIntel", 0x000C0662, 6, 0xC6, 2),
            ("GenuineIntel", 0x000C06C2, 6, 0xCC, 2),
            ("GenuineIntel", 0x000C06C3, 6, 0xCC, 3),
            ("GenuineIntel", 0x000D0650, 6, 0xD5, 0),
            ("GenuineIntel", 0x000B06E0, 6, 0xBE, 0),
            ("GenuineIntel", 0x000506E3, 6, 0x5E, 3),
            ("GenuineIntel", 0x000906EA, 6, 0x9E, 10),
            ("GenuineIntel", 0x000A0652, 6, 0xA5, 2),
            ("Other", 0x0FFF051F, 5, 1, 15),         // ignore extended fields on legacy base families
            ("Other", 0x0FF00620, 6, 2, 0)            // no extended family for base family 6
        })
        {
            var result = CpuDetection.FromSignature(vendor, signature, "fixture");
            Check(result == new CpuIdentity(vendor, family, model, stepping, "fixture"),
                $"vendor, family, model, stepping and brand for 0x{signature:X8}");
        }
    }

    private static void NormalLifecycle()
    {
        using var rig = new Fixture();
        var session = rig.Session();
        Check(session.Execute(Request).Single().Status == Outcome.Verified, "manual apply");
        Check(rig.Events.SequenceEqual(["guard", "conflict", "probe", "begin", "apply", "complete"]),
            "preflight and journal order");
        Check(rig.LastCpu == Cpu && rig.LastRequest == Request && !rig.Pending, "durable intent and completion");
        Check(session.CanRestore, "snapshot available");
        rig.Events.Clear();
        Check(session.Execute(null).Single().Status == Outcome.Verified, "restore");
        Check(rig.Events.SequenceEqual(["guard", "conflict", "begin", "restore", "complete"]) &&
            rig.LastRequest is null && !rig.Pending, "restore has its own intent");
        session.Invalidate();
        Check(!session.CanRestore && session.Execute(null).Single().Status == Outcome.NotSent,
            "no restore after invalidation");
        Check(session.Execute(new(60, -50)).Single().Status == Outcome.Verified &&
              session.Execute(new(100, 0)).Single().Status == Outcome.Verified, "inclusive boundaries and zero");
    }

    private static void BeforeDispatch()
    {
        using var rig = new Fixture();
        var session = rig.Session();
        foreach (var invalid in new TuneRequest[] { new(), new(59), new(101), new(85, -51),
                     new(85, 1), new(85, -8, 0), new(Core: int.MinValue) })
            Check(session.Execute(invalid).Single().Status == Outcome.NotSent, $"invalid draft {invalid}");
        Check(!rig.Events.Contains("begin") && !rig.Events.Contains("apply"), "validate all settings before journal");

        rig.Pending = true;
        rig.Events.Clear();
        Check(session.Execute(Request).Single().Status == Outcome.NotSent && rig.Events.SequenceEqual(["guard"]),
            "stale pending record prevents probing");
        rig.Pending = false;
        rig.Conflict = "another tuner";
        rig.Events.Clear();
        Check(session.Execute(Request).Single().Detail == rig.Conflict && rig.Events.SequenceEqual(["guard", "conflict"]),
            "conflict prevents probing");
        rig.Conflict = null;
        foreach (var fault in new[] { "guard", "conflict", "probe", "begin" })
        {
            rig.Fault = fault;
            rig.Events.Clear();
            Check(session.Execute(Request).Single().Status == Outcome.NotSent && !rig.Events.Contains("apply"),
                $"stop on {fault} failure");
        }
        rig.Fault = null;
        Check(session.Execute(Request).Single().Status == Outcome.Verified, "manual retry after preflight failure");

        using var monitor = new MonitorOnly("unsupported CPU");
        rig.Events.Clear();
        Check(new TuningSession(monitor, Cpu, rig, () => null).Execute(Request).Single().Status == Outcome.NotSent &&
            !rig.Events.Contains("begin"), "monitoring only cannot write");
    }

    private static void TransientBusy()
    {
        using var rig = new Fixture { Fault = "busy" };
        var session = rig.Session();
        var results = session.Execute(Request);
        Check(results.Single() is { Status: Outcome.NotSent, Detail: "PCI access busy. No command sent." }
            && TuningSession.IsTransientBusy(results) && rig.Events.SequenceEqual(["guard", "conflict", "probe"]),
            "probe contention defers before journal or adapter call");
        var busy = results.Single();
        Check(!TuningSession.IsTransientBusy([busy with { TransientBusy = false }]) &&
            !TuningSession.IsTransientBusy([new("CPU", Outcome.Failed, "Firmware busy.")]),
            "text alone never authorizes another interval");
        Check(!TuningSession.IsTransientBusy([]) && !TuningSession.IsTransientBusy([busy, busy]) &&
            !TuningSession.IsTransientBusy([busy with { Status = Outcome.Unknown }]) &&
            !TuningSession.IsTransientBusy([busy, new("Core", Outcome.Verified, "already set")]),
            "unexpected or mixed outcomes are not transient");
        rig.Fault = null;
        Check(session.Execute(Request).Single().Status == Outcome.Verified, "the next request probes again");

        rig.Fault = "complete";
        using var amd = UxtuMini.Core.Amd.AmdAdapter.Simulate(Cpu, _ => 0xFCu);
        var interrupted = new TuningSession(amd, Cpu, rig, () => null).Execute(Request);
        Check(interrupted[0].TransientBusy && interrupted[^1].Status == Outcome.Unknown &&
            !TuningSession.IsTransientBusy(interrupted) && rig.Pending,
            "a failed durable completion takes precedence over firmware busy");
    }

    private static void AfterDispatch()
    {
        foreach (var fault in new[] { "apply", "complete", "empty", "unknown", "restore" })
        {
            using var rig = new Fixture { Fault = fault };
            var session = rig.Session();
            var results = session.Execute(fault == "restore" ? null : Request);
            Check(results.Any(r => r.Status == Outcome.Unknown) && rig.Pending && !session.CanRestore,
                $"uncertain {fault} preserves pending state");
            if (fault == "complete")
                Check(results[0].Status == Outcome.Verified && results[1].Status == Outcome.Unknown,
                    "journal failure cannot hide a verified write");
            if (fault == "unknown")
                Check(results.Select(r => r.Status).SequenceEqual([Outcome.Accepted, Outcome.Unknown, Outcome.Skipped]),
                    "partial results preserved");
            rig.Fault = null;
            rig.Events.Clear();
            session.Invalidate();
            Check(session.Execute(Request).Single().Status == Outcome.NotSent && !rig.Events.Contains("begin"),
                $"no same-session retry for {fault}");
            Check(rig.Session().Execute(Request).Single().Status == Outcome.NotSent && rig.Events.SequenceEqual(["guard"]),
                $"reopening cannot clear {fault}");
        }
        using var rejected = new Fixture { Fault = "rejected" };
        var retry = rejected.Session();
        Check(retry.Execute(Request).Single().Status == Outcome.Failed && !rejected.Pending,
            "explicit rejection is distinct from lost reply");
        rejected.Fault = null;
        Check(retry.Execute(Request).Single().Status == Outcome.Verified, "manual retry after explicit rejection");
    }

    private sealed class Fixture : ICpuAdapter, IWriteJournal
    {
        public readonly List<string> Events = [];
        public string? Fault, Conflict;
        public CpuIdentity? LastCpu;
        public TuneRequest? LastRequest;
        public bool Pending;
        public bool CanRestore { get; private set; } = true;

        public TuningSession Session() => new(this, Cpu, this, () => { Record("conflict"); return Conflict; });

        private void Record(string operation)
        {
            Events.Add(operation);
            if (operation == Fault) throw new IOException("Injected " + operation + " fault.");
        }

        public string? BlockReason()
        {
            Record("guard");
            return Pending ? "pending" : null;
        }

        public void Begin(CpuIdentity cpu, TuneRequest? request)
        {
            Record("begin");
            LastCpu = cpu;
            LastRequest = request;
            Pending = true;
        }

        public void Complete(bool uncertain, IReadOnlyList<OperationResult> results)
        {
            Record("complete");
            Pending = uncertain;
        }

        public Capabilities Probe()
        {
            Record("probe");
            if (Fault == "busy")
                return Capabilities.Busy("fixture", new HardwareBusyException("PCI access busy. No command sent."));
            // Include positive values to exercise the separate release policy.
            return new("fixture", new(-50, 30), ControlRange.Disabled("no cache"), new(60, 100));
        }

        public IReadOnlyList<OperationResult> Apply(TuneRequest request)
        {
            Record("apply");
            if (!Pending || LastRequest != request) throw new InvalidOperationException("Missing intent.");
            return Fault switch
            {
                "empty" => [],
                "unknown" => [new("Tctl", Outcome.Accepted, ""), new("cHTC", Outcome.Unknown, ""),
                    new("Curve", Outcome.Skipped, "")],
                "rejected" => [new("CPU", Outcome.Failed, "")],
                _ => [new("CPU", Outcome.Verified, "")]
            };
        }

        public IReadOnlyList<OperationResult> Restore()
        {
            Record("restore");
            return [new("CPU", Outcome.Verified, "")];
        }

        public void Invalidate() => CanRestore = false;
        public void Dispose() { }
    }
}
