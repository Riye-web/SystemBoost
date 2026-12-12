// Reads the engine's lines from stdin with the app's own parsers and checks what the app would show.
//   sbfe2_tests.exe --samples | dotnet run --project native/sbfe2/tests/app-parser
// With --live the lines come from a real run (sb_framegen.exe) and only have to be readable.
using System;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using SystemBoost.App.Services;
using SystemBoost.App.Services.PcCheck;

static class Program
{
    static int _pass, _fail;
    static void Check(bool ok, string what) { if (ok) _pass++; else { _fail++; Console.WriteLine("FAIL " + what); } }

    static readonly BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Static;
    static readonly MethodInfo ParseStats = typeof(FrameGenEngine).GetMethod("ParseStats", Private)!;
    static readonly MethodInfo FitText = typeof(FrameGenEngine).GetMethod("FitText", Private)!;
    static readonly string Alive = (string)typeof(FrameGenEngine).GetField("AliveLine", Private)!.GetRawConstantValue()!;

    static int Main(string[] args)
    {
        Console.InputEncoding = new System.Text.UTF8Encoding(false);
        bool live = args.Contains("--live");
        int stats = 0, alive = 0, fit = 0, bench = 0, load = 0, done = 0, warnings = 0, errors = 0, ready = 0;
        while (Console.ReadLine() is { } line)
        {
            line = line.TrimStart('﻿');
            if (line.Length == 0) continue;
            if (line == Alive) { alive++; continue; }
            JsonElement r;
            try { r = JsonDocument.Parse(line).RootElement; }
            catch (JsonException) { Check(false, "not JSON: " + line); continue; }
            switch (r.GetProperty("type").GetString())
            {
                case "stats":
                    stats++;
                    var s = (FrameGenStats)ParseStats.Invoke(null, new object[] { r })!;
                    Check(!s.Idle && !s.Trial, "never resting, never a trial");
                    Check(s.State is "shown" or "off" or "upscale", "state " + s.State);
                    if (live) break;
                    Check(Math.Abs(s.SrcFps - 60.0) < 0.1 && Math.Abs(s.OutFps - 119.9) < 0.01, "rates");
                    Check(s.Mode == 2 && Math.Abs(s.Multiplier - 2.0) < 0.01 && s.Divider == 1, "multiplier");
                    Check(s.RefreshHz == 144 && s.GenMs == 0.21 && s.AnalyzeMs == 1.75 && s.AddedLatencyMs == 12.3, "times");
                    Check(s.SrcFrames == 600 && s.OutFrames == 1200 && s.Late == 3 && s.Skipped == 0, "counts");
                    Check(s.ActiveSec == 10.25 && s.MeasuredSec == 0.5, "seconds");
                    Check(s.SrcGapsMs is { Length: 2 } && s.OutGapsMs is { Length: 3 } && s.OutGapsMs[1] == 8.4, "frame gaps");
                    break;
                case "fit":
                    fit++;
                    // "stopped" makes the app lower the game's rate and switch generation on again by itself
                    Check(!r.TryGetProperty("stopped", out _), "no stop event");
                    Check(((string)FitText.Invoke(null, new object[] { r })!).Length > 0, "fit text");
                    break;
                case "warning": warnings++; Check(r.GetProperty("msg").GetString()!.Length > 0, "warning text"); break;
                case "error": errors++; Check(FgBenchProtocol.Parse(line).Message.Length > 0, "error text"); break;
                case "ready":
                    ready++;
                    Check(r.GetProperty("capture").ValueKind == JsonValueKind.String && r.GetProperty("genGpu").ValueKind == JsonValueKind.String &&
                          r.GetProperty("refreshHz").GetDouble() > 0, "ready fields");
                    break;
                case "bench":
                    bench++;
                    var b = FgBenchProtocol.Parse(line);
                    Check(b.Type == BenchLineType.Bench && b.Result != null, "bench line");
                    break;
                case "bench_load": load++; Check(FgBenchProtocol.Parse(line).Type == BenchLineType.BenchLoad, "load line"); break;
                case "bench_done": done++; Check(FgBenchProtocol.Parse(line).Type == BenchLineType.Done, "done line"); break;
                case "exit": case "gpus": case "windows": break;
                default: Check(false, "unknown line: " + line); break;
            }
        }
        if (!live) Check(stats == 1 && alive == 1 && fit == 1 && warnings == 1 && errors == 2 && bench == 1 && load == 1 && done == 1, "all samples read");
        Console.WriteLine($"stats {stats}, alive {alive}, ready {ready}, fit {fit}, warnings {warnings}, errors {errors}, bench {bench}, load {load}; {_pass} checks passed, {_fail} failed");
        return _fail == 0 ? 0 : 1;
    }
}
