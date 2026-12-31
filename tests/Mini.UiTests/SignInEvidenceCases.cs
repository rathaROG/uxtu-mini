using System;
using System.Collections.Generic;
using System.IO;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Platform;
using Signal = UxtuMini.Platform.SignInEvidence.Signal;

internal static class SignInEvidenceCases
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            count++;
        }

        // Synthetic System events only, in reverse record order as returned by the reader.
        const string good = """
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <EventData>
                <Data Name="LastBootGood">true</Data>
                <Data Name="LastShutdownGood">true</Data>
                <Data Name="LastBootId">77</Data>
              </EventData>
            </Event>
            """;
        var then = new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc);
        Signal first = new(10, 12, then);
        Signal oldStatus = new(11, 20, then, good);
        Signal end = new(70, 13, then.AddHours(1));
        Signal second = new(80, 12, then.AddHours(2));
        Signal status = new(81, 20, second.CreatedUtc, good);
        Signal[] clean = [status, second, end, oldStatus, first];
        static SignInEvidence? Read(params Signal[] records) => SignInEvidence.Evaluate(records, 123);

        var initial = Read(oldStatus, first);
        Check(initial is { Clean: false, PreviousBoot: null }, "First known boot has no prior history");
        var reboot = Read(clean);
        Check(reboot is { Clean: true } && reboot.PreviousBoot == initial!.Boot &&
              reboot.Boot != initial.Boot, "Clean reboot preserves the immediately preceding identity");
        Check(reboot == Read(clean), "Restarting Mini preserves sign-in identity");
        Check(reboot!.Logon != initial!.Logon, "A new boot scopes a reused authentication LUID");
        Check(SignInEvidence.Evaluate(clean, 124) is { } nextLogon && nextLogon.Boot == reboot.Boot &&
              nextLogon.Logon != reboot.Logon, "New Windows logon on the same boot");
        Check(Read(second, status with { Record = 79 }, end, first) == reboot,
            "Boot status can arrive on either side of the OS start");
        Check(Read(status, second with { CreatedUtc = then.AddDays(-1) }, end, first)?.Clean == true,
            "Clock corrections do not redefine event order");
        Check(Read(status, second, end, first with { CreatedUtc = then.AddDays(-1) })?.PreviousBoot
            != initial.Boot, "Reused record numbers alone cannot match saved approval");
        Signal thirdStatus = status with { Record = 150 };
        Signal thirdStart = second with { Record = 140 };
        Signal secondEnd = end with { Record = 135 };
        var third = Read(thirdStatus, thirdStart, secondEnd, status, second, end, first);
        Check(third is { Clean: true } && third.PreviousBoot == reboot.Boot &&
            third.PreviousBoot != initial.Boot, "A skipped boot cannot be bypassed");
        Check(third!.CleanEndOf(initial.Boot) == true && third.CleanEndOf(reboot.Boot) == true &&
            third.CleanEndOf(third.Boot) == null && third.CleanEndOf("unknown") == null,
            "Each completed boot has its own verdict, excluding current and unknown sessions");
        string bad = good.Replace("LastShutdownGood\">true", "LastShutdownGood\">false");
        var skipped = Read(thirdStatus, thirdStart, secondEnd, status with { StatusXml = bad },
            second, oldStatus, first);
        Check(skipped is { Clean: true } && skipped.PreviousBoot == reboot.Boot &&
            skipped.CleanEndOf(initial.Boot) == false && skipped.CleanEndOf(reboot.Boot) == true,
            "A later clean shutdown cannot clear an earlier failure");
        var unrelated = Read(thirdStart, thirdStatus with { Record = 139, StatusXml = bad }, status,
            second, end, oldStatus, first);
        Check(unrelated is { Clean: false } && unrelated.PreviousBoot == reboot.Boot &&
            unrelated.CleanEndOf(initial.Boot) == true && unrelated.CleanEndOf(reboot.Boot) == false,
            "An unrelated later crash cannot taint an earlier clean session");

        foreach (var evidence in new[] { skipped!, unrelated!, third })
        {
            var marker = Guid.NewGuid().ToString("N");
            var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H");
            var journal = new SessionJournal(null, () => marker, () => "tester") { Evidence = () => initial };
            journal.Begin(cpu, new(Core: -80));
            journal.Complete(false, [new("Core", Outcome.Verified, "ok", VoltageDomain.Core)]);
            marker = Guid.NewGuid().ToString("N");
            Check(journal.BlockReason() == null, "Reopen after two boots");
            journal.CheckShutdown(cpu, () => evidence);
            Check(journal.VoltageNeedsReview(cpu) == (evidence == skipped) && journal.LastFor(cpu) == null,
                "The voltage verdict follows its actual boot through a skipped Windows session");
        }
        Check(Read(thirdStatus, thirdStart, secondEnd, second, status with { Record = 79 },
            end, oldStatus, first)?.CleanEndOf(initial.Boot) == true,
            "Historical startup status may precede the OS start");
        Check(Read(thirdStatus, thirdStart, secondEnd, second, end, oldStatus, first)?.CleanEndOf(initial.Boot) == null,
            "Cannot borrow a good status from either neighboring boot");
        Check(Read(thirdStatus, thirdStart, secondEnd, status with { StatusXml = "<broken" },
            second, end, first)?.CleanEndOf(initial.Boot) == null, "Malformed historical status is inconclusive");
        Check(Read(thirdStatus, thirdStart, secondEnd, status, second, oldStatus, first)?.CleanEndOf(initial.Boot) == null,
            "A missing historical shutdown is inconclusive");
        Check(Read(thirdStatus, thirdStart, secondEnd, status, second, end, first with { CreatedUtc = then.AddTicks(1) })
            ?.CleanEndOf(initial.Boot) == null, "Cannot match a reused older record number");
        foreach (var boundary in new[] { new Signal(75, 104, then), end with { Record = 80 },
            second with { Record = 75, CreatedUtc = null } })
        {
            var limited = Read(thirdStatus, thirdStart, secondEnd, status, second, boundary, end, first);
            Check(limited is { Clean: true } && limited.CleanEndOf(reboot.Boot) == true &&
                limited.CleanEndOf(initial.Boot) == null, "A damaged or cleared log bounds the available history");
        }
        var truncated = Read(thirdStatus, thirdStart, secondEnd, status, second, end);
        Check(truncated is { Clean: true } && truncated.CleanEndOf(initial.Boot) == null,
            "A historical shutdown cannot be matched without its startup");
        var bounded = new Signal[66];
        for (int i = 0; i < bounded.Length; i += 3)
        {
            bounded[i] = status with { Record = 74 - i };
            bounded[i + 1] = first with { Record = 73 - i };
            bounded[i + 2] = end with { Record = 72 - i };
        }
        var window = Read(bounded);
        Check(window is { Clean: true } && window.CleanEndOf(Read(bounded[61])!.Boot) == true &&
            window.CleanEndOf(initial.Boot) == null, "A startup outside the bounded history is not reachable");

        foreach (int id in new[] { 41, 6008, 1001 })
        {
            var failure = new Signal(90, id, then);
            var olderCrash = Read(thirdStatus, thirdStart, secondEnd, failure, status, second, oldStatus, first);
            Check(olderCrash is { Clean: true } && olderCrash.CleanEndOf(initial.Boot) == false,
                $"Crash signal {id} remains visible across a skipped session");
            var laterCrash = Read(failure with { Record = 160 }, thirdStatus, thirdStart, status, second, end, first);
            Check(laterCrash is { Clean: false } && laterCrash.CleanEndOf(initial.Boot) == true &&
                laterCrash.CleanEndOf(reboot.Boot) == false, $"Crash signal {id} stays with its own session");
            Check(Read(failure, status, second, end, first)?.Clean == false,
                $"Crash signal {id} overrides a nominally successful shutdown");
            Check(Read(status, second, failure with { Record = 75 }, end, first)?.Clean == false,
                $"Early crash signal {id} overrides a nominally successful shutdown");
        }
        foreach (string? xml in new[]
        {
            null, "<broken", "<Event/>", good.Replace("LastBootGood", "Other"),
            good.Replace("LastShutdownGood", "Other"), good.Replace("LastBootGood", "LastShutdownGood"),
            good.Replace("LastShutdownGood\">true", "LastShutdownGood\">false"),
            good.Replace("LastBootGood\">true", "LastBootGood\">false"),
            good.Replace("</EventData>", "<Data Name=\"LastBootGood\">true</Data></EventData>"),
            good.Replace("Good\">true", "Good\">maybe")
        })
            Check(Read(status with { StatusXml = xml }, second, end, first)?.Clean == false,
                "Invalid or incomplete Kernel-Boot status");
        Check(Read(second, end, oldStatus, first)?.Clean == false, "Cannot borrow a prior boot's status");
        Check(Read(status, second, first)?.Clean == false, "Missing shutdown");
        Check(Read(status, second, end)?.Clean == false, "Missing previous boot");
        Check(Read(status, second, end, end with { Record = 69 }, first)?.Clean == false,
            "Ambiguous shutdown history");
        Check(Read(status, second, status with { Record = 79 }, end, first)?.Clean == false,
            "Ambiguous startup history");
        Check(Read(status, second, new Signal(75, 104, then), end, first) == null, "Cleared log");
        Check(Read(end, first) == null, "Already shutting down");
        Check(Read(second, second) == null, "Duplicate record numbers");
        Check(Read(second, status, end, first) == null, "Out-of-order records");
        Check(Read(second with { Record = 0 }) == null, "Missing record identity");
        Check(Read(second with { CreatedUtc = null }) == null, "Missing creation time");
        Check(Read(status) == null && Read() == null, "No current OS startup identity");
        Check(SignInEvidence.Evaluate(clean, 0) == null, "Missing logon identity");

        // Use injected providers only. Failures must be actionable without exposing
        // user names, event contents or paths from the underlying exception.
        static bool Reported(string text) => SignInEvidence.LastReadFailure is { } message &&
            message.Contains(text, StringComparison.OrdinalIgnoreCase) && !message.Contains("private");
        static SignInEvidence? Inspect(params Signal[] records) => SignInEvidence.ReadFrom(() => 123, () => records);
        bool queried = false;
        Check(SignInEvidence.ReadFrom(() => 0, () => { queried = true; return clean; }) == null &&
            !queried && Reported("sign-in ID"), "No log query without a usable sign-in ID");
        Check(SignInEvidence.ReadFrom(() => throw new InvalidOperationException("private"), () => clean) == null &&
            Reported("current sign-in"), "Sign-in lookup failures are distinct from System log failures");
        Check(SignInEvidence.ReadFrom(() => 123, () => throw new TypeInitializationException("private",
            new FileNotFoundException("private", @"C:\private\System.Diagnostics.EventLog.dll"))) == null &&
            Reported(".NET Desktop Runtime"), "Missing EventLog assembly is diagnosed inside the guard");
        Check(SignInEvidence.ReadFrom(() => 123, () => throw new UnauthorizedAccessException("private")) == null &&
            Reported("denied"), "Event log access denial is reported without the exception message");
        var services = new SignInServices(() => null, () => false, () => new("A", "test", "test"),
            (_, _, _) => throw new InvalidOperationException("Unexpected countdown"));
        var details = new MainWindow(new Preferences(), false, new CpuIdentity("GenuineIntel", 6, 158, 10, "Test"),
            new MonitorOnly("test"), simulatedSignIn: services);
        try
        {
            details.Navigate("Settings");
            Check(details.DeviceInfo.Text.Contains("denied") && !details.DeviceInfo.Text.Contains("private"),
                "Device details explains a failed sign-in check without exposing event contents");
            Inspect(clean);
            details.Navigate("Settings");
            Check(!details.DeviceInfo.Text.Contains("denied"), "Device details clears the last failure on recovery");
        }
        finally { details.Close(); }

        IEnumerable<Signal> Partial()
        {
            foreach (var record in clean) yield return record;
            throw new IOException("private");
        }
        Check(SignInEvidence.ReadFrom(() => 123, Partial) == null && Reported("System log (0x"),
            "An interrupted read cannot authorize tuning from a partial response");
        Check(Inspect() == null && Reported("no usable startup"), "Empty history is diagnosed");
        Check(Inspect(status, second, new Signal(75, 104, then), end, first) == null && Reported("cleared"),
            "A cleared log cannot authorize tuning");
        Check(Inspect(oldStatus, first) == initial && Reported("no previous"),
            "A single startup still identifies the current boot");
        Check(Inspect(status with { StatusXml = "<private" }, second, end, first) is { Clean: false } &&
            Reported("malformed"), "Malformed event data is diagnosed without copying its contents");
        Check(Inspect(status with { StatusXml = bad }, second, end, first) is { Clean: false } &&
            SignInEvidence.LastReadFailure == null, "Evidence of a crash is a successful history read");
        Check(Inspect(status, second, first) is { Clean: false } && Reported("shutdown"),
            "The previous shutdown must be present");
        Check(Inspect(clean) == reboot && SignInEvidence.LastReadFailure == null,
            "The next successful history read clears a stale diagnostic");
        return count;
    }
}
