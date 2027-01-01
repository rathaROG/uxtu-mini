using System;
using System.Collections.Generic;
using System.Linq;
using UxtuMini.Core;

namespace UxtuMini.Platform;

internal sealed record ReapplyChoices(TuneRequest Targets, bool FromReadback = false, bool Inexact = false);

// Missing evidence blocks this attempt. It is not evidence of a changed session.
internal sealed class SignInInfoUnavailableException(string message) : InvalidOperationException(message);

// Stored only in the machine journal. A saved form, a command-line argument
// or a scheduled task on its own cannot authorize a CPU request.
internal sealed record SignInPlan(Guid Revision, string Build, string Bios, TuneRequest Targets,
    string Boot, string Logon, bool Unverified, string Marker, int ReleaseSeries = 0)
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

    internal bool CoversManual(TuneRequest? request) =>
        request != null && request.Core != 0 && request.Cache != 0 && Matches(Targets, request);

    internal static bool NothingSent(IReadOnlyList<OperationResult> results) =>
        results.Any(r => r.Status == Outcome.NotSent) &&
        results.All(r => r.Status is Outcome.NotSent or Outcome.Skipped);

    internal bool MatchesResults(TuneRequest? request, IReadOnlyList<OperationResult> results) =>
        Targets == request && results.Count != 0 &&
        results.All(r => r.Status == (Unverified ? Outcome.Accepted : Outcome.Verified) &&
            (r.Domain switch
            {
                null => Targets.Temperature != null,
                VoltageDomain.Core => Targets.Core != null,
                VoltageDomain.Cache => Targets.Cache != null,
                _ => false
            })) &&
        (Targets.Temperature == null || results.Any(r => r.Domain == null)) &&
        (Targets.Core == null || results.Any(r => r.Domain == VoltageDomain.Core)) &&
        (Targets.Cache == null || results.Any(r => r.Domain == VoltageDomain.Cache));

    internal static ReapplyChoices Choices(SessionJournal journal, CpuIdentity cpu, Capabilities controls)
    {
        static int? Available(ControlRange range, int? value) => value is int n && range.Allows(n) ? n : null;
        var saved = journal.CanReapply(cpu) ? journal.SavedFor(cpu) : null;
        var targets = new TuneRequest(Available(controls.Temperature, saved?.Temperature),
            Available(controls.Core, saved?.Core), Available(controls.Cache, saved?.Cache));
        if (journal.VoltageNeedsReview(cpu)) return new(targets with { Core = null, Cache = null });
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
        Capabilities controls, SignInEvidence? now, string bios, bool fromReadback = false, int reapplySeconds = 0)
    {
        if (!RepeatIntervals.Contains(reapplySeconds)) throw new ArgumentOutOfRangeException(nameof(reapplySeconds));
        if (now == null || string.IsNullOrWhiteSpace(bios) || bios == "unknown")
            throw new InvalidOperationException("Windows session or BIOS information is unavailable. Apply at sign-in stays off.");
        journal.CheckShutdown(cpu, () => now);
        if ((requested.Core != null || requested.Cache != null) &&
            (journal.VoltageNeedsReview(cpu) || fromReadback && !now.Clean))
            throw new InvalidOperationException("The last shutdown could not be verified. Apply voltage manually before selecting it for sign-in.");
        if (fromReadback)
        {
            // Rebuild from a fresh probe under the writer lock after consent.
            // Even adding or losing a domain invalidates the displayed pair.
            var fresh = Choices(journal, cpu, controls);
            if (!fresh.FromReadback || requested.Core != fresh.Targets.Core ||
                requested.Cache != fresh.Targets.Cache || !Matches(fresh.Targets, requested))
                throw new InvalidOperationException("The readback changed. Review the current values and try again.");
        }
        else if (!journal.CanReapply(cpu) || !Matches(journal.SavedFor(cpu), requested))
            throw new InvalidOperationException("Apply these values manually before selecting them for sign-in.");
        TuningSession.Validate(controls, requested);
        bool intel = cpu.Vendor == "GenuineIntel";
        var plan = new SignInPlan(Guid.NewGuid(), OperationReport.Version, bios, requested, now.Boot, now.Logon,
            !intel, journal.MarkBoot(), CurrentSeries) { ReapplySeconds = reapplySeconds };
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
            string.IsNullOrWhiteSpace(Bios) || Bios == "unknown" ||
            string.IsNullOrWhiteSpace(Boot) || string.IsNullOrWhiteSpace(Logon) || string.IsNullOrWhiteSpace(Marker) ||
            Unverified != (cpu.Vendor != "GenuineIntel") || journal.ApprovedFor(cpu) != this ||
            Targets == null || !journal.CanReapply(cpu) || !Matches(journal.SavedFor(cpu), Targets))
            return "Saved CPU settings changed or need review.";
        if ((Targets.Core != null || Targets.Cache != null) && journal.VoltageNeedsReview(cpu))
            return journal.NeedsUpgradeReview(cpu) ? "Confirm voltage once after the upgrade." :
                "Windows could not confirm a clean shutdown.";
        return null;
    }

    internal bool StillApproved(SessionJournal journal, CpuIdentity cpu, string bios) =>
        bios == Bios && ApprovalProblem(journal, cpu) == null;

    internal static SignInPlan? Claim(SessionJournal journal, CpuIdentity cpu,
        SignInEvidence? now, string bios, bool taskEnabled)
    {
        var plan = Reserve(journal, cpu, now);
        plan?.CheckEnvironment(journal, cpu, bios, taskEnabled);
        return plan;
    }

    internal void CheckEnvironment(SessionJournal journal, CpuIdentity cpu, string bios, bool taskEnabled)
    {
        if (journal.ApprovedFor(cpu) != this) throw new InvalidOperationException("Sign-in settings changed.");
        if (taskEnabled && (string.IsNullOrWhiteSpace(bios) || bios == "unknown"))
            throw new SignInInfoUnavailableException("The BIOS version is unavailable.");
        string? reason = !taskEnabled ? "The Windows sign-in task is unavailable." :
            Bios != bios ? "The BIOS version changed." : null;
        if (reason == null) return;
        journal.SetApproval(cpu, null);
        throw new InvalidOperationException(DisabledMessage + " " + reason);
    }

    // Reserve under the writer lock before waiting on sensors, Task Scheduler
    // or diagnostics. An interrupted startup then consumes only this logon.
    internal static SignInPlan? Reserve(SessionJournal journal, CpuIdentity cpu, SignInEvidence? now)
    {
        journal.CheckShutdown(cpu, () => now);
        var plan = journal.ApprovedFor(cpu);
        if (plan == null) return null;
        if (now == null && journal.CurrentBoot() == plan.Marker && plan.ApprovalProblem(journal, cpu) == null)
            throw new SignInInfoUnavailableException("Windows startup history is unavailable.");
        string? reason = now == null ? "Windows startup history is unavailable." :
            now.Boot == plan.Boot && journal.CurrentBoot() != plan.Marker ? "The Windows boot marker changed." :
            now.Boot != plan.Boot && !now.Clean ? "Windows could not confirm a clean shutdown." :
            now.Boot != plan.Boot && now.PreviousBoot != plan.Boot ? "Mini missed a Windows startup." :
            plan.ApprovalProblem(journal, cpu);
        if (reason != null || now == null)
        {
            journal.SetApproval(cpu, null);
            throw new InvalidOperationException(DisabledMessage + " " + reason);
        }
        if (plan.Boot == now.Boot && plan.Logon == now.Logon) return null;
        var claimed = plan with { Boot = now.Boot, Logon = now.Logon, Marker = journal.MarkBoot() };
        journal.SetApproval(cpu, claimed);
        return claimed;
    }
}
