using System;
using LibreHardwareMonitor.Hardware;
using UxtuMini.Overlay;

internal static class DedicatedGpuCases
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool success, string description)
        {
            if (!success) throw new InvalidOperationException(description);
            checks++;
        }

        static (int, int, int) UnexpectedQuery(int index) =>
            throw new InvalidOperationException($"Unexpected AMD query for index {index}");

        Check(DedicatedGpu.IsDedicated(HardwareType.GpuNvidia, "/gpu-nvidia/0", UnexpectedQuery), "NVIDIA GPU");
        Check(DedicatedGpu.IsDedicated(HardwareType.GpuIntel, "/gpu-intel/0x56A0", UnexpectedQuery), "Discrete Arc");
        foreach (string id in new[] { "/gpu-intel-integrated/PCI#VEN_8086", "/gpu-intel/", "/gpu-other/1" })
            Check(!DedicatedGpu.IsDedicated(HardwareType.GpuIntel, id, UnexpectedQuery), $"Integrated or unknown Intel {id}");
        Check(!DedicatedGpu.IsDedicated(HardwareType.Cpu, "/gpu-intel/0x56A0", UnexpectedQuery), "Non-GPU hardware");

        foreach (string id in new[] { "/gpu-intel/0x56A0", "/gpu-amd/", "/gpu-amd/-1", "/gpu-amd/ 2",
                     "/gpu-amd/3/0", "/gpu-amd/2147483648" })
            Check(!DedicatedGpu.IsDedicated(HardwareType.GpuAmd, id, UnexpectedQuery), $"Invalid ADL index {id}");

        const HardwareType amd = HardwareType.GpuAmd;
        const string radeon = "/gpu-amd/17";
        Check(DedicatedGpu.IsDedicated(amd, radeon, index => index == 17 ? (0, 4, 6) : (-1, 0, 0)),
            "Discrete Radeon with matching ADL index and valid integrated flag");
        Check(!DedicatedGpu.IsDedicated(amd, "/gpu-amd/0", _ => (0, 6, 6)), "Radeon iGPU");
        Check(!DedicatedGpu.IsDedicated(amd, radeon, _ => (0, 4, 4)), "Missing integrated validity bit");
        Check(!DedicatedGpu.IsDedicated(amd, radeon, _ => (-1, 0, 2)), "Failed ADL query");
        Check(!DedicatedGpu.IsDedicated(amd, radeon, _ => (1, 0, 2)), "Nonzero ADL status");
        Check(!DedicatedGpu.IsDedicated(amd, radeon, _ => throw new DllNotFoundException()), "Missing ADL");
        Check(!DedicatedGpu.IsDedicated(amd, radeon, _ => throw new EntryPointNotFoundException()), "Incomplete ADL");
        Check(!DedicatedGpu.IsDedicated(amd, radeon, _ => throw new BadImageFormatException()), "Incompatible ADL");
        return checks;
    }
}
