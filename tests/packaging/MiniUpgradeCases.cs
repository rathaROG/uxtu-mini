using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace UxtuMini.Maintenance
{
    internal static class MiniUpgradeCases
    {
        private const string Marker = ".uxtu-mini-install.json";
        private const string App = "UXTU Mini.exe";

        private static string Item(string relative, string text)
        {
            string hash;
            using (var sha = SHA256.Create())
                hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "");
            return "{\"Path\":\"" + relative.Replace("\\", "\\\\") + "\",\"SHA256\":\"" + hash + "\"}";
        }

        private static string Inventory(params string[] entries)
        {
            return "{\"Product\":\"UXTU Mini\",\"Schema\":1,\"Files\":[" + String.Join(",", entries) + "]}";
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
            string programs = Path.Combine(tempRoot, "Upgrade-" + Guid.NewGuid().ToString("N"));
            string current = Path.Combine(programs, "UXTU Mini");
            string previous = current + ".previous-zip";
            string marker = Path.Combine(current, Marker);
            string exe = Path.Combine(current, App);

            // Only pure path comparison and byte decoding. Never enumerate
            // processes or attempt to control a real ETW session.
            check(MiniProcess.Matches(exe.ToLowerInvariant(), current), "Installed path is case insensitive");
            foreach (string image in new[] { null, App, Path.Combine(previous, App), exe + ".bak",
                Path.Combine(current, "sub", App), Path.Combine(programs, App) })
                check(!MiniProcess.Matches(image, current), "Only the installed executable can match");
            var id = new Guid("12345678-9abc-4def-8abc-0123456789ab");
            var record = new byte[20];
            id.ToByteArray().CopyTo(record, 0);
            BitConverter.GetBytes(123).CopyTo(record, 16);
            check(MiniFrames.Orphan(record) == "UXTU-Mini-Frames-" + id.ToString("N"), "Exact orphan session name");
            foreach (int index in new[] { 7, 8, 16, 19 })
            {
                var invalid = (byte[])record.Clone();
                invalid[index] = index == 19 ? (byte)0x80 : (byte)0;
                check(MiniFrames.Orphan(invalid) == null, "Reject invalid GUID bits and nonpositive PIDs");
            }
            check(MiniFrames.Orphan(new byte[19]) == null && MiniFrames.Orphan(new byte[21]) == null,
                "Only a complete frame marker can identify a trace");

            // Substitute both privileged operations and keep every file below the fixture root.
            int stops = 0;
            var verified = new List<string>();
            Action<string> stop = delegate(string path)
            {
                check(path == current && File.Exists(exe) && verified.Contains(current) && verified.Contains(marker),
                    "Verify both owners before asking the old installation to exit");
                ++stops;
            };
            var upgrade = new ZipUpgrade(programs, verified.Add, stop);
            upgrade.Prepare();
            Directory.CreateDirectory(current);
            upgrade.Prepare();
            upgrade.Rollback();
            upgrade.Finish();
            check(stops == 0 && !Directory.Exists(current) && !Directory.Exists(previous),
                "Empty and absent targets require no migration");

            Directory.CreateDirectory(current);
            File.WriteAllText(exe, "original");
            string sentinel = Path.Combine(programs, "unrelated.txt");
            File.WriteAllText(sentinel, "keep");
            string app = Item(App, "original");
            string valid = Inventory(app, Item("assets/deep/file.txt", "original asset"));
            string[] bad = {
                null, "{", Inventory(), Inventory(Item("other.exe", "data")), Inventory(app, app),
                valid.Replace("UXTU Mini\"", "Wrong product\""), valid.Replace("\"Schema\":1", "\"Schema\":2"),
                Inventory(app, "null"), Inventory(app, "{\"Path\":\"file\",\"SHA256\":\"short\"}"),
                Inventory(app, Item(Marker, "bad")), Inventory(app, Item("../unrelated.txt", "keep")),
                Inventory(app, Item("assets/../../unrelated.txt", "keep")), Inventory(app, Item(@"assets\file", "bad")),
                Inventory(app, Item("/file", "bad")), Inventory(app, Item("assets//file", "bad")),
                Inventory(app, Item("folder./file", "bad")), Inventory(app, Item("folder /file", "bad")),
                Inventory(app, Item("file:stream", "bad"))
            };
            foreach (string contents in bad)
            {
                if (contents != null) File.WriteAllText(marker, contents);
                bool refused = false;
                try { upgrade.Prepare(); }
                catch (IOException ex)
                {
                    refused = true;
                    if (contents == null)
                    {
                        string message = null;
                        MaintenanceFailure.Report("prepare", ex, delegate(string detail) { message = detail; });
                        check(message != null && message.Contains("ZIP inventory") && message.Contains("Back up") &&
                            !message.Contains(programs), "The missing inventory diagnostic explains how to preserve a manual copy");
                    }
                }
                catch (SerializationException) { refused = true; }
                catch (XmlException) { refused = true; }
                catch (ArgumentException) { refused = true; }
                check(refused && stops == 0 && !Directory.Exists(previous) && File.ReadAllText(exe) == "original" &&
                    File.ReadAllText(sentinel) == "keep", "Invalid inventory cannot stop or move an installation");
            }

            Directory.CreateDirectory(Path.Combine(current, "assets", "deep"));
            File.WriteAllText(Path.Combine(current, "assets", "deep", "file.txt"), "original asset");
            File.WriteAllText(marker, valid, new UTF8Encoding(true));
            foreach (string denied in new[] { current, marker })
            {
                var untrusted = new ZipUpgrade(programs, delegate(string path)
                {
                    if (path == denied) throw new IOException("Synthetic ownership failure");
                }, stop);
                bool refused = false;
                try { untrusted.Prepare(); }
                catch (IOException) { refused = true; }
                check(refused && stops == 0 && File.Exists(exe), "Untrusted folder or inventory blocks migration");
            }

            verified.Clear();
            upgrade.Prepare();
            check(stops == 1 && !Directory.Exists(current) && File.Exists(Path.Combine(previous, App)),
                "The old ZIP stays intact while the replacement is pending");
            bool pending = false;
            try { upgrade.Prepare(); }
            catch (IOException) { pending = true; }
            check(pending && stops == 1, "Do not replace an existing rollback copy");
            Directory.CreateDirectory(current);
            File.WriteAllText(exe, "new");
            bool occupied = false;
            try { upgrade.Rollback(); }
            catch (IOException) { occupied = true; }
            check(occupied && File.ReadAllText(exe) == "new" && File.Exists(Path.Combine(previous, App)),
                "Rollback cannot discard a nonempty destination");
            File.Delete(exe);
            upgrade.Rollback();
            upgrade.Rollback();
            check(File.ReadAllText(exe) == "original" && File.ReadAllText(marker) == valid &&
                !Directory.Exists(previous), "Rollback restores the original inventory and payload");

            verified.Clear();
            upgrade.Prepare();
            Directory.CreateDirectory(current);
            File.WriteAllText(exe, "installed");
            upgrade.Finish();
            upgrade.Finish();
            check(File.ReadAllText(exe) == "installed" && !Directory.Exists(previous) &&
                Directory.GetDirectories(programs, "UXTU Mini.saved-*").Length == 0,
                "Finish removes an unchanged ZIP and its empty directories only");

            File.WriteAllText(marker, Inventory(Item(App, "installed"), Item("assets/custom.txt", "original"),
                Item("missing.txt", "already removed")), new UTF8Encoding(false));
            Directory.CreateDirectory(Path.Combine(current, "assets"));
            File.WriteAllText(Path.Combine(current, "assets", "custom.txt"), "modified");
            File.WriteAllText(Path.Combine(current, "personal.txt"), "mine");
            verified.Clear();
            upgrade.Prepare();
            Directory.CreateDirectory(current);
            File.WriteAllText(exe, "replacement");
            upgrade.Finish();
            string[] saved = Directory.GetDirectories(programs, "UXTU Mini.saved-*");
            check(saved.Length == 1 && File.ReadAllText(Path.Combine(saved[0], "assets", "custom.txt")) == "modified" &&
                File.ReadAllText(Path.Combine(saved[0], "personal.txt")) == "mine" &&
                !File.Exists(Path.Combine(saved[0], App)) && !File.Exists(Path.Combine(saved[0], Marker)) &&
                File.ReadAllText(exe) == "replacement" && File.ReadAllText(sentinel) == "keep",
                "Modified and unrelated files survive in a separate saved folder");
            return checks;
        }
    }
}
