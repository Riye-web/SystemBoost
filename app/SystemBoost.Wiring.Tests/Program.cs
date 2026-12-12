// The rules have tests of their own (GameCompat.Tests, Update.Tests, Account.Tests). These check that the real app
// classes ask them: FrameGenEngine.Start and SetMode ask protection mode and the remote switches, the boosts leave an
// anti-cheat alone also when the list does not name it, and License believes
// no key the shop did not sign and gives up a key the server calls revoked.
// FrameGenEngine starts a real process. Here that is a copy of this program (StandIn) at the engine's path, which
// writes down how it was started and what it was told, and captures and draws nothing. No window is shown, no game is
// needed, no request leaves the PC (the licence server is answered by a stub).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using SystemBoost.App.Services;
using SystemBoost.App.Services.GameCompat;
using SystemBoost.App.Services.Update;

namespace SystemBoost.Wiring.Tests;

internal static class Program
{
    public static int Main(string[] args)
    {
        // Started as the engine: nothing of the app may be touched here (its files are not next to this copy).
        if (args.Contains("--hwnd")) return StandIn.Run(args);
        return Tests.Run();
    }
}

/// What FrameGenEngine starts instead of sb_framegen.exe.
internal static class StandIn
{
    public const string Log = "standin.log";

    public static int Run(string[] args)
    {
        var log = Path.Combine(AppContext.BaseDirectory, Log);
        void Write(string line)
        {
            using var f = new FileStream(log, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            f.Write(Encoding.UTF8.GetBytes(line + "\n"));
        }
        Write("start " + string.Join(" ", args));
        Console.WriteLine("{\"type\":\"alive\"}");
        while (Console.ReadLine() is { } line)
        {
            Write("told " + line);
            if (line == "quit") break;
        }
        Write("end");
        return 0;
    }
}

internal static class Tests
{
    private static int _passed, _failed;

    private static void Test(string name, Action body)
    {
        try { body(); _passed++; Console.WriteLine("ok    " + name); }
        catch (Exception e) { _failed++; Console.WriteLine($"FAIL  {name}: {(e is TargetInvocationException { InnerException: { } i } ? i : e).Message}"); }
    }

    private static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }

    private static string EngineDir => Path.GetDirectoryName(Platform.EnginePath)!;
    private static string LogFile => Path.Combine(EngineDir, StandIn.Log);

    private static string[] Lines()
    {
        if (!File.Exists(LogFile)) return Array.Empty<string>();
        using var f = new FileStream(LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var r = new StreamReader(f);
        return r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    private static bool Wait(Func<bool> done, int ms = 8000)
    {
        var t = Stopwatch.StartNew();
        while (t.ElapsedMilliseconds < ms)
        {
            Dispatcher.UIThread.RunJobs();
            if (done()) return true;
            Thread.Sleep(20);
        }
        return done();
    }

    public static int Run()
    {
        if (!OperatingSystem.IsWindows()) { Console.WriteLine("Windows only"); return 0; }
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "portable.txt"), "");   // settings next to this program, never the user's
        var data = Platform.DataDir;
        Check(data.StartsWith(AppContext.BaseDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase), "the data folder is this test's own: " + data);
        Directory.Delete(data, true);
        InstallStandIn();

        Engine();
        Boosts();
        Licence();

        Console.WriteLine($"{_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static void InstallStandIn()
    {
        Directory.CreateDirectory(EngineDir);
        var me = Path.Combine(AppContext.BaseDirectory, "SystemBoost.Wiring.Tests");
        File.Copy(me + ".exe", Platform.EnginePath, true);
        foreach (var ext in new[] { ".dll", ".runtimeconfig.json" }) File.Copy(me + ext, Path.Combine(EngineDir, "SystemBoost.Wiring.Tests" + ext), true);
    }

    // ---------------------------------------------------------------- the two gates of an engine start
    private static int _revision = 1_000_000;

    /// The list in use, with an emergency block on one feature of every game (null: the shipped list without one).
    private static void BlockInList(string? feature)
    {
        var json = GameCompatGuard.ShippedJson()!;
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var o = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value);
        o["revision"] = ++_revision;
        o["emergency"] = feature == null ? Array.Empty<object>()
            : new object[] { new Dictionary<string, string> { ["id"] = "test-block", ["game"] = "*", ["feature"] = feature, ["reason"] = "시험용 긴급 차단", ["from"] = "2026-12-11" } };
        var db = CompatDb.Load(System.Text.Json.JsonSerializer.Serialize(o));
        Check(db.LoadError.Length == 0 && db.Emergency.Count == (feature == null ? 0 : 1), "the test list loads: " + db.LoadError);
        typeof(GameCompatGuard).GetMethod("Replace", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object[] { db });
        Check(ReferenceEquals(GameCompatGuard.Db, db), "the test list is in use");
    }

    /// The remote switches in force (none: no feature named).
    private static void SwitchOff(params string[] features)
    {
        var t = typeof(RemoteSwitches);
        void Set(string name, object? v) => (t.GetField(name, BindingFlags.NonPublic | BindingFlags.Static) ?? throw new Exception("RemoteSwitches has no " + name)).SetValue(null, v);
        Set("_loaded", true);
        Set("_set", new FlagSet(1, "", "0.0.0", features.Select(f => new FlagRule("test-" + f, f, null, null, "시험용 스위치", null)).ToList()) { Expires = DateTime.UtcNow.AddDays(1) });
        Set("_view", null);
        foreach (var f in features) Check(RemoteSwitches.Blocked(f) != null, "the test switch is in force: " + f);
    }

    private static FrameGenOptions Options(string mode) => new(mode, 4, "balanced", false, 0.5, "same", "wgc", 0);

    private static void Engine()
    {
        // a window of this program, never shown: protection mode knows its own windows are no game and lets them pass,
        // so whatever says no below is the block under test
        var hwnd = CreateWindowExW(0, "STATIC", "SystemBoost.Wiring.Tests", 0x80000000, 0, 0, 10, 10, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        Check(hwnd != IntPtr.Zero, "a window to point the engine at");
        var window = new GameWindow((ulong)hwnd, "", "SystemBoost.Wiring.Tests", 640, 360);

        FrameGenEngine Fresh()
        {
            BlockInList(null);
            SwitchOff();
            File.Delete(LogFile);
            return new FrameGenEngine();
        }
        bool Refused(FrameGenEngine e, string mode, bool measure = false)
        {
            try { e.Start(window, Options(mode), measure); return false; }
            catch (GameCompatBlockedException) { return true; }
        }
        void NothingStarted(string what)
        {
            Thread.Sleep(700);
            Check(Lines().Length == 0, what + ": no engine process may start, got: " + string.Join(" / ", Lines()));
        }
        void Ended(FrameGenEngine e) { e.Stop(); Check(Wait(() => Lines().Contains("end")), "the stand-in ended"); }

        Test("engine: with nothing against it the engine starts on the window, with the chosen mode", () =>
        {
            using var e = Fresh();
            Check(!Refused(e, "x2"), "start was refused");
            Check(Wait(() => Lines().Any(l => l.StartsWith("start "))), "the stand-in started");
            var start = Lines().First(l => l.StartsWith("start "));
            Check(start.Contains($"--hwnd {(ulong)hwnd} ") && start.Contains("--mode x2"), start);
            e.SetMode("x3");
            Check(Wait(() => Lines().Contains("told mode x3")), "mode changes reach it");
            Ended(e);
        });
        Test("engine: a block by protection mode starts nothing", () =>
        {
            using var e = Fresh();
            BlockInList("frameGeneration");
            Check(Refused(e, "x2"), "Start did not ask protection mode");
            Check(!e.Running && e.ProcessId == null, "nothing runs");
            NothingStarted("protection mode");
        });
        Test("engine: a remote switch starts nothing", () =>
        {
            using var e = Fresh();
            SwitchOff(RemoteFeature.FrameGen);
            Check(Refused(e, "x2"), "Start did not ask the remote switches");
            NothingStarted("remote switch");
        });
        Test("engine: the measurement's starts are asked about too", () =>
        {
            using var e = Fresh();
            SwitchOff(RemoteFeature.Measure);
            Check(Refused(e, "off", measure: true), "the switch for the measurement");
            SwitchOff();
            BlockInList("screenCapture");
            Check(Refused(e, "off", measure: true), "protection mode for a capture without generation");
            NothingStarted("measurement");
        });
        foreach (var byList in new[] { true, false })
            Test($"engine: switching frame generation on later is asked about again ({(byList ? "protection mode" : "remote switch")})", () =>
            {
                using var e = Fresh();
                string? refused = null;
                e.CompatRefused += r => refused = r;
                Check(!Refused(e, "off"), "a run without generation starts");
                Check(Wait(() => Lines().Any(l => l.StartsWith("start "))), "started");
                if (byList) BlockInList("frameGeneration");
                else SwitchOff(RemoteFeature.FrameGen);
                e.SetMode("x2");
                Check(refused is { Length: > 0 }, "SetMode did not ask");
                e.SetSharpness(0.25);   // a later command: once it is there, an earlier one would be too
                bool later = Wait(() => Lines().Any(l => l.StartsWith("told sharp")), 1500);
                Check(!Lines().Any(l => l.StartsWith("told mode")), "the mode was sent all the same");
                Check(later || !e.Running, "the stand-in hears commands");
                Ended(e);
            });
        foreach (var byList in new[] { true, false })
            Test($"engine: a block that comes while it runs ends it ({(byList ? "protection mode" : "remote switch")})", () =>
            {
                using var e = Fresh();
                string? stopped = null;
                e.CompatStopped += r => stopped = r;
                Check(!Refused(e, "x2"), "starts");
                Check(Wait(() => Lines().Any(l => l.StartsWith("start "))), "started");
                if (byList) BlockInList("frameGeneration");
                else SwitchOff(RemoteFeature.FrameGen);
                Check(Wait(() => Lines().Contains("end"), (GameCompatGuard.WatchSeconds + 6) * 1000), "still running");
                Check(stopped is { Length: > 0 }, "no reason was given");
            });
        BlockInList(null);
        SwitchOff();
        DestroyWindow(hwnd);
    }

    // ---------------------------------------------------------------- what the boosts must not touch
    private static void Boosts()
    {
        if (!OperatingSystem.IsWindows()) return;
        var was = UnknownAntiCheat.Details;
        int me = Environment.ProcessId;
        const string name = "SystemBoost.Wiring.Tests";
        try
        {
            string? says = null;
            UnknownAntiCheat.Details = f => Path.GetFileNameWithoutExtension(f) == name ? says ?? "" : was(f);
            Test("boosts: a program is left alone once its file says it is an anti-cheat, though the list does not name it", () =>
            {
                UnknownAntiCheat.Forget();
                Check(!ResourceManagers.IsProtected(name) && !ResourceManagers.LooksLikeGame(me, name), "an ordinary program is not protected");
                says = "Foo Anti-Cheat Service\nFoo Inc.";
                UnknownAntiCheat.Forget();
                Check(ResourceManagers.LooksLikeGame(me, name), "its priority, cores and memory would have been changed");
                Check(ResourceManagers.IsProtected("FooAntiCheat") && ResourceManagers.IsProtected("EasyAntiCheat"), "by its name");
            });
            Test("boosts: its autostart is not turned off", () =>
            {
                var exe = Path.Combine(AppContext.BaseDirectory, name + ".exe");
                StartupApps.Item Entry(string n, string command) => new(n, command, "", true);
                says = null; UnknownAntiCheat.Forget();
                Check(!StartupApps.Guarded(Entry("Foo", $"\"{exe}\" -tray")), "an ordinary entry may be turned off");
                says = "Foo Anti-Cheat Service"; UnknownAntiCheat.Forget();
                Check(StartupApps.Guarded(Entry("Foo", $"\"{exe}\" -tray")) && StartupApps.Guarded(Entry("Foo", exe + " -tray")), "by its file's details");
                Check(StartupApps.Guarded(Entry("Foo AntiCheat.lnk", @"C:\x\Foo AntiCheat.lnk")) && StartupApps.Guarded(Entry("EasyAntiCheat", "x.exe")), "by its name");
            });
        }
        finally { UnknownAntiCheat.Details = was; UnknownAntiCheat.Forget(); }
    }

    // ---------------------------------------------------------------- the licence
    private sealed class Server : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Answer = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        public readonly List<string> Asked = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c)
        {
            lock (Asked) Asked.Add(r.RequestUri!.PathAndQuery);
            return Task.FromResult(Answer(r));
        }
    }

    private static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// A key signed by a pair made here: well formed, and not the shop's.
    private static string ForeignKey(string plan)
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payload = Encoding.UTF8.GetBytes($"{{\"plan\":\"{plan}\",\"email\":\"a@b.c\",\"expires\":\"2099-01-01T00:00:00Z\"}}");
        return B64Url(payload) + "." + B64Url(ec.SignData(payload, HashAlgorithmName.SHA256));
    }

    private static void Licence()
    {
        var server = new Server();
        var http = typeof(License).GetField("Http", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        typeof(HttpMessageInvoker).GetField("_handler", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(http, server);
        void Field(string name, object? v) => (typeof(License).GetField(name, BindingFlags.NonPublic | BindingFlags.Static) ?? throw new Exception("License has no " + name)).SetValue(null, v);
        var file = Path.Combine(Platform.DataDir, "license.key");

        Test("licence: a key the shop did not sign is refused and opens nothing", () =>
        {
            foreach (var plan in new[] { "premium", "ultra", "biz" })
            {
                var key = ForeignKey(plan);
                Check(License.Activate(key) is { Length: > 0 }, plan + " was accepted");
                Check(!File.Exists(file) && License.Tier == PlanTier.Free, plan + " left something behind");
                Check(License.RegisterTypedAsync(key, confirmed: true).Result.Error is { Length: > 0 }, plan + " typed on the plan page was accepted");
            }
        });
        Test("licence: a key file nobody signed for (copied or edited) opens nothing", () =>
        {
            File.WriteAllText(file, ForeignKey("biz"));
            Field("_loaded", false);
            Field("_info", null);
            Check(License.Info == null && License.Tier == PlanTier.Free && !License.Allowed(PremiumFeature.UltraMultiplier), "the file was believed: " + License.Tier);
        });
        // the server's answer about the key in the file; the key here need not be a real one for that
        foreach (var (what, status, body, gone) in new[]
                 {
                     ("not revoked", HttpStatusCode.OK, "{\"revoked\":false}", false), ("no answer", HttpStatusCode.ServiceUnavailable, "", false),
                     ("an answer that is not the server's", HttpStatusCode.OK, "<html>", false), ("revoked", HttpStatusCode.OK, "{\"revoked\":true}", true),
                 })
            Test("licence: " + what + (gone ? ": the key goes, with the reason" : ": the key stays"), () =>
            {
                File.WriteAllText(file, ForeignKey("premium"));
                Field("_lastRevocationCheck", DateTime.MinValue);
                lock (server.Asked) server.Asked.Clear();
                server.Answer = _ => new HttpResponseMessage(status) { Content = new StringContent(body) };
                License.RenewIfNeededAsync().Wait();
                Check(server.Asked.Any(a => a.StartsWith("/check?id=")), "the server was not asked");
                Check(File.Exists(file) != gone, gone ? "a revoked key is still here" : "the key was taken away");
                if (gone) Check(License.Notice is { Length: > 0 }, "no reason given");
            });
        File.Delete(file);
    }

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32")] private static extern bool DestroyWindow(IntPtr h);
}
