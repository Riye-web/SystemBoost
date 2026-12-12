// The measurement matrix's plan: which cells, in which order, and how long it takes. Pure (app/SystemBoost.Measure.Tests
// links this file), so the plan and the time estimate are tested without a screen.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SystemBoost.BenchRunner;

public sealed record MatrixCell(int Width, int Height, int Fps)
{
    public string Id => $"{Width}x{Height}-{Fps}fps";
}

public sealed record MatrixOptions
{
    public List<(int W, int H)> Resolutions { get; init; } = new() { (1920, 1080), (2560, 1440), (3840, 2160) };
    public List<int> Fps { get; init; } = new() { 30, 45, 60 };
    public List<string> Modes { get; init; } = new() { "off", "x2", "x3", "x4" };
    public int Seconds { get; init; } = 20;
    public int Reps { get; init; } = 3;
    public string Load { get; init; } = "medium";
    public string Capture { get; init; } = "wgc";
    public string Quality { get; init; } = "balanced";
    public int WarmupSeconds { get; init; } = 3;
    public bool AllowOversize { get; init; }
    public bool DryRun { get; init; }
    /// Tests only: skip the visible-desktop check, to see on a hidden desktop that a capture failure stops cleanly.
    public bool NoDesktopCheck { get; init; }
    public string Scene { get; init; } = "";
    public string Engine { get; init; } = "";
    public string Out { get; init; } = "";
}

public static class MatrixPlan
{
    // Seconds per run besides the measured ones, from the engine's own behaviour: starting (device, capture) and
    // stopping, plus the seconds frame generation first reads the game alone (they do not count).
    public const double EngineStartSec = 2.5, EngineStopSec = 1.5, AloneSec = 3, SceneStartSec = 2, SceneStopSec = 1;
    public static readonly string[] KnownModes = { "off", "x2", "x3", "x4", "x6", "x8", "auto" };

    public static string Usage => string.Join("\n", new[]
    {
        "sb_bench_runner [options]",
        "  --scene PATH       sb_bench_scene.exe",
        "  --engine PATH      sb_framegen.exe (its shaders folder next to it)",
        "  --out DIR          results folder (created)",
        "  --res LIST         1080p,1440p,4k or WxH (default 1080p,1440p,4k)",
        "  --fps LIST         default 30,45,60",
        "  --modes LIST       off = baseline; x2,x3,x4,... frame generation (default off,x2,x3,x4)",
        "  --seconds N        measured seconds per run (default 20, 5-3600)",
        "  --reps N           repetitions (default 3, 1-10)",
        "  --load L           scene GPU load light|medium|heavy (default medium)",
        "  --capture wgc|dxgi (default wgc)",
        "  --allow-oversize   also run resolutions larger than the screen",
        "  --dry-run          print the plan and the checks; start nothing",
    });

    public static (MatrixOptions? Options, string? Error) Parse(IReadOnlyList<string> args)
    {
        var o = new MatrixOptions();
        for (int i = 0; i < args.Count; i++)
        {
            string k = args[i];
            if (k == "--dry-run") { o = o with { DryRun = true }; continue; }
            if (k == "--allow-oversize") { o = o with { AllowOversize = true }; continue; }
            if (k == "--no-desktop-check") { o = o with { NoDesktopCheck = true }; continue; }
            if (i + 1 >= args.Count) return (null, "missing value for " + k);
            string v = args[++i];
            switch (k)
            {
                case "--scene": o = o with { Scene = v }; break;
                case "--engine": o = o with { Engine = v }; break;
                case "--out": o = o with { Out = v }; break;
                case "--res":
                {
                    var list = new List<(int, int)>();
                    foreach (var part in Split(v))
                    {
                        if (!ParseRes(part, out var w, out var h)) return (null, "bad resolution " + part);
                        list.Add((w, h));
                    }
                    o = o with { Resolutions = list };
                    break;
                }
                case "--fps":
                {
                    var list = new List<int>();
                    foreach (var part in Split(v))
                    {
                        if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var f) || f < 10 || f > 360)
                            return (null, "bad fps " + part);
                        list.Add(f);
                    }
                    o = o with { Fps = list };
                    break;
                }
                case "--modes":
                {
                    var list = Split(v).Select(m => m.ToLowerInvariant()).ToList();
                    if (list.Any(m => !KnownModes.Contains(m))) return (null, "bad mode in " + v);
                    o = o with { Modes = list };
                    break;
                }
                case "--seconds":
                    if (!int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var s) || s < 5 || s > 3600) return (null, "bad seconds");
                    o = o with { Seconds = s };
                    break;
                case "--reps":
                    if (!int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var r) || r < 1 || r > 10) return (null, "bad reps");
                    o = o with { Reps = r };
                    break;
                case "--load":
                    if (v is not ("light" or "medium" or "heavy")) return (null, "bad load");
                    o = o with { Load = v };
                    break;
                case "--capture":
                    if (v is not ("wgc" or "dxgi")) return (null, "bad capture");
                    o = o with { Capture = v };
                    break;
                default: return (null, "unknown option " + k);
            }
        }
        if (o.Resolutions.Count == 0 || o.Fps.Count == 0 || o.Modes.Count == 0) return (null, "empty list");
        return (o, null);
    }

    private static IEnumerable<string> Split(string v) =>
        v.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static bool ParseRes(string s, out int w, out int h)
    {
        (w, h) = s.ToLowerInvariant() switch
        {
            "1080p" or "fhd" => (1920, 1080),
            "1440p" or "qhd" => (2560, 1440),
            "4k" or "2160p" or "uhd" => (3840, 2160),
            _ => (0, 0),
        };
        if (w > 0) return true;
        var p = s.ToLowerInvariant().Split('x');
        return p.Length == 2 && int.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out w) &&
               int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out h) && w >= 320 && h >= 240 && w <= 7680 && h <= 4320;
    }

    /// Cells in order: resolution, then fps. A cell larger than the screen is skipped unless allowed (a window bigger
    /// than the screen is partly off screen and is not what a player sees).
    public static (List<MatrixCell> Run, List<MatrixCell> Skipped) Cells(MatrixOptions o, int screenW, int screenH)
    {
        var run = new List<MatrixCell>();
        var skipped = new List<MatrixCell>();
        foreach (var (w, h) in o.Resolutions)
            foreach (var f in o.Fps)
            {
                var c = new MatrixCell(w, h, f);
                bool tooBig = screenW > 0 && screenH > 0 && (w > screenW || h > screenH);
                (tooBig && !o.AllowOversize ? skipped : run).Add(c);
            }
        return (run, skipped);
    }

    /// The order of runs in a cell: every repetition runs every mode, so slow drift (heat) spreads over all modes.
    public static List<(int Rep, string Mode)> RunOrder(MatrixOptions o)
    {
        var list = new List<(int, string)>();
        for (int r = 1; r <= o.Reps; r++) foreach (var m in o.Modes) list.Add((r, m));
        return list;
    }

    public static double RunSeconds(MatrixOptions o, string mode) =>
        EngineStartSec + o.Seconds + (mode == "off" ? 0 : AloneSec) + EngineStopSec;

    public static double CellSeconds(MatrixOptions o) =>
        SceneStartSec + o.WarmupSeconds + RunOrder(o).Sum(r => RunSeconds(o, r.Mode)) + SceneStopSec;

    public static double TotalSeconds(MatrixOptions o, int cells) => cells * CellSeconds(o);

    public static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Round(seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}시간 {t.Minutes}분" : $"{t.Minutes}분 {t.Seconds}초";
    }

    /// The scene's load as the preset of the session: chosen on the command line, not guessed.
    public static string PresetOfLoad(string load) => load switch { "light" => "low", "heavy" => "high", _ => "mid" };
}
