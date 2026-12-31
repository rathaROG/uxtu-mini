using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.RegularExpressions;

namespace UxtuMini.Maintenance
{
    // Both setup paths can replace an older script install. Keep its original
    // folder intact until the new package is committed, including on MSI rollback.
    internal sealed class ZipUpgrade
    {
        private const string Marker = ".uxtu-mini-install.json";
        private readonly string current, previous;
        private readonly Action<string> verifyOwner;
        private readonly Action<string> stop;

        internal ZipUpgrade(string programs, Action<string> verifyOwner, Action<string> stop)
        {
            current = Path.Combine(programs, "UXTU Mini");
            previous = current + ".previous-zip";
            this.verifyOwner = verifyOwner;
            this.stop = stop;
        }

        [DataContract]
        private sealed class Inventory
        {
            [DataMember] public string Product { get; set; }
            [DataMember] public int Schema { get; set; }
            [DataMember] public Item[] Files { get; set; }
        }

        [DataContract]
        private sealed class Item
        {
            [DataMember] public string Path { get; set; }
            [DataMember] public string SHA256 { get; set; }
        }

        internal static void VerifyOwner(string path)
        {
            FileSystemSecurity acl = Directory.Exists(path) ?
                (FileSystemSecurity)Directory.GetAccessControl(path) : File.GetAccessControl(path);
            var owner = (SecurityIdentifier)acl.GetOwner(typeof(SecurityIdentifier));
            if ((!owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) &&
                 !owner.IsWellKnown(WellKnownSidType.LocalSystemSid)) ||
                (Directory.Exists(path) && !acl.AreAccessRulesProtected))
                throw new IOException("Unrecognized Mini installation permissions.");
            const FileSystemRights modify = FileSystemRights.Write | FileSystemRights.Delete |
                FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership | FileSystemRights.DeleteSubdirectoriesAndFiles;
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                var sid = (SecurityIdentifier)rule.IdentityReference;
                if (rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & modify) != 0 &&
                    !sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) &&
                    !sid.IsWellKnown(WellKnownSidType.LocalSystemSid))
                    throw new IOException("Mini installation is writable by another account.");
            }
        }

        internal static bool Exists(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Unexpected link under the Mini installation.");
                return true;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        private Dictionary<string, string> Read(string root)
        {
            string marker = Path.Combine(root, Marker);
            if (!Exists(root) || !Exists(marker) || new FileInfo(marker).Length > 4 * 1024 * 1024)
                throw new IOException("The folder has no recognized Mini ZIP inventory. Check for an installed MSI first. Back up and move any old manual copy aside before retrying.");
            verifyOwner(root);
            verifyOwner(marker);
            Inventory data;
            // Windows PowerShell writes a UTF-8 BOM, PowerShell 7 usually does not.
            var bytes = System.Text.Encoding.UTF8.GetBytes(File.ReadAllText(marker));
            using (var stream = new MemoryStream(bytes))
                data = (Inventory)new DataContractJsonSerializer(typeof(Inventory)).ReadObject(stream);
            if (data == null || data.Product != "UXTU Mini" || data.Schema != 1 || data.Files == null)
                throw new IOException("Invalid Mini ZIP inventory.");
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in data.Files)
            {
                if (item == null || string.IsNullOrEmpty(item.Path) || item.SHA256 == null ||
                    !Regex.IsMatch(item.SHA256, @"\A[0-9A-Fa-f]{64}\z") ||
                    string.Equals(item.Path, Marker, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Invalid Mini ZIP entry.");
                string path = root;
                foreach (string part in item.Path.Split('/'))
                {
                    if (part.Length == 0 || part.EndsWith(".") || part.EndsWith(" ") ||
                        part.IndexOf('\\') >= 0 || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                        throw new IOException("Invalid Mini ZIP path.");
                    path = Path.Combine(path, part);
                    Exists(path); // reject links at every level, including the final file
                }
                if (!Path.GetFullPath(path).StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Unexpected Mini ZIP destination.");
                files.Add(path, item.SHA256);
            }
            if (!files.ContainsKey(Path.Combine(root, "UXTU Mini.exe")))
                throw new IOException("Mini ZIP inventory is missing its executable.");
            return files;
        }

        internal void Prepare()
        {
            if (Exists(previous)) throw new IOException("A previous ZIP replacement has not finished.");
            if (!Exists(current)) return;
            if (!Directory.EnumerateFileSystemEntries(current).Any())
            {
                Directory.Delete(current, false);
                return;
            }
            Read(current);
            stop(current);
            Directory.Move(current, previous);
        }

        internal void Rollback()
        {
            if (!Exists(previous)) return;
            Read(previous);
            if (Exists(current)) Directory.Delete(current, false); // only an empty install destination
            Directory.Move(previous, current);
        }

        internal void Finish()
        {
            if (!Exists(previous)) return;
            var files = Read(previous);
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var sha = SHA256.Create())
            {
                foreach (var file in files)
                {
                    string parent = Path.GetDirectoryName(file.Key);
                    while (parent != previous && folders.Add(parent)) parent = Path.GetDirectoryName(parent);
                    if (!File.Exists(file.Key)) continue;
                    string hash;
                    using (var reader = File.OpenRead(file.Key))
                        hash = BitConverter.ToString(sha.ComputeHash(reader)).Replace("-", "");
                    if (string.Equals(hash, file.Value, StringComparison.OrdinalIgnoreCase)) File.Delete(file.Key);
                }
            }
            foreach (string folder in folders.OrderByDescending(p => p.Length))
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                    Directory.Delete(folder, false);
            // Free the reserved rollback name before removing the marker. If
            // cleanup is interrupted, the next installation can still proceed.
            string saved = current + ".saved-" + Guid.NewGuid().ToString("N");
            Directory.Move(previous, saved);
            File.Delete(Path.Combine(saved, Marker));
            if (!Directory.EnumerateFileSystemEntries(saved).Any()) Directory.Delete(saved, false);
        }
    }
}
