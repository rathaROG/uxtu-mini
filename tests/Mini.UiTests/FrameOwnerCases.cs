using System;
using System.IO;
using System.Linq;
using UxtuMini.Overlay;

// Exercise the real marker format and exclusive file lock. The only ETW call is replaced
// with a recorder, and no test touches the installed app's protected directory.
internal static class FrameOwnerCases
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool success, string description)
        {
            if (!success) throw new InvalidOperationException(description);
            checks++;
        }

        static byte[] Marker(Guid id, int pid) => [.. id.ToByteArray(), .. BitConverter.GetBytes(pid)];

        var path = Path.GetTempFileName();
        try
        {
            int calls = 0;
            using (FrameMonitor.OpenOwner(path, _ => calls++, out Guid fresh))
                Check(fresh != Guid.Empty && calls == 0, "Empty marker must not stop a session");

            var id = Guid.NewGuid();
            // The test runner is alive under exactly the PID recorded by the crashed owner.
            byte[] dirty = Marker(id, Environment.ProcessId);
            File.WriteAllBytes(path, dirty);
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                bool rejected = false;
                try { using var other = FrameMonitor.OpenOwner(path, _ => calls++, out _); }
                catch (IOException) { rejected = true; }
                Check(rejected && calls == 0, "A concurrent owner must prevent recovery");
            }
            Check(File.ReadAllBytes(path).SequenceEqual(dirty), "Busy marker remains intact");

            bool failed = false;
            try
            {
                using var owner = FrameMonitor.OpenOwner(path, _ => throw new IOException("Simulated stop failure"), out _);
            }
            catch (IOException ex) when (ex.Message == "Simulated stop failure") { failed = true; }
            Check(failed && File.ReadAllBytes(path).SequenceEqual(dirty), "Failed stop must leave the marker retryable");

            string? stopped = null;
            using (FrameMonitor.OpenOwner(path, name => { calls++; stopped = name; }, out Guid recovered))
            {
                Check(recovered == id && calls == 1 && stopped == $"UXTU-Mini-Frames-{id:N}",
                    "A reused PID must allow exact-name recovery");
                bool rejected = false;
                try { using var other = FrameMonitor.OpenOwner(path, _ => calls++, out _); }
                catch (IOException) { rejected = true; }
                Check(rejected && calls == 1, "The owner retains exclusivity after recovery");
            }
            Check(File.ReadAllBytes(path).SequenceEqual(Marker(id, 0)), "Successful recovery clears only the PID");
            using (FrameMonitor.OpenOwner(path, _ => calls++, out Guid clean))
                Check(clean == id && calls == 1, "Clean marker never stops a trace");

            byte[] wrongVersion = (byte[])dirty.Clone();
            wrongVersion[7] = 0;
            byte[] wrongVariant = (byte[])dirty.Clone();
            wrongVariant[8] = 0;
            foreach (var invalid in new[] { dirty[..19], new byte[21], Marker(Guid.Empty, 1),
                         Marker(id, -1), wrongVersion, wrongVariant })
            {
                File.WriteAllBytes(path, invalid);
                bool rejected = false;
                try { using var owner = FrameMonitor.OpenOwner(path, _ => calls++, out _); }
                catch (InvalidDataException) { rejected = true; }
                Check(rejected && calls == 1 && File.ReadAllBytes(path).SequenceEqual(invalid),
                    "Invalid ownership evidence must never stop a trace or rewrite the marker");
            }
            return checks;
        }
        finally { File.Delete(path); }
    }
}
