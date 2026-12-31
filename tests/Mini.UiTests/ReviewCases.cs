using System.IO;
using System.Text.Json;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Core.Amd;
using UxtuMini.Platform;

internal static class ReviewCases
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            count++;
        }

        string path = Path.Combine(Path.GetTempPath(), $"mini-review-{Guid.NewGuid():N}.json");
        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var selected = new TuneRequest(83, -8);
        var first = new SignInEvidence("first", "a", true, null);
        var second = new SignInEvidence("second", "b", true, "first");
        string boot = Guid.NewGuid().ToString("N");
        int writes = 0;
        using var device = AmdAdapter.Simulate(cpu, _ => { writes++; return 1; });
        var caps = device.Probe();

        SessionJournal Open()
        {
            var j = new SessionJournal(() => path, () => boot, () => "tester");
            Check(j.BlockReason() == null, "Reopen the durable journal");
            return j;
        }
        void Manual(TuneRequest request)
        {
            var results = new TuningSession(device, cpu, Open(), () => null).Execute(request);
            Check(results.All(r => r.Status == Outcome.Accepted), "Manual confirmation on fixture");
        }
        void Refuse(Action action, string message)
        {
            try { action(); }
            catch (InvalidOperationException) { count++; return; }
            throw new Exception(message);
        }

        try
        {
            Manual(selected);
            SignInPlan.Approve(Open(), cpu, selected, caps, first, "A");
            boot = Guid.NewGuid().ToString("N");
            var crash = second with { Clean = false };
            Refuse(() => SignInPlan.Claim(Open(), cpu, crash, "A", true), "Unclean shutdown must disarm");
            var j = Open();
            Check(j.VoltageNeedsReview(cpu) && j.LastFor(cpu) == null && j.SavedFor(cpu) == selected &&
                j.ApprovedFor(cpu) == null && SignInPlan.Choices(j, cpu, caps).Targets == new TuneRequest(83),
                "No old voltage consent or same-boot history after a crash");
            Refuse(() => SignInPlan.Approve(Open(), cpu, selected, caps, crash, "A"), "Cannot immediately re-arm");
            Manual(new(81));
            SignInPlan.Approve(Open(), cpu, new(81), caps, crash, "A");
            boot = Guid.NewGuid().ToString("N");
            var third = new SignInEvidence("third", "c", true, "second");
            Refuse(() => SignInPlan.Approve(Open(), cpu, new(Core: -8), caps, third, "A"),
                "Later clean boots and temperature-only writes cannot launder voltage approval");
            Check(Open().VoltageNeedsReview(cpu), "Voltage review persists on disk");
            Manual(new(Core: -6));
            Check(!Open().VoltageNeedsReview(cpu) && Open().ApprovedFor(cpu) == null,
                "Manual re-test permits new consent, never automatic approval");
            SignInPlan.Approve(Open(), cpu, new(Core: -6), caps, third, "A");

            // A cancellation after Begin or an adapter-level lock failure must
            // restore the consumed claim, without changing old LastSent history.
            boot = Guid.NewGuid().ToString("N");
            var fourth = new SignInEvidence("fourth", "d", true, "third");
            var plan = SignInPlan.Claim(Open(), cpu, fourth, "A", true)!;
            int before = writes;
            j = Open();
            int checks = 0;
            var session = new TuningSession(device, cpu, j, () => null);
            var results = j.DispatchApproved(cpu, plan, () => session.Execute(plan.Targets, () => ++checks == 1));
            Check(SignInPlan.NothingSent(results) && checks == 2 && before == writes &&
                Open().ApprovedFor(cpu) == plan && Open().LastFor(cpu) == null &&
                SignInPlan.Claim(Open(), cpu, fourth, "A", true) == null, "Cancel after Begin preserves only future eligibility");

            var next = new SignInEvidence("fifth", "e", true, "fourth");
            boot = Guid.NewGuid().ToString("N");
            plan = SignInPlan.Claim(Open(), cpu, next, "A", true)!;
            j = Open();
            j.DispatchApproved(cpu, plan, () =>
            {
                j.Begin(cpu, plan.Targets);
                Check(j.ApprovedFor(cpu) == null, "Pending record disarms before dispatch");
                OperationResult[] blocked = [new("CPU", Outcome.NotSent, "busy"), new("Cache", Outcome.Skipped, "stopped")];
                j.Complete(false, blocked);
                return blocked;
            });
            Check(Open().ApprovedFor(cpu) == plan && Open().CanReapply(cpu) && Open().LastFor(cpu) == null,
                "A busy driver preserves approval but cannot invent same-boot history");
            Check(!SignInPlan.NothingSent([]) &&
                !SignInPlan.NothingSent([new("CPU", Outcome.Accepted, "sent"), new("Next", Outcome.NotSent, "busy")]) &&
                !SignInPlan.NothingSent([new("CPU", Outcome.Unknown, "lost")]), "Partial, missing and unknown results stay disarmed");

            // A transient driver failure at the final sign-in check is visible
            // even when startup is hidden. No driver, tray or real task is used.
            boot = Guid.NewGuid().ToString("N");
            var sixth = new SignInEvidence("sixth", "f", true, "fifth");
            var services = new SignInServices(() => sixth, () => true, () => new("A", "test", "test"),
                (_, _, _) => Task.FromResult(true));
            var w = new MainWindow(new Preferences { StartInTray = true }, true, cpu,
                AmdAdapter.Simulate(cpu, _ => throw new Exception("Unexpected sign-in dispatch")),
                () => DriverState.Missing, simulatedJournal: Open(), simulatedSignIn: services);
            w.RunSignInAsync().GetAwaiter().GetResult();
            Check(w.StartupNotice.Text.Contains("PawnIO") && w.StartupNotice.Text.Contains("skipped") &&
                Open().ApprovedFor(cpu)?.Boot == sixth.Boot && SignInPlan.Claim(Open(), cpu, sixth, "A", true) == null,
                "Transient PawnIO failure keeps the approval for future logons only");
            w.Close();

            // Also cover a manual launch after a crash without prior approval.
            Manual(new(Core: -5));
            boot = Guid.NewGuid().ToString("N");
            Refuse(() => SignInPlan.Approve(Open(), cpu, new(Core: -5), caps, crash, "A"),
                "Cannot bypass review by opening Settings directly");
            Check(Open().VoltageNeedsReview(cpu), "Manual launch also records unsafe shutdown evidence");
        }
        finally { File.Delete(path); }

        string history = Path.Combine(Path.GetTempPath(), $"mini-reports-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(history, "[{");
            var report = new OperationReport(DateTimeOffset.UtcNow, cpu, "fixture", new("A", "B", "C"),
                "simulated", selected, [new("Core", Outcome.Accepted, "simulated")]);
            report.Save(history);
            report.Save(history);
            using var log = JsonDocument.Parse(File.ReadAllText(history));
            var backup = Directory.GetFiles(Path.GetDirectoryName(history)!, Path.GetFileName(history) + ".invalid-*").Single();
            Check(log.RootElement.GetArrayLength() == 2 && File.ReadAllText(backup) == "[{",
                "Keep damaged diagnostic history and resume logging");
        }
        finally
        {
            File.Delete(history);
            foreach (string file in Directory.GetFiles(Path.GetDirectoryName(history)!, Path.GetFileName(history) + ".invalid-*"))
                File.Delete(file);
        }
        return count;
    }
}
