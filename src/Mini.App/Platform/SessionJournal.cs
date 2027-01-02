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

    // Windows ERROR_SHARING_VIOLATION and ERROR_LOCK_VIOLATION. Missing or
    // malformed settings and revoked approval must never permit a dispatch.
    internal static bool Busy(Exception error) => error is HardwareBusyException ||
        error is IOException && (error.HResult & 0xFFFF) is 32 or 33;

    private sealed record Entry(string Boot, string User, string CPU, string State, DateTimeOffset Time,
        string Operation, int Schema = 0, CpuIdentity? Identity = null, TuneRequest? Request = null,
        TuneRequest? LastSent = null, bool PartialThermal = false, IReadOnlyList<OperationResult>? Results = null,
        TuneRequest? SavedInputs = null, SignInPlan? Approval = null, Guid? SignInRevision = null,
        TuneRequest? Paused = null, bool OffsetsCleared = false);
    private Entry? current, memory, previous, beforeDispatch;
    private (SignInPlan Plan, bool Repeating)? dispatching;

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
                prior = JsonSerializer.Deserialize<Entry>(File.ReadAllText(path()));
                if (prior == null) return invalid;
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

    // Changing consent must never turn an older boot's LastSent into current history.
    private void SaveHistory(Entry entry)
    {
        bool sameBoot = current != null;
        Save(entry);
        if (!sameBoot) current = null;
    }

    private Entry? For(CpuIdentity cpu) =>
        previous is { } entry && entry.Identity == cpu && entry.User == user() ? entry : null;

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
            !HasValues(entry.SavedInputs) && !HasValues(entry.LastSent) && entry.Approval == null && entry.Paused == null)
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
            PartialThermal = false, OffsetsCleared = true
        });
    }

    // A pending write blocks further dispatches this boot. The choice itself
    // remains intact, including after a restart or failure to save the result.
    internal SignInPlan? ApprovedFor(CpuIdentity cpu) => For(cpu) is { Paused: null } entry ? entry.Approval : null;

    // Pausing revokes consent in the same journal write that remembers the
    // selected values. Resuming requires a new approval after a fresh check.
    internal void PauseReapply(CpuIdentity cpu)
    {
        if (For(cpu) is not { Approval: { } plan } entry)
            throw new InvalidOperationException("Sign-in settings changed. Check again.");
        SaveHistory(entry with { Approval = null, Paused = plan.Targets });
    }

    internal TuneRequest? PausedFor(CpuIdentity cpu)
    {
        if (For(cpu) is not { Approval: null, Paused: { } targets } ||
            !SignInPlan.Matches(SavedFor(cpu), targets)) return null;
        return targets;
    }

    internal bool Successful(CpuIdentity cpu) => previous is { State: "Complete", Request: not null,
        Results.Count: > 0 } entry && entry.Identity == cpu && entry.User == user() &&
        entry.Results.All(r => r.Status == (cpu.Vendor == "GenuineIntel" ? Outcome.Verified : Outcome.Accepted));

    // SavedInputs already contains only successful values for each domain.
    // The last request may have failed for an unrelated part of the CPU.
    internal bool CanReapply(CpuIdentity cpu) =>
        current is not { State: "Pending" or "Unknown" } && SavedFor(cpu) is { } saved && saved != new TuneRequest();

    // Missing history can be imported on upgrade. Reset is an intentional
    // removal, even when the CPU still reports the old offsets.
    internal bool CanRememberOffsets(CpuIdentity cpu) => cpu.Vendor == "GenuineIntel" &&
        (previous == null || previous is { State: "Complete", OffsetsCleared: false, Request: { Core: null, Cache: null } }
            && SavedFor(cpu) is { Core: null, Cache: null });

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
                2, cpu, SavedInputs: saved, Approval: plan));
            return;
        }
        SaveHistory(previous with { SavedInputs = saved, Approval = plan, Paused = null });
    }

    internal void SetApproval(CpuIdentity cpu, SignInPlan? plan)
    {
        if (For(cpu) is not { } entry)
            throw new InvalidOperationException("The saved request has changed. Check CPU controls again.");
        SaveHistory(entry with { Approval = plan, Paused = null });
    }

    internal IReadOnlyList<OperationResult> DispatchApproved(CpuIdentity cpu, SignInPlan plan,
        Func<IReadOnlyList<OperationResult>> send, bool repeating = false)
    {
        if (plan.ApprovalProblem(this, cpu) is string problem) throw new InvalidOperationException(problem);
        dispatching = (plan, repeating);
        try { return send(); }
        finally { dispatching = null; }
    }
    public bool PartialFor(CpuIdentity cpu) => current?.Identity == cpu && current.User == user() && current.PartialThermal;

    public void Begin(CpuIdentity cpu, TuneRequest? request)
    {
        if (dispatching?.Plan is { } active &&
            (ApprovedFor(cpu) != active || !SignInPlan.Matches(active.Targets, request)))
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
        beforeDispatch = previous;
        var prior = For(cpu);
        // Persist the original active or paused choice before touching the CPU.
        // No requested value becomes a sign-in target until its result is known.
        Save(new(token, user(), cpu.Name, "Pending", DateTimeOffset.UtcNow, string.Join(",", fields),
            2, cpu, request, LastFor(cpu), PartialFor(cpu), SavedInputs: SavedFor(cpu) ?? new(),
            Approval: prior?.Approval, Paused: prior?.Paused, SignInRevision: dispatching?.Plan.Revision,
            OffsetsCleared: prior?.OffsetsCleared == true));
    }

    public void Complete(bool uncertain, IReadOnlyList<OperationResult> results)
    {
        if (current is not { State: "Pending" } entry) throw new InvalidOperationException("No pending request.");
        static bool Succeeded(OperationResult r) => r.Status is Outcome.Accepted or Outcome.Verified;
        // A busy repeat of values already accepted this boot doesn't invalidate
        // that earlier success, even when the second AMD command was busy.
        bool unchanged = dispatching is { Repeating: true } && !entry.PartialThermal &&
            SignInPlan.Matches(entry.LastSent, entry.Request) && results.Any(r => r.TransientBusy) &&
            results.All(r => Succeeded(r) || r.TransientBusy || r.Status == Outcome.Skipped);
        if (!uncertain && beforeDispatch is { } prior && (SignInPlan.NothingSent(results) || unchanged ||
            dispatching != null && TuningSession.IsTransientBusy(results)))
        {
            Save(prior);
            if (prior.Boot != entry.Boot) current = null;
            return;
        }

        bool core = results.Any(r => r.Domain == VoltageDomain.Core && Succeeded(r));
        bool cache = results.Any(r => r.Domain == VoltageDomain.Cache && Succeeded(r));

        // AMD may have both Tctl and cHTC. One acknowledgement cannot stand
        // for the target as a whole, even when an older target was successful.
        var thermal = results.Where(r => r.Domain == null && !FieldResult.IsGeneral(r)).ToArray();
        bool changed = thermal.Any(Succeeded);
        bool partial = changed ? !thermal.All(Succeeded) : entry.PartialThermal;
        TuneRequest Merge(TuneRequest? prior, int? retainedLimit = null) => new(
            Temperature: !changed ? prior?.Temperature : partial ? retainedLimit : entry.Request?.Temperature,
            Core: core ? entry.Request?.Core : prior?.Core,
            Cache: cache ? entry.Request?.Cache : prior?.Cache);

        var approval = entry.Approval;
        var paused = entry.Paused;
        var saved = entry.SavedInputs;
        if (!uncertain)
        {
            // A partial pair is never a new saved temperature. Retain the
            // previously chosen limit for a later sign-in or retry.
            var selected = approval?.Targets ?? paused;
            saved = Merge(saved, selected?.Temperature);
            if (dispatching == null && entry.Request != null && selected != null)
            {
                // A manual change can update a selected field, including an
                // explicit zero. Omitted or unselected fields remain untouched.
                var updated = new TuneRequest(
                    selected.Temperature != null && changed && !partial ? saved.Temperature : selected.Temperature,
                    selected.Core != null && core ? saved.Core : selected.Core,
                    selected.Cache != null && cache ? saved.Cache : selected.Cache);
                if (approval != null && updated != selected)
                    approval = approval with { Revision = Guid.NewGuid(), Targets = updated };
                else if (paused != null) paused = updated;
            }
        }
        Save(entry with
        {
            State = uncertain ? "Unknown" : "Complete", Results = results,
            LastSent = Merge(entry.LastSent), PartialThermal = partial, SavedInputs = saved,
            Approval = approval, Paused = paused,
            OffsetsCleared = entry.OffsetsCleared && (uncertain || !core && !cache)
        });
    }
}
