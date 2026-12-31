using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace UxtuMini.Platform;

internal static class StartupTask
{
    private const string Arguments = "--startup";
    private const string Source = "UXTU Mini";
    private const int InteractiveToken = 3, Highest = 1, LogonTrigger = 9, ExecuteAction = 0;
    private static string Exe => Path.Combine(AppContext.BaseDirectory, "UXTU Mini.exe");

    // Call these synchronous operations on a worker. Scheduler RPC and account lookup
    // can block. Keep each COM session, including teardown, on that same thread.
    internal static bool IsEnabled()
    {
        if (!SystemInfo.ProtectedLocation()) return false;
        using var user = WindowsIdentity.GetCurrent();
        using var scheduler = new Scheduler(user);
        dynamic? task = scheduler.Find();
        if (task is null) return false;
        return (bool)task.Enabled && scheduler.Owns(task);
    }

    internal static void SetEnabled(bool enable)
    {
        using var user = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("Sign-in startup requires an administrator account.");

        if (enable) VerifyExecutable();
        using var scheduler = new Scheduler(user);
        dynamic? existing = scheduler.Find();
        if (existing is not null)
        {
            if (!scheduler.Owns(existing))
                throw new InvalidOperationException("A different scheduled task uses Mini’s name. It was left unchanged.");
            if (!enable) scheduler.Delete();
            else existing.Enabled = true;
            return;
        }
        if (enable) scheduler.Create();
    }

    private static void VerifyExecutable()
    {
        var file = new FileInfo(Exe);
        if (!SystemInfo.ProtectedLocation() || !file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            !string.Equals(file.FullName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Install Mini in Program Files to enable sign-in startup.");
        var owner = file.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (owner is null || !(owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
                              owner.IsWellKnown(WellKnownSidType.LocalSystemSid)))
            throw new UnauthorizedAccessException("Mini’s executable must be owned by Administrators or SYSTEM.");
    }

    private sealed class Scheduler : IDisposable
    {
        private readonly Stack<object> objects = new();
        private readonly string sid;
        private readonly string name;
        private readonly dynamic service;
        private readonly dynamic folder;

        internal Scheduler(WindowsIdentity user)
        {
            sid = user.User?.Value ?? throw new UnauthorizedAccessException("Windows account unavailable.");
            name = $"{Source} - {sid}";
            try
            {
                var type = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
                service = Track(Activator.CreateInstance(type)!);
                service.Connect();
                folder = Track(service.GetFolder(@"\"));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal dynamic? Find()
        {
            try { return Track(folder.GetTask(name)); }
            catch (Exception ex) when (ex.HResult == unchecked((int)0x80070002)) { return null; }
        }

        internal void Delete() => folder.DeleteTask(name, 0);

        internal void Create()
        {
            dynamic definition = Track(service.NewTask(0));
            dynamic info = Track(definition.RegistrationInfo);
            info.Source = Source;
            info.Description = "Start UXTU Mini. Applying CPU settings at sign-in requires separate approval in Mini.";
            dynamic principal = Track(definition.Principal);
            principal.UserId = sid;
            principal.LogonType = InteractiveToken;
            principal.RunLevel = Highest;
            dynamic settings = Track(definition.Settings);
            settings.Priority = 4;
            settings.MultipleInstances = 2; // IgnoreNew
            settings.DisallowStartIfOnBatteries = false;
            settings.StopIfGoingOnBatteries = false;
            settings.ExecutionTimeLimit = "PT0S";
            dynamic triggers = Track(definition.Triggers);
            dynamic trigger = Track(triggers.Create(LogonTrigger));
            trigger.UserId = sid;
            dynamic actions = Track(definition.Actions);
            dynamic action = Track(actions.Create(ExecuteAction));
            action.Path = Exe;
            action.WorkingDirectory = AppContext.BaseDirectory;
            action.Arguments = Arguments;

            // TASK_CREATE refuses to replace a task that appeared since Find.
            Track(folder.RegisterTaskDefinition(name, definition, 2, sid, null, InteractiveToken));
        }

        internal bool Owns(dynamic task)
        {
            dynamic definition = Track(task.Definition);
            dynamic info = Track(definition.RegistrationInfo);
            if (info.Source != Source) return false;
            dynamic principal = Track(definition.Principal);
            if (principal.LogonType != InteractiveToken || principal.RunLevel != Highest ||
                !SameUser(principal.UserId)) return false;

            dynamic actions = Track(definition.Actions);
            dynamic triggers = Track(definition.Triggers);
            if (actions.Count != 1 || triggers.Count != 1) return false;
            dynamic action = Track(actions[1]);
            dynamic trigger = Track(triggers[1]);
            return action.Type == ExecuteAction && trigger.Type == LogonTrigger && trigger.Enabled &&
                   SameUser(trigger.UserId) && action.Arguments == Arguments &&
                   string.Equals((string)action.WorkingDirectory, AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals((string)action.Path, Exe, StringComparison.OrdinalIgnoreCase);
        }

        private bool SameUser(string? identity)
        {
            if (string.IsNullOrWhiteSpace(identity)) return false;
            if (identity.StartsWith("S-", StringComparison.OrdinalIgnoreCase)) return identity == sid;
            // Windows can return an account name even when registration used a SID.
            try { return new NTAccount(identity).Translate(typeof(SecurityIdentifier)).Value == sid; }
            catch (IdentityNotMappedException) { return false; }
        }

        private dynamic Track(object value)
        {
            objects.Push(value);
            return value;
        }

        public void Dispose()
        {
            // Release each acquired interface once, child objects before their parents.
            // Never force a shared runtime callable wrapper's reference count to zero.
            while (objects.TryPop(out var value))
                if (Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
        }
    }
}
