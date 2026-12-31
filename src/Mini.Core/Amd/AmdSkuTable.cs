using System.Collections.Frozen;
using static UxtuMini.Core.Amd.AmdFamily;

namespace UxtuMini.Core.Amd;

// AMD Processor Specifications, "Max. Operating Temperature (Tjmax)".
// Family and the complete SKU must both match. A second family allows an
// explicit die/refresh variant with the same route, never an unknown processor.
// Source and mapping notes: docs/hardware.md.
internal static class AmdSkuTable
{
    internal readonly record struct Entry(int Celsius, AmdFamily Family, AmdFamily Alternate = Unknown)
    {
        internal bool Matches(AmdFamily family) => family != Unknown && (family == Family || family == Alternate);
    }

    internal static readonly FrozenDictionary<string, Entry> Entries = Build();

    private static FrozenDictionary<string, Entry> Build()
    {
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        void Add(Entry entry, params ReadOnlySpan<string> names)
        {
            foreach (string name in names) entries.Add(name, entry);
        }

        Add(new(105, Cezanne_Barcelo), "3 5400U", "3 PRO 5450U", "5 5500H", "5 5560U", "5 5600H",
            "5 5600HS", "5 5600U", "5 PRO 5650U", "7 5800H", "7 5800HS", "7 5800U", "7 PRO 5850U",
            "9 5900HS", "9 5900HX", "9 5980HS", "9 5980HX");
        Add(new(90, Cezanne_Barcelo), "5 5500");
        Add(new(95, Cezanne_Barcelo), "3 5125C", "3 5300G", "3 5300GE", "3 5305G", "3 5305GE",
            "3 5425C", "3 5425U", "3 7330U", "3 PRO 5350G", "3 PRO 5350GE", "3 PRO 5355G", "3 PRO 5355GE",
            "3 PRO 5475U", "3 PRO 7330U", "5 5500GT", "5 5600G", "5 5600GE", "5 5600GT", "5 5605G",
            "5 5605GE", "5 5625C", "5 5625U", "5 7430U", "5 7530U", "5 PRO 5650G", "5 PRO 5650GE",
            "5 PRO 5655G", "5 PRO 5655GE", "5 PRO 5675U", "5 PRO 7530U", "7 5700", "7 5700G", "7 5700GE",
            "7 5705G", "7 5705GE", "7 5825C", "7 5825U", "7 7730U", "7 PRO 5750G", "7 PRO 5750GE",
            "7 PRO 5755G", "7 PRO 5755GE", "7 PRO 5875U", "7 PRO 7730U");

        Add(new(95, Dali), "3 3250U");

        Add(new(100, DragonRange), "5 7645HX", "7 7745HX", "7 7840HX", "7 8745HX", "7 8840HX",
            "9 7845HX", "9 7940HX", "9 7945HX", "9 8940HX", "9 8945HX");
        Add(new(89, DragonRange), "9 7945HX3D");

        Add(new(100, FireRange), "9 9850HX", "9 9955HX", "9 9955HX3D");

        Add(new(95, GraniteRidge), "5 9500F", "5 9600", "5 9600X", "5 PRO 9645", "5 PRO 9655",
            "7 9700F", "7 9700X", "7 9800X3D", "7 9850X3D", "7 PRO 9755", "7 PRO 9755X3D", "9 9900X",
            "9 9900X3D", "9 9950X", "9 9950X3D", "9 9950X3D2", "9 PRO 9745", "9 PRO 9945", "9 PRO 9955",
            "9 PRO 9965", "9 PRO 9965X3D");

        Add(new(100, HawkPoint, HawkPoint2), "5 126", "5 224", "5 225", "5 PRO 224", "5 PRO 225", "7 156",
            "7 217", "7 249", "7 253", "7 PRO 217", "7 PRO 249", "7 PRO 253");

        Add(new(100, HawkPoint2, PhoenixPoint), "7 7445HS");
        Add(new(100, HawkPoint2), "3 205", "3 210", "3 8440U", "3 PRO 205", "3 PRO 210", "5 216",
            "5 220", "5 8540U", "5 PRO 215", "5 PRO 216", "5 PRO 220", "5 PRO 8540U");

        Add(new(100, HawkPoint), "5 230", "5 240", "5 8640HS", "5 8640U", "5 8645HS", "5 PRO 230",
            "5 PRO 8640HS", "5 PRO 8640U", "5 PRO 8645HS", "7 250", "7 260", "7 8745HS", "7 8840HS",
            "7 8840U", "7 8845HS", "7 PRO 250", "7 PRO 8840HS", "7 PRO 8840U", "7 PRO 8845HS", "9 270",
            "9 8945HS", "9 PRO 8945HS");

        Add(new(100, KrackanPoint, KrackanPoint2), "5 439", "7 449", "AI 7 449");

        Add(new(100, KrackanPoint2), "AI 5 330", "AI 5 430", "AI 5 435", "AI 5 PRO 435",
            "AI 7 345", "AI 7 445");
        Add(new(95, KrackanPoint2), "AI 5 435G", "AI 5 435GE", "AI 5 PRO 435G", "AI 5 PRO 435GE");

        Add(new(100, KrackanPoint), "AI 5 340", "AI 5 PRO 340", "AI 5 PRO 440", "AI 7 350",
            "AI 7 450", "AI 7 PRO 350", "AI 7 PRO 450");
        Add(new(95, KrackanPoint), "AI 5 440G", "AI 5 440GE", "AI 5 PRO 440G", "AI 5 PRO 440GE",
            "AI 7 450G", "AI 7 450GE", "AI 7 PRO 450G", "AI 7 PRO 450GE");

        Add(new(105, Lucienne), "3 5300U", "5 5500U", "7 5700U");

        Add(new(95, Matisse), "5 3500", "5 3600", "5 3600X", "5 3600XT", "5 PRO 3600", "7 3700X",
            "7 3800X", "7 3800XT", "7 PRO 3700", "9 3900", "9 3900X", "9 3900XT", "9 3950X", "9 PRO 3900");

        Add(new(95, PhoenixPoint, HawkPoint), "5 8395F", "5 8400F", "5 8595G", "5 8600G", "5 8605G",
            "5 PRO 8595G", "5 PRO 8600G",
            "5 PRO 8600GE", "5 PRO 8605G", "5 PRO 8605GE", "7 8695F", "7 8695G", "7 8700F", "7 8700G",
            "7 8705G", "7 PRO 8695G", "7 PRO 8695GE", "7 PRO 8700G", "7 PRO 8700GE", "7 PRO 8705G",
            "7 PRO 8705GE");
        Add(new(100, PhoenixPoint, PhoenixPoint2), "5 7540U", "5 PRO 7540U");

        Add(new(95, PhoenixPoint2, HawkPoint2), "3 8295GE", "3 8300G", "3 8300GE", "3 8305G", "3 8305GE",
            "3 PRO 8295GE", "3 PRO 8300G", "3 PRO 8300GE", "3 PRO 8305G", "3 PRO 8305GE", "5 8495G",
            "5 8495GE", "5 8500G", "5 8500GE", "5 8505G", "5 8505GE", "5 PRO 8495G",
            "5 PRO 8495GE", "5 PRO 8500G", "5 PRO 8500GE", "5 PRO 8505G", "5 PRO 8505GE");
        Add(new(100, PhoenixPoint2), "3 7440U", "5 7545U", "5 PRO 7545U");

        Add(new(100, PhoenixPoint), "5 7640HS", "5 7640U", "5 PRO 7640HS", "5 PRO 7640U",
            "7 7840HS", "7 7840U", "7 PRO 7840HS", "7 PRO 7840U", "9 7940HS", "9 PRO 7940HS");

        Add(new(105, Picasso), "3 3100U", "3 3200U", "3 3250C", "3 3300U", "3 3350U", "5 3450U",
            "5 3500C", "5 3500U", "5 3501U", "5 3550H", "5 3580U", "7 3700C", "7 3700U", "7 3750H",
            "7 3780U");
        Add(new(95, Picasso), "3 3200G", "3 3200GE", "3 PRO 3200G", "3 PRO 3200GE", "3 PRO 3300U",
            "5 3400G", "5 3400GE", "5 PRO 3350G", "5 PRO 3400G", "5 PRO 3400GE", "5 PRO 3500U",
            "7 PRO 3700U");

        Add(new(85, PinnacleRidge), "7 2700X");
        Add(new(95, PinnacleRidge, SummitRidge), "5 1600");
        Add(new(95, PinnacleRidge), "3 2300X", "5 1600AF", "5 2500X", "5 2600",
            "5 2600E", "5 2600X", "5 PRO 2600", "7 2700", "7 2700E", "7 PRO 2700", "7 PRO 2700X");

        Add(new(89, Raphael), "5 7500X3D", "5 7600X3D", "7 7700X3D", "7 7800X3D", "9 7900X3D",
            "9 7950X3D");
        Add(new(95, Raphael), "5 7400", "5 7400F", "5 7500", "5 7500F", "5 7600", "5 7600X",
            "5 PRO 7445", "5 PRO 7645", "7 7700", "7 7700X", "7 PRO 7745", "9 7900", "9 7900X", "9 7950X",
            "9 PRO 7945");

        Add(new(95, RavenRidge), "3 2200G", "3 2200GE", "3 2200U", "3 2300U", "3 PRO 2200G",
            "3 PRO 2200GE", "3 PRO 2300U", "5 2400G", "5 2400GE", "5 2500U", "5 2600H", "5 PRO 2400G",
            "5 PRO 2400GE", "5 PRO 2500U", "7 2700U", "7 2800H", "7 PRO 2700U");

        // Published at 94.99 °C. Only whole degrees can be requested.
        Add(new(94, Rembrandt), "9 PRO 6950HS");
        Add(new(95, Rembrandt), "3 110", "3 7335U", "3 PRO 7335U", "5 130", "5 150", "5 6600H",
            "5 6600HS", "5 6600U", "5 7235HS", "5 7533HS", "5 7535HS", "5 7535U", "5 PRO 6650H",
            "5 PRO 6650HS", "5 PRO 6650U", "5 PRO 7535U", "7 160", "7 170", "7 6800H", "7 6800HS",
            "7 6800U", "7 7435HS", "7 7735HS", "7 7735U", "7 7736U", "7 PRO 6850H", "7 PRO 6850HS",
            "7 PRO 6850U", "7 PRO 6860Z", "7 PRO 7735U", "9 6900HS", "9 6900HX", "9 6980HS", "9 6980HX",
            "9 PRO 6950H");

        Add(new(105, Renoir), "3 4300U", "3 PRO 4450U", "5 4500U", "5 4600H", "5 4600U", "5 4680U",
            "5 PRO 4650U", "7 4700U", "7 4800H", "7 4800HS", "7 4800U", "7 4980U", "7 PRO 4750U", "9 4900H",
            "9 4900HS");
        Add(new(95, Renoir), "3 4100", "3 4300G", "3 4300GE", "3 PRO 4350G", "3 PRO 4350GE",
            "3 PRO 4355G", "3 PRO 4355GE", "5 4500", "5 4600G", "5 4600GE", "5 PRO 4650G", "5 PRO 4650GE",
            "5 PRO 4655G", "5 PRO 4655GE", "7 4700G", "7 4700GE", "7 4700LE", "7 PRO 4750G", "7 PRO 4750GE");

        Add(new(100, StrixHalo), "AI MAX 385", "AI MAX 390", "AI MAX PRO 380", "AI MAX PRO 385",
            "AI MAX PRO 390", "AI MAX PRO 485", "AI MAX PRO 490", "AI MAX+ 388", "AI MAX+ 392",
            "AI MAX+ 395", "AI MAX+ PRO 395", "AI MAX+ PRO 495");

        Add(new(100, StrixPoint), "AI 7 PRO 360", "AI 9 365", "AI 9 465", "AI 9 HX 370",
            "AI 9 HX 375", "AI 9 HX 470", "AI 9 HX 475", "AI 9 HX PRO 370", "AI 9 HX PRO 375",
            "AI 9 HX PRO 470", "AI 9 HX PRO 475", "AI 9 PRO 465");

        Add(new(95, SummitRidge), "3 1200", "3 1300X", "3 PRO 1200", "3 PRO 1300", "5 1400",
            "5 1500X", "5 1600X", "5 PRO 1500", "5 PRO 1600", "7 1700", "7 1700X", "7 1800X",
            "7 PRO 1700", "7 PRO 1700X");

        Add(new(90, Vermeer), "5 5500X3D", "5 5600", "5 5600X3D", "7 5700X", "7 5700X3D",
            "7 5800X", "7 5800X3D", "7 5800XT", "9 5900X", "9 5900XT", "9 5950X");
        Add(new(95, Vermeer), "5 5500F", "5 5600F", "5 5600T", "5 5600X", "5 5600XT", "5 PRO 5645",
            "7 5800", "7 PRO 5845", "9 5900", "9 PRO 5945");

        return entries.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
