using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading;
using UxtuMini.Core;
using UxtuMini.Core.Amd;
using UxtuMini.Core.Intel;

namespace UxtuMini.Platform;

internal static class SystemInfo
{
    internal static string SecurityStatus() => Query(@"root\Microsoft\Windows\DeviceGuard",
        "SELECT VirtualizationBasedSecurityStatus, SecurityServicesRunning FROM Win32_DeviceGuard",
        item => FormatSecurityStatus(item["VirtualizationBasedSecurityStatus"] as uint?,
            item["SecurityServicesRunning"] as uint[])) ?? "Windows security status unavailable";

    internal static string FormatSecurityStatus(uint? status, uint[]? services)
    {
        var vbs = status switch { 0 => "off", 1 => "configured but inactive", 2 => "on", _ => "unknown" };
        var memory = services == null ? "unknown" : services.Contains(2u) ? "on" : "off";
        var summary = $"Virtualization-based security {vbs}  ·  Memory integrity {memory}";
        if (status != 2) return summary;

        // Win32_DeviceGuard reports running services separately from the VBS state.
        var names = services?.Where(id => id != 0).Distinct().Select(id => id switch
        {
            1 => "Credential Guard",
            2 => "Memory integrity",
            3 => "System Guard Secure Launch",
            4 => "SMM firmware measurement",
            5 => "Kernel-mode hardware-enforced stack protection",
            6 => "Kernel-mode hardware-enforced stack protection (audit)",
            7 => "Hypervisor-enforced paging translation",
            _ => $"Unknown service ({id})"
        }).ToArray();
        var running = names == null ? "unavailable" : names.Length == 0 ? "none reported" : string.Join(", ", names);
        return $"{summary}\nRunning VBS services  ·  {running}";
    }

    private static string? Query(string scope, string query, Func<ManagementBaseObject,string?> parse)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, query);
            searcher.Options.Timeout = TimeSpan.FromSeconds(4);
            using var result = searcher.Get();
            foreach (ManagementBaseObject item in result)
                using (item) return parse(item);
        }
        catch (Exception) { /* Optional security status. */ }
        return null;
    }

    internal static bool ProtectedLocation()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        if (!directory.FullName.StartsWith(programFiles + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return false;
        while (directory is not null && !directory.FullName.Equals(programFiles, StringComparison.OrdinalIgnoreCase))
        {
            if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            directory = directory.Parent;
        }
        return directory != null;
    }

    internal static ICpuAdapter Create(CpuIdentity id)
    {
        if (!ProtectedLocation())
            return new MonitorOnly("Run the included installer to enable CPU tuning.");
        return id.Vendor switch
        {
            "AuthenticAMD" => new AmdAdapter(id),
            "GenuineIntel" => new IntelAdapter(id),
            _ => new MonitorOnly("Unrecognized CPU vendor. Monitoring only.")
        };
    }

    internal static PlatformDiagnostics Diagnostics() => PlatformDiagnostics.Read();

    public static string? Conflict(CpuIdentity cpu) => Conflict(cpu, name =>
    {
        var matches = Process.GetProcessesByName(name);
        foreach (var process in matches) process.Dispose();
        return matches.Length != 0;
    });

    private static readonly (string Name, string? Vendor)[] Tuners =
    [
        ("Universal x86 Tuning Utility", null), ("Universal X86 Tuning Utility CLI", null),
        ("ThrottleStop", "GenuineIntel"), ("XTU", "GenuineIntel"), ("PerfTune", "GenuineIntel"),
        ("XtuService", "GenuineIntel"), ("AMD Ryzen Master", "AuthenticAMD"),
        ("RyzenMaster", "AuthenticAMD"), ("AMDRyzenMaster", "AuthenticAMD"),
        ("GHelper", null), ("HandheldCompanion", null)
    ];

    internal static string? Conflict(CpuIdentity cpu, Func<string, bool> isRunning)
    {
        try
        {
            foreach (var (name, vendor) in Tuners)
            {
                if (vendor != null && cpu.Vendor != vendor) continue;
                if (!isRunning(name)) continue;
                return name switch
                {
                    "XtuService" => "Intel XTU is active in the background (XtuService.exe). Check again when the service has stopped.",
                    "PerfTune" or "XTU" => $"Close Intel XTU ({name}.exe), then check again.",
                    _ => $"Close {name}.exe, then check again before tuning."
                };
            }
            return null;
        }
        catch (Exception)
        {
            // An incomplete process check cannot clear the write interlock.
            return "Could not check for competing CPU tuners. Close other tuning tools and check again.";
        }
    }

    public static T Exclusive<T>(Func<T> work)
    {
        using var mutex = new Mutex(false, @"Global\UxtuMini.CpuWriter.v1");
        bool acquired;
        try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(2)); }
        catch (AbandonedMutexException) { acquired = true; }
        if (!acquired) throw new HardwareBusyException("Another Mini session is tuning the CPU.");
        try { return work(); }
        finally { mutex.ReleaseMutex(); }
    }
}
