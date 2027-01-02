namespace UxtuMini.Core.Amd;

/// <summary>Numeric trace of an allowed command. Only exposed to in-memory simulation.</summary>
public sealed record AmdCommand(string Mailbox, uint Message, uint Argument);

public sealed class AmdAdapter : ICpuAdapter
{
    private sealed record Step(string Label, CommandRoute Route, uint Payload, string Display, VoltageDomain? Domain = null);
    private readonly object sync = new();
    private readonly CpuIdentity cpu;
    private readonly AmdPlatform? platform;
    private readonly Func<AmdCommand, uint>? simulation;
    private bool uncertain;
    private bool disposed;

    public AmdAdapter(CpuIdentity cpu)
    {
        this.cpu = cpu;
        platform = AmdPlatform.Select(AmdPlatform.Identify(cpu));
    }

    private AmdAdapter(CpuIdentity cpu, Func<AmdCommand, uint> dispatch) : this(cpu) =>
        simulation = dispatch ?? throw new ArgumentNullException(nameof(dispatch));

    public static AmdAdapter Simulate(CpuIdentity cpu, Func<AmdCommand, uint> dispatch) => new(cpu, dispatch);

    public Capabilities Probe()
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (uncertain) return AmdLimits.Describe(platform, cpu.Name, "State unknown. Restart Windows first.");
            var caps = AmdLimits.Describe(platform, cpu.Name);
            if (simulation != null || (!caps.Core.Available && !caps.Temperature.Available)) return caps;
            // Check driver access only. No test writes or unvalidated readback commands.
            try { return SmuTransport.WithDevice(cpu, _ => caps); }
            catch (HardwareBusyException ex) { return Capabilities.Busy(caps.Platform, ex); }
            catch (Exception ex) when (SmuTransport.IsTransportError(ex))
            {
                return AmdLimits.Describe(platform, cpu.Name, ex.Message);
            }
        }
    }

    public IReadOnlyList<OperationResult> Apply(TuneRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (uncertain)
                return [new("CPU", Outcome.NotSent, "State unknown. Restart Windows before tuning again.")];
            TuningSession.Validate(AmdLimits.Describe(platform, cpu.Name), request);
            if (platform is null) throw new ArgumentException("Unsupported AMD CPU.");

            var steps = new List<Step>();
            if (request.Temperature is int target)
            {
                steps.Add(new("Temperature · Tctl", platform.Thermal, (uint)target, $"{target} °C"));
                if (platform.Secondary != null)
                    steps.Add(new("Temperature · cHTC", platform.Secondary, (uint)target, $"{target} °C"));
            }
            if (request.Core is int offset)
                steps.Add(new("All-core curve", platform.Curve!, platform.EncodeCurve(offset), $"{offset} steps", VoltageDomain.Core));

            var results = steps.Select(s => new OperationResult(s.Label, Outcome.Skipped,
                "Stopped before this operation.", s.Domain)).ToArray();

            void Run(Func<Target, uint, SmuReply> send)
            {
                for (int i = 0; i < steps.Count; i++)
                {
                    var step = steps[i];
                    var destination = step.Route.First;
                    var reply = send(destination, step.Payload);
                    string trace = Describe(destination, reply);
                    if (reply.UnknownCommand && step.Route.Alternate is Target alternate)
                    {
                        reply = send(alternate, step.Payload);
                        trace += $" → {Describe(alternate, reply)}";
                    }

                    results[i] = new(step.Label, reply.Status,
                        $"{step.Display} · payload 0x{step.Payload:X2} · {trace} · {reply.Detail}", step.Domain)
                        { Message = reply.Detail, TransientBusy = reply.RawStatus == 0xFC || reply.Status == Outcome.NotSent };
                    if (reply.Status == Outcome.Unknown) uncertain = true;
                    if (reply.Status != Outcome.Accepted) break;
                }
            }

            if (simulation is not null)
                Run((target, payload) => SmuReply.Dispatch(
                    () => simulation(new(target.Box.Name, target.Code, payload)), TimeProvider.System));
            else
            {
                bool started = false;
                try
                {
                    SmuTransport.WithDevice(cpu, smu =>
                    {
                        started = true;
                        Run(smu.Send);
                        return true;
                    });
                }
                catch (Exception ex) when (!started && SmuTransport.IsTransportError(ex))
                {
                    results[0] = new(steps[0].Label, Outcome.NotSent, ex.Message, steps[0].Domain)
                        { TransientBusy = true };
                }
            }
            return results;
        }

        static string Describe(Target target, SmuReply reply)
        {
            string raw = reply.RawStatus is uint code ? $"0x{code:X2}" : "none";
            return FormattableString.Invariant(
                $"{target.Box.Name} 0x{target.Code:X2} · status {raw} · {reply.Elapsed.TotalMilliseconds:F1} ms");
        }
    }

    public bool CanRestore => false;
    public IReadOnlyList<OperationResult> Restore() =>
        [new("Restore", Outcome.NotSent, "No verified AMD snapshot. A zero offset is a separate manual change.")];

    public void Invalidate() { } // No cached readings. An unknown write survives invalidation.
    public void Dispose() { lock (sync) disposed = true; }
}
