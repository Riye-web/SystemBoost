// Percentiles, lows, frame gap summaries and phase summaries.
using System;
using System.Collections.Generic;
using System.Linq;
using SystemBoost.App.Services.Measure;

namespace SystemBoost.Measure.Tests;

internal static class StatsTests
{
    private static MeasureSample S(string phase, double sec, string state, double src, double outp,
                                   double gen = 0, double analyze = 0, double gpu = double.NaN, long late = 0, double engineLat = 0) =>
        new(phase, 0, sec, state, src, outp, gen, analyze, 0, engineLat, late, 0, gpu, 0, 0);

    public static void Run()
    {
        T.Test("percentile of one value", () => T.Near(7, MeasureStats.Percentile(new[] { 7.0 }, 0.99), 1e-9, "p99"));
        T.Test("percentile empty is 0", () => T.Near(0, MeasureStats.Percentile(Array.Empty<double>(), 0.5), 1e-9, "p50"));
        T.Test("percentile interpolates between ranks", () =>
        {
            var v = new[] { 10.0, 20, 30, 40 };
            T.Near(25, MeasureStats.Percentile(v, 0.5), 1e-9, "p50");
            T.Near(10, MeasureStats.Percentile(v, 0), 1e-9, "p0");
            T.Near(40, MeasureStats.Percentile(v, 1), 1e-9, "p100");
            T.Near(37, MeasureStats.Percentile(v, 0.9), 1e-9, "p90");
        });

        T.Test("1% low is the slowest 1% averaged", () =>
        {
            // 990 gaps of 10 ms and 10 of 50 ms: the slowest 1% (10 gaps) average 50 ms -> 20 fps
            var gaps = Enumerable.Repeat(10.0, 990).Concat(Enumerable.Repeat(50.0, 10)).ToList();
            var t = MeasureStats.Summarize(gaps);
            T.Equal(1000, t.Count, "count");
            T.Near(20, t.Low1Fps, 1e-9, "1% low");
            T.Near(1000.0 / 10.4, t.AvgFps, 1e-9, "avg fps");
            T.Near(10, t.MedianMs, 1e-9, "median");
            T.Near(50, t.MaxMs, 1e-9, "max");
            T.Near(20, t.Low01Fps, 1e-9, "0.1% low (one gap of 1000)");
        });

        T.Test("lows need enough frames", () =>
        {
            var t = MeasureStats.Summarize(Enumerable.Repeat(16.0, 99));
            T.Check(t.Low1Fps == null, "1% low with 99 frames must be empty");
            T.Check(t.Low01Fps == null, "0.1% low with 99 frames must be empty");
            var u = MeasureStats.Summarize(Enumerable.Repeat(16.0, 500));
            T.Check(u.Low1Fps != null, "1% low with 500 frames");
            T.Check(u.Low01Fps == null, "0.1% low with 500 frames must be empty");
        });

        T.Test("bad gaps are left out", () =>
        {
            var t = MeasureStats.Summarize(new[] { 10.0, 0, -5, double.NaN, double.PositiveInfinity, 20 });
            T.Equal(2, t.Count, "count");
            T.Near(15, t.AvgMs, 1e-9, "avg");
        });

        T.Test("empty gaps give the empty summary", () => T.Equal(FrameTimeSummary.Empty, MeasureStats.Summarize(Array.Empty<double>()), "empty"));

        T.Test("estimated added latency is one source gap plus processing", () =>
            T.Near(16.6667 + 2.5, MeasureStats.EstimateAddedLatency(1000.0 / 60, 2.5), 1e-3, "est"));

        T.Test("phase summary weighs samples by their seconds and counts only its phase", () =>
        {
            var samples = new List<MeasureSample>
            {
                S(MeasurePhase.Baseline, 1.0, MeasureState.Off, 60, 0, gpu: 90),
                S(MeasurePhase.Baseline, 0.5, MeasureState.Off, 30, 0, gpu: 60),
                S(MeasurePhase.FrameGen, 1.0, MeasureState.Shown, 50, 100),
            };
            var p = MeasureStats.Summarize(MeasurePhase.Baseline, samples, Array.Empty<double>(), Array.Empty<double>());
            T.Near(1.5, p.Seconds, 1e-9, "seconds");
            T.Near((60 + 15) / 1.5, p.SrcFps, 1e-9, "source fps = frames / seconds");
            T.Near((90 + 30) / 1.5, p.GpuPercent, 1e-9, "gpu weighted");
            T.Check(p.ShownOutFps == null && p.EstAddedLatencyMs == null, "baseline has no output and no latency");
            T.Near(0, p.ShownSeconds, 1e-9, "shown seconds");
        });

        T.Test("frame generation summary uses only the seconds on screen for output and latency", () =>
        {
            var samples = new List<MeasureSample>
            {
                S(MeasurePhase.FrameGen, 1, MeasureState.Alone, 60, 0, late: 0),
                S(MeasurePhase.FrameGen, 1, MeasureState.Trial, 55, 110, gen: 2, analyze: 1, late: 3),
                S(MeasurePhase.FrameGen, 1, MeasureState.Shown, 50, 100, gen: 2, analyze: 1, late: 5, engineLat: 20),
                S(MeasurePhase.FrameGen, 1, MeasureState.Shown, 50, 100, gen: 4, analyze: 1, late: 9, engineLat: 22),
            };
            var p = MeasureStats.Summarize(MeasurePhase.FrameGen, samples, Array.Empty<double>(), Array.Empty<double>());
            T.Near(4, p.Seconds, 1e-9, "seconds");
            T.Near(2, p.ShownSeconds, 1e-9, "shown seconds");
            T.Near(100, p.ShownOutFps, 1e-9, "output while shown");
            T.Near(50, p.ShownSrcFps, 1e-9, "source while shown");
            T.Near(4, p.ProcessMs, 1e-9, "processing while shown");
            T.Near(20 + 4, p.EstAddedLatencyMs, 1e-9, "estimate = 1000/50 + 4");
            T.Near(21, p.EngineAddedLatencyMs, 1e-9, "engine estimate");
            T.Equal(9L, p.Late, "late is the engine's running total");
            T.Near(1, p.StateSeconds[MeasureState.Alone], 1e-9, "alone seconds");
            T.Near(1, p.StateSeconds[MeasureState.Trial], 1e-9, "trial seconds");
            T.Near(2, p.StateSeconds[MeasureState.Shown], 1e-9, "shown state seconds");
            T.Check(p.GpuPercent == null, "no gpu reading -> null");
        });

        T.Test("several repetitions: late and skipped frames are added up, not the worst run", () =>
        {   // every repetition is a new engine, so each one counts from 0 (the 45 fps x4 runs of 2026-12-10)
            var samples = new List<MeasureSample>();
            foreach (var (run, late) in new[] { (1, 1L), (2, 182L), (3, 3L) })
                foreach (var part in new[] { late / 2, late })
                    samples.Add(S(MeasurePhase.FrameGen, 1, MeasureState.Shown, 45, 144, late: part) with { Run = run, Skipped = part * 2 });
            var p = MeasureStats.Summarize(MeasurePhase.FrameGen, samples, Array.Empty<double>(), Array.Empty<double>());
            T.Equal(186L, p.Late, "late");
            T.Equal(372L, p.Skipped, "skipped");
            T.Equal(182L, MeasureStats.Summarize(MeasurePhase.FrameGen, samples.Where(s => s.Run == 2).ToList(), Array.Empty<double>(), Array.Empty<double>()).Late, "one run");
        });

        T.Test("the estimate is the engine's sum: upscaling alone waits for no next frame", () =>
        {
            var up = new List<MeasureSample> { S(MeasurePhase.FrameGen, 1, MeasureState.Upscale, 50, 50, gen: 2) };
            T.Near(2, MeasureStats.Summarize(MeasurePhase.FrameGen, up, Array.Empty<double>(), Array.Empty<double>()).EstAddedLatencyMs, 1e-9, "upscaling only");
            up.Add(S(MeasurePhase.FrameGen, 3, MeasureState.Shown, 50, 100, gen: 2));
            T.Near(2 + 20 * 0.75, MeasureStats.Summarize(MeasurePhase.FrameGen, up, Array.Empty<double>(), Array.Empty<double>()).EstAddedLatencyMs, 1e-9, "three quarters generating");
            T.Check(MeasureReport.LatencyHow.Contains("추정") && MeasureReport.LatencyHow.Contains("캡처") && MeasureReport.LatencyHow.Contains("입력"), "says what it leaves out");
        });

        T.Test("hidden output: on screen is the game itself", () =>
        {
            T.Check(!MeasureState.OnScreen(MeasureState.Hidden) && MeasureState.Korean(MeasureState.Hidden) != MeasureState.Hidden, "state");
        });

        T.Test("the engine's own words come out in Korean, the rest stays", () =>
        {
            foreach (var m in new[] { "capture_lost", "device_lost (hr=0x887A0005)", "device_lost: Map cb (hr=0x887A0005)" })
                T.Check(EngineWords.Korean(m) is { } k && k.Contains("게임") && !k.Contains("_lost"), m);
            T.Check(EngineWords.Korean("wgc_failed: x") == null && EngineWords.Korean("game window not found") == null, "others");
            T.Check(EngineWords.Passing("capture_lost") && !EngineWords.Passing("device_lost (hr=0x1)"), "only a lost capture can come back by itself");
        });

        T.Test("upscale counts as on screen", () => T.Check(MeasureState.OnScreen(MeasureState.Upscale) && !MeasureState.OnScreen(MeasureState.Trial), "states"));
    }
}
