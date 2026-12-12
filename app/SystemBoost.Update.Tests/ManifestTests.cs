using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SystemBoost.App.Services.Update;
using static SystemBoost.Update.Tests.T;

namespace SystemBoost.Update.Tests;

/// The signed list of a release's files: signature, version, channel, minimum, key changes (throwaway keys made here).
internal static class ManifestTests
{
    private static readonly ECDsa Cur = ECDsa.Create(ECCurve.NamedCurves.nistP256), Next = ECDsa.Create(ECCurve.NamedCurves.nistP256),
                                  Third = ECDsa.Create(ECCurve.NamedCurves.nistP256), Stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public const string FullSha = "c1f2c07ab8cc56ce748c78dd005e8ff17468d30ba2fad3f0f00a61fd80899c9a", DeltaSha = "8d14a4ffea498b8f436e920ff546df60d3134d2721b895f249032424fb6fb8f4";

    private static string Pub(ECDsa k) => Convert.ToBase64String(k.ExportSubjectPublicKeyInfo());
    private static string Sig(ECDsa k, byte[] b) => Convert.ToBase64String(k.SignData(b, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static object Vouch(ECDsa key, ECDsa by) => new { key = Pub(key), sig = Sig(by, Encoding.UTF8.GetBytes("sb-update-key-1\n" + Pub(key))) };

    private static string Payload(string version, string channel = "win", string min = "0.8.14", string kind = "sb-update-manifest", string name = "") =>
        JsonSerializer.Serialize(new { kind, version, channel, date = "2027-01-20T09:00:00Z", minVersion = min, files = new[] {
            new { name = name.Length > 0 ? name : $"SystemBoost-{version}-full.nupkg", type = "full", size = 100L, sha256 = FullSha }, new { name = $"SystemBoost-{version}-delta.nupkg", type = "delta", size = 10L, sha256 = DeltaSha } } });

    private static string Envelope(string payload, ECDsa? key = null, string format = "sb-update-signed-1", params object[] chain)
    {
        var b = Encoding.UTF8.GetBytes(payload);
        return JsonSerializer.Serialize(new { format, alg = "ES256", keyId = "t", payload = Convert.ToBase64String(b), sig = Sig(key ?? Cur, b), keys = chain });
    }

    private static ManifestResult Decide(string? text, string version = "0.9.1", string channel = "win", string installed = "0.9.0",
                                         UpdateIntent intent = UpdateIntent.Update, UpdateTrust? trust = null) =>
        ManifestCheck.Decide(text, version, channel, installed, intent, trust ?? UpdateTrust.Fresh, Pub(Cur), Pub(Next));

    public static void Run()
    {
        Test("manifest: signed for this version and channel -> accepted, with its files", () =>
        {
            var r = Decide(Envelope(Payload("0.9.1")));
            Check(r.Ok, r.Log);
            Equal(2, r.Manifest!.Files.Count, "files");
            Equal(ManifestOutcome.Accepted, Decide(Envelope(Payload("0.9.0")), "0.9.0", installed: "0.8.22").Outcome, "0.8.22 to 0.9.0");
        });
        Test("manifest: none yet -> waits, and nothing is learned", () =>
        {
            var r = Decide(null);
            Equal(ManifestOutcome.Missing, r.Outcome, "outcome");
            Check(r.UserMessage!.Contains("기다리고"), r.UserMessage);
            Check(ReferenceEquals(r.Trust, UpdateTrust.Fresh) || r.Trust.Retired.Count == 0, "trust");
        });
        Test("manifest: changed, unsigned, signed by a stranger, or an envelope made for something else -> refused", () =>
        {
            var good = Envelope(Payload("0.9.1"));
            var swapped = good.Replace(Convert.ToBase64String(Encoding.UTF8.GetBytes(Payload("0.9.1"))), Convert.ToBase64String(Encoding.UTF8.GetBytes(Payload("0.9.1").Replace(FullSha, DeltaSha))));
            Check(swapped != good, "the payload was changed");
            Equal(ManifestOutcome.BadSignature, Decide(swapped).Outcome, "changed hash");
            Equal(ManifestOutcome.BadSignature, Decide(Envelope(Payload("0.9.1"), Stranger)).Outcome, "stranger");
            Equal(ManifestOutcome.Unreadable, Decide(Envelope(Payload("0.9.1"), format: "sb-flags-signed-1")).Outcome, "switch file envelope");
            Equal(ManifestOutcome.Unreadable, Decide(Envelope(Payload("0.9.1", kind: "sb-feature-flags"))).Outcome, "switch file payload");
            foreach (var junk in new[] { "", "{", "[]", "{}", "null", Payload("0.9.1"), new string('x', SignedEnvelope.MaxBytes + 1) }) Equal(ManifestOutcome.Unreadable, Decide(junk).Outcome, "junk");
            Equal(ManifestOutcome.Unreadable, Decide(Envelope(Payload("0.9.1", name: "..\\evil.nupkg"))).Outcome, "a path as a file name");
            Equal(ManifestOutcome.Unreadable, Decide(Envelope(Payload("0.9.1", min: "0.9.2"))).Outcome, "minimum above the version");
        });
        Test("manifest: another version's, an older replayed one, another channel's -> refused", () =>
        {
            Equal(ManifestOutcome.OtherVersion, Decide(Envelope(Payload("0.9.0"))).Outcome, "0.9.0's manifest on 0.9.1");
            Equal(ManifestOutcome.OtherVersion, Decide(Envelope(Payload("0.9.1")), "9.9.9").Outcome, "0.9.1's manifest on 9.9.9");
            Equal(ManifestOutcome.OtherChannel, Decide(Envelope(Payload("0.9.1", "win-beta"))).Outcome, "beta on stable");
            Equal(ManifestOutcome.NotNewer, Decide(Envelope(Payload("0.9.0")), "0.9.0", installed: "0.9.1").Outcome, "an older release, well signed");
            Equal(ManifestOutcome.NotNewer, Decide(Envelope(Payload("0.9.1")), installed: "0.9.1").Outcome, "the same version");
        });
        Test("manifest: the minimum is kept and only rises; below it neither an update nor going back", () =>
        {
            var r = Decide(Envelope(Payload("0.9.3", min: "0.9.2")), "0.9.3");
            Equal("0.9.2", r.Trust.MinVersion, "learned");
            Equal(ManifestOutcome.BelowMinimum, Decide(Envelope(Payload("0.9.1")), trust: r.Trust, installed: "0.9.3", intent: UpdateIntent.GoBack).Outcome, "back to 0.9.1");
            Check(Decide(Envelope(Payload("0.9.2")), "0.9.2", trust: r.Trust, installed: "0.9.3", intent: UpdateIntent.GoBack).Ok, "back to 0.9.2");
            Equal("0.9.2", Decide(Envelope(Payload("0.9.4", min: "0.8.14")), "0.9.4", trust: r.Trust).Trust.MinVersion, "a lower one later changes nothing");
            Equal(ManifestOutcome.BelowMinimum, Decide(Envelope(Payload("0.8.13", min: "0.8.0")), "0.8.13", installed: "0.8.0").Outcome, "the app's own minimum");
        });
        Test("going back: a signed older version; before signing only the published bytes of the known releases", () =>
        {
            Check(Decide(Envelope(Payload("0.9.0")), "0.9.0", installed: "0.9.1", intent: UpdateIntent.GoBack).Ok, "signed");
            Equal(ManifestOutcome.Missing, Decide(null, "0.9.0", installed: "0.9.1", intent: UpdateIntent.GoBack).Outcome, "0.9.0 without a signature");
            var r = Decide(null, "0.8.22", intent: UpdateIntent.GoBack);
            Check(r.Ok, r.Log);
            Check(PackageIntegrity.FeedProblem(r.Manifest!, new FeedFile("SystemBoost-0.8.22-full.nupkg", FullSha.ToUpperInvariant(), 43831214)) == null, "the published package");
            Check(PackageIntegrity.FeedProblem(r.Manifest!, new FeedFile("SystemBoost-0.8.22-full.nupkg", DeltaSha, 43831214)) != null, "other bytes");
            Equal(ManifestOutcome.Missing, Decide(null, "0.8.18", intent: UpdateIntent.GoBack).Outcome, "a version not on the list");
            Equal(ManifestOutcome.Missing, Decide(null, "0.8.22", "win-beta", intent: UpdateIntent.GoBack).Outcome, "on another channel");
            Equal(ManifestOutcome.Missing, Decide(null, "0.8.22", installed: "0.8.21").Outcome, "never as an automatic update");
        });
        Test("key change: the spare signs, the old key is retired here for good", () =>
        {
            var r = Decide(Envelope(Payload("0.9.1"), Next));
            Check(r.Ok && r.Trust.Retired.SequenceEqual(new[] { Pub(Cur) }), r.Log);
            Equal(ManifestOutcome.BadSignature, Decide(Envelope(Payload("0.9.2"), Cur), "0.9.2", trust: r.Trust).Outcome, "the old key afterwards");
            Check(Decide(Envelope(Payload("0.9.2"), Next), "0.9.2", trust: r.Trust).Ok, "the new key afterwards");
            Equal(0, Decide(Envelope(Payload("0.9.1"))).Trust.Retired.Count, "the current key retires nothing");
        });
        Test("key change: a later key counts only when a trusted one vouches for it", () =>
        {
            var chain = new[] { Vouch(Next, Cur), Vouch(Third, Next) };
            var r = Decide(Envelope(Payload("0.9.5"), Third, chain: chain), "0.9.5");
            Check(r.Ok && r.Trust.Retired.Contains(Pub(Cur)), "two changes later");
            Equal(ManifestOutcome.BadSignature, Decide(Envelope(Payload("0.9.5"), Third), "0.9.5").Outcome, "no chain");
            Equal(ManifestOutcome.BadSignature, Decide(Envelope(Payload("0.9.5"), Stranger, chain: new[] { Vouch(Stranger, Stranger) }), "0.9.5").Outcome, "vouched by itself");
            Equal(ManifestOutcome.BadSignature, Decide(Envelope(Payload("0.9.5"), Stranger, chain: new[] { Vouch(Third, Next), new { key = Pub(Stranger), sig = "AAAA" }, new { key = "x", sig = "!" } }), "0.9.5").Outcome, "broken entries");
            var leaked = new UpdateTrust("0.0.0", new List<string> { Pub(Cur) });
            Equal(ManifestOutcome.BadSignature, Decide(Envelope(Payload("0.9.5"), Stranger, chain: new[] { Vouch(Stranger, Cur) }), "0.9.5", trust: leaked).Outcome, "a retired key vouches for nobody");
            Equal(ManifestOutcome.BadSignature, Decide(Envelope(Payload("0.9.5"), Cur, chain: new[] { Vouch(Cur, Next) }), "0.9.5", trust: leaked).Outcome, "a retired key does not come back");
        });
        Test("no keys in the build: nothing is accepted", () =>
            Equal(ManifestOutcome.BadSignature, ManifestCheck.Decide(Envelope(Payload("0.9.1")), "0.9.1", "win", "0.9.0", UpdateIntent.Update, UpdateTrust.Fresh, "", "").Outcome, "empty keys"));
        Test("a manifest written by tools/signing/update_manifest.mjs (two key changes) is read the same way here", () =>
        {
            var r = ManifestCheck.Decide(NodeEnvelope, "0.9.5", "win", "0.9.0", UpdateIntent.Update, UpdateTrust.Fresh, NodeCurrent, NodeNext);
            Check(r.Ok && r.Manifest!.MinVersion == "0.8.20" && r.Trust.MinVersion == "0.8.20" && r.Trust.Retired.Contains(NodeCurrent), r.Log);
        });
        Test("feed against the manifest: full package and deltas by name, type, size and hash", () =>
        {
            var m = Decide(Envelope(Payload("0.9.1"))).Manifest!;
            FeedFile full = new("SystemBoost-0.9.1-full.nupkg", FullSha, 100), delta = new("SystemBoost-0.9.1-delta.nupkg", DeltaSha, 10);
            Check(PackageIntegrity.FeedProblem(m, full) == null, "same");
            foreach (var bad in new[] { full with { Sha256 = DeltaSha }, full with { Sha256 = null }, full with { Size = 101 }, full with { FileName = "other.nupkg" }, delta })
                Check(PackageIntegrity.FeedProblem(m, bad) is { Ok: false }, bad.ToString());
            Check(PackageIntegrity.DeltasSigned(m, new[] { delta }), "signed delta");
            Check(!PackageIntegrity.DeltasSigned(m, Array.Empty<FeedFile>()), "none");
            Check(!PackageIntegrity.DeltasSigned(m, new[] { delta, new FeedFile("SystemBoost-0.9.0-delta.nupkg", DeltaSha, 10) }), "an earlier version's delta is not in this manifest");
            Check(!PackageIntegrity.DeltasSigned(m, new[] { delta with { Sha256 = FullSha } }), "changed delta");
            Check(!PackageIntegrity.DeltasSigned(m, new[] { full }), "a full package as a delta");
        });
        Test("the downloaded package: the signed bytes, or rebuilt from signed deltas only", () =>
        {
            var m = Decide(Envelope(Payload("0.9.1"))).Manifest!;
            var none = new List<(string, SignatureCheck)>();
            const string f = "SystemBoost-0.9.1-full.nupkg";
            Check(PackageIntegrity.Decide(m, f, FullSha, 100, 0, none).Ok, "exact");
            Check(!PackageIntegrity.Decide(m, f, DeltaSha, 100, 0, none).Ok, "other bytes");
            Check(!PackageIntegrity.Decide(m, f, FullSha, 99, 0, none).Ok, "other size");
            Check(PackageIntegrity.Decide(m, f, DeltaSha, 99, 1, none).Ok, "rebuilt from a signed delta");
            Check(!PackageIntegrity.Decide(m, "x.nupkg", FullSha, 100, 1, none).Ok, "a name that is not in the manifest");
            foreach (var bad in new[] { SignatureCheck.Unsigned, SignatureCheck.Invalid, SignatureCheck.Missing, SignatureCheck.OtherPublisher })
                Check(!PackageIntegrity.Decide(m, f, FullSha, 100, 0, new List<(string, SignatureCheck)> { ("lib/app/SystemBoost.exe", SignatureCheck.Valid), ("lib/app/sb_helper.exe", bad) }).Ok, "code signature " + bad);
        });
        Test("file SHA-256", () =>
        {
            var p = System.IO.Path.GetTempFileName();
            try { System.IO.File.WriteAllText(p, "abc"); Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", PackageIntegrity.FileSha256(p), "sha256(abc)"); }
            finally { System.IO.File.Delete(p); }
        });
    }

    // made once with throwaway keys (the private halves were not kept)
    private const string NodeCurrent = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEuCy9aEmh9EnbWSYegvTWoI7wMgm9IlvS1t7V2X49krbysAeU0zZTrPmL1YrzAMKvRe1GicPPNnWDEPFdfZfheA==";
    private const string NodeNext = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE8MschodeBDUApiKrje7rk7sDK+YvxbLha3PM6mEIWw6PlDco5M6ItFf1ciV824IH9fWZovIKetVZ4sOWWbOuKQ==";
    private const string NodeEnvelope = """{"format":"sb-update-signed-1","alg":"ES256","keyId":"NYM3Dg5gb8YTTA==","payload":"eyJraW5kIjoic2ItdXBkYXRlLW1hbmlmZXN0IiwidmVyc2lvbiI6IjAuOS41IiwiY2hhbm5lbCI6IndpbiIsImRhdGUiOiIyMDI3LTAxLTIwVDA5OjAwOjAwWiIsIm1pblZlcnNpb24iOiIwLjguMjAiLCJmaWxlcyI6W3sibmFtZSI6IlN5c3RlbUJvb3N0LTAuOS41LWZ1bGwubnVwa2ciLCJ0eXBlIjoiZnVsbCIsInNpemUiOjUsInNoYTI1NiI6ImFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWEifV19","sig":"SPMRpj6txPdsYT2A-VAqRqDfSBuhjxJvs0jLMfhE4gmIcpAhDdJ7vKhIag9F15a9nK9zFZTYg7HUS41MuFKTWA","keys":[{"key":"MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE8MschodeBDUApiKrje7rk7sDK+YvxbLha3PM6mEIWw6PlDco5M6ItFf1ciV824IH9fWZovIKetVZ4sOWWbOuKQ==","sig":"VQBJMqcBuQu-oS-qdwzL0NC2p_AjPY-cLorKNQEgEYOydr7LvesPT-isDa9ehP4-xQA367EusWUMNy9w3c1nRQ"},{"key":"MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAERJish+tCkSfdcivKE4RzU5Zws4++DK7otG4Uouh/DdnUttDcLsKAYyFNCugA1hQePyKs9XNcNYM3Dg5gb8YTTA==","sig":"Qa7ml5fHblIiREzk4ABlXPfO60veur720LWN1dQCpRGlTVQUEj0Hg81-wUmjUpoU2IXYpBa2Yx2UCdOQXul8Fw"}]}""";
}
