// Adapted 2026-12-30 from UXTU 555d9de IntelPawnIO.cs and AMDPawnIO.cs
// (originally based on ZenStates-Core/PawnIo). Only two pinned modules are allowed.
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace UxtuMini.Core;

internal sealed class PawnModule : IDisposable
{
    private const uint LoadBinary = (41394u << 16) | (0x821u << 2);
    private const uint ExecuteFunction = (41394u << 16) | (0x841u << 2);
    private readonly SafeFileHandle handle;
    private readonly bool amd;

    private PawnModule(SafeFileHandle device, bool isAmd) => (handle, amd) = (device, isAmd);

    public static PawnModule OpenAmd() => Open(true, "AMD", "RyzenSMU.bin", 50764,
        "301D9CA397108E09F31BFBD5AC4C9BB4F352A5DE68532C32DB3BA7DDCDE93450");

    public static PawnModule OpenIntel() => Open(false, "Intel", "IntelMSR.bin", 5452,
        "30A5A302283DE1E080DFEE99E686ECA91D7E53E911095CB91A320FB961F1CE12");

    private static PawnModule Open(bool amd, string vendor, string name, int size, string expectedHash)
    {
        // Check the exact bytes that go to PawnIO. The driver enforces module signatures.
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", vendor, "PawnIO", name);
        byte[] image = new byte[size];
        using (var file = File.OpenRead(path))
        {
            if (file.Length != size) throw new InvalidDataException($"Unexpected size for {name}.");
            file.ReadExactly(image);
        }
        if (Convert.ToHexString(SHA256.HashData(image)) != expectedHash)
            throw new InvalidDataException($"Unrecognized PawnIO module {name}. Repair the Mini installation.");

        // Try the pre-2.1 device name only when the current one is absent.
        foreach (var device in new[] { @"\\?\GLOBALROOT\Device\PawnIO", @"\\.\PawnIO" })
        {
            var handle = CreateFileW(device, 0xC0000000, 3, 0, 3, 0, 0);
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastPInvokeError();
                handle.Dispose();
                if (error is 2 or 3) continue;
                throw DeviceError("open the driver", error);
            }
            try
            {
                if (!DeviceIoControl(handle, LoadBinary, image, image.Length, null, 0, out _, 0))
                    throw DeviceError($"load {name}", Marshal.GetLastPInvokeError());
                return new PawnModule(handle, amd);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }
        throw new IOException("PawnIO driver not found.");
    }

    public ulong[] Execute(string functionName, ulong[] inputs, int outputCount)
    {
        bool valid = (amd, functionName, inputs.Length, outputCount) switch
        {
            (true, "ioctl_read_smu_register", 1, 1) or (true, "ioctl_write_smu_register", 2, 0) => true,
            (false, "ioctl_read_msr", 1, 1) => inputs[0] is 0xCE or 0x150 or 0x1A2 or 0x1B1,
            (false, "ioctl_write_msr", 2, 0) => inputs[0] is 0x150 or 0x1A2,
            _ => false
        };
        if (!valid) throw new ArgumentException("Unsupported PawnIO operation.");

        // PawnIO uses a NUL-padded function name followed by little-endian 64-bit slots.
        var request = new byte[32 + inputs.Length * 8];
        Encoding.ASCII.GetBytes(functionName, request);
        Buffer.BlockCopy(inputs, 0, request, 32, inputs.Length * 8);
        var bytes = new byte[outputCount * 8];
        if (!DeviceIoControl(handle, ExecuteFunction, request, request.Length, bytes, bytes.Length, out int returned, 0))
            throw DeviceError(functionName, Marshal.GetLastPInvokeError());
        if (returned != bytes.Length) throw new IOException($"Incomplete PawnIO reply to {functionName}.");
        return outputCount == 0 ? [] : [BitConverter.ToUInt64(bytes)];
    }

    private static Exception DeviceError(string operation, int code)
    {
        var cause = new Win32Exception(code);
        return code == 5
            ? new UnauthorizedAccessException($"PawnIO access denied during {operation}.", cause)
            : new IOException($"PawnIO could not {operation}. {cause.Message} ({code})", cause);
    }

    public void Dispose() => handle.Dispose();

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share,
        nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code,
        [In] byte[] input, int inputSize, [Out] byte[]? output, int outputSize,
        out int returned, nint overlapped);
}
