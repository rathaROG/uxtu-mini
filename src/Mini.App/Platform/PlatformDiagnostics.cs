using Microsoft.Win32;
using System;
using System.Linq;

namespace UxtuMini.Platform;

// Sign-in approval also checks the BIOS version. PawnIO package version and device access are separate.
internal sealed record PlatformDiagnostics(string Bios, string Windows, string PawnIO)
{
    private const string Unknown = "unknown";
    private const string BiosPath = @"HARDWARE\DESCRIPTION\System\BIOS";
    private const string WindowsPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    internal static PlatformDiagnostics Read() => Read(Environment.OSVersion.Version, (path, name) =>
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
    });

    internal static PlatformDiagnostics Read(Version windows, Func<string, string, object?> getValue)
    {
        object? Optional(string path, string name)
        {
            try { return getValue(path, name); }
            catch (Exception) { return null; }
        }

        string? bios = (Optional(BiosPath, "BIOSVersion") as string)?.Trim();
        if (string.IsNullOrEmpty(bios) || bios.Length > 96 || bios.Any(char.IsControl) ||
            bios.Equals("To be filled by O.E.M.", StringComparison.OrdinalIgnoreCase) ||
            bios.Equals("Default string", StringComparison.OrdinalIgnoreCase))
            bios = Unknown;

        string os = windows.Build >= 0 ? windows.ToString(3) : Unknown;
        if (os != Unknown && Optional(WindowsPath, "UBR") is int revision && revision >= 0)
            os += "." + revision;

        // DisplayVersion describes the installed package, which may differ from
        // the loaded driver after an upgrade. DriverState reports access separately.
        var installed = Optional(PawnStatus.UninstallPath, "DisplayVersion") as string;
        string pawn = Version.TryParse(installed, out var version) ? version.ToString() : Unknown;
        return new(bios, os, pawn);
    }
}
