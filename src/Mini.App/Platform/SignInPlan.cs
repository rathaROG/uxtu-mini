using System;
using System.Collections.Generic;
using System.Linq;
using UxtuMini.Core;

namespace UxtuMini.Platform;

internal sealed record ReapplyChoices(TuneRequest Targets, bool FromReadback = false, bool Inexact = false);

// Stored only in the machine journal. A saved form, a command-line argument
// or a scheduled task on its own cannot authorize a CPU request.
internal sealed record SignInPlan(Guid Revision, string Build, TuneRequest Targets, string Logon,
    bool Unverified, string Marker, int ReleaseSeries = 0)
{
    // Older approvals authorize one sign-in request. A preferences file alone
    // cannot expand that approval to recurring writes.
    public int ReapplySeconds { get; init; }
    internal static ReadOnlySpan<int> RepeatIntervals => [0, 5, 10, 30, 60];
    internal const string DisabledMessage = "Apply at sign-in is off.";

    // The original private builds omitted ReleaseSeries. Pin their compatibility
    // range so future releases reusing those numbers still obey the running version.
    private const int CurrentSeries = 1;
    private static readonly Version FirstPrivate = new(0, 2, 0);
    private static readonly Version LastPrivate = new(0, 4, 0);
    private static readonly Version FirstRelease = new(0, 1, 0);
    private static readonly Version Running = Version.Parse(OperationReport.Version);

    internal static string Describe(TuneRequest targets, bool intel)
    {
        var parts = new List<string>();
        if (targets.Temperature is int t) parts.Add($"{t} °C");
        if (targets.Core is int core)
            parts.Add(intel ? $"Core {DraftField.Format(core)} mV" : $"All cores {DraftField.Format(core)} steps");
        if (targets.Cache is int cache) parts.Add($"Cache {DraftField.Format(cache)} mV");
        return string.Join("  ·  ", parts);
    }

    internal static bool Matches(TuneRequest? available, TuneRequest? selected) =>
        available != null && selected != null && selected != new TuneRequest() &&
        (selected.Temperature == null || available.Temperature == selected.Temperature) &&
        (selected.Core == null || available.Core == selected.Core) &&
        (selected.Cache == null || available.Cache == selected.Cache);

    internal static TuneRequest Added(TuneRequest? retained, TuneRequest requested) => new(
        requested.Temperature == retained?.Temperature ? null : requested.Temperature,
        requested.Core == retained?.Core ? null : requested.Core,
        requested.Cache == retained?.Cache ? null : requested.Cache);

    internal static bool NothingSent(IReadOnlyList<OperationResult> results) =>
        results.Any(r => r.Status == Outcome.NotSent) &&
        results.All(r => r.Status is Outcome.NotSent or Outcome.Skipped);

    internal bool MatchesResults(TuneRequest? request, IReadOnlyList<OperationResult> results) =>
        request != null && Matches(Targets, request) && results.Count != 0 &&
        results.All(r => r.Status == (Unverified ? Outcome.Accepted : Outcome.Verified) &&
            (r.Domain switch
            {
                null => request.Temperature != null && !FieldResult.IsGeneral(r),
                VoltageDomain.Core => request.Core != null,
                VoltageDomain.Cache => request.Cache != null,
                _ => false
            })) &&
        (request.Temperature == null || results.Any(r => r.Domain == null)) &&
        (request.Core == null || results.Any(r => r.Domain == VoltageDomain.Core)) &&
        (request.Cache == null || results.Any(r => r.Domain == VoltageDomain.Cache));

    internal static ReapplyChoices Choices(SessionJournal journal, CpuIdentity cpu, Capabilities controls)
    {
        static int? Available(ControlRange range, int? value) => value is int n && range.Allows(n) ? n : null;
        var saved = journal.CanReapply(cpu) ? journal.SavedFor(cpu) : null;
        var targets = new TuneRequest(Available(controls.Temperature, saved?.Temperature),
            Available(controls.Core, saved?.Core), Available(controls.Cache, saved?.Cache));
        if (!journal.CanRememberOffsets(cpu)) return new(targets);

        // Earlier versions could leave an Intel offset active without saving
        // its value. Never infer Cache from Core or round either live offset.
        static int? Negative(ControlRange range) => range.Available && range.Current < 0 ? range.Current : null;
        var core = Negative(controls.Core);
        var cache = Negative(controls.Cache);
        if (core == null && cache == null) return new(targets);
        if (core is int c && (!controls.Core.ExactOffset || !controls.Core.Allows(c)) ||
            cache is int k && (!controls.Cache.ExactOffset || !controls.Cache.Allows(k)))
            return new(targets, Inexact: true);
        return new(targets with { Core = core, Cache = cache }, FromReadback: true);
    }

    internal static SignInPlan Approve(SessionJournal journal, CpuIdentity cpu, TuneRequest requested,
        Capabilities controls, string logon, bool fromReadback = false, int reapplySeconds = 0)
    {
        if (!RepeatIntervals.Contains(reapplySeconds)) throw new ArgumentOutOfRangeException(nameof(reapplySeconds));
        // A retained choice may be temporarily unavailable. Only newly
        // selected values need a fresh probe. Every dispatch validates again.
        var existing = journal.ApprovedFor(cpu);
        var retained = existing?.ApprovalProblem(journal, cpu) == null ? existing?.Targets : null;
        if (journal.PausedFor(cpu) == requested) retained = requested;
        var added = Added(retained, requested);
        if (fromReadback)
        {
            // Rebuild from a fresh probe under the writer lock after consent.
            // Even adding or losing a domain invalidates the displayed pair.
            var fresh = Choices(journal, cpu, controls);
            if (!fresh.FromReadback || requested.Core != fresh.Targets.Core ||
                requested.Cache != fresh.Targets.Cache ||
                requested.Temperature != null && journal.SavedFor(cpu)?.Temperature != requested.Temperature)
                throw new InvalidOperationException("The readback changed. Review the current values and try again.");
        }
        else if (!journal.CanReapply(cpu) || !Matches(journal.SavedFor(cpu), requested))
            throw new InvalidOperationException("Apply these values manually before selecting them for sign-in.");
        if (added != new TuneRequest()) TuningSession.Validate(controls, added);
        bool intel = cpu.Vendor == "GenuineIntel";
        var plan = new SignInPlan(Guid.NewGuid(), OperationReport.Version, requested, logon, !intel,
            journal.MarkBoot(), CurrentSeries) { ReapplySeconds = reapplySeconds };
        if (fromReadback) journal.RememberOffsets(cpu, plan);
        else journal.SetApproval(cpu, plan);
        return plan;
    }

    private bool CompatibleBuild()
    {
        // Mini writes exactly three canonical version components. Version.TryParse
        // alone would accept shortened, padded or four-component build strings.
        if (!Version.TryParse(Build, out var version) || version.Build < 0 || version.ToString(3) != Build)
            return false;
        return ReleaseSeries switch
        {
            0 => version >= FirstPrivate && version <= LastPrivate,
            CurrentSeries => version >= FirstRelease && version <= Running,
            _ => false
        };
    }

    internal string? ApprovalProblem(SessionJournal journal, CpuIdentity cpu)
    {
        if (!CompatibleBuild())
            return "This version of Mini can’t use the saved approval. Select your values again under Apply at sign-in.";
        if (Revision == Guid.Empty || !RepeatIntervals.Contains(ReapplySeconds) ||
            string.IsNullOrWhiteSpace(Marker) ||
            Unverified != (cpu.Vendor != "GenuineIntel") || journal.ApprovedFor(cpu) != this ||
            Targets == null || !journal.CanReapply(cpu) || !Matches(journal.SavedFor(cpu), Targets))
            return "Saved CPU settings changed or need review.";
        return null;
    }

    // Consume this sign-in before the countdown so Skip and Exit survive a
    // relaunch. The token can be reused after a restart. In 0.3.1 it was
    // stored at the end of a longer, hyphen-separated string.
    internal static SignInPlan? Reserve(SessionJournal journal, CpuIdentity cpu, string logon)
    {
        var plan = journal.ApprovedFor(cpu);
        if (plan == null) return null;
        if (plan.ApprovalProblem(journal, cpu) is string problem) throw new InvalidOperationException(problem);
        var marker = journal.MarkBoot();
        // A missing token limits deduplication to this process. It never vetoes the user's choices.
        if (plan.Marker == marker && !string.IsNullOrEmpty(logon) && (plan.Logon == logon ||
            logon.Length == 16 && plan.Logon?.EndsWith("-" + logon, StringComparison.Ordinal) == true)) return null;
        var claimed = plan with { Logon = logon, Marker = marker };
        journal.SetApproval(cpu, claimed);
        return claimed;
    }
}
