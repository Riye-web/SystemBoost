using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace SystemBoost.UpdateFlow.Tests;

internal static class Tests
{
    private static int _passed, _failed;
    private static string _top = "";
    private static readonly ECDsa Key = ECDsa.Create(ECCurve.NamedCurves.nistP256), Spare = ECDsa.Create(ECCurve.NamedCurves.nistP256), Stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }
    private static void Equal(object? want, object? got, string what) { if (!Equals(want, got)) throw new Exception($"{what}: expected {want}, got {got}"); }
    private static string Pub(ECDsa k) => Convert.ToBase64String(k.ExportSubjectPublicKeyInfo());
    private static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    // ------------------------------------------------------------ packages, feeds, manifests
    private static byte[] Package(string version, string extra = "")
    {
        var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, true))
        {
            void Add(string n, string t) { using var s = new StreamWriter(z.CreateEntry(n).Open()); s.Write(t); }
            Add("SystemBoost.nuspec", Spec(version));
            Add("lib/app/SystemBoost.exe", "pretend app " + version + extra);
            Add("lib/app/sb_helper.exe", "pretend helper");
        }
        return m.ToArray();
    }

    private static string Spec(string version) =>
        $"<?xml version=\"1.0\"?><package xmlns=\"http://schemas.microsoft.com/packaging/2010/07/nuspec.xsd\"><metadata><id>SystemBoost</id><title>SystemBoost</title><description>x</description><authors>x</authors><version>{version}</version><channel>win</channel><mainExe>SystemBoost.UpdateFlow.Tests.exe</mainExe><os>win</os><rid>win</rid></metadata></package>";

    private static string Name(string version) => $"SystemBoost-{version}-full.nupkg";
    private static string Manifest(string version, byte[] package, ECDsa? key = null, string channel = "win", string min = "0.8.14", string? says = null)
    {
        var p = JsonSerializer.SerializeToUtf8Bytes(new { kind = "sb-update-manifest", version = says ?? version, channel, date = "2027-01-01T00:00:00Z", minVersion = min,
                                                           files = new[] { new { name = Name(version), type = "full", size = package.Length, sha256 = Sha(package).ToLowerInvariant() } } });
        var sig = (key ?? Key).SignData(p, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return JsonSerializer.Serialize(new { format = "sb-update-signed-1", alg = "ES256", keyId = "t", payload = Convert.ToBase64String(p), sig = Convert.ToBase64String(sig).TrimEnd('=').Replace('+', '-').Replace('/', '_'), keys = Array.Empty<object>() });
    }

    private sealed record Rel(string Version, byte[] Package, string? Signed, byte[]? FeedSays = null);

    private static byte[] FeedJson(params Rel[] rels) => JsonSerializer.SerializeToUtf8Bytes(new { Assets = rels.Select(r => new {
        PackageId = "SystemBoost", r.Version, Type = "Full", FileName = Name(r.Version), SHA1 = Convert.ToHexString(SHA1.HashData(r.FeedSays ?? r.Package)), SHA256 = Sha(r.FeedSays ?? r.Package), Size = (r.FeedSays ?? r.Package).Length }) });

    // ------------------------------------------------------------ one pretend installation
    private sealed class Pc
    {
        private static int _n;
        public readonly string Root = Path.Combine(_top, "pc" + ++_n), Version;
        public string Data => Path.Combine(Root, "testdata");
        public string Feed => Path.Combine(Root, "feed");
        public string Packages => Path.Combine(Root, "packages");
        public readonly Dictionary<string, string?> Env = new();

        public Pc(string version, params Rel[] feed)
        {
            Version = version;
            foreach (var d in new[] { "current", "packages", "testdata", "feed" }) Directory.CreateDirectory(Path.Combine(Root, d));
            foreach (var f in Directory.GetFiles(AppContext.BaseDirectory)) { File.Copy(f, Path.Combine(Root, "current", Path.GetFileName(f))); File.Copy(f, Path.Combine(Root, Path.GetFileName(f))); }
            File.Move(Path.Combine(Root, "SystemBoost.UpdateFlow.Tests.exe"), Path.Combine(Root, "Update.exe"));
            File.WriteAllText(Path.Combine(Root, "current", "sq.version"), Spec(version));
            File.WriteAllBytes(Path.Combine(Packages, Name(version)), Package(version));
            foreach (var r in feed) { File.WriteAllBytes(Path.Combine(Feed, Name(r.Version)), r.Package); if (r.Signed != null) File.WriteAllText(Path.Combine(Feed, $"SystemBoost-{r.Version}-update.json"), r.Signed); }
            File.WriteAllBytes(Path.Combine(Feed, "releases.win.json"), FeedJson(feed));
            Env["SB_UPDATE_FEED"] = Feed;
        }

        public (int code, string text) Start(string what, string answer = "")
        {
            var i = new ProcessStartInfo(Path.Combine(Root, "current", "SystemBoost.UpdateFlow.Tests.exe")) { RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, UseShellExecute = false, CreateNoWindow = true };
            foreach (var (k, v) in new Dictionary<string, string?>(Env) { ["SB_FLOW_DO"] = what, ["SB_FLOW_ANSWER"] = answer, ["SB_FLOW_DATA"] = Data, ["SB_FLOW_Current"] = Pub(Key), ["SB_FLOW_Next"] = Pub(Spare) }) i.Environment[k] = v ?? "";
            using var p = Process.Start(i)!;
            var err = p.StandardError.ReadToEndAsync();
            var text = p.StandardOutput.ReadToEnd();
            Check(p.WaitForExit(120_000), what + " did not end");
            return (p.ExitCode, text + err.Result);
        }

        /// What Update.exe was told to apply (it is started as the app ends; waits a moment for it).
        public string Applied(bool expected)
        {
            var f = Path.Combine(Root, "update-calls.txt");
            for (int i = 0; i < (expected ? 100 : 10) && !File.Exists(f); i++) Thread.Sleep(100);
            Thread.Sleep(50);
            return File.Exists(f) ? File.ReadAllText(f) : "";
        }

        public string Saved(string name) { var f = Path.Combine(Data, name); return File.Exists(f) ? File.ReadAllText(f) : ""; }
        public bool Has(string version) => File.Exists(Path.Combine(Packages, Name(version)));
    }

    private static void Test(string name, Action body)
    {
        try { body(); _passed++; Console.WriteLine("ok    " + name); }
        catch (Exception e) { _failed++; Console.WriteLine("FAIL  " + name + ": " + e.Message); }
    }

    private static void Refused(string name, Rel r, string says, string installed = "0.9.0", Action<Pc>? with = null) => Test(name, () =>
    {
        var pc = new Pc(installed, r);
        with?.Invoke(pc);
        var (_, text) = pc.Start("check");
        Check(text.Contains("\"State\":\"Failed\"") && text.Contains(Json(says)), text);
        Equal("", pc.Applied(false), "Update.exe");
        Check(!pc.Has(r.Version), "the package was left in the packages folder");
        pc.Start("idle");   // Velopack applies a newer package it finds there by itself at the next start
        Equal("", pc.Applied(false), "Update.exe at the next start");
    });

    private static string Json(string s) => JsonSerializer.Serialize(s).Trim('"');

    public static int Run()
    {
        if (!OperatingSystem.IsWindows()) { Console.WriteLine("skip  Windows only (a Velopack installation)"); Console.WriteLine("0 passed, 0 failed"); return 0; }
        _top = Path.Combine(Path.GetTempPath(), "sb-flow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_top);
        try { All(); }
        finally { for (int i = 0; i < 20; i++) try { Directory.Delete(_top, true); break; } catch (Exception) { Thread.Sleep(250); } }
        Console.WriteLine($"{_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static void All()
    {
        byte[] p90 = Package("0.9.0"), p91 = Package("0.9.1"), p22 = Package("0.8.22"), evil = Package("0.9.1", " changed");

        // ---- updates
        Test("a signed update is downloaded and applied when the app closes", () =>
        {
            var pc = new Pc("0.9.0", new Rel("0.9.1", p91, Manifest("0.9.1", p91, min: "0.9.0")));
            var (_, text) = pc.Start("background");
            Check(text.Contains("\"State\":\"Ready\""), text);
            Check(pc.Applied(true).Contains(Name("0.9.1")), "Update.exe: " + pc.Applied(false));
            Check(pc.Saved("update/trust.json").Contains("0.9.0"), "the minimum is remembered");
            Check(File.Exists(Path.Combine(pc.Root, "rollback", Name("0.9.0"))), "the running version was kept for going back");
        });
        Test("not signed yet: waits quietly, says so when asked, downloads nothing", () =>
        {
            var pc = new Pc("0.9.0", new Rel("0.9.1", p91, null));
            Check(pc.Start("background").text.Contains("\"State\":\"Idle\""), "background");
            var (_, text) = pc.Start("check");
            Check(text.Contains(Json("기다리고 있어요")) && !pc.Has("0.9.1"), text);
            Equal("", pc.Applied(false), "Update.exe");
            File.WriteAllText(Path.Combine(pc.Feed, "SystemBoost-0.9.1-update.json"), Manifest("0.9.1", p91));
            Check(pc.Start("background").text.Contains("\"State\":\"Ready\"") && pc.Applied(true).Contains(Name("0.9.1")), "signed later: installed");
        });
        const string wrong = "서명이 맞지 않아서";
        Refused("signed by a stranger", new Rel("0.9.1", p91, Manifest("0.9.1", p91, Stranger)), wrong);
        Refused("the manifest of another version", new Rel("0.9.1", p91, Manifest("0.9.1", p91, says: "0.9.0")), wrong);
        Refused("the manifest of another channel", new Rel("0.9.1", p91, Manifest("0.9.1", p91, channel: "win-beta")), wrong);
        Refused("a manifest with one letter changed", new Rel("0.9.1", p91, Manifest("0.9.1", p91).Replace("\"payload\":\"e", "\"payload\":\"f")), wrong);
        Refused("package and feed changed together, the true manifest", new Rel("0.9.1", evil, Manifest("0.9.1", p91)), "판매자가 서명한 것과 달라서 받지 않았어요");   // before the download, not after it
        Refused("the package changed, feed and manifest true", new Rel("0.9.1", evil, Manifest("0.9.1", p91), FeedSays: p91), "확인하지 못했어요");
        Refused("a build with code signing: a well signed list, but programs without their code signature (checked after the download)",
                new Rel("0.9.1", p91, Manifest("0.9.1", p91)), "코드 서명을 확인하지 못해", with: pc => pc.Env["SB_FLOW_SIGNED"] = "1");
        Test("an older version offered from outside, well signed: not an update", () =>
        {
            var pc = new Pc("0.9.1", new Rel("0.9.0", p90, Manifest("0.9.0", p90)));
            Check(pc.Start("check").text.Contains("\"State\":\"UpToDate\""), "up to date"); Equal("", pc.Applied(false), "Update.exe");
        });
        Test("an update signed with the spare key retires the first key on this PC", () =>
        {
            var pc = new Pc("0.9.0", new Rel("0.9.1", p91, Manifest("0.9.1", p91, Spare)));
            Check(pc.Start("check").text.Contains("\"State\":\"Ready\""), "accepted");
            var p92 = Package("0.9.2");
            File.Delete(Path.Combine(pc.Packages, Name("0.9.1")));
            File.WriteAllBytes(Path.Combine(pc.Feed, Name("0.9.2")), p92); File.WriteAllText(Path.Combine(pc.Feed, "SystemBoost-0.9.2-update.json"), Manifest("0.9.2", p92));
            File.WriteAllBytes(Path.Combine(pc.Feed, "releases.win.json"), FeedJson(new Rel("0.9.2", p92, null)));
            var (_, text) = pc.Start("check");
            Check(text.Contains(Json(wrong)) && !pc.Has("0.9.2"), text);
        });

        // ---- GitHub
        var signed = new Rel("0.9.1", p91, Manifest("0.9.1", p91));
        Github("a signed release on GitHub", "0.9.0", 404, signed, t => t.Contains("\"State\":\"Ready\""), Name("0.9.1"));
        Github("a release on GitHub without a signature", "0.9.0", 404, signed with { Signed = null }, t => t.Contains(Json("기다리고 있어요")), "");
        Github("one repository does not answer, the other has nothing: not \"up to date\"", "0.9.0", 500, null, t => t.Contains("\"State\":\"Failed\"") && !t.Contains("UpToDate"), "");
        Github("one repository does not answer, the other has the update", "0.9.0", 500, signed, t => t.Contains("\"State\":\"Ready\""), Name("0.9.1"));
        Github("both answer and have nothing newer: up to date", "0.9.1", 404, signed, t => t.Contains("\"State\":\"UpToDate\""), "");

        // ---- going back
        void Known(Pc pc) { pc.Env["SB_FLOW_0822_SIZE"] = p22.Length.ToString(); pc.Env["SB_FLOW_0822_SHA"] = Sha(p22).ToLowerInvariant(); }
        Pc From0822(byte[] package)
        {
            var pc = new Pc("0.9.0", new Rel("0.8.22", package, null));
            Known(pc);
            File.WriteAllText(Path.Combine(pc.Data, "eula.json"), "{\"Version\":\"2026-12-05\",\"AcceptedAt\":\"2026-12-06T10:00:00+09:00\",\"AppVersion\":\"0.8.22\"}");   // all 0.8.22 leaves
            return pc;
        }
        Test("0.8.22 to 0.9.0, three failed starts: asks, says automatic updates stop, and goes back to the unsigned 0.8.22", () =>
        {
            var pc = From0822(p22);
            for (int i = 0; i < 2; i++) { var (code, t) = pc.Start("crash"); Check(code == 3 && !t.Contains("ASKED"), $"start {i + 1}: {code} {t}"); }
            var (_, text) = pc.Start("crash", "yes");
            Check(text.Contains("ASKED") && text.Contains("0.8.22(으)로 되돌릴까요") && text.Contains("자동 업데이트 확인이 꺼져요") && text.Contains("다시 켜 주세요"), text);
            Check(pc.Applied(true).Contains(Name("0.8.22")), "Update.exe: " + pc.Applied(false) + text);
            Check(pc.Saved("update.json").Contains("\"Auto\":false"), pc.Saved("update.json"));
        });
        Test("the same, answered no: stays, is not asked again", () =>
        {
            var pc = From0822(p22);
            for (int i = 0; i < 2; i++) pc.Start("crash");
            Check(pc.Start("crash", "no").text.Contains("ASKED"), "asked"); Check(!pc.Start("crash", "yes").text.Contains("ASKED"), "asked again");
            Equal("", pc.Applied(false), "Update.exe");
        });
        Test("the same, but the 0.8.22 offered is not the published one: not installed, and said so", () =>
        {
            var pc = From0822(Package("0.8.22", " changed"));
            for (int i = 0; i < 2; i++) pc.Start("crash");
            var (_, text) = pc.Start("crash", "yes");
            Check(text.Contains("TOLD") && !pc.Has("0.8.22"), text); Equal("", pc.Applied(false), "Update.exe");
        });
        Test("Settings offers the same version", () => Check(From0822(p22).Start("target").text.Contains("TARGET 0.8.22"), "target"));
        Test("a first install has nothing to go back to", () => Check(new Pc("0.9.0").Start("target").text.Replace("\r", "").Contains("TARGET \n"), "target"));
        Test("back to a signed version from the feed; not to an unsigned, newer or too old one", () =>
        {
            var pc = new Pc("0.9.1", new Rel("0.9.0", p90, Manifest("0.9.0", p90)));
            Check(pc.Start("rollback 0.9.2").text.Contains("새로워요"), "newer"); Check(pc.Start("rollback 0.8.13").text.Contains("오래된"), "below the minimum");
            Equal("", pc.Applied(false), "Update.exe");
            pc.Start("rollback 0.9.0");
            Check(pc.Applied(true).Contains(Name("0.9.0")), "Update.exe"); Check(pc.Saved("update.json").Contains("\"Auto\":true") && pc.Saved("update.json").Contains("\"SkipVersion\":\"0.9.1\""), pc.Saved("update.json"));
            var no = new Pc("0.9.1", new Rel("0.9.0", p90, null));
            no.Start("rollback 0.9.0"); Equal("", no.Applied(false), "unsigned");
        });
        Test("back to the package this PC kept, without any feed", () =>
        {
            var pc = new Pc("0.9.0", new Rel("0.9.1", p91, Manifest("0.9.1", p91)));
            pc.Start("check"); Check(pc.Applied(true).Length > 0, "updated");
            File.Delete(Path.Combine(pc.Root, "update-calls.txt")); Directory.Delete(pc.Feed, true); Directory.CreateDirectory(pc.Feed);
            File.Delete(Path.Combine(pc.Packages, Name("0.9.0"))); File.WriteAllText(Path.Combine(pc.Root, "current", "sq.version"), Spec("0.9.1"));
            pc.Start("rollback 0.9.0"); Check(pc.Applied(true).Contains(Name("0.9.0")), "Update.exe");
        });
        Test("a minimum learned from a signed update also holds for going back", () =>
        {
            var pc = new Pc("0.9.1", new Rel("0.9.0", p90, Manifest("0.9.0", p90)));
            Directory.CreateDirectory(Path.Combine(pc.Data, "update")); File.WriteAllText(Path.Combine(pc.Data, "update", "trust.json"), "{\"MinVersion\":\"0.9.1\",\"Retired\":[]}");
            Check(pc.Start("rollback 0.9.0").text.Contains("오래된"), "refused"); Equal("", pc.Applied(false), "Update.exe");
        });
    }

    /// Two repositories: the first answers `first` (404: not there, 500: broken), the second has `release` or is not there.
    private static void Github(string name, string installed, int first, Rel? release, Func<string, bool> good, string applied) => Test(name, () =>
    {
        // Velopack drops the port of a server that is not github.com, so the pretend one is reached as an HTTP proxy
        const string at = "http://sb-github.invalid";
        var web = new TcpListener(IPAddress.Loopback, 0); web.Start();
        var files = new Dictionary<string, byte[]>();
        if (release != null) { files["releases.win.json"] = FeedJson(release); files[Name(release.Version)] = release.Package; if (release.Signed != null) files[$"SystemBoost-{release.Version}-update.json"] = Encoding.UTF8.GetBytes(release.Signed); }
        var t = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var c = web.AcceptTcpClient(); using var s = c.GetStream();
                    var r = new StreamReader(s); var path = new Uri(r.ReadLine()!.Split(' ')[1]).AbsolutePath; while (r.ReadLine() is { Length: > 0 }) { }
                    byte[]? body = null; int code = 404;
                    if (path.Contains("/repos/o/first/")) code = first;
                    else if (path.Contains("/repos/o/second/releases") && release != null)
                        body = JsonSerializer.SerializeToUtf8Bytes(new[] { new { name = "v" + release.Version, tag_name = "v" + release.Version, prerelease = false, published_at = "2027-01-01T00:00:00Z",
                            assets = files.Keys.Select(n => new { name = n, url = $"{at}/file/{n}", browser_download_url = $"{at}/file/{n}", content_type = "application/octet-stream" }) } });
                    else if (path.StartsWith("/file/")) files.TryGetValue(Uri.UnescapeDataString(path[6..]), out body);
                    s.Write(Encoding.ASCII.GetBytes($"HTTP/1.1 {(body != null ? 200 : code)} x\r\nContent-Length: {body?.Length ?? 0}\r\nConnection: close\r\n\r\n")); s.Write(body ?? Array.Empty<byte>());
                }
                catch (SocketException) { return; } catch (Exception) { }
            }
        }) { IsBackground = true };
        t.Start();
        var pc = new Pc(installed);
        pc.Env["SB_UPDATE_FEED"] = ""; pc.Env["SB_FLOW_GITHUB"] = $"{at}/o/first {at}/o/second"; pc.Env["http_proxy"] = $"http://127.0.0.1:{((IPEndPoint)web.LocalEndpoint).Port}"; pc.Env["no_proxy"] = "";
        var (_, text) = pc.Start("check");
        web.Stop();
        Check(good(text), text + pc.Saved("update/history.log"));
        if (applied.Length > 0) Check(pc.Applied(true).Contains(applied), "Update.exe"); else Equal("", pc.Applied(false), "Update.exe");
    });
}
