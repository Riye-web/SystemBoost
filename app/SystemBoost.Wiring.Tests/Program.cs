// The rules have tests of their own (GameCompat.Tests, Update.Tests, Account.Tests). These check that the real app
// classes ask them: FrameGenEngine.Start and SetMode ask protection mode and the remote switches, the boosts leave an
// anti-cheat alone also when the list does not name it, and License believes
// no key the shop did not sign and gives up a key the server calls revoked, and logging out of the account takes the key
// off this PC and keeps a way back to it.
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
        if (args.Contains("--game-window")) return StandIn.GameWindow();   // the protected game of the consent tests
        if (args.Contains("--idle")) { Console.ReadLine(); return 0; }     // the anti-cheat that appears in them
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

    /// A window of its own process (a copy named sbwiring_game.exe): what protection mode sees as the test game.
    /// Says its handle, then waits for a line or the end of stdin.
    public static int GameWindow()
    {
        var h = CreateWindowExW(0, "STATIC", "Wiring Test Game", 0x80000000, 0, 0, 10, 10, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        Console.WriteLine("hwnd " + (long)h);
        Console.Out.Flush();
        Console.ReadLine();
        return 0;
    }

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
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
        Consent();
        Plans();
        Boosts();
        Licence();
        Logout();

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
            Key("premium");   // x3 below is a Pro multiplier
            Check(!Refused(e, "x2"), "start was refused");
            Check(Wait(() => Lines().Any(l => l.StartsWith("start "))), "the stand-in started");
            var start = Lines().First(l => l.StartsWith("start "));
            Check(start.Contains($"--hwnd {(ulong)hwnd} ") && start.Contains("--mode x2"), start);
            e.SetMode("x3");
            Check(Wait(() => Lines().Contains("told mode x3")), "mode changes reach it");
            Ended(e);
            Key(null);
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

    // ---------------------------------------------------------------- consent for a protected game (CompatConsent)
    /// The shipped list plus a protected test game (sbwiring_game.exe, Easy Anti-Cheat, status `status`) and a test
    /// anti-cheat (sbwiring_ac.exe, scope unknown) that no real program is called like.
    private static void ListWithTestGame(string status)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(GameCompatGuard.ShippedJson()!)!.AsObject();
        root["revision"] = ++_revision;
        root["emergency"] = new System.Text.Json.Nodes.JsonArray();
        var acs = root["antiCheats"]!.AsArray();
        var ac = System.Text.Json.Nodes.JsonNode.Parse(acs.First(a => (string?)a!["id"] == "eac")!.ToJsonString())!.AsObject();
        ac["id"] = "sbwiring-ac"; ac["name"] = "Wiring Test Anti-Cheat";
        ac["processes"] = new System.Text.Json.Nodes.JsonArray("sbwiring_ac.exe");
        ac["services"] = new System.Text.Json.Nodes.JsonArray();
        ac["files"] = new System.Text.Json.Nodes.JsonArray("sbwiring_ac_marker");
        acs.Add(ac);
        var games = root["games"]!.AsArray();
        var g = System.Text.Json.Nodes.JsonNode.Parse(games.First(x => (string?)x!["id"] == "elden-ring")!.ToJsonString())!.AsObject();
        g["id"] = "sbwiring-game"; g["name"] = "Wiring Test Game";
        g["exe"] = new System.Text.Json.Nodes.JsonArray("sbwiring_game.exe");
        g["pathHints"] = new System.Text.Json.Nodes.JsonArray(); g["folders"] = new System.Text.Json.Nodes.JsonArray(); g["windowClasses"] = new System.Text.Json.Nodes.JsonArray();
        g["antiCheat"] = new System.Text.Json.Nodes.JsonArray("eac");
        g["status"] = status;
        games.Add(g);
        var db = CompatDb.Load(root.ToJsonString());
        Check(db.LoadError.Length == 0 && db.Game("sbwiring-game") != null, "the test list loads: " + db.LoadError);
        typeof(GameCompatGuard).GetMethod("Replace", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object[] { db });
        Check(ReferenceEquals(GameCompatGuard.Db, db), "the test list is in use");
    }

    /// A copy of this program under another name in a folder of its own (the stand-in's way: exe, dll, runtimeconfig).
    private static string CopyAs(string folder, string exeName)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, folder);
        Directory.CreateDirectory(dir);
        var me = Path.Combine(AppContext.BaseDirectory, "SystemBoost.Wiring.Tests");
        File.Copy(me + ".exe", Path.Combine(dir, exeName), true);
        foreach (var ext in new[] { ".dll", ".runtimeconfig.json" }) File.Copy(me + ext, Path.Combine(dir, "SystemBoost.Wiring.Tests" + ext), true);
        return Path.Combine(dir, exeName);
    }

    private static Process Spawn(string exe, string arg) =>
        Process.Start(new ProcessStartInfo(exe, arg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true })!;

    /// Ends a child this test started (by its own handle): a line first, then Kill.
    private static void EndChild(Process? p)
    {
        if (p == null) return;
        try { if (!p.HasExited) { p.StandardInput.WriteLine("end"); p.StandardInput.Close(); } } catch (Exception) { }
        try { if (!p.WaitForExit(3000)) p.Kill(); } catch (Exception) { }
        p.Dispose();
    }

    private static void Consent()
    {
        Process? game = null, anticheat = null;
        try
        {
            game = Spawn(CopyAs("consent-game", "sbwiring_game.exe"), "--game-window");
            var first = game.StandardOutput.ReadLineAsync();
            Check(first.Wait(15000) && first.Result is { } line && line.StartsWith("hwnd "), "the test game's window");
            var hwnd = long.Parse(first.Result!["hwnd ".Length..]);
            Check(hwnd != 0, "the test game made no window");
            var window = new GameWindow((ulong)hwnd, "", "Wiring Test Game", 640, 360);
            var target = GameCompatGuard.TargetOfHwnd((IntPtr)hwnd);
            Check(string.Equals(target.ExeName, "sbwiring_game.exe", StringComparison.OrdinalIgnoreCase) && !target.OwnProcess, "the window's program: " + target);
            var request = EngineRequest.ForRun("x2", false, "wgc");

            FrameGenEngine Fresh(string status = "unknown")
            {
                ListWithTestGame(status);
                SwitchOff();
                File.Delete(LogFile);
                File.Delete(GameCompatGuard.ConsentPath);
                return new FrameGenEngine();
            }
            bool Refused(FrameGenEngine e, bool measure = false)
            {
                try { e.Start(window, Options("x2"), measure); return false; }
                catch (GameCompatBlockedException) { return true; }
            }
            void Give() { if (GameCompatGuard.GiveConsent(target, request) is { } why) throw new Exception("consent refused: " + why); }
            bool Started() => Wait(() => Lines().Any(l => l.StartsWith("start ")));
            bool EndedSoon() => Wait(() => Lines().Contains("end"), (GameCompatGuard.WatchSeconds + 6) * 1000);

            Test("consent: a protected game without consent starts nothing, and the dialog may be offered", () =>
            {
                using var e = Fresh();
                Check(Refused(e), "started without consent");
                Thread.Sleep(700);
                Check(Lines().Length == 0, "an engine process started");
                var d = GameCompatGuard.Detect(target);
                Check(d.Entry?.Id == "sbwiring-game" && d.Protected, "the test game is not protected");
                Check(CompatConsent.CanAsk(request, d, GameCompatGuard.Db, GameCompatGuard.ConsentOff).can, "the dialog is not offered");
            });
            Test("consent: with the user's consent the engine starts on that game, and the run says so (page marker, measurement)", () =>
            {
                using var e = Fresh();
                Give();
                var c = GameCompatGuard.ConsentOf(GameCompatGuard.Detect(target));
                Check(c != null && c.Game == "list:sbwiring-game" && c.AppVersion == GameCompatGuard.AppVersionText && c.ListRevision == GameCompatGuard.Db.Revision, "the record");
                Check(!Refused(e), "refused with consent");
                Check(Started() && e.RunConsent?.Game == "list:sbwiring-game", "the run does not carry the consent");
                Thread.Sleep((GameCompatGuard.WatchSeconds + 1) * 1000);
                Check(!Lines().Contains("end"), "the watch stopped a consented run");
                e.Stop();
                Check(Wait(() => Lines().Contains("end")), "ended");
                File.Delete(LogFile);
                using var m = new FrameGenEngine();
                Check(!Refused(m, measure: true) && m.RunConsent != null, "the measurement's start");
                m.Stop();
                Check(Wait(() => Lines().Contains("end")), "ended");
            });
            Test("consent: withdrawn while it runs, the run stops and nothing starts again", () =>
            {
                using var e = Fresh();
                string? stopped = null;
                e.CompatStopped += r => stopped = r;
                Give();
                Check(!Refused(e) && Started(), "starts");
                Check(GameCompatGuard.WithdrawConsent("list:sbwiring-game") == null, "withdrawn");
                Check(EndedSoon() && stopped is { Length: > 0 }, "still running after the withdrawal");
                Check(Refused(e), "started again without consent");
            });
            Test("consent: the remote switch 'protected.consent' starts nothing and stops a running consented run", () =>
            {
                using var e = Fresh();
                Give();
                SwitchOff(RemoteFeature.ProtectedConsent);
                Check(Refused(e), "started while the switch is off");
                SwitchOff();
                string? stopped = null;
                e.CompatStopped += r => stopped = r;
                Check(!Refused(e) && Started(), "starts with the switch on");
                SwitchOff(RemoteFeature.ProtectedConsent);
                Check(EndedSoon() && stopped is { Length: > 0 }, "still running with the switch off");
                SwitchOff();
            });
            Test("consent: an anti-cheat the consent did not cover appearing stops the run and asks again", () =>
            {
                using var e = Fresh();
                string? stopped = null;
                e.CompatStopped += r => stopped = r;
                Give();
                Check(!Refused(e) && Started(), "starts");
                anticheat = Spawn(CopyAs("consent-ac", "sbwiring_ac.exe"), "--idle");
                Check(EndedSoon(), "still running with another anti-cheat");
                Check(stopped != null && stopped.Contains("동의할 때 없던") && stopped.Contains("Wiring Test Anti-Cheat"), stopped ?? "no reason");
                Check(CompatConsent.CanAsk(request, GameCompatGuard.Detect(target), GameCompatGuard.Db, null).can, "not asked again");
                Check(Refused(e), "started again on the old consent");
                EndChild(anticheat); anticheat = null;
            });
            Test("consent: the list marking the game officially restricted stops a plain-consent run; only the separate consent opens it again", () =>
            {
                using var e = Fresh();
                string? stopped = null;
                e.CompatStopped += r => stopped = r;
                Give();
                Check(!Refused(e) && Started(), "starts");
                ListWithTestGame("restricted");
                Check(EndedSoon() && stopped is { Length: > 0 }, "still running after the list changed");
                Check(stopped!.Contains("공식 제한 게임용 동의"), stopped);
                Check(Refused(e), "started on a restricted game with the plain consent");
                Check(GameCompatGuard.GiveConsent(target, request) is { Length: > 0 }, "plain consent given for a restricted game");
                Check(CompatConsent.Official(GameCompatGuard.Detect(target), GameCompatGuard.Db).Count > 0, "the separate consent is not asked for");
                Check(GameCompatGuard.GiveConsent(target, request, restricted: true) == null, "the separate consent was refused");
                var c = GameCompatGuard.ConsentOf(GameCompatGuard.Detect(target));
                Check(c is { Restricted: true } && c.TextId == ConsentText.StrongTextId, "the record is not marked as the separate consent");
                File.Delete(LogFile);
                Check(!Refused(e) && Started() && e.RunConsent?.Restricted == true, "the separate consent did not start it");
                Check(ConsentText.MarkerFor(e.RunConsent) == "공식 제한 게임 · 동의하고 사용 중", "marker");
                e.Stop();
                Check(Wait(() => Lines().Contains("end")), "ended");
            });
            Test("consent: the FPS overlay, FPS measurement and per-game settings follow the same per-game consent", () =>
            {
                using var e = Fresh();
                foreach (var f in new[] { CompatFeature.Overlay, CompatFeature.FpsMeasurement, CompatFeature.PerGameSettings })
                    Check(!GameCompatGuard.Decide(f, target).Allowed, "opened without consent: " + f);
                Give();
                foreach (var f in new[] { CompatFeature.Overlay, CompatFeature.FpsMeasurement, CompatFeature.PerGameSettings })
                    Check(GameCompatGuard.Decide(f, target) is { Allowed: true, Consent: not null }, "not opened by consent: " + f);
                SwitchOff(RemoteFeature.ProtectedConsent);
                Check(!GameCompatGuard.Decide(CompatFeature.Overlay, target).Allowed, "overlay with the switch off");
                SwitchOff();
            });
        }
        finally
        {
            EndChild(anticheat);
            EndChild(game);
            try { File.Delete(GameCompatGuard.ConsentPath); } catch (Exception) { }
            BlockInList(null);
            SwitchOff();
        }
    }

    // ---------------------------------------------------------------- the plan at the point of use
    private static void LicenceField(string name, object? v) =>
        (typeof(License).GetField(name, BindingFlags.NonPublic | BindingFlags.Static) ?? throw new Exception("License has no " + name)).SetValue(null, v);

    /// The key License holds, as if read from license.key (null: none, the Free plan). The shop's signature is not
    /// made here: the plan rules only read what a verified key says.
    private static void Key(string? plan, DateTime? expires = null)
    {
        LicenceField("_loaded", true);
        LicenceField("_info", plan == null ? null : new LicenseInfo(plan, "a@b.c", expires ?? DateTime.UtcNow.AddDays(30), "test"));
    }

    private static readonly string[] AllModes = { "off", "auto", "x2", "x3", "x4", "x6", "x8" };

    private static void Plans()
    {
        var hwnd = CreateWindowExW(0, "STATIC", "SystemBoost.Wiring.Tests", 0x80000000, 0, 0, 10, 10, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        Check(hwnd != IntPtr.Zero, "a window to point the engine at");
        var window = new GameWindow((ulong)hwnd, "", "SystemBoost.Wiring.Tests", 640, 360);
        var paid = new FrameGenOptions("x8", 8, "quality", false, 0.5, "1", "wgc", 0);

        // the engine's command line for these options under the key in force
        string StartLine(FrameGenOptions o)
        {
            BlockInList(null);
            SwitchOff();
            File.Delete(LogFile);
            using var e = new FrameGenEngine();
            e.Start(window, o);
            Check(Wait(() => Lines().Any(l => l.StartsWith("start "))), "the stand-in started");
            var line = Lines().First(l => l.StartsWith("start "));
            e.Stop();
            Check(Wait(() => Lines().Contains("end")), "the stand-in ended");
            return line;
        }
        // what SetMode passed on to a running engine, mode by mode
        List<string> ModesTold()
        {
            BlockInList(null);
            SwitchOff();
            File.Delete(LogFile);
            using var e = new FrameGenEngine();
            e.Start(window, new FrameGenOptions("x2", 2, "balanced", false, 0.5, "same", "wgc", 0));
            Check(Wait(() => Lines().Any(l => l.StartsWith("start "))), "the stand-in started");
            foreach (var m in AllModes) e.SetMode(m);
            e.SetSharpness(0.25);   // after every mode: once it is there, the modes sent before it are too
            Check(Wait(() => Lines().Any(l => l.StartsWith("told sharp"))), "the stand-in hears commands");
            var told = Lines().Where(l => l.StartsWith("told mode ")).Select(l => l["told mode ".Length..]).ToList();
            e.Stop();
            Check(Wait(() => Lines().Contains("end")), "the stand-in ended");
            return told;
        }
        void Args(string line, string mode, int max, string quality, string gpu)
        {
            foreach (var part in new[] { $"--mode {mode} ", $"--max-mul {max} ", $"--quality {quality} ", $"--gen-gpu {gpu}" })
                Check(line.Contains(part), $"expected '{part.Trim()}' in: {line}");
        }

        try
        {
            foreach (var (what, plan, expires) in new (string, string?, DateTime?)[]
                     {
                         ("no key", null, null), ("an Ultra key that ran out", "ultra", DateTime.UtcNow.AddDays(-1)),
                         ("a Biz key that ran out a minute ago", "biz", DateTime.UtcNow.AddMinutes(-1)),
                     })
                Test($"plan: Free ({what}) starts the engine at x2, display GPU, no quality preset, whatever it is asked for", () =>
                {
                    Key(plan, expires);
                    Check(License.Tier == PlanTier.Free, "the plan is " + License.Tier);
                    foreach (PremiumFeature f in Enum.GetValues<PremiumFeature>()) Check(!License.Allowed(f), f + " is open");
                    Args(StartLine(paid), "x2", 2, "balanced", "same");
                    foreach (var m in new[] { "auto", "x3", "x4", "x6", "x8" })
                        Check(StartLine(paid with { Mode = m, Quality = "balanced", GenGpu = "same" }).Contains("--mode x2 "), m + " started on Free");
                    Check(StartLine(paid with { Mode = "x2", Quality = "balanced", GenGpu = "igpu" }).Contains("--gen-gpu same"), "igpu started on Free");
                });
            Test("plan: Free switches a running engine to no multiplier above x2 (auto, x3, x4, x6, x8 are not sent)", () =>
            {
                Key(null);
                var told = ModesTold();
                Check(told.SequenceEqual(new[] { "off", "x2" }), "sent: " + string.Join(",", told));
            });
            Test("plan: Pro gets auto, x3, x4 and quality, not x6, x8 or another GPU", () =>
            {
                Key("premium");
                Check(License.Tier == PlanTier.Pro, "the plan is " + License.Tier);
                Args(StartLine(paid), "x4", 4, "quality", "same");
                Args(StartLine(paid with { Mode = "x4", MaxMultiplier = 4, GenGpu = "same" }), "x4", 4, "quality", "same");
                Args(StartLine(paid with { Mode = "auto", MaxMultiplier = 4, GenGpu = "same" }), "auto", 4, "quality", "same");
                var told = ModesTold();
                Check(told.SequenceEqual(new[] { "off", "auto", "x2", "x3", "x4" }), "sent: " + string.Join(",", told));
            });
            foreach (var plan in new[] { "ultra", "biz" })
                Test($"plan: {plan} gets every multiplier, quality and dual GPU unchanged", () =>
                {
                    Key(plan);
                    Args(StartLine(paid), "x8", 8, "quality", "1");
                    var told = ModesTold();
                    Check(told.SequenceEqual(AllModes), "sent: " + string.Join(",", told));
                });

            Test("plan: the frame generation page's values refuse what the plan lacks, whoever sets them", () =>
            {
                Key(null);
                using var vm = new SystemBoost.App.ViewModels.FrameGenViewModel();
                Dispatcher.UIThread.RunJobs();
                Check(vm.Mode == "x2" && vm.MaxMul == 2, $"Free starts at {vm.Mode} / {vm.MaxMul}");
                foreach (var m in new[] { "auto", "x3", "x4", "x6", "x8" }) { vm.Mode = m; Check(vm.Mode == "x2", m + " was taken: " + vm.Mode); }
                vm.MaxMul = 8; Check(vm.MaxMul == 2, "auto's ceiling 8 was taken");
                vm.Quality = "quality"; Check(vm.Quality != "quality", "the quality preset was taken");
                vm.SelectedGpu = new GpuItem("1", "GPU", false); Check(vm.SelectedGpu?.Value is null or "same", "a second GPU was taken");
                vm.SelectedGpu = new GpuItem("igpu", "내장 그래픽 자동 선택", true); Check(vm.SelectedGpu?.Value is null or "same", "igpu was taken");
                vm.Mode = "off"; Check(vm.Mode == "off", "off is every plan's");
                vm.Mode = "x2"; Check(vm.Mode == "x2", "x2 is every plan's");
            });
            foreach (var (what, drop) in new (string, Action)[]
                     {
                         ("taken off", () => License.Deactivate()),
                         ("run out while the app runs", () => Key("ultra", DateTime.UtcNow.AddSeconds(-1))),
                     })
                Test($"plan: values an Ultra key opened come down to Free once the key is {what}", () =>
                {
                    Key("ultra");
                    using var vm = new SystemBoost.App.ViewModels.FrameGenViewModel();
                    Dispatcher.UIThread.RunJobs();
                    vm.SelectedGpu = new GpuItem("1", "GPU", false);
                    vm.Mode = "x8"; vm.MaxMul = 8; vm.Quality = "quality";
                    Check(vm.Mode == "x8" && vm.MaxMul == 8 && vm.Quality == "quality" && vm.SelectedGpu?.Value == "1", "Ultra may choose them");
                    vm.DlssMode = true;   // what the DLSS switch puts back later is held to the plan too
                    drop();
                    Dispatcher.UIThread.RunJobs();
                    // a key that runs out raises nothing: the start (and the timer while it runs) ask the plan again
                    var enforce = typeof(SystemBoost.App.ViewModels.FrameGenViewModel).GetMethod("EnforcePlan");
                    if (enforce != null) enforce.Invoke(vm, null);
                    vm.DlssMode = false;
                    Dispatcher.UIThread.RunJobs();
                    Check(License.Tier == PlanTier.Free, "the plan is " + License.Tier);
                    Check(vm.Mode == "x2" && vm.MaxMul == 2 && vm.Quality != "quality" && vm.SelectedGpu?.Value is null or "same",
                          $"still {vm.Mode} / {vm.MaxMul} / {vm.Quality} / {vm.SelectedGpu?.Value}");
                });
            Test("plan: a saved choice from a paid session (fg-choice.json) opens nothing on Free", () =>
            {
                Key(null);
                var file = Path.Combine(Platform.DataDir, SystemBoost.App.Services.PcCheck.PcCheckStore.FgChoiceFile);
                SystemBoost.App.Services.PcCheck.PcCheckStore.SaveFgChoice(file, new SystemBoost.App.Services.PcCheck.FgChoice("x8", 8, "quality"));
                try
                {
                    using var vm = new SystemBoost.App.ViewModels.FrameGenViewModel();
                    Check(vm.Mode == "x2" && vm.MaxMul == 2 && vm.Quality == "balanced", $"{vm.Mode} / {vm.MaxMul} / {vm.Quality}");
                }
                finally { File.Delete(file); }
            });
            Test("plan: PC 맞춤 추천 applies nothing without Ultra (a report kept from an Ultra session included)", () =>
            {
                foreach (var plan in new[] { null, "premium" })
                {
                    Key(plan);
                    using var vm = new SystemBoost.App.ViewModels.FrameGenViewModel();
                    var runner = new SystemBoost.App.Services.PcCheck.PcCheckRunner(new WindowsBoostBackend(), vm);
                    Check(runner.CannotStart() == SystemBoost.App.Services.PcCheck.PcCheckRunner.NotUltra, "the check starts on " + License.Tier);
                    var results = runner.ApplyAsync(null!, Array.Empty<SystemBoost.App.Services.PcCheck.Recommendation>()).Result;
                    Check(results.Count == 1 && !results[0].Ok && results[0].Text == SystemBoost.App.Services.PcCheck.PcCheckRunner.NotUltra,
                          $"apply on {License.Tier}: " + string.Join(" / ", results.Select(r => r.Text)));
                }
            });
            Test("plan: paid switches saved by a paid session go off on Free (per-game profiles, stream and work mode)", () =>
            {
                Key(null);
                var backend = new WindowsBoostBackend();
                var state = typeof(WindowsBoostBackend).GetField("_s", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(backend)!;
                var enabled = (List<string>)state.GetType().GetProperty("Enabled")!.GetValue(state)!;
                enabled.Clear();
                enabled.AddRange(new[] { "boost.profiles", "biz.stream", "biz.work", "ram.workingset" });
                var drop = typeof(WindowsBoostBackend).GetMethod("DropUnpaidAsync", BindingFlags.NonPublic | BindingFlags.Instance)
                           ?? throw new Exception("WindowsBoostBackend does not hold its saved switches to the plan");
                ((Task)drop.Invoke(backend, null)!).Wait();
                Check(enabled.SequenceEqual(new[] { "ram.workingset" }), "left on: " + string.Join(",", enabled));
                foreach (var id in new[] { "boost.profiles", "biz.stream", "biz.work" })
                    Check(!backend.IsAppliedAsync(id).Result, id + " shows on");
                Key("biz");
                enabled.AddRange(new[] { "boost.profiles", "biz.stream", "biz.work" });
                ((Task)drop.Invoke(backend, null)!).Wait();
                Check(enabled.Count == 4, "Biz lost a switch: " + string.Join(",", enabled));
                enabled.Clear();
            });
        }
        finally
        {
            Key(null);
            File.Delete(Path.Combine(Platform.DataDir, "license.key"));
            BlockInList(null);
            SwitchOff();
            DestroyWindow(hwnd);
        }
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
                if (gone) Check(License.Tier == PlanTier.Free, "the plan is " + License.Tier);
            });
        Test("licence: a stopped key put back, typed or delivered again opens nothing, also offline", () =>
        {
            var key = ForeignKey("ultra");
            File.WriteAllText(file, key);
            Field("_lastRevocationCheck", DateTime.MinValue);
            server.Answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"revoked\":true}") };
            License.RenewIfNeededAsync().Wait();
            Check(!File.Exists(file), "the stopped key is still here");
            server.Answer = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);   // offline from here
            var known = typeof(License).GetMethod("KnownStopped", BindingFlags.NonPublic | BindingFlags.Static)
                        ?? throw new Exception("License keeps no record of stopped keys");
            Check((bool)known.Invoke(null, new object[] { key })!, "this PC forgot the key was stopped");
            var text = (string)typeof(License).GetField("StoppedKeyText")!.GetValue(null)!;
            Check(License.Activate(key) == text, "registering it again was not refused as stopped");
            Check(License.Tier == PlanTier.Free && !File.Exists(file), "it was registered");
        });
        File.Delete(file);
    }

    // ---------------------------------------------------------------- logging out takes the key off this PC
    private static void Logout()
    {
        var licence = new Server();
        var account = new Server();
        typeof(HttpMessageInvoker).GetField("_handler", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(typeof(License).GetField("Http", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!, licence);
        typeof(HttpMessageInvoker).GetField("_handler", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(typeof(Account).GetField("Http", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!, account);
        var file = Path.Combine(Platform.DataDir, "license.key");
        var stoppedFile = Path.Combine(Platform.DataDir, "stopped-keys.txt");
        var releasedFile = Path.Combine(Platform.DataDir, "released-key.json");
        var sessionType = typeof(Account).Assembly.GetType("SystemBoost.App.Services.AccountSession")!;
        void SignIn(string id) =>
            typeof(Account).GetField("_saved", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, Activator.CreateInstance(sessionType, id, "token-" + id));
        HttpResponseMessage Reply(HttpStatusCode code, string json) => new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        string Id(string key) => (string)typeof(License).GetMethod("IdOf", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object[] { key })!;
        // the key License holds, as from license.key: written there and read as `plan` (the shop's signature is not made here)
        string PutKey(string plan)
        {
            var key = ForeignKey(plan);
            File.WriteAllText(file, key);
            Key(plan);
            return key;
        }
        object? Released()
        {
            var p = typeof(License).GetProperty("Released") ?? throw new Exception("License keeps no record of the key a logout took off");
            return p.GetValue(null);
        }
        T Of<T>(object o, string name) => (T)o.GetType().GetProperty(name)!.GetValue(o)!;
        void Taken(string what)
        {
            Dispatcher.UIThread.RunJobs();
            Check(!File.Exists(file), what + ": the key is still on this PC");
            Check(License.Tier == PlanTier.Free && !License.Allowed(PremiumFeature.UltraMultiplier), what + ": the plan is " + License.Tier);
            Check(!Account.SignedIn, what + ": still signed in");
        }
        void Fresh()
        {
            File.Delete(file); File.Delete(releasedFile); File.Delete(stoppedFile);
            lock (account.Asked) account.Asked.Clear();
            lock (licence.Asked) licence.Asked.Clear();
            typeof(Account).GetField("_keysSeen", BindingFlags.NonPublic | BindingFlags.Static)?.SetValue(null, null);
        }
        Task Restore() => (Task)(typeof(Account).GetMethod("RestoreKeyAsync", BindingFlags.NonPublic | BindingFlags.Static)
                                 ?? throw new Exception("logging in puts back no key")).Invoke(null, null)!;
        try
        {
            Test("logout: the logout buttons say first that the key on this PC comes off, and only with a key that runs", () =>
            {
                Fresh(); SignIn("acc1");
                var note = typeof(Account).GetMethod("LogOutKeyNote") ?? throw new Exception("the logout buttons say nothing about the key");
                PutKey("ultra");
                Check(note.Invoke(null, null) is string t && t.StartsWith("로그아웃하면 이 PC의 키도 해제돼요."), "with a key: " + note.Invoke(null, null));
                File.Delete(file); Key(null);
                Check(note.Invoke(null, null) == null, "without a key something was said");
            });
            Test("logout: 로그아웃 and 이 기기 로그아웃 take the key off this PC and drop the plan to Free", () =>
            {
                Fresh(); SignIn("acc1"); PutKey("ultra");
                account.Answer = _ => Reply(HttpStatusCode.OK, "{}");
                using var vm = new SystemBoost.App.ViewModels.FrameGenViewModel();
                Dispatcher.UIThread.RunJobs();
                vm.Mode = "x8"; vm.MaxMul = 8;
                Check(vm.Mode == "x8", "Ultra may choose x8");
                Account.LogOutAsync().Wait();
                Taken("logged out");
                Check(vm.Mode == "x2" && vm.MaxMul == 2, $"frame generation stayed at {vm.Mode} / {vm.MaxMul}");
                Check(account.Asked.Contains("/account/logout"), "the session was not ended on the server");
            });
            Test("logout: 모든 기기 로그아웃 takes the key off this PC", () =>
            {
                Fresh(); SignIn("acc1"); PutKey("premium");
                account.Answer = _ => Reply(HttpStatusCode.OK, "{\"ended\":3}");
                Check(Account.LogOutAllAsync().Result == null, "logout_all failed");
                Taken("every device logged out");
            });
            Test("logout: a session the server ended (logged out from another PC) takes the key off when this PC hears of it", () =>
            {
                Fresh(); SignIn("acc1"); PutKey("premium");
                account.Answer = _ => Reply(HttpStatusCode.Unauthorized, "{\"error\":\"session\"}");
                Account.ProfileAsync().Wait();
                Taken("session ended by the server");
                Check(Released() is { } r && Of<string>(r, "Key").Length > 0, "the key is not kept: the account's list was never read");
            });
            Test("logout: offline the key comes off here all the same; nothing about the key needs the server", () =>
            {
                Fresh(); SignIn("acc1"); var key = PutKey("premium");
                account.Answer = _ => throw new HttpRequestException("offline");
                licence.Answer = _ => throw new HttpRequestException("offline");
                Account.LogOutAsync().Wait();
                Taken("logged out offline");
                Check(licence.Asked.Count == 0, "the licence server was asked: " + string.Join(" / ", licence.Asked));
                Check(account.Asked.All(a => a == "/account/logout"), "asked: " + string.Join(" / ", account.Asked));
                Check(Released() is { } r && Of<string>(r, "Key") == key, "the key was lost offline");
            });
            Test("logout: a key typed in by hand (not on the account's list) is kept here, and logging in again to that account tries it again", () =>
            {
                Fresh(); SignIn("acc1"); var key = PutKey("ultra");
                account.Answer = r => r.RequestUri!.AbsolutePath == "/account/keys" ? Reply(HttpStatusCode.OK, "{\"keys\":[]}") : Reply(HttpStatusCode.OK, "{}");
                Account.KeysAsync().Wait();
                Account.LogOutAsync().Wait();
                Taken("logged out");
                var r = Released() ?? throw new Exception("nothing kept");
                Check(Of<string>(r, "Key") == key && Of<string>(r, "Account") == "acc1" && Of<string>(r, "Id") == Id(key), "kept: " + r);
                // another account logging in here gets nothing of it
                SignIn("acc2"); Restore().Wait();
                Check(Released() != null && !File.Exists(file), "another account's login touched the kept key");
                // the same account: the key goes through Activate again (a key made here is not the shop's, so it stays kept)
                SignIn("acc1"); Restore().Wait();
                Check(Released() is { } still && Of<string>(still, "Key") == key, "a key that did not go back on was lost");
                var again = typeof(License).GetMethod("RestoreReleased") ?? throw new Exception("no way to register the kept key again");
                Check(again.Invoke(null, new object[] { key }) is string e && e.Length > 0 && e == License.Activate(key), "it was not offered to Activate: " + again.Invoke(null, new object[] { key }));
                Check(again.Invoke(null, new object[] { ForeignKey("biz") }) is string other && other.Length > 0, "another key went in as the kept one");
            });
            Test("logout: a key on the account's list is not kept here (only its id), and logging in again fetches it from the list", () =>
            {
                Fresh(); SignIn("acc1"); var key = PutKey("ultra");
                var listed = $"{{\"keys\":[{{\"id\":\"{Id(key)}\",\"plan\":\"ultra\",\"key\":\"{key}\"}}]}}";
                account.Answer = r => r.RequestUri!.AbsolutePath == "/account/keys" ? Reply(HttpStatusCode.OK, listed) : Reply(HttpStatusCode.OK, "{}");
                Account.KeysAsync().Wait();
                Account.LogOutAsync().Wait();
                Taken("logged out");
                var r = Released() ?? throw new Exception("nothing remembered");
                Check(Of<string>(r, "Key") == "" && Of<string>(r, "Id") == Id(key), "the text of a linked key was kept: " + r);
                lock (account.Asked) account.Asked.Clear();
                SignIn("acc1"); Restore().Wait();
                Check(account.Asked.Contains("/account/keys"), "the account's list was not asked");
            });
            Test("logout: the stopped list is left as it is, and a stopped key is not kept", () =>
            {
                Fresh(); SignIn("acc1");
                File.WriteAllText(stoppedFile, "0123456789abcdef\n");
                var before = File.ReadAllText(stoppedFile);
                var key = PutKey("premium");
                account.Answer = _ => Reply(HttpStatusCode.OK, "{}");
                Account.LogOutAsync().Wait();
                Taken("logged out");
                Check(File.ReadAllText(stoppedFile) == before, "stopped-keys.txt changed");
                var known = typeof(License).GetMethod("KnownStopped", BindingFlags.NonPublic | BindingFlags.Static)!;
                Check(!(bool)known.Invoke(null, new object[] { key })!, "the released key counts as stopped");
                // a key the server stopped: off, and nothing kept to put back
                Fresh(); SignIn("acc1"); key = PutKey("premium");
                File.WriteAllLines(stoppedFile, new[] { Id(key) });
                before = File.ReadAllText(stoppedFile);
                Account.LogOutAsync().Wait();
                Check(!File.Exists(file) && Released() == null, "a stopped key was kept");
                Check(File.ReadAllText(stoppedFile) == before, "stopped-keys.txt changed");
            });
        }
        finally
        {
            Fresh();
            typeof(Account).GetField("_saved", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, null);
            Key(null);
        }
    }

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32")] private static extern bool DestroyWindow(IntPtr h);
}
