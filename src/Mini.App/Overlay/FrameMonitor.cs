using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;
using UxtuMini.Platform;

namespace UxtuMini.Overlay;

/// <summary>One foreground process, one ETW consumer. No access to game memory or modules.</summary>
internal sealed class FrameMonitor(Action<CancellationToken>? simulatedStart = null) : IDisposable
{
    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3d9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private static readonly Guid DxgKrnl = new("802EC45A-1E99-4B83-9920-87C98277BA9D");
    private readonly object _sync = new();
    private readonly FrameHistory _history = new();
    private CancellationTokenSource? _stop;
    private Task _worker = Task.CompletedTask;
    private int _target;
    private long _since;
    private volatile string? _error;

    public string? Error => _error;

    // A worker can finish its first flush or fail after the editor has
    // cancelled that capture. Neither outcome belongs to the new state.
    private void Report(CancellationToken token, string? error)
    {
        lock (_sync)
        {
            if (!token.IsCancellationRequested) _error = error;
        }
    }

    public void ReclaimOrphan()
    {
        if (simulatedStart != null) return;
        _worker = Task.Run(() =>
        {
            try
            {
                string path = OwnerPath;
                if (!File.Exists(path)) return;
                using var owner = OpenOwner(path, StopOrphan, out _);
            }
            catch (Exception ex) { Trace.WriteLine(ex.Message); }
        });
    }

    public void SetEnabled(bool enabled, bool sample = false)
    {
        // Opening the editor pauses the trace. Keep its failure visible there
        // until live capture succeeds or the user turns off frame readings.
        if (!enabled || sample)
        {
            if (_stop != null)
            {
                _stop.Cancel();
                _stop.Dispose();
                _stop = null;
                SetForeground(0);
            }
            if (!enabled) _error = null;
            return;
        }

        if (_stop != null) return;
        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        // A rapid hide/show must not race the previous consumer for session ownership.
        _worker = simulatedStart == null
            ? _worker.ContinueWith(_ => RunAsync(token), TaskScheduler.Default).Unwrap()
            : RunAsync(token);
    }

    public void SetForeground(int pid)
    {
        lock (_sync)
        {
            if (_target == pid) return;
            _target = pid;
            _since = Stopwatch.GetTimestamp();
            _history.Clear();
        }
    }

    public FrameSample? Snapshot(out string? api, Metric readings = Metric.Frames)
    {
        lock (_sync)
        {
            _history.Readings = readings;
            var result = _history.Snapshot(Stopwatch.GetTimestamp() * 1000d / Stopwatch.Frequency);
            api = result.HasValue ? _history.Api : null;
            return result;
        }
    }

    private static string OwnerPath => Path.Combine(PrivateStore.DirectoryPath, "frames.owner");
    private static string SessionName(Guid id) => $"UXTU-Mini-Frames-{id:N}";

    // Both startup recovery and capture must obtain the same exclusive handle. Capture holds
    // it through ETW teardown. Only the path and the OS call change in offline tests.
    internal static FileStream OpenOwner(string path, Action<string> stopOrphan, out Guid id)
    {
        if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Unexpected link at the trace owner marker.");
        var owner = File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            id = Recover(owner, stopOrphan);
            return owner;
        }
        catch
        {
            owner.Dispose();
            throw;
        }
    }

    private static Guid Recover(FileStream owner, Action<string> stopOrphan)
    {
        if (owner.Length == 0) return Guid.NewGuid();
        if (owner.Length != 20) throw new InvalidDataException("Invalid trace owner marker.");
        Span<byte> data = stackalloc byte[20];
        owner.ReadExactly(data);
        Guid id = new(data[..16]);
        int pid = BitConverter.ToInt32(data[16..]);
        // All released markers use Guid.NewGuid() in .NET byte order (version 4, RFC variant).
        if ((data[7] & 0xF0) != 0x40 || (data[8] & 0xC0) != 0x80 || pid < 0)
            throw new InvalidDataException("Invalid trace owner marker.");
        if (pid == 0) return id;

        // A positive PID means cleanup was interrupted. Windows may have recycled the PID,
        // but a live Mini trace would still hold the exclusive handle above.
        stopOrphan(SessionName(id));
        Mark(owner, id, 0);
        return id;
    }

    private static void StopOrphan(string name)
    {
        using var orphan = TraceEventSession.GetActiveSession(name);
        if (orphan is null) return;
        orphan.StopOnDispose = false;
        if (!string.Equals(orphan.SessionName, name, StringComparison.Ordinal) || !orphan.Stop())
            throw new IOException("Could not reclaim Mini's previous frame trace.");
    }

    private static void Mark(FileStream owner, Guid id, int pid)
    {
        Span<byte> data = stackalloc byte[20];
        id.TryWriteBytes(data[..16]);
        BitConverter.TryWriteBytes(data[16..], pid);
        owner.Position = 0;
        owner.Write(data);
        owner.Flush(true);
    }

    private async Task RunAsync(CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        try
        {
            if (simulatedStart != null)
            {
                simulatedStart(token);
                Report(token, null);
                return;
            }
            using var owner = OpenOwner(OwnerPath, StopOrphan, out var id);
            using var session = new TraceEventSession(SessionName(id), TraceEventSessionOptions.NoRestartOnCreate)
            {
                StopOnDispose = false
            };
            var source = session.Source;
            session.StopOnDispose = true;
            Mark(owner, id, Environment.ProcessId);
            source.Dynamic.All += OnPresent;
            Task? consumer = null;
            try
            {
                session.EnableProvider(Dxgi, TraceEventLevel.Verbose, 0x2,
                    new TraceEventProviderOptions { EventIDsToEnable = [42, 55] });
                TryEnable(session, D3d9, 0x2, 1);
                TryEnable(session, DxgKrnl, 0x08000000, 184); // Present keyword.
                consumer = Task.Factory.StartNew(source.Process, CancellationToken.None,
                    TaskCreationOptions.LongRunning, TaskScheduler.Default);
                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(250, token).ConfigureAwait(false);
                    if (consumer.IsCompleted) throw new IOException("The frame trace stopped.");
                    session.Flush();
                    if (_error != null) Report(token, null);
                }
            }
            finally
            {
                source.StopProcessing();
                // Leave the marker dirty if Stop fails so the next open retries exact-name cleanup.
                if (session.Stop()) Mark(owner, id, 0);
                if (consumer != null) await consumer.ConfigureAwait(false);
                source.Dynamic.All -= OnPresent;
            }
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            Trace.WriteLine(ex.Message);
            Report(token, "Frame data unavailable. Hide and show the overlay to retry the Windows trace.");
        }
    }

    private static void TryEnable(TraceEventSession session, Guid provider, ulong keyword, int eventId)
    {
        try
        {
            session.EnableProvider(provider, TraceEventLevel.Informational, keyword,
                new TraceEventProviderOptions { EventIDsToEnable = [eventId] });
        }
        catch (Exception ex) { Trace.WriteLine(ex.Message); }
    }

    private void OnPresent(TraceEvent ev)
    {
        if (ev.ProcessID <= 0 || ev.ProcessID != Volatile.Read(ref _target)) return;
        bool dxgi = ev.ProviderGuid == Dxgi && (int)ev.ID is 42 or 55;
        bool d3d9 = ev.ProviderGuid == D3d9 && (int)ev.ID == 1;
        bool kernel = ev.ProviderGuid == DxgKrnl && (int)ev.ID == 184;
        if (!dxgi && !d3d9 && !kernel) return;

        // A session-relative time cannot be compared to the foreground switch's Stopwatch timestamp.
#pragma warning disable CS0618
        long timestamp = ev.TimeStampQPC;
#pragma warning restore CS0618
        lock (_sync)
        {
            if (ev.ProcessID != _target || timestamp < _since) return;
            if (dxgi && (Field(ev, "Flags") & 1) != 0) return; // DXGI_PRESENT_TEST
            if (kernel && Field(ev, "ReturnStatus") != 0) return;
            ulong chain = Field(ev, dxgi ? "pIDXGISwapChain" : d3d9 ? "pSwapchain" : "hWindow");
            _history.Present(timestamp * 1000d / Stopwatch.Frequency, chain, dxgi ? "DXGI" : d3d9 ? "D3D9" : null);
        }
    }

    private static ulong Field(TraceEvent ev, string field)
    {
        try
        {
            return ev.PayloadByName(field) switch
            {
                ulong value => value,
                long value => unchecked((ulong)value),
                uint value => value,
                int value => unchecked((uint)value),
                UIntPtr value => value.ToUInt64(),
                IntPtr value => unchecked((ulong)value.ToInt64()),
                _ => 0
            };
        }
        catch (ArgumentException) { return 0; }
    }

    public void Dispose()
    {
        SetEnabled(false);
        _worker.Wait(TimeSpan.FromSeconds(2));
    }
}
