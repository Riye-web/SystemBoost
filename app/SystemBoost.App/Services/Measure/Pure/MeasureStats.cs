// 실제 게임 측정: the numbers. One sample per stats line of sb_framegen (--frame-times --stats-ms 1000), and every
// frame gap the engine listed. Nothing here reads the game: the engine's capture timestamps and its own presents.
// Pure: no Avalonia, no Windows calls (app/SystemBoost.Measure.Tests links this folder).
using System;
using System.Collections.Generic;
using System.Linq;

namespace SystemBoost.App.Services.Measure;

public static class MeasurePhase
{
    public const string Baseline = "baseline";   // --mode off: capture only, nothing generated, nothing shown
    public const string FrameGen = "framegen";   // the frame generation settings of the 프레임 생성 page
}

/// What the engine had on screen during a sample (the stats line's "state"). native/sbfe2 sends off, shown or upscale;
/// alone, resting, trial and hidden came from the engine of 0.8.22 and earlier and are kept for records saved then.
public static class MeasureState
{
    public const string Off = "off", Alone = "alone", Resting = "resting", Trial = "trial", Shown = "shown", Upscale = "upscale",
                        Hidden = "hidden";   // (0.8.22 and earlier) no new frames of the game came, so the engine took its window away

    /// Generated frames were on screen.
    public static bool OnScreen(string state) => state is Shown or Upscale;

    public static string Korean(string state) => state switch
    {
        Off => "게임 그대로",
        Alone => "게임 혼자 fps 읽는 중",
        Resting => "쉬는 중 (게임이 이미 한도 근처)",
        Trial => "시험 생성 (화면에 안 나감)",
        Shown => "생성 프레임 화면에 나감",
        Upscale => "업스케일",
        Hidden => "새 화면이 안 와서 게임 그대로",
        _ => state,
    };
}

/// One stats line. Fps values are frames / seconds over this sample's own window (FrameMeter).
/// GpuPercent: NaN when it could not be read.
public sealed record MeasureSample(
    string Phase, double AtSec, double Seconds, string State,
    double SrcFps, double OutFps, double GenMs, double AnalyzeMs, double TransferMs,
    double EngineAddedLatencyMs,
    long Late, long Skipped,        // the engine's running totals since this phase's engine started
    double GpuPercent,
    int SrcGaps, int OutGaps,
    int Run = 1,                    // repetition number (1-based) within the phase
    SystemSnapshot? System = null)  // CPU, RAM, VRAM, GPU temperature and power read in the same second (null: not read)
{
    /// GPU time per generated frame the engine reported: generation + analysis + copy between GPUs.
    public double ProcessMs => GenMs + AnalyzeMs + TransferMs;
}

/// Frame gaps of one phase, one kind (the game's frames as captured, or our output frames).
public sealed record FrameTimeSummary(int Count, double AvgMs, double AvgFps, double MedianMs, double P99Ms,
                                      double? Low1Fps, double? Low01Fps, double MaxMs)
{
    public static readonly FrameTimeSummary Empty = new(0, 0, 0, 0, 0, null, null, 0);
}

public sealed record PhaseSummary(
    string Phase,
    double Seconds,                 // measured seconds (the game in front)
    double SrcFps,                  // the game's frames as captured, all of the phase
    double ShownSeconds,            // seconds with generated frames on screen
    double? ShownSrcFps,            // the game's frames while generated frames were on screen
    double? ShownOutFps,            // frames handed to the screen while generated frames were on screen
    double? ProcessMs,              // engine GPU time per generated frame, while generating
    double? GpuPercent,             // average GPU use (3D), null when not read
    double? EstAddedLatencyMs,      // 추정: one source frame gap + ProcessMs (see MeasureStats.EstimateAddedLatency)
    double? EngineAddedLatencyMs,   // the engine's own figure, while shown (native/sbfe2: measured, capture to present)
    long Late, long Skipped,
    Dictionary<string, double> StateSeconds,
    FrameTimeSummary Source, FrameTimeSummary Output,
    SystemSummary? System = null,          // averages and peaks of the system readings, null when none were read
    StabilitySummary? Stability = null,    // drift and hitches over the phase (MeasureStability)
    int Runs = 1);                         // repetitions pooled into this summary

public static class MeasureStats
{
    /// Linear interpolation between the closest ranks (q in 0..1) of sorted values.
    public static double Percentile(IReadOnlyList<double> sorted, double q)
    {
        if (sorted.Count == 0) return 0;
        if (q <= 0) return sorted[0];
        if (q >= 1) return sorted[^1];
        double pos = q * (sorted.Count - 1);
        int lo = (int)Math.Floor(pos);
        int hi = Math.Min(lo + 1, sorted.Count - 1);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
    }

    /// "1% low": 1000 / the average of the slowest `share` of frame gaps (at least one gap). Null with fewer gaps
    /// than minCount: 0.1% of 300 frames would be a single frame, not a distribution.
    public static double? LowFps(IReadOnlyList<double> sortedMs, double share, int minCount)
    {
        if (sortedMs.Count < Math.Max(1, minCount)) return null;
        int n = Math.Max(1, (int)Math.Floor(sortedMs.Count * share));
        double sum = 0;
        for (int i = sortedMs.Count - n; i < sortedMs.Count; i++) sum += sortedMs[i];
        double avg = sum / n;
        return avg > 0 ? 1000.0 / avg : null;
    }

    public const int MinFramesFor1Low = 100, MinFramesFor01Low = 1000;

    public static FrameTimeSummary Summarize(IEnumerable<double> gapsMs)
    {
        var s = gapsMs.Where(v => v > 0 && double.IsFinite(v)).ToList();
        if (s.Count == 0) return FrameTimeSummary.Empty;
        s.Sort();
        double avg = s.Average();
        return new FrameTimeSummary(s.Count, avg, avg > 0 ? 1000.0 / avg : 0, Percentile(s, 0.5), Percentile(s, 0.99),
                                    LowFps(s, 0.01, MinFramesFor1Low), LowFps(s, 0.001, MinFramesFor01Low), s[^1]);
    }

    /// 추정, not measured: interpolation holds each game frame until the next one is there, so the picture is about
    /// one source frame gap later, plus the engine's GPU time (analysis, generation, copy between GPUs). The engine's
    /// "addedLatencyMs" on the 프레임 생성 page is not this sum: native/sbfe2 measures it (src/live/Session.cpp,
    /// latency_), the average time from a source frame's capture timestamp to the present of that real frame, so it
    /// takes in the hold, the GPU time and the pacing. Left out of both: the time before the capture, the wait for
    /// the monitor and input to photon latency, so the real figure can be higher.
    /// Upscaling alone waits for no next frame: its source gap is 0 here.
    public static double EstimateAddedLatency(double sourceGapMs, double processMs) => sourceGapMs + processMs;

    /// Frames over seconds: each sample's fps times its own window, so a short sample weighs less.
    private static double Rate(IEnumerable<MeasureSample> samples, Func<MeasureSample, double> fps)
    {
        double frames = 0, sec = 0;
        foreach (var s in samples) { frames += fps(s) * s.Seconds; sec += s.Seconds; }
        return sec > 0 ? frames / sec : 0;
    }

    private static double? WeightedAvg(IEnumerable<MeasureSample> samples, Func<MeasureSample, double> value)
    {
        double sum = 0, sec = 0;
        foreach (var s in samples)
        {
            double v = value(s);
            if (!double.IsFinite(v)) continue;
            sum += v * s.Seconds;
            sec += s.Seconds;
        }
        return sec > 0 ? sum / sec : null;
    }

    /// The engine's running totals start at 0 in every repetition (a new engine each time): the last of each, added up.
    private static long Total(IEnumerable<MeasureSample> samples, Func<MeasureSample, long> value) =>
        samples.GroupBy(s => s.Run).Sum(run => run.Max(value));

    /// srcGaps / outGaps: the gaps of this phase's samples, in order (output gaps only from samples on screen).
    public static PhaseSummary Summarize(string phase, IReadOnlyList<MeasureSample> all,
                                         IEnumerable<double> srcGaps, IEnumerable<double> outGaps)
    {
        var samples = all.Where(s => s.Phase == phase && s.Seconds > 0).ToList();
        var shown = samples.Where(s => MeasureState.OnScreen(s.State)).ToList();
        var states = new Dictionary<string, double>();
        foreach (var s in samples) states[s.State] = states.GetValueOrDefault(s.State) + s.Seconds;
        double seconds = samples.Sum(s => s.Seconds), shownSec = shown.Sum(s => s.Seconds);
        var gpu = WeightedAvg(samples, s => s.GpuPercent);
        var srcList = srcGaps as IReadOnlyList<double> ?? srcGaps.ToList();
        var src = Summarize(srcList);
        var outp = Summarize(outGaps);
        double? shownSrc = shown.Count > 0 ? Rate(shown, s => s.SrcFps) : null;
        double? process = shown.Count > 0 ? WeightedAvg(shown, s => s.ProcessMs) : null;
        double? est = null;
        double generating = shown.Where(s => s.State != MeasureState.Upscale).Sum(s => s.Seconds);
        if (shownSrc is > 0 && process is double p) est = EstimateAddedLatency(1000.0 / shownSrc.Value * (generating / shownSec), p);
        return new PhaseSummary(
            phase, seconds, Rate(samples, s => s.SrcFps), shownSec, shownSrc,
            shown.Count > 0 ? Rate(shown, s => s.OutFps) : null, process, gpu, est,
            shown.Count > 0 ? WeightedAvg(shown, s => s.EngineAddedLatencyMs) : null,
            Total(samples, s => s.Late), Total(samples, s => s.Skipped),
            states, src, outp,
            SystemSummary.Of(samples.Select(s => s.System)),
            samples.Count > 0 ? MeasureStability.Analyze(samples, srcList) : null,
            samples.Count > 0 ? samples.Select(s => s.Run).Distinct().Count() : 0);
    }
}
