extern alias MiniStart;

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32.SafeHandles;
using UxtuMini;
using UxtuMini.Core;
using UxtuMini.Platform;
using Launcher = MiniStart::UxtuMini.Launcher.Program;
using static Program;

internal static class LauncherCases
{
    internal static void Run()
    {
        // Never signal the actual user's instance, start the real app or prompt for elevation.
        string id = "Fixture." + Guid.NewGuid().ToString("N");
        string name = @"Local\UXTUMini." + id + ".Show";
        string directory = Path.Combine(Path.GetTempPath(), "Mini fixture " + id);
        var launches = new List<ProcessStartInfo>();
        Launcher.Open(id, directory, launches.Add);
        Check(launches.Count == 1 && launches[0].FileName == Path.Combine(directory, "UXTU Mini.exe") &&
            launches[0].WorkingDirectory == directory && launches[0].UseShellExecute &&
            launches[0].Arguments.Length == 0 && launches[0].ArgumentList.Count == 0,
            "Cold Start uses only the fixed elevated sibling with no arguments");

        using var identity = WindowsIdentity.GetCurrent();
        using (var signal = WindowActivation.Create(id, identity.User!) ?? throw new Exception("No show event"))
        {
            CheckSecurity(signal, identity.User!);
            Check(!signal.WaitOne(0), "Listening for Start does not itself show the window");
            for (int i = 0; i < 2; i++)
            {
                Launcher.Open(id, directory, launches.Add);
                Check(signal.WaitOne(0) && !signal.WaitOne(0) && launches.Count == 1,
                    "Repeated Start signals the existing window exactly once without elevation");
            }
            Launcher.Open(id + ".Other", directory, launches.Add);
            Check(launches.Count == 2 && !signal.WaitOne(0), "A different user's event cannot reopen this window");
            using var owner = new Mutex(true, WindowInstance.Instance(id));
            Check(!LaunchAgain(id, identity.User!, startup: true).Result && !signal.WaitOne(0),
                "Repeated logon leaves the tray window hidden");
            Check(!LaunchAgain(id, identity.User!, startup: false).Result && signal.WaitOne(0),
                "Direct manual launches can still reopen the window");
            owner.ReleaseMutex();
        }
        Launcher.Open(id, directory, launches.Add);
        Check(launches.Count == 3, "Start returns to the elevated path after Mini exits");

        int attempts = 0;
        Launcher.Open(id, directory, _ => { attempts++; throw new Win32Exception(1223); });
        Check(attempts == 1, "Cancelling UAC exits quietly without a second prompt");
        bool reported = false;
        try { Launcher.Open(id, directory, _ => throw new Win32Exception(2)); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 2) { reported = true; }
        Check(reported, "Missing app is reported rather than mistaken for UAC cancellation");

        using (var collision = new EventWaitHandle(true, EventResetMode.ManualReset, name))
        using (var listener = WindowActivation.Create(id, identity.User!))
            Check(listener == null && collision.WaitOne(0), "Mini never listens to a pre-existing event");
        using (var collision = new Mutex(false, name))
        {
            using var listener = WindowActivation.Create(id, identity.User!);
            Launcher.Open(id, directory, launches.Add);
            Check(listener == null && launches.Count == 4, "An incompatible named object cannot crash activation");
            using var owner = WindowActivation.Start(id, identity.User!, startup: false);
            var duplicate = LaunchAgain(id, identity.User!, startup: false);
            Check(owner != null && duplicate.Wait(2000) && !duplicate.Result,
                "A failed listener does not cause a long wait or a second tuner");
        }
        ExitHandoff(id, directory, identity.User!);
        Check(Launcher.IsImage(Environment.ProcessId, Environment.ProcessPath!) &&
            !Launcher.IsImage(Environment.ProcessId, Path.Combine(directory, Path.GetFileName(Environment.ProcessPath!))),
            "Foreground permission checks the full path, even with an identical executable name");
    }

    // A real duplicate arrives on a different thread. A Windows mutex would
    // grant recursive ownership if we tested this on the owner's UI thread.
    private static Task<bool> LaunchAgain(string id, SecurityIdentifier user, bool startup) => Task.Run(() =>
    {
        using var candidate = WindowActivation.Start(id, user, startup);
        return candidate != null;
    });

    private static void ExitHandoff(string id, string directory, SecurityIdentifier user)
    {
        var cpu = new CpuIdentity("GenuineIntel", 6, 158, 10, "simulated");
        MainWindow Window() => new(new Preferences(), false, cpu, new MonitorOnly("fixture"));
        int launches = 0;
        Task<bool> replacement;
        using (var owner = WindowActivation.Start(id, user, startup: true) ?? throw new Exception("No owner"))
        {
            var window = Window();
            owner.Attach(window);
            Check(!MiniStart::UxtuMini.WindowInstance.TryShow(id, window.Exit),
                "An exit during foreground checks cannot leave a stale Show handle");
            Launcher.Open(id, directory, _ => launches++);
            Check(launches == 1, "Start during normal shutdown uses the elevated path");
            Check(!LaunchAgain(id, user, startup: true).Result, "A repeated logon never takes over during cleanup");
            replacement = LaunchAgain(id, user, startup: false);
            Check(!replacement.Wait(400), "A manual replacement waits for the old adapter to be disposed");
        }
        Check(replacement.Wait(2000), "A manual replacement finishes promptly after slow shutdown");
        Check(replacement.Result, "A manual replacement acquires the existing mutex after slow shutdown");

        using (var owner = WindowActivation.Start(id, user, startup: false) ?? throw new Exception("No owner"))
        {
            var window = Window();
            owner.Attach(window);
            window.CloseForMaintenance();
            Launcher.Open(id, directory, _ => launches++);
            Check(launches == 1 && !LaunchAgain(id, user, startup: false).Result,
                "Start during installer cleanup does not launch a replacement");
        }
    }

    internal static async Task ReopenWindow(MainWindow window)
    {
        string id = "Fixture." + Guid.NewGuid().ToString("N");
        using var identity = WindowsIdentity.GetCurrent();
        using var signal = WindowActivation.Create(id, identity.User!) ?? throw new Exception("No show event");
        var handle = new WindowInteropHelper(window).Handle;
        void Reopen() => Launcher.Open(id, Path.Combine(Path.GetTempPath(), id),
            _ => throw new InvalidOperationException("Warm Start attempted elevation"));

        // A click can arrive while Mini is still constructing the sign-in window.
        Reopen();
        var listener = WindowActivation.Listen(signal, window);
        try
        {
            await Until(() => window.IsVisible);
            Check(new WindowInteropHelper(window).Handle == handle,
                "A Start request sent before the listener is ready still opens the tray window");
            window.WindowState = WindowState.Minimized;
            await Until(() => !window.IsVisible);
            Reopen();
            await Until(() => window.IsVisible && window.WindowState == WindowState.Normal);
            Check(new WindowInteropHelper(window).Handle == handle,
                "Start restores the same minimized window");
        }
        finally { listener.Unregister(null); }
    }

    private static void CheckSecurity(EventWaitHandle signal, SecurityIdentifier user)
    {
        var security = signal.GetAccessControl();
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<EventWaitHandleAccessRule>().ToArray();
        Check(security.AreAccessRulesProtected && rules.Length == 3 && rules.All(r =>
            !r.IsInherited && r.AccessControlType == AccessControlType.Allow &&
            (r.IdentityReference.Equals(user) ? r.EventWaitHandleRights == EventWaitHandleRights.Modify :
            (r.IdentityReference.Value is "S-1-5-32-544" or "S-1-5-18") && r.EventWaitHandleRights == EventWaitHandleRights.FullControl)),
            "Only the user (signal), administrators and SYSTEM have explicit access to Show");

        // Read the kernel object's actual mandatory label. An unlabelled event in
        // this unelevated test would otherwise pass even with the label code removed.
        const int kernelObject = 6, labelInformation = 0x10;
        uint error = GetSecurityInfo(signal.SafeWaitHandle, kernelObject, labelInformation, 0, 0, 0,
            out nint acl, out nint descriptor);
        if (error != 0) throw new Win32Exception((int)error);
        try
        {
            Check(acl != 0 && GetAce(acl, 0, out nint ace) && Marshal.ReadByte(ace) == 0x11 &&
                Marshal.ReadInt32(ace, 4) == 1 && new SecurityIdentifier(ace + 8).Value == "S-1-16-8192",
                "Show permits medium integrity and denies writes from low integrity");
        }
        finally { LocalFree(descriptor); }
    }

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint GetSecurityInfo(SafeWaitHandle handle, int type, int information,
        nint owner, nint group, nint dacl, out nint sacl, out nint descriptor);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern bool GetAce(nint acl, int index, out nint ace);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
}
