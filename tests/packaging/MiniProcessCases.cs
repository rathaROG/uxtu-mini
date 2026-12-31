using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;

namespace UxtuMini.Maintenance
{
    internal static class MiniProcessCases
    {
        // This fixture executable contains no application, device or setup entry point.
        internal static int StandIn(string[] args)
        {
            if (args.Length != 1 || (args[0] != "legacy" && args[0] != "current")) return 2;
            if (args[0] == "legacy")
            {
                Console.WriteLine("ready");
                Thread.Sleep(15000);
                return 3;
            }
            using (var exit = new EventWaitHandle(false, EventResetMode.AutoReset,
                @"Global\UXTUMini.Maintenance." + Process.GetCurrentProcess().Id))
            {
                Console.WriteLine("ready");
                return exit.WaitOne(15000) ? 42 : 3;
            }
        }

        internal static int Run(string root)
        {
            int checks = 0;
            string copy = Path.Combine(root, "UXTU Mini.exe");
            File.Copy(Assembly.GetExecutingAssembly().Location, copy, false);
            foreach (string mode in new[] { "current", "legacy" })
            using (var fixture = Process.Start(new ProcessStartInfo(copy, mode) {
                WorkingDirectory = root, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = false, RedirectStandardOutput = true
            }))
            {
                // Use only the child we created. Never enumerate running applications
                // or access the live machine-wide CPU mutex during these tests.
                try
                {
                    var ready = fixture.StandardOutput.ReadLineAsync();
                    if (!ready.Wait(5000) || ready.Result != "ready") throw new Exception("Test child unavailable.");
                    int calls = 0;
                    Action<Action> idle = delegate(Action work) { calls++; work(); };
                    MiniProcess.StopInstance(Path.Combine(root, "other"), fixture.Id, idle);
                    if (calls != 0 || fixture.HasExited) throw new Exception("Sibling application was affected.");
                    ++checks;
                    if (mode == "legacy")
                    {
                        bool blocked = false;
                        try { MiniProcess.StopInstance(root, fixture.Id, delegate { throw new TimeoutException(); }); }
                        catch (TimeoutException) { blocked = true; }
                        if (!blocked || fixture.HasExited) throw new Exception("Busy legacy writer was interrupted.");
                        ++checks;
                    }
                    MiniProcess.StopInstance(root, fixture.Id, idle);
                    if (!fixture.WaitForExit(1000) || fixture.ExitCode != (mode == "legacy" ? 0 : 42) ||
                        calls != (mode == "legacy" ? 1 : 0)) throw new Exception("Incorrect exit route for " + mode);
                    ++checks;
                }
                finally { fixture.WaitForExit(16000); }
            }
            return checks;
        }
    }
}
