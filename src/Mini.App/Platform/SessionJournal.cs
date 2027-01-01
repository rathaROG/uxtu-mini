using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using UxtuMini.Core;

namespace UxtuMini.Platform;

// The writer mutex protects both the interlock and the last confirmed inputs.
// Only same-boot history describes commands sent this boot. Saved inputs
// are suggestions, never evidence of a current hardware setting.
internal sealed class SessionJournal(Func<string>? path, Func<string> boot, Func<string> user,
    Func<string?>? readBoot = null) : IWriteJournal
{
    internal SessionJournal() : this(() => Path.Combine(PrivateStore.MachinePath, "last-dispatch.json"),
        BootMarker.GetOrCreate, () => PrivateStore.UserSid, BootMarker.Read) { }

    internal static SessionJournal Simulated() => new(null, () => "12345678901234567890123456789012", () => "fixture");

    // Each voltage domain may have been set in a different Windows session.
    // Once verified, retain the result even after the events roll out of the log.
    private sealed record Origin(string Boot, string Marker, bool EndedCleanly = false);
    private sealed record Entry(string Boot, string User, string CPU, string State, DateTimeOffset Time,
        string Operation, int Schema = 0, CpuIdentity? Identity = null, TuneRequest? Request = null,
        TuneRequest? LastSent = null, bool PartialThermal = false, IReadOnlyList<OperationResult>? Results = null,
        TuneRequest? SavedInputs = null, SignInPlan? Approval = null, Guid? SignInRevision = null,
        bool ReviewCore = false, bool ReviewCache = false, Origin? CoreOrigin = null,
        Origin? CacheOrigin = null, TuneRequest? Interrupted = null, TuneRequest? Paused = null,
        bool OffsetsCleared = false, bool LegacyCore = false, bool LegacyCache = false);
    private Entry? current, memory, previous, beforeDispatch;
    private (SignInPlan Plan, bool Repeating)? dispatching;
    private SignInPlan? retain;
    private string? voltageBoot;
    internal Func<SignInEvidence?>? Evidence { get; set; }
    internal string? ManualBios { get; set; }

    private void Save(Entry entry)
    {
        if (path == null) memory = entry;
        else AtomicFile.Write(path(), entry);
        previous = current = entry;
    }

    public string? BlockReason() => BlockReason(migrateLegacy: true);

    private string? BlockReason(bool migrateLegacy)
    {
        const string restart = "Previous write status unknown. Restart Windows before another change.";
        const string invalid = @"Unreadable %ProgramData%\UXTU Mini\last-dispatch.json. Restart Windows before moving that file aside.";
        previous = current = null;
        Entry? prior;
        if (path == null) prior = memory;
        else
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path()));
                var root = document.RootElement;
                prior = root.Deserialize<Entry>();
                if (prior == null) return invalid;
                // Old schema-2 journals omitted the origin properties altogether.
                // A present null can instead mean a current event-log read failed.
                if (prior is { Schema: 2, State: "Complete" } &&
                    !root.TryGetProperty(nameof(Entry.CoreOrigin), out _) &&
                    !root.TryGetProperty(nameof(Entry.CacheOrigin), out _))
                {
                    var saved = prior.SavedInputs ?? prior.LastSent;
                    prior = prior with { LegacyCore = saved?.Core < 0 && !prior.ReviewCore,
                        LegacyCache = saved?.Cache < 0 && !prior.ReviewCache };
                }
            }
            catch (FileNotFoundException) { return null; }
            catch (JsonException) { return invalid; }
        }
        if (prior == null) return null;
        if (string.IsNullOrEmpty(prior.Boot) || prior.Schema is not (0 or 2) ||
            prior.State is not ("Pending" or "Unknown" or "Complete")) return invalid;
        if (prior.Schema == 0)
        {
            if (prior.State == "Complete") return null;
            // Earlier releases used a clock-derived identity. Bind an unresolved
            // record to this boot once, requiring a real restart after migration.
            if (migrateLegacy) Save(prior with { Schema = 2, Boot = boot(), State = "Unknown" });
            return restart;
        }
        if (!Guid.TryParseExact(prior.Boot, "N", out var id) || id == Guid.Empty || prior.Boot != id.ToString("N"))
            return invalid;
        previous = prior;
        if (prior.Boot != CurrentBoot()) return null;
        current = prior;
        return prior.State == "Complete" ? null : restart;
    }

    // Changing consent or marking a saved value for review must never turn
    // an older boot's LastSent into current-boot history.
    private void SaveHistory(Entry entry)
    {
        bool sameBoot = current != null;
        Save(entry);
        if (!sameBoot) current = null;
    }

    private Entry? For(CpuIdentity cpu) =>
        previous is { } entry && entry.Identity == cpu && entry.User == user() ? entry : null;

    internal bool VoltageNeedsReview(CpuIdentity cpu) => For(cpu) is { ReviewCore: true } or { ReviewCache: true };
    internal bool ReviewFor(CpuIdentity cpu, VoltageDomain domain) =>
        (domain == VoltageDomain.Core ? For(cpu)?.ReviewCore : For(cpu)?.ReviewCache) == true;
    internal TuneRequest? InterruptedVoltage(CpuIdentity cpu) => For(cpu)?.Interrupted;
    private static bool UpgradeReview(Entry entry) =>
        (entry.ReviewCore || entry.ReviewCache) && entry.Interrupted == null &&
        (!entry.ReviewCore || entry.LegacyCore) && (!entry.ReviewCache || entry.LegacyCache);
    internal bool NeedsUpgradeReview(CpuIdentity cpu) => For(cpu) is { } entry && UpgradeReview(entry);

    private static TuneRequest? Offsets(int? core, int? cache) =>
        core < 0 || cache < 0 ? new(Core: core < 0 ? core : null, Cache: cache < 0 ? cache : null) : null;

    internal void CheckShutdown(CpuIdentity cpu, Func<SignInEvidence?> evidence)
    {
        if (For(cpu) is not { } entry) return;
        // A crash before Complete may have involved a different value, or
        // even the first voltage request. Keep it separate from saved inputs.
        var attempted = entry.Interrupted;
        if (entry.State != "Complete" && current == null && entry.Request is { } request)
        {
            // An earlier command may have stopped the sequence before voltage.
            // A Pending record with no result is necessarily inconclusive.
            bool Possible(VoltageDomain domain) => entry.Results?.Any(r =>
                r.Domain == domain && r.Status is Outcome.NotSent or Outcome.Skipped) != true;
            attempted = Offsets(request.Core < 0 && Possible(VoltageDomain.Core) ? request.Core : attempted?.Core,
                request.Cache < 0 && Possible(VoltageDomain.Cache) ? request.Cache : attempted?.Cache);
        }

        var saved = SavedFor(cpu);
        SignInEvidence? now = null;
        bool read = false;
        (bool Review, Origin? Source) Check(int? value, int? lastSent, bool flagged, Origin? source, bool legacy)
        {
            if (flagged || !(value < 0) || source?.EndedCleanly == true) return (flagged, source);
            // Only a matching dispatch from this kernel session can identify a
            // missing origin. Never attach a carried value to a later boot.
            if (source == null && (current == null || entry.State != "Complete" || lastSent != value))
                return (legacy || current == null, null);
            if (!read) { now = evidence(); read = true; }
            if (source == null)
                return (false, now == null || string.IsNullOrWhiteSpace(now.Boot) ? null : new(now.Boot, entry.Boot));
            if (now == null || now.Boot == source.Boot)
                return (source.Marker != CurrentBoot(), source);
            return now?.CleanEndOf(source.Boot) == true
                ? (false, source with { EndedCleanly = true }) : (true, source);
        }
        var core = Check(saved?.Core, entry.LastSent?.Core, entry.ReviewCore || attempted?.Core < 0,
            entry.CoreOrigin, entry.LegacyCore);
        var cache = Check(saved?.Cache, entry.LastSent?.Cache, entry.ReviewCache || attempted?.Cache < 0,
            entry.CacheOrigin, entry.LegacyCache);
        var marked = entry with { ReviewCore = core.Review, ReviewCache = cache.Review,
            CoreOrigin = core.Source, CacheOrigin = cache.Source, Interrupted = attempted,
            LegacyCore = entry.LegacyCore && core.Source == null, LegacyCache = entry.LegacyCache && cache.Source == null };
        // If migration missed the original boot, retain only the temperature
        // the user already approved. Never salvage an invalid or interrupted plan.
        if (UpgradeReview(marked) && entry.Approval is { Targets.Temperature: int limit } plan &&
            (plan.Targets.Core != null || plan.Targets.Cache != null) && plan.ApprovalProblem(this, cpu) == null)
            marked = marked with { Approval = plan with { Revision = Guid.NewGuid(), Targets = new(limit) } };
        if (marked != entry) SaveHistory(marked);
    }

    internal string? CurrentBoot() => readBoot == null ? boot() : readBoot();
    internal string MarkBoot() => boot();

    public TuneRequest? SavedFor(CpuIdentity cpu)
    {
        if (previous?.Identity != cpu || previous.User != user()) return null;
        // A completed legacy record already contains successful per-domain values.
        return previous.SavedInputs ?? (previous.State == "Complete" ? previous.LastSent : null);
    }

    public TuneRequest? LastFor(CpuIdentity cpu) => current?.Identity == cpu && current.User == user() ? current.LastSent : null;

    // BlockReason populates current only for this boot. Use the actual dispatch,
    // never the saved inputs, which can combine targets from several requests.
    internal PreviousIntelRequest? PreviousIntelRequestFor(CpuIdentity cpu)
    {
        if (cpu.Vendor != "GenuineIntel" || current is not
            { State: "Complete", Request: { } request, Results: { Count: > 0 } results } entry ||
            entry.Identity != cpu || entry.User != user() || request == new TuneRequest() ||
            results.Any(r => r is not { Status: Outcome.Verified or Outcome.Failed or Outcome.Skipped or Outcome.NotSent }))
            return null;
        return new(entry.Time, request, results, entry.SignInRevision != null);
    }

    internal bool OffsetsCleared(CpuIdentity cpu) => For(cpu)?.OffsetsCleared == true;

    // Capture the journal shown to the user, including older-boot dispatches.
    // An empty request is a placeholder, whereas an explicit zero is a value.
    internal string? ResetToken(CpuIdentity cpu)
    {
        static bool HasValues(TuneRequest? request) => request != null && request != new TuneRequest();
        if (For(cpu) is not { } entry) return null;
        string? recoveryBoot = null;
        if (entry.State is "Pending" or "Unknown")
        {
            // A missing volatile key is normal just after a restart. Establish
            // and verify a different boot before offering to retire this guard.
            if (current != null) return null;
            recoveryBoot = CurrentBoot() ?? MarkBoot();
            if (recoveryBoot == entry.Boot || !Guid.TryParseExact(recoveryBoot, "N", out var id) ||
                id == Guid.Empty || recoveryBoot != id.ToString("N") || CurrentBoot() != recoveryBoot)
                return null;
        }
        else if (entry.State != "Complete" ||
            !HasValues(entry.SavedInputs) && !HasValues(entry.LastSent) && entry.Approval == null && entry.Paused == null &&
            !entry.ReviewCore && !entry.ReviewCache && !entry.LegacyCore && !entry.LegacyCache && entry.Interrupted == null)
            return null;
        return JsonSerializer.Serialize(new { entry, recoveryBoot });
    }

    // Under the writer lock, discard only the confirmed selection and history.
    // A competing dispatch, approval change or recovery record invalidates consent.
    internal void Reset(CpuIdentity cpu, string token)
    {
        if (BlockReason(migrateLegacy: false) is string block) throw new InvalidOperationException(block);
        if (ResetToken(cpu) is not { } expected || expected != token)
            throw new InvalidOperationException("The saved settings changed. Check CPU controls again.");
        SaveHistory(previous! with
        {
            State = "Complete", Operation = "Reset", Time = DateTimeOffset.UtcNow, Request = null, Results = null,
            SavedInputs = null, LastSent = null, Approval = null, Paused = null, SignInRevision = null,
            ReviewCore = false, ReviewCache = false, LegacyCore = false, LegacyCache = false,
            CoreOrigin = null, CacheOrigin = null, Interrupted = null, PartialThermal = false, OffsetsCleared = true
        });
    }

    internal SignInPlan? ApprovedFor(CpuIdentity cpu) =>
        For(cpu) is { State: "Complete", Paused: null } entry ? entry.Approval : null;

    // Pausing revokes consent in the same journal write that remembers the
    // selected values. Resuming requires a new approval after a fresh check.
    internal void PauseReapply(CpuIdentity cpu)
    {
        if (For(cpu) is not { State: "Complete", Approval: { } plan } entry)
            throw new InvalidOperationException("Sign-in settings changed. Check again.");
        SaveHistory(entry with { Approval = null, Paused = plan.Targets });
    }

    internal TuneRequest? PausedFor(CpuIdentity cpu)
    {
        if (For(cpu) is not { State: "Complete", Approval: null, Paused: { } targets } ||
            !CanReapply(cpu) || !SignInPlan.Matches(SavedFor(cpu), targets)) return null;
        if ((targets.Core != null || targets.Cache != null) && VoltageNeedsReview(cpu)) return null;
        return targets;
    }

    internal bool Successful(CpuIdentity cpu) => previous is { State: "Complete", Request: not null,
        Results.Count: > 0 } entry && entry.Identity == cpu && entry.User == user() &&
        entry.Results.All(r => r.Status == (cpu.Vendor == "GenuineIntel" ? Outcome.Verified : Outcome.Accepted));

    internal bool CanReapply(CpuIdentity cpu) => Successful(cpu) ||
        cpu.Vendor == "GenuineIntel" && previous is
        { State: "Complete", Operation: "IntelReadback", Request: null, LastSent: null, Results: null,
          SavedInputs: { Temperature: null } saved } entry && entry.Identity == cpu && entry.User == user() &&
        (saved.Core < 0 || saved.Cache < 0) && (saved.Core is null or < 0) && (saved.Cache is null or < 0);

    // Missing history can be imported on upgrade. Reset is an intentional
    // removal, even when the CPU still reports the old offsets.
    internal bool CanRememberOffsets(CpuIdentity cpu) => cpu.Vendor == "GenuineIntel" &&
        (previous == null || !previous.OffsetsCleared && Successful(cpu) && SavedFor(cpu) is { Core: null, Cache: null });

    internal void RememberOffsets(CpuIdentity cpu, SignInPlan plan)
    {
        if (!CanRememberOffsets(cpu))
            throw new InvalidOperationException("The saved request has changed. Check CPU controls again.");
        var saved = (SavedFor(cpu) ?? new TuneRequest()) with { Core = plan.Targets.Core, Cache = plan.Targets.Cache };
        // Save consent and inputs together. A readback is never a dispatch,
        // and must not promote an older boot's LastSent to current history.
        if (previous == null)
        {
            Save(new(plan.Marker, user(), cpu.Name, "Complete", DateTimeOffset.UtcNow, "IntelReadback",
                2, cpu, SavedInputs: saved, Approval: plan, CoreOrigin: saved.Core < 0 ? new(plan.Boot, plan.Marker) : null,
                CacheOrigin: saved.Cache < 0 ? new(plan.Boot, plan.Marker) : null));
            return;
        }
        SaveHistory(previous with { SavedInputs = saved, Approval = plan, Paused = null,
            CoreOrigin = saved.Core < 0 ? new(plan.Boot, plan.Marker) : null, CacheOrigin = saved.Cache < 0 ? new(plan.Boot, plan.Marker) : null });
    }

    // Approval is part of the protected journal so an intervening manual dispatch,
    // a restore or a crash cannot leave an older configuration armed.
    internal void SetApproval(CpuIdentity cpu, SignInPlan? plan)
    {
        if (previous is not { State: "Complete" } entry || entry.Identity != cpu || entry.User != user())
            throw new InvalidOperationException("The saved request has changed. Check CPU controls again.");
        if (plan != null && (plan.Targets.Core != null || plan.Targets.Cache != null) && VoltageNeedsReview(cpu))
            throw new InvalidOperationException("Apply the voltage manually before selecting it for sign-in.");
        // A same-boot approval can anchor a prior version's confirmed dispatch.
        var last = LastFor(cpu);
        var saved = SavedFor(cpu);
        Origin? Anchor(Origin? source, int? sent, int? value) =>
            source ?? (plan != null && sent < 0 && sent == value ? new(plan.Boot, plan.Marker) : null);
        var core = Anchor(entry.CoreOrigin, last?.Core, saved?.Core);
        var cache = Anchor(entry.CacheOrigin, last?.Cache, saved?.Cache);
        SaveHistory(entry with { Approval = plan, Paused = null, CoreOrigin = core, CacheOrigin = cache,
            LegacyCore = entry.LegacyCore && core == null, LegacyCache = entry.LegacyCache && cache == null });
    }

    internal IReadOnlyList<OperationResult> DispatchApproved(CpuIdentity cpu, SignInPlan plan,
        Func<IReadOnlyList<OperationResult>> send, bool repeating = false)
    {
        if (ApprovedFor(cpu) != plan) throw new InvalidOperationException("Sign-in approval changed.");
        // Claim already consumed this logon. Keep consent through preflight.
        // Begin persists a disarmed Pending entry before the first adapter call.
        dispatching = (plan, repeating);
        try { return send(); }
        finally { dispatching = null; }
    }
    public bool PartialFor(CpuIdentity cpu) => current?.Identity == cpu && current.User == user() && current.PartialThermal;

    public void Begin(CpuIdentity cpu, TuneRequest? request)
    {
        if (dispatching?.Plan is { } active && (ApprovedFor(cpu) != active || request != active.Targets))
            throw new InvalidOperationException("Sign-in approval changed.");
        var fields = new List<string>();
        if (request == null) fields.Add("Restore");
        if (request?.Temperature != null) fields.Add("Temperature");
        if (request?.Core != null) fields.Add("Core");
        if (request?.Cache != null) fields.Add("Cache");
        var token = boot();
        if (dispatching?.Plan is { } claimed && claimed.Marker != token)
            throw new InvalidOperationException("The Windows boot marker changed.");
        if (current?.Boot != token) current = null;
        // A temperature edit must not erase a newly discovered interruption
        // if another process wrote the journal since the window refreshed.
        if (dispatching == null && current == null && Evidence != null) CheckShutdown(cpu, Evidence);
        beforeDispatch = previous;
        var prior = For(cpu);
        retain = dispatching?.Plan;
        if (dispatching == null && prior?.Approval is { } plan && plan.CoversManual(request) &&
            plan.StillApproved(this, cpu, ManualBios ?? plan.Bios)) retain = plan;
        voltageBoot = request?.Core < 0 || request?.Cache < 0 ? dispatching?.Plan.Boot ?? Evidence?.Invoke()?.Boot : null;

        // A new dispatch drops both approval and any paused selection. Only a
        // confirmed no-send can recover the paused values via beforeDispatch.
        Save(new(token, user(), cpu.Name, "Pending", DateTimeOffset.UtcNow, string.Join(",", fields),
            2, cpu, request, LastFor(cpu), PartialFor(cpu), SavedInputs: SavedFor(cpu) ?? new(),
            SignInRevision: dispatching?.Plan.Revision, ReviewCore: prior?.ReviewCore == true,
            ReviewCache: prior?.ReviewCache == true, CoreOrigin: prior?.CoreOrigin,
            CacheOrigin: prior?.CacheOrigin, Interrupted: prior?.Interrupted,
            OffsetsCleared: prior?.OffsetsCleared == true, LegacyCore: prior?.LegacyCore == true,
            LegacyCache: prior?.LegacyCache == true));
    }

    // A later AMD busy reply is safe to defer only if every command already
    // succeeded for these exact targets in this automatic session. An interval
    // change can revise consent without changing the last successful dispatch.
    private bool RepeatedAmdBusy(Entry prior, IReadOnlyList<OperationResult> results)
    {
        if (dispatching is not { Repeating: true, Plan: { Unverified: true, ReapplySeconds: > 0 } plan } ||
            prior is not { Identity.Vendor: "AuthenticAMD", SignInRevision: not null, PartialThermal: false,
                Results: { } accepted } || prior.Boot != plan.Marker || prior.Approval != plan ||
            !SignInPlan.Matches(prior.LastSent, plan.Targets) || !SignInPlan.Matches(prior.SavedInputs, plan.Targets) ||
            !plan.MatchesResults(prior.Request, accepted) || accepted.Count != results.Count) return false;

        bool busy = false;
        for (int i = 0; i < results.Count; i++)
        {
            var step = results[i];
            if (step.Label != accepted[i].Label || step.Domain != accepted[i].Domain) return false;
            if (!busy && i > 0 && step is { Status: Outcome.Failed, TransientBusy: true }) busy = true;
            else if (step.Status != (busy ? Outcome.Skipped : Outcome.Accepted)) return false;
        }
        return busy;
    }

    public void Complete(bool uncertain, IReadOnlyList<OperationResult> results)
    {
        if (current is not { State: "Pending" } entry) throw new InvalidOperationException("No pending request.");
        if (!uncertain && beforeDispatch is { } prior && (SignInPlan.NothingSent(results) ||
            dispatching != null && (TuningSession.IsTransientBusy(results) || RepeatedAmdBusy(prior, results))))
        {
            // Nothing new was applied. Preserve the consumed logon and last
            // fully accepted request. A failed Save still leaves Pending.
            Save(prior);
            if (prior.Boot != entry.Boot) current = null;
            return;
        }
        static bool Succeeded(OperationResult r) => r.Status is Outcome.Accepted or Outcome.Verified;
        bool core = results.Any(r => r.Domain == VoltageDomain.Core && Succeeded(r));
        bool cache = results.Any(r => r.Domain == VoltageDomain.Cache && Succeeded(r));

        // AMD may have both Tctl and cHTC. One acknowledgement cannot stand
        // for the target as a whole, even when an older target was successful.
        var thermal = results.Where(r => r.Domain == null).ToArray();
        bool changed = thermal.Any(Succeeded);
        bool partial = changed ? !thermal.All(Succeeded) : entry.PartialThermal;
        TuneRequest Merge(TuneRequest? prior) => new(
            Temperature: changed ? (partial ? null : entry.Request?.Temperature) : prior?.Temperature,
            Core: core ? entry.Request?.Core : prior?.Core,
            Cache: cache ? entry.Request?.Cache : prior?.Cache);

        Origin? Source(bool sent, int? value, Origin? old) => !sent || uncertain ? old :
            value < 0 && voltageBoot != null ? new(voltageBoot, entry.Boot) : null;
        bool clearedCore = !uncertain && dispatching == null && core;
        bool clearedCache = !uncertain && dispatching == null && cache;
        var approval = !uncertain && retain is { } plan && entry.Request is { } request &&
            (plan with { Targets = request }).MatchesResults(request, results) ? plan : null;
        Save(entry with { State = uncertain ? "Unknown" : "Complete", Results = results,
            LastSent = Merge(entry.LastSent), PartialThermal = partial,
            SavedInputs = uncertain ? entry.SavedInputs : Merge(entry.SavedInputs),
            ReviewCore = entry.ReviewCore && !clearedCore, ReviewCache = entry.ReviewCache && !clearedCache,
            OffsetsCleared = entry.OffsetsCleared && !clearedCore && !clearedCache,
            LegacyCore = entry.LegacyCore && !core, LegacyCache = entry.LegacyCache && !cache,
            CoreOrigin = Source(core, entry.Request?.Core, entry.CoreOrigin),
            CacheOrigin = Source(cache, entry.Request?.Cache, entry.CacheOrigin),
            Interrupted = Offsets(clearedCore ? null : entry.Interrupted?.Core,
                clearedCache ? null : entry.Interrupted?.Cache), Approval = approval });
    }
}
