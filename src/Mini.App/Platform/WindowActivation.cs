using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace UxtuMini.Platform;

internal sealed class WindowActivation : IDisposable
{
    private readonly string name;
    private readonly Mutex instance;
    private EventWaitHandle? signal;
    private RegisteredWaitHandle? listener;
    private Mutex? closing;

    private WindowActivation(string name, Mutex instance, EventWaitHandle? signal)
    {
        this.name = name;
        this.instance = instance;
        this.signal = signal;
    }

    internal static WindowActivation? Start(string userSid, SecurityIdentifier user, bool startup)
    {
        string name = WindowInstance.Instance(userSid);
        var instance = new Mutex(true, name, out bool first);
        if (!first && (startup || !TakeOver(instance, userSid)))
        {
            instance.Dispose();
            return null;
        }
        return new WindowActivation(name, instance, Create(userSid, user));
    }

    private static bool TakeOver(Mutex instance, string userSid)
    {
        // Two launches can race before Show is published. Only a normal exit
        // warrants waiting longer for sensor cleanup. A missing listener alone
        // (e.g. an ACL failure) is not evidence that the owner is leaving.
        var elapsed = Stopwatch.StartNew();
        try
        {
            while (!WindowInstance.TryShow(userSid))
            {
                if (instance.WaitOne(25)) return true;
                if (elapsed.ElapsedMilliseconds < 250) continue;
                if (elapsed.ElapsedMilliseconds >= 8000 ||
                    !Mutex.TryOpenExisting(WindowInstance.Instance(userSid) + ".Closing", out var closing))
                    // The owner can release the instance and remove .Closing
                    // between our timed wait and the marker lookup.
                    return instance.WaitOne(0);
                closing.Dispose();
            }
        }
        catch (AbandonedMutexException) { return true; } // Windows transferred ownership.
        catch (UnauthorizedAccessException) { } // An inaccessible marker is not a handoff.
        return false;
    }

    internal void Attach(MainWindow main)
    {
        if (signal != null) listener = Listen(signal, main);
        main.ExitingNormally += () =>
        {
            // Withdraw Show before the slow part of Closed. Keep the instance
            // mutex until OnExit, so a replacement cannot open a second adapter.
            try { closing = new Mutex(false, name + ".Closing"); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException or WaitHandleCannotBeOpenedException)
            {
                Trace.TraceWarning("Window handoff unavailable: {0}", ex.Message);
            }
            StopListening();
        };
    }

    private void StopListening()
    {
        if (listener != null)
        {
            using var done = new ManualResetEvent(false);
            if (listener.Unregister(done)) done.WaitOne();
            listener = null;
        }
        signal?.Dispose();
        signal = null;
    }

    public void Dispose()
    {
        StopListening();
        instance.ReleaseMutex();
        instance.Dispose();
        closing?.Dispose();
    }

    internal static RegisteredWaitHandle Listen(EventWaitHandle signal, MainWindow main)
    {
        int pending = 0;
        return ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
        {
            // A burst of Start clicks needs only one pending UI operation.
            if (Interlocked.Exchange(ref pending, 1) != 0) return;
            main.Dispatcher.BeginInvoke(new Action(() =>
            {
                Interlocked.Exchange(ref pending, 0);
                main.Open();
            }));
        }, null, Timeout.Infinite, false);
    }

    // The launcher needs only SetEvent. No messages, file paths or commands
    // cross the elevation boundary. Never relax the instance or setup handles.
    internal static EventWaitHandle? Create(string userSid, SecurityIdentifier user)
    {
        var access = new EventWaitHandleSecurity();
        access.SetAccessRuleProtection(true, false);
        access.AddAccessRule(new EventWaitHandleAccessRule(user, EventWaitHandleRights.Modify, AccessControlType.Allow));
        foreach (var sid in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
            access.AddAccessRule(new EventWaitHandleAccessRule(new SecurityIdentifier(sid, null),
                EventWaitHandleRights.FullControl, AccessControlType.Allow));

        EventWaitHandle signal;
        try
        {
            signal = EventWaitHandleAcl.Create(false, EventResetMode.AutoReset,
                WindowInstance.Show(userSid), out bool created, access);
            if (!created)
            {
                // A pre-existing manual-reset event could flood the dispatcher.
                signal.Dispose();
                return null;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException or WaitHandleCannotBeOpenedException)
        {
            Trace.TraceWarning("Start menu activation unavailable: {0}", ex.Message);
            return null;
        }

        // Managed audit rules discard mandatory labels. Apply the medium label
        // directly, and keep the normal elevated path if Windows refuses it.
        const int kernelObject = 6, labelSecurityInformation = 0x10;
        var label = new RawSecurityDescriptor("S:(ML;;NW;;;ME)").SystemAcl!;
        var bytes = new byte[label.BinaryLength];
        label.GetBinaryForm(bytes, 0);
        uint error = SetSecurityInfo(signal.SafeWaitHandle, kernelObject, labelSecurityInformation, 0, 0, 0, bytes);
        if (error != 0)
            Trace.TraceWarning("Start menu activation may require elevation (Windows error {0}).", error);
        return signal;
    }

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint SetSecurityInfo(SafeWaitHandle handle, int type, int information,
        nint owner, nint group, nint dacl, byte[] sacl);
}
