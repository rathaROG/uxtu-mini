using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;

namespace UxtuMini.Maintenance
{
    internal static class MaintenanceFailure
    {
        internal const string Source = "UXTU Mini Setup";
        internal const uint EventId = 1001;

        internal static int Report(string command, Exception failure, Action<string> write)
        {
            try { write(Operation(command) + " failed. " + Reason(failure)); }
            catch (Exception) { } // Reporting must never change setup's failure code.
            return 1;
        }

        private static string Operation(string command)
        {
            switch (command)
            {
                case "prepare": return "Preparing the Mini installation";
                case "rollback": return "Restoring the previous Mini installation";
                case "finish": return "Removing the previous Mini installation";
                case "stop": return "Closing Mini";
                case "cleanup": return "Removing Mini settings and tasks";
                default: return "Mini maintenance";
            }
        }

        private static string Reason(Exception failure)
        {
            // Application events are readable outside the affected profile. Report
            // known filenames and error codes, never a profile path or stack trace.
            string item = "";
            for (Exception e = failure; e != null; e = e.InnerException)
            {
                if (e.Message.StartsWith("Could not clean up UXTU Mini sign-in tasks.", StringComparison.Ordinal))
                    item = "Sign-in tasks. ";
                foreach (string file in new[] { "preferences.json", "last-dispatch.json", "results.json", "frames.owner" })
                    if (e.Message.StartsWith("Cannot open " + file + ". ", StringComparison.Ordinal))
                        item = file + ". ";
            }

            var cause = failure.GetBaseException();
            var native = cause as Win32Exception;
            int code = native != null ? native.NativeErrorCode :
                ((uint)cause.HResult >> 16) == 0x8007 ? cause.HResult & 0xFFFF : 0;
            if (code == 32 || code == 33)
                return item + "A file is in use. Close the program holding it and retry setup.";
            if (code == 5 || cause is UnauthorizedAccessException)
                return item + "Windows denied access. Check permissions and run setup as administrator.";
            if (code != 0)
            {
                string message = new Win32Exception(code).Message.Trim();
                return item + "Windows error " + code + "." + (SafeText(message) ? " " + message : "");
            }
            if (cause is SerializationException || cause is System.Xml.XmlException)
                return item + "The installation inventory could not be read.";

            // Mini's fixed messages explain a busy CPU writer, unsafe links, a
            // missing inventory, etc. Ignore arbitrary COM and parser details.
            string text = cause.Message;
            if ((cause is IOException || cause is InvalidDataException || cause is InvalidOperationException ||
                cause is TimeoutException) && SafeText(text))
                return item + text;
            return item + "Windows returned error 0x" + cause.HResult.ToString("X8") + ".";
        }

        private static bool SafeText(string text)
        {
            if (text.Length == 0 || text.Length > 220) return false;
            foreach (char c in text)
                if (Char.IsControl(c) || c == '\\' || c == '/' || c == '%') return false;
            return true;
        }

        internal static void WriteEvent(string detail)
        {
            try { Console.Error.WriteLine(detail); }
            catch (IOException) { }
            // No registry registration or log files. For an unregistered source,
            // Windows puts the insertion string in Application / Details / EventData.
            IntPtr source = RegisterEventSourceW(null, Source);
            if (source == IntPtr.Zero) return;
            try { ReportEventW(source, 1, 0, EventId, IntPtr.Zero, 1, 0, new[] { detail }, IntPtr.Zero); }
            finally { DeregisterEventSource(source); }
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr RegisterEventSourceW(string server, string source);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool ReportEventW(IntPtr source, ushort type, ushort category, uint id,
            IntPtr sid, ushort count, uint size,
            [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] strings, IntPtr data);
        [DllImport("advapi32.dll", ExactSpelling = true)]
        private static extern bool DeregisterEventSource(IntPtr source);
    }
}
