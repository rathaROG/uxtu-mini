using System;
using System.IO;

namespace UxtuMini.Maintenance
{
    internal static class MaintenanceFailureCases
    {
        // Every report goes to a local delegate. Never call WriteEvent or the setup entry point.
        private static string Capture(string command, Exception failure)
        {
            string text = null;
            int calls = 0;
            int exit = MaintenanceFailure.Report(command, failure, delegate(string message)
            {
                calls++;
                text = message;
            });
            if (exit != 1 || calls != 1 || String.IsNullOrEmpty(text) || text.Length > 320)
                throw new Exception("Expected a single short diagnostic and a nonzero setup result.");
            return text;
        }

        internal static int Run(string root)
        {
            if (!Path.IsPathRooted(root) || Path.GetFullPath(root) != root || root.Length <= 3 || root[1] != ':')
                throw new ArgumentException("Expected an isolated absolute fixture path.");
            int checks = 0;
            Action<bool, string> check = delegate(bool ok, string description)
            {
                if (!ok) throw new InvalidOperationException(description);
                checks++;
            };
            string profile = Path.Combine(root, "SyntheticUser");
            string settings = Path.Combine(profile, "AppData", "Local", "UXTU Mini");
            Directory.CreateDirectory(settings);
            string preferences = Path.Combine(settings, "preferences.json");
            File.WriteAllText(preferences, "Private fixture");
            Action clear = delegate
            {
                MiniData.ClearLocations(Path.Combine(root, "Machine"), new[] { profile }, null, null);
            };
            using (File.Open(preferences, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                IOException locked = null;
                try { clear(); }
                catch (IOException ex) { locked = ex; }
                check(locked != null, "A locked preferences file must fail cleanup.");
                string text = Capture("cleanup", locked);
                check(text.Contains("preferences.json") && text.Contains("in use") &&
                    !text.Contains("SyntheticUser") && !text.Contains(root) && !text.Contains("Private fixture"),
                    "A locked file diagnostic needs the filename and reason without profile details.");
            }
            check(File.ReadAllText(preferences) == "Private fixture", "A locked file remains intact.");
            clear();
            check(!File.Exists(preferences), "An unlocked file can be removed on retry.");

            var busy = new TimeoutException("Mini is still applying CPU settings.");
            check(Capture("stop", busy).Contains(busy.Message), "Report an active CPU writer.");
            var link = new IOException("Unexpected link under the Mini installation.");
            check(Capture("prepare", link).Contains(link.Message), "Identify an unsafe installation path.");
            check(Capture("finish", new UnauthorizedAccessException()).Contains("denied access"),
                "Identify an access denial during the commit step.");
            var task = new InvalidOperationException("Could not clean up UXTU Mini sign-in tasks.",
                new UnauthorizedAccessException());
            check(Capture("cleanup", task).Contains("Sign-in tasks"), "Identify the failed cleanup step.");
            var unsafeText = new IOException("Untrusted%1\r\n" + profile);
            string sanitized = Capture("unknown%2", unsafeText);
            check(!sanitized.Contains("Untrusted") && !sanitized.Contains("%") && !sanitized.Contains(profile),
                "Do not log untrusted arguments, paths or insertion strings.");
            check(MaintenanceFailure.Report("rollback", link, delegate { throw new IOException("Log unavailable."); }) == 1,
                "Logging failure cannot turn setup into a success.");
            return checks;
        }
    }
}
