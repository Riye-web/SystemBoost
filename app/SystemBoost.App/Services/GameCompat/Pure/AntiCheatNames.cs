// The anti-cheat program names, from the one place that lists them: the antiCheats[].processes of the compatibility
// list (Assets/game-compat.json). Protection mode detects them (CompatDetector), and ResourceManagers.AntiCheat
// (never lowered, never closed, autostart never turned off) is this set too, so the two cannot drift apart.
// The names are read leniently here: a list that fails CompatDb's checks still names the programs the boost must
// leave alone, so a mistake elsewhere in the file never lets the boost touch an anti-cheat.
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace SystemBoost.App.Services.GameCompat;

public static class AntiCheatNames
{
    /// Names as Windows lists processes (Process.ProcessName): "BEService" for BEService.exe; a program with its own
    /// extension keeps it ("GameMon.des") and is also listed without it ("GameMon"), the way a Run entry or a file
    /// name without its extension shows it.
    public static HashSet<string> Normalize(IEnumerable<string> programs)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in programs)
        {
            var n = (raw ?? "").Trim();
            if (n.Length == 0) continue;
            if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) { set.Add(n[..^4]); continue; }
            set.Add(n);
            int dot = n.LastIndexOf('.');
            if (dot > 0) set.Add(n[..dot]);
        }
        return set;
    }

    public static HashSet<string> Of(IEnumerable<AntiCheatInfo> antiCheats)
    {
        var programs = new List<string>();
        foreach (var a in antiCheats) programs.AddRange(a.Processes);
        return Normalize(programs);
    }

    /// Every antiCheats[].processes entry of a list's text, whether or not the rest of the list passes its checks.
    /// Empty only when the text is not JSON or has no such entries.
    public static HashSet<string> FromJson(string? json)
    {
        var programs = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(json ?? "", new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("antiCheats", out var acs) && acs.ValueKind == JsonValueKind.Array)
                foreach (var ac in acs.EnumerateArray())
                    if (ac.ValueKind == JsonValueKind.Object && ac.TryGetProperty("processes", out var ps) && ps.ValueKind == JsonValueKind.Array)
                        foreach (var p in ps.EnumerateArray())
                            if (p.ValueKind == JsonValueKind.String) programs.Add(p.GetString()!);
        }
        catch (JsonException) { }
        return Normalize(programs);
    }
}
