using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace UxtuMini.Platform;

// Called under Mini's machine-wide writer mutex. The kernel owns the lifetime
// of this key. No clock comparison, persisted token cache or sign-out cleanup.
internal static class BootMarker
{
    private const string Path = @"SOFTWARE\UXTU Mini Session";
    private const string Token = "Token";
    private const int FileNotFound = 2, OpenLink = 8, CreatedNewKey = 1;
    private const int ReadAccess = (int)RegistryRights.ReadKey | 0x0100; // KEY_WOW64_64KEY
    private static readonly nint LocalMachine = unchecked((int)0x80000002);
    private static readonly SecurityIdentifier Admin = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier SystemUser = new(WellKnownSidType.LocalSystemSid, null);

    internal static string? Read()
    {
        // RegistryKey.OpenSubKey can return null on errors other than absence.
        // Open the key itself, without following a registry symbolic link.
        int error = RegOpenKeyExW(LocalMachine, Path, OpenLink, ReadAccess, out var handle);
        using (handle)
        {
            if (error == FileNotFound) return null;
            if (error != 0) throw new Win32Exception(error);
            using var key = RegistryKey.FromHandle(handle, RegistryView.Registry64);
            VerifyProtection(key);
            if (key.GetValueKind(Token) != RegistryValueKind.String ||
                key.GetValue(Token, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string value ||
                !Guid.TryParseExact(value, "N", out var id) || id == Guid.Empty || value != id.ToString("N"))
                throw new InvalidDataException("Invalid Mini session marker. Restart Windows before tuning.");
            return value;
        }
    }

    internal static string GetOrCreate()
    {
        if (Read() is string existing) return existing;

        var security = new RegistrySecurity();
        security.SetOwner(Admin);
        security.SetAccessRuleProtection(true, false);
        foreach (var owner in new[] { Admin, SystemUser })
            security.AddAccessRule(new RegistryAccessRule(owner, RegistryRights.FullControl,
                InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));

        // Set the DACL at creation, never after writing the token. Check disposition
        // so an existing or interrupted marker is never repaired or replaced here.
        var descriptor = GCHandle.Alloc(security.GetSecurityDescriptorBinaryForm(), GCHandleType.Pinned);
        try
        {
            var attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                Descriptor = descriptor.AddrOfPinnedObject()
            };
            int error = RegCreateKeyExW(LocalMachine, Path, 0, 0, RegistryOptions.Volatile,
                ReadAccess | (int)RegistryRights.SetValue, ref attributes, out var handle, out int disposition);
            using (handle)
            {
                if (error != 0) throw new Win32Exception(error);
                if (disposition != CreatedNewKey)
                    return Read() ?? throw new IOException("Mini session marker disappeared during creation.");

                using var key = RegistryKey.FromHandle(handle, RegistryView.Registry64);
                VerifyProtection(key);
                string token = Guid.NewGuid().ToString("N");
                key.SetValue(Token, token, RegistryValueKind.String);
                if (Read() != token) throw new IOException("Could not verify Mini's new session marker.");
                return token;
            }
        }
        finally { descriptor.Free(); }
    }

    private static void VerifyProtection(RegistryKey key)
    {
        var security = key.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        var descriptor = new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0);
        if (!security.AreAccessRulesProtected || descriptor.Owner is not { } owner ||
            !(Admin.Equals(owner) || SystemUser.Equals(owner)) ||
            descriptor.DiscretionaryAcl is not { Count: 2 } acl)
            throw new UnauthorizedAccessException("Mini's session marker is not protected.");

        bool admin = false, system = false;
        foreach (GenericAce entry in acl)
        {
            if (entry is not CommonAce { AceType: AceType.AccessAllowed, AceFlags: AceFlags.None } allow ||
                allow.AccessMask != (int)RegistryRights.FullControl)
                throw new UnauthorizedAccessException("Unexpected Mini session marker permissions.");
            admin |= Admin.Equals(allow.SecurityIdentifier);
            system |= SystemUser.Equals(allow.SecurityIdentifier);
        }
        if (!admin || !system)
            throw new UnauthorizedAccessException("Mini's session marker requires Administrators and SYSTEM.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public nint Descriptor;
        public int InheritHandle;
    }

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RegOpenKeyExW(nint root, string path, int options, int access,
        out SafeRegistryHandle handle);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RegCreateKeyExW(nint root, string path, int reserved, nint keyClass,
        RegistryOptions options, int access, ref SecurityAttributes attributes,
        out SafeRegistryHandle handle, out int disposition);
}
