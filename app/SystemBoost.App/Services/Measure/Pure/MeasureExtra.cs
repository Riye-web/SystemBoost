// 실제 게임 측정: what was added for reproducible measuring (2026-12): repetitions and their spread, the system
// readings of each second (CPU, RAM, VRAM, GPU temperature and power), and long-run stability (drift, hitches).
// Pure: no Avalonia, no Windows calls (app/SystemBoost.Measure.Tests links this folder; so does tools/bench-scene/runner).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SystemBoost.App.Services.Measure;

/// One second of system readings. NaN: could not be read on this PC (never a guess).
///   CpuPercent    all cores, GetSystemTimes
///   RamUsedMB     physical memory in use, all processes (GlobalMemoryStatusEx)
///   GpuPercent    the busiest GPU's 3D engines, all processes ("GPU Engine" counters, Task Manager's figure)
///   VramUsedMB    dedicated video memory in use on the busiest adapter, all processes ("GPU Adapter Memory")
///   VramBudgetMB  the budget DXGI gives a process on that adapter (QueryVideoMemoryInfo, local segment)
///   EngineVramMB  the measuring engine's own dedicated video memory ("GPU Process Memory" of its PID)
///   GpuTempC / GpuPowerW   NVML (NVIDIA only)
public sealed record SystemSnapshot(double CpuPercent, double RamUsedMB, double RamTotalMB, double GpuPercent,
                                    double VramUsedMB, double VramBudgetMB, double EngineVramMB,
                                    double GpuTempC, double GpuPowerW)
{
    public static readonly SystemSnapshot None = new(double.NaN, double.NaN, double.NaN, double.NaN, double.NaN,
                                                     double.NaN, double.NaN, double.NaN, double.NaN);
}

/// Averages and peaks over a phase. Null: never read (the hardware or Windows did not say).
public sealed record SystemSummary(
    double? CpuAvg, double? CpuMax, double? RamAvgMB, double? RamMaxMB, double? RamTotalMB,
    double? GpuAvg, double? GpuMax, double? VramAvgMB, double? VramMaxMB, double? VramBudgetMB,
    double? EngineVramAvgMB, double? EngineVramMaxMB,
    double? GpuTempAvgC, double? GpuTempMaxC, double? GpuPowerAvgW, double? GpuPowerMaxW)
{
    public static SystemSummary? Of(IEnumerable<SystemSnapshot?> snapshots)
    {
        var list = snapshots.Where(s => s != null).Select(s => s!).ToList();
        if (list.Count == 0) return null;
        double? Avg(Func<SystemSnapshot, double> f)
        {
            var v = list.Select(f).Where(double.IsFinite).ToList();
            return v.Count > 0 ? v.Average() : null;
        }
        double? Max(Func<SystemSnapshot, double> f)
        {
            var v = list.Select(f).Where(double.IsFinite).ToList();
            return v.Count > 0 ? v.Max() : null;
        }
        return new SystemSummary(Avg(s => s.CpuPercent), Max(s => s.CpuPercent), Avg(s => s.RamUsedMB), Max(s => s.RamUsedMB),
                                 Max(s => s.RamTotalMB), Avg(s => s.GpuPercent), Max(s => s.GpuPercent),
                                 Avg(s => s.VramUsedMB), Max(s => s.VramUsedMB), Max(s => s.VramBudgetMB),
                                 Avg(s => s.EngineVramMB), Max(s => s.EngineVramMB),
                                 Avg(s => s.GpuTempC), Max(s => s.GpuTempC), Avg(s => s.GpuPowerW), Max(s => s.GpuPowerW));
    }
}

/// The spread of one value over repetitions. Sd is the sample standard deviation (n - 1); Ci95 is the half-width
/// of the 95% confidence interval of the mean (Student's t). Sd and Ci95 are null with one value.
public sealed record Spread(int N, double Mean, double? Sd, double Min, double Max, double? CvPercent, double? Ci95)
{
    // two-sided 95% t values for 1..30 degrees of freedom; 1.96 beyond
    private static readonly double[] T95 =
    {
        12.706, 4.303, 3.182, 2.776, 2.571, 2.447, 2.365, 2.306, 2.262, 2.228, 2.201, 2.179, 2.160, 2.145, 2.131,
        2.120, 2.110, 2.101, 2.093, 2.086, 2.080, 2.074, 2.069, 2.064, 2.060, 2.056, 2.052, 2.048, 2.045, 2.042,
    };

    public static double TValue95(int degreesOfFreedom) =>
        degreesOfFreedom < 1 ? double.NaN : degreesOfFreedom <= T95.Length ? T95[degreesOfFreedom - 1] : 1.96;

    /// Null values and NaN are left out (a run where it was not measured). Null when nothing is left.
    public static Spread? Of(IEnumerable<double?> values)
    {
        var v = values.Where(x => x is double d && double.IsFinite(d)).Select(x => x!.Value).ToList();
        if (v.Count == 0) return null;
        double mean = v.Average();
        if (v.Count == 1) return new Spread(1, mean, null, v[0], v[0], null, null);
        double ss = v.Sum(x => (x - mean) * (x - mean));
        double sd = Math.Sqrt(ss / (v.Count - 1));
        double? cv = Math.Abs(mean) > 1e-12 ? sd / Math.Abs(mean) * 100 : null;
        return new Spread(v.Count, mean, sd, v.Min(), v.Max(), cv, TValue95(v.Count - 1) * sd / Math.Sqrt(v.Count));
    }

    public string Format(string format = "0.0")
    {
        var inv = CultureInfo.InvariantCulture;
        string m = Mean.ToString(format, inv);
        if (Sd is not double sd) return $"{m} (n=1)";
        return $"{m} ± {sd.ToString(format, inv)} ({Min.ToString(format, inv)}–{Max.ToString(format, inv)}, n={N})";
    }
}

public sealed record RepeatRow(string Key, string Label, string Unit, Spread? Spread);

public static class MeasureRepeat
{
    public static readonly int[] Choices = { 1, 3, 5 };

    /// One row per value that is compared between repetitions; the spread is over the runs, not over seconds.
    public static List<RepeatRow> Rows(IReadOnlyList<PhaseSummary> runs)
    {
        RepeatRow Row(string key, string label, string unit, Func<PhaseSummary, double?> pick) =>
            new(key, label, unit, Spread.Of(runs.Select(pick)));
        return new List<RepeatRow>
        {
            Row("src_fps", "게임 원본 fps", "fps", r => r.SrcFps > 0 ? r.SrcFps : null),
            Row("src_low1", "원본 1% low", "fps", r => r.Source.Low1Fps),
            Row("src_low01", "원본 0.1% low", "fps", r => r.Source.Low01Fps),
            Row("out_fps", "화면에 나간 fps (생성 중)", "fps", r => r.ShownOutFps),
            Row("out_low1", "출력 1% low", "fps", r => r.ShownSeconds > 0 ? r.Output.Low1Fps : null),
            Row("engine_ms", "엔진 처리 시간 (프레임당 GPU)", "ms", r => r.ProcessMs),
            Row("gpu_pct", "GPU 사용률", "%", r => r.GpuPercent),
            Row("cpu_pct", "CPU 사용률", "%", r => r.System?.CpuAvg),
        };
    }
}

/// Long-run stability of the game's frames (source): how the rate moved from start to end, and the hitches.
///   SlopeFpsPerMin   least-squares line through the per-second source fps
///   DriftPercent     the last tenth of the time against the first tenth
///   Hitches          frame gaps longer than both 2x the median and the median + 8 ms
///   Stalls           frame gaps of 100 ms or more
public sealed record StabilitySummary(double Minutes, double SlopeFpsPerMin, double FirstFps, double LastFps,
                                      double? DriftPercent, int Hitches, double HitchesPerMin, int Stalls, double MedianMs)
{
    public const string HitchRule = "히치 = 프레임 간격이 중앙값의 2배와 중앙값+8ms를 둘 다 넘은 경우, 멈춤 = 100ms 이상";
}

public static class MeasureStability
{
    /// Long enough to show stability on the page (the 30-minute mode); shorter phases still get the numbers in JSON.
    public const double LongRunSeconds = 300;
    public const int LongRunChoiceSeconds = 1800;
    public const double HitchFactor = 2, HitchExtraMs = 8, StallMs = 100;

    public static bool IsHitch(double gapMs, double medianMs) =>
        gapMs > HitchFactor * medianMs && gapMs > medianMs + HitchExtraMs;

    /// samples in time order (any runs; time is their seconds added up), srcGaps: the phase's source gaps in order.
    public static StabilitySummary? Analyze(IReadOnlyList<MeasureSample> samples, IReadOnlyList<double> srcGaps)
    {
        var s = samples.Where(x => x.Seconds > 0 && double.IsFinite(x.SrcFps)).ToList();
        if (s.Count == 0) return null;
        // time of each sample's middle on one running clock
        var t = new double[s.Count];
        double clock = 0;
        for (int i = 0; i < s.Count; i++) { t[i] = clock + s[i].Seconds / 2; clock += s[i].Seconds; }
        double total = clock;

        // weighted least squares: fps = a + b * minutes
        double sw = 0, sx = 0, sy = 0, sxx = 0, sxy = 0;
        for (int i = 0; i < s.Count; i++)
        {
            double w = s[i].Seconds, x = t[i] / 60, y = s[i].SrcFps;
            sw += w; sx += w * x; sy += w * y; sxx += w * x * x; sxy += w * x * y;
        }
        double den = sw * sxx - sx * sx;
        double slope = Math.Abs(den) > 1e-12 ? (sw * sxy - sx * sy) / den : 0;

        double span = Math.Max(total / 10, Math.Min(total, 1));
        double first = Rate(s, t, 0, span), last = Rate(s, t, total - span, total + 1);
        double? drift = first > 0 ? (last / first - 1) * 100 : null;

        var valid = srcGaps.Where(g => g > 0 && double.IsFinite(g)).ToList();
        var sorted = valid.OrderBy(g => g).ToList();
        double median = MeasureStats.Percentile(sorted, 0.5);
        int hitches = 0, stalls = 0;
        foreach (var g in valid)
        {
            if (IsHitch(g, median)) hitches++;
            if (g >= StallMs) stalls++;
        }
        double minutes = total / 60;
        return new StabilitySummary(minutes, slope, first, last, drift, hitches, minutes > 0 ? hitches / minutes : 0, stalls, median);
    }

    private static double Rate(List<MeasureSample> s, double[] t, double from, double to)
    {
        double frames = 0, sec = 0;
        for (int i = 0; i < s.Count; i++)
        {
            if (t[i] < from || t[i] >= to) continue;
            frames += s[i].SrcFps * s[i].Seconds;
            sec += s[i].Seconds;
        }
        return sec > 0 ? frames / sec : 0;
    }
}
