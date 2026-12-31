// Based on UXTU 555d9de, IntelTuningCommands.cs and Intel_Management.cs.
// Modified 2026-12-30 for Mini's explicit per-operation allowlist.
namespace UxtuMini.Core.Intel;

public static class IntelModels
{
    // Flat offsets do not require V/F support. Only offer them on family 6 models
    // identified by the upstream backend, including its legacy Haswell/Broadwell set.
    public static bool SupportsFlatOffsets(int model) =>
        model is 0x3C or 0x3D or 0x3F or 0x45 or 0x46 or 0x47 or 0x4E or 0x4F or 0x56 or 0x5E or
            0x8C or 0x8D or 0x8E or 0x97 or 0x9A or 0x9E or 0xA5 or 0xA6 or 0xA7 or 0xAA or
            0xAC or 0xB7 or 0xBA or 0xBF or 0xC5 or 0xC6;

    public static bool SupportsCurve(int model) =>
        model is 0xA5 or 0xA6 or 0xA7 or 0x8C or 0x8D or 0x97 or 0x9A or 0xB7 or 0xBA or 0xBF;

    // Thermal support is independent of both OC mailbox commands and V/F points.
    // Sources and the conservative width rule are in docs/hardware.md.
    internal static string? ThermalOnlyFamily(int model) => model switch
    {
        0x66 => "Cannon Lake",
        0x7D or 0x7E => "Ice Lake",
        0x8A => "Lakefield",
        0x96 => "Elkhart Lake",
        0x9C => "Jasper Lake",
        0xB5 => "Arrow Lake U",
        0xBD => "Lunar Lake",
        0xBE => "Alder Lake-N / Twin Lake",
        0xCC => "Panther Lake",
        0xD5 => "Wildcat Lake",
        _ => null
    };

    public static bool SupportsTccOffset(int model) => TccMask(model) != 0;

    internal static ulong TccMask(int model) => model switch
    {
        0xAA or 0xAC or 0xC5 or 0xC6 => 0x7FUL << 24,
        0x3D or 0x47 or 0x4E or 0x5E or 0x8C or 0x8D or 0x8E or 0x97 or 0x9A or 0x9E or
        0xA5 or 0xA6 or 0xA7 or 0xB7 or 0xBA or 0xBF => 0x3FUL << 24,
        _ when ThermalOnlyFamily(model) != null => 0x3FUL << 24,
        _ => 0
    };

    // Product datasheets use [29:24], the inherited SDM layout uses [30:24].
    // Only the overlapping encodings are unambiguous. Never clear bit 30 to force one.
    internal static bool AmbiguousOffset(int model, ulong raw) =>
        model is 0xB5 or 0xBD or 0xCC or 0xD5 && (raw & (1UL << 30)) != 0;
}
