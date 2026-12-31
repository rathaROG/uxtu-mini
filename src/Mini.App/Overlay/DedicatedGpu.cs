using System;
using System.Globalization;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;

namespace UxtuMini.Overlay;

internal static class DedicatedGpu
{
    internal static bool IsDedicated(IHardware hardware) =>
        IsDedicated(hardware.HardwareType, hardware.Identifier.ToString(), QueryAmd);

    internal static bool IsDedicated(HardwareType type, string identifier,
        Func<int, (int Status, int Types, int Valid)> queryAmd)
    {
        // LHM 0.9.6 uses /gpu-intel-integrated/ for iGPUs, including those branded Arc.
        const string discreteIntel = "/gpu-intel/";
        const string amd = "/gpu-amd/";
        if (type == HardwareType.GpuNvidia) return true;
        if (type == HardwareType.GpuIntel)
            return identifier.StartsWith(discreteIntel, StringComparison.Ordinal) &&
                identifier.Length > discreteIntel.Length;

        // LHM's Radeon suffix is the ADL adapter index, not its position in Hardware.
        if (type != HardwareType.GpuAmd || !identifier.StartsWith(amd, StringComparison.Ordinal) ||
            !int.TryParse(identifier.AsSpan(amd.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int index))
            return false;

        try
        {
            const int integrated = 2;
            var (status, types, valid) = queryAmd(index);
            return status == 0 && (valid & integrated) != 0 && (types & integrated) == 0;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
        catch (BadImageFormatException) { return false; }
    }

    // ADL interop adapted from UXTU Services/HardwareMonitoringService.cs,
    // commit 555d9dec2918dc26033724b68980782fe1f76005 (UXTU Team, GPLv3).
    private static (int Status, int Types, int Valid) QueryAmd(int index)
    {
        int status = ADL2_Main_Control_Create(Allocate, 1, out IntPtr context);
        if (status != 0 || context == IntPtr.Zero) return (status, 0, 0);
        try
        {
            status = ADL2_Adapter_ASICFamilyType_Get(context, index, out int types, out int valid);
            return (status, types, valid);
        }
        finally { ADL2_Main_Control_Destroy(context); }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr AdlAllocator(int size);
    private static readonly AdlAllocator Allocate = Marshal.AllocHGlobal;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Main_Control_Create(AdlAllocator allocate, int enumerateConnected, out IntPtr context);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Main_Control_Destroy(IntPtr context);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Adapter_ASICFamilyType_Get(IntPtr context, int index, out int types, out int valid);
}
