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
        var first = new SignInEvidence("first", "logon A", true, null);
        var second = new SignInEvidence("second", "logon B", true, first.Boot);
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
            return SignInPlan.Approve(j, cpu, target, adapter.Probe(), first, "A", reapplySeconds: seconds);
        }

        try
        {
            var approved = Arm();
            Check(approved.Unverified && approved.Targets == target, "Mark AMD plans unverified");
            Check(Open().ApprovedFor(cpu) == approved && Open("someone else").ApprovedFor(cpu) == null &&
                  Open().ApprovedFor(cpu with { Model = 69 }) == null, "Exact identity and account for approval");
            Check(SignInPlan.Claim(Open(), cpu, first, "A", true) == null, "No repeat countdown in approval session");
            bool missingHistory = false;
            try { SignInPlan.Claim(Open(), cpu, null, "A", true); }
            catch (SignInInfoUnavailableException) { missingHistory = true; }
            Check(missingHistory && Open().ApprovedFor(cpu) == approved,
                "A history read failure on a matching boot blocks the request without erasing consent");
            using var accepting = AmdAdapter.Simulate(cpu, _ => 1);
            foreach (var unapproved in new[] { new TuneRequest(83), new TuneRequest(Core:-22), new TuneRequest(Cache:-12) })
            {
                bool refused = false;
                try { SignInPlan.Approve(Open(), cpu, unapproved, accepting.Probe(), first, "A"); }
                catch (InvalidOperationException) { refused = true; }
                Check(refused && Open().ApprovedFor(cpu) == approved, "Cannot arm edited or missing values");
            }

            foreach (string failure in new[] { "identity", "unclean", "gap", "firmware", "task", "stale" })
            {
                Arm();
                current = Guid.NewGuid().ToString("N");
                var now = failure switch
                {
                    "identity" => null,
                    "unclean" => second with { Clean = false },
                    "gap" => second with { PreviousBoot = "other" },
                    "stale" => first with { Logon = "logon C" },
                    _ => second
                };
                bool stopped = false;
                try { SignInPlan.Claim(Open(), cpu, now, failure == "firmware" ? "B" : "A", failure != "task"); }
                catch (InvalidOperationException) { stopped = true; }
                Check(stopped && Open().ApprovedFor(cpu) == null, $"Disarm on {failure}");
            }

            foreach (string outcome in new[] { "accepted", "blocked", "cancelled", "busy", "later busy", "rejected", "unknown" })
            {
                var old = Arm();
                current = Guid.NewGuid().ToString("N");
                var plan = SignInPlan.Claim(Open(), cpu, second, "A", true)!;
                var j = Open();
                Check(plan.Revision == old.Revision && plan != old && plan.StillApproved(j, cpu, "A") &&
                    !old.StillApproved(j, cpu, "A") && !plan.StillApproved(j, cpu, "B"),
                    "Only current consent and exact BIOS can send");
                Check(SignInPlan.Claim(Open(), cpu, second, "A", true) == null, "Claim survives process exit");
                var calls = new List<AmdCommand>();
                bool pending = false;
                using var driver = AmdAdapter.Simulate(cpu, c =>
                {
                    calls.Add(c);
                    using var data = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                    pending |= data.RootElement.GetProperty("State").GetString() == "Pending" &&
                        data.RootElement.GetProperty("SignInRevision").GetGuid() == plan.Revision;
                    if (outcome == "busy" || calls.Count == 2 && outcome == "later busy") return 0xFCu;
                    if (calls.Count == 2 && outcome == "unknown") return 0u;
                    if (calls.Count == 2 && outcome == "rejected") return 0xFFu;
                    return 1u;
                });
                var session = new TuningSession(driver, cpu, j, () => outcome == "blocked" ? "other tuner" : null);
                var actual = j.DispatchApproved(cpu, plan, () => session.Execute(plan.Targets, () => outcome != "cancelled"));
                if (outcome == "accepted")
                    Check(plan.MatchesResults(target, actual) && calls.Select(c => c.Argument).SequenceEqual(
                        new uint[] { 84, 84, 0xFFFF4 }) && pending && Open().ApprovedFor(cpu) == plan,
                        "Signed-off AMD temperature and curve replay in order and retain approval");
                else if (outcome == "busy")
                {
                    var reopened = Open();
                    Check(pending && calls.Count == 1 && TuningSession.IsTransientBusy(actual) &&
                        reopened.ApprovedFor(cpu) == plan && reopened.CanReapply(cpu) && reopened.LastFor(cpu) == null &&
                        SignInPlan.Claim(reopened, cpu, second, "A", true) == null,
                        "A busy first automatic command durably restores approval and keeps this logon consumed");
                }
                else if (outcome is "cancelled" or "blocked")
                    Check(calls.Count == 0 && Open().ApprovedFor(cpu) == plan &&
                        SignInPlan.Claim(Open(), cpu, second, "A", true) == null,
                        "Keep approval for a later sign-in only on " + outcome);
                else
                {
                    Check(pending && calls.Count == 2 && actual.Last().Status == Outcome.Skipped &&
                        j.ApprovedFor(cpu) == null, "Interrupted pair skips curve and stays disarmed");
                    if (outcome == "unknown")
                        Check(j.BlockReason() != null, "Unknown sign-in write keeps restart guard");
                    if (outcome == "later busy")
                        Check(Open().PartialFor(cpu) && Open().SavedFor(cpu)?.Temperature == null,
                            "An initial sign-in with a busy second command still invalidates the partial temperature");
                }
            }

            foreach (string scenario in new[] { "repeat", "manual apply", "manual history", "new sign-in",
                "changed step", "changed domain", "extra step", "sent after busy", "save failed" })
            {
                Arm(seconds: 5);
                var now = first with { Logon = "next" };
                var plan = SignInPlan.Claim(Open(), cpu, now, "A", true)!;
                bool failSave = false;
                var j = new SessionJournal(() => failSave ? throw new IOException("Completion failed") : path,
                    () => current, () => "admin");
                Check(j.BlockReason() == null, "Clean journal before " + scenario);
                if (scenario != "manual history")
                {
                    var initial = new TuningSession(accepting, cpu, j, () => null);
                    j.DispatchApproved(cpu, plan, () => initial.Execute(target));
                }
                var before = File.ReadAllText(path);
                int calls = 0;
                using var driver = AmdAdapter.Simulate(cpu, _ =>
                {
                    if (++calls == 1) return 1u;
                    failSave = scenario == "save failed";
                    return 0xFCu;
                });
                var session = new TuningSession(driver, cpu, j, () => null);
                IReadOnlyList<OperationResult> Send()
                {
                    if (scenario is not ("changed step" or "changed domain" or "extra step" or "sent after busy"))
                        return session.Execute(target);
                    j.Begin(cpu, target);
                    var steps = driver.Apply(target).ToList();
                    if (scenario == "changed step") steps[0] = steps[0] with { Label = "Different" };
                    if (scenario == "changed domain") steps[1] = steps[1] with { Domain = VoltageDomain.Core };
                    if (scenario == "extra step") steps.Add(new("Unexpected", Outcome.Skipped, "skipped"));
                    if (scenario == "sent after busy") steps[2] = steps[2] with { Status = Outcome.Accepted };
                    j.Complete(false, steps);
                    return steps;
                }
                var result = scenario == "manual apply" ? Send() :
                    j.DispatchApproved(cpu, plan, Send, repeating: scenario != "new sign-in");
                failSave = false;
                Check(calls == 2 && result[1].TransientBusy, "Second command busy during " + scenario);
                if (scenario == "repeat")
                    Check(File.ReadAllText(path) == before && Open().ApprovedFor(cpu) == plan &&
                        SignInPlan.Claim(Open(), cpu, now, "A", true) == null,
                        "A matching busy repeat restores the exact protected journal and keeps the logon consumed");
                else if (scenario == "save failed")
                    Check(result.Last().Status == Outcome.Unknown && j.ApprovedFor(cpu) == null && j.BlockReason() != null,
                        "A failed restoration leaves the pending restart guard and cannot authorize another tick");
                else Check(Open().ApprovedFor(cpu) == null, "A later busy step cannot preserve approval for " + scenario);
            }

            Arm();
            var manual = Open();
            new TuningSession(accepting, cpu, manual, () => null).Execute(new(80));
            Check(Open().ApprovedFor(cpu) == null && Open().SavedFor(cpu) == new TuneRequest(80, -12),
                "A new manual request cancels approval without discarding unrelated inputs");

            var original = Arm();
            Open().PauseReapply(cpu);
            var paused = Open();
            Check(paused.ApprovedFor(cpu) == null && paused.PausedFor(cpu) == target &&
                paused.LastFor(cpu) == target && !original.StillApproved(paused, cpu, "A"),
                "Pause remembers only the selection and revokes existing consent");
            Check(Open("another account").PausedFor(cpu) == null && paused.PausedFor(cpu with { Model = 69 }) == null,
                "Paused choices require the same account and CPU");
            Check(SignInPlan.Claim(paused, cpu, first with { Logon = "logon C" }, "A", true) == null,
                "A later logon cannot claim a paused selection");
            current = Guid.NewGuid().ToString("N");
            Check(SignInPlan.Claim(Open(), cpu, second, "A", true) == null && Open().PausedFor(cpu) == target &&
                Open().LastFor(cpu) == null, "A reboot cannot resume consent or resurrect prior dispatch history");

            var caps = accepting.Probe();
            bool unsupported = false;
            try { SignInPlan.Approve(Open(), cpu, target, caps with { Core = ControlRange.Disabled("locked") }, second, "B"); }
            catch (ArgumentException) { unsupported = true; }
            Check(unsupported && Open().ApprovedFor(cpu) == null && Open().PausedFor(cpu) == target,
                "Resume must validate current controls before replacing a paused selection");
            var resumed = SignInPlan.Approve(Open(), cpu, target, caps, second, "B");
            Check(resumed.Revision != original.Revision && resumed.Bios == "B" && resumed.Boot == second.Boot &&
                Open().ApprovedFor(cpu) == resumed && Open().PausedFor(cpu) == null && Open().LastFor(cpu) == null &&
                SignInPlan.Claim(Open(), cpu, second, "B", true) == null, "Explicit resume records fresh consent only");
            var oldHistory = Open();
            oldHistory.PauseReapply(cpu);
            Check(oldHistory.LastFor(cpu) == null && oldHistory.PausedFor(cpu) == target,
                "Pausing an older dispatch never makes it current");
            int callsBeforeSend = 0;
            var cancelled = new TuningSession(accepting, cpu, oldHistory, () => null)
                .Execute(new(80), () => ++callsBeforeSend == 1);
            Check(SignInPlan.NothingSent(cancelled) && callsBeforeSend == 2 && oldHistory.LastFor(cpu) == null &&
                Open().PausedFor(cpu) == target, "A cancelled write recovers the prior pause without a new dispatch");
            new TuningSession(accepting, cpu, Open(), () => null).Execute(target);
            Check(Open().PausedFor(cpu) == null && Open().ApprovedFor(cpu) == null,
                "Even a matching manual write clears a paused selection without enabling it");

            Arm();
            Open().PauseReapply(cpu);
            current = Guid.NewGuid().ToString("N");
            Check(SignInPlan.Claim(Open(), cpu, second with { Clean = false }, "A", true) == null &&
                Open().VoltageNeedsReview(cpu) && Open().PausedFor(cpu) == null,
                "A suspect voltage cannot be offered for resume");
            var thermal = new TuneRequest(84);
            SignInPlan.Approve(Open(), cpu, thermal, caps, second, "A");
            Open().PauseReapply(cpu);
            Check(Open().PausedFor(cpu) == thermal, "Only the selected temperature is retained during voltage review");
            Open().SetApproval(cpu, null);
            Check(Open().PausedFor(cpu) == null && Open().SavedFor(cpu) == target,
                "Explicitly clearing reapply forgets the pause and preserves manual inputs");
            return count;
        }
        finally { File.Delete(path); }
    }
}
