using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace UxtuMini.Maintenance
{
    internal static class MiniFrames
    {
        // Old releases may have exited without disposing their real-time frame
        // session. Only a locked, protected Mini marker can identify that session.
        internal static string Orphan(byte[] data)
        {
            if (data.Length != 20 || (data[7] & 0xF0) != 0x40 ||
                (data[8] & 0xC0) != 0x80 || BitConverter.ToInt32(data, 16) <= 0) return null;
            byte[] id = new byte[16];
            Array.Copy(data, id, 16);
            return "UXTU-Mini-Frames-" + new Guid(id).ToString("N");
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint ControlTraceW(ulong handle, string session, byte[] properties, uint code);

        internal static void Stop(byte[] data)
        {
            string name = Orphan(data);
            if (name == null) return;
            // EVENT_TRACE_PROPERTIES (x64) followed by buffers for both names.
            const int properties = 120, nameBytes = 2048;
            var buffer = new byte[properties + nameBytes * 2];
            BitConverter.GetBytes(buffer.Length).CopyTo(buffer, 0);
            BitConverter.GetBytes(properties + nameBytes).CopyTo(buffer, 112);
            BitConverter.GetBytes(properties).CopyTo(buffer, 116);
            uint error = ControlTraceW(0, name, buffer, 1); // EVENT_TRACE_CONTROL_STOP
            if (error != 0 && error != 4201) throw new Win32Exception((int)error);
        }
    }
}
