// Adapted for Mini from UXTU 555d9de, Scripts/Family.cs and AMD Backend/RyzenSmu.cs.
// Only the two CPU tuning operations are present. GPL-3.0, changes 2026-12-30.
using static UxtuMini.Core.Amd.AmdFamily;

namespace UxtuMini.Core.Amd;

internal enum AmdFamily
{
    Unknown, SummitRidge, PinnacleRidge, RavenRidge, Picasso, Pollock, Dali, FireFlight,
    Renoir, Lucienne, Matisse, VanGogh, Mendocino, Vermeer, Rembrandt, Cezanne_Barcelo,
    DragonRange, Raphael, PhoenixPoint, PhoenixPoint2, HawkPoint, HawkPoint2, FireRange,
    GraniteRidge, KrackanPoint, KrackanPoint2, StrixPoint, StrixHalo, Medusa1, OlympicRidge, Medusa2
}

internal readonly record struct Mailbox(string Name, uint Message, uint Response, uint Arguments);
internal readonly record struct Target(Mailbox Box, uint Code);
internal sealed record CommandRoute(Target First, Target? Alternate = null);

// An alternate is attempted ONLY in response to UNKNOWN_CMD. A second thermal
// route, on the other hand, is a required part of setting the same target.
internal sealed record AmdPlatform(AmdFamily Family, CommandRoute Thermal, CommandRoute? Secondary,
    CommandRoute? Curve, bool Desktop = false)
{
    internal static AmdFamily Identify(CpuIdentity cpu)
    {
        if (cpu.Vendor != "AuthenticAMD" || cpu.Stepping is < 0 or > 15 ||
            string.IsNullOrWhiteSpace(cpu.Name) || cpu.Name == cpu.Vendor)
            return Unknown;
        string brand = cpu.Name.ToUpperInvariant();
        if (brand.Contains("ENGINEERING SAMPLE") || brand.Contains("EPYC") || brand.Contains("THREADRIPPER"))
            return Unknown;
        bool hx = brand.Contains("HX", StringComparison.Ordinal);

        return (cpu.Family, cpu.Model) switch
        {
            (23, 1) => SummitRidge,
            (23, 8) => PinnacleRidge,
            (23, 17 or 18) => RavenRidge,
            (23, 24) => Picasso,
            (23, 32) => brand.Contains("15E") || brand.Contains("15CE") || brand.Contains("20E") ? Pollock : Dali,
            (23, 80) => FireFlight,
            (23, 96) => Renoir,
            (23, 104) => Lucienne,
            (23, 113) => Matisse,
            (23, 144 or 145) => VanGogh,
            (23, 160) => Mendocino,
            (25, 33) => Vermeer,
            (25, 63 or 68) => Rembrandt,
            (25, 80) => Cezanne_Barcelo,
            (25, 97) => hx ? DragonRange : Raphael,
            (25, 116) => PhoenixPoint,
            (25, 120) => PhoenixPoint2,
            (25, 117) => HawkPoint,
            (25, 124) => HawkPoint2,
            (26, 68) => hx ? FireRange : GraniteRidge,
            (26, 96) => KrackanPoint,
            (26, 104) => KrackanPoint2,
            (26, 32 or 36) => StrixPoint,
            (26, 112) => StrixHalo,
            (26, >= 128 and <= 135) => Medusa1,
            (26, >= 136 and <= 143) => OlympicRidge,
            (26, >= 224 and <= 227) => Medusa2,
            _ => Unknown
        };
    }

    private static readonly Mailbox Am4 = new("RSMU", 0x03B1051C, 0x03B10568, 0x03B10590);
    private static readonly Mailbox Apu = new("MP1", 0x03B10528, 0x03B10564, 0x03B10998);
    private static readonly Mailbox ApuR = new("RSMU", 0x03B10A20, 0x03B10A80, 0x03B10A88);
    private static readonly Mailbox Mobile = new("MP1", 0x03B10528, 0x03B10578, 0x03B10998);
    private static readonly Mailbox Strix = new("MP1", 0x03B10928, 0x03B10978, 0x03B10998);
    private static readonly Mailbox Am = new("MP1", 0x03B10530, 0x03B1057C, 0x03B109C4);
    private static readonly Mailbox AmR = new("RSMU", 0x03B10524, 0x03B10570, 0x03B10A40);
    private static readonly Mailbox Hsmp = new("HSMP", 0x03B10A8C, 0x03B10A90, 0x03B10A94);

    internal static AmdPlatform? Select(AmdFamily family) => family switch
    {
        SummitRidge or PinnacleRidge =>
            new(family, new(new(Am4, 0x68)), null, null, Desktop: true),
        // The pre-Renoir special case is ambiguous. Never try the graphics alias.
        RavenRidge or Picasso or Pollock or Dali or FireFlight =>
            new(family, new(new(Apu, 0x1F)), new(new(ApuR, 0x56)), null),
        Matisse or Vermeer =>
            new(family, new(new(Am, 0x3E), new(AmR, 0x56)), null,
                family == Vermeer ? new(new(Am, 0x36), new(AmR, 0x0B)) : null, Desktop: true),
        Renoir or Lucienne or Cezanne_Barcelo =>
            new(family, new(new(Apu, 0x19)), new(new(ApuR, 0x37)), new(new(Apu, 0x55))),
        VanGogh =>
            new(family, new(new(Mobile, 0x19)), new(new(ApuR, 0x37)), new(new(Mobile, 0x4C))),
        Mendocino or Rembrandt or PhoenixPoint or PhoenixPoint2 or HawkPoint or HawkPoint2 =>
            MobilePlatform(family, Mobile),
        StrixPoint or StrixHalo or KrackanPoint or KrackanPoint2 =>
            MobilePlatform(family, Strix),
        DragonRange or FireRange =>
            new(family, new(new(Am, 0x3F)), new(new(AmR, 0x59)), new(new(AmR, 0x07))),
        Raphael or GraniteRidge =>
            new(family, new(new(Am, 0x3F), new(AmR, 0x59)), null,
                new(new(AmR, 0x07), new(Am, 0x36)), Desktop: true),
        // HSMP maps both thermal commands to the very same destination.
        Medusa1 or Medusa2 or OlympicRidge =>
            new(family, new(new(Hsmp, 0x0C)), null, new(new(Hsmp, 0x08)), Desktop: family == OlympicRidge),
        _ => null
    };

    private static AmdPlatform MobilePlatform(AmdFamily family, Mailbox mp1) =>
        new(family, new(new(mp1, 0x19)), new(new(mp1, 0x63), new(ApuR, 0x37)),
            new(new(mp1, 0x4C), new(ApuR, 0x5D)));

    internal uint EncodeCurve(int steps) =>
        unchecked((uint)steps) & (Curve?.First.Box == Hsmp ? 0xFFFFu : 0xFFFFFu);
}
