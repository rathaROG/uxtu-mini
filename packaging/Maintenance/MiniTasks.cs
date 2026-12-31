using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace UxtuMini.Maintenance
{
    // Keep this ownership check in sync with Mini.App/Platform/StartupTask.cs.
    // Uninstall can run as SYSTEM, so the task name supplies the expected user.
    internal static class MiniTasks
    {
        private const string Source = "UXTU Mini";
        private const string Prefix = Source + " - ";
        private const int IncludeHidden = 1, InteractiveToken = 3, Highest = 1;
        private const int LogonTrigger = 9, ExecuteAction = 0;

        internal static void Clear()
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!Environment.Is64BitProcess || String.IsNullOrEmpty(programs))
                throw new InvalidOperationException("Cannot locate the 64-bit Program Files folder.");

            try
            {
                using (var scope = new ComScope())
                {
                    var type = Type.GetTypeFromProgID("Schedule.Service", true);
                    dynamic service = scope.Track(Activator.CreateInstance(type));
                    service.Connect();
                    dynamic root = scope.Track((object)service.GetFolder(@"\"));
                    ClearRoot((object)root, Path.Combine(programs, Source), ResolveAccount);
                }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Could not clean up UXTU Mini sign-in tasks. " + ex.Message, ex);
            }
        }

        // The root folder and name lookup are replaceable with in-memory test doubles.
        internal static void ClearRoot(object root, string directory, Func<string, string> resolve)
        {
            dynamic folder = root;
            var candidates = new List<string>();
            using (var scope = new ComScope())
            {
                dynamic tasks = scope.Track((object)folder.GetTasks(IncludeHidden));
                int count = tasks.Count;
                for (int i = 1; i <= count; i++)
                {
                    dynamic entry = scope.Track((object)tasks[i]);
                    string name = entry.Name;
                    if (Candidate(name)) candidates.Add(name);
                }
            }

            // Don't mutate the indexed collection during enumeration. Reopen each
            // candidate and verify its current definition immediately before deletion.
            foreach (string name in candidates)
            {
                using (var scope = new ComScope())
                {
                    try
                    {
                        dynamic task = scope.Track((object)folder.GetTask(name));
                        if (Owns((object)task, name, directory, resolve, scope))
                            folder.DeleteTask(name, 0);
                    }
                    catch (FileNotFoundException) { } // Removed concurrently.
                    catch (COMException ex)
                    {
                        if (ex.ErrorCode != unchecked((int)0x80070002)) throw;
                    }
                }
            }
        }

        private static bool Candidate(string name)
        {
            if (name == null || !name.StartsWith(Prefix + "S-1-", StringComparison.Ordinal)) return false;
            string sid = name.Substring(Prefix.Length);
            try { return new SecurityIdentifier(sid).Value == sid; }
            catch (ArgumentException) { return false; }
        }

        private static bool Owns(object entry, string name, string directory, Func<string, string> resolve, ComScope scope)
        {
            dynamic task = entry;
            if ((string)task.Name != name || (string)task.Path != @"\" + name) return false;
            string sid = name.Substring(Prefix.Length);
            dynamic definition = scope.Track((object)task.Definition);
            dynamic info = scope.Track((object)definition.RegistrationInfo);
            if ((string)info.Source != Source) return false;
            dynamic principal = scope.Track((object)definition.Principal);
            if ((int)principal.LogonType != InteractiveToken || (int)principal.RunLevel != Highest ||
                !Matches((string)principal.UserId, sid, resolve)) return false;

            dynamic triggers = scope.Track((object)definition.Triggers);
            dynamic actions = scope.Track((object)definition.Actions);
            if ((int)triggers.Count != 1 || (int)actions.Count != 1) return false;
            dynamic trigger = scope.Track((object)triggers[1]);
            dynamic action = scope.Track((object)actions[1]);
            // A disabled task or trigger still belongs to the installation.
            if ((int)trigger.Type != LogonTrigger || !Matches((string)trigger.UserId, sid, resolve) ||
                (int)action.Type != ExecuteAction || (string)action.Arguments != "--startup") return false;
            string working = action.WorkingDirectory;
            return (String.Equals(working, directory, StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(working, directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) &&
                String.Equals((string)action.Path, Path.Combine(directory, Source + ".exe"), StringComparison.OrdinalIgnoreCase);
        }

        private static bool Matches(string account, string sid, Func<string, string> resolve)
        {
            if (String.IsNullOrWhiteSpace(account)) return false;
            return account.StartsWith("S-", StringComparison.OrdinalIgnoreCase) ? account == sid : resolve(account) == sid;
        }

        private static string ResolveAccount(string account)
        {
            try { return new NTAccount(account).Translate(typeof(SecurityIdentifier)).Value; }
            catch (IdentityNotMappedException) { return null; }
            catch (ArgumentException) { return null; }
        }

        private sealed class ComScope : IDisposable
        {
            private readonly Stack<object> objects = new Stack<object>();

            internal dynamic Track(object value)
            {
                if (Marshal.IsComObject(value)) objects.Push(value);
                return value;
            }

            public void Dispose()
            {
                while (objects.Count != 0) Marshal.ReleaseComObject(objects.Pop());
            }
        }
    }
}
