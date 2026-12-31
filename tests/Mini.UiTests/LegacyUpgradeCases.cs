using System.IO;
using System.Text.Json;
using System.Windows;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Core.Amd;
using UxtuMini.Platform;

internal static class LegacyUpgradeCases
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            count++;
        }

        string path = Path.Combine(Path.GetTempPath(), $"mini-prior-{Guid.NewGuid():N}.json");
        string firstMarker = Guid.NewGuid().ToString("N"), secondMarker = Guid.NewGuid().ToString("N");
        var first = new SignInEvidence("first", "a", true, null);
        var second = new SignInEvidence("second", "b", true, "first");
        var intel = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        var amd = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var all = new TuneRequest(80, -60, -40);
        var heat = new TuneRequest(80);
        // Emit the old shape directly. Merely changing Build on a new journal
        // leaves both origins present and does not exercise migration.
        SignInPlan? Seed(CpuIdentity cpu, TuneRequest values, TuneRequest? approved, TuneRequest? sent = null)
        {
            bool unverified = cpu == amd;
            var status = unverified ? Outcome.Accepted : Outcome.Verified;
            SignInPlan? plan = approved == null ? null :
                new(Guid.NewGuid(), "0.3.1", "A", approved, first.Boot, first.Logon, unverified, firstMarker);
            var results = new List<OperationResult> { new("Temperature", status, "ok") };
            var last = sent ?? values;
            if (last.Core != null) results.Add(new("Core", status, "ok", VoltageDomain.Core));
            if (last.Cache != null) results.Add(new("Cache", status, "ok", VoltageDomain.Cache));
            File.WriteAllText(path, JsonSerializer.Serialize(new
            {
                Boot = firstMarker, User = "tester", CPU = cpu.Name, State = "Complete", Time = DateTimeOffset.UtcNow,
                Operation = "Temperature,Core", Schema = 2, Identity = cpu, Request = last,
                LastSent = last, SavedInputs = values, Results = results, Approval = plan
            }));
            return plan;
        }
        SessionJournal Open(string marker)
        {
            var journal = new SessionJournal(() => path, () => marker, () => "tester");
            Check(journal.BlockReason() == null, "Old and migrated records reload normally");
            return journal;
        }

        try
        {
            foreach (var target in new TuneRequest?[] { null, heat, all })
            {
                var old = Seed(intel, all, target);
                var journal = Open(firstMarker);
                int reads = 0;
                journal.CheckShutdown(intel, () => { reads++; return first; });
                Check(reads == 1 && journal.ApprovedFor(intel) == old && journal.LastFor(intel) == all,
                    "Migration uses one snapshot and leaves selection and dispatch history unchanged");
                journal = Open(secondMarker);
                var claimed = SignInPlan.Claim(journal, intel, second, "A", true);
                Check(!journal.VoltageNeedsReview(intel) && journal.SavedFor(intel) == all &&
                    journal.LastFor(intel) == null && claimed?.Revision == old?.Revision && claimed?.Targets == target,
                    "Confirmed same-boot Core and Cache migrate through a clean reboot without widening consent");
            }

            Seed(intel, all, all, all with { Cache = null });
            var same = Open(firstMarker);
            var partial = SignInPlan.Claim(same, intel, first with { Logon = "new logon" }, "A", true);
            Check(partial?.Targets == heat && !same.ReviewFor(intel, VoltageDomain.Core) &&
                same.ReviewFor(intel, VoltageDomain.Cache), "An unanchored Cache cannot replay on a second same-boot logon");
            var split = Open(secondMarker);
            split.CheckShutdown(intel, () => second);
            Check(!split.ReviewFor(intel, VoltageDomain.Core) && split.ReviewFor(intel, VoltageDomain.Cache) &&
                split.NeedsUpgradeReview(intel), "A carried Cache value cannot acquire the Core session");

            foreach (var target in new TuneRequest?[] { null, heat, all })
            {
                Seed(intel, all, target);
                var late = Open(secondMarker);
                var claim = SignInPlan.Claim(late, intel, second, "A", true);
                Check(late.NeedsUpgradeReview(intel) && late.SavedFor(intel) == all && late.LastFor(intel) == null &&
                    claim?.Targets == (target == null ? null : heat),
                    "A missed migration cannot approve voltage or introduce a temperature");
                Check(SignInPlan.Claim(Open(secondMarker), intel, second, "A", true) == null,
                    "Temperature-only migration still consumes this logon once");
            }

            foreach (var reason in new[] { "voltage only", "unclean", "unknown", "changed BIOS", "disabled task", "mismatch" })
            {
                Seed(intel, all, reason switch
                {
                    "voltage only" => all with { Temperature = null },
                    "mismatch" => all with { Temperature = 75 },
                    _ => all
                });
                var late = Open(secondMarker);
                string? error = null;
                try
                {
                    var history = reason == "unknown" ? null : second with { Clean = reason != "unclean" };
                    SignInPlan.Claim(late, intel, history, reason == "changed BIOS" ? "B" : "A", reason != "disabled task");
                }
                catch (InvalidOperationException ex) { error = ex.Message; }
                Check(error != null && late.ApprovedFor(intel) == null &&
                    (reason != "voltage only" || error.Contains("upgrade")), $"No unsafe migration for {reason}");
            }

            // An explicit null in a current record means evidence was missing,
            // not that an earlier Mini build omitted the properties.
            var missing = new SessionJournal(() => path, () => firstMarker, () => "tester");
            missing.Begin(intel, new(Core: -60));
            missing.Complete(false, [new("Core", Outcome.Verified, "ok", VoltageDomain.Core)]);
            var after = Open(secondMarker);
            after.CheckShutdown(intel, () => second);
            Check(after.VoltageNeedsReview(intel) && !after.NeedsUpgradeReview(intel),
                "A current failed history read is not blamed on an upgrade");

            var curve = new TuneRequest(80, -8);
            Seed(amd, curve, curve);
            int writes = 0;
            var journalAmd = Open(secondMarker);
            var services = new SignInServices(() => second, () => true, () => new("A", "test", "test"),
                (summary, _, unverified) => Task.FromResult(unverified && summary == "80 °C"));
            var window = new MainWindow(new Preferences(), true, amd,
                AmdAdapter.Simulate(amd, _ => { writes++; return 1; }),
                simulatedJournal: journalAmd, simulatedSignIn: services);
            try
            {
                window.SignIn.IsChecked = true;
                window.RunSignInAsync(loadControls: true).GetAwaiter().GetResult();
                Check(writes == 2 && journalAmd.LastFor(amd) == heat && journalAmd.ApprovedFor(amd)?.Targets == heat,
                    "Only approved AMD thermal commands run after a clean upgrade without voltage history");
                Check(window.VoltageWarning.Visibility == Visibility.Visible && window.VoltageWarning.Text.Contains("upgrade") &&
                    !window.ReapplyVoltage.IsEnabled && window.ReapplyTemperature.IsChecked == true,
                    "The upgrade message survives thermal dispatch and does not suggest a crash");
                window.ResetAsync().GetAwaiter().GetResult();
                Check(writes == 2 && window.VoltageWarning.Visibility == Visibility.Collapsed &&
                    !Open(secondMarker).VoltageNeedsReview(amd), "A simulated reset clears the upgrade flags without writing");
            }
            finally { window.Close(); }
        }
        finally { File.Delete(path); }
        return count;
    }
}
