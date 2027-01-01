using System;
using System.IO;
using System.Security.AccessControl;
using System.Threading;

namespace UxtuMini;

// Compiled into both executables so they agree on the activation protocol.
internal static class WindowInstance
{
    // Local\ scopes both names to the interactive Windows session.
    internal static string Instance(string userSid) => @"Local\UXTUMini." + userSid;
    internal static string Show(string userSid) => Instance(userSid) + ".Show";

    internal static bool TryShow(string userSid, Action? beforeSignal = null)
    {
        try
        {
            // Don't keep a dead window's event alive while checking foreground access.
            if (beforeSignal != null)
            {
                if (!EventWaitHandleAcl.TryOpenExisting(Show(userSid), EventWaitHandleRights.Modify, out var probe))
                    return false;
                probe.Dispose();
                beforeSignal();
            }
            if (!EventWaitHandleAcl.TryOpenExisting(Show(userSid), EventWaitHandleRights.Modify, out var show))
                return false;
            using (show) return show.Set();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            return false;
        }
    }
}
