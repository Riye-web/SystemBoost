// One stdout line of sb_framegen, read without the app (tools/bench-scene/runner reads the engine this way; the app
// keeps its own reader in FrameGenEngine). Only what the measurement uses. Pure.
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace SystemBoost.App.Services.Measure;

public sealed record EngineStats(double SrcFps, double OutFps, double GenMs, double AnalyzeMs, double TransferMs,
                                 double AddedLatencyMs, long Late, long Skipped, double MeasuredSec, string State,
                                 double[] SrcMs, double[] OutMs);

public sealed record EngineReady(string Capture, string GenGpu, string DisplayGpu, double RefreshHz);

public static class EngineLine
{
    /// "stats", "ready", "error", "warning", "alive", "exit", ... or "" when the line is not a JSON object with a type.
    public static string TypeOf(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || line[0] != '{') return "";
        try
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("type", out var t) &&
                   t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";
        }
        catch (JsonException) { return ""; }
    }

    public static EngineStats? Stats(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || Str(r, "type") != "stats") return null;
            return new EngineStats(Num(r, "srcFps"), Num(r, "outFps"), Num(r, "genMs"), Num(r, "analyzeMs"),
                                   Num(r, "transferMs"), Num(r, "addedLatencyMs"), (long)Num(r, "late"), (long)Num(r, "skipped"),
                                   Num(r, "measuredSec"), Str(r, "state"), Arr(r, "srcMs"), Arr(r, "outMs"));
        }
        catch (JsonException) { return null; }
    }

    public static EngineReady? Ready(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || Str(r, "type") != "ready") return null;
            return new EngineReady(Str(r, "capture"), Str(r, "genGpu"), Str(r, "displayGpu"), Num(r, "refreshHz"));
        }
        catch (JsonException) { return null; }
    }

    /// The msg of an "error" or "warning" line, else null.
    public static string? Message(string line, out bool error)
    {
        error = false;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            var type = r.ValueKind == JsonValueKind.Object ? Str(r, "type") : "";
            if (type != "error" && type != "warning") return null;
            error = type == "error";
            return Str(r, "msg");
        }
        catch (JsonException) { return null; }
    }

    private static string Str(JsonElement r, string k) =>
        r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static double Num(JsonElement r, string k) =>
        r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : 0;

    private static double[] Arr(JsonElement r, string k)
    {
        if (!r.TryGetProperty(k, out var v) || v.ValueKind != JsonValueKind.Array) return Array.Empty<double>();
        var list = new List<double>(v.GetArrayLength());
        foreach (var e in v.EnumerateArray())
            if (e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out var d)) list.Add(d);
        return list.ToArray();
    }
}
