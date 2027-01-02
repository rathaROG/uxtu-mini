using System.Runtime.Intrinsics.X86;

namespace UxtuMini.Core.Intel;

public sealed class IntelAdapter : ICpuAdapter
{
    private sealed record Change(IntelField Field, ulong Before, ulong After);
    private readonly CpuIdentity cpu;
    private readonly IntelRegisters? simulated;
    private readonly bool simulatedPackageSensor;
    private readonly object sync = new();
    private Change[] restore = [];
    private bool disposed;

    public IntelAdapter(CpuIdentity cpu) => this.cpu = cpu;

    // This overload uses only the supplied in-memory transport, even on failure.
    public IntelAdapter(CpuIdentity cpu, Func<uint, ulong> read, Action<uint, ulong> write,
        bool packageSensor = false) : this(cpu)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(write);
        simulated = new IntelRegisters(cpu.Model, read, write);
        simulatedPackageSensor = packageSensor;
    }

    private bool Voltage => IntelModels.SupportsFlatOffsets(cpu.Model);
    private bool Thermal => IntelModels.SupportsTccOffset(cpu.Model);
    private bool Known => cpu.Vendor == "GenuineIntel" && cpu.Family == 6 &&
        cpu.Stepping is >= 0 and <= 15 && (Voltage || Thermal);

    private T Access<T>(Func<IntelRegisters, T> operation) => simulated is null
        ? IntelRegisters.WithDevice(cpu.Model, operation) : operation(simulated);

    // Only used if the monitoring library supplies no temperature. CPUID.06H
    // EAX[6] advertises the package sensor independently of TCC programmability.
    public int? ReadPackageTemperature()
    {
        lock (sync)
        {
            if (disposed || !Known || IntelModels.ThermalOnlyFamily(cpu.Model) == null) return null;
            bool available = simulated != null ? simulatedPackageSensor :
                X86Base.IsSupported && X86Base.CpuId(0, 0).Eax >= 6 && (X86Base.CpuId(6, 0).Eax & 0x40) != 0;
            if (!available) return null;
            try { return Access(regs => regs.PackageTemperature()); }
            catch (Exception ex) when (HardwareError(ex)) { return null; }
        }
    }

    public Capabilities Probe() => ProbeControls(null);

    public Capabilities ProbeFor(TuneRequest request) =>
        ProbeControls(request ?? throw new ArgumentNullException(nameof(request)));

    private Capabilities ProbeControls(TuneRequest? request)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var name = $"Intel model 0x{cpu.Model:X2}";
            Capabilities Unavailable(string reason)
            {
                var off = ControlRange.Disabled(reason);
                return new(name, off, off, off);
            }

            if (!Known) return Unavailable("Unrecognized Intel CPU. Monitoring only.");
            // Reject invalid batches before opening the device, including a stale
            // sign-in request that pairs a valid target with unsupported offsets.
            string voltageReason = $"Voltage control is unavailable on {IntelModels.ThermalOnlyFamily(cpu.Model) ?? name}.";
            if (!Voltage && (request?.Core != null || request?.Cache != null)) return Unavailable(voltageReason);
            if (!Thermal && request?.Temperature != null) return Unavailable("No thermal offset for this Intel model.");
            if (request is { Core: null, Cache: null, Temperature: null }) return Unavailable("No settings selected.");
            try
            {
                return Access(regs =>
                {
                    ControlRange Check(IntelField field, int? requested)
                    {
                        if (field != IntelField.Temperature && !Voltage) return ControlRange.Disabled(voltageReason);
                        if (request != null && !requested.HasValue) return ControlRange.Disabled("Not requested.");
                        try
                        {
                            ulong raw = regs.Read(field, out var sample);
                            var range = regs.Range(field, raw);
                            if (sample.HasValue) range = range with { Mailbox = sample };
                            // Adjacent mailbox steps can round to the same whole mV.
                            if (field != IntelField.Temperature && range.Current is int mv && mv < 0 &&
                                range.Allows(mv) && regs.Encode(field, raw, mv) == raw)
                                return range with { ExactOffset = true };
                            return range;
                        }
                        catch (Exception ex) when (ex is not HardwareBusyException && HardwareError(ex))
                        {
                            return ControlRange.Disabled(ex.Message);
                        }
                    }
                    return new Capabilities(name, Check(IntelField.Core, request?.Core),
                        Check(IntelField.Cache, request?.Cache), Check(IntelField.Temperature, request?.Temperature));
                });
            }
            catch (HardwareBusyException ex) { return Capabilities.Busy(name, ex); }
            catch (Exception ex) when (HardwareError(ex)) { return Unavailable(ex.Message); }
        }
    }

    public IReadOnlyList<OperationResult> Apply(TuneRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!Known) throw new ArgumentException("Unsupported Intel CPU.");
            if (!Voltage && (request.Core.HasValue || request.Cache.HasValue))
                throw new ArgumentException("No voltage control for this Intel model.");
            if (request.Temperature.HasValue && !Thermal)
                throw new ArgumentException("No thermal offset for this Intel model.");
            if (request.Core is < -250 or > 0 || request.Cache is < -250 or > 0)
                throw new ArgumentException("Intel offsets must be between −250 and 0 mV.");
            if (request.Temperature is < 40 or > 127)
                throw new ArgumentException("Invalid Intel thermal target.");

            var edits = new List<(IntelField Field, int Value)>();
            if (request.Temperature is int target) edits.Add((IntelField.Temperature, target));
            if (request.Core is int core) edits.Add((IntelField.Core, core));
            if (request.Cache is int cache) edits.Add((IntelField.Cache, cache));
            if (edits.Count == 0) throw new ArgumentException("Select a setting first.");

            var fields = edits.Select(e => e.Field).ToArray();
            return Execute(fields, (regs, i, raw) => regs.Encode(fields[i], raw, edits[i].Value), restoring: false);
        }
    }

    public bool CanRestore { get { lock (sync) return restore.Length > 0; } }

    public IReadOnlyList<OperationResult> Restore()
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var snapshot = restore;
            if (snapshot.Length == 0)
                return [new("Restore", Outcome.NotSent, "No verified changes to restore.")];
            return Execute(snapshot.Select(c => c.Field).ToArray(), (_, i, raw) =>
            {
                if (raw != snapshot[i].After)
                {
                    restore = [];
                    throw new InvalidOperationException("Hardware state changed. Restore cancelled.");
                }
                // Restore only the offset, preserving any other bits firmware
                // returned at verification. The exact drift check still applies.
                return snapshot[i].Field == IntelField.Temperature ? snapshot[i].Before :
                    IntelRegisters.WithOffset(raw, snapshot[i].Before);
            }, restoring: true);
        }
    }

    private IReadOnlyList<OperationResult> Execute(IntelField[] fields,
        Func<IntelRegisters, int, ulong, ulong> desired, bool restoring)
    {
        static VoltageDomain? Domain(IntelField field) => field switch
        {
            IntelField.Core => VoltageDomain.Core,
            IntelField.Cache => VoltageDomain.Cache,
            _ => null
        };
        var results = fields.Select(f => new OperationResult(f.ToString(), Outcome.Skipped,
            "Stopped before this operation.", Domain(f))).ToArray();
        int index = 0;
        try
        {
            return Access(regs =>
            {
                // Capture and validate every selected field under the same lock before any tuning.
                var plan = new Change[fields.Length];
                for (index = 0; index < fields.Length; index++)
                {
                    ulong raw = regs.Read(fields[index]);
                    plan[index] = new(fields[index], raw, desired(regs, index, raw));
                }

                var changed = new List<Change>();
                for (index = 0; index < plan.Length; index++)
                {
                    var item = plan[index];
                    var result = Perform(regs, item);
                    results[index] = result with { Domain = Domain(item.Field) };
                    if (result.Status != Outcome.Verified)
                    {
                        if (result.Status == Outcome.Unknown) restore = [];
                        break;
                    }
                    if (item.Before != item.After)
                        changed.Add(result.IntelOffset is { } voltage ? item with { After = voltage.Observed } : item);
                }

                // Preserve an existing undo on a no-op. Never write a positive or out-of-range
                // value, including via undo. Don't offer a partial snapshot as a complete restore.
                if (changed.Count > 0)
                {
                    restore = !restoring && !results.Any(r => r.Status == Outcome.Unknown) &&
                        changed.All(c => regs.Restorable(c.Field, c.Before)) ? changed.ToArray() : [];
                }
                return results;
            });
        }
        catch (Exception ex) when (HardwareError(ex) && index < fields.Length)
        {
            results[index] = new(fields[index].ToString(), Outcome.NotSent, ex.Message, Domain(fields[index]))
                { TransientBusy = true };
            return results;
        }
    }

    private static OperationResult Perform(IntelRegisters regs, Change change)
    {
        var label = change.Field.ToString();
        bool thermal = change.Field == IntelField.Temperature;
        OperationResult Readback(Outcome status, string detail, ulong observed, string message) => new(label, status, detail)
        {
            IntelOffset = thermal ? null : new((uint)change.Before, (uint)change.After, (uint)observed),
            Message = message
        };
        bool dispatched = false, acknowledged = false;
        try
        {
            // A previous operation in this batch or another tool may have altered the field.
            if (regs.Read(change.Field) != change.Before)
                return new(label, Outcome.NotSent, "Hardware state changed while preparing this request.") { TransientBusy = true };
            var observed = change.Before;
            if (change.Before != change.After)
            {
                regs.Write(change.Field, change.After, () => dispatched = true);
                acknowledged = true;
                observed = regs.Read(change.Field);
                if (!regs.Matches(change.Field, observed, change.After))
                {
                    if (thermal)
                        return new(label, Outcome.Failed, "Readback did not match the requested setting. The firmware may limit this target.")
                            { Message = "The firmware may limit this target" };
                    var target = regs.Range(change.Field, change.After).Current;
                    var actual = regs.Range(change.Field, observed).Current;
                    bool unchanged = regs.Matches(change.Field, observed, change.Before);
                    var reason = actual == target ? "The raw offsets differ despite rounding to the same mV." :
                        unchanged ? "The readback did not change. Mini can’t confirm the BIOS setting." :
                        "The CPU returned a different offset.";
                    return Readback(Outcome.Failed, $"Requested {target} mV. Read back {actual} mV. {reason}", observed,
                        actual == target ? "Raw offsets differ despite rounding" :
                        unchanged ? $"Unchanged after requesting {target} mV" : $"Requested {target} mV");
                }
            }
            var unit = thermal ? "°C" : "mV";
            var value = regs.Range(change.Field, observed).Current;
            return Readback(Outcome.Verified, $"{value} {unit}" + (dispatched ? "" : " (unchanged)"), observed,
                dispatched ? "Applied" : "Already set");
        }
        catch (MailboxRejected ex) when (dispatched && !acknowledged)
        {
            return new(label, Outcome.Failed, ex.Message);
        }
        catch (Exception ex) when (HardwareError(ex))
        {
            // A lost response or unreadable expected result is not proof of rejection.
            return new(label, dispatched ? Outcome.Unknown : Outcome.NotSent, ex.Message) { TransientBusy = !dispatched };
        }
    }

    private static bool HardwareError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException
            or NotSupportedException or InvalidDataException or System.Threading.WaitHandleCannotBeOpenedException;

    public void Invalidate() { lock (sync) restore = []; }
    public void Dispose() { lock (sync) { disposed = true; restore = []; } }
}
