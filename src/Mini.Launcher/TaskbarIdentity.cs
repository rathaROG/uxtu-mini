using System.Diagnostics;
using System.Runtime.InteropServices;

namespace UxtuMini;

// Keep this stable across versions. Explorer uses the matching Start shortcut
// for pinning and relaunching, including when Mini was started at sign-in.
internal static class TaskbarIdentity
{
    internal const string Id = "UXTUMini.Desktop";

    internal static void Apply()
    {
        int hr = SetCurrentProcessExplicitAppUserModelID(Id);
        if (hr < 0) Trace.TraceWarning("Windows could not set Mini's taskbar identity (0x{0:X8}).", hr);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}
