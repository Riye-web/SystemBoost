// Reproducible measuring (2026-12): repetitions and spread, 0.1% low edges, stability, system readings, conditions,
// hardware parsing, the engine's lines, and the JSON / CSV / HTML exports.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using SystemBoost.App.Services.Measure;

namespace SystemBoost.Measure.Tests;

internal static class BenchTests
{
    private static MeasureSample S(string phase, double sec, string state, double src, double outp = 0, int run = 1,
                                   SystemSnapshot? sys = null, double gen = 0) =>
        new(phase, 0, sec, state, src, outp, gen, 0, 0, 0, 0, 0, double.NaN, 0, 0, run, sys);

    private static SystemSnapshot Sys(double cpu, double vram, double temp = double.NaN, double power = double.NaN) =>
        new(cpu, 8000, 32000, 50, vram, 7000, 300, temp, power);

    private static PhaseSummary Run(string phase, double src, double? outFps = null, double? engineMs = null)
    {
        var samples = Enumerable.Range(0, 10).Select(_ => S(phase, 1, outFps != null ? MeasureState.Shown : MeasureState.Off, src,
                                                            outFps ?? 0, gen: engineMs ?? 0)).ToList();
        return MeasureStats.Summarize(phase, samples, Enumerable.Repeat(1000 / src, (int)(src * 10)),
                                      outFps is double o ? Enumerable.Repeat(1000 / o, (int)(o * 10)) : Array.Empty<double>());
    }

    private static MeasureSessionInfo Session(string id, string title = "게임 <b>&\"'</b>")
    {
        var b1 = Run(MeasurePhase.Baseline, 60);
        var b2 = Run(MeasurePhase.Baseline, 62);
        var f1 = Run(MeasurePhase.FrameGen, 55, 110, 2);
        var f2 = Run(MeasurePhase.FrameGen, 57, 114, 2.2);
        return new MeasureSessionInfo
        {
            Id = id, Created = new DateTime(2026, 12, 10, 9, 0, 0), WindowTitle = title, WindowWidth = 2560, WindowHeight = 1440,
            Settings = new MeasureSettings("x2", 2, "balanced", false, "wgc", 0, "same"), GenGpuName = "GPU A", RefreshHz = 144,
            AppVersion = "0.8.22", Preset = MeasurePreset.Mid, Repetitions = 2, Scene = MeasureConditions.SceneOf(title),
            Baseline = b1, FrameGen = f1, BaselineRuns = new() { b1, b2 }, FrameGenRuns = new() { f1, f2 },
            Hardware = new MeasureHardware("CPU <X>", 8, 16, 32768,
                new[] { new HardwareGpu("GPU A", "NVIDIA", 8192, "32.0.15.6094", "560.94") }, "Windows 11", 26100, 2560, 1440, 143.9),
            ExternalLatencyMs = 31.5, ExternalLatencyNote = "고속 카메라 240fps",
        };
    }

    public static void Run()
    {
        // ---------------------------------------------------------------- spread
        T.Test("spread of three runs: mean, sample sd, min, max, ci95", () =>
        {
            var s = Spread.Of(new double?[] { 58, 60, 62 })!;
            T.Equal(3, s.N, "n");
            T.Near(60, s.Mean, 1e-9, "mean");
            T.Near(2, s.Sd, 1e-9, "sd (n-1)");
            T.Near(58, s.Min, 1e-9, "min");
            T.Near(62, s.Max, 1e-9, "max");
            T.Near(2.0 / 60 * 100, s.CvPercent, 1e-9, "cv");
            T.Near(4.303 * 2 / Math.Sqrt(3), s.Ci95, 1e-9, "ci95 with t(2)");
            T.Equal("60.0 ± 2.0 (58.0–62.0, n=3)", s.Format(), "format");
        });
        T.Test("spread of one run has no sd", () =>
        {
            var s = Spread.Of(new double?[] { 60 })!;
            T.Check(s.Sd == null && s.Ci95 == null && s.CvPercent == null, "no sd with one value");
            T.Equal("60.0 (n=1)", s.Format(), "format");
        });
        T.Test("spread leaves out missing values and is null when none", () =>
        {
            T.Check(Spread.Of(new double?[] { null, double.NaN }) == null, "null");
            T.Equal(2, Spread.Of(new double?[] { 10, null, 20, double.PositiveInfinity })!.N, "n");
        });
        T.Test("identical runs have zero spread", () =>
        {
            var s = Spread.Of(new double?[] { 60, 60, 60, 60, 60 })!;
            T.Near(0, s.Sd, 1e-12, "sd");
            T.Near(0, s.Ci95, 1e-12, "ci");
        });
        T.Test("t values: table and the normal value beyond 30", () =>
        {
            T.Near(12.706, Spread.TValue95(1), 1e-9, "df1");
            T.Near(2.776, Spread.TValue95(4), 1e-9, "df4");
            T.Near(1.96, Spread.TValue95(100), 1e-9, "df100");
            T.Check(double.IsNaN(Spread.TValue95(0)), "df0");
        });
        T.Test("repeat rows are over runs", () =>
        {
            var rows = MeasureRepeat.Rows(new[] { Run(MeasurePhase.Baseline, 60), Run(MeasurePhase.Baseline, 64) })
                .ToDictionary(r => r.Key);
            T.Near(62, rows["src_fps"].Spread!.Mean, 1e-6, "mean src fps");
            T.Equal(2, rows["src_fps"].Spread!.N, "n");
            T.Check(rows["out_fps"].Spread == null, "baseline has no output fps");
        });

        // ---------------------------------------------------------------- 0.1% low edges
        T.Test("0.1% low: 999 gaps is empty, 1000 uses the slowest one", () =>
        {
            var g = Enumerable.Repeat(10.0, 998).Append(40.0).ToList();
            T.Check(MeasureStats.Summarize(g).Low01Fps == null, "999 frames");
            g.Add(10);
            T.Near(25, MeasureStats.Summarize(g).Low01Fps, 1e-9, "1000 frames -> 1000/40");
        });
        T.Test("0.1% low: 1999 gaps still one gap, 2000 averages two", () =>
        {
            var g = Enumerable.Repeat(10.0, 1997).Append(40.0).Append(20.0).ToList();
            T.Near(25, MeasureStats.Summarize(g).Low01Fps, 1e-9, "1999 -> slowest only");
            g.Add(10);
            T.Near(1000.0 / 30, MeasureStats.Summarize(g).Low01Fps, 1e-9, "2000 -> (40+20)/2");
        });
        T.Test("0.1% low of an even rate equals the rate", () =>
            T.Near(60, MeasureStats.Summarize(Enumerable.Repeat(1000.0 / 60, 5000)).Low01Fps, 1e-9, "flat"));
        T.Test("0.1% low catches one stall that the 1% low dilutes", () =>
        {
            var g = Enumerable.Repeat(10.0, 1999).Append(500.0).ToList();
            var t = MeasureStats.Summarize(g);
            T.Near(1000.0 / ((500 + 10) / 2.0), t.Low01Fps, 1e-9, "0.1% of 2000 = 2 gaps");
            T.Check(t.Low1Fps > t.Low01Fps, "1% low above 0.1% low");
        });
        T.Test("0.1% low pooled over repetitions can exist when no single run has 1000 frames", () =>
        {
            var run = Enumerable.Repeat(16.0, 600).ToList();
            T.Check(MeasureStats.Summarize(run).Low01Fps == null, "one run");
            T.Check(MeasureStats.Summarize(run.Concat(run)).Low01Fps != null, "two runs pooled");
        });

        // ---------------------------------------------------------------- stability
        T.Test("stability: a steady rate has no drift and no hitches", () =>
        {
            var samples = Enumerable.Range(0, 600).Select(_ => S(MeasurePhase.Baseline, 1, MeasureState.Off, 60)).ToList();
            var st = MeasureStability.Analyze(samples, Enumerable.Repeat(1000.0 / 60, 36000).ToList())!;
            T.Near(10, st.Minutes, 1e-9, "minutes");
            T.Near(0, st.SlopeFpsPerMin, 1e-9, "slope");
            T.Near(0, st.DriftPercent, 1e-9, "drift");
            T.Equal(0, st.Hitches, "hitches");
            T.Equal(0, st.Stalls, "stalls");
        });
        T.Test("stability: a falling rate shows negative slope and drift", () =>
        {
            // 60 fps falling by 1 fps per minute over 30 minutes
            var samples = Enumerable.Range(0, 1800).Select(i => S(MeasurePhase.Baseline, 1, MeasureState.Off, 60 - (i + 0.5) / 60.0)).ToList();
            var st = MeasureStability.Analyze(samples, new List<double> { 16.7 })!;
            T.Near(-1, st.SlopeFpsPerMin, 1e-6, "slope");
            T.Check(st.DriftPercent < -40, "drift about -46%");
            T.Near(30, st.Minutes, 1e-9, "minutes");
        });
        T.Test("stability: hitch and stall rules", () =>
        {
            var gaps = Enumerable.Repeat(10.0, 1000).Concat(new[] { 19.0, 21.0, 35.0, 120.0 }).ToList();
            var st = MeasureStability.Analyze(new[] { S(MeasurePhase.Baseline, 60, MeasureState.Off, 60) }, gaps)!;
            T.Equal(3, st.Hitches, "21, 35, 120 are hitches; 19 is not (under 2x10)");
            T.Equal(1, st.Stalls, "120 is a stall");
            T.Near(3, st.HitchesPerMin, 1e-9, "per minute");
            T.Check(!MeasureStability.IsHitch(17, 10), "17 < 18 = median + 8");
            T.Check(MeasureStability.IsHitch(5, 2) == false, "short gaps never hitch (median + 8)");
        });
        T.Test("stability of no samples is null", () => T.Check(MeasureStability.Analyze(Array.Empty<MeasureSample>(), Array.Empty<double>()) == null, "null"));

        // ---------------------------------------------------------------- system readings
        T.Test("system summary: averages, peaks, and missing NVML values stay null", () =>
        {
            var s = SystemSummary.Of(new SystemSnapshot?[] { Sys(20, 3000), Sys(40, 5000), null })!;
            T.Near(30, s.CpuAvg, 1e-9, "cpu avg");
            T.Near(40, s.CpuMax, 1e-9, "cpu max");
            T.Near(4000, s.VramAvgMB, 1e-9, "vram avg");
            T.Check(s.GpuTempAvgC == null && s.GpuPowerMaxW == null, "no temperature or power");
            T.Check(SystemSummary.Of(new SystemSnapshot?[] { null }) == null, "none read");
        });
        T.Test("phase summary carries system readings, stability and runs", () =>
        {
            var samples = new[]
            {
                S(MeasurePhase.Baseline, 1, MeasureState.Off, 60, run: 1, sys: Sys(10, 1000, 60, 150)),
                S(MeasurePhase.Baseline, 1, MeasureState.Off, 60, run: 2, sys: Sys(30, 3000, 70, 170)),
            };
            var p = MeasureStats.Summarize(MeasurePhase.Baseline, samples, Enumerable.Repeat(16.7, 120), Array.Empty<double>());
            T.Equal(2, p.Runs, "runs");
            T.Near(65, p.System!.GpuTempAvgC, 1e-9, "temp avg");
            T.Near(170, p.System.GpuPowerMaxW, 1e-9, "power max");
            T.Check(p.Stability != null, "stability");
        });
        T.Test("system rows say what was not read", () =>
        {
            var s = Session("20261210-090000");
            var rows = MeasureDetail.SystemRows(s).ToDictionary(r => r.Label);
            T.Equal(MeasureDetail.NotRead, rows["GPU 온도 (NVIDIA만)"].Baseline, "no system summary -> not read");
            T.Equal("측정 안 함", rows["CPU 온도"].FrameGen, "cpu temperature");
        });

        // ---------------------------------------------------------------- conditions and hardware
        T.Test("resolution labels and classes", () =>
        {
            T.Equal("1920×1080 (FHD)", MeasureConditions.Resolution(1920, 1080), "fhd");
            T.Equal("2560×1440 (QHD)", MeasureConditions.Resolution(2560, 1440), "qhd");
            T.Equal("3840×2160 (4K UHD)", MeasureConditions.Resolution(3840, 2160), "4k");
            T.Equal("1904×1071", MeasureConditions.Resolution(1904, 1071), "odd size keeps numbers");
            T.Equal("알 수 없음", MeasureConditions.Resolution(0, 0), "unknown");
            T.Equal("1080p", MeasureConditions.ResolutionClass(1071), "class 1080p");
            T.Equal("2160p", MeasureConditions.ResolutionClass(2160), "class 2160p");
            T.Equal("기타", MeasureConditions.ResolutionClass(720), "class other");
        });
        T.Test("preset is what the owner chose; anything else is unset", () =>
        {
            T.Equal("중사양", MeasurePreset.Korean(MeasurePreset.Mid), "mid");
            T.Equal("", MeasurePreset.Normalize("ultra"), "unknown -> unset");
            T.Equal("고르지 않음", MeasurePreset.Korean(null), "unset");
        });
        T.Test("the test scene is recognised by its title", () =>
        {
            T.Equal(MeasureConditions.SceneBench, MeasureConditions.SceneOf("SystemBoost 테스트 장면 1920x1080 60fps medium"), "bench");
            T.Equal(MeasureConditions.SceneGame, MeasureConditions.SceneOf("Some Game"), "game");
            T.Equal(MeasureConditions.SceneGame, MeasureConditions.SceneOf(null), "null");
        });
        T.Test("driver versions: Windows form and the vendor's", () =>
        {
            long umd = (32L << 48) | (0L << 32) | (15L << 16) | 6094L;
            T.Equal("32.0.15.6094", HardwareParse.UmdVersion(umd), "umd");
            T.Equal("560.94", HardwareParse.DriverDisplay("NVIDIA", "32.0.15.6094"), "nvidia");
            T.Equal("536.23", HardwareParse.DriverDisplay("NVIDIA", "31.0.15.3623"), "nvidia older");
            T.Equal("566.03", HardwareParse.DriverDisplay("NVIDIA", "32.0.15.6603"), "nvidia keeps the zero");
            T.Equal("31.0.24033.1003", HardwareParse.DriverDisplay("AMD", "31.0.24033.1003"), "amd as windows says");
            T.Equal("bad", HardwareParse.DriverDisplay("NVIDIA", "bad"), "unparsable stays");
            T.Equal("", HardwareParse.UmdVersion(0), "none");
        });
        T.Test("vendor ids, Windows names, CPU names, software adapters", () =>
        {
            T.Equal("NVIDIA", HardwareParse.Vendor(0x10DE), "nvidia");
            T.Equal("AMD", HardwareParse.Vendor(0x1002), "amd");
            T.Equal("Intel", HardwareParse.Vendor(0x8086), "intel");
            T.Equal("0x1234", HardwareParse.Vendor(0x1234), "other");
            T.Equal("Windows 11", HardwareParse.WindowsName(10, 26100), "11");
            T.Equal("Windows 10", HardwareParse.WindowsName(10, 19045), "10");
            T.Equal("Intel(R) Core(TM) i7 CPU @ 3.60GHz", HardwareParse.CleanCpuName("  Intel(R) Core(TM)   i7 CPU @ 3.60GHz  "), "cpu");
            T.Check(HardwareParse.IsSoftwareAdapter("Microsoft Basic Render Driver", 0x1414), "basic render");
            T.Check(!HardwareParse.IsSoftwareAdapter("NVIDIA GeForce", 0x10DE), "real gpu");
        });
        T.Test("hardware lines name CPU temperature as not measured", () =>
        {
            var lines = Session("x").Hardware!.Lines().ToList();
            T.Check(lines.Any(l => l.Label == "GPU" && l.Value.Contains("560.94")), "gpu with driver");
            T.Check(lines.Any(l => l.Label == "CPU 온도" && l.Value.StartsWith("측정 안 함")), "cpu temp");
            T.Check(lines.Any(l => l.Value.Contains("144Hz")), "refresh rounded");
        });

        // ---------------------------------------------------------------- engine lines
        T.Test("engine stats line with frame times", () =>
        {
            var line = "{\"type\":\"stats\",\"srcFps\":59.9,\"outFps\":119.8,\"genMs\":1.25,\"analyzeMs\":0.5,\"transferMs\":0," +
                       "\"addedLatencyMs\":18.5,\"late\":3,\"skipped\":1,\"measuredSec\":1.002,\"state\":\"shown\"," +
                       "\"srcMs\":[16.6,16.8],\"outMs\":[8.3,8.4,8.2]}";
            T.Equal("stats", EngineLine.TypeOf(line), "type");
            var s = EngineLine.Stats(line)!;
            T.Near(59.9, s.SrcFps, 1e-9, "src");
            T.Equal("shown", s.State, "state");
            T.Equal(2, s.SrcMs.Length, "src gaps");
            T.Equal(3, s.OutMs.Length, "out gaps");
            T.Equal(3L, s.Late, "late");
        });
        T.Test("engine ready, error and junk lines", () =>
        {
            var r = EngineLine.Ready("{\"type\":\"ready\",\"capture\":\"wgc\",\"genGpu\":\"A\",\"displayGpu\":\"A\",\"refreshHz\":143.99}")!;
            T.Equal("wgc", r.Capture, "capture");
            T.Near(143.99, r.RefreshHz, 1e-9, "hz");
            T.Equal("wgc_failed: x", EngineLine.Message("{\"type\":\"error\",\"msg\":\"wgc_failed: x\"}", out var err), "msg");
            T.Check(err, "is error");
            T.Equal("", EngineLine.TypeOf("not json"), "junk");
            T.Equal("", EngineLine.TypeOf("{broken"), "broken");
            T.Check(EngineLine.Stats("{\"type\":\"alive\"}") == null, "not stats");
        });

        // ---------------------------------------------------------------- exports
        T.Test("json export: schema, kinds kept apart, estimates not under measured", () =>
        {
            var json = MeasureExport.ToJson(new[] { Session("20261210-090000") }, null, new DateTime(2026, 12, 10, 12, 0, 0), "0.8.22");
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            T.Equal(MeasureExport.Schema, root.GetProperty("schema").GetString(), "schema");
            var s = root.GetProperty("sessions")[0];
            T.Equal("mid", s.GetProperty("conditions").GetProperty("preset").GetString(), "preset");
            T.Equal("2560×1440 (QHD)", s.GetProperty("conditions").GetProperty("resolution").GetString(), "resolution");
            var measured = s.GetProperty("measured");
            T.Check(!measured.GetProperty("frameGen").TryGetProperty("EstAddedLatencyMs", out _) &&
                    !measured.GetProperty("frameGen").TryGetProperty("estAddedLatencyMs", out _), "no estimate under measured");
            T.Check(s.GetProperty("estimated").GetProperty("addedLatencyMs").ValueKind == JsonValueKind.Number, "estimate present");
            T.Near(31.5, s.GetProperty("external").GetProperty("inputLatencyMs").GetDouble(), 1e-9, "external");
            T.Equal(2, measured.GetProperty("frameGenRuns").GetArrayLength(), "runs");
            var rep = measured.GetProperty("repeatBaseline").EnumerateArray().First(e => e.GetProperty("key").GetString() == "src_fps");
            T.Near(61, rep.GetProperty("mean").GetDouble(), 1e-6, "repeat mean");
            T.Check(json.Contains("중사양"), "Korean not escaped");
            T.Check(!json.Contains("<b>"), "angle brackets escaped in JSON");
        });
        T.Test("csv export: header, pooled + per-run rows, quoting", () =>
        {
            var csv = MeasureExport.ToCsv(new[] { Session("a"), Session("b", "plain") });
            var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            T.Equal(MeasureExport.CsvHeader, lines[0], "header");
            int cols = MeasureExport.CsvHeader.Split(',').Length;
            // each session: baseline all + 2 runs, framegen all + 2 runs
            T.Equal(1 + 2 * 6, lines.Length, "rows");
            T.Check(lines[1].Contains("\"게임 <b>&\"\"'</b>\""), "title quoted with doubled quotes");
            T.Equal(cols, lines[^1].Split(',').Length, "plain row has every column");
            T.Check(MeasureExport.CsvHeader.Contains("est_added_latency_ms") && MeasureExport.CsvHeader.Contains("ext_input_latency_ms"), "kinds in names");
        });
        T.Test("html export: escaped, self-contained, kinds labelled, comparison for two", () =>
        {
            var html = MeasureExport.ToHtml("측정 <비교>", new[] { Session("a"), Session("b") }, null, new DateTime(2026, 12, 10), "0.8.22");
            T.Check(html.StartsWith("<!doctype html>"), "doctype");
            T.Check(!html.Contains("<b>&"), "title not raw");
            T.Check(html.Contains("게임 &lt;b&gt;&amp;&quot;&#39;&lt;/b&gt;"), "title escaped");
            T.Check(html.Contains("측정 &lt;비교&gt;"), "report title escaped");
            T.Check(!html.Contains("<script", StringComparison.OrdinalIgnoreCase), "no scripts");
            T.Check(!html.Contains("http://") && !html.Contains("https://") && !html.Contains("src="), "nothing loaded from outside");
            T.Check(html.Contains("#FF7A1A") && html.Contains("#000"), "colours");
            T.Check(html.Contains(">실측<") && html.Contains(">추정<") && html.Contains(">외부 측정<"), "kinds");
            T.Check(html.Contains("<h2>비교"), "comparison table");
            T.Check(html.Contains("CPU &lt;X&gt;"), "hardware escaped");
            T.Check(html.Contains("560.94"), "driver");
            T.Check(!MeasureExport.ToHtml("one", new[] { Session("a") }, null, DateTime.Now, "x").Contains("<h2>비교"), "no comparison for one");
        });
        T.Test("html escaping of control characters", () =>
            T.Equal("a b&lt;", MeasureExport.Esc("a\u0001b<"), "control"));
        T.Test("export files: csv has a BOM, json and html do not", () =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "sb-export-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var (json, csv, html) = MeasureExport.WriteAll(dir, "report", "보고서", new[] { Session("a") }, null, DateTime.Now, "0.8.22");
                var c = File.ReadAllBytes(csv);
                T.Check(c[0] == 0xEF && c[1] == 0xBB && c[2] == 0xBF, "csv bom");
                T.Check(File.ReadAllBytes(json)[0] == (byte)'{', "json no bom");
                T.Check(File.ReadAllBytes(html)[0] == (byte)'<', "html no bom");
                bool threw = false;
                try { MeasureExport.WriteAll(dir, "..\\x", "t", new[] { Session("a") }, null, DateTime.Now, "x"); }
                catch (ArgumentException) { threw = true; }
                T.Check(threw, "bad name refused");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        });
        T.Test("summary json v2 round trip keeps runs, preset, hardware, external latency", () =>
        {
            var s = Session("20261210-090000");
            var back = MeasureFiles.ParseSummary(MeasureFiles.SummaryJson(s))!;
            T.Equal(2, back.Version, "version");
            T.Equal(MeasurePreset.Mid, back.Preset, "preset");
            T.Equal(2, back.FrameGenRuns.Count, "runs");
            T.Equal("560.94", back.Hardware!.Gpus[0].DriverDisplay, "hardware");
            T.Near(31.5, back.ExternalLatencyMs, 1e-9, "external");
            T.Equal(s.FrameGen!.Stability, back.FrameGen!.Stability, "stability");
        });
        T.Test("version 1 summary still loads with defaults", () =>
        {
            var v1 = "{\"Version\":1,\"Id\":\"x\",\"WindowTitle\":\"g\",\"Baseline\":null,\"FrameGen\":null}";
            var back = MeasureFiles.ParseSummary(v1)!;
            T.Equal(1, back.Version, "version");
            T.Equal("", back.Preset, "preset");
            T.Equal(0, back.BaselineRuns.Count, "runs");
            T.Check(back.ExternalLatencyMs == null, "external");
        });
    }
}
