using System.Runtime.Intrinsics.X86;
using System.Text;

namespace UxtuMini.Core;

public static class CpuDetection
{
    public static CpuIdentity Read()
    {
        if (!X86Base.IsSupported) return new("", 0, 0, 0, "Unsupported processor");
        var (_, ebx, ecx, edx) = X86Base.CpuId(0, 0);
        string vendor = Decode([ebx, edx, ecx]);
        int eax = X86Base.CpuId(1, 0).Eax;
        var name = new List<int>();
        if ((uint)X86Base.CpuId(unchecked((int)0x80000000), 0).Eax >= 0x80000004)
            for (int i = 2; i <= 4; i++)
            {
                var (a, b, c, d) = X86Base.CpuId(unchecked((int)0x80000000) + i, 0);
                name.AddRange([a,b,c,d]);
            }
        return FromSignature(vendor, eax, name.Count == 0 ? vendor : Decode(name));
    }

    private static string Decode(IEnumerable<int> words) =>
        Encoding.ASCII.GetString(words.SelectMany(BitConverter.GetBytes).ToArray()).Trim('\0', ' ');

    public static CpuIdentity FromSignature(string vendor, int signature, string name)
    {
        int baseFamily = signature >> 8 & 15;
        int family = baseFamily == 15 ? baseFamily + (signature >> 20 & 255) : baseFamily;
        int model = signature >> 4 & 15;
        if (baseFamily is 6 or 15) model |= signature >> 12 & 0xF0;
        return new(vendor, family, model, signature & 15, name);
    }
}

public sealed class MonitorOnly(string reason) : ICpuAdapter
{
    public Capabilities Probe()
    {
        var unavailable = ControlRange.Disabled(reason);
        return new("Monitoring only", unavailable, unavailable, unavailable);
    }
    public bool CanRestore => false;
    public IReadOnlyList<OperationResult> Restore() => [new("CPU", Outcome.NotSent, reason)];
    public IReadOnlyList<OperationResult> Apply(TuneRequest request) => Restore();
    public void Invalidate() { }
    public void Dispose() { }
}
