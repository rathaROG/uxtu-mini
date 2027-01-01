using UxtuMini.Core;
using UxtuMini.Core.Amd;

public static class AmdCases
{
    private static readonly CpuIdentity Fire = new("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX 16-Core Processor");
    private static readonly CpuIdentity Granite = Fire with { Name = "AMD Ryzen 9 9950X" };
    private static readonly CpuIdentity Phoenix = Fire with { Family = 25, Model = 116, Name = "AMD Ryzen 9 7940HS" };

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException("AMD test failed: " + reason);
    }

    private static void Refuses(AmdAdapter adapter, TuneRequest request)
    {
        try { adapter.Apply(request); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException($"Unexpectedly accepted {request}");
    }

    public static void Run()
    {
        CheckCapabilities();
        CheckDispatch();
        CheckFailures();
        CheckRegisters();
        CheckSlowReplies();
        CheckLock();
        Console.WriteLine("PASS AMD limits, allowed commands, fallback, partial requests, SMU protocol, reply timing, reports and contention");
    }

    private static void CheckCapabilities()
    {
        int calls = 0;
        uint Send(AmdCommand cmd) { calls++; return 1; }
        using var device = AmdAdapter.Simulate(Fire, Send);
        var caps = device.Probe();
        Check(caps.Platform == "FireRange" && caps.Core == new ControlRange(-50, 0) &&
            caps.Temperature == new ControlRange(60, 100) && !caps.Cache.Available, "9955HX controls");
        Check(!device.CanRestore && device.Restore().Single().Status == Outcome.NotSent, "no invented snapshot");
        foreach (var request in new TuneRequest[] { new(), new(59), new(101), new(85, 1),
                     new(85, -51), new(85, -8, 0), new(Core: int.MinValue) })
            Refuses(device, request);

        foreach (var identity in new[] { Fire with { Vendor = "GenuineIntel" }, Fire with { Family = 21 },
                     Fire with { Model = 255 }, Fire with { Name = "" }, Fire with { Stepping = 16 },
                     Fire with { Name = "AuthenticAMD" }, Fire with { Name = "AMD Engineering Sample" } })
        {
            using var unknown = AmdAdapter.Simulate(identity, Send);
            var unsupported = unknown.Probe();
            Check(!unsupported.Temperature.Available && !unsupported.Core.Available, "unknown CPU blocked");
            Refuses(unknown, new(Core: 0));
        }

        foreach (var cpu in new[] { (23, 1, "7 1700"), (23, 8, "5 2600"), (23, 113, "5 3600"),
                     (23, 17, "5 2500U"), (23, 24, "5 3500U"), (23, 32, "15e"), (23, 32, "Dali"), (23, 80, "FireFlight") })
        {
            using var blocked = AmdAdapter.Simulate(new("AuthenticAMD", cpu.Item1, cpu.Item2, 1, "AMD Ryzen " + cpu.Item3), Send);
            Check(!blocked.Probe().Core.Available, $"legacy voltage disabled for {cpu.Item3}");
            Refuses(blocked, new(80, -1));
        }

        foreach (var (cpu, max) in new (CpuIdentity, int?)[]
        {
            (Fire with { Name = "AMD Ryzen 9 9955HX3D" }, 100),
            (Fire with { Name = "AMD Ryzen 9 9955HX3Dplus" }, null),
            (Fire with { Name = "AMD Ryzen 9 7945HX" }, null),
            (Fire with { Family = 25, Model = 97, Name = "AMD Ryzen 9 7945HX3D" }, 89),
            (Fire with { Family = 25, Model = 97, Name = "AMD Ryzen 9 7945HX" }, 100),
            (Fire with { Family = 25, Model = 97, Name = "AMD Ryzen 7 7800X3D" }, 89),
            (Fire with { Family = 25, Model = 33, Name = "AMD Ryzen 7 5800X" }, 90),
            (Fire with { Family = 25, Model = 80, Name = "AMD Ryzen 7 5800H with Radeon Graphics" }, 105),
            (Fire with { Model = 32, Name = "AMD Ryzen AI 9 HX 370 w/ Radeon 890M" }, 100),
            (Fire with { Model = 112, Name = "AMD Ryzen AI Max+ 395" }, 100),
            (Granite, 95)
        })
        {
            using var model = AmdAdapter.Simulate(cpu, Send);
            var range = model.Probe().Temperature;
            Check((range.Available ? range.Max : (int?)null) == max, $"exact thermal cap for {cpu.Name}");
            Refuses(model, new((max ?? 84) + 1));
        }
        using var lockedSku = AmdAdapter.Simulate(Phoenix with { Name = "AMD Ryzen 7 7840U w/ Radeon Graphics" }, Send);
        Check(lockedSku.Probe().Temperature.Available && !lockedSku.Probe().Core.Available,
            "explicit SKU exclusion leaves thermal available");
        Refuses(lockedSku, new(85, -5));
        var route = AmdPlatform.Select(AmdFamily.FireRange)!;
        Check(AmdLimits.Thermal(route, Fire.Name, 89).Max == 89 &&
            AmdLimits.Thermal(route, Fire.Name, 105).Max == 100, "tightest ceiling wins");
        Check(calls == 0, "no dispatch from validation, probe or restore");
    }

    private static void CheckDispatch()
    {
        var trace = new List<AmdCommand>();
        uint Send(AmdCommand cmd) { trace.Add(cmd); return 1; }
        using var amd = AmdAdapter.Simulate(Fire, Send);
        var result = amd.Apply(new(85, -8));
        Check(result.All(r => r.Status == Outcome.Accepted), "accepted without readback");
        Check(result[0].Detail.Contains("payload 0x55") && result[0].Detail.Contains("MP1 0x3F · status 0x01")
            && result[2].Detail.Contains("payload 0xFFFF8") && result[2].Detail.Contains("RSMU 0x07 · status 0x01")
            && result.All(r => r.Detail.Contains(" ms")), "numeric thermal and curve diagnostics");
        Check(trace.SequenceEqual([new("MP1", 0x3F, 85), new("RSMU", 0x59, 85),
            new("RSMU", 0x07, 1048568)]), "Fire Range thermal pair before CPU curve");
        trace.Clear();
        amd.Apply(new(Core: 0));
        Check(trace.Single() == new AmdCommand("RSMU", 7, 0), "explicit zero");
        trace.Clear();
        amd.Apply(new(60));
        Check(trace.Count == 2 && trace.All(x => x.Argument == 60), "thermal only");

        trace.Clear();
        using var hsmp = AmdAdapter.Simulate(Fire with { Model = 128, Name = "AMD Ryzen Medusa" }, Send);
        Refuses(hsmp, new(Core: -8));
        Check(trace.Count == 0 && !hsmp.Probe().Core.Available, "an upstream table alone cannot authorize an unknown SKU");
        var platform = AmdPlatform.Select(AmdFamily.Medusa1)!;
        Check(platform.Curve!.First is { Box.Name: "HSMP", Code: 8 } && platform.EncodeCurve(-8) == 0xFFF8,
            "HSMP signed 16-bit margin");
        Check(platform.Secondary == null && platform.Thermal.First.Code == 0x0C, "HSMP aliases deduplicated");

        trace.Clear();
        using var alt = AmdAdapter.Simulate(Granite, cmd =>
        {
            trace.Add(cmd);
            return trace.Count % 2 == 1 ? 0xFEu : 1;
        });
        var fallback = alt.Apply(new(95, -50));
        Check(fallback.All(r => r.Status == Outcome.Accepted), "UNKNOWN_CMD fallback");
        Check(fallback[0].Detail.Contains("MP1 0x3F · status 0xFE") &&
            fallback[0].Detail.Contains("RSMU 0x59 · status 0x01") &&
            fallback[0].Detail.Split(" ms").Length == 3, "record status and timing of both attempts");
        Check(trace.SequenceEqual([new("MP1", 0x3F, 95), new("RSMU", 0x59, 95),
            new("RSMU", 7, 0xFFFCE), new("MP1", 0x36, 0xFFFCE)]), "alternate order and numeric payload");
    }

    private static void CheckFailures()
    {
        foreach (uint status in new uint[] { 0xFC, 0xFD, 0xFF, 0x03, 0, 0x1FC, 0x1FE })
        {
            int calls = 0;
            using var amd = AmdAdapter.Simulate(Granite, _ => { calls++; return status; });
            var result = amd.Apply(new(85, -5));
            bool unknown = status is 0 or 0x03 or 0x1FC or 0x1FE;
            Check(result[0].Status == (unknown ? Outcome.Unknown : Outcome.Failed) &&
                result[1].Status == Outcome.Skipped && calls == 1, $"stop without fallback for {status}");
            Check(result[0].Detail.Contains($"status 0x{status:X2}"), "full-width raw response preserved");
            Check(TuningSession.IsTransientBusy(result) == (status == 0xFC),
                $"only an explicit busy reply can defer the whole batch for 0x{status:X}");
            if (!unknown) continue;
            amd.Invalidate();
            Check(amd.Apply(new(Core: 0)).Single().Status == Outcome.NotSent && calls == 1, "uncertain state blocks retry");
        }

        int sent = 0;
        using var pair = AmdAdapter.Simulate(Phoenix, _ => ++sent == 1 ? 1u : 0xFEu);
        var partial = pair.Apply(new(85, -5));
        Check(partial.Select(x => x.Status).SequenceEqual([Outcome.Accepted, Outcome.Failed, Outcome.Skipped])
            && sent == 3, "required cHTC failed on both destinations");
        sent = 0;
        using var busy = AmdAdapter.Simulate(Fire, _ => ++sent == 1 ? 1u : 0xFCu);
        partial = busy.Apply(new(85, -5));
        Check(sent == 2 && partial[0].Status == Outcome.Accepted && partial[1].TransientBusy &&
            partial[2].Status == Outcome.Skipped && !TuningSession.IsTransientBusy(partial),
            "busy cHTC after accepted Tctl cannot be retried on the result alone");
        using var timeout = AmdAdapter.Simulate(Granite, _ => throw new TimeoutException());
        var lost = timeout.Apply(new(Core: -8)).Single();
        Check(lost.Status == Outcome.Unknown && lost.Detail.Contains("status none"), "lost reply has no status code");
    }

    private static void CheckRegisters()
    {
        var m = AmdPlatform.Select(AmdFamily.FireRange)!.Thermal.First;
        var writes = new List<(uint, uint)>();
        uint reply = 1;
        var smu = new SmuTransport(address =>
        {
            Check(address == 0x03B1057C, "MP1 response address");
            return reply;
        }, (address, value) =>
        {
            writes.Add((address, value));
            if (address == 0x03B1057C) reply = value;
            if (address == 0x03B10530) reply = 1;
        });
        Check(smu.Send(m, 85).Status == Outcome.Accepted, "SMU protocol");
        Check(writes.SequenceEqual(new (uint, uint)[] { (0x03B1057C, 0), (0x03B109C4, 85),
            (0x03B109C8, 0), (0x03B109CC, 0), (0x03B109D0, 0), (0x03B109D4, 0), (0x03B109D8, 0),
            (0x03B10530, 0x3F) }), "clear response and all six slots before message");

        static void Never(uint address, uint value) => throw new Exception("Unexpected register write.");
        Check(new SmuTransport(_ => 0, Never).Send(m, 85).Status == Outcome.NotSent, "idle timeout");
        Check(new SmuTransport(_ => uint.MaxValue, Never).Send(m, 85).Status == Outcome.NotSent, "bad idle response");
        Check(new SmuTransport(_ => 1, (_, _) => throw new IOException()).Send(m, 85).Status == Outcome.NotSent,
            "failure before command");
        int reads = 0;
        var lost = new SmuTransport(_ => ++reads == 1 ? 1u : 0, (_, _) => { });
        Check(lost.Send(m, 85).Status == Outcome.Unknown, "timeout after dispatch");
        reads = 0;
        var failed = new SmuTransport(_ => ++reads == 1 ? 1u : 0, (a, _) =>
        {
            if (a == m.Box.Message) throw new IOException();
        });
        Check(failed.Send(m, 85).Status == Outcome.Unknown, "uncertain dispatch");
    }

    private sealed class ManualClock : TimeProvider
    {
        public long Milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
    }

    private static void CheckSlowReplies()
    {
        var command = AmdPlatform.Select(AmdFamily.FireRange)!.Thermal.First;
        var clock = new ManualClock();
        int sent = 0;
        int poll = 0;
        var transport = new SmuTransport(_ =>
        {
            if (sent == 0) return poll++ == 0 ? 1u : 0u;
            if (poll++ == 2) { clock.Milliseconds += 499; return 0; }
            return 1;
        }, (address, value) =>
        {
            if (address == command.Box.Message) sent++;
            else clock.Milliseconds += 10;
        }, clock);
        var slow = transport.Send(command, 85);
        Check(slow.Status == Outcome.Accepted && slow.RawStatus == 1 && sent == 1 &&
            slow.Elapsed == TimeSpan.FromMilliseconds(499), "late reply accepted and measured from dispatch");

        sent = 0;
        poll = 0;
        var stalled = new SmuTransport(_ =>
        {
            if (sent == 0) return poll++ == 0 ? 1u : 0u;
            clock.Milliseconds += 100;
            return 0;
        }, (address, _) => { if (address == command.Box.Message) sent++; }, clock);
        var lost = stalled.Send(command, 85);
        Check(lost.Status == Outcome.Unknown && lost.RawStatus == null && !lost.UnknownCommand &&
            lost.Elapsed == TimeSpan.FromMilliseconds(500) && sent == 1, "bounded wait, no false rejection");
    }

    private static void CheckLock()
    {
        using var mutex = new Mutex(true);
        try
        {
            // Dedicated thread so a test runner cannot inline the waiter
            // onto the owning thread and accidentally reenter the mutex.
            var task = Task.Factory.StartNew(() =>
            {
                try { SmuTransport.WithLock(mutex, UnexpectedCommand); return false; }
                catch (HardwareBusyException) { return true; }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Check(task.GetAwaiter().GetResult(), "PCI lock timeout");
        }
        finally { mutex.ReleaseMutex(); }
        Check(SmuTransport.WithLock(mutex, () => true), "lock reusable");

        static bool UnexpectedCommand() => throw new Exception("Unexpected command during lock contention.");
    }
}
