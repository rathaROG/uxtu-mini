using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace UxtuMini.Maintenance
{
    // An elevated MSI can run in session zero, including while Mini is hidden
    // in the tray in another session. Never target a process by name alone.
    internal static class MiniProcess
    {
        private const uint Query = 0x1000, Synchronize = 0x100000, Terminate = 1;
        private const uint Exited = 0, Timeout = 258;
        private const string Writer = @"Global\UxtuMini.CpuWriter.v1";

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeProcessHandle OpenProcess(uint rights, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder name, ref int length);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(SafeProcessHandle process, uint timeout);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(SafeProcessHandle process, uint status);

        internal static bool Matches(string image, string folder)
        {
            return string.Equals(image, Path.Combine(folder, "UXTU Mini.exe"), StringComparison.OrdinalIgnoreCase);
        }

        private static bool Wait(SafeProcessHandle handle, uint timeout)
        {
            uint result = WaitForSingleObject(handle, timeout);
            if (result != Exited && result != Timeout) throw new Win32Exception();
            return result == Exited;
        }

        internal static void WhileIdle(Action action)
        {
            using (var mutex = new Mutex(false, Writer))
            {
                bool acquired;
                try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(30)); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) throw new TimeoutException("Mini is still applying CPU settings.");
                try { action(); }
                finally { mutex.ReleaseMutex(); }
            }
        }

        internal static void Stop(string folder)
        {
            foreach (var process in Process.GetProcessesByName("UXTU Mini"))
            using (process) StopInstance(folder, process.Id, WhileIdle);
        }

        internal static void StopInstance(string folder, int pid, Action<Action> whenIdle)
        {
            using (var handle = OpenProcess(Query | Synchronize | Terminate, false, pid))
            {
                if (handle.IsInvalid)
                {
                    if (Marshal.GetLastWin32Error() == 87) return; // already exited
                    throw new Win32Exception();
                }
                int length = 32768;
                var image = new StringBuilder(length);
                if (!QueryFullProcessImageName(handle, 0, image, ref length))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (Wait(handle, 0)) return;
                    throw new Win32Exception(error);
                }
                if (!Matches(image.ToString(), folder) || Wait(handle, 0)) return;

                EventWaitHandle exit;
                if (EventWaitHandle.TryOpenExisting(@"Global\UXTUMini.Maintenance." + pid,
                    EventWaitHandleRights.Modify, out exit))
                {
                    using (exit) exit.Set();
                    if (Wait(handle, 8000)) return;
                }

                // Older releases had no exit listener. Pin the verified process
                // handle through termination, including while waiting for writes.
                whenIdle(delegate
                {
                    if (Wait(handle, 0)) return;
                    if (!TerminateProcess(handle, 0) && !Wait(handle, 0))
                        throw new IOException("Unable to close the installed Mini process.");
                    if (!Wait(handle, 10000)) throw new TimeoutException("Mini did not exit.");
                });
            }
        }
    }
}
