using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System;
using System.Runtime.InteropServices;

namespace UxtuMini.Platform;

internal enum DriverState { Ready, Missing, Inactive, Denied, Unavailable }
internal static class PawnStatus
{
    internal const string Homepage = "https://pawnio.eu/";
    internal const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO";

    internal static string? OpenHomepage() => OpenHomepage(ExplorerLink.TryOpen);

    internal static string? OpenHomepage(Func<string, bool> sendToExplorer)
    {
        try { if (sendToExplorer(Homepage)) return null; }
        catch (Exception) { /* Shell unavailable or unreachable from the elevated process. */ }
        return "Open " + Homepage + " in your browser.";
    }

    internal static DriverState Check() => Detect(path =>
    {
        using var handle = CreateFileW(path, 0xC0000000, 3, 0, 3, 0, 0);
        return handle.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
    }, () =>
    {
        using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
        if (service != null) return true;
        // Full UXTU also recognizes the installer's Windows registration.
        using var entry = Registry.LocalMachine.OpenSubKey(UninstallPath);
        return entry != null;
    });

    internal static DriverState Detect(Func<string, int> tryOpen, Func<bool> registered)
    {
        try
        {
            // Match the loader. Fall back only if the modern device path is absent.
            foreach (var path in new[] { @"\\?\GLOBALROOT\Device\PawnIO", @"\\.\PawnIO" })
            {
                int error = tryOpen(path);
                if (error == 0) return DriverState.Ready;
                if (error == 5) return DriverState.Denied;
                if (error is not (2 or 3)) return DriverState.Unavailable;
            }
            return registered() ? DriverState.Inactive : DriverState.Missing;
        }
        catch (UnauthorizedAccessException) { return DriverState.Denied; }
        catch (Exception) { return DriverState.Unavailable; }
    }

    internal static string Describe(this DriverState state) => state switch
    {
        DriverState.Ready => "PawnIO is available",
        DriverState.Missing => "PawnIO not detected",
        DriverState.Inactive => "PawnIO installed but inactive",
        DriverState.Denied => "PawnIO access denied",
        _ => "PawnIO unavailable"
    };

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);
}
