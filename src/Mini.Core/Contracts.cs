namespace UxtuMini.Core;

public sealed record CpuIdentity(string Vendor, int Family, int Model, int Stepping, string Name);
public readonly record struct IntelMailboxSample(ulong BeforeQuery, ulong Reply);
public sealed record ControlRange(int Min, int Max, int? Current = null, string? Unavailable = null)
{
    // True only when the displayed negative Intel offset reproduces its exact hardware encoding.
    public bool ExactOffset { get; init; }
    // Snapshot of the existing Intel probe, never used to authorize a write.
    public IntelMailboxSample? Mailbox { get; init; }
    public bool Available => Unavailable is null && Max >= Min;
    public bool Allows(int value) => Available && value >= Min && value <= Max;
    public static ControlRange Disabled(string reason) => new(0, 0, null, reason);
}
// Only raised when a hardware lock could not be acquired before accessing
// the device. A timeout after sending a command is a different failure.
public sealed class HardwareBusyException(string message) : TimeoutException(message);

public sealed record Capabilities(string Platform, ControlRange Core, ControlRange Cache, ControlRange Temperature)
{
    public bool AccessBusy { get; init; }

    internal static Capabilities Busy(string platform, HardwareBusyException cause)
    {
        var off = ControlRange.Disabled(cause.Message);
        return new(platform, off, off, off) { AccessBusy = true };
    }
}
public sealed record TuneRequest(int? Temperature = null, int? Core = null, int? Cache = null);
public enum Outcome { Verified, Accepted, NotSent, Failed, Unknown, Skipped }
public enum VoltageDomain { Core, Cache }
public sealed record IntelOffsetReadback(uint Before, uint Requested, uint Observed);
public sealed record OperationResult(string Label, Outcome Status, string Detail, VoltageDomain? Domain = null)
{
    public IntelOffsetReadback? IntelOffset { get; init; }
    // This step encountered contention. Only the complete live batch can
    // establish whether another interval is safe. Never infer it from text.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool TransientBusy { get; init; }
    // A concise explanation for the control row. Keep the complete diagnostic
    // Detail in reports, including register values and firmware traces.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Message { get; init; }
}
public interface ICpuAdapter : IDisposable
{
    Capabilities Probe();
    // Adapters with per-control I/O can avoid querying unrelated controls during validation.
    Capabilities ProbeFor(TuneRequest request) => Probe();
    IReadOnlyList<OperationResult> Apply(TuneRequest request);
    bool CanRestore { get; }
    IReadOnlyList<OperationResult> Restore();
    void Invalidate();
}
