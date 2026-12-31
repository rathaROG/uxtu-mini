using System;
using System.Collections.Generic;

namespace UxtuMini.Overlay;

public readonly record struct FrameSample(double Fps, double FrameTimeMs, double OnePercentLow, double PointOnePercentLow);

// The caller owns synchronization. Both the ETW timestamps and "now" use QPC milliseconds.
public sealed class FrameHistory
{
    private const int Capacity = 8192;
    private const int StaleMs = 1500;
    internal string? Api { get; private set; }

    internal void Present(double timestampMs, ulong chain, string? api)
    {
        if (!double.IsFinite(timestampMs) || timestampMs <= _last) return;
        // DXGI/D3D9 and the kernel can report the same frame. Prefer the
        // named API while active, but allow a renderer reset without Alt+Tab.
        if (Api != null && api == null && timestampMs - _last <= StaleMs) return;
        if (api != Api)
        {
            Clear();
            Api = api;
        }
        Add(timestampMs, chain);
    }
    private readonly Queue<(double Time, ulong Chain)> _frames = new();
    private readonly Dictionary<ulong, int> _counts = new();
    private readonly double[] _intervals = new double[Capacity];
    private double _last = double.NegativeInfinity;

    public void Add(double timestampMs, ulong swapChain = 0)
    {
        if (!double.IsFinite(timestampMs) || timestampMs <= _last) return;
        if (timestampMs - _last > StaleMs) _frames.Clear();
        _last = timestampMs;
        _frames.Enqueue((timestampMs, swapChain));
        while (_frames.Count > Capacity || _frames.Peek().Time < timestampMs - 5000)
            _frames.Dequeue();
    }

    public void Clear()
    {
        Api = null;
        _frames.Clear();
        _last = double.NegativeInfinity;
    }

    public FrameSample? Snapshot(double nowMs)
    {
        if (!double.IsFinite(nowMs) || _frames.Count < 2 || nowMs - _last > StaleMs) return null;

        // Count only the busiest recent swap chain. Menus and videos can have a separate cadence.
        _counts.Clear();
        int highest = 0;
        ulong primary = 0;
        foreach (var frame in _frames)
        {
            if (frame.Time < _last - 500) continue;
            int count = _counts[frame.Chain] = _counts.GetValueOrDefault(frame.Chain) + 1;
            if (count > highest)
            {
                highest = count;
                primary = frame.Chain;
            }
        }

        int samples = 0, recent = 0;
        double recentMs = 0, previous = double.NaN;
        foreach (var frame in _frames)
        {
            if (frame.Chain != primary || frame.Time < nowMs - 5000) continue;
            double elapsed = frame.Time - previous;
            previous = frame.Time;
            if (elapsed is not (> 0 and < 1000)) continue;
            _intervals[samples++] = elapsed;
            if (frame.Time >= _last - 500)
            {
                recentMs += elapsed;
                recent++;
            }
        }

        if (recent == 0) return null;
        Array.Sort(_intervals, 0, samples);
        double mean = recentMs / recent;
        return new FrameSample(1000 / mean, mean, Low(0.01), Low(0.001));

        double Low(double fraction)
        {
            int tail = (int)Math.Ceiling(samples * fraction);
            double sum = 0;
            for (int i = samples - tail; i < samples; i++) sum += _intervals[i];
            return 1000 * tail / sum;
        }
    }
}
