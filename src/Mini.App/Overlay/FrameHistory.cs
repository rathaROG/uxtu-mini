using System;
using System.Collections.Generic;

namespace UxtuMini.Overlay;

public readonly record struct FrameSample(double Fps, double FrameTimeMs, double OnePercentLow, double PointOnePercentLow)
{
    // One point per second, oldest first. The last second can still be in progress.
    public double[] PeakFrameTimesMs { get; init; } = [];
}

// The caller owns synchronization. Both the ETW timestamps and "now" use QPC milliseconds.
public sealed class FrameHistory
{
    private const int Capacity = 65536; // Bound all swap chains together, even during uncapped menus.
    private const int StaleMs = 1500;
    private const int RecentMs = 500;
    private const int ShortLowMs = 5000;
    private const int LongLowMs = 30000;
    private const int GraphSeconds = 60;
    internal string? Api { get; private set; }
    internal Metric Readings { get; set; } = Metric.Frames;

    // The graph and mean also need the present just before their first interval.
    private int HistoryMs => (Readings & Metric.FrameGraph) != 0 ? GraphSeconds * 1000 + StaleMs :
        (Readings & Metric.PointOnePercent) != 0 ? LongLowMs :
        (Readings & Metric.OnePercent) != 0 ? ShortLowMs : RecentMs + StaleMs;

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
    private readonly List<double> _intervals = new();
    private readonly PriorityQueue<double, double> _slowest = new();
    private double _last = double.NegativeInfinity;

    public void Add(double timestampMs, ulong swapChain = 0)
    {
        if (!double.IsFinite(timestampMs) || timestampMs <= _last) return;
        if (timestampMs - _last > StaleMs) _frames.Clear();
        _last = timestampMs;
        if (_frames.Count == Capacity) _frames.Dequeue();
        _frames.Enqueue((timestampMs, swapChain));
        double cutoff = timestampMs - HistoryMs;
        while (_frames.Peek().Time < cutoff) _frames.Dequeue();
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
            if (frame.Time < _last - RecentMs) continue;
            int count = _counts[frame.Chain] = _counts.GetValueOrDefault(frame.Chain) + 1;
            if (count > highest)
            {
                highest = count;
                primary = frame.Chain;
            }
        }

        bool graph = (Readings & Metric.FrameGraph) != 0;
        bool shortLow = (Readings & Metric.OnePercent) != 0;
        bool longLow = (Readings & Metric.PointOnePercent) != 0;
        double lowStart = nowMs - (longLow ? LongLowMs : ShortLowMs);
        double firstSecond = Math.Floor(_last / 1000) - GraphSeconds + 1;
        double previousSecond = double.NaN;
        Span<double> peaks = stackalloc double[GraphSeconds];
        int peakCount = 0, shortCount = 0, recent = 0;
        double recentMs = 0, previous = double.NaN;
        _intervals.Clear();
        foreach (var frame in _frames)
        {
            if (frame.Chain != primary) continue;
            double start = previous;
            previous = frame.Time;
            double elapsed = frame.Time - start;
            if (double.IsNaN(start)) continue;
            if (elapsed > StaleMs)
            {
                // A different swap chain may have kept the process active in the gap.
                peakCount = shortCount = 0;
                previousSecond = double.NaN;
                _intervals.Clear();
                continue;
            }

            if (graph)
            {
                // Bucket the actual present timestamps, independent of how often the HUD renders.
                double second = Math.Floor(frame.Time / 1000);
                if (second >= firstSecond && second != previousSecond)
                {
                    // A long frame can occupy an entire intervening second.
                    if (second > firstSecond && start < (second - 1) * 1000)
                        peaks[peakCount++] = elapsed;
                    peaks[peakCount++] = elapsed;
                    previousSecond = second;
                }
                else if (second == previousSecond)
                    peaks[peakCount - 1] = Math.Max(peaks[peakCount - 1], elapsed);
            }
            if ((shortLow || longLow) && start >= lowStart)
            {
                _intervals.Add(elapsed);
                if (start >= nowMs - ShortLowMs) shortCount++;
            }
            if (frame.Time >= _last - RecentMs)
            {
                recentMs += elapsed;
                recent++;
            }
        }

        if (recent == 0) return null;
        double mean = recentMs / recent;
        return new FrameSample(1000 / mean, mean, shortLow ? Low(shortCount, 100) : double.NaN,
            longLow ? Low(_intervals.Count, 1000) : double.NaN)
        {
            PeakFrameTimesMs = peaks[..peakCount].ToArray()
        };
    }

    private double Low(int samples, int divisor)
    {
        // Keep only the slowest fraction in a reusable min-heap. Avoid sorting 30 seconds
        // of intervals on the UI thread while the trace worker waits to submit presents.
        int tail = (samples + divisor - 1) / divisor;
        _slowest.Clear();
        for (int i = _intervals.Count - samples; i < _intervals.Count; i++)
        {
            double ms = _intervals[i];
            if (_slowest.Count < tail) _slowest.Enqueue(ms, ms);
            else _slowest.EnqueueDequeue(ms, ms);
        }
        double sum = 0;
        foreach (var item in _slowest.UnorderedItems) sum += item.Element;
        return 1000 * tail / sum;
    }
}
