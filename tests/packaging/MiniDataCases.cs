using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace UxtuMini.Maintenance
{
    internal static class MiniDataCases
    {
        private static string Put(string directory, string name, string text)
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, name);
            File.WriteAllText(path, text);
            return path;
        }

        internal static int Run(string tempRoot)
        {
            if (!Path.IsPathRooted(tempRoot) || tempRoot != Path.GetFullPath(tempRoot) ||
                tempRoot.Length <= 3 || tempRoot[1] != ':')
                throw new ArgumentException("Expected an isolated absolute fixture path.");
            int checks = 0;
            Action<bool, string> check = delegate(bool ok, string description)
            {
                if (!ok) throw new InvalidOperationException(description);
                ++checks;
            };
            const string app = "UXTU Mini";
            const string journal = "last-dispatch.json";
            const string settings = "preferences.json";
            const string sid = "S-1-5-21-111-222-333-1001";
            string boot = Guid.NewGuid().ToString("N");
            string other = Guid.NewGuid().ToString("N");
            string root = Path.Combine(tempRoot, "MiniData-" + Guid.NewGuid().ToString("N"));
            string data = Path.Combine(root, "Machine");
            string machine = Path.Combine(data, app);
            string reports = Path.Combine(machine, sid);
            string alice = Path.Combine(root, "Alice");
            string bob = Path.Combine(root, "Bob");
            string local = Path.Combine(alice, "AppData", "Local");
            string prefs = Path.Combine(local, app);
            string bobPrefs = Path.Combine(bob, "AppData", "Local", app);
            string[] profiles = { alice, bob, Path.Combine(root, "Missing") };
            // No installed product, profile lookup, registry marker or real frame callback.
            Action clean = delegate { MiniData.ClearLocations(data, profiles, boot, null); };
            Directory.CreateDirectory(root);
            clean();
            check(Directory.GetFileSystemEntries(root).Length == 0, "Absent data stays absent");

            var known = new[]
            {
                Put(machine, journal, "{\"Boot\":\"" + boot + "\",\"Schema\":2,\"State\":\"Complete\"}"),
                Put(machine, journal + "." + other, "staging"),
                Put(reports, "results.json", "history"),
                Put(reports, "results.json.invalid-" + other, "backup"),
                Put(reports, "results.json." + other, "staging"),
                Put(reports, "frames.owner", "invalid marker"),
                Put(Path.Combine(machine, "S-1-5-18"), "frames.owner", new string('x', 20)),
                Put(prefs, settings, "first"),
                Put(prefs, settings + "." + other, "staging"),
                Put(bobPrefs, settings, "second")
            };
            var unrelated = new[]
            {
                Put(Path.Combine(local, "PawnIO"), settings, "keep"),
                Put(Path.Combine(local, "Temp", "UXTU-Mini-Dotnet10"), settings, "keep"),
                Put(prefs, settings + ".backup", "keep"),
                Put(prefs, "results.json", "keep"),
                Put(prefs, settings + "." + other + ".extra", "keep"),
                Put(Path.Combine(machine, "notes"), "results.json", "keep"),
                Put(Path.Combine(machine, sid + ".bak"), "frames.owner", "keep"),
                Put(reports, "results.json.invalid-not-a-guid", "keep"),
                Put(Path.Combine(reports, "nested"), "results.json", "keep"),
                Put(machine, "preferences.json", "keep")
            };
            clean();
            clean();
            check(Array.TrueForAll(known, p => !File.Exists(p)), "Exact data and staged files are removed");
            check(Array.TrueForAll(unrelated, p => File.ReadAllText(p) == "keep"), "Unrelated files survive repeated cleanup");
            check(!Directory.Exists(bobPrefs) && Directory.Exists(Path.GetDirectoryName(bobPrefs)) &&
                !Directory.Exists(Path.Combine(machine, "S-1-5-18")), "Only empty Mini directories are removed");

            foreach (string state in new[] { "Pending", "Unknown" })
            {
                string path = Put(machine, journal, "{\"State\":\"" + state + "\",\"Schema\":2,\"Boot\":\"" +
                    boot + "\",\"User\":\"private\",\"SavedInputs\":{\"Core\":-50}}");
                clean();
                string guard = File.ReadAllText(path);
                check(guard.Contains(boot) && guard.Contains("Unknown") && !guard.Contains("private") &&
                    !guard.Contains("SavedInputs"), "Only the anonymous same-boot interlock survives " + state);
                MiniData.ClearLocations(data, profiles, other, null);
                check(!File.Exists(path), "A stale boot interlock is removed");
            }
            string invalid = Put(machine, journal, "{\"User\":\"private\"");
            clean();
            check(File.ReadAllText(invalid).Contains("Unknown") && !File.ReadAllText(invalid).Contains("private"),
                "Unreadable history still requires restart without exposing personal data");
            Put(machine, journal, "{\"Boot\":\"old\",\"State\":\"Complete\"}");
            clean();
            check(!File.Exists(invalid), "Completed legacy journal is removable");

            string busy = Put(bobPrefs, settings, "locked");
            bool refused = false;
            using (File.Open(busy, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try { clean(); }
                catch (IOException) { refused = true; }
            }
            check(refused && File.Exists(busy), "A busy file produces a visible error");
            clean();
            check(!Directory.Exists(bobPrefs), "Cleanup can be retried after a busy file closes");

            string outside = Put(root, "other-file", "unchanged");
            string hard = Path.Combine(prefs, settings);
            if (!CreateHardLink(hard, outside, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
            clean();
            check(File.Exists(hard) && File.ReadAllText(outside) == "unchanged", "Hard links are skipped");

            // Creating symbolic links requires Developer Mode or the corresponding
            // privilege. Never change host settings to obtain it.
            string redirected = Path.Combine(root, "Redirected");
            string target = Put(Path.Combine(root, "Unrelated", app), settings, "unchanged");
            string parent = Directory.CreateDirectory(Path.Combine(redirected, "AppData")).FullName;
            string link = Path.Combine(parent, "Local");
            if (CreateSymbolicLink(link, Path.Combine(root, "Unrelated"), 3))
            {
                try
                {
                    MiniData.ClearLocations(data, new[] { redirected }, boot, null);
                    check(File.ReadAllText(target) == "unchanged", "A redirected parent is never traversed");
                }
                finally { Directory.Delete(link); }
            }
            else
            {
                int error = Marshal.GetLastWin32Error();
                if (error != 1314 && error != 87) throw new Win32Exception(error);
            }
            return checks;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLink(string link, string target, IntPtr security);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool CreateSymbolicLink(string link, string target, int flags);
    }
}
