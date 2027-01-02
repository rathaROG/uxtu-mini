using System.IO;
using UxtuMini.Core;
using UxtuMini.Platform;

internal static class PlatformCases
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            count++;
        }

        // All process, registry and shell interactions are simulated here.
        Check(!typeof(SignInIdentity).Assembly.GetReferencedAssemblies()
            .Any(assembly => assembly.Name == "System.Diagnostics.EventLog"),
            "The app must be able to apply sign-in settings without Windows event logs");
        var intel = new CpuIdentity("GenuineIntel", 6, 189, 1, "Intel Core Ultra 7 258V");
        var amd = new CpuIdentity("AuthenticAMD", 26, 68, 0, "AMD Ryzen 9 9955HX");
        string[] intelOnly = ["XtuService", "PerfTune", "XTU", "ThrottleStop"];
        string[] amdOnly = ["AMD Ryzen Master", "RyzenMaster", "AMDRyzenMaster"];
        string[] shared = ["GHelper", "HandheldCompanion", "Universal x86 Tuning Utility", "Universal X86 Tuning Utility CLI"];
        foreach (var cpu in new[] { intel, amd })
        {
            foreach (var name in shared.Concat(cpu == intel ? intelOnly : amdOnly))
            {
                string? reason = SystemInfo.Conflict(cpu, candidate => candidate == name);
                Check(reason?.Contains(name + ".exe", StringComparison.OrdinalIgnoreCase) == true,
                    $"Missing CPU tuning conflict for {name} on {cpu.Vendor}");
            }
            Check(SystemInfo.Conflict(cpu, name => (cpu == intel ? amdOnly : intelOnly).Contains(name)) is null,
                $"Tuners for the other CPU vendor cannot block {cpu.Vendor}");
        }
        Check(SystemInfo.Conflict(intel, name => name == "UXTU Mini") is null, "Mini must not block itself");
        Check(SystemInfo.Conflict(intel, _ => throw new UnauthorizedAccessException()) != null,
            "An inaccessible process list must block tuning");
        Check(SystemInfo.Conflict(intel, name => name == "XtuService")?.Contains("background") == true,
            "Explain why tuning can be blocked even with XTU closed");

        string status = SystemInfo.FormatSecurityStatus(2, [1]);
        Check(status.Contains("security on") && status.Contains("Memory integrity off") &&
            status.EndsWith("Credential Guard"), "VBS can run with memory integrity off");
        Check(SystemInfo.FormatSecurityStatus(2, [0, 1, 2, 1]).EndsWith("Credential Guard, Memory integrity"),
            "List each active VBS service once");
        Check(SystemInfo.FormatSecurityStatus(2, [0]).EndsWith("none reported") &&
            SystemInfo.FormatSecurityStatus(2, []).EndsWith("none reported"),
            "VBS can be active without a reported service");
        Check(SystemInfo.FormatSecurityStatus(2, null).EndsWith("unavailable") &&
            SystemInfo.FormatSecurityStatus(null, null).Contains("Memory integrity unknown"),
            "Missing service information must not be reported as off");
        Check(SystemInfo.FormatSecurityStatus(1, [0]).Contains("configured but inactive") &&
            SystemInfo.FormatSecurityStatus(0, [0]).Contains("security off") &&
            SystemInfo.FormatSecurityStatus(99, [0]).Contains("security unknown"),
            "Distinguish inactive, disabled and unknown VBS");
        Check(SystemInfo.FormatSecurityStatus(2, [6, 81]).EndsWith("(audit), Unknown service (81)"),
            "Preserve unknown service identifiers and distinguish audit mode");

        var build = new Version(10, 0, 19045);
        var report = PlatformDiagnostics.Read(build, (path, name) => name switch
        {
            "BIOSVersion" => "  G614FM.308  ",
            "UBR" => 1234,
            "DisplayVersion" when path == PawnStatus.UninstallPath => "2.1.0",
            _ => null
        });
        Check(report == new PlatformDiagnostics("G614FM.308", "10.0.19045.1234", "2.1.0"),
            "Collect only the BIOS, OS build and installed PawnIO package version");
        Check(PlatformDiagnostics.Read(build, (_, _) => throw new IOException()) ==
            new PlatformDiagnostics("unknown", "10.0.19045", "unknown"), "Registry unavailable");
        Check(PlatformDiagnostics.Read(build, (_, name) => name switch
            {
                "BIOSVersion" => "first\nsecond",
                "DisplayVersion" => "version unknown",
                "UBR" => -1,
                _ => null
            }) == new PlatformDiagnostics("unknown", "10.0.19045", "unknown"),
            "Malformed diagnostic metadata");
        Check(PlatformDiagnostics.Read(build, (_, name) => name == "BIOSVersion" ? "Default string" : null)
            .Bios == "unknown", "Firmware placeholder");

        string? handedOff = null;
        Check(PawnStatus.OpenHomepage(url => { handedOff = url; return true; }) == null &&
            handedOff == "https://pawnio.eu/", "Only the fixed PawnIO link is passed to the shell");
        Check(PawnStatus.OpenHomepage(_ => false) == "Open https://pawnio.eu/ in your browser.",
            "No eligible Explorer desktop");
        Check(PawnStatus.OpenHomepage(_ => throw new UnauthorizedAccessException()) ==
            "Open https://pawnio.eu/ in your browser.", "No elevated browser fallback");
        return count;
    }
}
