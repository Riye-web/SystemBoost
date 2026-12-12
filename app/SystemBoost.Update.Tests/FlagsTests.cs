using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using SystemBoost.App.Services.Update;
using static SystemBoost.Update.Tests.T;

namespace SystemBoost.Update.Tests;

internal static class FlagsTests
{
    private static readonly ECDsa Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private static readonly ECDsa Other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private static string Pub => Convert.ToBase64String(Key.ExportSubjectPublicKeyInfo());
    private static readonly DateTime Now = new(2026, 12, 10, 3, 0, 0, DateTimeKind.Utc);

    private static string Envelope(object payload, ECDsa? key = null, string format = "sb-flags-signed-1")
    {
        var bytes = Encoding.UTF8.GetBytes(payload as string ?? JsonSerializer.Serialize(payload));
        var sig = (key ?? Key).SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return JsonSerializer.Serialize(new { format, alg = "ES256", keyId = "t", payload = Convert.ToBase64String(bytes),
                                              sig = Convert.ToBase64String(sig).TrimEnd('=').Replace('+', '-').Replace('/', '_') });
    }

    private static object Set(int rev, params object[] rules) =>
        new { kind = "sb-feature-flags", revision = rev, issued = "2026-12-10T00:00:00Z", expires = Until(DateTime.UtcNow.AddDays(180)), minAppVersion = "0.9.0", rules };
    private static string Until(DateTime t) => t.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
    private static object SetUntil(int rev, string? expires, params object[] rules) =>
        new { kind = "sb-feature-flags", revision = rev, issued = "2026-12-10T00:00:00Z", expires, minAppVersion = "0.9.0", rules };

    private static object Rule(string feature, string? from = null, string? to = null, string? rollbackTo = null, string message = "") =>
        new { id = feature, feature, from, to, rollbackTo, message };

    private static FlagSet Parse(object set) => FlagSet.Parse(JsonSerializer.Serialize(set), out _)!;

    public static void Run()
    {
        Test("a good envelope is accepted", () =>
        {
            var r = FlagsUpdate.Evaluate(Envelope(Set(1, Rule("framegen"))), 0, 0, Pub, "0.9.0");
            Check(r.Accepted, r.Message);
            Equal(1, r.Set!.Revision, "revision");
        });
        Test("wrong key, empty key, wrong format, tampered payload, wrong kind: refused", () =>
        {
            Equal(FlagsOutcome.BadSignature, FlagsUpdate.Evaluate(Envelope(Set(1), Other), 0, 0, Pub, "0.9.0").Outcome, "other key");
            Equal(FlagsOutcome.BadSignature, FlagsUpdate.Evaluate(Envelope(Set(1)), 0, 0, "", "0.9.0").Outcome, "no key in the build");
            Equal(FlagsOutcome.BadEnvelope, FlagsUpdate.Evaluate(Envelope(Set(1), format: "sb-compat-signed-1"), 0, 0, Pub, "0.9.0").Outcome, "compat format");
            var env = JsonSerializer.Deserialize<JsonElement>(Envelope(Set(1)));
            var tampered = JsonSerializer.Serialize(new { format = "sb-flags-signed-1", alg = "ES256", keyId = "t",
                payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Set(5)))), sig = env.GetProperty("sig").GetString() });
            Equal(FlagsOutcome.BadSignature, FlagsUpdate.Evaluate(tampered, 0, 0, Pub, "0.9.0").Outcome, "tampered");
            Equal(FlagsOutcome.BadSchema, FlagsUpdate.Evaluate(Envelope(new { kind = "sb-compat", revision = 3 }), 0, 0, Pub, "0.9.0").Outcome, "other kind");
            Equal(FlagsOutcome.BadEnvelope, FlagsUpdate.Evaluate("{not json", 0, 0, Pub, "0.9.0").Outcome, "garbage");
            Equal(FlagsOutcome.BadEnvelope, FlagsUpdate.Evaluate(new string('x', SignedEnvelope.MaxBytes + 1), 0, 0, Pub, "0.9.0").Outcome, "too large");
        });
        Test("revisions never go back, even after the local copy is gone", () =>
        {
            Equal(FlagsOutcome.Rollback, FlagsUpdate.Evaluate(Envelope(Set(2)), 3, 3, Pub, "0.9.0").Outcome, "older than current");
            Equal(FlagsOutcome.Rollback, FlagsUpdate.Evaluate(Envelope(Set(2)), 0, 3, Pub, "0.9.0").Outcome, "older than highest seen");
            Equal(FlagsOutcome.NotNewer, FlagsUpdate.Evaluate(Envelope(Set(3)), 3, 3, Pub, "0.9.0").Outcome, "same");
        });
        Test("a file for newer apps is not used", () =>
        {
            var set = new { kind = "sb-feature-flags", revision = 1, minAppVersion = "1.0.0", rules = Array.Empty<object>() };
            Equal(FlagsOutcome.NeedsNewerApp, FlagsUpdate.Evaluate(Envelope(set), 0, 0, Pub, "0.9.0").Outcome, "min app");
        });
        Test("broken rules make the whole file unusable", () =>
        {
            Check(FlagSet.Parse(JsonSerializer.Serialize(Set(1, Rule("framegen", from: "nine"))), out _) == null, "bad from");
            Check(FlagSet.Parse(JsonSerializer.Serialize(Set(1, new { feature = "" })), out _) == null, "no feature");
            Check(FlagSet.Parse(JsonSerializer.Serialize(new { kind = "sb-feature-flags", revision = 0 }), out _) == null, "revision 0");
        });
        Test("rules apply to their versions only", () =>
        {
            var set = Parse(Set(1, Rule("framegen", "0.9.1", "0.9.2", message: "fg off"), Rule("upscaling", to: "0.9.0"), Rule("capture.dxgi", from: "0.9.3")));
            Equal("fg off", new FlagView(set, "0.9.1").OffReason("framegen"), "0.9.1 fg");
            Equal("fg off", new FlagView(set, "0.9.2-beta.1").OffReason("framegen"), "0.9.2-beta.1 is inside 0.9.1..0.9.2");
            Check(new FlagView(set, "0.9.0").OffReason("framegen") == null, "0.9.0 fg on");
            Check(new FlagView(set, "0.9.0").OffReason("upscaling") != null, "0.9.0 upscaling off");
            Check(new FlagView(set, "0.9.1").OffReason("upscaling") == null, "0.9.1 upscaling on");
            Check(new FlagView(set, "1.0.0").OffReason("capture.dxgi") != null, "open-ended from");
        });
        Test("a whole-version switch turns every feature off and may offer an older version", () =>
        {
            var set = Parse(Set(1, Rule("app", "0.9.1", "0.9.1", rollbackTo: "0.9.0", message: "문제가 있어요")));
            var v = new FlagView(set, "0.9.1");
            Equal("문제가 있어요", v.AppBlocked, "blocked");
            Equal("0.9.0", v.RollbackTo, "rollback to");
            foreach (var f in RemoteFeature.Known) Check(v.OffReason(f) != null, f + " off");
            Check(new FlagView(set, "0.9.2").AppBlocked == null, "other version untouched");
        });
        Test("rollbackTo never points at a newer or equal version", () =>
        {
            var set = Parse(Set(1, Rule("app", rollbackTo: "0.9.5")));
            Check(new FlagView(set, "0.9.1").RollbackTo == null, "newer target ignored");
        });
        Test("switches never turn on what this build has off; unknown features are ignored", () =>
        {
            var v = new FlagView(Parse(Set(1, Rule("raytracing"), Rule("upscaling"))), "0.9.0");
            Check(!v.Allowed("framegen", localBuildAllows: false), "local off stays off");
            Check(v.Allowed("framegen", localBuildAllows: true), "framegen on");
            Check(!v.Allowed("upscaling", true), "upscaling off");
            Check(!v.Off.ContainsKey("raytracing"), "unknown ignored");
            Check(!FlagView.None.Allowed("framegen", false), "no file: local off still off");
        });
        Test("default message when the seller wrote none", () =>
        {
            var v = new FlagView(Parse(Set(1, Rule("measure"))), "0.9.0");
            Check(v.OffReason("measure")!.Contains("실제 게임 측정"), v.OffReason("measure")!);
        });

        Test("a file that is over, or does not say until when, is refused", () =>
        {
            FlagsOutcome O(object set, DateTime now) => FlagsUpdate.Evaluate(Envelope(set), 0, 0, Pub, "0.9.0", now).Outcome;
            var set = SetUntil(1, "2026-12-20T00:00:00Z", Rule("framegen"));
            Equal(FlagsOutcome.Accepted, O(set, Now), "before");
            Equal(FlagsOutcome.Accepted, O(set, new DateTime(2026, 12, 19, 23, 59, 59, DateTimeKind.Utc)), "the last second");
            Equal(FlagsOutcome.Expired, O(set, new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc)), "from that moment");
            Equal(FlagsOutcome.Expired, O(SetUntil(1, null, Rule("framegen")), Now), "no expires");
            foreach (var bad in new[] { "soon", "2026-12-20", "2026-13-40T00:00:00Z" }) Equal(FlagsOutcome.BadSchema, O(SetUntil(1, bad), Now), bad);
        });
        Test("a switch ends by itself while the app runs, and the build's own choice is back: never more than that", () =>
        {
            var now = Now;
            var v = new FlagView(Parse(SetUntil(1, "2026-12-20T00:00:00Z", Rule("framegen"), Rule("app", rollbackTo: "0.8.0"))), "0.9.0", () => now);
            Check(v.OffReason("framegen") != null && v.AppBlocked != null && v.RollbackTo == "0.8.0" && v.Off.Count == 2, "on time");
            now = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);
            Check(v.OffReason("framegen") == null && v.OffReason("measure") == null && v.AppBlocked == null && v.RollbackTo == null && v.Off.Count == 0, "over");
            Check(v.Allowed("framegen", true) && !v.Allowed("framegen", false), "the build decides, also against it");
            Check(new FlagView(Parse(SetUntil(1, null, Rule("framegen"))), "0.9.0").OffReason("framegen") == null, "no expires");
            Check(!FlagView.None.Allowed("framegen", false) && FlagView.None.Allowed("framegen", true), "no file at all");
        });
        Test("an old file sent to a new installation: below the build's floor it is refused", () =>
        {
            Equal(FlagsOutcome.Rollback, FlagsUpdate.Evaluate(Envelope(Set(4)), 0, 0, Pub, "0.9.0", Now, minRevision: 5).Outcome, "below");
            Check(FlagsUpdate.Evaluate(Envelope(Set(5)), 0, 0, Pub, "0.9.0", Now, minRevision: 5).Accepted, "at the floor");
            Check(FlagSet.MinRevision >= 1, "a floor is set");
        });
        Test("sync: a file that is over is not stored, and the kept one is not used once it is over", () =>
        {
            var o = Run(FlagSet.Empty, FlagsSyncState.Fresh, _ => new FlagsFetched(200, "\"r9\"", Envelope(SetUntil(9, "2026-12-01T00:00:00Z", Rule("framegen")))));
            Check(!o.Changed && o.EnvelopeToKeep == null && o.State.HighestSeen == 0 && o.State.ETag == null, o.Log);
            var dir = Path.Combine(Path.GetTempPath(), "sbflags-" + Guid.NewGuid().ToString("N"));
            try
            {
                var f = new UpdateFiles(dir);
                f.WriteText("flags.json", Envelope(SetUntil(5, "2026-12-01T00:00:00Z", Rule("framegen"))));
                var (set, log) = f.LoadFlags(Pub, "0.9.0");
                Check(set.Revision == 0 && log.Contains("기한"), log);
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        });

        Test("sync: once a day, a clock set back counts as due", () =>
        {
            Check(FlagsSync.Due(FlagsSyncState.Fresh, Now), "never checked");
            var s = FlagsSyncState.Fresh with { LastCheckUtc = Now };
            Check(!FlagsSync.Due(s, Now.AddHours(23)), "23 h");
            Check(FlagsSync.Due(s, Now.AddHours(24)), "24 h");
            Check(FlagsSync.Due(s, Now.AddHours(-1)), "clock back");
        });
        Test("sync: emergency switch applies at the next fetch; ETag sent and kept", () =>
        {
            string? sent = "unset";
            var env = Envelope(Set(4, Rule("framegen", message: "긴급")));
            var o = Run(FlagSet.Empty, FlagsSyncState.Fresh with { ETag = "\"r3\"", HighestSeen = 3 }, e => { sent = e; return new FlagsFetched(200, "\"r4\"", env); });
            Equal("\"r3\"", sent, "If-None-Match");
            Check(o.Changed && o.EnvelopeToKeep == env, "changed");
            Equal("긴급", new FlagView(o.Set, "0.9.0").OffReason("framegen"), "applied");
            Equal("\"r4\"", o.State.ETag, "etag kept");
            Equal(4, o.State.HighestSeen, "highest");
        });
        Test("sync: 304, 404, network failure and server errors keep the last valid switches", () =>
        {
            var cur = Parse(Set(2, Rule("upscaling")));
            var st = FlagsSyncState.Fresh with { ETag = "\"r2\"", HighestSeen = 2 };
            foreach (var (status, body) in new[] { (304, (string?)null), (404, null), (0, null), (500, "oops") })
            {
                var o = Run(cur, st, _ => status == 0 ? throw new IOException("offline") : new FlagsFetched(status, null, body));
                Check(!o.Changed && ReferenceEquals(o.Set, cur), $"{status}: kept");
                Equal("\"r2\"", o.State.ETag, $"{status}: etag");
                Equal(Now, o.State.LastCheckUtc, $"{status}: checked");
            }
        });
        Test("sync: a refused file keeps the switches and never stores its ETag", () =>
        {
            var cur = Parse(Set(2, Rule("upscaling")));
            var o = Run(cur, FlagsSyncState.Fresh with { ETag = "\"r2\"", HighestSeen = 2 }, _ => new FlagsFetched(200, "\"evil\"", Envelope(Set(9), Other)));
            Check(!o.Changed && ReferenceEquals(o.Set, cur), "kept");
            Equal("\"r2\"", o.State.ETag, "etag not replaced");
            Check(o.Log.Contains("쓰지 않았어요"), o.Log);
        });
        Test("files: the kept envelope is used at start only while it verifies", () =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "sbflags-" + Guid.NewGuid().ToString("N"));
            try
            {
                var f = new UpdateFiles(dir);
                Equal(0, f.LoadFlags(Pub, "0.9.0").set.Revision, "nothing kept");
                f.WriteText("flags.json", Envelope(Set(5, Rule("framegen"))));
                Equal(5, f.LoadFlags(Pub, "0.9.0").set.Revision, "kept and valid");
                var edited = File.ReadAllText(Path.Combine(dir, "flags.json")).Replace("\"sig\":\"", "\"sig\":\"AA");
                f.WriteText("flags.json", edited);
                var (set, log) = f.LoadFlags(Pub, "0.9.0");
                Equal(0, set.Revision, "edited copy ignored");
                Check(log.Length > 0, "and logged");
                for (int i = 0; i < UpdateFiles.HistoryKeep + 20; i++) f.Log("t", "line " + i);
                Equal(UpdateFiles.HistoryKeep, f.History().Count, "history trimmed");
                Check(f.History().Last().Contains("line " + (UpdateFiles.HistoryKeep + 19)), "newest kept");
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        });
        Test("tools/flags/sign_flags.mjs output verifies here (same bytes as the app reads)", () => SignToolRoundTrip());
    }

    private static FlagsSync.Outcome Run(FlagSet cur, FlagsSyncState st, Func<string?, FlagsFetched> f) =>
        FlagsSync.RunAsync(cur, st, e => Task.FromResult(f(e)), Pub, "0.9.0", Now).GetAwaiter().GetResult();

    private static void SignToolRoundTrip()
    {
        string? repo = null;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "tools", "flags", "sign_flags.mjs"))) { repo = d.FullName; break; }
        if (repo == null) throw new CheckFailed("tools/flags/sign_flags.mjs not found");
        var dir = Path.Combine(Path.GetTempPath(), "sbsign-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var keyFile = Path.Combine(dir, "k.pem");
            File.WriteAllText(keyFile, Key.ExportPkcs8PrivateKeyPem());
            var input = Path.Combine(dir, "f.json");
            File.WriteAllText(input, JsonSerializer.Serialize(Set(7, Rule("app", "0.9.1", "0.9.1", "0.9.0", "되돌려 주세요"))));
            var output = Path.Combine(dir, "out.json");
            var psi = new ProcessStartInfo("node") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in new[] { Path.Combine(repo, "tools", "flags", "sign_flags.mjs"), input, "--key", keyFile, "--out", output }) psi.ArgumentList.Add(a);
            Process? p;
            try { p = Process.Start(psi); }
            catch (System.ComponentModel.Win32Exception) { Console.WriteLine("      (node not installed: round trip not run)"); return; }
            p!.WaitForExit(30000);
            if (p.ExitCode != 0) throw new CheckFailed("sign_flags.mjs: " + p.StandardError.ReadToEnd());
            var r = FlagsUpdate.Evaluate(File.ReadAllText(output), 0, 0, Pub, "0.9.1");
            Check(r.Accepted, r.Message);
            Equal("0.9.0", new FlagView(r.Set!, "0.9.1").RollbackTo, "rollbackTo");
        }
        finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
    }
}
