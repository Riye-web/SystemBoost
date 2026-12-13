// 실제 게임 측정: one session on disk. A folder per session under <DataDir>\measurements:
//   samples.csv     one row per second (both phases)
//   frametimes.csv  every frame gap the engine listed (phase, run, kind, ms)
//   summary.json    what the page lists: the game window's title, the settings, the GPU, the phase summaries
// Everything stays on this PC; nothing here sends anything anywhere.
// Pure: no Avalonia, no Windows calls (app/SystemBoost.Measure.Tests links this folder).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace SystemBoost.App.Services.Measure;

/// The frame generation settings a session ran with (the 프레임 생성 page's, at the time).
public sealed record MeasureSettings(string Mode, int MaxMul, string Quality, bool Upscale, string Capture,
                                     int TargetFps, string GenGpu)
{
    public string Korean()
    {
        string mode = Mode switch { "auto" => $"자동(최대 {MaxMul}배)", "off" => "끔", _ => Mode.TrimStart('x') + "배" };
        string quality = Quality switch { "low" => "저사양", "performance" => "성능", "quality" => "품질", _ => "균형" };
        var parts = new List<string> { mode, quality, Capture == "dxgi" ? "화면 캡처(DXGI)" : "창 캡처(WGC)" };
        if (TargetFps > 0) parts.Add($"출력 {TargetFps}fps");
        if (Upscale) parts.Add("업스케일");
        if (GenGpu != "same") parts.Add("생성 GPU 따로");
        return string.Join(" · ", parts);
    }
}

public sealed class MeasureSessionInfo
{
    public const int CurrentVersion = 2;
    public int Version { get; set; } = CurrentVersion;   // 2: conditions, repetitions, system readings, hardware
    public string Id { get; set; } = "";              // folder name
    public DateTime Created { get; set; }
    public string WindowTitle { get; set; } = "";
    public int WindowWidth { get; set; }
    public int WindowHeight { get; set; }
    public MeasureSettings? Settings { get; set; }
    public string GenGpuName { get; set; } = "";
    public string DisplayGpuName { get; set; } = "";
    public string CaptureApi { get; set; } = "";
    public double RefreshHz { get; set; }
    public string AppVersion { get; set; } = "";
    /// All repetitions of a phase pooled (every second and every frame gap of every run).
    public PhaseSummary? Baseline { get; set; }
    public PhaseSummary? FrameGen { get; set; }

    // ---- version 2
    /// The game's graphics preset as the owner chose it on the page (MeasurePreset); "" when not chosen.
    public string Preset { get; set; } = "";
    /// "game" or "bench" (the SystemBoost test scene), from the window title.
    public string Scene { get; set; } = MeasureConditions.SceneGame;
    /// Repetitions asked for per phase.
    public int Repetitions { get; set; } = 1;
    /// One summary per repetition, in order: the spread between them is what MeasureRepeat shows.
    public List<PhaseSummary> BaselineRuns { get; set; } = new();
    public List<PhaseSummary> FrameGenRuns { get; set; } = new();
    public MeasureHardware? Hardware { get; set; }
    /// 외부 측정: an input-to-photon latency the owner measured with other equipment (a high-speed camera, a
    /// click-to-photon sensor) and typed in. Not measured by SystemBoost; shown apart from both 실측 and 추정.
    public double? ExternalLatencyMs { get; set; }
    public string ExternalLatencyNote { get; set; } = "";
    /// Where the session came from: "app" (this page) or "matrix" (tools/bench-scene/run_matrix.ps1).
    public string Source { get; set; } = "app";
    /// The matrix's label for the frame generation run (x2, x3, x4); "" on the page (Settings says it).
    public string FrameGenLabel { get; set; } = "";
    /// A protected game measured with the user's consent (GameCompat.CompatConsent): the game and when it was agreed to,
    /// e.g. "ELDEN RING · 2026-12-13 동의 · 앱 0.9.2 · 목록 5판"; "" for an ordinary run.
    public string ProtectedConsent { get; set; } = "";

    public string ResolutionText => MeasureConditions.Resolution(WindowWidth, WindowHeight);
}

/// One frame gap. Kind: "source" (the game's frames as captured) or "output" (frames SystemBoost handed to the screen).
public readonly record struct MeasureGap(string Phase, int Run, string Kind, double Ms);

public static class MeasureFiles
{
    public const string Folder = "measurements";
    public const string Samples = "samples.csv", FrameTimes = "frametimes.csv", Summary = "summary.json";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string NewId(DateTime when) => when.ToString("yyyyMMdd-HHmmss", Inv);

    /// A field for a CSV line: quoted when it holds a comma, a quote or a line break; quotes doubled.
    public static string CsvField(string s)
    {
        if (s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0) return s;
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }

    private static string Opt(double? v, string format) => v is double d ? N(d, format) : "";
    private static string N(double v, string format = "0.###") => double.IsFinite(v) ? v.ToString(format, Inv) : "";

    public const string SamplesHeader =
        "phase,at_sec,seconds,state,source_fps,output_fps,gen_ms,analyze_ms,transfer_ms,process_ms," +
        "engine_added_latency_ms,late_total,skipped_total,gpu_percent,source_gaps,output_gaps," +
        "run,cpu_percent,ram_used_mb,vram_used_mb,vram_budget_mb,engine_vram_mb,gpu_temp_c,gpu_power_w";

    public static void WriteSamples(TextWriter w, IEnumerable<MeasureSample> samples)
    {
        w.Write(SamplesHeader + "\n");
        foreach (var s in samples)
        {
            w.Write(string.Join(",", CsvField(s.Phase), N(s.AtSec), N(s.Seconds), CsvField(s.State), N(s.SrcFps, "0.##"),
                N(s.OutFps, "0.##"), N(s.GenMs), N(s.AnalyzeMs), N(s.TransferMs), N(s.ProcessMs), N(s.EngineAddedLatencyMs),
                s.Late.ToString(Inv), s.Skipped.ToString(Inv), N(s.GpuPercent, "0.#"),
                s.SrcGaps.ToString(Inv), s.OutGaps.ToString(Inv), s.Run.ToString(Inv),
                Opt(s.System?.CpuPercent, "0.#"), Opt(s.System?.RamUsedMB, "0"), Opt(s.System?.VramUsedMB, "0"),
                Opt(s.System?.VramBudgetMB, "0"), Opt(s.System?.EngineVramMB, "0"), Opt(s.System?.GpuTempC, "0"),
                Opt(s.System?.GpuPowerW, "0.#")));
            w.Write("\n");
        }
    }

    /// kind: "source" (the game's frames as captured) or "output" (frames SystemBoost handed to the screen).
    public static void WriteFrameTimes(TextWriter w, IEnumerable<MeasureGap> gaps)
    {
        w.Write("phase,run,kind,frame_ms\n");
        foreach (var g in gaps) w.Write($"{CsvField(g.Phase)},{g.Run.ToString(Inv)},{CsvField(g.Kind)},{N(g.Ms)}\n");
    }

    /// Writes summary.json again (the external latency typed in later). The CSV files stay as they are.
    public static void SaveSummary(string root, MeasureSessionInfo info)
    {
        var dir = SessionDir(root, info);
        if (!Directory.Exists(dir)) throw new IOException("no session folder");
        var tmp = Path.Combine(dir, Summary + ".tmp");
        File.WriteAllText(tmp, SummaryJson(info), new UTF8Encoding(false));
        File.Move(tmp, Path.Combine(dir, Summary), true);
    }

    private static string SessionDir(string root, MeasureSessionInfo info)
    {
        if (string.IsNullOrEmpty(info.Id) || info.Id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || info.Id.Contains(".."))
            throw new ArgumentException("bad session id");
        return Path.Combine(root, info.Id);
    }

    public static string SummaryJson(MeasureSessionInfo info) => JsonSerializer.Serialize(info, Json);

    public static MeasureSessionInfo? ParseSummary(string json)
    {
        try { return JsonSerializer.Deserialize<MeasureSessionInfo>(json, Json); }
        catch (JsonException) { return null; }
    }

    /// Writes the three files into root\<info.Id> (created). UTF-8 with a BOM for the CSV files, so Excel reads
    /// the Korean window titles right. Returns the folder.
    public static string Save(string root, MeasureSessionInfo info, IReadOnlyList<MeasureSample> samples,
                              IEnumerable<MeasureGap> gaps)
    {
        var dir = SessionDir(root, info);
        Directory.CreateDirectory(dir);
        var bom = new UTF8Encoding(true);
        using (var w = new StreamWriter(Path.Combine(dir, Samples), false, bom)) WriteSamples(w, samples);
        using (var w = new StreamWriter(Path.Combine(dir, FrameTimes), false, bom)) WriteFrameTimes(w, gaps);
        var tmp = Path.Combine(dir, Summary + ".tmp");
        File.WriteAllText(tmp, SummaryJson(info), new UTF8Encoding(false));
        File.Move(tmp, Path.Combine(dir, Summary), true);
        return dir;
    }

    /// Every session under root with a readable summary.json, newest first. Unreadable ones are left out.
    public static List<MeasureSessionInfo> LoadAll(string root)
    {
        var list = new List<MeasureSessionInfo>();
        if (!Directory.Exists(root)) return list;
        foreach (var dir in Directory.GetDirectories(root))
        {
            try
            {
                var file = Path.Combine(dir, Summary);
                if (!File.Exists(file)) continue;
                if (ParseSummary(File.ReadAllText(file)) is { } info)
                {
                    info.Id = Path.GetFileName(dir);
                    list.Add(info);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return list.OrderByDescending(i => i.Created).ToList();
    }
}
