// The game compatibility list: Assets/game-compat.json shipped inside the app, or a newer signed copy from the server
// (CompatSync, CompatSignature). Read and checked here; a list that fails a check is not used at all (CompatDb.Empty).
//
// Format 2 (format 1, the first version's, is still read: every format-2 addition is optional there):
//   format          1 or 2. A reader refuses any other number.
//   revision        whole number, raised with every change. A later list replaces an earlier one only with a higher
//                   revision (IsNewer), so an old copy cannot come back (rollback).
//   updated         yyyy-MM-dd of this revision. Every "checked" date is on or before it.
//   minAppVersion   the oldest app that understands this file.
//   antiCheats[]    id, name, resident, processes, services, files, status, sources,
//                   scope (format 2: perGame | resident | unknown), scopeNote, scopeSources[]
//                   perGame needs a scopeNote saying what it rests on (official statement or our analysis).
//   launchers[]     id, name, exe[] (format 2, optional): windows that are launchers, not games
//   games[]         id, name, exe[] (*.exe), pathHints[], folders[] (install folder names, format 2), windowClasses[],
//                   antiCheat[] (ids above), protected, status, checked, validUntil (format 2, required there),
//                   sources[] {url (https), checked, official, note}, notes,
//                   features {<feature code>: status | {status, note}}
//   emergency[]     id, game ("*" or a game id), feature ("*" or a feature code), reason, from (format 2, optional):
//                   blocks that win over everything, even an official allowance
//   statuses        allowed | restricted | reviewing | unknown | notRecommended
//   feature codes   frameGeneration upscaling screenCapture overlay fpsMeasurement temperatureMonitoring cpuMonitoring
//                   gpuMonitoring windowsOptimization settingsRecommendation overclock
//                   (format 1 names dxgiCapture fpsOverlay gameBoost monitoring are read as screenCapture overlay
//                   windowsOptimization and all three monitoring features)
// Rules a list must keep: "allowed" (for the game or one feature) needs an official source; "restricted" needs one
// too. An entry stops counting as checked after validUntil: an allowance in it is then read as "정책 미확인".
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace SystemBoost.App.Services.GameCompat;

public sealed class CompatDb
{
    /// The newest format this reader understands; format 1 is still read.
    public const int Format = 2;
    public const int OldestFormat = 1;

    public int FileFormat { get; }
    public int Revision { get; }
    public string Updated { get; }
    public string MinAppVersion { get; }
    public IReadOnlyList<AntiCheatInfo> AntiCheats { get; }
    public IReadOnlyList<GameEntry> Games { get; }
    public IReadOnlyList<LauncherInfo> Launchers { get; }
    public IReadOnlyList<EmergencyBlock> Emergency { get; }
    /// Why the list was not used; empty for a good list.
    public string LoadError { get; }

    private CompatDb(int format, int revision, string updated, string minApp, IReadOnlyList<AntiCheatInfo> antiCheats,
                     IReadOnlyList<GameEntry> games, IReadOnlyList<LauncherInfo> launchers, IReadOnlyList<EmergencyBlock> emergency,
                     string loadError)
    {
        FileFormat = format; Revision = revision; Updated = updated; MinAppVersion = minApp; AntiCheats = antiCheats; Games = games;
        Launchers = launchers; Emergency = emergency; LoadError = loadError;
    }

    public static CompatDb Empty(string why) => new(0, 0, "", "", Array.Empty<AntiCheatInfo>(), Array.Empty<GameEntry>(),
                                                    Array.Empty<LauncherInfo>(), Array.Empty<EmergencyBlock>(), why);

    public AntiCheatInfo? AntiCheat(string id) => AntiCheats.FirstOrDefault(a => a.Id == id);
    public GameEntry? Game(string id) => Games.FirstOrDefault(g => g.Id == id);

    /// A list from elsewhere may replace this one only when it is good and has a higher revision.
    public static bool IsNewer(CompatDb candidate, CompatDb current) =>
        candidate.LoadError.Length == 0 && candidate.Revision > current.Revision;

    /// The entry for a game: the program name first, then a folder hint in its path, then its window class.
    /// (CompatDetector.Identify adds the install-folder layouts and launchers on top.)
    public GameEntry? Match(GameTarget t)
    {
        var exe = t.ExeName;
        if (!string.IsNullOrEmpty(exe))
        {
            var e = MatchExe(exe);
            if (e != null) return e;
        }
        if (!string.IsNullOrEmpty(t.ExePath))
        {
            var e = MatchPathHint(t.ExePath);
            if (e != null) return e;
        }
        if (!string.IsNullOrEmpty(t.WindowClass))
            return Games.FirstOrDefault(g => g.WindowClasses.Any(c => string.Equals(c, t.WindowClass, StringComparison.Ordinal)));
        return null;
    }

    public GameEntry? MatchExe(string exe) =>
        Games.FirstOrDefault(g => g.Exe.Any(x => string.Equals(x, exe, StringComparison.OrdinalIgnoreCase)));

    public GameEntry? MatchPathHint(string path)
    {
        path = path.Replace('/', '\\');
        return Games.FirstOrDefault(g => g.PathHints.Any(h => path.Contains(h, StringComparison.OrdinalIgnoreCase)));
    }

    public GameEntry? MatchFolder(string folderName) =>
        Games.FirstOrDefault(g => g.Folders.Any(f => string.Equals(f, folderName, StringComparison.OrdinalIgnoreCase)));

    /// Reads and checks a list. Errors lists every problem; the list is null when there is any.
    public static CompatDb? Parse(string json, out List<string> errors)
    {
        errors = new List<string>();
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, MaxDepth = 16 }); }
        catch (JsonException e) { errors.Add("not JSON: " + e.Message); return null; }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { errors.Add("root is not an object"); return null; }
            int format = Int(root, "format", errors);
            if (format < OldestFormat || format > Format) { errors.Add($"format {format} is not {OldestFormat}..{Format}"); return null; }
            bool v2 = format >= 2;
            int revision = Int(root, "revision", errors);
            if (revision <= 0) errors.Add("revision must be above 0");
            string updated = Str(root, "updated", errors);
            if (!IsDate(updated)) errors.Add("updated is not yyyy-MM-dd");
            string minApp = Str(root, "minAppVersion", errors);
            if (!AppVersion.TryParse(minApp, out _)) errors.Add("minAppVersion is not a version like 0.8.22");

            var acs = new List<AntiCheatInfo>();
            foreach (var a in Arr(root, "antiCheats", errors))
            {
                string id = Str(a, "id", errors);
                var sources = Sources(a, "sources", id, updated, errors);
                var status = Status(a, "status", id, errors);
                bool resident = Bool(a, "resident", errors);
                var info = new AntiCheatInfo(id, Str(a, "name", errors), resident, Strs(a, "processes", errors),
                                             Strs(a, "services", errors), Strs(a, "files", errors), status, sources);
                if (v2 && a.TryGetProperty("scope", out var sc))
                {
                    var scope = (sc.ValueKind == JsonValueKind.String ? sc.GetString() : null) switch
                    {
                        "perGame" => AntiCheatScope.PerGame,
                        "resident" => AntiCheatScope.Resident,
                        "unknown" => AntiCheatScope.Unknown,
                        var x => Bad(errors, $"{id}: scope '{x}' is not perGame, resident or unknown"),
                    };
                    if ((scope == AntiCheatScope.Resident) != resident) errors.Add($"{id}: scope and resident disagree");
                    string note = Opt(a, "scopeNote");
                    var scopeSources = a.TryGetProperty("scopeSources", out _) ? Sources(a, "scopeSources", id, updated, errors) : Array.Empty<PolicySource>();
                    if (scope == AntiCheatScope.PerGame && note.Trim().Length < 20)
                        errors.Add($"{id}: a perGame scope needs a scopeNote saying what it rests on");
                    info = info with { Scope = scope, ScopeNote = note, ScopeSources = scopeSources };
                }
                acs.Add(info);
            }
            foreach (var dup in acs.GroupBy(a => a.Id).Where(g => g.Count() > 1)) errors.Add($"anti-cheat id {dup.Key} twice");
            foreach (var a in acs)
                foreach (var f in a.Files)
                    if (f.Contains('\\') || f.Contains('/') || f.Contains("..")) errors.Add($"{a.Id}: file marker {f} must be a plain name");

            var launchers = new List<LauncherInfo>();
            if (root.TryGetProperty("launchers", out _))
                foreach (var l in Arr(root, "launchers", errors))
                {
                    string id = Str(l, "id", errors);
                    var exe = Strs(l, "exe", errors);
                    foreach (var x in exe) if (!PlainExe(x)) errors.Add($"launcher {id}: exe {x} must be a file name ending in .exe");
                    launchers.Add(new LauncherInfo(id, Str(l, "name", errors), exe));
                }

            var games = new List<GameEntry>();
            foreach (var g in Arr(root, "games", errors))
            {
                string id = Str(g, "id", errors);
                var exe = Strs(g, "exe", errors);
                if (exe.Count == 0) errors.Add($"{id}: no exe");
                foreach (var x in exe)
                    if (!PlainExe(x)) errors.Add($"{id}: exe {x} must be a file name ending in .exe");
                var antiCheat = Strs(g, "antiCheat", errors);
                foreach (var ac in antiCheat)
                    if (acs.All(a => a.Id != ac)) errors.Add($"{id}: unknown anti-cheat {ac}");
                bool prot = Bool(g, "protected", errors);
                if (antiCheat.Count > 0 && !prot) errors.Add($"{id}: has an anti-cheat but is not protected");
                var status = Status(g, "status", id, errors);
                string checkedOn = Str(g, "checked", errors);
                if (!IsDate(checkedOn)) errors.Add($"{id}: checked is not yyyy-MM-dd");
                else if (IsDate(updated) && string.CompareOrdinal(checkedOn, updated) > 0) errors.Add($"{id}: checked after updated");
                string validUntil = "";
                if (v2)
                {
                    validUntil = Opt(g, "validUntil");
                    if (!IsDate(validUntil)) errors.Add($"format 2: {id}: validUntil missing or not yyyy-MM-dd");
                    else if (IsDate(checkedOn) && string.CompareOrdinal(validUntil, checkedOn) < 0) errors.Add($"{id}: validUntil before checked");
                }
                var folders = Strs(g, "folders", errors, optional: true);
                foreach (var f in folders)
                    if (f.Contains('\\') || f.Contains('/') || f.Contains("..")) errors.Add($"{id}: folder {f} must be a plain name");
                var sources = Sources(g, "sources", id, updated, errors);
                var features = new Dictionary<CompatFeature, CompatStatus>();
                var featureNotes = new Dictionary<CompatFeature, string>();
                if (g.TryGetProperty("features", out var fe))
                {
                    if (fe.ValueKind != JsonValueKind.Object) errors.Add($"{id}: features is not an object");
                    else
                        foreach (var p in fe.EnumerateObject())
                        {
                            if (!CompatText.TryParseFeature(p.Name, out var f)) { errors.Add($"{id}: unknown feature {p.Name}"); continue; }
                            string? code = null, note = "";
                            if (p.Value.ValueKind == JsonValueKind.String) code = p.Value.GetString();
                            else if (p.Value.ValueKind == JsonValueKind.Object)
                            {
                                code = p.Value.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String ? st.GetString() : null;
                                note = Opt(p.Value, "note");
                            }
                            if (!CompatText.TryParseStatus(code, out var fs))
                            { errors.Add($"{id}: feature {p.Name} has an unknown status"); continue; }
                            // the first format's "monitoring" stood for every reading feature
                            var targets = p.Name == "monitoring"
                                ? new[] { CompatFeature.CpuMonitoring, CompatFeature.GpuMonitoring, CompatFeature.TemperatureMonitoring }
                                : new[] { f };
                            foreach (var t in targets) { features[t] = fs; if (note.Length > 0) featureNotes[t] = note; }
                        }
                }
                bool anyAllowed = status == CompatStatus.OfficiallyAllowed || features.Values.Any(v => v == CompatStatus.OfficiallyAllowed);
                bool anyRestricted = status == CompatStatus.OfficiallyRestricted || features.Values.Any(v => v == CompatStatus.OfficiallyRestricted);
                if ((anyAllowed || anyRestricted) && !sources.Any(s => s.Official))
                    errors.Add($"{id}: an official allowance or restriction needs an official source");
                games.Add(new GameEntry(id, Str(g, "name", errors), exe, Strs(g, "pathHints", errors, optional: true),
                                        Strs(g, "windowClasses", errors, optional: true), antiCheat, prot, status, checkedOn,
                                        sources, Opt(g, "notes"), features)
                          { Folders = folders, ValidUntil = validUntil, FeatureNotes = featureNotes });
            }
            foreach (var dup in games.GroupBy(g => g.Id).Where(x => x.Count() > 1)) errors.Add($"game id {dup.Key} twice");
            foreach (var dup in games.SelectMany(g => g.Exe.Select(x => (x: x.ToLowerInvariant(), g.Id))).GroupBy(p => p.x).Where(x => x.Count() > 1))
                errors.Add($"exe {dup.Key} in more than one game");
            foreach (var dup in games.SelectMany(g => g.Folders.Select(x => x.ToLowerInvariant())).GroupBy(x => x).Where(x => x.Count() > 1))
                errors.Add($"folder {dup.Key} in more than one game");
            foreach (var l in launchers)
                foreach (var x in l.Exe)
                    if (games.Any(g => g.Exe.Contains(x, StringComparer.OrdinalIgnoreCase))) errors.Add($"launcher {l.Id}: exe {x} is also a game's");
            foreach (var (id, name) in games.Select(g => (g.Id, g.Name)).Concat(acs.Select(a => (a.Id, a.Name))).Concat(launchers.Select(l => (l.Id, l.Name))))
            {
                if (string.IsNullOrWhiteSpace(id)) errors.Add("an entry without id");
                if (string.IsNullOrWhiteSpace(name)) errors.Add($"{id}: no name");
            }

            var emergency = new List<EmergencyBlock>();
            if (root.TryGetProperty("emergency", out _))
                foreach (var e in Arr(root, "emergency", errors))
                {
                    string id = Str(e, "id", errors), game = Str(e, "game", errors), feature = Str(e, "feature", errors);
                    string reason = Str(e, "reason", errors), from = Str(e, "from", errors);
                    if (game != "*" && games.All(g => g.Id != game)) errors.Add($"emergency {id}: unknown game {game}");
                    if (feature != "*" && !CompatText.TryParseFeature(feature, out _)) errors.Add($"emergency {id}: unknown feature {feature}");
                    if (reason.Trim().Length == 0) errors.Add($"emergency {id}: no reason");
                    if (!IsDate(from)) errors.Add($"emergency {id}: from is not yyyy-MM-dd");
                    emergency.Add(new EmergencyBlock(id, game, feature, reason, from));
                }
            foreach (var dup in emergency.GroupBy(e => e.Id).Where(g => g.Count() > 1)) errors.Add($"emergency id {dup.Key} twice");

            return errors.Count == 0 ? new CompatDb(format, revision, updated, minApp, acs, games, launchers, emergency, "") : null;
        }
    }

    /// Parse, or Empty with the reason.
    public static CompatDb Load(string json)
    {
        var db = Parse(json, out var errors);
        return db ?? Empty(string.Join("; ", errors.Take(5)));
    }

    // ------------------------------------------------------------ JSON helpers (each problem goes into errors)
    private static AntiCheatScope Bad(List<string> errors, string what) { errors.Add(what); return AntiCheatScope.Unknown; }

    private static bool PlainExe(string x) =>
        x.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !x.Contains('\\') && !x.Contains('/');

    public static bool IsDate(string s) =>
        DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static int Int(JsonElement e, string name, List<string> errors)
    {
        if (e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i)) return i;
        errors.Add($"{name} missing or not a whole number");
        return 0;
    }

    private static string Str(JsonElement e, string name, List<string> errors)
    {
        if (e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String) return v.GetString() ?? "";
        errors.Add($"{name} missing or not text");
        return "";
    }

    private static string Opt(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool Bool(JsonElement e, string name, List<string> errors)
    {
        if (e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False) return v.GetBoolean();
        errors.Add($"{name} missing or not true/false");
        return false;
    }

    private static IEnumerable<JsonElement> Arr(JsonElement e, string name, List<string> errors)
    {
        if (e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array)
            return v.EnumerateArray().Where(x =>
            {
                if (x.ValueKind == JsonValueKind.Object) return true;
                errors.Add($"{name}: an item is not an object");
                return false;
            }).ToList();
        errors.Add($"{name} missing or not a list");
        return Array.Empty<JsonElement>();
    }

    private static IReadOnlyList<string> Strs(JsonElement e, string name, List<string> errors, bool optional = false)
    {
        if (!e.TryGetProperty(name, out var v))
        {
            if (!optional) errors.Add($"{name} missing");
            return Array.Empty<string>();
        }
        if (v.ValueKind != JsonValueKind.Array) { errors.Add($"{name} is not a list"); return Array.Empty<string>(); }
        var list = new List<string>();
        foreach (var x in v.EnumerateArray())
        {
            if (x.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(x.GetString())) list.Add(x.GetString()!);
            else errors.Add($"{name}: an item is empty or not text");
        }
        return list;
    }

    private static CompatStatus Status(JsonElement e, string name, string id, List<string> errors)
    {
        var code = e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        if (!CompatText.TryParseStatus(code, out var s)) errors.Add($"{id}: {name} '{code}' is not a known status");
        return s;
    }

    private static IReadOnlyList<PolicySource> Sources(JsonElement e, string field, string id, string updated, List<string> errors)
    {
        var list = new List<PolicySource>();
        foreach (var s in Arr(e, field, errors))
        {
            string url = Str(s, "url", errors), on = Str(s, "checked", errors);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https") errors.Add($"{id}: source {url} is not an https address");
            if (!IsDate(on)) errors.Add($"{id}: source checked date is not yyyy-MM-dd");
            else if (IsDate(updated) && string.CompareOrdinal(on, updated) > 0) errors.Add($"{id}: source checked after updated");
            list.Add(new PolicySource(url, on, Bool(s, "official", errors), Opt(s, "note")));
        }
        return list;
    }
}

/// "0.8.22" style versions (a "+build" or "-pre" tail is ignored).
public static class AppVersion
{
    public static bool TryParse(string? s, out Version v)
    {
        v = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(s)) return false;
        var core = s.Split('+', '-')[0];
        if (!Version.TryParse(core, out var p) || core.Split('.').Length < 2) return false;
        v = p;
        return true;
    }

    /// The app is at least the given version. An unreadable version on either side: false.
    public static bool AtLeast(string app, string min) =>
        TryParse(app, out var a) && TryParse(min, out var m) && a >= m;
}
