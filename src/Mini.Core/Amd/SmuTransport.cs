// Mini's bounded SMU transport. Register protocol based on UXTU 555d9de
// AMD Backend/RyzenSmu.cs and AMDPawnIO.cs. GPL-3.0, changes 2026-12-30.
namespace UxtuMini.Core.Amd;

internal readonly record struct SmuReply(Outcome Status, string Detail, uint? RawStatus, TimeSpan Elapsed)
{
    internal bool UnknownCommand => Status == Outcome.Failed && RawStatus == 0xFE;

    internal static (Outcome Status, string Detail) Decode(uint response) => response switch
    {
        0x01 => (Outcome.Accepted, "Accepted without readback."),
        0xFC => (Outcome.Failed, "Firmware busy."),
        0xFD => (Outcome.Failed, "Firmware prerequisite unmet."),
        0xFE => (Outcome.Failed, "Unknown command."),
        0xFF => (Outcome.Failed, "Firmware rejected the change."),
        _ => (Outcome.Unknown, "Invalid firmware response.")
    };

    // Measure from the message write, excluding lock acquisition and initial
    // idle polling. Losing the response after this point never permits retry.
    internal static SmuReply Dispatch(Func<uint> send, TimeProvider clock)
    {
        long start = clock.GetTimestamp();
        try
        {
            uint response = send();
            var elapsed = clock.GetElapsedTime(start);
            var (status, detail) = Decode(response);
            return new(status, detail, response, elapsed);
        }
        catch (Exception ex) when (SmuTransport.IsTransportError(ex))
        {
            return new(Outcome.Unknown, ex.Message, null, clock.GetElapsedTime(start));
        }
    }
}

internal sealed class SmuTransport(Func<uint, uint> read, Action<uint, uint> write, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private static readonly TimeSpan WaitLimit = TimeSpan.FromMilliseconds(500);

    internal static T WithDevice<T>(CpuIdentity cpu, Func<SmuTransport, T> operation)
    {
        if (CpuDetection.Read() != cpu)
            throw new InvalidOperationException("CPU identity changed. Reopen Mini.");
        using var module = PawnModule.OpenAmd();
        var smu = new SmuTransport(
            address => checked((uint)module.Execute("ioctl_read_smu_register", [address], 1)[0]),
            (address, value) => module.Execute("ioctl_write_smu_register", [address, value], 0));
        using var pci = new Mutex(false, @"Global\Access_PCI");
        return WithLock(pci, () => operation(smu));
    }

    // Retain the shared lock for the entire synchronous batch. Never await while owning it.
    internal static T WithLock<T>(Mutex mutex, Func<T> operation)
    {
        try
        {
            if (!mutex.WaitOne(250)) throw new HardwareBusyException("PCI access busy. No command sent.");
        }
        catch (AbandonedMutexException)
        {
            // WaitOne transferred ownership when the prior owner died.
            mutex.ReleaseMutex();
            throw new IOException("Previous PCI operation was interrupted. Check hardware state first.");
        }
        try { return operation(); }
        finally { mutex.ReleaseMutex(); }
    }

    internal SmuReply Send(Target target, uint argument)
    {
        var box = target.Box;
        long start = clock.GetTimestamp();
        SmuReply NotSent(string reason) => new(Outcome.NotSent, reason, null, clock.GetElapsedTime(start));
        try
        {
            var idle = WaitForResponse(box, "waiting for idle");
            if (SmuReply.Decode(idle).Status == Outcome.Unknown)
                return NotSent($"Unexpected idle response 0x{idle:X}.");

            write(box.Response, 0);
            for (uint i = 0; i < 6; i++)
                write(box.Arguments + 4 * i, i == 0 ? argument : 0);
            // Do not mistake a stale response or a concurrent send for acceptance.
            uint pending = read(box.Response);
            if (pending != 0)
                return NotSent($"Mailbox did not stay ready for dispatch (0x{pending:X2}).");
        }
        catch (Exception ex) when (IsTransportError(ex))
        {
            return NotSent(ex.Message);
        }

        return SmuReply.Dispatch(() =>
        {
            write(box.Message, target.Code);
            return WaitForResponse(box, "waiting for firmware");
        }, clock);
    }

    private uint WaitForResponse(Mailbox box, string phase)
    {
        long start = clock.GetTimestamp();
        do
        {
            uint value = read(box.Response);
            if (value != 0) return value;
            Thread.Sleep(1);
        } while (clock.GetElapsedTime(start) < WaitLimit);
        throw new TimeoutException($"Timed out {phase}.");
    }

    internal static bool IsTransportError(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException
            or InvalidOperationException or NotSupportedException or OverflowException or WaitHandleCannotBeOpenedException;
}
