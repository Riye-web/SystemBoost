// The compatibility list from the server: a signed envelope, checked here before anything in it is used.
//
//   envelope   {"format":"sb-compat-signed-1","alg":"ES256","keyId":"...","payload":"<base64 of the list's UTF-8 JSON>",
//               "sig":"<base64url of r||s>"}   (ECDSA P-256 / SHA-256 over the payload bytes, IEEE P1363 as WebCrypto
//               signs; tools/compat/sign_compat.mjs makes it on the owner's PC, the server only passes it on)
//   checks     envelope shape -> signature with the public key inside the app (CompatKey) -> CompatDb.Parse ->
//              minAppVersion -> revision: higher than the list in use and never below the highest one this PC has
//              accepted (a rollback is refused even after the local copy is deleted)
//   failures   any failure keeps the list in use: the last good local copy or the one shipped in the app. Nothing
//              here ever relaxes protection because the server cannot be reached.
//   timing     at most once per CheckEvery (24 h) while the app runs, and at app start when the last check is more
//              than StartGap old; every request carries the last ETag, so an unchanged list costs a 304.
//   on disk    <DataDir>\compat\latest.json (the envelope as received), state.json, history.log (one JSON line per
//              event, the last HistoryKeep kept). Nothing about the PC or the user is sent: a plain GET.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace SystemBoost.App.Services.GameCompat;

public static class CompatSignature
{
    public const string EnvelopeFormat = "sb-compat-signed-1";
    public const int MaxEnvelopeBytes = 1_000_000;

    public sealed record Envelope(string KeyId, byte[] Payload, byte[] Sig);

    public static Envelope? Read(string json, out string error)
    {
        error = "";
        if (json.Length > MaxEnvelopeBytes) { error = "too large"; return null; }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) { error = "not an object"; return null; }
            string S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            if (S("format") != EnvelopeFormat) { error = "format is not " + EnvelopeFormat; return null; }
            if (S("alg") != "ES256") { error = "alg is not ES256"; return null; }
            var payload = Convert.FromBase64String(S("payload"));
            var sig = FromB64Url(S("sig"));
            if (payload.Length == 0 || sig.Length != 64) { error = "payload or signature missing"; return null; }
            return new Envelope(S("keyId"), payload, sig);
        }
        catch (Exception e) when (e is JsonException or FormatException) { error = "unreadable: " + e.GetType().Name; return null; }
    }

    /// The signature over the payload with the public key (SubjectPublicKeyInfo, base64). An empty key verifies nothing.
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

    public static string ToB64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

public enum UpdateOutcome { Accepted, NotNewer, Rollback, BadEnvelope, BadSignature, BadSchema, NeedsNewerApp }

public static class CompatUpdate
{
    public sealed record Result(UpdateOutcome Outcome, CompatDb? Db, string Message)
    {
        public bool Accepted => Outcome == UpdateOutcome.Accepted;
    }

    /// Checks an envelope against the list in use. highestSeen: the highest revision this PC ever accepted.
    public static Result Evaluate(string envelopeJson, CompatDb current, int highestSeen, string publicKey, string appVersion)
    {
        var env = CompatSignature.Read(envelopeJson, out var why);
        if (env == null) return new(UpdateOutcome.BadEnvelope, null, "서명 봉투를 읽지 못했어요: " + why);
        if (!CompatSignature.Verify(env, publicKey)) return new(UpdateOutcome.BadSignature, null, "서명이 맞지 않아요");
        string json;
        try { json = new UTF8Encoding(false, true).GetString(env.Payload); }
        catch (Exception) { return new(UpdateOutcome.BadSchema, null, "목록이 UTF-8이 아니에요"); }
        var db = CompatDb.Parse(json, out var errors);
        if (db == null) return new(UpdateOutcome.BadSchema, null, "목록 형식 오류: " + string.Join("; ", errors.Take(3)));
        if (!AppVersion.AtLeast(appVersion, db.MinAppVersion))
            return new(UpdateOutcome.NeedsNewerApp, null, $"앱 {db.MinAppVersion} 이상이 읽는 목록이에요");
        if (db.Revision < Math.Max(current.Revision, highestSeen))
            return new(UpdateOutcome.Rollback, null, $"예전 목록({db.Revision}판)이라 받지 않았어요. 지금 {Math.Max(current.Revision, highestSeen)}판");
        if (db.Revision == current.Revision) return new(UpdateOutcome.NotNewer, null, $"{db.Revision}판 그대로예요");
        return new(UpdateOutcome.Accepted, db, $"{db.Revision}판을 받았어요");
    }
}

public sealed record SyncState(string? ETag, DateTime? LastCheckUtc, DateTime? LastSuccessUtc, int HighestSeen)
{
    public static SyncState Fresh => new(null, null, null, 0);
}

/// One answer from GET /compat/latest. Status 0: no answer (the fetch threw).
public sealed record CompatFetched(int Status, string? ETag, string? Body);

public static class CompatSync
{
    public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(24);
    public static readonly TimeSpan StartGap = TimeSpan.FromHours(1);
    public const int HistoryKeep = 200;

    public static bool Due(SyncState s, DateTime nowUtc, bool appStart) =>
        s.LastCheckUtc is not { } last || nowUtc - last >= (appStart ? StartGap : CheckEvery) || nowUtc < last;

    public sealed record Outcome(CompatDb Db, SyncState State, string Log, bool Changed, string? EnvelopeToKeep);

    /// Without the public key no downloaded list could ever be used, so nothing is asked for: the server does not see
    /// this PC at all.
    public static bool CanVerify(string publicKey) => !string.IsNullOrWhiteSpace(publicKey);
    public const string NoKey = "이 판에는 새 목록의 서명을 확인할 키가 없어서 서버에 묻지 않아요. 앱에 들어 있는 목록을 써요";

    /// One check. fetch gets the ETag to send. Whatever happens, Db is a list as strict as the current one or newer.
    public static async Task<Outcome> RunAsync(CompatDb current, SyncState state, Func<string?, Task<CompatFetched>> fetch,
                                               string publicKey, string appVersion, DateTime nowUtc)
    {
        if (!CanVerify(publicKey)) return new(current, state, NoKey, false, null);
        CompatFetched r;
        try { r = await fetch(state.ETag).ConfigureAwait(false); }
        catch (Exception e) { r = new CompatFetched(0, null, e.GetType().Name); }
        var checkedState = state with { LastCheckUtc = nowUtc };
        Outcome Keep(string log, SyncState s) => new(current, s, log, false, null);

        switch (r.Status)
        {
            case 0: return Keep("서버에 연결하지 못했어요. 쓰던 목록을 그대로 써요", checkedState);
            case 304: return Keep("바뀐 것 없음", checkedState with { LastSuccessUtc = nowUtc });
            case 404: return Keep("서버에 올라온 목록이 아직 없어요. 쓰던 목록을 그대로 써요", checkedState with { LastSuccessUtc = nowUtc });
            case 200: break;
            default: return Keep($"서버 응답 {r.Status}. 쓰던 목록을 그대로 써요", checkedState);
        }
        var res = CompatUpdate.Evaluate(r.Body ?? "", current, state.HighestSeen, publicKey, appVersion);
        switch (res.Outcome)
        {
            case UpdateOutcome.Accepted:
                return new(res.Db!, checkedState with { ETag = r.ETag, LastSuccessUtc = nowUtc, HighestSeen = Math.Max(state.HighestSeen, res.Db!.Revision) },
                           res.Message, true, r.Body);
            case UpdateOutcome.NotNewer:
                return Keep(res.Message, checkedState with { ETag = r.ETag, LastSuccessUtc = nowUtc });
            default:   // bad signature, broken list, rollback, too new: keep the list, never the ETag of what was refused
                return Keep("받은 목록을 쓰지 않았어요: " + res.Message, checkedState);
        }
    }
}

/// The files under <DataDir>\compat. Every write goes to a temporary file first, then replaces the old one.
public sealed class CompatStore
{
    public string Dir { get; }
    public CompatStore(string dir) { Dir = dir; }

    private string Latest => Path.Combine(Dir, "latest.json");
    private string StateFile => Path.Combine(Dir, "state.json");
    private string History => Path.Combine(Dir, "history.log");

    public SyncState LoadState()
    {
        try
        {
            if (!File.Exists(StateFile)) return SyncState.Fresh;
            return JsonSerializer.Deserialize<SyncState>(File.ReadAllText(StateFile)) ?? SyncState.Fresh;
        }
        catch (Exception) { return SyncState.Fresh; }
    }

    public void SaveState(SyncState s) => WriteAtomic(StateFile, JsonSerializer.Serialize(s));

    public void SaveEnvelope(string envelope) => WriteAtomic(Latest, envelope);

    /// The list to use at start: the local copy when it still verifies and is newer than the shipped one, else the
    /// shipped one. A local copy that fails (edited, broken, unsigned) is ignored, never trusted.
    public (CompatDb Db, string Source) LoadBest(CompatDb shipped, string publicKey, string appVersion)
    {
        try
        {
            if (File.Exists(Latest))
            {
                var res = CompatUpdate.Evaluate(File.ReadAllText(Latest), shipped, 0, publicKey, appVersion);
                if (res.Accepted) return (res.Db!, "server");
                if (res.Outcome is not (UpdateOutcome.NotNewer or UpdateOutcome.Rollback))
                    Log("local", "저장된 목록을 쓰지 않았어요: " + res.Message, shipped.Revision);
            }
        }
        catch (Exception) { }
        return (shipped, "shipped");
    }

    public void Log(string kind, string message, int revision)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var line = JsonSerializer.Serialize(new { at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), kind, revision, message });
            var lines = File.Exists(History) ? File.ReadAllLines(History).ToList() : new List<string>();
            lines.Add(line);
            WriteAtomic(History, string.Join("\n", lines.Skip(Math.Max(0, lines.Count - CompatSync.HistoryKeep))) + "\n");
        }
        catch (Exception) { }
    }

    public IReadOnlyList<string> ReadHistory()
    {
        try { return File.Exists(History) ? File.ReadAllLines(History).Where(l => l.Length > 0).ToList() : new List<string>(); }
        catch (Exception) { return new List<string>(); }
    }

    private void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(Dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }
}
