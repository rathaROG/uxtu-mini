namespace UxtuMini.Core;

/// <summary>A pending record must survive process failure, including a failed completion write.</summary>
public interface IWriteJournal
{
    string? BlockReason();
    void Begin(CpuIdentity cpu, TuneRequest? request);
    void Complete(bool uncertain, IReadOnlyList<OperationResult> results);
}

/// <summary>Runs manual and approved sign-in requests synchronously under the caller’s machine-wide lock.</summary>
public sealed class TuningSession(ICpuAdapter device, CpuIdentity cpu, IWriteJournal journal, Func<string?> conflict)
{
    private bool blocked;
    public bool CanRestore => !blocked && device.CanRestore;

    // Only first-step contention is safe to classify without dispatch history.
    // A later AMD busy response requires proof of a previously accepted repeat.
    public static bool IsTransientBusy(IReadOnlyList<OperationResult> results) =>
        results.Count > 0 && results[0] is { TransientBusy: true, Status: Outcome.NotSent or Outcome.Failed } &&
        results.Skip(1).All(r => r.Status == Outcome.Skipped);

    public static void Validate(Capabilities capabilities, TuneRequest request)
    {
        if (request is { Core: null, Cache: null, Temperature: null })
            throw new ArgumentException("Select at least one change.");
        Check(capabilities.Core, request.Core, "CPU voltage");
        Check(capabilities.Cache, request.Cache, "Cache voltage");
        Check(capabilities.Temperature, request.Temperature, "Temperature");
        if (request.Core > 0 || request.Cache > 0)
            throw new ArgumentException("Positive offsets are disabled in this release.");
        static void Check(ControlRange range, int? value, string name)
        {
            if (value is int n && !range.Allows(n))
                throw new ArgumentException(range.Unavailable ?? $"{name} must be between {range.Min} and {range.Max}.");
        }
    }

    // Mini's two controls have separate validation and failure outcomes. Keep
    // the two AMD limit commands and a linked Intel voltage pair together.
    public IReadOnlyList<OperationResult> ExecuteControls(TuneRequest request, Func<bool> stillAllowed) =>
        Execute(request, stillAllowed, independent: true);

    public IReadOnlyList<OperationResult> Execute(TuneRequest? request, Func<bool>? stillAllowed = null) =>
        Execute(request, stillAllowed, independent: false);

    private IReadOnlyList<OperationResult> Execute(TuneRequest? request, Func<bool>? stillAllowed, bool independent)
    {
        if (blocked) return Unsent("State unknown. Restart Windows before tuning again.");
        var groups = new List<(TuneRequest Target, OperationResult? Problem)>();
        try
        {
            if (journal.BlockReason() is string block) return Unsent(block);
            if (conflict() is string reason)
                return [new("CPU", Outcome.NotSent, reason) { TransientBusy = true }];
            if (independent && request != null)
            {
                if (request.Temperature != null) Check(new(request.Temperature), null);
                if (request.Core != null || request.Cache != null)
                    Check(request with { Temperature = null }, request.Core != null ? VoltageDomain.Core : VoltageDomain.Cache);
                if (groups.Count == 0) return Unsent("Select at least one change.");
                if (groups.All(g => g.Problem != null)) return groups.Select(g => g.Problem!).ToArray();
            }
            else if (request != null)
            {
                var controls = device.ProbeFor(request);
                if (controls.AccessBusy)
                    return [new("CPU", Outcome.NotSent, controls.Temperature.Unavailable ?? "CPU interface busy.")
                        { TransientBusy = true }];
                Validate(controls, request);
            }
            else if (!CanRestore) return Unsent("No valid restore snapshot.");
            if (stillAllowed != null && !stillAllowed()) return Unsent("Request cancelled before dispatch.");
            journal.Begin(cpu, request);
        }
        catch (Exception ex) when (ex is IOException or HardwareBusyException)
        {
            // This includes a journal locked between the approval check and
            // Begin. A failure at Complete below is always uncertain instead.
            return [new("CPU", Outcome.NotSent, ex.Message) { TransientBusy = true }];
        }
        catch (Exception ex) { return Unsent(ex.Message); }

        IReadOnlyList<OperationResult> results = [];
        try
        {
            if (independent)
            {
                var steps = new List<OperationResult>();
                results = steps;
                foreach (var (target, problem) in groups)
                {
                    if (problem != null) { steps.Add(problem); continue; }
                    if (stillAllowed != null && !stillAllowed())
                    {
                        steps.Add(new("CPU", Outcome.NotSent, "Request cancelled before dispatch.") { TransientBusy = true });
                        break;
                    }
                    var outcome = device.Apply(target);
                    if (outcome.Count == 0) throw new InvalidOperationException("No result from the CPU adapter.");
                    steps.AddRange(outcome);
                    if (outcome.Any(r => r.Status == Outcome.Unknown))
                    {
                        if (target.Temperature != null && request is { Core: not null } or { Cache: not null })
                            steps.Add(new("Voltage", Outcome.Skipped, "Temperature write status unknown.",
                                request.Core != null ? VoltageDomain.Core : VoltageDomain.Cache));
                        break;
                    }
                }
            }
            else results = stillAllowed != null && !stillAllowed() ? Unsent("Request cancelled before dispatch.")
                : request == null ? device.Restore() : device.Apply(request);
            if (results.Count == 0) throw new InvalidOperationException("No result from the CPU adapter.");
            blocked = results.Any(r => r.Status == Outcome.Unknown);
            journal.Complete(blocked, results);
            return results;
        }
        catch (Exception ex)
        {
            // The durable pending record remains. Never blindly repeat a possibly sent command.
            blocked = true;
            return [.. results, new(results.Count > 0 ? "Recovery" : "CPU", Outcome.Unknown,
                ex.Message + " Restart Windows before trying again.")];
        }

        void Check(TuneRequest target, VoltageDomain? domain)
        {
            var label = domain?.ToString() ?? "Temperature";
            Capabilities caps;
            try { caps = device.ProbeFor(target); }
            catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
            {
                groups.Add((target, new(label, Outcome.NotSent, ex.Message, domain) { TransientBusy = true }));
                return;
            }
            try
            {
                if (caps.AccessBusy)
                {
                    groups.Add((target, new(label, Outcome.NotSent, caps.Temperature.Unavailable ?? "CPU interface busy.",
                        domain) { TransientBusy = true }));
                    return;
                }
                Validate(caps, target);
                groups.Add((target, null));
            }
            catch (ArgumentException ex)
            {
                // A missing reading can recover. A readable range that
                // excludes the selected value is a definite validation error.
                bool unavailable = target.Temperature != null && !caps.Temperature.Available ||
                    target.Core != null && !caps.Core.Available || target.Cache != null && !caps.Cache.Available;
                groups.Add((target, new(label, Outcome.NotSent, ex.Message, domain) { TransientBusy = unavailable }));
            }
        }
    }

    public void Invalidate() => device.Invalidate();

    private static OperationResult[] Unsent(string reason) => [new("CPU", Outcome.NotSent, reason)];
}
