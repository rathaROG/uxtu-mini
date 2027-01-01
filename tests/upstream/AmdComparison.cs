// Compiled by Test-UpstreamReference.ps1, never by the app. Capture the literal
// address tables emitted by the pinned UXTU source, without its actual driver.
using RyzenSmu;
using Universal_x86_Tuning_Utility.Services;
using Universal_x86_Tuning_Utility.Scripts;
using UxtuMini.Core;
using UxtuMini.Core.Amd;

namespace RyzenSmu
{
    internal static class Smu
    {
        public static uint SMU_PCI_ADDR, SMU_OFFSET_ADDR, SMU_OFFSET_DATA;
        public static uint MP1_ADDR_MSG, MP1_ADDR_RSP, MP1_ADDR_ARG;
        public static uint PSMU_ADDR_MSG, PSMU_ADDR_RSP, PSMU_ADDR_ARG;
        public static uint HSMP_ADDR_MSG, HSMP_ADDR_RSP, HSMP_ADDR_ARG;
    }

    internal static class SMUCommands
    {
        public static bool UseHsmp { get; set; }
        public static List<(string Name, bool Mp1, uint Code)> commands = [];
    }
}

internal static class AmdComparison
{
    public static void Run()
    {
        ComparePreZen();
        var labels = new HashSet<AmdFamily>();
        var candidates = new List<(CpuIdentity Cpu, AmdFamily Family)>();
        int signatures = 0, traces = 0, encodings = 0;
        foreach (int family in new[] { 23, 25, 26 })
        foreach (int model in Enumerable.Range(0, 256))
        foreach (string name in model switch
        {
            32 when family == 23 => new[] { "AMD Athlon 15e", "AMD Athlon 15Ce", "AMD Athlon 20e", "AMD Athlon 3050U" },
            97 when family == 25 => ["AMD Ryzen 9 7945HX", "AMD Ryzen 9 7950X"],
            68 when family == 26 => ["AMD Ryzen 9 9955HX", "AMD Ryzen 9 9950X"],
            _ => ["AMD Ryzen"]
        })
        {
            var cpu = new CpuIdentity("AuthenticAMD", family, model, 0, name);
            Family.Identify(family, model, name);
            var detected = AmdPlatform.Identify(cpu);
            Check(detected.ToString() == Family.FAM.ToString(), $"Identity for {cpu}");
            signatures++;
            var platform = AmdPlatform.Select(detected);
            if (Family.FAM == Family.RyzenFamily.Unknown)
            {
                Check(platform is null, $"Unsupported signature {cpu} got a route");
                continue;
            }

            Addresses.setAddresses();
            CompareRoutes(platform ?? throw new Exception($"Missing {detected}"));
            candidates.Add((cpu, detected));
            if (labels.Add(detected) && platform.Curve != null)
            {
                // The family table alone cannot authorize an unknown SKU. Check
                // the route and signed encoding even when no product is eligible.
                var target = platform.Curve.First;
                foreach (int steps in new[] { -50, -1, 0 })
                {
                    var command = new AmdCommand(target.Box.Name, target.Code, platform.EncodeCurve(steps));
                    Check(Expected(new(Core: steps)).Single() == command, $"Curve encoding for {detected}");
                    encodings++;
                }
            }
        }
        Check(labels.Count == 30, "Expected 30 routed families");

        var examples = new (int Family, int Model, string Name)[]
        {
            (23, 1, "7 1700"), (23, 8, "5 2600"), (23, 113, "5 3600"), (23, 17, "5 2500U"),
            (23, 24, "5 3500U"), (23, 96, "7 4800H"), (23, 104, "7 5700U"),
            (25, 33, "7 5800X"), (25, 63, "7 6800H"), (25, 80, "7 5800H"),
            (25, 97, "9 7945HX3D"), (25, 97, "7 7800X3D"), (25, 116, "7 7840U"),
            (25, 116, "9 7940HS"), (25, 117, "9 8945HS"), (26, 32, "AI 9 HX 370"), (26, 112, "AI Max+ 395"),
            (26, 68, "9 9955HX 16-Core Processor"), (26, 68, "9 9950X"),
            // Retail strings on the same upstream routes, including processors
            // with firmware temperature commands but no Curve Optimizer.
            (25, 68, "7 7735HS with Radeon Graphics"), (25, 80, "7 PRO 7730U with Radeon Graphics"),
            (25, 97, "9 8945HX"), (25, 117, "9 270 w/ Radeon 780M"), (25, 117, "7 8700G"),
            (25, 120, "5 7545U"), (25, 124, "5 220 w/ Radeon 740M"),
            (26, 36, "AI 9 365 w/ Radeon 880M"), (26, 36, "AI 9 HX 475 w/ Radeon 890M"),
            (26, 36, "AI 9 HX PRO 470"), (26, 36, "AI 7 PRO 360"),
            (26, 68, "7 9850X3D 8-Core Processor"), (26, 68, "9 9950X3D2 Dual Edition"),
            (26, 96, "AI 7 350 w/ Radeon 860M"), (26, 96, "AI 7 450 w/ Radeon 860M"),
            (26, 96, "AI 7 450G"), (26, 104, "AI 5 435G"), (26, 104, "AI 5 330"),
            (26, 104, "AI 7 445"), (26, 112, "AI Max 390"), (26, 112, "AI Max+ PRO 495")
        };
        foreach (var example in examples)
        {
            CpuIdentity cpu = new("AuthenticAMD", example.Family, example.Model, 0, "AMD Ryzen " + example.Name);
            Family.Identify(cpu.Family, cpu.Model, cpu.Name);
            Addresses.setAddresses();
            var sent = new List<AmdCommand>();
            using var mini = AmdAdapter.Simulate(cpu, cmd => { sent.Add(cmd); return 1; });
            Check(mini.Probe().Temperature.Available, $"Missing documented cap for {cpu.Name}");
            CompareTrace(mini, sent, new(85));
            traces++;
            if (!mini.Probe().Core.Available) continue;
            CompareTrace(mini, sent, new(85, -8));
            CompareTrace(mini, sent, new(Core: -8));
            CompareTrace(mini, sent, new(Core: 0));
            traces += 3;
        }
        Console.WriteLine($"PASS AMD: {signatures} identity cases, {labels.Count} family tables, {encodings} curve encodings, {traces} retail command traces");

        // Exercise both ends of each documented range on every matching
        // upstream CPUID route. UXTU supplies the command oracle, not the SKU cap.
        int pairs = 0, curves = 0;
        foreach (var (sku, entry) in AmdSkuTable.Entries)
        foreach (var (identity, family) in candidates)
        {
            if (!entry.Matches(family)) continue;
            var cpu = identity with { Name = "AMD Ryzen " + sku };
            Family.Identify(cpu.Family, cpu.Model, cpu.Name);
            Check(family.ToString() == Family.FAM.ToString() && AmdPlatform.Identify(cpu) == family,
                $"SKU changed the route for {cpu}");
            Addresses.setAddresses();
            var sent = new List<AmdCommand>();
            using var mini = AmdAdapter.Simulate(cpu, cmd => { sent.Add(cmd); return 1; });
            Check(mini.Probe().Temperature == new ControlRange(60, entry.Celsius), $"SKU cap for {cpu}");
            CompareTrace(mini, sent, new(60));
            CompareTrace(mini, sent, new(entry.Celsius));
            Check(sent.Count > 0 && sent.All(cmd => cmd.Argument == entry.Celsius), $"Payload for {cpu}");
            pairs++;
            if (!mini.Probe().Core.Available) continue;
            foreach (int steps in new[] { -50, -1, 0 })
            {
                CompareTrace(mini, sent, new(Core: steps));
                curves++;
            }
        }
        Console.WriteLine($"PASS AMD: {pairs * 2} thermal boundary traces and {curves} curve traces across {pairs} SKU/CPUID pairs");
    }

    // UXTU 27.1.0 recognizes legacy families and enables SMU8 on three of them.
    // Sharing a temperature command name with Zen does not make these routes compatible.
    private static void ComparePreZen()
    {
        var fixtures = new (int Signature, Family.RyzenFamily Expected, bool Smu8)[]
        {
            (0x00000F01, Family.RyzenFamily.K8, false),
            (0x00100F02, Family.RyzenFamily.K10, false),
            (0x00300F03, Family.RyzenFamily.K12, false),
            (0x00700F04, Family.RyzenFamily.K16, false),
            (0x00600F25, Family.RyzenFamily.Vishera, false),
            (0x00660F06, Family.RyzenFamily.Carrizo, true),
            (0x00660F57, Family.RyzenFamily.BristolRidge, true),
            (0x00670F08, Family.RyzenFamily.StoneyRidge, true)
        };
        foreach (var (signature, expected, smu8) in fixtures)
        {
            var cpu = CpuDetection.FromSignature("AuthenticAMD", signature, "AMD " + expected);
            var decoded = Family.DecodeSignature(signature);
            Check(decoded == (cpu.Family, cpu.Model, cpu.Stepping), $"CPUID decode for {expected}");
            Family.Identify(decoded.Family, decoded.Model, cpu.Name);
            Addresses.setAddresses();
            Check(Family.FAM == expected && Family.IsPreZen && Family.IsSmu8 == smu8 &&
                (Resolve("tctl-temp") != null) == smu8, $"Upstream legacy routing for {expected}");
            var detected = AmdPlatform.Identify(cpu);
            Check(detected == AmdFamily.Unknown && AmdPlatform.Select(detected) is null,
                $"Unexpected Mini route for {expected}");
        }
        Console.WriteLine($"PASS AMD: {fixtures.Length} pre-Zen signatures decoded and excluded from Mini tuning");
    }

    private static void CompareRoutes(AmdPlatform platform)
    {
        Check(platform.Desktop == (Family.TYPE == Family.ProcessorType.Amd_Desktop_Cpu), "Desktop/APU branch");
        Check(Resolve("tctl-temp") == platform.Thermal, "Tctl addresses and opcodes");
        var second = platform.Desktop ? null : Resolve("cHTC-temp");
        Check((second == platform.Thermal ? null : second) == platform.Secondary, "Required APU pair and HSMP alias");

        switch (Family.FAM)
        {
            case Family.RyzenFamily.SummitRidge or Family.RyzenFamily.PinnacleRidge:
                Check(Resolve("set-coall") is null && platform.Curve is null, "Missing upstream CO");
                break;
            case Family.RyzenFamily.Matisse:
                Check(platform.Curve is null, "Respect Matisse UI restriction");
                break;
            case Family.RyzenFamily.RavenRidge or Family.RyzenFamily.Picasso or Family.RyzenFamily.Dali
                or Family.RyzenFamily.Pollock or Family.RyzenFamily.FireFlight:
                Check(Resolve("set-coall") == Resolve("set-cogfx") && platform.Curve is null, "Block ambiguous curve");
                break;
            default:
                Check(platform.Curve is not null && Resolve("set-coall") == platform.Curve, "Curve addresses and opcodes");
                break;
        }
    }

    private static CommandRoute? Resolve(string name)
    {
        var mp1 = new Mailbox("MP1", Smu.MP1_ADDR_MSG, Smu.MP1_ADDR_RSP, Smu.MP1_ADDR_ARG);
        var rsmu = new Mailbox("RSMU", Smu.PSMU_ADDR_MSG, Smu.PSMU_ADDR_RSP, Smu.PSMU_ADDR_ARG);
        var hsmp = new Mailbox("HSMP", Smu.HSMP_ADDR_MSG, Smu.HSMP_ADDR_RSP, Smu.HSMP_ADDR_ARG);
        Target[] routes = SMUCommands.commands.Where(c => c.Name == name)
            .Select(c => new Target(SMUCommands.UseHsmp ? hsmp : c.Mp1 ? mp1 : rsmu, c.Code)).ToArray();
        return routes switch
        {
            [] => null,
            [var first] => new(first),
            [var first, var fallback] => new(first, fallback),
            _ => throw new Exception($"Unexpected upstream route count for {name}")
        };
    }

    private static List<AmdCommand> Expected(TuneRequest request)
    {
        var state = new State
        {
            IsCPUTempEnabled = request.Temperature.HasValue, CPUTemp = request.Temperature ?? 0,
            IsAPUTempEnabled = request.Temperature.HasValue, APUTemp = request.Temperature ?? 0,
            IsAllCOEnabled = request.Core.HasValue, AllCO = request.Core ?? 0
        };
        var hardware = new PresetHardwareContext(Family.TYPE, Family.FAM, false, [], 0);
        string raw = new PresetCommandBuilder().Build(state, hardware);
        var expected = new List<AmdCommand>();
        foreach (string token in raw.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.StartsWith("--UXTUSR=", StringComparison.Ordinal)) continue;
            string[] parts = token[2..].Split('=');
            Check(parts[0] is "tctl-temp" or "cHTC-temp" or "set-coall", $"Unexpected preset command {token}");
            var target = Resolve(parts[0])!.First;
            uint value = uint.Parse(parts[1]);
            if (parts[0] == "set-coall" && SMUCommands.UseHsmp)
                value = State.ConvertHsmpPsmMargin(value);
            expected.Add(new(target.Box.Name, target.Code, value));
        }

        return expected;
    }

    private static void CompareTrace(AmdAdapter mini, List<AmdCommand> sent, TuneRequest request)
    {
        var expected = Expected(request);
        sent.Clear();
        var results = mini.Apply(request);
        Check(results.All(r => r.Status == Outcome.Accepted) && sent.SequenceEqual(expected),
            $"Trace mismatch on {request}: {string.Join(", ", expected)} vs {string.Join(", ", sent)}");
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException($"AMD comparison failed for {Family.FAM}. {reason}");
    }
}
