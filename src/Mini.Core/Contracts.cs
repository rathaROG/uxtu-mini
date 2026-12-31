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
public sealed record Capabilities(string Platform, ControlRange Core, ControlRange Cache, ControlRange Temperature);
public sealed record TuneRequest(int? Temperature = null, int? Core = null, int? Cache = null);
public enum Outcome { Verified, Accepted, NotSent, Failed, Unknown, Skipped }
public enum VoltageDomain { Core, Cache }
public sealed record IntelOffsetReadback(uint Before, uint Requested, uint Observed);
public sealed record OperationResult(string Label, Outcome Status, string Detail, VoltageDomain? Domain = null)
{
    public IntelOffsetReadback? IntelOffset { get; init; }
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
