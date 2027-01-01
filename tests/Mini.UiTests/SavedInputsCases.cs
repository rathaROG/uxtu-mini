using System.IO;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Platform;

internal static class SavedInputsCases
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException("Saved inputs: " + message);
            count++;
        }

        void CheckUnchecked(Draft draft, string scenario)
        {
            Check(draft.IsValid && draft.Count == 0 && draft.Build() == new TuneRequest() &&
                !draft.Voltage.Edited && !draft.Cache.Edited && !draft.Thermal.Edited, scenario);
        }

        var amd = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var intel = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        var amdCaps = new Capabilities("FireRange", new(-50, 0), ControlRange.Disabled("no cache"), new(60, 100));
        var intelCaps = new Capabilities("Coffee Lake", new(-250, 0, -10), new(-250, 0, -10), new(60, 100, 90));
        var tctl = new OperationResult("Tctl", Outcome.Accepted, "simulated");
        var chtc = new OperationResult("cHTC", Outcome.Accepted, "simulated");
        var core = new OperationResult("Core", Outcome.Verified, "simulated", VoltageDomain.Core);
        var cache = new OperationResult("Cache", Outcome.Verified, "simulated", VoltageDomain.Cache);
        var temp = new OperationResult("Temperature", Outcome.Verified, "simulated");

        // Real atomic journal writes, with the path, user and boot marker supplied locally.
        string path = Path.Combine(Path.GetTempPath(), $"mini-inputs-{Guid.NewGuid():N}.json");
        string token = Guid.NewGuid().ToString("N");
        const string user = "saved-inputs-user";
        SessionJournal NewJournal(string account = user) => new(() => path, () => token, () => account, () => token);
        SessionJournal Reopen(string account = user)
        {
            var journal = NewJournal(account);
            Check(journal.BlockReason() is null, "completed or earlier-boot journal should allow editing");
            return journal;
        }

        try
        {
            var journal = Reopen();
            var fresh = new Draft(amdCaps, false, journal.LastFor(amd), journal.SavedFor(amd));
            CheckUnchecked(fresh, "first AMD launch starts unchecked");
            Check(fresh.Thermal.Text == "" && fresh.Thermal.AwaitingInput && !fresh.Thermal.HasError,
                "no initial AMD temperature");
            fresh.Thermal.SliderValue = fresh.Thermal.Range.Min;
            Check(!fresh.Thermal.Edited && fresh.Thermal.Change is null, "binding the blank slider is not an edit");
            fresh.Thermal.Text = "85";
            Check(fresh.IsValid && fresh.Build() == new TuneRequest(85), "explicit AMD input");
            fresh.Thermal.Discard();
            Check(fresh.Thermal.Text == "" && !fresh.Thermal.Edited, "discard returns to blank");

            // A legacy schema-2 entry has no SavedInputs. Its latest request is
            // deliberately different from LastSent because the curve was rejected.
            var prior = new TuneRequest(85, -8);
            AtomicFile.Write(path, new
            {
                Boot = token, User = user, CPU = amd.Name, State = "Complete", Time = DateTimeOffset.UtcNow,
                Operation = "Temperature,Core", Schema = 2, Identity = amd, Request = new TuneRequest(85, -20),
                LastSent = prior, PartialThermal = false, Results = new[] { tctl, chtc, core with { Status = Outcome.Failed } }
            });
            journal = Reopen();
            Check(journal.SavedFor(amd) == prior && journal.LastFor(amd) == prior,
                "migration uses previously accepted values, not the failed request");
            var warm = new Draft(amdCaps, false, journal.LastFor(amd), journal.SavedFor(amd));
            CheckUnchecked(warm, "same-boot history does not select controls");
            Check(warm.Thermal.Note?.Contains("Last sent 85 °C") == true &&
                warm.Voltage.Note?.Contains("Unverified") == true, "same-boot AMD history is unverified");
            var other = Reopen("different-user");
            Check(other.SavedFor(amd) is null && other.LastFor(amd) is null &&
                journal.LastFor(intel) is null && journal.SavedFor(amd with { Stepping = 1 }) is null,
                "migration checks user and exact CPU");
            Check(journal.ApprovedFor(amd) is null && !journal.Successful(amd),
                "migration cannot arm a partially failed request for sign-in");

            token = Guid.NewGuid().ToString("N");
            journal = Reopen();
            Check(journal.LastFor(amd) is null && journal.SavedFor(amd) == prior,
                "reboot keeps migrated inputs separate from current-boot history");
            var cold = new Draft(amdCaps, false, journal.LastFor(amd), journal.SavedFor(amd));
            CheckUnchecked(cold, "migrated inputs are suggestions only");
            Check(cold.Thermal.Text == "85" && cold.Voltage.Text == "-8" &&
                cold.Thermal.Note?.Contains("current setting unknown") == true &&
                cold.Voltage.Note?.Contains("Saved") == true, "saved AMD values are distinct from live state");
            cold.Thermal.Text = "82";
            Check(cold.Build() == new TuneRequest(82), "temperature-only edit excludes saved curve");
            journal.Begin(amd, cold.Build());
            journal.Complete(false, [tctl, chtc]);
            journal = Reopen();
            Check(journal.SavedFor(amd) == new TuneRequest(82, -8) && journal.LastFor(amd) == new TuneRequest(82),
                "temperature-only update preserves the earlier boot's saved curve without reviving it");

            token = Guid.NewGuid().ToString("N");
            journal = Reopen();
            journal.Begin(amd, new(Core: -12));
            journal.Complete(false, [core with { Status = Outcome.Accepted }]);
            journal = Reopen();
            Check(journal.SavedFor(amd) == new TuneRequest(82, -12) && journal.LastFor(amd) == new TuneRequest(Core: -12),
                "curve-only update preserves saved temperature without claiming it was sent this boot");
            other = Reopen("different-user");
            Check(other.SavedFor(amd) is null && other.LastFor(amd) is null && journal.SavedFor(intel) is null,
                "new records are also private to the user and CPU");
            Check(journal.ApprovedFor(amd) is null, "saving a successful input cannot arm sign-in");
            journal.Begin(amd, new(80, -18));
            journal.Complete(false, [tctl, chtc with { Status = Outcome.Failed }, core with { Status = Outcome.Skipped }]);
            journal = Reopen();
            Check(journal.PartialFor(amd) && journal.SavedFor(amd) == new TuneRequest(Core: -12) &&
                journal.LastFor(amd) == new TuneRequest(Core: -12), "half-accepted pair clears the target and skips the curve");
            var partial = new Draft(amdCaps, false, journal.LastFor(amd), journal.SavedFor(amd));
            Check(partial.Thermal.AwaitingInput && partial.Voltage.Text == "-12", "partial temperature is never prefilled");
            CheckUnchecked(partial, "partial request leaves no implicit edits");
            journal.Begin(amd, new(Core: -15));
            journal.Complete(true, [core with { Status = Outcome.Unknown }]);
            Check(NewJournal().BlockReason() != null, "unknown result blocks same-boot writes");
            token = Guid.NewGuid().ToString("N");
            journal = Reopen();
            Check(!journal.PartialFor(amd) && journal.LastFor(amd) is null &&
                journal.SavedFor(amd) == new TuneRequest(Core: -12), "uncertain write cannot replace a saved input");

            var mixed = new TuneRequest(80, -40, -25);
            journal.Begin(intel, mixed);
            journal.Complete(false, [temp, core, cache]);
            token = Guid.NewGuid().ToString("N");
            journal = Reopen();
            Check(journal.SavedFor(intel) == mixed && journal.LastFor(intel) is null &&
                journal.SavedFor(amd) is null, "Intel saved values are separate from AMD history");
            var draft = new Draft(intelCaps, true, journal.LastFor(intel), journal.SavedFor(intel));
            CheckUnchecked(draft, "Intel saved inputs never select themselves");
            Check(draft.Split && draft.Voltage.Text == "-40" && draft.Cache.Text == "-25",
                "different remembered offsets split even when live values match");
            Check(draft.Voltage.Range.Current == -10 && draft.Voltage.CurrentText == "Current −10 mV" &&
                draft.Voltage.Note?.Contains("Saved") == true && draft.Thermal.Text == "80" &&
                draft.Thermal.CurrentText == "Current limit 90 °C", "Intel readback and saved targets remain distinct");
            draft.Cache.Text = "-17";
            Check(draft.Build() == new TuneRequest(Cache: -17), "changing only cache does not include core");
            draft.Cache.Text = "-25";
            CheckUnchecked(draft, "returning the cache to its starting value clears the change");
            draft.Cache.Text = "-17";
            draft.Cache.Discard();
            Check(draft.Cache.Text == "-25" && !draft.Cache.Edited, "discard restores the unchecked saved value");
            var equal = new TuneRequest(Core: -30, Cache: -30);
            Check(!new Draft(intelCaps, true, saved: equal).Split &&
                new Draft(intelCaps with { Cache = new(-250, 0, -5) }, true, saved: equal).Split,
                "equal targets link only when readbacks also agree");

            journal.Begin(intel, null);
            journal.Complete(false, [core, cache with { Status = Outcome.Failed }]);
            journal = Reopen();
            Check(journal.SavedFor(intel) == new TuneRequest(80, Cache: -25),
                "partial restore clears only the verified domain");
            journal.Begin(intel, null);
            journal.Complete(false, [temp, cache]);
            journal = Reopen();
            Check(journal.SavedFor(intel) == new TuneRequest() && journal.LastFor(intel) == new TuneRequest(),
                "restore clears remaining saved targets without inventing zeros");
            Check(new Draft(intelCaps, true, saved: journal.SavedFor(intel)).Thermal.Text == "90",
                "restored input falls back to actual readback");

            var invalid = new Draft(amdCaps, false, saved: new(101, -51));
            Check(invalid.Thermal.AwaitingInput && invalid.Voltage.Text == "0" && invalid.Voltage.Note is null,
                "invalid saved values are dropped rather than clamped");
            var cacheOnly = new Draft(intelCaps with { Core = ControlRange.Disabled("unavailable") }, true, saved: mixed);
            Check(cacheOnly.CacheOnly && !cacheOnly.Split && cacheOnly.Voltage.Text == "-25", "cache-only input routing");
            var disabled = new Draft(amdCaps with { Temperature = ControlRange.Disabled("no limit") }, false, saved: prior);
            disabled.Thermal.Text = "75";
            Check(disabled.Thermal.Note == "no limit" && disabled.Build().Temperature is null,
                "unavailable controls cannot reuse stored values");
            return count;
        }
        finally { File.Delete(path); }
    }
}
