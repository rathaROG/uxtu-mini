using System.IO;
using System.Text.Json;
using UxtuMini.Core;
using UxtuMini.Platform;

internal static class ResetJournalCases
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            checks++;
        }

        // Independent instances share a temporary journal. All inputs and
        // operation results are synthetic, with no adapter or Windows services.
        string path = Path.Combine(Path.GetTempPath(), $"mini-reset-{Guid.NewGuid():N}.json");
        string marker = Guid.NewGuid().ToString("N");
        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        var controls = new Capabilities("Coffee Lake", new(-250, 0, -40) { ExactOffset = true },
            new(-250, 0, -25) { ExactOffset = true }, new(60, 100, 94));
        var first = new SignInEvidence("first", "logon A", true, null);
        OperationResult thermal = new("Temperature", Outcome.Verified, "ok");
        SessionJournal Open(string user = "owner")
        {
            var journal = new SessionJournal(() => path, () => marker, () => user, () => marker);
            journal.BlockReason();
            return journal;
        }
        string Token(SessionJournal journal) =>
            journal.ResetToken(cpu) ?? throw new InvalidOperationException("Missing reset token");
        void Refuse(SessionJournal journal, CpuIdentity identity, string token, string message)
        {
            string before = File.ReadAllText(path);
            try { journal.Reset(identity, token); }
            catch (InvalidOperationException)
            {
                Check(before == File.ReadAllText(path), message);
                return;
            }
            throw new InvalidOperationException(message);
        }
        void CheckCleared(string message)
        {
            var cleared = Open();
            cleared.CheckShutdown(cpu, () => null);
            using var record = JsonDocument.Parse(File.ReadAllText(path));
            var root = record.RootElement;
            Check(root.GetProperty("State").GetString() == "Complete" && root.GetProperty("Operation").GetString() == "Reset" &&
                root.GetProperty("CoreOrigin").ValueKind == JsonValueKind.Null &&
                root.GetProperty("CacheOrigin").ValueKind == JsonValueKind.Null &&
                !root.GetProperty("LegacyCore").GetBoolean() && !root.GetProperty("LegacyCache").GetBoolean() &&
                !root.GetProperty("PartialThermal").GetBoolean() && cleared.InterruptedVoltage(cpu) == null &&
                !cleared.VoltageNeedsReview(cpu) && cleared.SavedFor(cpu) == null && cleared.LastFor(cpu) == null &&
                cleared.ApprovedFor(cpu) == null && cleared.PausedFor(cpu) == null && cleared.ResetToken(cpu) == null &&
                cleared.OffsetsCleared(cpu) && !cleared.CanRememberOffsets(cpu), message);
        }

        try
        {
            var journal = Open();
            Check(journal.ResetToken(cpu) == null && !File.Exists(path), "An empty journal offers no reset");
            var offsets = new TuneRequest(Core: -40, Cache: -25);
            SignInPlan.Approve(journal, cpu, offsets, controls, first, "A", fromReadback: true);
            string token = Token(journal);
            var other = cpu with { Model = 157 };
            Check(journal.ResetToken(other) == null && Open("other").ResetToken(cpu) == null,
                "Reset is scoped to the saved CPU and account");
            Refuse(Open("other"), cpu, token, "A different account cannot reset this journal");
            Refuse(journal, other, token, "A different CPU cannot reset this journal");
            journal.Reset(cpu, token);
            journal = Open();
            Check(journal.ResetToken(cpu) == null && journal.SavedFor(cpu) == null && journal.ApprovedFor(cpu) == null &&
                journal.LastFor(cpu) == null && !journal.CanReapply(cpu) && !journal.CanRememberOffsets(cpu) &&
                SignInPlan.Choices(journal, cpu, controls).Targets == new TuneRequest(),
                "Reset removes readback consent without offering the still-live offsets as an upgrade");
            Refuse(journal, cpu, token, "A consumed reset token cannot be reused");
            journal.Begin(cpu, new(80));
            journal.Complete(false, [thermal]);
            Check(SignInPlan.Choices(Open(), cpu, controls).Targets == new TuneRequest(80),
                "A later temperature edit does not re-import forgotten Intel offsets");

            var stale = Open();
            token = Token(stale);
            var saved = new TuneRequest(80, -40, -25);
            journal.Begin(cpu, offsets);
            journal.Complete(false, [new("Core", Outcome.Verified, "ok", VoltageDomain.Core),
                new("Cache", Outcome.Verified, "ok", VoltageDomain.Cache)]);
            var active = SignInPlan.Approve(journal, cpu, saved, controls, first, "A");
            Refuse(stale, cpu, token, "A newer successful request invalidates an earlier reset confirmation");
            token = Token(journal);
            Open().PauseReapply(cpu);
            Refuse(journal, cpu, token, "A concurrent pause invalidates the displayed confirmation");
            marker = Guid.NewGuid().ToString("N");
            journal = Open();
            Check(journal.PausedFor(cpu) == saved && journal.LastFor(cpu) == null, "Old paused settings are resettable");
            journal.Reset(cpu, Token(journal));
            journal = Open();
            Check(journal.PausedFor(cpu) == null && journal.SavedFor(cpu) == null && journal.LastFor(cpu) == null &&
                journal.ResetToken(cpu) == null && !active.StillApproved(journal, cpu, "A"),
                "Reset clears prior-boot settings, paused choices and dispatch history");

            foreach (bool unknown in new[] { false, true })
            {
                journal.Begin(cpu, new(82));
                journal.Complete(false, [thermal]);
                token = Token(journal);
                var writer = Open();
                var attempt = new TuneRequest(Core: unknown ? -120 : -100);
                writer.Begin(cpu, attempt);
                if (unknown) writer.Complete(true, [new("Core", Outcome.Unknown, "timeout", VoltageDomain.Core)]);
                Refuse(journal, cpu, token, "Reset cannot overwrite a pending or uncertain write");
                Check(journal.BlockReason() != null && journal.ResetToken(cpu) == null, "The restart guard remains active");
                string failedBoot = marker;
                marker = Guid.NewGuid().ToString("N");
                Refuse(journal, cpu, token, "A previous confirmation cannot clear a different interrupted request");
                Check(journal.BlockReason() == null && journal.SavedFor(cpu) == new TuneRequest(82),
                    "A restart releases the guard and leaves the prior temperature saved");
                journal.CheckShutdown(cpu, () => null);
                Check(journal.InterruptedVoltage(cpu) == attempt && journal.ReviewFor(cpu, VoltageDomain.Core),
                    "Keep the interrupted offset separate from saved inputs until reset");
                token = Token(journal);
                Refuse(Open("other"), cpu, token, "An old interruption still belongs to the original account");
                Refuse(Open(), other, token, "A different CPU cannot erase an interruption");
                marker = failedBoot;
                Refuse(journal, cpu, token, "Recheck the same-boot interlock before accepting a recovery token");
                marker = Guid.NewGuid().ToString("N");
                Refuse(journal, cpu, token, "A second boot invalidates the displayed recovery confirmation");
                journal = Open();
                journal.Reset(cpu, Token(journal));
                CheckCleared("Reset retires an interrupted or uncertain write after a proven restart");
            }

            // A crash during a first write has no successful targets. A new
            // volatile boot marker may not exist yet on the next launch.
            journal.Begin(cpu, new(Core: -90));
            string? observed = null;
            int creates = 0;
            string CreateMarker() { creates++; return observed = Guid.NewGuid().ToString("N"); }
            var fresh = new SessionJournal(() => path, CreateMarker, () => "owner", () => observed);
            Check(fresh.BlockReason() == null && fresh.ResetToken(other) == null && creates == 0,
                "A foreign record cannot create a recovery marker");
            token = Token(fresh);
            Check(creates == 1 && observed != marker && fresh.SavedFor(cpu) == new TuneRequest(),
                "The first interrupted request can be cleared after creating and verifying the new marker");
            foreach (var invalid in new string?[] { null, "invalid", Guid.Empty.ToString("N") })
            {
                var broken = new SessionJournal(() => path, () => Guid.NewGuid().ToString("N"), () => "owner", () => invalid);
                broken.BlockReason();
                Check(broken.ResetToken(cpu) == null, "An unreadable or malformed current marker cannot prove a reboot");
                Refuse(broken, cpu, token, "Marker failure during the confirmation preserves the journal");
            }
            marker = observed!;
            fresh.Reset(cpu, token);
            CheckCleared("Reset can clear an interruption without any previously saved target");

            AtomicFile.Write(path, new { Boot = marker, User = "owner", CPU = cpu.Name, State = "Complete",
                Time = DateTimeOffset.UtcNow, Operation = "Core,Cache", Schema = 2, Identity = cpu,
                ReviewCore = true, ReviewCache = true, LegacyCore = true, LegacyCache = true,
                CoreOrigin = new { Boot = "a", Marker = marker }, CacheOrigin = new { Boot = "a", Marker = marker } });
            journal = Open();
            Check(journal.VoltageNeedsReview(cpu) && journal.SavedFor(cpu) == null,
                "A completed voltage review can outlive its saved targets");
            journal.Reset(cpu, Token(journal));
            marker = Guid.NewGuid().ToString("N");
            CheckCleared("A later boot cannot resurrect a cleared voltage review or legacy migration warning");

            var amd = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
            journal.Begin(amd, new(Core: -8));
            journal.Complete(false, [new("Curve", Outcome.Accepted, "ok", VoltageDomain.Core)]);
            journal.Begin(amd, new(80));
            journal.Complete(false, [new("Tctl", Outcome.Accepted, "ok"), new("cHTC", Outcome.Failed, "rejected")]);
            journal.Reset(amd, journal.ResetToken(amd)!);
            Check(!Open().PartialFor(amd) && Open().SavedFor(amd) == null && Open().LastFor(amd) == null,
                "Forgetting saved values clears the partial thermal warning too");

            // Legacy complete records may have only LastSent. Zero is deliberate.
            AtomicFile.Write(path, new { Boot = marker, User = "owner", CPU = cpu.Name, State = "Complete",
                Time = DateTimeOffset.UtcNow, Operation = "Core", Schema = 2, Identity = cpu, LastSent = new TuneRequest(Core: 0) });
            marker = Guid.NewGuid().ToString("N");
            journal = Open();
            journal.Reset(cpu, Token(journal));
            Check(Open().SavedFor(cpu) == null && Open().ResetToken(cpu) == null, "Reset clears the legacy LastSent fallback");
            AtomicFile.Write(path, new { Boot = "legacy", User = "other", State = "Pending" });
            Refuse(journal, cpu, token, "A stale reset does not migrate another user's recovery record");
            File.WriteAllText(path, "[{");
            Refuse(journal, cpu, token, "A stale reset cannot replace unreadable history");
        }
        finally { File.Delete(path); }
        return checks;
    }
}
