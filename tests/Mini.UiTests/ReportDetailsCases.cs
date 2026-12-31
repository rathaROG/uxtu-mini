using UxtuMini.Core;
using UxtuMini.Platform;

internal static class ReportDetailsCases
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            checks++;
        }

        var report = new OperationReport(new DateTimeOffset(2026, 12, 31, 12, 30, 0, TimeSpan.Zero),
            new("GenuineIntel", 6, 158, 10, "Intel Core i7-8750H"), "Coffee Lake",
            new("E16Q4IMS.118", "10.0.26100.1234", "2.2.0.0"), "PawnIO is available",
            new(85, -20, -20), [
                new("Temperature", Outcome.Verified, "85 °C"),
                new("Core", Outcome.Failed, "Read back 0 mV.", VoltageDomain.Core)
                    { IntelOffset = new(0x1234, 0xFD801234, 0x1234) },
                new("Cache", Outcome.Skipped, "Stopped.", VoltageDomain.Cache)
            ]) { AtSignIn = true };
        string details = report.FormatRequestDetails();
        Check(details.StartsWith("Last request") && details.Contains($"UXTU Mini {report.Build}") &&
            details.Contains("2026-12-31 12:30:00 UTC") && details.Contains("Windows 10.0.26100.1234") &&
            details.Contains(report.Platform) && details.Contains(report.Driver), "Keep request-time system information");
        Check(!details.Contains(report.Cpu.Name) && !details.Contains(report.SystemInfo.Bios) &&
            !details.Contains(report.SystemInfo.PawnIO) && !details.EndsWith('\n'),
            "The Settings block omits repeated device information and trailing line breaks");
        Check(details.Contains("Apply at sign-in") && details.Contains("Target 85 °C") &&
            details.Contains("Core -20 mV") && details.Contains("Cache -20 mV") &&
            details.Contains("Core · Failed · Read back 0 mV.") && details.Contains("Cache · Skipped") &&
            details.Contains("before 0x00001234 · requested 0xFD801234 · read back 0x00001234"),
            "Keep selected controls, Intel readback and skipped operations");
        const string trace = "payload 0xFFFF8 · RSMU 0x07 · status 0x01 · 1.0 ms";
        var amd = report with
        {
            Cpu = new("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX"), Platform = "FireRange",
            AtSignIn = false, Request = new(Core: -8),
            Results = [new("All-core curve", Outcome.Accepted, trace, VoltageDomain.Core) { Message = "Accepted" }]
        };
        details = amd.FormatRequestDetails();
        Check(details.Contains("Core -8 steps") && details.Contains("Accepted (unverified) · " + trace) &&
            !details.Contains("Apply at sign-in") && !details.Contains("mailbox"),
            "AMD results keep the raw firmware trace and identify unverified acceptance");
        var restore = report with { Request = null, AtSignIn = false, Results = [new("CPU", Outcome.NotSent, "Busy")] };
        details = restore.FormatRequestDetails();
        Check(details.Contains("Restore previous") && details.Contains("Busy"),
            "Keep the reason a restore was refused");
        return checks;
    }
}
