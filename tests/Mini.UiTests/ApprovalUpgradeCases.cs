using System.Text.Json;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Core.Amd;
using UxtuMini.Platform;

internal static class ApprovalUpgradeCases
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            checks++;
        }

        var cpu = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        var saved = new TuneRequest(84, -8);
        var thermal = new TuneRequest(84);
        var curve = new TuneRequest(Core: -8);
        var first = new SignInEvidence("first", "logon A", true, null);
        var second = new SignInEvidence("second", "logon B", true, first.Boot);
        string marker = "";
        SessionJournal Saved()
        {
            marker = Guid.NewGuid().ToString("N");
            var journal = new SessionJournal(null, () => marker, () => "tester") { Evidence = () => first };
            journal.Begin(cpu, saved);
            journal.Complete(false, [new("Tctl", Outcome.Accepted, "ok"), new("cHTC", Outcome.Accepted, "ok"),
                new("Curve", Outcome.Accepted, "ok", VoltageDomain.Core)]);
            return journal;
        }

        var current = Version.Parse(OperationReport.Version);
        string future = $"{current.Major}.{current.Minor}.{current.Build + 1}";
        var active = Saved();
        using (var device = AmdAdapter.Simulate(cpu, _ => throw new InvalidOperationException("Unexpected dispatch")))
        {
            var approval = SignInPlan.Approve(active, cpu, thermal, device.Probe(), first, "A");
            Check(approval.ReleaseSeries == 1 && approval.Build == OperationReport.Version &&
                approval.StillApproved(active, cpu, "A"), "Current approvals carry the release series");
            var baseline = approval with { Build = "0.1.0" };
            active.SetApproval(cpu, baseline);
            Check(baseline.StillApproved(active, cpu, "A"), "The first release remains compatible");
            var old = JsonSerializer.SerializeToNode(approval with { Build = "0.4.0" })!.AsObject();
            old.Remove("ReleaseSeries");
            var legacy = old.Deserialize<SignInPlan>()!;
            active.SetApproval(cpu, legacy);
            Check(legacy.ReleaseSeries == 0 && legacy.StillApproved(active, cpu, "A"),
                "Private approvals written without a series retain their exact targets");
        }

        void Reject(string? build, int series)
        {
            var journal = Saved();
            var plan = new SignInPlan(Guid.NewGuid(), build!, "A", thermal, first.Boot, first.Logon, true, marker, series);
            journal.SetApproval(cpu, plan);
            Check(!plan.StillApproved(journal, cpu, "A"), $"Invalid approval build '{build}' in series {series} cannot dispatch");
            bool refused = false;
            try { SignInPlan.Claim(journal, cpu, first with { Logon = "logon C" }, "A", true); }
            catch (InvalidOperationException ex) { refused = ex.Message.Contains("version"); }
            Check(refused && journal.ApprovedFor(cpu) == null && journal.SavedFor(cpu) == saved,
                $"Reject '{build}' before the countdown while preserving both saved inputs");
        }
        foreach (string? build in new[] { null, "", "invalid", "0.3", "0.03.1", "0.3.1.0", "0.2.1 ", "0.0.9" })
        {
            Reject(build, 0);
            Reject(build, 1);
        }
        foreach (var build in new[] { "0.1.0", "0.1.1", "0.1.9", "0.4.1" }) Reject(build, 0);
        Reject(future, 1);
        if (current < new Version(0, 4, 0)) Reject("0.4.0", 1);
        Reject(OperationReport.Version, 2);

        foreach (string scenario in new[] { "temperature", "curve", "paused", "off", "bios", "task", "future" })
        {
            var journal = Saved();
            var calls = new List<AmdCommand>();
            var device = AmdAdapter.Simulate(cpu, command => { calls.Add(command); return 1; });
            var selected = scenario == "temperature" ? thermal : curve;
            var prior = new SignInPlan(Guid.NewGuid(), scenario == "future" ? future :
                scenario == "temperature" ? "0.2.0" : "0.3.2", "A", selected, first.Boot, first.Logon, true, marker,
                ReleaseSeries: scenario == "future" ? 1 : 0);
            if (scenario != "off") journal.SetApproval(cpu, prior);
            if (scenario == "paused") journal.PauseReapply(cpu);
            marker = Guid.NewGuid().ToString("N");
            int prompts = 0;
            var services = new SignInServices(() => second, () => scenario != "task",
                () => new(scenario == "bios" ? "B" : "A", "test", "test"),
                (summary, _, unverified) =>
                {
                    prompts++;
                    Check(unverified && summary == SignInPlan.Describe(selected, false),
                        "Upgrade countdown identifies just the previously authorized setting");
                    return Task.FromResult(true);
                });
            var window = new MainWindow(new Preferences(), true, cpu, device,
                simulatedJournal: journal, simulatedSignIn: services);
            window.SignIn.IsChecked = true;
            window.RefreshAsync().GetAwaiter().GetResult();
            Check(calls.Count == 0 && prompts == 0 &&
                journal.ApprovedFor(cpu) == (scenario is "off" or "paused" or "future" ? null : prior),
                $"Opening controls after upgrade preserves only existing compatible consent ({scenario})");
            window.RunSignInAsync().GetAwaiter().GetResult();
            Check(journal.SavedFor(cpu) == saved, $"Both inputs survive upgrade ({scenario})");
            if (scenario is "temperature" or "curve")
            {
                AmdCommand[] expected = scenario == "temperature"
                    ? [new("MP1", 0x3F, 84), new("RSMU", 0x59, 84)] : [new("RSMU", 0x07, 0xFFFF8)];
                Check(prompts == 1 && calls.SequenceEqual(expected) &&
                    journal.ApprovedFor(cpu) == (prior with { Boot = second.Boot, Logon = second.Logon, Marker = marker }) &&
                    SignInPlan.Claim(journal, cpu, second, "A", true) == null,
                    $"A compatible approval retains its revision and can replay only {scenario} once");
            }
            else
                Check(prompts == 0 && calls.Count == 0 && journal.ApprovedFor(cpu) == null &&
                    journal.PausedFor(cpu) == (scenario == "paused" ? selected : null) &&
                    window.ReapplySwitch.IsChecked == false && window.ReapplyVoltage.IsChecked == (scenario == "paused"),
                    $"Upgrade cannot start an unauthorized reapply ({scenario})");
            window.Close();
        }
        return checks;
    }
}
