using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace UxtuMini.Platform;

internal static class ExplorerLink
{
    // Get the desktop's automation object so Explorer opens the URL in its own
    // context. A newly created Shell.Application could run with Mini's privileges.
    internal static bool TryOpen(string url)
    {
        if (url != PawnStatus.Homepage) return false;
        GetWindowThreadProcessId(GetShellWindow(), out var shellPid);
        if (shellPid <= 0) return false;
        using var explorer = Process.GetProcessById(shellPid);
        if (!explorer.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase) ||
            !OpenProcessToken(explorer.SafeHandle, 0x0008 /* TOKEN_QUERY */, out var token))
            return false;
        using (token)
        {
            if (!GetTokenInformation(token, 20 /* TokenElevation */, out int elevated, sizeof(int), out var size) ||
                size != sizeof(int) || elevated != 0) return false;
        }

        var objects = new Stack<object>();
        dynamic Track(object value)
        {
            if (value is null || !Marshal.IsComObject(value)) throw new InvalidOperationException();
            objects.Push(value);
            return value;
        }

        try
        {
            var clsid = new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"); // ShellWindows
            dynamic windows = Track(Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, true)!)!);
            object location = 0, root = 0;
            const int desktop = 8, needDispatch = 1;
            dynamic window = Track(windows.FindWindowSW(ref location, ref root, desktop, out int hwnd, needDispatch));
            GetWindowThreadProcessId(hwnd, out var owner);
            if (owner != shellPid || explorer.HasExited) return false;
            dynamic view = Track(window.Document);
            dynamic application = Track(view.Application);
            application.ShellExecute(PawnStatus.Homepage, "", "", "open", 1);
            return true;
        }
        finally
        {
            while (objects.TryPop(out var item)) Marshal.ReleaseComObject(item);
        }
    }

    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int processId);

    [DllImport("advapi32.dll")]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll")]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        out int value, int length, out int returned);
}
