// Format 2 fixtures: per-game anti-cheat scopes, validity dates, emergency blocks, and a throwaway signing key made in
// the test run (never written anywhere, never the app's key).
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SystemBoost.App.Services.GameCompat;

namespace SystemBoost.GameCompat.Tests;

internal static class V2
{
    /// games: owner (uses EAC, perGame), gg (uses GameGuard, scope unknown), riot (Vanguard, resident), fgok (frame
    /// generation officially allowed, upscaling not), upok (upscaling officially allowed only), cs (folder layouts).
    public const string Json = """
    {
      "format": 2, "revision": 10, "updated": "2026-12-10", "minAppVersion": "0.8.22",
      "antiCheats": [
        { "id": "eac", "name": "Easy Anti-Cheat", "resident": false, "scope": "perGame",
          "scopeNote": "Started by the protected game's bootstrapper for that game's session and stops after it.",
          "processes": ["EasyAntiCheat.exe"], "services": ["EasyAntiCheat"], "files": ["EasyAntiCheat"], "status": "unknown", "sources": [] },
        { "id": "gameguard", "name": "nProtect GameGuard", "resident": false, "scope": "unknown", "processes": ["GameMon.des"],
          "services": ["npggsvc"], "files": ["GameGuard"], "status": "unknown", "sources": [] },
        { "id": "vanguard", "name": "Riot Vanguard", "resident": true, "scope": "resident", "processes": ["vgc.exe"], "services": ["vgk"],
          "files": [], "status": "unknown", "sources": [] }
      ],
      "launchers": [ { "id": "mylauncher", "name": "My Launcher", "exe": ["MyLauncher.exe"] } ],
      "games": [
        { "id": "owner", "name": "Owner Game", "exe": ["owner.exe"], "folders": ["Owner Game"], "antiCheat": ["eac"], "protected": true,
          "status": "unknown", "checked": "2026-12-10", "validUntil": "2027-03-10", "sources": [], "notes": "", "features": {} },
        { "id": "gg", "name": "GG Game", "exe": ["gg.exe"], "antiCheat": ["gameguard"], "protected": true,
          "status": "unknown", "checked": "2026-12-10", "validUntil": "2027-03-10", "sources": [], "notes": "", "features": {} },
        { "id": "riot", "name": "Riot Game", "exe": ["riot.exe"], "antiCheat": ["vanguard"], "protected": true,
          "status": "unknown", "checked": "2026-12-10", "validUntil": "2027-03-10", "sources": [], "notes": "", "features": {} },
        { "id": "fgok", "name": "FG OK Game", "exe": ["fgok.exe"], "antiCheat": ["eac"], "protected": true, "status": "unknown",
          "checked": "2026-12-01", "validUntil": "2027-01-31",
          "sources": [{ "url": "https://example.com/fg", "checked": "2026-12-01", "official": true, "note": "allows frame generation tools" }],
          "notes": "", "features": { "frameGeneration": { "status": "allowed", "note": "statement of 2026-12-01" }, "upscaling": "notRecommended" } },
        { "id": "upok", "name": "UP OK Game", "exe": ["upok.exe"], "antiCheat": ["eac"], "protected": true, "status": "unknown",
          "checked": "2026-12-01", "validUntil": "2027-01-31",
          "sources": [{ "url": "https://example.com/up", "checked": "2026-12-01", "official": true, "note": "allows upscaling tools" }],
          "notes": "", "features": { "upscaling": "allowed" } },
        { "id": "cs", "name": "Counter Game", "exe": ["counter.exe"], "folders": ["Counter Game Folder"], "antiCheat": [], "protected": false,
          "status": "reviewing", "checked": "2026-12-10", "validUntil": "2027-03-10", "sources": [], "notes": "", "features": {} }
      ],
      "emergency": []
    }
    """;

    public static CompatDb Db(string? from = null, string? to = null)
    {
        var json = from == null ? Json : Replace(Json, from, to!);
        var db = CompatDb.Parse(json, out var errors);
        if (db == null) throw new CheckFailed("v2 list: " + string.Join("; ", errors));
        return db;
    }

    public static string Replace(string json, string from, string to)
    {
        json = json.ReplaceLineEndings("\n");   // a Windows checkout gives this file CRLF; the tests look for LF
        if (!json.Contains(from)) throw new CheckFailed("fixture text not found: " + from);
        return json.Replace(from, to);
    }

    public static (CompatDb? db, List<string> errors) Try(string from, string to)
    {
        var db = CompatDb.Parse(Replace(Json, from, to), out var errors);
        return (db, errors);
    }

    public static SystemSnapshot Snap(IEnumerable<string>? processes = null, IEnumerable<string>? services = null,
                                      IEnumerable<string>? paths = null, bool read = true, string? today = "2026-12-10") =>
        Fx.Snap(processes, services, paths, read) with { Today = today };

    // ---- a throwaway signing key, made once per test run
    private static ECDsa? _key, _other;
    public static ECDsa Key => _key ??= ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public static ECDsa OtherKey => _other ??= ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public static string PublicKey => Convert.ToBase64String(Key.ExportSubjectPublicKeyInfo());

    public static string Sign(string listJson, ECDsa? key = null, string? payloadOverride = null)
    {
        var payload = Encoding.UTF8.GetBytes(listJson);
        var sig = (key ?? Key).SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var sent = payloadOverride == null ? payload : Encoding.UTF8.GetBytes(payloadOverride);
        return JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["format"] = CompatSignature.EnvelopeFormat, ["alg"] = "ES256", ["keyId"] = "test",
            ["payload"] = Convert.ToBase64String(sent), ["sig"] = CompatSignature.ToB64Url(sig),
        });
    }

    public static string WithRevision(int rev) => Replace(Json, "\"revision\": 10", $"\"revision\": {rev}");
}
