using System.IO;
using System.Text.Json;
using UxtuMini.Core;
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
        const string logon = "000000000000ABCD", next = "0000000000001234";
        const string original = "0000000000018E3D-08DE123456789012-" + logon;
        var intel = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        var amd = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var lunar = new CpuIdentity("GenuineIntel", 6, 189, 0, "Intel Core Ultra 7 258V");
        var heat = new TuneRequest(85);

        // Write the 0.3.1 wire format, including obsolete fields and a token
        // prefixed by startup information. Do not serialize today's SignInPlan.
        Guid Seed(CpuIdentity cpu, TuneRequest values, TuneRequest? approved, TuneRequest? paused = null,
            string state = "Complete")
        {
            Guid revision = Guid.NewGuid();
            var plan = approved == null ? null : new
            {
                Revision = revision, Build = "0.3.1", Bios = "P5405CSA.336", Targets = approved,
                Boot = "0000000000018E3D-08DE123456789012", Logon = original, Unverified = cpu == amd,
                Marker = firstMarker, ReleaseSeries = 1, ReapplySeconds = 10
            };
            var results = new[] { new OperationResult("Temperature", cpu == amd ? Outcome.Accepted : Outcome.Verified, "ok") };
            File.WriteAllText(path, JsonSerializer.Serialize(new
            {
                Boot = firstMarker, User = "tester", CPU = cpu.Name, State = state, Time = DateTimeOffset.UtcNow,
                Operation = "Temperature", Schema = 2, Identity = cpu, Request = heat,
                LastSent = heat, SavedInputs = values, Results = results, Approval = plan, Paused = paused,
                CoreOrigin = new { Boot = "old", Marker = firstMarker, EndedCleanly = false },
                ReviewCore = false, ReviewCache = false, LegacyCore = false, LegacyCache = false
            }));
            return revision;
        }

        SessionJournal Open(string marker)
        {
            var journal = new SessionJournal(() => path, () => marker, () => "tester");
            Check(journal.BlockReason() == null, "Old and migrated records reload normally");
            return journal;
        }

        try
        {
            foreach (var cpu in new[] { intel, amd, lunar })
            {
                var all = cpu == intel ? new TuneRequest(85, -60, -40) : cpu == amd ? new TuneRequest(85, -8) : heat;
                var selections = cpu == lunar ? new[] { heat } : new[] { heat, all with { Temperature = null }, all };
                foreach (var selected in selections)
                {
                    var revision = Seed(cpu, all, selected);
                    var current = Open(firstMarker);
                    Check(SignInPlan.Reserve(current, cpu, logon) == null && current.LastFor(cpu) == heat,
                        "An upgrade cannot retry an already consumed 0.3.1 sign-in");
                    var later = SignInPlan.Reserve(current, cpu, next);
                    Check(later?.Targets == selected && later.Revision == revision && later.ReapplySeconds == 10 &&
                        later.Logon == next && later.Unverified == (cpu == amd) && current.SavedFor(cpu) == all,
                        $"0.3.1 active selection and protected interval survive a second sign-in for {cpu.Name}");
                    Check(SignInPlan.Reserve(Open(firstMarker), cpu, next) == null,
                        "A new same-boot sign-in is reserved only once");

                    Seed(cpu, all, selected);
                    var reboot = Open(secondMarker);
                    var claimed = SignInPlan.Reserve(reboot, cpu, logon);
                    Check(claimed?.Targets == selected && claimed.Marker == secondMarker && reboot.LastFor(cpu) == null &&
                        reboot.SavedFor(cpu) == all && SignInPlan.Reserve(Open(secondMarker), cpu, logon) == null,
                        "Another boot may reuse a token without reviving old live values or widening consent");

                    Seed(cpu, all, null, selected);
                    var paused = Open(secondMarker);
                    Check(paused.PausedFor(cpu) == selected && SignInPlan.Reserve(paused, cpu, next) == null &&
                        paused.SavedFor(cpu) == all && paused.LastFor(cpu) == null,
                        $"0.3.1 paused choices survive without becoming active for {cpu.Name}");
                }

                foreach (var state in new[] { "Complete", "Pending", "Unknown" })
                {
                    Seed(cpu, all, null, state: state);
                    var inactive = Open(secondMarker);
                    Check(SignInPlan.Reserve(inactive, cpu, next) == null && inactive.PausedFor(cpu) == null &&
                        inactive.SavedFor(cpu) == all, "A missing 0.3.1 approval cannot be inferred from saved inputs");
                }
            }

            Seed(intel, heat, new(75));
            var mismatch = Open(secondMarker);
            bool rejected = false;
            try { SignInPlan.Reserve(mismatch, intel, next); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected && mismatch.SavedFor(intel) == heat,
                "A mismatching legacy target cannot replace or authorize a different saved value");
        }
        finally { File.Delete(path); }
        return count;
    }
}
