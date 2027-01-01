using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using UxtuMini.Overlay;

namespace UxtuMini.Platform;

internal sealed class Preferences
{
    public bool StartInTray { get; set; }
    public bool ShowSkipReminder { get; set; } = true;
    public int ReapplySeconds { get; set; }
    public string CloseMode { get; set; } = "Tray";
    public string Theme { get; set; } = "System";
    public string ColorVibe { get; set; } = UxtuMini.Theme.Vibes[0].Name;
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public int? WindowLeft { get; set; }
    public int? WindowTop { get; set; }
    public OverlayOptions Overlay { get; set; } = new();

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UXTU Mini", "preferences.json");

    public static Preferences Load() => ReadFrom(FilePath);

    internal static Preferences ReadFrom(string path)
    {
        try
        {
            if (new FileInfo(path).Length > 65536) return new();
            var value = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path)) ?? new();
            if (!SignInPlan.RepeatIntervals.Contains(value.ReapplySeconds)) value.ReapplySeconds = 0;
            value.Overlay = value.Overlay?.Normalize() ?? new();
            if (value.CloseMode != "Exit") value.CloseMode = "Tray";
            if (value.Theme is not ("Dark" or "Light")) value.Theme = "System";
            value.ColorVibe = UxtuMini.Theme.FindVibe(value.ColorVibe).Name;
            if (value.WindowWidth is not (>= MainWindow.MinimumWidth and <= short.MaxValue)) value.WindowWidth = null;
            if (value.WindowHeight is not (>= MainWindow.MinimumHeight and <= short.MaxValue)) value.WindowHeight = null;
            return value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        AtomicFile.Write(FilePath, this);
    }
}

internal static class AtomicFile
{
    internal static void Write<T>(string file, T data, JsonSerializerOptions? options = null)
    {
        string temporary = file + "." + Guid.NewGuid().ToString("N");
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, data, options);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, file, true);
    }
}

internal static class PrivateStore
{
    private static readonly SecurityIdentifier Admin = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier SystemUser = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly Lazy<string> Root = new(() => ProtectedDirectory(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "UXTU Mini")));
    internal static string MachinePath => Root.Value;
    internal static string DirectoryPath => ProtectedDirectory(Path.Combine(MachinePath, UserSid));
    internal static string UserSid => WindowsIdentity.GetCurrent().User!.Value;

    private static string ProtectedDirectory(string path)
    {
        var info = new DirectoryInfo(path);
        if (!info.Exists)
        {
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(true, false);
            acl.SetOwner(Admin);
            foreach (var owner in new[] { Admin, SystemUser })
                acl.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
            info.Create(acl);
            info.Refresh();
        }
        var actual = info.GetAccessControl();
        var sid = actual.GetOwner(typeof(SecurityIdentifier));
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || !actual.AreAccessRulesProtected ||
            !(Admin.Equals(sid) || SystemUser.Equals(sid)))
            throw new UnauthorizedAccessException("Mini's recovery folder is not protected.");
        foreach (FileSystemAccessRule rule in actual.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if (rule.AccessControlType == AccessControlType.Allow &&
                !Admin.Equals(rule.IdentityReference) && !SystemUser.Equals(rule.IdentityReference))
                throw new UnauthorizedAccessException("Unexpected recovery folder permissions.");
        return path;
    }
}

