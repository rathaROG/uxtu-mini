using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Xml;

namespace UxtuMini.Maintenance
{
    internal static class MiniData
    {
        private const string Product = "UXTU Mini";
        private const string Journal = "last-dispatch.json";

        internal static void Clear()
        {
            string data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData,
                Environment.SpecialFolderOption.DoNotVerify);
            if (!Environment.Is64BitProcess || String.IsNullOrEmpty(data))
                throw new InvalidOperationException("Cannot locate Mini's 64-bit machine data.");
            // This volatile token belongs to the kernel session, not the installation.
            string boot = null;
            using (var marker = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\UXTU Mini Session"))
            {
                if (marker != null)
                {
                    boot = marker.GetValue("Token", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    if (!Token(boot)) throw new InvalidDataException("Invalid Mini boot marker. Restart Windows first.");
                }
            }
            ClearLocations(data, Profiles(), boot, MiniFrames.Stop);
        }

        private static bool Sid(string name)
        {
            if (!name.StartsWith("S-1-", StringComparison.Ordinal)) return false;
            try { return new SecurityIdentifier(name).Value == name; }
            catch (ArgumentException) { return false; }
        }

        private static IEnumerable<string> Profiles()
        {
            // Never expand user-controlled shell folders or environment variables as SYSTEM.
            using (var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList"))
            {
                if (list == null) throw new IOException("Cannot locate Windows profiles.");
                foreach (string sid in list.GetSubKeyNames())
                {
                    if (!Sid(sid)) continue;
                    using (var profile = list.OpenSubKey(sid))
                    {
                        if (profile == null) continue;
                        var path = profile.GetValue("ProfileImagePath", null,
                            RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                        if (String.IsNullOrEmpty(path)) continue;
                        if (path.StartsWith(@"%SystemDrive%\", StringComparison.OrdinalIgnoreCase))
                            path = Path.GetPathRoot(Environment.SystemDirectory) + path.Substring(14);
                        if (path.StartsWith(@"%SystemRoot%\", StringComparison.OrdinalIgnoreCase))
                            path = Path.Combine(Path.GetDirectoryName(Environment.SystemDirectory), path.Substring(13));
                        yield return path;
                    }
                }
            }
        }

        // The offline harness supplies only isolated directories, a synthetic boot and no ETW callback.
        internal static void ClearLocations(string data, IEnumerable<string> profiles, string boot, Action<byte[]> stop)
        {
            Visit(data, true, boot, stop);
            foreach (string profile in profiles) Visit(profile, false, null, null);
        }

        private static void Visit(string root, bool machine, string boot, Action<byte[]> stop)
        {
            // Only local absolute drive paths from the machine profile list are eligible.
            if (root.Length < 3 || root[1] != ':' || root[2] != '\\' ||
                !Char.IsLetter(root[0]) || root.IndexOfAny(new[] { '/', ':', '\0' }, 2) >= 0) return;
            string drive = root.Substring(0, 3);
            if (GetDriveType(drive) != 3) return; // DRIVE_FIXED
            string path = root.Substring(3).TrimEnd('\\') + (machine ? @"\" : @"\AppData\Local\") + Product;
            var held = new Stack<SafeFileHandle>();
            try
            {
                // Open each component relative to its pinned parent without following
                // reparse points. Neither enumeration nor deletion reopens a path.
                var dir = CreateFile(drive, ReadAttributes, 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
                held.Push(dir);
                if (dir.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                string[] parts = path.Split('\\');
                for (int i = 0; i < parts.Length; ++i)
                {
                    dir = Open(dir, parts[i], i == parts.Length - 1 ? Kind.Folder : Kind.Parent);
                    if (dir == null) return;
                    held.Push(dir);
                }
                if (machine && stop != null && !Protected(dir)) stop = null;
                CleanDirectory(dir, machine ? Journal : "preferences.json", boot, stop);
            }
            catch (Exception ex)
            {
                throw new IOException("Could not clean " + drive + path + ". " + ex.Message, ex);
            }
            finally { while (held.Count != 0) held.Pop().Dispose(); }
        }

        private static bool Token(string value)
        {
            Guid id;
            return Guid.TryParseExact(value, "N", out id) && id != Guid.Empty && value == id.ToString("N");
        }

        private static void CleanDirectory(SafeFileHandle dir, string primary, string boot, Action<byte[]> stop)
        {
            foreach (string name in Names(dir))
            {
                if (primary == Journal && Sid(name))
                {
                    using (var user = Open(dir, name, Kind.Folder))
                        if (user != null) CleanDirectory(user, "results.json", null,
                            stop != null && Protected(user) ? stop : null);
                    continue;
                }
                bool owner = primary == "results.json" && name == "frames.owner";
                if (name != primary && !owner &&
                    !(name.StartsWith(primary + ".", StringComparison.Ordinal) && Token(name.Substring(primary.Length + 1))) &&
                    !(primary == "results.json" && name.StartsWith("results.json.invalid-", StringComparison.Ordinal) &&
                        Token(name.Substring("results.json.invalid-".Length)))) continue;
                Kind kind = name == Journal ? Kind.Journal : owner && stop != null ? Kind.Owner : Kind.File;
                using (var file = Open(dir, name, kind))
                {
                    if (file == null) continue;
                    if (kind == Kind.File) { Remove(file, false); continue; }
                    using (var stream = new FileStream(file, kind == Kind.Journal ? FileAccess.ReadWrite : FileAccess.Read))
                    {
                        if (kind == Kind.Journal && KeepInterlock(stream, boot)) continue;
                        if (kind == Kind.Owner && stream.Length == 20)
                        {
                            byte[] record = new BinaryReader(stream).ReadBytes(20);
                            if (record.Length == 20) stop(record);
                        }
                        Remove(file, false);
                    }
                }
            }
            Remove(dir, true); // The filesystem refuses a nonempty directory.
        }

        [DataContract]
        private sealed class Status
        {
            [DataMember] public string State { get; set; }
            [DataMember] public string Boot { get; set; }
            [DataMember] public int Schema { get; set; }
        }

        private static bool KeepInterlock(FileStream file, string boot)
        {
            Status status = null;
            try
            {
                if (file.Length <= 1024 * 1024)
                    status = (Status)new DataContractJsonSerializer(typeof(Status)).ReadObject(file);
            }
            catch (SerializationException) { }
            catch (XmlException) { }

            // Match SessionJournal.BlockReason. An undecodable/legacy guard must
            // still require a restart on reinstall, without retaining personal data.
            string guard = "{\"State\":\"Unknown\",\"Boot\":\"legacy\",\"Schema\":0}";
            if (status != null && !String.IsNullOrEmpty(status.Boot) &&
                (status.Schema == 0 || status.Schema == 2 && Token(status.Boot)))
            {
                if (status.State == "Complete") return false;
                if (status.Schema == 2 && (status.State == "Pending" || status.State == "Unknown"))
                {
                    if (status.Boot != boot) return false;
                    guard = "{\"State\":\"Unknown\",\"Boot\":\"" + status.Boot + "\",\"Schema\":2}";
                }
            }
            byte[] bytes = Encoding.UTF8.GetBytes(guard);
            file.Position = 0;
            file.Write(bytes, 0, bytes.Length);
            file.SetLength(bytes.Length);
            file.Flush(true);
            return true;
        }

        // A trace marker can affect a system ETW session. Trust it only under
        // both of the protected directories required by Mini's PrivateStore.
        private static bool Protected(SafeFileHandle dir)
        {
            byte[] bytes = new byte[65536];
            uint size;
            if (!GetKernelObjectSecurity(dir, 5, bytes, (uint)bytes.Length, out size))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var acl = new RawSecurityDescriptor(bytes, 0);
            if (!Trusted(acl.Owner) || (acl.ControlFlags & ControlFlags.DiscretionaryAclProtected) == 0 ||
                acl.DiscretionaryAcl == null) return false;
            foreach (GenericAce ace in acl.DiscretionaryAcl)
            {
                var rule = ace as QualifiedAce;
                if (rule == null || rule.AceQualifier == AceQualifier.AccessAllowed && !Trusted(rule.SecurityIdentifier))
                    return false;
            }
            return true;
        }

        private static bool Trusted(SecurityIdentifier sid)
        {
            return sid != null && (sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
                sid.IsWellKnown(WellKnownSidType.LocalSystemSid));
        }

        private enum Kind { Parent, Folder, File, Owner, Journal }
        private const uint ReadAttributes = 0x100080; // SYNCHRONIZE | FILE_READ_ATTRIBUTES
        private static SafeFileHandle Open(SafeFileHandle parent, string name, Kind kind)
        {
            if (name.Length == 0 || name.Length > 255 || name == "." || name == ".." ||
                name.IndexOfAny(new[] { '\\', '/', ':', '\0' }) >= 0) return null;
            bool directory = kind == Kind.Parent || kind == Kind.Folder;
            uint rights = ReadAttributes;
            if (kind != Kind.Parent) rights |= 0x10000; // DELETE
            if (kind == Kind.Folder) rights |= 0x20001; // READ_CONTROL | FILE_LIST_DIRECTORY
            if (kind == Kind.Journal) rights |= 3;
            if (kind == Kind.Owner) rights |= 1;
            var text = GCHandle.Alloc(name, GCHandleType.Pinned);
            var length = (ushort)(2 * name.Length);
            var unicode = GCHandle.Alloc(new UnicodeName { Length = length, MaximumLength = length,
                Buffer = text.AddrOfPinnedObject() }, GCHandleType.Pinned);
            SafeFileHandle handle;
            try
            {
                var attributes = new ObjectAttributes { Size = Marshal.SizeOf(typeof(ObjectAttributes)),
                    Root = parent.DangerousGetHandle(), Name = unicode.AddrOfPinnedObject(), Flags = 0x1040 };
                IoStatus io;
                // OBJ_DONT_REPARSE, FILE_OPEN_REPARSE_POINT, synchronous I/O.
                int status = NtOpenFile(out handle, rights, ref attributes, out io, directory ? 3u : 0u,
                    0x200020u | (directory ? 1u : 0x40u));
                if (status != 0)
                {
                    if (handle != null) handle.Dispose();
                    int error = RtlNtStatusToDosError(status);
                    if (error == 2 || error == 3 || error == 267 || status == unchecked((int)0xC00000BA) ||
                        status == unchecked((int)0xC000050B)) return null; // absent, wrong kind, or reparse
                    var failure = new Win32Exception(error);
                    throw new IOException("Cannot open " + name + ". " + failure.Message, failure);
                }
            }
            finally { unicode.Free(); text.Free(); GC.KeepAlive(parent); }
            HandleInfo info;
            if (!GetFileInformationByHandle(handle, out info))
            {
                var error = new Win32Exception(Marshal.GetLastWin32Error());
                handle.Dispose();
                throw error;
            }
            if ((info.Attributes & FileAttributes.ReparsePoint) == 0 && (directory || info.Links == 1)) return handle;
            handle.Dispose();
            return null;
        }

        private static List<string> Names(SafeFileHandle dir)
        {
            var names = new List<string>();
            const int size = 16384;
            var data = Marshal.AllocHGlobal(size);
            try
            {
                while (GetFileInformationByHandleEx(dir, 14, data, size)) // FileFullDirectoryInfo
                {
                    int next;
                    for (int offset = 0; ; offset += next)
                    {
                        // FILE_FULL_DIR_INFO: name length in bytes at 60, UTF-16 at 68.
                        next = Marshal.ReadInt32(data, offset);
                        int bytes = Marshal.ReadInt32(data, offset + 60);
                        names.Add(Marshal.PtrToStringUni(IntPtr.Add(data, offset + 68), bytes / 2));
                        if (next == 0) break;
                    }
                }
                int error = Marshal.GetLastWin32Error();
                if (error != 18) throw new Win32Exception(error); // ERROR_NO_MORE_FILES
                return names;
            }
            finally { Marshal.FreeHGlobal(data); }
        }

        private static void Remove(SafeFileHandle handle, bool directory)
        {
            byte delete = 1;
            if (SetFileInformationByHandle(handle, 4, ref delete, 1)) return; // FileDispositionInfo
            int error = Marshal.GetLastWin32Error();
            if (!directory || error != 145) throw new Win32Exception(error); // ERROR_DIR_NOT_EMPTY
        }

        [StructLayout(LayoutKind.Sequential)] private struct UnicodeName
        { public ushort Length, MaximumLength; public IntPtr Buffer; }
        [StructLayout(LayoutKind.Sequential)] private struct ObjectAttributes
        { public int Size; public IntPtr Root, Name; public uint Flags; public IntPtr Security, Quality; }
        [StructLayout(LayoutKind.Sequential)] private struct IoStatus
        { public IntPtr Status, Information; }
        [StructLayout(LayoutKind.Explicit, Size = 52)] private struct HandleInfo
        { [FieldOffset(0)] public FileAttributes Attributes; [FieldOffset(40)] public uint Links; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetDriveType(string root);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, int share, IntPtr security,
            int disposition, int flags, IntPtr template);
        [DllImport("ntdll.dll")]
        private static extern int NtOpenFile(out SafeFileHandle handle, uint access, ref ObjectAttributes attributes,
            out IoStatus io, uint share, uint options);
        [DllImport("ntdll.dll")]
        private static extern int RtlNtStatusToDosError(int status);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out HandleInfo info);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int type, IntPtr buffer, int size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int type, ref byte info, int size);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetKernelObjectSecurity(SafeFileHandle handle, uint what, byte[] data, uint size, out uint used);
    }
}
