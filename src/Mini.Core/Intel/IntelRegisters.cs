// Adapted 2026-12-30 from UXTU 555d9de, IntelRegisterTuning.cs and IntelPawnIO.cs.
// Mini limits writes to the selected flat Core/Cache offsets and TCC field.
using System.Diagnostics;

namespace UxtuMini.Core.Intel;

internal enum IntelField { Temperature, Core, Cache }

internal sealed class MailboxRejected(byte status) :
    IOException($"Intel mailbox rejected the request (status 0x{status:X2}).");

internal sealed class IntelRegisters(int model, Func<uint, ulong> read, Action<uint, ulong> write)
{
    private const uint PlatformInfo = 0xCE;
    private const uint TemperatureTarget = 0x1A2;
    private const uint PackageThermStatus = 0x1B1;
    private const uint OcMailbox = 0x150;
    private const ulong Busy = 1UL << 63;
    private const ulong OffsetMask = 0xFFE00000;
    private readonly ulong tccMask = IntelModels.TccMask(model);

    internal static T WithDevice<T>(int model, Func<IntelRegisters, T> action)
    {
        using var module = PawnModule.OpenIntel();
        using var mutex = new Mutex(false, @"Global\Access_MSR");
        try
        {
            if (!mutex.WaitOne(250)) throw new HardwareBusyException("Intel MSR interface busy.");
        }
        catch (AbandonedMutexException)
        {
            // WaitOne transferred ownership, but we don't know the previous writer's state.
            mutex.ReleaseMutex();
            throw new IOException("An Intel register transaction was interrupted. Check hardware state.");
        }

        try
        {
            return action(new IntelRegisters(model,
                register => module.Execute("ioctl_read_msr", [register], 1)[0],
                (register, value) => module.Execute("ioctl_write_msr", [register, value], 0)));
        }
        finally { mutex.ReleaseMutex(); }
    }

    // Package DTS is relative to the factory reference, even if a lower TCC
    // target has been set. A locked target does not prevent reading this sensor.
    internal int? PackageTemperature()
    {
        int reference = Factory(read(TemperatureTarget));
        if (!ValidFactory(reference)) return null;
        ulong status = read(PackageThermStatus);
        // Reject empty data and values outside the common 7/8-bit readout.
        int distance = (int)(status >> 16 & 0xFF);
        return status == 0 || distance > reference ? null : reference - distance;
    }

    internal ulong Read(IntelField field) => Read(field, out _);

    internal ulong Read(IntelField field, out IntelMailboxSample? sample)
    {
        sample = null;
        if (field != IntelField.Temperature)
            return Mailbox(field, 0x10, 0, null, out sample);

        if (!IntelModels.SupportsTccOffset(model))
            throw new NotSupportedException("No thermal offset for this Intel model.");
        if ((read(PlatformInfo) & (1UL << 30)) == 0)
            throw new NotSupportedException("Thermal offset is not programmable.");
        var raw = read(TemperatureTarget);
        if ((raw & (1UL << 31)) != 0)
            throw new NotSupportedException("Firmware locked the thermal offset.");
        if (IntelModels.AmbiguousOffset(model, raw))
            throw new NotSupportedException("The thermal offset cannot be decoded safely on this CPU.");
        if (!ValidFactory(Factory(raw)))
            throw new NotSupportedException("Factory temperature unavailable.");
        return raw;
    }

    internal ControlRange Range(IntelField field, ulong raw)
    {
        if (field == IntelField.Temperature)
        {
            int factory = Factory(raw);
            return new(Math.Max(40, factory - 63), factory, factory - (int)((raw & tccMask) >> 24));
        }
        int steps = unchecked((int)raw) >> 21;
        return new(-250, 0, (int)Math.Round(steps * (1000.0 / 1024)));
    }

    internal ulong Encode(IntelField field, ulong raw, int value)
    {
        if (!Range(field, raw).Allows(value))
            throw new InvalidOperationException($"{field} is outside the current hardware range.");
        if (field == IntelField.Temperature)
            return (raw & ~tccMask) | ((ulong)(Factory(raw) - value) << 24);
        int steps = (int)Math.Round(value * (1024.0 / 1000), MidpointRounding.AwayFromZero);
        return WithOffset(raw, unchecked((uint)(steps << 21)));
    }

    internal static ulong WithOffset(ulong raw, ulong encoded) => (raw & ~OffsetMask) | (encoded & OffsetMask);

    internal bool Restorable(IntelField field, ulong raw)
    {
        // Keep the original encoded offset, which may not round-trip via whole mV.
        if (field != IntelField.Temperature)
            return (unchecked((int)raw) >> 21) is >= -256 and <= 0;
        var range = Range(field, raw);
        return range.Current is int original && range.Allows(original);
    }

    internal bool Matches(IntelField field, ulong actual, ulong expected)
    {
        // UXTU checks the low ratio byte only for indexed V/F points. Mini
        // uses flat offsets, so compare the exact 11-bit field, before rounding.
        var mask = field == IntelField.Temperature ? tccMask | (0xFFUL << 16) : OffsetMask;
        return (actual & mask) == (expected & mask);
    }

    internal void Write(IntelField field, ulong desired, Action dispatching)
    {
        if (field == IntelField.Temperature)
        {
            if (tccMask == 0 || IntelModels.AmbiguousOffset(model, desired))
                throw new NotSupportedException("Unsupported thermal offset.");
            dispatching();
            write(TemperatureTarget, desired);
        }
        else
            Mailbox(field, 0x11, (uint)desired, dispatching, out _);
    }

    private static int Factory(ulong raw) => (int)(raw >> 16 & 0xFF);

    // Reject empty/sentinel responses and implausible client TjMax values.
    private static bool ValidFactory(int reference) => reference is >= 40 and <= 127;

    // Command 0x10 submits a query through the same register as a write (0x11).
    // Only the latter is a tuning change. Selector 0 always means the flat domain.
    private uint Mailbox(IntelField field, byte command, uint data, Action? dispatching, out IntelMailboxSample? sample)
    {
        if (!IntelModels.SupportsFlatOffsets(model))
            throw new NotSupportedException("No voltage control for this Intel model.");
        ulong domain = field switch
        {
            IntelField.Core => 0,
            IntelField.Cache => 2,
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };
        ulong before = WaitForMailbox();
        dispatching?.Invoke();
        write(OcMailbox, Busy | (domain << 40) | ((ulong)command << 32) | data);
        ulong response = WaitForMailbox();
        byte status = (byte)(response >> 32);
        if (status != 0) throw new MailboxRejected(status);
        sample = new IntelMailboxSample(before, response);
        return (uint)response;
    }

    private ulong WaitForMailbox()
    {
        long start = Stopwatch.GetTimestamp();
        do
        {
            ulong value = read(OcMailbox);
            if ((value & Busy) == 0) return value;
            Thread.Sleep(1);
        } while (Stopwatch.GetElapsedTime(start) < TimeSpan.FromMilliseconds(75));
        throw new TimeoutException("Intel mailbox busy after 75 ms.");
    }
}
