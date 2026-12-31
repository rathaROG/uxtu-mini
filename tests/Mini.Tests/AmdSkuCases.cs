using UxtuMini.Core;
using UxtuMini.Core.Amd;
using static UxtuMini.Core.Amd.AmdFamily;

internal static class AmdSkuCases
{
    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("Ryzen SKU test failed: " + detail);
    }

    public static void Run()
    {
        // Independent retail examples. Two products can share a CPUID yet have
        // different ceilings and opposite Curve Optimizer eligibility.
        (int Family, int Model, string Brand, int Max, bool Curve)[] examples =
        [
            (26, 36, "AI 9 HX 475 w/ Radeon 890M", 100, true),
            (26, 36, "AI 9 HX PRO 470 w/ Radeon 890M", 100, false),
            (26, 36, "AI 9 465", 100, true),
            (26, 36, "AI 9 365 w/ Radeon 880M", 100, true),
            (26, 32, "AI 9 HX 375", 100, true),
            (26, 36, "AI 7 PRO 360", 100, false),
            (26, 96, "AI 7 350 w/ Radeon 860M Graphics", 100, false),
            (26, 96, "AI 7 450", 100, false),
            (26, 96, "AI 7 450G", 95, true),
            (26, 96, "AI 7 PRO 450GE", 95, false),
            (26, 96, "AI 5 PRO 440", 100, false),
            (26, 96, "AI 5 340", 100, false),
            (26, 104, "AI 7 345", 100, false),
            (26, 104, "AI 7 445", 100, false),
            (26, 104, "AI 5 435", 100, false),
            (26, 104, "AI 5 435GE", 95, true),
            (26, 104, "AI 5 330", 100, false),
            (26, 112, "AI Max+ PRO 495 w/ Radeon 8060S", 100, false),
            (26, 112, "AI Max+ 392", 100, true),
            (26, 112, "AI Max 390 w/ Radeon 8050S", 100, true),
            (26, 68, "9 9950X3D2 Dual Edition", 95, true),
            (26, 68, "7 9850X3D 8-Core Processor", 95, true),
            (26, 68, "9 PRO 9965X3D", 95, false),
            (26, 68, "9 9850HX", 100, true),
            (25, 117, "9 270 w/ Radeon 780M Graphics", 100, true),
            (25, 117, "7 260", 100, false),
            (25, 117, "7 8700G", 95, true),
            (25, 117, "5 8595G", 95, true),
            (25, 120, "5 8500G", 95, true),
            (25, 120, "3 7440U", 100, false),
            (25, 124, "7 7445HS", 100, false),
            (25, 124, "5 220", 100, false),
            (25, 124, "5 8540U", 100, false),
            (25, 97, "5 7600X3D", 89, true),
            (25, 97, "9 7940HX", 100, true),
            (25, 80, "7 5800H with Radeon Graphics", 105, true),
            (25, 80, "7 PRO 7730U with Radeon Graphics", 95, false),
            (25, 68, "9 PRO 6950HS", 94, false),
            (23, 104, "7 5700U with Radeon Graphics", 105, false),
            (23, 96, "7 4800U with Radeon Graphics", 105, false),
            (23, 96, "7 4700G with Radeon Graphics", 95, false),
            (23, 8, "7 2700X", 85, false)
        ];
        foreach (var (family, model, brand, max, curve) in examples)
        {
            var sent = new List<AmdCommand>();
            using var adapter = AmdAdapter.Simulate(new("AuthenticAMD", family, model, 1, "AMD Ryzen " + brand),
                command => { sent.Add(command); return 1; });
            var caps = adapter.Probe();
            Check(caps.Temperature == new ControlRange(60, max) && caps.Core.Available == curve &&
                !caps.Cache.Available && sent.Count == 0, "controls for " + brand);
            void Reject(TuneRequest request)
            {
                try { adapter.Apply(request); }
                catch (ArgumentException) { return; }
                throw new Exception($"Invalid request accepted on {brand}: {request}.");
            }
            Reject(new(max + 1));
            if (!curve)
            {
                Reject(new(Core: 0));
                Reject(new(80, -1));
                Reject(new(Cache: -5));
            }
            Check(sent.Count == 0, "no partial dispatch on " + brand);
            var outcome = adapter.Apply(new(80));
            Check(sent.Count > 0 && sent.All(x => x.Argument == 80) &&
                outcome.All(x => x.Status == Outcome.Accepted && x.Domain == null), "temperature only on " + brand);
            if (family == 26 && model != 68)
                Check(sent.SequenceEqual([new("MP1", 0x19, 80), new("MP1", 0x63, 80)]), "AI command order on " + brand);
            if (family == 23 && model is 96 or 104)
                Check(sent.SequenceEqual([new("MP1", 0x19, 80), new("RSMU", 0x37, 80)]), "Zen 2 thermal pair on " + brand);
            if (curve)
            {
                sent.Clear();
                Check(adapter.Apply(new(Core: -1)).Single().Status == Outcome.Accepted &&
                    sent.Single().Argument == 0xFFFFF, "curve only on " + brand);
            }
        }

        foreach (var (model, brand) in new (int, string)[]
        {
            (96, "AI 7 450GX"), (96, "AI 7 450 G"), (96, "AI 7 450 PRO"), (96, "AI 7 4500"), (96, "AI 7"),
            (96, "AI 9 HX 475"), (96, "AI 5 435G"), (36, "AI 7 350"), (36, "AI 9 HX 475X"),
            (112, "AI MAX 395"), (112, "AI MAX+ PRO 999"), (68, "9 9950X3D2foo"), (68, "9 9955HX3Dplus"),
            (36, "Z2 Extreme"), (96, ""), (36, "AI 7 450G"), (68, "9 7945HX")
        })
        {
            var id = new CpuIdentity("AuthenticAMD", 26, model, 1, "AMD Ryzen " + brand);
            using var invalid = AmdAdapter.Simulate(id, _ => throw new Exception("Unexpected dispatch"));
            var caps = invalid.Probe();
            Check(!caps.Temperature.Available && !caps.Core.Available, "unrecognized or incompatible " + brand);
            try { invalid.Apply(new(Core: 0)); }
            catch (ArgumentException) { continue; }
            throw new Exception($"Unknown processor accepted a zero offset: {brand}");
        }

        // Every stored limit round-trips via a brand string. Reject a missing or
        // foreign routing family even if the exact same product name is supplied.
        var table = AmdSkuTable.Entries;
        Check(table.Count == 454, "unexpected size of AMD product snapshot");
        int mappings = 0;
        foreach (var (sku, entry) in table)
        {
            string brand = $"  AMD Ryzen(TM)   {sku.ToLowerInvariant()}  w/ Radeon Graphics";
            Check(AmdLimits.ReadSku(brand) == sku && !entry.Matches(Unknown), "whole SKU " + sku);
            foreach (var family in new[] { entry.Family, entry.Alternate }.Where(f => f != Unknown))
            {
                var route = AmdPlatform.Select(family) ?? throw new Exception($"No route for {sku}");
                if (family is Renoir or Lucienne)
                    Check(!AmdLimits.Describe(route, brand).Core.Available, "Zen 2 curve blocked on " + sku);
                Check(AmdLimits.Thermal(route, brand) == new ControlRange(60, entry.Celsius) &&
                    AmdLimits.Thermal(route, brand, 75).Max == 75 &&
                    !AmdLimits.Thermal(route, "AMD Ryzen " + sku + "plus").Available, "bounds on " + sku);
                mappings++;
            }
            var other = AmdPlatform.Select(entry.Family == FireRange ? Picasso : FireRange)!;
            Check(!AmdLimits.Thermal(other, brand).Available, "wrong family " + sku);
        }
        Console.WriteLine($"PASS AMD: {table.Count} exact SKU limits, {mappings} family matches, {examples.Length} retail control cases");
    }
}
