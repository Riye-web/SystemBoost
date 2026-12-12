// The signed list of a release's files: name, size and SHA-256 of each. It is signed on the owner's PC
// (tools/signing/sign_release.mjs) with a key that GitHub and CI never have; nothing is downloaded or installed without it.
//
//   release asset  SystemBoost-<version>-update.json
//   envelope  {"format":"sb-update-signed-1","alg":"ES256","keyId":"...","payload":"<base64 UTF-8 JSON>","sig":"<base64url r||s>",
//              "keys":[{"key":"<SPKI base64>","sig":"<base64url>"}]}       (the same envelope as RemoteFlags.cs, plus "keys")
//   payload   {"kind":"sb-update-manifest","version":"0.9.1","channel":"win","date":"2027-01-20T09:00:00Z","minVersion":"0.8.14",
//              "files":[{"name":"SystemBoost-0.9.1-full.nupkg","type":"full","size":43831214,"sha256":"..."}, ...]}
//
// Keys: the two in the app (UpdateKeys). "keys" lists later keys, each signed ("sb-update-key-1\n" + key) by one before it,
// so an app that missed several key changes still reaches the newest release. A manifest that leads back to the spare key
// (Next) retires Current on this PC for good.
// Rules: version and channel are the ones the feed offered; minVersion and the highest one seen here are respected; an
// update is newer than the installed version; only going back, which a person chose, may install an older one.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SystemBoost.App.Services.Update;

public sealed record SignedFile(string Name, string Type, long Size, string Sha256);

public sealed record UpdateManifest(string Version, string Channel, string Date, string MinVersion, IReadOnlyList<SignedFile> Files)
{
    public const string EnvelopeFormat = "sb-update-signed-1", Kind = "sb-update-manifest", KeyPrefix = "sb-update-key-1\n";
    public const int MaxKeys = 50;

    public static string AssetName(string version) => $"SystemBoost-{version}-update.json";

    public SignedFile? File(string? name, string type) =>
        Files.FirstOrDefault(f => f.Type == type && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

    public static UpdateManifest? Parse(byte[] payload, out string error)
    {
        error = "";
        try
        {
            using var doc = JsonDocument.Parse(new UTF8Encoding(false, true).GetString(payload));
            var r = doc.RootElement;
            string S(JsonElement o, string n) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            if (S(r, "kind") != Kind) { error = "kind is not " + Kind; return null; }
            string version = S(r, "version"), channel = S(r, "channel"), min = S(r, "minVersion");
            if (!AppVersionOrder.IsValid(version) || !AppVersionOrder.IsValid(min) || channel.Length == 0) { error = "version, channel or minVersion"; return null; }
            if (AppVersionOrder.Compare(min, version) > 0) { error = "minVersion above the version"; return null; }
            if (!r.TryGetProperty("files", out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() is 0 or > 100) { error = "files"; return null; }
            var files = new List<SignedFile>();
            foreach (var f in arr.EnumerateArray())
            {
                string name = S(f, "name"), type = S(f, "type"), sha = S(f, "sha256").ToLowerInvariant();
                if (name.Length == 0 || name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || sha.Length != 64 || !sha.All(Uri.IsHexDigit)
                    || !f.TryGetProperty("size", out var sz) || sz.ValueKind != JsonValueKind.Number || !sz.TryGetInt64(out var size) || size <= 0
                    || files.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
                { error = "file entry " + files.Count; return null; }
                files.Add(new SignedFile(name, type, size, sha));
            }
            return new UpdateManifest(version, channel, S(r, "date"), min, files);
        }
        catch (Exception e) when (e is JsonException or ArgumentException) { error = "unreadable: " + e.GetType().Name; return null; }
    }
}

/// What this PC has learned from signed manifests (<DataDir>\update\trust.json): the highest minVersion, retired keys.
public sealed record UpdateTrust(string MinVersion, List<string> Retired)
{
    public static UpdateTrust Fresh => new("0.0.0", new List<string>());

    public static string Floor(UpdateTrust? t) =>
        t != null && AppVersionOrder.Compare(t.MinVersion, UpdateKeys.MinVersion) > 0 ? t.MinVersion : UpdateKeys.MinVersion;
}

public enum UpdateIntent
{
    /// the automatic or asked-for check: only ever to a newer version
    Update,
    /// a person chose this version or channel (되돌리기): may be older, never below the floor
    GoBack,
}

public enum ManifestOutcome { Accepted, Missing, Unreadable, BadSignature, OtherVersion, OtherChannel, BelowMinimum, NotNewer }

public sealed record ManifestResult(ManifestOutcome Outcome, UpdateManifest? Manifest, UpdateTrust Trust, string Log, string? UserMessage)
{
    public bool Ok => Outcome == ManifestOutcome.Accepted;
}

public static class ManifestCheck
{
    /// May `version` of `channel` be installed? text: the release's manifest as received, null when it has none.
    public static ManifestResult Decide(string? text, string version, string channel, string installed, UpdateIntent intent,
                                        UpdateTrust trust, string currentKey, string nextKey)
    {
        ManifestResult No(ManifestOutcome o, string log, string user) => new(o, null, trust, $"{version}: {log}", user);
        if (AppVersionOrder.Compare(version, UpdateTrust.Floor(trust)) < 0)
            return No(ManifestOutcome.BelowMinimum, $"허용하는 가장 낮은 버전({UpdateTrust.Floor(trust)})보다 낮아요", $"{version}은(는) 이제 설치할 수 없는 오래된 버전이에요.");
        if (intent == UpdateIntent.Update && AppVersionOrder.Compare(version, installed) <= 0)
            return No(ManifestOutcome.NotNewer, $"지금 버전({installed})보다 새롭지 않아요", "새 버전이 아니라서 받지 않았어요.");
        if (text == null)
        {
            if (intent == UpdateIntent.GoBack && channel == "win" && UpdateKeys.BeforeSigning.TryGetValue(version, out var known))
                return new(ManifestOutcome.Accepted, new UpdateManifest(version, channel, "", "0.0.0", new[] { new SignedFile(known.File, "full", known.Size, known.Sha256) }),
                           trust, $"{version}: 서명을 쓰기 전의 판이라 앱에 적어 둔 값으로 확인해요", null);
            return No(ManifestOutcome.Missing, "판매자 서명이 아직 없어요", $"새 버전 {version}에 판매자의 서명이 아직 없어서 기다리고 있어요. 조금 뒤에 다시 확인할게요.");
        }
        const string refused = "업데이트의 판매자 서명이 맞지 않아서 받지 않았어요. 지금 버전을 그대로 쓰시면 돼요.";
        var env = SignedEnvelope.Read(text, UpdateManifest.EnvelopeFormat, out var why);
        if (env == null) return No(ManifestOutcome.Unreadable, "서명 봉투를 읽지 못했어요: " + why, refused);
        bool fromNext = false, signed = false;
        foreach (var (key, next) in Keys(text, trust, currentKey, nextKey))
            if (SignedEnvelope.Verify(env, key)) { signed = true; fromNext |= next; }
        if (!signed) return No(ManifestOutcome.BadSignature, "서명이 맞지 않아요", refused);
        var m = UpdateManifest.Parse(env.Payload, out var err);
        if (m == null) return No(ManifestOutcome.Unreadable, "서명한 목록을 읽지 못했어요: " + err, refused);
        if (!string.Equals(m.Version, version, StringComparison.OrdinalIgnoreCase)) return No(ManifestOutcome.OtherVersion, $"다른 버전({m.Version})의 서명이에요", refused);
        if (m.Channel != channel) return No(ManifestOutcome.OtherChannel, $"다른 채널({m.Channel})의 서명이에요", refused);
        var learned = trust;
        if (AppVersionOrder.Compare(m.MinVersion, trust.MinVersion) > 0) learned = learned with { MinVersion = m.MinVersion };
        if (fromNext && currentKey.Length > 0 && !trust.Retired.Contains(currentKey)) learned = learned with { Retired = trust.Retired.Append(currentKey).ToList() };
        return new(ManifestOutcome.Accepted, m, learned, $"{version}: 판매자 서명 확인", null);
    }

    /// The keys a manifest may be signed with, and whether each leads back to the spare key.
    private static List<(string Key, bool FromNext)> Keys(string envelope, UpdateTrust trust, string currentKey, string nextKey)
    {
        var keys = new List<(string Key, bool FromNext)>();
        if (currentKey.Length > 0 && !trust.Retired.Contains(currentKey)) keys.Add((currentKey, false));
        if (nextKey.Length > 0) keys.Add((nextKey, true));
        using var doc = JsonDocument.Parse(envelope);
        if (!doc.RootElement.TryGetProperty("keys", out var arr) || arr.ValueKind != JsonValueKind.Array) return keys;
        foreach (var x in arr.EnumerateArray().Take(UpdateManifest.MaxKeys))
        {
            if (x.ValueKind != JsonValueKind.Object || !x.TryGetProperty("key", out var k) || k.ValueKind != JsonValueKind.String
                || !x.TryGetProperty("sig", out var s) || s.ValueKind != JsonValueKind.String) continue;
            var key = k.GetString()!;
            if (trust.Retired.Contains(key)) continue;
            byte[] sig;
            try { sig = SignedEnvelope.FromB64Url(s.GetString()!); } catch (FormatException) { continue; }
            var said = new SignedEnvelope.Envelope("", Encoding.UTF8.GetBytes(UpdateManifest.KeyPrefix + key), sig);
            var by = keys.Where(t => SignedEnvelope.Verify(said, t.Key)).ToList();
            if (by.Count > 0) keys.Add((key, by.Any(t => t.FromNext)));
        }
        return keys;
    }
}
