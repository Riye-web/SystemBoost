// 실제 게임 측정: exports. One session or several (a comparison) as JSON, CSV (UTF-8 with a BOM, so Excel reads the
// Korean) and one self-contained HTML report (no scripts, no external files, black + #FF7A1A). Every export keeps
// 실측 (measured on this PC), 추정 (worked out by a stated formula) and 외부 측정 (typed in by the owner) apart, and
// lists the hardware and the conditions. Pure: no Avalonia, no Windows calls.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace SystemBoost.App.Services.Measure;

/// The rows the page and the HTML report add under the main result table.
public static class MeasureDetail
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public const string NotRead = "측정 못 함";

    private static string Pair(double? avg, double? max, string unit, string format = "0")
    {
        if (avg is not double a) return NotRead;
        string s = a.ToString(format, Inv) + unit;
        return max is double m ? $"{s} (최고 {m.ToString(format, Inv)}{unit})" : s;
    }

    private static string One(double? v, string unit, string format = "0") => v is double d ? d.ToString(format, Inv) + unit : NotRead;

    /// CPU, RAM, VRAM, GPU temperature and power per phase. "—" for a phase not measured, "측정 못 함" for a value
    /// this PC did not give (GPU temperature and power on cards other than NVIDIA, say).
    public static List<MeasureRow> SystemRows(MeasureSessionInfo s)
    {
        string Cell(PhaseSummary? p, Func<SystemSummary, string> pick) =>
            p == null ? MeasureReport.None : p.System is { } sys ? pick(sys) : NotRead;
        var b = s.Baseline;
        var f = s.FrameGen;
        MeasureRow Row(string label, Func<SystemSummary, string> pick) => new(label, Cell(b, pick), Cell(f, pick));
        return new List<MeasureRow>
        {
            Row("CPU 사용률 (전체)", x => Pair(x.CpuAvg, x.CpuMax, "%")),
            Row("RAM 사용 (전체)", x => Pair(x.RamAvgMB, x.RamMaxMB, " MB")),
            Row("VRAM 사용 (GPU 전체)", x => Pair(x.VramAvgMB, x.VramMaxMB, " MB")),
            Row("VRAM 예산 (DXGI)", x => One(x.VramBudgetMB, " MB")),
            Row("측정 엔진의 VRAM", x => Pair(x.EngineVramAvgMB, x.EngineVramMaxMB, " MB")),
            Row("GPU 온도 (NVIDIA만)", x => Pair(x.GpuTempAvgC, x.GpuTempMaxC, "°C")),
            Row("GPU 전력 (NVIDIA만)", x => Pair(x.GpuPowerAvgW, x.GpuPowerMaxW, " W", "0.0")),
            new("CPU 온도", "측정 안 함", "측정 안 함"),
        };
    }

    /// Drift and hitches per phase.
    public static List<MeasureRow> StabilityRows(MeasureSessionInfo s)
    {
        string Cell(PhaseSummary? p, Func<StabilitySummary, string> pick) =>
            p?.Stability is { } st ? pick(st) : MeasureReport.None;
        var b = s.Baseline;
        var f = s.FrameGen;
        MeasureRow Row(string label, Func<StabilitySummary, string> pick) => new(label, Cell(b, pick), Cell(f, pick));
        return new List<MeasureRow>
        {
            Row("잰 시간", st => st.Minutes.ToString("0.0", Inv) + "분"),
            Row("원본 fps 처음 → 끝 (각 10%)", st => $"{st.FirstFps.ToString("0.0", Inv)} → {st.LastFps.ToString("0.0", Inv)}"),
            Row("변화 (끝 / 처음)", st => st.DriftPercent is double d ? (d >= 0 ? "+" : "") + d.ToString("0.0", Inv) + "%" : MeasureReport.None),
            Row("추세 (분당)", st => (st.SlopeFpsPerMin >= 0 ? "+" : "") + st.SlopeFpsPerMin.ToString("0.00", Inv) + " fps/분"),
            Row("히치", st => $"{st.Hitches}번 (분당 {st.HitchesPerMin.ToString("0.0", Inv)})"),
            Row("100ms 이상 멈춤", st => $"{st.Stalls}번"),
        };
    }

    public const string ExternalHow =
        "외부 측정은 SystemBoost가 잰 값이 아니에요. 고속 카메라나 클릭-화면 지연 측정기처럼 다른 장비로 잰 입력 지연을 직접 적은 값이에요.";
}

public static class MeasureExport
{
    public const string Schema = "systemboost-measure-export/1";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    /// UTF-8 with a BOM: Excel opens the Korean text right.
    public static readonly Encoding CsvEncoding = new UTF8Encoding(true);
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),   // Korean stays readable; < > & ' are still escaped
    };

    // ------------------------------------------------------------ JSON
    public static string ToJson(IReadOnlyList<MeasureSessionInfo> sessions, MeasureHardware? hardware, DateTime exported,
                                string appVersion)
    {
        var root = new Dictionary<string, object?>
        {
            ["schema"] = Schema,
            ["exported"] = exported.ToString("yyyy-MM-ddTHH:mm:ss", Inv),
            ["app"] = "SystemBoost " + appVersion,
            ["kinds"] = new Dictionary<string, string>
            {
                ["measured"] = "실측: 이 PC에서 SystemBoost가 잰 값",
                ["estimated"] = "추정: 적힌 식으로 계산한 값 (잰 값이 아님)",
                ["external"] = "외부 측정: 사용자가 다른 장비로 재서 적은 값",
            },
            ["hardware"] = hardware,
            ["sessions"] = sessions.Select(SessionJson).ToList(),
        };
        return JsonSerializer.Serialize(root, Json);
    }

    private static Dictionary<string, object?> SessionJson(MeasureSessionInfo s)
    {
        var f = s.FrameGen;
        return new Dictionary<string, object?>
        {
            ["id"] = s.Id,
            ["created"] = s.Created.ToString("yyyy-MM-ddTHH:mm:ss", Inv),
            ["source"] = s.Source,
            ["window"] = new Dictionary<string, object?> { ["title"] = s.WindowTitle, ["width"] = s.WindowWidth, ["height"] = s.WindowHeight },
            ["conditions"] = new Dictionary<string, object?>
            {
                ["scene"] = s.Scene,
                ["resolution"] = MeasureConditions.Resolution(s.WindowWidth, s.WindowHeight),
                ["resolutionClass"] = MeasureConditions.ResolutionClass(s.WindowHeight),
                ["preset"] = MeasurePreset.Normalize(s.Preset),
                ["presetKorean"] = MeasurePreset.Korean(s.Preset),
                ["repetitions"] = s.Repetitions,
                ["frameGenSettings"] = s.Settings,
                ["frameGenSettingsKorean"] = s.Settings?.Korean(),
                ["frameGenLabel"] = s.FrameGenLabel,
                ["captureApi"] = s.CaptureApi,
                ["genGpu"] = s.GenGpuName,
                ["displayGpu"] = s.DisplayGpuName,
                ["refreshHz"] = s.RefreshHz,
                ["appVersion"] = s.AppVersion,
                ["protectedConsent"] = s.ProtectedConsent,
            },
            ["hardware"] = s.Hardware,
            ["measured"] = new Dictionary<string, object?>
            {
                ["baseline"] = PhaseJson(s.Baseline),
                ["frameGen"] = PhaseJson(f),
                ["baselineRuns"] = s.BaselineRuns.Select(PhaseJson).ToList(),
                ["frameGenRuns"] = s.FrameGenRuns.Select(PhaseJson).ToList(),
                ["repeatBaseline"] = RepeatJson(s.BaselineRuns),
                ["repeatFrameGen"] = RepeatJson(s.FrameGenRuns),
            },
            ["estimated"] = new Dictionary<string, object?>
            {
                ["addedLatencyMs"] = f?.EstAddedLatencyMs,
                ["engineAddedLatencyMs"] = f?.EngineAddedLatencyMs,
                ["formula"] = MeasureReport.LatencyHow,
            },
            ["external"] = new Dictionary<string, object?>
            {
                ["inputLatencyMs"] = s.ExternalLatencyMs,
                ["note"] = s.ExternalLatencyNote,
                ["how"] = MeasureDetail.ExternalHow,
            },
            ["notMeasured"] = new Dictionary<string, object?>
            {
                ["cpuTemperature"] = MeasureHardware.CpuTemperature,
                ["inputLatency"] = "SystemBoost는 입력부터 화면까지의 지연을 재지 않아요",
            },
        };
    }

    /// A phase summary without its estimates (they go under "estimated").
    private static Dictionary<string, object?>? PhaseJson(PhaseSummary? p)
    {
        if (p == null) return null;
        return new Dictionary<string, object?>
        {
            ["phase"] = p.Phase, ["runs"] = p.Runs, ["seconds"] = p.Seconds, ["srcFps"] = p.SrcFps,
            ["shownSeconds"] = p.ShownSeconds, ["shownSrcFps"] = p.ShownSrcFps, ["shownOutFps"] = p.ShownOutFps,
            ["engineGpuMs"] = p.ProcessMs, ["gpuPercent"] = p.GpuPercent, ["lateTotal"] = p.Late, ["skippedTotal"] = p.Skipped,
            ["stateSeconds"] = p.StateSeconds, ["source"] = p.Source, ["output"] = p.Output,
            ["system"] = p.System, ["stability"] = p.Stability,
        };
    }

    private static List<Dictionary<string, object?>> RepeatJson(IReadOnlyList<PhaseSummary> runs) =>
        runs.Count == 0 ? new() : MeasureRepeat.Rows(runs).Where(r => r.Spread != null).Select(r => new Dictionary<string, object?>
        {
            ["key"] = r.Key, ["label"] = r.Label, ["unit"] = r.Unit, ["n"] = r.Spread!.N, ["mean"] = r.Spread.Mean,
            ["sd"] = r.Spread.Sd, ["min"] = r.Spread.Min, ["max"] = r.Spread.Max, ["cvPercent"] = r.Spread.CvPercent,
            ["ci95"] = r.Spread.Ci95,
        }).ToList();

    // ------------------------------------------------------------ CSV
    /// One row per session, phase and run ("all" = the runs pooled). Column prefixes: est_ 추정, ext_ 외부 측정;
    /// everything else is 실측. Empty cell: not measured.
    public const string CsvHeader =
        "session_id,created,source,scene,window_title,width,height,resolution,preset,frame_gen,phase,run,seconds," +
        "src_fps,src_avg_fps_frames,src_low1_fps,src_low01_fps,src_median_ms,src_p99_ms,src_max_ms," +
        "shown_seconds,shown_src_fps,shown_out_fps,out_low1_fps,out_low01_fps,out_median_ms,out_p99_ms," +
        "engine_gpu_ms,gpu_percent,cpu_percent,ram_used_mb,vram_used_mb,vram_budget_mb,engine_vram_mb," +
        "gpu_temp_c,gpu_power_w,hitches,stalls,drift_percent,late_total," +
        "est_added_latency_ms,ext_input_latency_ms,cpu_name,gpu_name,driver,os,refresh_hz";

    public static string ToCsv(IReadOnlyList<MeasureSessionInfo> sessions)
    {
        var sb = new StringBuilder();
        sb.Append(CsvHeader).Append('\n');
        foreach (var s in sessions)
        {
            void Phase(PhaseSummary? pooled, List<PhaseSummary> runs)
            {
                if (pooled == null) return;
                CsvRow(sb, s, pooled, "all");
                if (runs.Count > 1) for (int i = 0; i < runs.Count; i++) CsvRow(sb, s, runs[i], (i + 1).ToString(Inv));
            }
            Phase(s.Baseline, s.BaselineRuns);
            Phase(s.FrameGen, s.FrameGenRuns);
        }
        return sb.ToString();
    }

    private static void CsvRow(StringBuilder sb, MeasureSessionInfo s, PhaseSummary p, string run)
    {
        string N(double? v, string f = "0.###") => v is double d && double.IsFinite(d) ? d.ToString(f, Inv) : "";
        bool shown = p.ShownSeconds > 0;
        var gpu = s.Hardware?.Gpus.FirstOrDefault(g => g.Name == s.GenGpuName) ?? s.Hardware?.Gpus.FirstOrDefault();
        var cells = new[]
        {
            s.Id, s.Created.ToString("yyyy-MM-dd HH:mm:ss", Inv), s.Source, s.Scene, s.WindowTitle,
            s.WindowWidth.ToString(Inv), s.WindowHeight.ToString(Inv), MeasureConditions.Resolution(s.WindowWidth, s.WindowHeight),
            MeasurePreset.Normalize(s.Preset), p.Phase == MeasurePhase.FrameGen ? (s.FrameGenLabel.Length > 0 ? s.FrameGenLabel : s.Settings?.Mode ?? "") : "off",
            p.Phase, run, N(p.Seconds, "0.#"),
            N(p.SrcFps, "0.##"), N(p.Source.Count > 0 ? p.Source.AvgFps : null, "0.##"), N(p.Source.Low1Fps, "0.##"), N(p.Source.Low01Fps, "0.##"),
            N(p.Source.Count > 0 ? p.Source.MedianMs : null), N(p.Source.Count > 0 ? p.Source.P99Ms : null), N(p.Source.Count > 0 ? p.Source.MaxMs : null),
            N(p.ShownSeconds, "0.#"), N(p.ShownSrcFps, "0.##"), N(p.ShownOutFps, "0.##"),
            N(shown ? p.Output.Low1Fps : null, "0.##"), N(shown ? p.Output.Low01Fps : null, "0.##"),
            N(shown && p.Output.Count > 0 ? p.Output.MedianMs : null), N(shown && p.Output.Count > 0 ? p.Output.P99Ms : null),
            N(p.ProcessMs), N(p.GpuPercent, "0.#"), N(p.System?.CpuAvg, "0.#"), N(p.System?.RamAvgMB, "0"),
            N(p.System?.VramAvgMB, "0"), N(p.System?.VramBudgetMB, "0"), N(p.System?.EngineVramAvgMB, "0"),
            N(p.System?.GpuTempAvgC, "0.#"), N(p.System?.GpuPowerAvgW, "0.#"),
            p.Stability?.Hitches.ToString(Inv) ?? "", p.Stability?.Stalls.ToString(Inv) ?? "", N(p.Stability?.DriftPercent, "0.##"),
            p.Late.ToString(Inv),
            N(p.Phase == MeasurePhase.FrameGen ? p.EstAddedLatencyMs : null, "0.#"), N(s.ExternalLatencyMs, "0.#"),
            s.Hardware?.Cpu ?? "", gpu?.Name ?? s.GenGpuName, gpu?.DriverDisplay ?? "",
            s.Hardware is { Os.Length: > 0 } h ? $"{h.Os} {h.OsBuild}" : "", N(s.RefreshHz, "0.##"),
        };
        sb.Append(string.Join(",", cells.Select(MeasureFiles.CsvField))).Append('\n');
    }

    // ------------------------------------------------------------ HTML
    /// Text for HTML element content and attribute values.
    public static string Esc(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length + 16);
        foreach (var c in s)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\'': sb.Append("&#39;"); break;
                default:
                    if (c < ' ' && c != '\n' && c != '\t') sb.Append(' ');   // control characters from a window title
                    else sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    private const string Css = @"
:root{color-scheme:dark}
*{box-sizing:border-box}
body{margin:0;background:#000;color:#ECECEC;font:15px/1.55 'Malgun Gothic','Apple SD Gothic Neo',system-ui,sans-serif}
main{max-width:1100px;margin:0 auto;padding:28px 16px 60px}
h1{font-size:26px;margin:0 0 4px} h1 b{color:#FF7A1A}
h2{font-size:19px;margin:34px 0 8px;border-left:4px solid #FF7A1A;padding-left:10px}
h3{font-size:15px;margin:20px 0 6px;color:#FFB27A}
.muted{color:#9A9A9A}
.tag{display:inline-block;border-radius:4px;padding:0 7px;font-size:12px;font-weight:700;vertical-align:middle}
.m{background:#FF7A1A;color:#000}.e{border:1px dashed #9A9A9A;color:#CFCFCF}.x{border:1px solid #6FA8FF;color:#9CC3FF}
.wrap{overflow-x:auto}
table{border-collapse:collapse;width:100%;margin:6px 0 4px;font-size:14px}
th,td{border-bottom:1px solid #262626;padding:6px 8px;text-align:left;vertical-align:top}
th{color:#FF7A1A;font-weight:600;background:#0D0D0D}
td.n{font-variant-numeric:tabular-nums;white-space:nowrap}
.box{border:1px solid #262626;border-radius:8px;padding:12px 14px;margin:10px 0;background:#0A0A0A}
.box.e{border-style:dashed}
.rule{border:1px solid #FF7A1A;border-radius:8px;padding:12px 14px;margin:18px 0}
";

    public static string ToHtml(string title, IReadOnlyList<MeasureSessionInfo> sessions, MeasureHardware? hardware,
                                DateTime exported, string appVersion)
    {
        var h = new StringBuilder();
        h.Append("<!doctype html><html lang=\"ko\"><head><meta charset=\"utf-8\">")
         .Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">")
         .Append("<title>").Append(Esc(title)).Append("</title><style>").Append(Css).Append("</style></head><body><main>");
        h.Append("<h1><b>SystemBoost</b> ").Append(Esc(title)).Append("</h1>");
        h.Append("<p class=\"muted\">만든 시각 ").Append(Esc(exported.ToString("yyyy-MM-dd HH:mm", Inv))).Append(" · SystemBoost ")
         .Append(Esc(appVersion)).Append(" · 측정 ").Append(sessions.Count.ToString(Inv)).Append("개</p>");
        h.Append("<div class=\"box\"><span class=\"tag m\">실측</span> 이 PC에서 SystemBoost가 잰 값 &nbsp; ")
         .Append("<span class=\"tag e\">추정</span> 적힌 식으로 계산한 값 (잰 값이 아님) &nbsp; ")
         .Append("<span class=\"tag x\">외부 측정</span> 다른 장비로 재서 직접 적은 값</div>");

        var hw = hardware ?? sessions.Select(s => s.Hardware).FirstOrDefault(x => x != null);
        h.Append("<h2>하드웨어</h2>");
        if (hw == null) h.Append("<p class=\"muted\">하드웨어 정보가 없어요.</p>");
        else
        {
            h.Append("<div class=\"wrap\"><table>");
            foreach (var (label, value) in hw.Lines()) h.Append("<tr><th>").Append(Esc(label)).Append("</th><td>").Append(Esc(value)).Append("</td></tr>");
            h.Append("</table></div>");
        }

        if (sessions.Count > 1) Comparison(h, sessions);
        foreach (var s in sessions) Session(h, s);

        h.Append("<h2>읽는 법과 한계</h2><div class=\"box\"><p>").Append(Esc(MeasureReport.Limits)).Append("</p><p>")
         .Append(Esc("1% low는 가장 느린 1% 프레임 간격의 평균을 fps로 바꾼 값이에요. 0.1% low는 프레임이 1000장 넘게 잡혔을 때만 계산해요. " +
                     "반복 측정의 ±는 반복 사이의 표준편차(n−1)예요."))
         .Append("</p><p>").Append(Esc(StabilitySummary.HitchRule)).Append("</p></div>");
        h.Append("<div class=\"rule\"><b>웹사이트·광고 규칙</b><br>").Append(Esc(
            "웹사이트나 홍보에는 '실측' 값만, 이 보고서의 조건(하드웨어, 해상도, 설정, 장면)과 함께 쓸 수 있어요. " +
            "'추정' 값을 잰 값처럼 쓰거나, 다른 PC·다른 게임에서도 같다고 쓰면 안 돼요.")).Append("</div>");
        h.Append("</main></body></html>");
        return h.ToString();
    }

    private static string F(double? v, string f = "0.0") => v is double d && double.IsFinite(d) ? d.ToString(f, Inv) : MeasureReport.None;

    private static string WithSpread(double? pooled, Spread? spread, string f = "0.0")
    {
        if (spread is { N: > 1, Sd: double sd }) return $"{spread.Mean.ToString(f, Inv)} ± {sd.ToString(f, Inv)}";
        return F(pooled, f);
    }

    private static void Comparison(StringBuilder h, IReadOnlyList<MeasureSessionInfo> sessions)
    {
        h.Append("<h2>비교 <span class=\"tag m\">실측</span></h2>")
         .Append("<p class=\"muted\">반복한 측정은 평균 ± 표준편차예요. 같은 조건끼리만 비교하세요.</p><div class=\"wrap\"><table><tr>")
         .Append("<th>측정</th><th>조건</th><th>단계</th><th>원본 fps</th><th>화면 fps</th><th>원본 1% low</th><th>원본 0.1% low</th>")
         .Append("<th>엔진 GPU ms</th><th>GPU %</th><th>CPU %</th><th>VRAM MB</th><th>GPU °C</th><th>GPU W</th>")
         .Append("<th>추정 지연 ms <span class=\"tag e\">추정</span></th></tr>");
        foreach (var s in sessions)
        {
            string cond = $"{MeasureConditions.Resolution(s.WindowWidth, s.WindowHeight)} · {MeasurePreset.Korean(s.Preset)} · {MeasureConditions.SceneKorean(s.Scene)}";
            void Row(PhaseSummary? p, List<PhaseSummary> runs, string phase)
            {
                if (p == null) return;
                var rows = runs.Count > 1 ? MeasureRepeat.Rows(runs).ToDictionary(r => r.Key, r => r.Spread) : new Dictionary<string, Spread?>();
                Spread? Sp(string k) => rows.TryGetValue(k, out var v) ? v : null;
                bool fg = p.Phase == MeasurePhase.FrameGen;
                h.Append("<tr><td>").Append(Esc($"{s.Created:yyyy-MM-dd HH:mm}")).Append("<br><span class=\"muted\">").Append(Esc(s.WindowTitle)).Append("</span></td>")
                 .Append("<td>").Append(Esc(cond)).Append("</td><td>").Append(Esc(phase)).Append("</td>")
                 .Append("<td class=\"n\">").Append(Esc(WithSpread(p.SrcFps, Sp("src_fps")))).Append("</td>")
                 .Append("<td class=\"n\">").Append(Esc(fg ? WithSpread(p.ShownOutFps, Sp("out_fps")) : F(p.SrcFps))).Append("</td>")
                 .Append("<td class=\"n\">").Append(Esc(WithSpread(p.Source.Low1Fps, Sp("src_low1")))).Append("</td>")
                 .Append("<td class=\"n\">").Append(Esc(WithSpread(p.Source.Low01Fps, Sp("src_low01")))).Append("</td>")
                 .Append("<td class=\"n\">").Append(Esc(fg ? WithSpread(p.ProcessMs, Sp("engine_ms"), "0.00") : MeasureReport.None)).Append("</td>")
                 .Append("<td class=\"n\">").Append(Esc(F(p.GpuPercent, "0"))).Append("</td>")
                 .Append("<td class=\"n\">").Append(Esc(F(p.System?.CpuAvg, "0"))).Append("</td>")
                 .Append("<td class=\"n\">").Append(Esc(F(p.System?.VramAvgMB, "0"))).Append("</td>")
                 .Append("<td class=\"n\">").Append(Esc(F(p.System?.GpuTempAvgC, "0"))).Append("</td>")
                 .Append("<td class=\"n\">").Append(Esc(F(p.System?.GpuPowerAvgW, "0"))).Append("</td>")
                 .Append("<td class=\"n\">").Append(Esc(fg ? F(p.EstAddedLatencyMs) : MeasureReport.None)).Append("</td></tr>");
            }
            Row(s.Baseline, s.BaselineRuns, "기준 (생성 없이)");
            Row(s.FrameGen, s.FrameGenRuns, "프레임 생성" + (s.FrameGenLabel.Length > 0 ? " " + s.FrameGenLabel : ""));
        }
        h.Append("</table></div>");
    }

    private static void Table(StringBuilder h, IEnumerable<MeasureRow> rows)
    {
        h.Append("<div class=\"wrap\"><table><tr><th></th><th>기준 (생성 없이)</th><th>프레임 생성</th></tr>");
        foreach (var r in rows)
            h.Append("<tr><td>").Append(Esc(r.Label)).Append("</td><td class=\"n\">").Append(Esc(r.Baseline))
             .Append("</td><td class=\"n\">").Append(Esc(r.FrameGen)).Append("</td></tr>");
        h.Append("</table></div>");
    }

    private static void Session(StringBuilder h, MeasureSessionInfo s)
    {
        h.Append("<h2>").Append(Esc($"{s.Created:yyyy-MM-dd HH:mm} · {s.WindowTitle}")).Append("</h2>");
        h.Append("<div class=\"wrap\"><table>");
        void Cond(string k, string v) => h.Append("<tr><th>").Append(Esc(k)).Append("</th><td>").Append(Esc(v)).Append("</td></tr>");
        Cond("장면", MeasureConditions.SceneKorean(s.Scene));
        Cond("해상도 (게임 창 크기)", MeasureConditions.Resolution(s.WindowWidth, s.WindowHeight));
        Cond("그래픽 설정 (직접 고름)", MeasurePreset.Korean(s.Preset));
        Cond("반복", $"단계마다 {Math.Max(1, s.Repetitions)}번");
        if (s.Settings != null) Cond("프레임 생성 설정", s.Settings.Korean() + (s.FrameGenLabel.Length > 0 ? $" ({s.FrameGenLabel})" : ""));
        if (s.CaptureApi.Length > 0) Cond("캡처", s.CaptureApi == "dxgi" ? "화면 캡처(DXGI)" : "창 캡처(WGC)");
        if (s.GenGpuName.Length > 0) Cond("생성 GPU", s.GenGpuName);
        if (s.RefreshHz > 0) Cond("모니터 주사율", Math.Round(s.RefreshHz).ToString("0", Inv) + "Hz");
        if (s.ProtectedConsent.Length > 0) Cond("보호 게임 동의", "동의하고 사용 · " + s.ProtectedConsent);
        Cond("기록 ID", s.Id);
        h.Append("</table></div>");

        h.Append("<h3><span class=\"tag m\">실측</span> 결과</h3>");
        if (MeasureReport.Verdict(s) is { } verdict) h.Append("<p>").Append(Esc(verdict)).Append("</p>");
        Table(h, MeasureReport.Rows(s).Where(r => !r.Label.Contains("(추정)")));

        if (s.BaselineRuns.Count > 1 || s.FrameGenRuns.Count > 1)
        {
            h.Append("<h3><span class=\"tag m\">실측</span> 반복 측정 (평균 ± 표준편차, 최소–최대)</h3>");
            var b = MeasureRepeat.Rows(s.BaselineRuns).ToDictionary(r => r.Key);
            var f = MeasureRepeat.Rows(s.FrameGenRuns);
            Table(h, f.Select(r => new MeasureRow(r.Label + $" ({r.Unit})",
                b.TryGetValue(r.Key, out var br) && br.Spread != null ? br.Spread.Format() : MeasureReport.None,
                r.Spread?.Format() ?? MeasureReport.None)));
        }

        h.Append("<h3><span class=\"tag m\">실측</span> 시스템</h3>");
        Table(h, MeasureDetail.SystemRows(s));

        if (s.Baseline?.Stability != null || s.FrameGen?.Stability != null)
        {
            h.Append("<h3><span class=\"tag m\">실측</span> 안정성 (게임 원본 프레임)</h3>");
            Table(h, MeasureDetail.StabilityRows(s));
        }

        h.Append("<h3><span class=\"tag e\">추정</span> 추가 지연</h3><div class=\"box e\"><p>")
         .Append(Esc(s.FrameGen?.EstAddedLatencyMs is double est ? $"추정 추가 지연 {est.ToString("0.0", Inv)} ms" : "프레임 생성 프레임이 화면에 나간 시간이 없어서 계산하지 않았어요."))
         .Append("</p><p class=\"muted\">").Append(Esc(MeasureReport.LatencyHow)).Append("</p></div>");

        h.Append("<h3><span class=\"tag x\">외부 측정</span> 입력 지연</h3><div class=\"box\"><p>")
         .Append(Esc(s.ExternalLatencyMs is double ext ? $"{ext.ToString("0.0", Inv)} ms" + (s.ExternalLatencyNote.Length > 0 ? $" — {s.ExternalLatencyNote}" : "") : "적은 값이 없어요."))
         .Append("</p><p class=\"muted\">").Append(Esc(MeasureDetail.ExternalHow)).Append("</p></div>");
    }

    // ------------------------------------------------------------ files
    /// Writes <baseName>.json, .csv (with a BOM) and .html into dir. Returns the three paths.
    public static (string Json, string Csv, string Html) WriteAll(string dir, string baseName, string title,
        IReadOnlyList<MeasureSessionInfo> sessions, MeasureHardware? hardware, DateTime exported, string appVersion)
    {
        // Windows' list of invalid characters, plus both separators on every system (Linux allows "\\" in a name).
        if (string.IsNullOrWhiteSpace(baseName) || baseName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            baseName.IndexOfAny(new[] { '\\', '/', ':' }) >= 0 || baseName.Contains(".."))
            throw new ArgumentException("bad file name");
        Directory.CreateDirectory(dir);
        var json = Path.Combine(dir, baseName + ".json");
        var csv = Path.Combine(dir, baseName + ".csv");
        var html = Path.Combine(dir, baseName + ".html");
        File.WriteAllText(json, ToJson(sessions, hardware, exported, appVersion), new UTF8Encoding(false));
        File.WriteAllText(csv, ToCsv(sessions), CsvEncoding);
        File.WriteAllText(html, ToHtml(title, sessions, hardware, exported, appVersion), new UTF8Encoding(false));
        return (json, csv, html);
    }
}
