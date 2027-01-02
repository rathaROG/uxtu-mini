using System.IO;
using UxtuMini.Core;
using UxtuMini.Core.Amd;
using UxtuMini.Platform;

internal static class SignInPlanCases
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            count++;
        }

        string path = Path.Combine(Path.GetTempPath(), $"mini-logon-{Guid.NewGuid():N}.json");
        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX 16-Core Processor");
        var target = new TuneRequest(84, -12);
        const string first = "logon A", second = "logon B";
        string current = "";
        SessionJournal Open(string user = "admin")
        {
            var j = new SessionJournal(() => path, () => current, () => user);
            if (j.BlockReason() != null) throw new InvalidOperationException("Unexpected pending record");
            return j;
        }

        SignInPlan Arm(int seconds = 0)
        {
            current = Guid.NewGuid().ToString("N");
            using var adapter = AmdAdapter.Simulate(cpu, _ => 1);
            var j = Open();
            new TuningSession(adapter, cpu, j, () => null).Execute(target);
            return SignInPlan.Approve(j, cpu, target, adapter.Probe(), first, reapplySeconds: seconds);
        }

        try
        {
            var approved = Arm();
            Check(approved.Unverified && approved.Targets == target, "Mark AMD plans unverified");
            Check(Open().ApprovedFor(cpu) == approved && Open("someone else").ApprovedFor(cpu) == null &&
                  Open().ApprovedFor(cpu with { Model = 69 }) == null, "Exact identity and account for approval");
            Check(SignInPlan.Reserve(Open(), cpu, first) == null, "No repeat countdown in approval session");
            Check(SignInPlan.Reserve(Open(), cpu, "")?.Targets == target &&
                Open().ApprovedFor(cpu)?.Revision == approved.Revision,
                "A missing sign-in ID never vetoes or removes an approved selection");
            approved = Arm();
            using var accepting = AmdAdapter.Simulate(cpu, _ => 1);
            var caps = accepting.Probe();
            foreach (var unapproved in new[] { new TuneRequest(83), new TuneRequest(Core: -22), new TuneRequest(Cache: -12) })
            {
                bool refused = false;
                try { SignInPlan.Approve(Open(), cpu, unapproved, caps, first); }
                catch (InvalidOperationException) { refused = true; }
                Check(refused && Open().ApprovedFor(cpu) == approved, "Cannot arm edited or missing values");
            }

            foreach (string outcome in new[] { "accepted", "blocked", "cancelled", "busy", "later busy", "rejected", "unknown" })
            {
                var old = Arm();
                current = Guid.NewGuid().ToString("N");
                var plan = SignInPlan.Reserve(Open(), cpu, second)!;
                var j = Open();
                Check(plan.Revision == old.Revision && plan != old && plan.ApprovalProblem(j, cpu) == null &&
                    old.ApprovalProblem(j, cpu) != null, "Only the current plan can send");
                Check(SignInPlan.Reserve(Open(), cpu, second) == null, "A reserved sign-in survives process exit");
                var calls = new List<AmdCommand>();
                bool pending = false;
                using var driver = AmdAdapter.Simulate(cpu, c =>
                {
                    calls.Add(c);
                    using var data = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                    pending |= data.RootElement.GetProperty("State").GetString() == "Pending" &&
                        data.RootElement.GetProperty("SignInRevision").GetGuid() == plan.Revision &&
                        data.RootElement.GetProperty("Approval").GetProperty("Revision").GetGuid() == plan.Revision;
                    if (outcome == "busy" || calls.Count == 2 && outcome == "later busy") return 0xFCu;
                    if (calls.Count == 2 && outcome == "unknown") return 0u;
                    if (calls.Count == 2 && outcome == "rejected") return 0xFFu;
                    return 1u;
                });
                var session = new TuningSession(driver, cpu, j, () => outcome == "blocked" ? "other tuner" : null);
                var actual = j.DispatchApproved(cpu, plan, () => session.Execute(plan.Targets, () => outcome != "cancelled"));
                if (outcome == "accepted")
                    Check(plan.MatchesResults(target, actual) && calls.Select(c => c.Argument).SequenceEqual(
                        new uint[] { 84, 84, 0xFFFF4 }) && pending, "AMD temperature and curve replay in order");
                else if (outcome == "busy")
                    Check(pending && calls.Count == 1 && TuningSession.IsTransientBusy(actual) && Open().LastFor(cpu) == null,
                        "A busy first automatic command does not create dispatch history");
                else if (outcome is "cancelled" or "blocked")
                    Check(calls.Count == 0, "No write on " + outcome);
                else
                {
                    Check(pending && calls.Count == 2 && actual.Last().Status == Outcome.Skipped,
                        "An interrupted thermal pair cannot count as a full success");
                    if (outcome == "unknown")
                    {
                        Check(j.BlockReason() != null && !j.CanReapply(cpu), "An unknown sign-in write keeps the restart guard");
                        current = Guid.NewGuid().ToString("N");
                    }
                    else Check(Open().PartialFor(cpu) && Open().LastFor(cpu)?.Temperature == null,
                        "A partial AMD result never claims the chosen limit is in effect");
                }
                Check(Open().ApprovedFor(cpu) == plan && Open().SavedFor(cpu) == target,
                    $"Keep selected values through {outcome}");
                if (outcome != "unknown")
                    Check(SignInPlan.Reserve(Open(), cpu, second) == null, $"No second attempt after {outcome}");
            }

            // An interruption before Complete or during its file replacement
            // keeps the last authorized values. The attempted limit is distinct.
            foreach (var interrupted in new[] { "pending", "unknown", "save failed" })
            foreach (bool pause in new[] { false, true })
            {
                var old = Arm(seconds: 5);
                if (pause) Open().PauseReapply(cpu);
                bool failSave = false;
                var writer = new SessionJournal(() => failSave ? throw new IOException("Completion failed") : path,
                    () => current, () => "admin");
                Check(writer.BlockReason() == null, "Clean journal before " + interrupted);
                writer.Begin(cpu, new(80, -15));
                if (interrupted == "unknown") writer.Complete(true, [new("Tctl", Outcome.Unknown, "lost reply")]);
                if (interrupted == "save failed")
                {
                    failSave = true;
                    try { writer.Complete(false, [new("Tctl", Outcome.Accepted, "ok")]); }
                    catch (IOException) { failSave = false; }
                    Check(!failSave, "Simulated failure reached completion save");
                }
                var blocked = new SessionJournal(() => path, () => current, () => "admin");
                Check(blocked.BlockReason() != null && !blocked.CanReapply(cpu),
                    $"A {interrupted} dispatch blocks another process on the same boot");
                current = Guid.NewGuid().ToString("N");
                var fresh = Open();
                Check(fresh.SavedFor(cpu) == target && fresh.LastFor(cpu) == null &&
                    fresh.PausedFor(cpu) == (pause ? target : null) && fresh.ApprovedFor(cpu) == (pause ? null : old),
                    $"A restart retains only previous choices after {interrupted}, paused={pause}");
                var claim = SignInPlan.Reserve(fresh, cpu, second);
                if (pause)
                    Check(claim == null && Open().PausedFor(cpu) == target, "A recovered pause cannot run");
                else
                {
                    Check(claim?.Targets == target && claim.ReapplySeconds == 5 && claim.Revision == old.Revision,
                        "A recovered plan includes the protected interval");
                    var session = new TuningSession(accepting, cpu, fresh, () => null);
                    var sent = fresh.DispatchApproved(cpu, claim!, () => session.Execute(target));
                    Check(claim!.MatchesResults(target, sent) && Open().LastFor(cpu) == target,
                        "A restart allows the previous choice to run again");
                }
            }

            var thermal = new TuneRequest(84);
            var curve = new TuneRequest(Core: -12);
            foreach (var part in new[] { thermal, curve })
            {
                var choice = Arm(seconds: 5);
                var j = Open();
                var session = new TuningSession(accepting, cpu, j, () => null);
                var sent = j.DispatchApproved(cpu, choice, () => session.Execute(part), repeating: true);
                Check(choice.MatchesResults(part, sent) && !choice.MatchesResults(target, sent) &&
                    Open().ApprovedFor(cpu) == choice,
                    "An approved subset may run without narrowing the choice or changing its revision");
                var refused = j.DispatchApproved(cpu, choice, () => session.Execute(new(80)), repeating: true);
                Check(SignInPlan.NothingSent(refused) && Open().ApprovedFor(cpu) == choice,
                    "An automatic subset cannot substitute an edited value");

                SignInPlan.Approve(j, cpu, part, caps, first);
                var limited = part == thermal ? caps with { Temperature = ControlRange.Disabled("lost") }
                    : caps with { Core = ControlRange.Disabled("lost") };
                Check(SignInPlan.Approve(j, cpu, target, limited, first).Targets == target,
                    "Adding one setting does not depend on support for a previously selected setting");
                j.PauseReapply(cpu);
                Check(SignInPlan.Approve(j, cpu, target, limited, first).Targets == target,
                    "Resuming a saved selection keeps temporarily unsupported controls");
                j.SetApproval(cpu, null);
                bool rejected = false;
                try { SignInPlan.Approve(j, cpu, target, limited, first); }
                catch (ArgumentException) { rejected = true; }
                Check(rejected && Open().ApprovedFor(cpu) == null, "New values still require a supported control");
            }

            var original = Arm();
            Open().PauseReapply(cpu);
            var paused = Open();
            Check(paused.ApprovedFor(cpu) == null && paused.PausedFor(cpu) == target &&
                paused.LastFor(cpu) == target && original.ApprovalProblem(paused, cpu) != null,
                "Pause remembers only the selection and revokes existing consent");
            Check(Open("another account").PausedFor(cpu) == null && paused.PausedFor(cpu with { Model = 69 }) == null,
                "Paused choices require the same account and CPU");
            current = Guid.NewGuid().ToString("N");
            Check(SignInPlan.Reserve(Open(), cpu, second) == null && Open().PausedFor(cpu) == target &&
                Open().LastFor(cpu) == null, "A reboot cannot resume consent or resurrect prior dispatch history");
            var resumed = SignInPlan.Approve(Open(), cpu, target, caps, second);
            Check(resumed.Revision != original.Revision && Open().ApprovedFor(cpu) == resumed &&
                Open().PausedFor(cpu) == null && Open().LastFor(cpu) == null &&
                SignInPlan.Reserve(Open(), cpu, second) == null, "Explicit resume records fresh consent only");
            var oldHistory = Open();
            oldHistory.PauseReapply(cpu);
            int callsBeforeSend = 0;
            var cancelled = new TuningSession(accepting, cpu, oldHistory, () => null)
                .Execute(new(80), () => ++callsBeforeSend == 1);
            Check(SignInPlan.NothingSent(cancelled) && Open().LastFor(cpu) == null &&
                Open().PausedFor(cpu) == target, "A cancelled write recovers the prior pause without a new dispatch");
            new TuningSession(accepting, cpu, Open(), () => null).Execute(new(80));
            Check(Open().PausedFor(cpu) == new TuneRequest(80, -12) && Open().ApprovedFor(cpu) == null,
                "An edited value updates the paused selection without enabling it");
            Open().SetApproval(cpu, null);
            Check(Open().PausedFor(cpu) == null && Open().SavedFor(cpu) == new TuneRequest(80, -12),
                "Explicitly clearing reapply forgets the pause and preserves manual inputs");

            CheckManualChanges(Check);
            return count;
        }
        finally { File.Delete(path); }
    }

    private static void CheckManualChanges(Action<bool, string> check)
    {
        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        var caps = new Capabilities("Coffee Lake", new(-250, 0), new(-250, 0), new(60, 100));
        var thermal = new OperationResult("Temperature", Outcome.Verified, "ok");
        var core = new OperationResult("Core", Outcome.Verified, "ok", VoltageDomain.Core);
        var cache = new OperationResult("Cache", Outcome.Verified, "ok", VoltageDomain.Cache);
        var failedLimit = SessionJournal.Simulated();
        failedLimit.Begin(cpu, new(85));
        failedLimit.Complete(false, [thermal with { Status = Outcome.Failed }]);
        var readback = caps with { Core = new(-250, 0, -15) { ExactOffset = true } };
        var live = SignInPlan.Choices(failedLimit, cpu, readback);
        check(live.FromReadback && live.Targets == new TuneRequest(Core: -15),
            "A failed temperature request does not block exact Intel offset readback");

        foreach (bool pause in new[] { false, true })
        {
            var j = SessionJournal.Simulated();
            j.Begin(cpu, new(85, -20));
            j.Complete(false, [thermal, core]);
            var original = SignInPlan.Approve(j, cpu, new(85, -20), caps, "A", reapplySeconds: 30);
            if (pause) j.PauseReapply(cpu);
            TuneRequest? Selected() => pause ? j.PausedFor(cpu) : j.ApprovedFor(cpu)?.Targets;
            j.Begin(cpu, new(Cache: -15));
            j.Complete(false, [cache]);
            check(Selected() == original.Targets && (pause || j.ApprovedFor(cpu) == original),
                "A newly applied cache offset cannot join a Core-only voltage selection");
            j.Begin(cpu, new(80, -30));
            j.Complete(false, [thermal, core with { Status = Outcome.Failed }]);
            check(Selected() == new TuneRequest(80, -20) && j.SavedFor(cpu) == new TuneRequest(80, -20, -15),
                "A successful limit update keeps the prior offset after a voltage rejection");
            j.Begin(cpu, new(78, 0));
            j.Complete(false, [thermal with { Status = Outcome.Failed }, core]);
            check(Selected() == new TuneRequest(80, 0) && j.SavedFor(cpu) == new TuneRequest(80, 0, -15),
                "An explicit zero replaces a selected offset even when the new limit failed");
            j.Begin(cpu, new(82, -10));
            j.Complete(false, [thermal, new("CPU", Outcome.NotSent, "cancelled")]);
            check(Selected() == new TuneRequest(82, 0) && !j.PartialFor(cpu),
                "Cancelling before voltage cannot invalidate a verified limit");
            check(pause ? j.ApprovedFor(cpu) == null :
                j.ApprovedFor(cpu) is { ReapplySeconds: 30 } plan && plan.Revision != original.Revision,
                "Manual edits keep the selection paused or update active consent and retain its interval");
        }
    }
}
