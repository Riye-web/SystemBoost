// A small list for the tests, and the list the app ships.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SystemBoost.App.Services.GameCompat;

namespace SystemBoost.GameCompat.Tests;

internal static class Fx
{
    public static string ShippedJson => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "game-compat.json"));

    public static CompatDb Shipped()
    {
        var db = CompatDb.Parse(ShippedJson, out var errors);
        if (db == null) throw new CheckFailed("shipped list: " + string.Join("; ", errors));
        return db;
    }

    /// games: protected unknown (eac), reviewing without anti-cheat, allowed FG but restricted upscaling, restricted,
    /// not recommended, a Riot game with the resident anti-cheat.
    public const string Small = """
    {
      "format": 1, "revision": 7, "updated": "2026-12-10", "minAppVersion": "0.8.22",
      "antiCheats": [
        { "id": "eac", "name": "Easy Anti-Cheat", "resident": false, "processes": ["EasyAntiCheat.exe"], "services": ["EasyAntiCheat"],
          "files": ["EasyAntiCheat", "start_protected_game.exe"], "status": "unknown", "sources": [] },
        { "id": "gameguard", "name": "nProtect GameGuard", "resident": false, "processes": ["GameMon.des"], "services": ["npggsvc"],
          "files": ["GameGuard"], "status": "unknown", "sources": [] },
        { "id": "vanguard", "name": "Riot Vanguard", "resident": true, "processes": ["vgc.exe"], "services": ["vgc", "vgk"],
          "files": [], "status": "unknown", "sources": [] },
        { "id": "vac", "name": "VAC", "resident": false, "processes": [], "services": [], "files": [], "status": "unknown", "sources": [] }
      ],
      "games": [
        { "id": "prot", "name": "Protected Game", "exe": ["prot.exe"], "pathHints": ["\\ProtGame\\"], "windowClasses": ["ProtWindowClass"],
          "antiCheat": ["eac"], "protected": true, "status": "unknown", "checked": "2026-12-10", "sources": [], "notes": "", "features": {} },
        { "id": "review", "name": "Review Game", "exe": ["review.exe"], "antiCheat": [], "protected": false, "status": "reviewing",
          "checked": "2026-12-10", "sources": [], "notes": "", "features": {} },
        { "id": "ok", "name": "Allowed Game", "exe": ["ok.exe"], "antiCheat": ["vac"], "protected": true, "status": "unknown",
          "checked": "2026-12-10",
          "sources": [{ "url": "https://example.com/statement", "checked": "2026-12-09", "official": true, "note": "allows overlays" }],
          "notes": "", "features": { "frameGeneration": "allowed", "upscaling": "restricted" } },
        { "id": "restr", "name": "Restricted Game", "exe": ["restr.exe"], "antiCheat": [], "protected": false, "status": "restricted",
          "checked": "2026-12-10", "sources": [{ "url": "https://example.com/tos", "checked": "2026-12-10", "official": true, "note": "" }],
          "notes": "", "features": {} },
        { "id": "notrec", "name": "Not Recommended Game", "exe": ["notrec.exe"], "antiCheat": [], "protected": false,
          "status": "notRecommended", "checked": "2026-12-10", "sources": [], "notes": "", "features": {} },
        { "id": "riot", "name": "Riot Game", "exe": ["riot.exe"], "antiCheat": ["vanguard"], "protected": true, "status": "unknown",
          "checked": "2026-12-10", "sources": [], "notes": "", "features": {} }
      ]
    }
    """;

    public static CompatDb SmallDb()
    {
        var db = CompatDb.Parse(Small, out var errors);
        if (db == null) throw new CheckFailed("small list: " + string.Join("; ", errors));
        return db;
    }

    public static SystemSnapshot Snap(IEnumerable<string>? processes = null, IEnumerable<string>? services = null,
                                      IEnumerable<string>? paths = null, bool read = true)
    {
        var set = new HashSet<string>(paths ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        return new SystemSnapshot(new HashSet<string>(processes ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase),
                                  new HashSet<string>(services ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase),
                                  p => set.Contains(p), read);
    }

    public static GameTarget Exe(string exe, string? dir = null) =>
        new(exe, dir == null ? null : dir.TrimEnd('\\') + "\\" + exe, null);

    /// Replace one bit of the small list's text and parse it.
    public static (CompatDb? db, List<string> errors) SmallWith(string from, string to)
    {
        if (!Small.Contains(from)) throw new CheckFailed("fixture text not found: " + from);
        var db = CompatDb.Parse(Small.Replace(from, to), out var errors);
        return (db, errors);
    }

    public static bool HasError(List<string> errors, string part) => errors.Any(e => e.Contains(part, StringComparison.OrdinalIgnoreCase));
}
