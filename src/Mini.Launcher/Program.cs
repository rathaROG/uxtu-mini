using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace UxtuMini.Launcher;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        try
        {
            TaskbarIdentity.Apply();
            using var user = WindowsIdentity.GetCurrent();
            Open(user.User!.Value, AppContext.BaseDirectory, info => Process.Start(info)?.Dispose());
            return 0;
        }
        catch (Exception ex)
        {
            MessageBoxW(0, "Could not open UXTU Mini.\n\n" + ex.Message, "UXTU Mini", 0x10);
            return 1;
        }
    }

    internal static void Open(string userSid, string directory, Action<ProcessStartInfo> start)
    {
        string exe = Path.Combine(directory, "UXTU Mini.exe");
        if (WindowInstance.TryShow(userSid, () => AllowActivation(exe))) return;

        // The fixed sibling's requireAdministrator manifest requests normal UAC.
        // Never forward arguments, including the scheduled task's --startup.
        try
        {
            start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = directory });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { } // UAC cancelled
    }

    // The launcher has the user's foreground activation. Share it only with
    // Mini in this session. Failure to transfer focus must not cause another UAC.
    private static void AllowActivation(string exe)
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            {
                using (process)
                {
                    if (process.SessionId == current.SessionId && IsImage(process.Id, exe))
                        AllowSetForegroundWindow(process.Id);
                }
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException) { }
    }

    internal static bool IsImage(int id, string exe)
    {
        const uint queryLimitedInformation = 0x1000;
        using var handle = OpenProcess(queryLimitedInformation, false, id);
        int length = exe.Length + 1;
        var path = new StringBuilder(length);
        return !handle.IsInvalid && QueryFullProcessImageNameW(handle, 0, path, ref length) &&
            string.Equals(path.ToString(), exe, StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int id);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags,
        StringBuilder path, ref int length);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(nint owner, string message, string caption, uint type);
}
