using System.Text;
using UxtuMini.Core;
using UxtuMini.Core.Amd;
using UxtuMini.Core.Intel;

// A searchable snapshot of the software gates. No host discovery or device access.
internal static class SupportCatalog
{
    internal static void Write(string path)
    {
        var lines = new List<string> { "Vendor,CPU or platform,CPUID family/model (hex),Temperature target,Voltage path,Validation" };
        const string offline = "Simulated only — requires compatible firmware and driver";
        foreach (int model in Enumerable.Range(0, 256))
        {
            bool tcc = IntelModels.SupportsTccOffset(model);
            bool voltage = IntelModels.SupportsFlatOffsets(model);
            if (!tcc && !voltage) continue;
            string name = IntelModels.ThermalOnlyFamily(model) ?? model switch
            {
                0xC5 or 0xC6 => "Core Ultra 200 / Arrow Lake",
                0xAA or 0xAC => "Core Ultra / Meteor Lake",
                _ => $"Intel model {model:X2}h"
            };
            string thermal = tcc ? "Programmable TCC required" : "Unavailable";
            string offsets = voltage ? "Core and Cache if accessible" : "Unavailable";
            lines.Add($"Intel,{name},06_{model:X2},{thermal},{offsets},{offline}");
        }

        // CPUIDs shared by multiple products are software matches, not a census
        // of shipping steppings. Exclude aliases absent from PawnIO 0.2.12.
        var models = new List<(int Family, int Model)>();
        foreach (int family in new[] { 23, 25, 26 })
        foreach (int model in Enumerable.Range(0, 256))
            if ((family, model) is not ((23, 0x12) or (25, 0x3F))) models.Add((family, model));

        foreach (var (sku, entry) in AmdSkuTable.Entries.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            string name = "AMD Ryzen " + sku;
            var ids = new List<string>();
            bool? curve = null;
            foreach (var (family, model) in models)
            {
                var cpu = new CpuIdentity("AuthenticAMD", family, model, 0, name);
                if (!entry.Matches(AmdPlatform.Identify(cpu))) continue;
                using var device = AmdAdapter.Simulate(cpu, _ => throw new Exception("Probe dispatched a command"));
                var caps = device.Probe();
                curve ??= caps.Core.Available;
                if (caps.Temperature != new ControlRange(60, entry.Celsius) || curve != caps.Core.Available)
                    throw new Exception($"Conflicting controls for {sku}");
                ids.Add($"{family:X2}_{model:X2}");
            }
            if (ids.Count == 0) throw new Exception($"No matching signed-module model for {sku}");
            string offsets = curve == true ? "Curve Optimizer if accepted" : "Unavailable";
            lines.Add($"AMD,{name},{string.Join(" / ", ids)},60–{entry.Celsius} °C,{offsets},{offline}");
        }
        File.WriteAllLines(path, lines, new UTF8Encoding(true));
        Console.WriteLine($"PASS Offline support catalog contains {lines.Count - 1} Intel model and AMD product rows.");
    }
}
