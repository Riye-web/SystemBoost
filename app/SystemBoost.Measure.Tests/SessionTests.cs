// The session files (CSV, summary.json) and the result card's words.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SystemBoost.App.Services.Measure;

namespace SystemBoost.Measure.Tests;

internal static class SessionTests
{
    private static MeasureSessionInfo Info(PhaseSummary? b, PhaseSummary? f) => new()
    {
        Id = "20261205-101500", Created = new DateTime(2026, 12, 5, 10, 15, 0), WindowTitle = "게임, \"테스트\"",
        WindowWidth = 1920, WindowHeight = 1080, Settings = new MeasureSettings("x2", 2, "balanced", false, "wgc", 0, "same"),
        GenGpuName = "GPU A", DisplayGpuName = "GPU A", CaptureApi = "WGC", RefreshHz = 144, AppVersion = "0.8.22",
        Baseline = b, FrameGen = f,
    };

    private static PhaseSummary Phase(string phase, double sec, double src, double shownSec, double? shownSrc, double? shownOut,
                                      Dictionary<string, double>? states = null) =>
        new(phase, sec, src, shownSec, shownSrc, shownOut, shownOut != null ? 3.0 : null, 80, shownSrc is > 0 ? 1000 / shownSrc + 3 : null,
            null, 2, 0, states ?? new Dictionary<string, double>(), MeasureStats.Summarize(Enumerable.Repeat(1000 / src, 200)),
            shownOut is > 0 ? MeasureStats.Summarize(Enumerable.Repeat(1000 / shownOut.Value, 400)) : FrameTimeSummary.Empty);

    public static void Run()
    {
        T.Test("csv field quoting", () =>
        {
            T.Equal("plain", MeasureFiles.CsvField("plain"), "plain");
            T.Equal("\"a,b\"", MeasureFiles.CsvField("a,b"), "comma");
            T.Equal("\"say \"\"hi\"\"\"", MeasureFiles.CsvField("say \"hi\""), "quote");
            T.Equal("\"two\nlines\"", MeasureFiles.CsvField("two\nlines"), "newline");
        });

        T.Test("samples csv has a header and one row per sample, invariant numbers", () =>
        {
            var w = new StringWriter();
            MeasureFiles.WriteSamples(w, new[]
            {
                new MeasureSample(MeasurePhase.Baseline, 1.5, 1.0, MeasureState.Off, 59.94, 0, 0, 0, 0, 0, 0, 0, double.NaN, 60, 0),
                new MeasureSample(MeasurePhase.FrameGen, 3, 1.002, MeasureState.Shown, 50, 99.5, 1.25, 0.5, 0, 18.2, 4, 1, 87.25, 50, 99),
            });
            var lines = w.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            T.Equal(3, lines.Length, "lines");
            T.Equal(MeasureFiles.SamplesHeader, lines[0], "header");
            T.Equal(24, lines[0].Split(',').Length, "header columns");
            T.Equal("baseline,1.5,1,off,59.94,0,0,0,0,0,0,0,0,,60,0,1,,,,,,,", lines[1], "baseline row (no gpu reading = empty)");
            T.Equal("framegen,3,1.002,shown,50,99.5,1.25,0.5,0,1.75,18.2,4,1,87.3,50,99,1,,,,,,,", lines[2], "framegen row");
        });

        T.Test("frame times csv", () =>
        {
            var w = new StringWriter();
            MeasureFiles.WriteFrameTimes(w, new[] { new MeasureGap(MeasurePhase.Baseline, 1, "source", 16.6667), new MeasureGap(MeasurePhase.FrameGen, 2, "output", 8.3) });
            T.Equal("phase,run,kind,frame_ms\nbaseline,1,source,16.667\nframegen,2,output,8.3\n", w.ToString(), "content");
        });

        T.Test("summary json round trip", () =>
        {
            var info = Info(Phase(MeasurePhase.Baseline, 30, 60, 0, null, null),
                            Phase(MeasurePhase.FrameGen, 30, 55, 25, 55, 110, new() { ["shown"] = 25, ["alone"] = 5 }));
            var back = MeasureFiles.ParseSummary(MeasureFiles.SummaryJson(info));
            T.Check(back != null, "parsed");
            T.Equal(info.WindowTitle, back!.WindowTitle, "title");
            T.Equal(info.Settings, back.Settings, "settings");
            T.Near(110, back.FrameGen!.ShownOutFps, 1e-9, "output fps");
            T.Near(25, back.FrameGen.StateSeconds["shown"], 1e-9, "state seconds");
            T.Check(back.Baseline!.ShownOutFps == null, "null stays null");
            T.Equal(info.FrameGen!.Source, back.FrameGen.Source, "frame time summary");
        });

        T.Test("broken summary json is null, not a crash", () => T.Check(MeasureFiles.ParseSummary("{not json") == null, "null"));

        T.Test("save and load sessions, newest first, utf-8 bom csv", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "sb-measure-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var older = Info(Phase(MeasurePhase.Baseline, 30, 60, 0, null, null), null);
                older.Id = "20261204-090000"; older.Created = new DateTime(2026, 12, 4, 9, 0, 0);
                var newer = Info(null, Phase(MeasurePhase.FrameGen, 30, 55, 25, 55, 110));
                var samples = new[] { new MeasureSample(MeasurePhase.Baseline, 1, 1, MeasureState.Off, 60, 0, 0, 0, 0, 0, 0, 0, 50, 60, 0) };
                var gaps = new[] { new MeasureGap(MeasurePhase.Baseline, 1, "source", 16.7) };
                MeasureFiles.Save(root, older, samples, gaps);
                var dir = MeasureFiles.Save(root, newer, samples, gaps);
                Directory.CreateDirectory(Path.Combine(root, "empty-folder"));   // no summary: left out
                File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, "broken")).FullName, MeasureFiles.Summary), "{");
                var all = MeasureFiles.LoadAll(root);
                T.Equal(2, all.Count, "sessions");
                T.Equal(newer.Id, all[0].Id, "newest first");
                var bytes = File.ReadAllBytes(Path.Combine(dir, MeasureFiles.Samples));
                T.Check(bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "csv starts with a BOM");
                T.Check(File.Exists(Path.Combine(dir, MeasureFiles.FrameTimes)), "frame times file");
                T.Check(!File.Exists(Path.Combine(dir, MeasureFiles.Summary + ".tmp")), "no tmp left");
            }
            finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        });

        T.Test("a session id that leaves the folder is refused", () =>
        {
            var info = Info(null, null);
            info.Id = "..\\x";
            bool threw = false;
            try { MeasureFiles.Save(Path.GetTempPath(), info, Array.Empty<MeasureSample>(), Array.Empty<MeasureGap>()); }
            catch (ArgumentException) { threw = true; }
            T.Check(threw, "threw");
        });

        T.Test("settings in Korean", () =>
        {
            T.Equal("2배 · 균형 · 창 캡처(WGC)", new MeasureSettings("x2", 2, "balanced", false, "wgc", 0, "same").Korean(), "x2");
            T.Equal("자동(최대 4배) · 저사양 · 화면 캡처(DXGI) · 출력 120fps · 업스케일",
                    new MeasureSettings("auto", 4, "low", true, "dxgi", 120, "same").Korean(), "auto");
        });

        T.Test("result rows compare both phases", () =>
        {
            var rows = MeasureReport.Rows(Info(Phase(MeasurePhase.Baseline, 30, 60, 0, null, null),
                                               Phase(MeasurePhase.FrameGen, 30, 55, 25, 55, 110)));
            var src = rows.First(r => r.Label.StartsWith("게임 원본 fps"));
            T.Equal("60.0 fps", src.Baseline, "baseline source");
            T.Equal("55.0 fps", src.FrameGen, "framegen source");
            var outp = rows.First(r => r.Label == "화면에 나간 fps");
            T.Equal("110.0 fps", outp.FrameGen, "output");
            var lat = rows.First(r => r.Label == "추가 지연 (추정)");
            T.Check(lat.FrameGen.EndsWith(" ms"), "latency in ms");
        });

        T.Test("verdict when nothing was shown says so", () =>
        {
            var v = MeasureReport.Verdict(Info(Phase(MeasurePhase.Baseline, 30, 60, 0, null, null),
                Phase(MeasurePhase.FrameGen, 30, 58, 0, null, null, new() { ["trial"] = 10, ["off"] = 20 })));
            T.Check(v != null && v.Contains("화면에 나간 시간이 없었어요") && v.Contains("게임 그대로 20초"), v ?? "null");
        });

        T.Test("verdict with both phases gives the ratio and the source change", () =>
        {
            var v = MeasureReport.Verdict(Info(Phase(MeasurePhase.Baseline, 30, 60, 0, null, null),
                                               Phase(MeasurePhase.FrameGen, 30, 54, 30, 54, 108)));
            T.Check(v != null && v.Contains("1.80배") && v.Contains("10% 낮았어요"), v ?? "null");
        });

        T.Test("verdict says when the game kept its rate", () =>
        {
            var v = MeasureReport.Verdict(Info(Phase(MeasurePhase.Baseline, 30, 60, 0, null, null),
                                               Phase(MeasurePhase.FrameGen, 30, 60, 30, 60.1, 120)));
            T.Check(v != null && v.Contains("거의 같았어요"), v ?? "null");
        });

        T.Test("verdict empty before any phase", () => T.Check(MeasureReport.Verdict(Info(null, null)) == null, "null"));
    }
}
