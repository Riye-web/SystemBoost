// Remote feature switches: the seller can turn off a feature (or a whole app version) on every PC without a release,
// for example when frame generation crashes a driver. The same signed-envelope scheme as the game compatibility list
// (Services/GameCompat/Pure/CompatSync.cs on improve/gamecompat2): ECDSA P-256 / SHA-256 over the payload bytes,
// IEEE P1363 signature, the public key inside the app (FlagsKey), the private key only on the owner's PC
// (tools/flags/sign_flags.mjs), the server only stores and passes the envelope on (GET /flags/latest).
//
//   envelope  {"format":"sb-flags-signed-1","alg":"ES256","keyId":"...","payload":"<base64 UTF-8 JSON>","sig":"<base64url r||s>"}
//   payload   {"kind":"sb-feature-flags","revision":3,"issued":"2026-12-10T09:00:00Z","expires":"2027-06-08T09:00:00Z","minAppVersion":"0.9.0",
//              "rules":[{"id":"fg-0.9.1","feature":"framegen","from":"0.9.1","to":"0.9.1","message":"..."},
//                       {"id":"bad-0.9.1","feature":"app","from":"0.9.1","to":"0.9.1","rollbackTo":"0.9.0","message":"..."}]}
//   "kind" is inside the signed bytes, so an envelope signed for another purpose with the same key is never read as
//   switches. from/to: inclusive app versions (either may be left out). Unknown features are ignored.
//
// Switches only ever turn things off. A feature this build has off stays off whatever the file says (Allowed), a
// file that cannot be checked changes nothing, and the newest valid file always replaces the previous one as a
// whole, so lifting a switch is a new revision without that rule. Revisions never go back (HighestSeen; on a new
// installation, which has seen none, MinRevision of the build). A file says until when it counts (expires); after that,
// and without it, the app does what its own build does, as if there were no file: an old file sent again later
// neither holds a feature back for good nor opens one the build has off.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace SystemBoost.App.Services.Update;

public static class SignedEnvelope
{
    public const int MaxBytes = 256_000;

    public sealed record Envelope(string KeyId, byte[] Payload, byte[] Sig);

    public static Envelope? Read(string json, string format, out string error)
    {
        error = "";
        if (json.Length > MaxBytes) { error = "too large"; return null; }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) { error = "not an object"; return null; }
            string S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            if (S("format") != format) { error = "format is not " + format; return null; }
            if (S("alg") != "ES256") { error = "alg is not ES256"; return null; }
            var payload = Convert.FromBase64String(S("payload"));
            var sig = FromB64Url(S("sig"));
            if (payload.Length == 0 || sig.Length != 64) { error = "payload or signature missing"; return null; }
            return new Envelope(S("keyId"), payload, sig);
        }
        catch (Exception e) when (e is JsonException or FormatException) { error = "unreadable: " + e.GetType().Name; return null; }
    }

    public static bool Verify(Envelope e, string publicKeySpki)
    {
        if (string.IsNullOrWhiteSpace(publicKeySpki)) return false;
        try
        {
            using var ec = ECDsa.Create();
            ec.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeySpki), out _);
            if (ec.KeySize != 256) return false;
            return ec.VerifyData(e.Payload, e.Sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception) { return false; }
    }

    public static byte[] FromB64Url(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}

public static class RemoteFeature
{
    public const string FrameGen = "framegen", Upscaling = "upscaling", CaptureDxgi = "capture.dxgi",
                        CaptureWgc = "capture.wgc", Measure = "measure", App = "app",
                        // the user's consent for a protected game (Services/GameCompat/Pure/CompatConsent.cs): off, every
                        // consent counts as none and a run it opened stops at the next watch
                        ProtectedConsent = "protected.consent";
    public static readonly string[] Known = { FrameGen, Upscaling, CaptureDxgi, CaptureWgc, Measure, App, ProtectedConsent };

    public static string Label(string f) => f switch
    {
        FrameGen => "프레임 생성", Upscaling => "업스케일", CaptureDxgi => "DXGI 캡처", CaptureWgc => "WGC 캡처",
        Measure => "실제 게임 측정", App => "이 버전 전체", ProtectedConsent => "보호 게임 동의 사용", _ => f,
    };
}

public sealed record FlagRule(string Id, string Feature, string? From, string? To, string Message, string? RollbackTo);

public sealed class FlagSet
{
    public const string Kind = "sb-feature-flags";
    public const string EnvelopeFormat = "sb-flags-signed-1";
    /// The floor of this build: files below it are refused, whoever sends them. Set at each release to the newest
    /// revision signed so far (tools/flags/sign_flags.mjs), 1 while none was signed.
    public const int MinRevision = 1;
    public int Revision { get; }
    public string Issued { get; }
    public string MinAppVersion { get; }
    /// UTC. Null: the file named none (Evaluate refuses it). Empty never ends.
    public DateTime? Expires { get; init; }
    public IReadOnlyList<FlagRule> Rules { get; }

    public FlagSet(int revision, string issued, string minApp, IReadOnlyList<FlagRule> rules)
    { Revision = revision; Issued = issued; MinAppVersion = minApp; Rules = rules; }

    public static readonly FlagSet Empty = new(0, "", "0.0.0", Array.Empty<FlagRule>()) { Expires = DateTime.MaxValue };

    public static FlagSet? Parse(string json, out string error)
    {
        error = "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) { error = "not an object"; return null; }
            string S(JsonElement o, string n) => o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            if (S(r, "kind") != Kind) { error = "kind is not " + Kind; return null; }
            if (!r.TryGetProperty("revision", out var rv) || rv.ValueKind != JsonValueKind.Number || !rv.TryGetInt32(out var rev) || rev < 1)
            { error = "revision missing"; return null; }
            var minApp = S(r, "minAppVersion");
            if (minApp.Length == 0) minApp = "0.0.0";
            if (!AppVersionOrder.IsValid(minApp)) { error = "minAppVersion unreadable"; return null; }
            var rules = new List<FlagRule>();
            if (r.TryGetProperty("rules", out var arr))
            {
                if (arr.ValueKind != JsonValueKind.Array) { error = "rules is not a list"; return null; }
                if (arr.GetArrayLength() > 200) { error = "too many rules"; return null; }
                foreach (var x in arr.EnumerateArray())
                {
                    if (x.ValueKind != JsonValueKind.Object) { error = "rule is not an object"; return null; }
                    var feature = S(x, "feature").Trim().ToLowerInvariant();
                    if (feature.Length == 0) { error = "rule without feature"; return null; }
                    string? from = S(x, "from"), to = S(x, "to"), back = S(x, "rollbackTo");
                    from = from.Length == 0 ? null : from; to = to.Length == 0 ? null : to; back = back.Length == 0 ? null : back;
                    if ((from != null && !AppVersionOrder.IsValid(from)) || (to != null && !AppVersionOrder.IsValid(to))
                        || (back != null && !AppVersionOrder.IsValid(back)))
                    { error = "rule version unreadable"; return null; }
                    var msg = S(x, "message");
                    rules.Add(new FlagRule(S(x, "id"), feature, from, to, msg.Length > 300 ? msg[..300] : msg, back));
                }
            }
            DateTime? until = null;
            if (S(r, "expires") is { Length: > 0 } ex)
            {
                if (!DateTime.TryParseExact(ex, "yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var u))
                { error = "expires unreadable"; return null; }
                until = u;
            }
            return new FlagSet(rev, S(r, "issued"), minApp, rules) { Expires = until };
        }
        catch (JsonException e) { error = "unreadable: " + e.Message; return null; }
    }

    public IEnumerable<FlagRule> For(string appVersion) => Rules.Where(x =>
        (x.From == null || AppVersionOrder.Compare(appVersion, x.From) >= 0) &&
        (x.To == null || AppVersionOrder.Compare(appVersion, x.To) <= 0));
}

/// What the switches mean for this app version.
public sealed class FlagView
{
    private static readonly IReadOnlyDictionary<string, string> Nothing = new Dictionary<string, string>();
    private readonly Dictionary<string, string> _off;
    private readonly string? _appBlocked, _rollbackTo;
    private readonly DateTime _until;
    private readonly Func<DateTime> _clock;
    /// The file's time is over (asked at every look, so a switch also ends while the app runs): nothing is switched.
    private bool Over => _clock() >= _until;
    public string? AppBlocked => Over ? null : _appBlocked;
    public string? RollbackTo => Over ? null : _rollbackTo;
    public int Revision { get; }

    public FlagView(FlagSet set, string appVersion, Func<DateTime>? clock = null)
    {
        Revision = set.Revision;
        _until = set.Expires ?? DateTime.MinValue;
        _clock = clock ?? (() => DateTime.UtcNow);
        _off = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in set.For(appVersion))
        {
            if (!RemoteFeature.Known.Contains(r.Feature)) continue;
            var msg = r.Message.Length > 0 ? r.Message : $"{RemoteFeature.Label(r.Feature)} 기능을 판매자가 잠시 껐어요. 문제가 해결되면 다시 켜져요.";
            _off.TryAdd(r.Feature, msg);
            if (r.Feature == RemoteFeature.App)
            {
                _appBlocked ??= msg;
                if (r.RollbackTo != null && AppVersionOrder.Compare(r.RollbackTo, appVersion) < 0) _rollbackTo ??= r.RollbackTo;
            }
        }
    }

    public static readonly FlagView None = new(FlagSet.Empty, "0.0.0");

    /// Why `feature` is off remotely (a whole-version switch turns off every feature), or null.
    public string? OffReason(string feature) =>
        Over ? null : _off.TryGetValue(feature, out var m) ? m : _appBlocked;

    /// The only way a feature runs: this build allows it and no switch turns it off. A switch never turns anything on.
    public bool Allowed(string feature, bool localBuildAllows) => localBuildAllows && OffReason(feature) == null;

    public IReadOnlyDictionary<string, string> Off => Over ? Nothing : _off;
}

public enum FlagsOutcome { Accepted, NotNewer, Rollback, BadEnvelope, BadSignature, BadSchema, NeedsNewerApp, Expired }

public static class FlagsUpdate
{
    public sealed record Result(FlagsOutcome Outcome, FlagSet? Set, string Message)
    {
        public bool Accepted => Outcome == FlagsOutcome.Accepted;
    }

    /// nowUtc: default now. minRevision: the build's floor (FlagSet.MinRevision).
    public static Result Evaluate(string envelopeJson, int currentRevision, int highestSeen, string publicKey, string appVersion,
                                  DateTime? nowUtc = null, int minRevision = FlagSet.MinRevision)
    {
        var env = SignedEnvelope.Read(envelopeJson, FlagSet.EnvelopeFormat, out var why);
        if (env == null) return new(FlagsOutcome.BadEnvelope, null, "서명 봉투를 읽지 못했어요: " + why);
        if (!SignedEnvelope.Verify(env, publicKey)) return new(FlagsOutcome.BadSignature, null, "서명이 맞지 않아요");
        string json;
        try { json = new UTF8Encoding(false, true).GetString(env.Payload); }
        catch (Exception) { return new(FlagsOutcome.BadSchema, null, "UTF-8이 아니에요"); }
        var set = FlagSet.Parse(json, out var err);
        if (set == null) return new(FlagsOutcome.BadSchema, null, "형식 오류: " + err);
        if (AppVersionOrder.Compare(appVersion, set.MinAppVersion) < 0)
            return new(FlagsOutcome.NeedsNewerApp, null, $"앱 {set.MinAppVersion} 이상이 읽는 파일이에요");
        if (set.Expires is not { } until) return new(FlagsOutcome.Expired, null, "끝나는 때가 없는 파일이라 받지 않았어요");
        if ((nowUtc ?? DateTime.UtcNow) >= until) return new(FlagsOutcome.Expired, null, $"기한({until:yyyy-MM-dd})이 지난 파일이에요");
        int floor = Math.Max(Math.Max(currentRevision, highestSeen), minRevision);
        if (set.Revision < floor) return new(FlagsOutcome.Rollback, null, $"예전 판({set.Revision})이라 받지 않았어요. 지금 {floor}판");
        if (set.Revision == currentRevision) return new(FlagsOutcome.NotNewer, null, $"{set.Revision}판 그대로예요");
        return new(FlagsOutcome.Accepted, set, $"{set.Revision}판을 받았어요");
    }
}

public sealed record FlagsSyncState(string? ETag, DateTime? LastCheckUtc, DateTime? LastSuccessUtc, int HighestSeen)
{
    public static FlagsSyncState Fresh => new(null, null, null, 0);
}

public sealed record FlagsFetched(int Status, string? ETag, string? Body);

public static class FlagsSync
{
    /// At most once a day, at app start included; a clock set back counts as due.
    public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(24);

    public static bool Due(FlagsSyncState s, DateTime nowUtc) =>
        s.LastCheckUtc is not { } last || nowUtc - last >= CheckEvery || nowUtc < last;

    public sealed record Outcome(FlagSet Set, FlagsSyncState State, string Log, bool Changed, string? EnvelopeToKeep);

    public static async Task<Outcome> RunAsync(FlagSet current, FlagsSyncState state, Func<string?, Task<FlagsFetched>> fetch,
                                               string publicKey, string appVersion, DateTime nowUtc)
    {
        FlagsFetched r;
        try { r = await fetch(state.ETag).ConfigureAwait(false); }
        catch (Exception e) { r = new FlagsFetched(0, null, e.GetType().Name); }
        var st = state with { LastCheckUtc = nowUtc };
        Outcome Keep(string log, FlagsSyncState s) => new(current, s, log, false, null);
        switch (r.Status)
        {
            case 0: return Keep("서버에 연결하지 못했어요. 마지막으로 확인한 설정을 그대로 써요", st);
            case 304: return Keep("바뀐 것 없음", st with { LastSuccessUtc = nowUtc });
            case 404: return Keep("서버에 올라온 설정이 없어요", st with { LastSuccessUtc = nowUtc });
            case 200: break;
            default: return Keep($"서버 응답 {r.Status}. 마지막으로 확인한 설정을 그대로 써요", st);
        }
        var res = FlagsUpdate.Evaluate(r.Body ?? "", current.Revision, state.HighestSeen, publicKey, appVersion, nowUtc);
        return res.Outcome switch
        {
            FlagsOutcome.Accepted => new(res.Set!, st with { ETag = r.ETag, LastSuccessUtc = nowUtc, HighestSeen = Math.Max(state.HighestSeen, res.Set!.Revision) },
                                         res.Message, true, r.Body),
            FlagsOutcome.NotNewer => Keep(res.Message, st with { ETag = r.ETag, LastSuccessUtc = nowUtc }),
            _ => Keep("받은 설정을 쓰지 않았어요: " + res.Message, st),
        };
    }
}
