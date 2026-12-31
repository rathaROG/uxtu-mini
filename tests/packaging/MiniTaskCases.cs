using System;
using System.Collections.Generic;
using System.IO;

namespace UxtuMini.Maintenance
{
    // In-memory Task Scheduler shapes. No scheduler connection or Windows account lookup.
    internal static class MiniTaskCases
    {
        private const string Prefix = "UXTU Mini - ";
        private const string First = "S-1-5-21-111-222-333-1001", Second = "S-1-5-21-111-222-333-1002";

        internal static int Run(string tempRoot)
        {
            string directory = Path.Combine(tempRoot, "Program Files", "UXTU Mini");
            string first = Prefix + First, second = Prefix + Second;
            var folder = new Folder();
            folder.Tasks[first] = Task(directory, First);
            folder.Tasks[second] = Task(directory, Second, principal: @"TEST\Bob", trigger: @"TEST\Bob",
                enabled: false, working: directory.ToUpperInvariant());
            folder.Tasks["PawnIO"] = new { };
            folder.Tasks["UXTU Mini"] = new { };
            folder.Tasks[Prefix + "S-1-invalid"] = new { };
            folder.Tasks[first + " copy"] = new { };
            MiniTasks.ClearRoot(folder, directory, Resolve);
            if (folder.Deleted != 2 || folder.Tasks.Count != 4 || folder.Tasks.ContainsKey(first) ||
                folder.Tasks.ContainsKey(second)) throw new Exception("Sign-in tasks were not removed selectively.");
            MiniTasks.ClearRoot(folder, directory, Resolve);
            if (folder.Deleted != 2) throw new Exception("Repeated task cleanup was not idempotent.");
            int checks = 2;

            foreach (object other in new[]
            {
                Task(directory, Second),
                Task(directory, First, path: @"\Subfolder\" + first),
                Task(directory, First, source: "Different app"),
                Task(directory, First, principal: Second),
                Task(directory, First, trigger: Second),
                Task(directory, First, principal: @"TEST\Bob"),
                Task(directory, First, trigger: @"TEST\Unmapped"),
                Task(directory, First, logon: 5),
                Task(directory, First, level: 0),
                Task(directory, First, triggerType: 8),
                Task(directory, First, actionType: 5),
                Task(directory, First, extraAction: true),
                Task(directory, First, extraTrigger: true),
                Task(directory, First, arguments: "--startup --other"),
                Task(directory, First, working: tempRoot),
                Task(directory, First, exe: Path.Combine(tempRoot, "UXTU Mini.exe")),
                Task(directory, First, exe: Path.Combine(directory, "Other.exe"))
            })
            {
                folder.Tasks[first] = other;
                MiniTasks.ClearRoot(folder, directory, Resolve);
                if (!folder.Tasks.ContainsKey(first) || folder.Deleted != 2)
                    throw new Exception("Deleted a mismatched task in case " + checks);
                checks++;
            }

            folder.Tasks[first] = Task(directory, First);
            folder.DenyDelete = true;
            try { MiniTasks.ClearRoot(folder, directory, Resolve); }
            catch (UnauthorizedAccessException) { return checks + 1; }
            throw new Exception("An actual scheduler error was swallowed.");
        }

        private static string Resolve(string account)
        {
            return account == @"TEST\Bob" ? Second : null;
        }

        private static object Task(string directory, string sid, string path = null, string source = "UXTU Mini",
            string principal = null, string trigger = null, int logon = 3, int level = 1, int triggerType = 9,
            int actionType = 0, bool extraAction = false, bool extraTrigger = false, bool enabled = true,
            string arguments = "--startup", string working = null, string exe = null)
        {
            var action = new { Type = actionType, Arguments = arguments, WorkingDirectory = working ?? directory + @"\",
                Path = exe ?? Path.Combine(directory, "UXTU Mini.exe") };
            var start = new { Type = triggerType, UserId = trigger ?? sid, Enabled = enabled };
            return new
            {
                Name = Prefix + sid, Path = path ?? @"\" + Prefix + sid, Enabled = enabled,
                Definition = new
                {
                    RegistrationInfo = new { Source = source },
                    Principal = new { UserId = principal ?? sid, LogonType = logon, RunLevel = level },
                    Triggers = extraTrigger ? new Items(start, start) : new Items(start),
                    Actions = extraAction ? new Items(action, action) : new Items(action)
                }
            };
        }

        internal sealed class Items
        {
            private readonly object[] entries;
            internal Items(params object[] entries) { this.entries = entries; }
            public int Count { get { return entries.Length; } }
            public object this[int index] { get { return entries[index - 1]; } }
        }

        internal sealed class Folder
        {
            internal readonly Dictionary<string, object> Tasks = new Dictionary<string, object>();
            internal int Deleted;
            internal bool DenyDelete;
            public Items GetTasks(int flags)
            {
                if (flags != 1) throw new Exception("Hidden tasks were omitted.");
                var names = new List<object>();
                foreach (string name in Tasks.Keys) names.Add(new { Name = name });
                return new Items(names.ToArray());
            }
            public object GetTask(string name) { return Tasks[name]; }
            public void DeleteTask(string name, int flags)
            {
                if (DenyDelete) throw new UnauthorizedAccessException();
                if (flags != 0 || !Tasks.Remove(name)) throw new Exception("Unexpected task deletion.");
                Deleted++;
            }
        }
    }
}
