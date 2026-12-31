using System.IO;
using UxtuMini.Core;
using UxtuMini.Platform;

internal static class ReadbackCases
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException("Readback: " + message);
            count++;
        }

        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
        var amd = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var controls = new Capabilities("Coffee Lake", new(-250, 0, -40) { ExactOffset = true },
            new(-250, 0, -25) { ExactOffset = true }, new(60, 100, 94));
        var offsets = new TuneRequest(Core: -40, Cache: -25);
        var first = new SignInEvidence("first", "logon A", true, null);
        var next = new SignInEvidence("next", "logon B", true, first.Boot);
        string path = Path.Combine(Path.GetTempPath(), $"mini-readback-{Guid.NewGuid():N}.json");
        string token = Guid.NewGuid().ToString("N");
        const string user = "readback-user";
        SessionJournal NewJournal(string account = user) => new(() => path, () => token, () => account, () => token);
        SessionJournal Open(string account = user)
        {
            var journal = NewJournal(account);
            if (journal.BlockReason() is string reason) throw new InvalidOperationException(reason);
            return journal;
        }

        void Refuse(TuneRequest selected, Capabilities probe, string scenario, bool consent = true)
        {
            bool refused = false;
            var journal = Open();
            try { SignInPlan.Approve(journal, cpu, selected, probe, first, "A", fromReadback: consent); }
            catch (InvalidOperationException) { refused = true; }
            Check(refused && Open().ApprovedFor(cpu) is null && Open().SavedFor(cpu) is null, scenario);
        }

        try
        {
            var choices = SignInPlan.Choices(Open(), cpu, controls);
            Check(choices.FromReadback && !choices.Inexact && choices.Targets == offsets && !File.Exists(path),
                "an empty journal offers exact offsets without saving or inferring temperature");
            Check(!SignInPlan.Choices(Open(), amd, controls).FromReadback, "AMD cannot import Intel offsets");
            var single = controls with { Cache = ControlRange.Disabled("unavailable") };
            Check(SignInPlan.Choices(Open(), cpu, single).Targets == new TuneRequest(Core: -40),
                "never infer an unavailable cache offset from core");
            Check(!SignInPlan.Choices(Open(), cpu, single with { Core = new(-250, 0, 0) }).FromReadback,
                "zero alone cannot start a readback plan");
            var rounded = controls with { Cache = controls.Cache with { ExactOffset = false } };
            choices = SignInPlan.Choices(Open(), cpu, rounded);
            Check(choices.Inexact && !choices.FromReadback, "one rounded offset blocks the pair");
            Refuse(offsets, controls, "requires explicit readback consent", consent: false);
            Refuse(offsets, rounded, "rounded register value cannot be replayed");
            Refuse(offsets, controls with { Core = controls.Core with { Current = -42 } }, "readback changed");
            Refuse(offsets, single, "cache disappeared after consent");
            Refuse(new(Core: -40), controls, "consent must cover both offsets");

            var plan = SignInPlan.Approve(Open(), cpu, offsets, controls, first, "A", fromReadback: true);
            var journal = Open();
            Check(journal.ApprovedFor(cpu) == plan && journal.SavedFor(cpu) == offsets &&
                journal.LastFor(cpu) is null && !journal.Successful(cpu), "consent persists without a fake dispatch");
            token = Guid.NewGuid().ToString("N");
            var claim = SignInPlan.Claim(Open(), cpu, next, "A", true);
            Check(claim != null && claim.Revision == plan.Revision && claim.Targets == offsets &&
                SignInPlan.Claim(Open(), cpu, next, "A", true) is null, "claim once after a clean reboot");
            Open().SetApproval(cpu, null);
            journal = Open();
            Check(journal.ApprovedFor(cpu) is null && journal.SavedFor(cpu) == offsets &&
                journal.LastFor(cpu) is null && !journal.Successful(cpu), "disarming keeps only remembered values");

            // Early private builds stored field names without numeric values.
            AtomicFile.Write(path, new { Boot = "legacy", User = user, CPU = cpu.Name, State = "Complete",
                Time = DateTimeOffset.UtcNow, Operation = "Core,Cache,Temperature" });
            journal = Open();
            choices = SignInPlan.Choices(journal, cpu, controls);
            Check(journal.SavedFor(cpu) is null && choices.FromReadback && choices.Targets == offsets,
                "schema 0 can offer only the current exact offsets");

            // The later private format stored LastSent alone. Consent must preserve the older target.
            var temperature = new TuneRequest(83);
            var combined = offsets with { Temperature = 83 };
            foreach (var selected in new[] { offsets, combined })
            {
                AtomicFile.Write(path, new { Boot = token, User = user, CPU = cpu.Name, State = "Complete",
                    Time = DateTimeOffset.UtcNow, Operation = "Temperature", Schema = 2, Identity = cpu,
                    Request = temperature, LastSent = temperature,
                    Results = new[] { new OperationResult("Temperature", Outcome.Verified, "simulated") } });
                Check(Open().LastFor(cpu) == temperature, "legacy target is current only before reboot");
                token = Guid.NewGuid().ToString("N");
                journal = Open();
                choices = SignInPlan.Choices(journal, cpu, controls);
                Check(choices.FromReadback && choices.Targets == combined && journal.SavedFor(cpu) == temperature &&
                    journal.LastFor(cpu) is null, "offer old verified temperature alongside live offsets");
                Check(!SignInPlan.Choices(Open("other"), cpu, controls).FromReadback &&
                    !SignInPlan.Choices(journal, cpu with { Stepping = 11 }, controls).FromReadback,
                    "no migration from another account or CPU");
                plan = SignInPlan.Approve(journal, cpu, selected, controls, next, "A", fromReadback: true);
                journal = Open();
                Check(plan.Targets == selected && journal.SavedFor(cpu) == combined && journal.Successful(cpu) &&
                    journal.LastFor(cpu) is null, "persist both inputs but authorize only the selected targets");
            }

            foreach (int value in new[] { 0, -10 })
            {
                File.Delete(path);
                journal = Open();
                journal.Begin(cpu, new(Core: value));
                journal.Complete(false, [new("Core", Outcome.Verified, "simulated", VoltageDomain.Core)]);
                choices = SignInPlan.Choices(Open(), cpu, controls);
                Check(!choices.FromReadback && choices.Targets == new TuneRequest(Core: value),
                    "a single saved offset, even zero, takes precedence over both live values");
            }

            foreach (bool unknown in new[] { false, true })
            {
                File.Delete(path);
                journal = Open();
                journal.Begin(cpu, offsets);
                if (unknown) journal.Complete(true, [new("Core", Outcome.Unknown, "simulated", VoltageDomain.Core)]);
                Check(NewJournal().BlockReason() != null, "pending or uncertain writes block this boot");
                token = Guid.NewGuid().ToString("N");
                Check(!SignInPlan.Choices(Open(), cpu, controls).FromReadback,
                    "restarting does not turn an unresolved dispatch into consent");
            }
            return count;
        }
        finally { File.Delete(path); }
    }
}
