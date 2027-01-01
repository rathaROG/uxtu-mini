using UxtuMini.Overlay;

internal static class FrameTimingCases
{
    internal static int Run()
    {
        int count = 0;
        void Require(bool good, string description)
        {
            if (!good) throw new InvalidOperationException(description);
            count++;
        }

        var history = new FrameHistory();
        FrameSample Read(double now, Metric readings = Metric.Frames)
        {
            history.Readings = readings;
            return history.Snapshot(now) ?? throw new InvalidOperationException("Missing frame sample");
        }

        // A 100 ms stall ends outside the last half-second mean. The graph still sees it.
        for (int t = 0; t <= 1000; t += 10)
            if (t <= 100 || t >= 200) history.Add(t);
        var first = Read(1000);
        Require(first is { Fps: 100, FrameTimeMs: 10, PeakFrameTimesMs: [100, 10] },
            "A short stutter survives averaging");
        for (int t = 1010; t <= 6000; t += 10)
            if (t <= 2500 || t >= 2750) history.Add(t);
        var second = Read(6000, Metric.FrameGraph);
        Require(second.PeakFrameTimesMs is [100, 10, 250, 10, 10, 10, 10],
            "Five-second display refresh preserves intervening peaks");
        Require(first.PeakFrameTimesMs is [100, 10] &&
                Read(6050).PeakFrameTimesMs.SequenceEqual(second.PeakFrameTimesMs),
            "Earlier snapshots are immutable and redraws do not append duplicate peaks");
        Require(Read(6050, Metric.Default).PeakFrameTimesMs.Length == 0, "Skip unselected frame graph");
        for (int t = 6010; t <= 9000; t += 10) history.Add(t);
        Require(Read(9000).PeakFrameTimesMs is [10, 10, 10], "Default readings keep only recent history");

        history.Clear();
        for (int t = 0; t <= 30000; t += 10)
            if (t is not (> 100 and < 200) and not (> 1600 and < 1650)) history.Add(t);
        // Slowest three of 2,987 intervals are 100, 50 and 10 ms. The last five seconds are steady.
        Require(Read(30000) is { OnePercentLow: 100, PointOnePercentLow: 18.75 },
            "Independent five-second and thirty-second lows");
        Require(Read(30000, Metric.OnePercent).OnePercentLow == 100 &&
                Read(30000, Metric.PointOnePercent).PointOnePercentLow == 18.75,
            "Each low FPS reading works on its own");
        for (int t = 30010; t <= 31800; t += 10) history.Add(t);
        Require(Read(31800).PointOnePercentLow == 100, "Old peaks expire from the thirty-second low");

        history.Clear();
        for (int t = 0; t <= 30000; t += 2)
            if (t <= 1010 || t >= 1110) history.Add(t);
        Require(Read(30000).PointOnePercentLow == 15000d / (100 + 14 * 2),
            "500 FPS retains a full thirty seconds beyond the old 8,192-frame limit");
        for (int t = 30002; t <= 60000; t += 2) history.Add(t);
        var minute = Read(60000);
        Require(minute.PeakFrameTimesMs.Length == 60 && minute.PeakFrameTimesMs[0] == 100,
            "Graph keeps exactly sixty timestamp buckets");
        for (int t = 60002; t <= 61000; t += 2) history.Add(t);
        Require(Read(61000).PeakFrameTimesMs.Max() == 2, "Old peak leaves the graph on the next second");

        history.Clear();
        history.Add(980);
        history.Add(990);
        history.Add(2090);
        Require(Read(2090).PeakFrameTimesMs is [10, 1100, 1100],
            "A long frame spanning an entire second remains visible");
        for (int t = 2100; t <= 60000; t += 10) history.Add(t);
        Require(Read(60000).PeakFrameTimesMs is [1100, 1100, ..],
            "The first graph second can start mid-stutter");
        Require(history.Snapshot(61501) == null, "Stale frame data unavailable");
        history.Add(62000);
        history.Add(62010);
        Require(Read(62010).PeakFrameTimesMs is [10], "Stale gap starts a fresh graph");

        history.Clear();
        history.Present(0, 1, "DXGI");
        history.Present(100, 1, "DXGI");
        for (int t = 125; t <= 2250; t += 25) history.Present(t, 2, "DXGI");
        Require(Read(2250).PeakFrameTimesMs is [25, 25, 25], "Busiest chain alone supplies peaks");
        for (int t = 2260; t <= 2800; t += 10) history.Present(t, 1, "DXGI");
        Require(Read(2800) is { PeakFrameTimesMs: [10], PointOnePercentLow: 100 },
            "Another chain cannot bridge a stale gap in the current chain");
        history.Present(2810, 1, "D3D9");
        Require(history.Snapshot(2810) == null, "Renderer change clears frame history");
        history.Present(2815, 1, "D3D9");
        Require(Read(2815) is { PeakFrameTimesMs: [5], PointOnePercentLow: 200 },
            "Renderer change starts separate peaks and lows");
        return count;
    }
}
