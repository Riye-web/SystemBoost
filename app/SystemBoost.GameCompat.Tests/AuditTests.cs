// Which feature is blocked in which situation, with the list the app ships, and what happens around a block: the
// whole-PC rule (CompatPcWide), per-game settings made earlier, the runtime text, and an engine that will not quit.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using SystemBoost.App.Services;
using SystemBoost.App.Services.GameCompat;
using static SystemBoost.GameCompat.Tests.T;

namespace SystemBoost.GameCompat.Tests;

internal static class AuditTests
{
    private static readonly CompatFeature[] Always =
    {
        CompatFeature.CpuMonitoring, CompatFeature.GpuMonitoring, CompatFeature.TemperatureMonitoring,
        CompatFeature.WindowsOptimization, CompatFeature.SettingsRecommendation,
    };
    private static readonly CompatFeature[] OnGame =
    {
        CompatFeature.FrameGeneration, CompatFeature.Upscaling, CompatFeature.ScreenCapture, CompatFeature.Overlay,
        CompatFeature.FpsMeasurement, CompatFeature.PerGameSettings,
    };

    public static void Run()
    {
        OneWayToStop();
        var db = Fx.Shipped();
        const string indie = @"D:\Indie\Puzzle\puzzle.exe";
        var puzzle = new GameTarget("puzzle.exe", indie, null);

        // ------------------------------------------------ the table: what one target gets, and the whole-PC features
        void Situation(string name, GameTarget target, SystemSnapshot snap, bool onGame, bool overclock, bool fpsSession, string[]? known = null) =>
            Test("situation: " + name, () =>
            {
                var d = CompatDetector.Detect(db, target, snap);
                foreach (var f in OnGame) Equal(onGame, CompatPolicy.Decide(f, d, db.Revision).Allowed, f.ToString());
                foreach (var f in Always) Check(CompatPolicy.Decide(f, d, db.Revision).Allowed, "never blocked: " + f);
                Equal(overclock, CompatPcWide.Block(CompatFeature.Overclock, db, snap, known) == null, "overclock");
                Equal(fpsSession, CompatPcWide.Block(CompatFeature.FpsMeasurement, db, snap, known) == null, "fps session");
            });

        Situation("ordinary offline game", puzzle, Fx.Snap(new[] { "puzzle" }), true, true, true);
        Situation("listed protected game running", Fx.Exe("League of Legends.exe"), Fx.Snap(new[] { "League of Legends", "vgc" }), false, false, false);
        Situation("listed protected game not running (its own card; the PC-wide features stay open)", Fx.Exe("cs2.exe"), Fx.Snap(), false, true, true);
        Situation("another, ordinary game while a protected one is only installed", puzzle,
                  Fx.Snap(new[] { "puzzle" }, paths: new[] { @"C:\Program Files (x86)\Steam\steamapps\common\ELDEN RING\Game\eldenring.exe" }), true, true, true);
        Situation("unlisted game with anti-cheat files, known to the app", new GameTarget("puzzle.exe", indie, null),
                  Fx.Snap(new[] { "puzzle" }, paths: new[] { @"D:\Indie\Puzzle\GameGuard" }), false, false, false, new[] { indie });
        Situation("the same game once it is closed", new GameTarget("puzzle.exe", indie, null),
                  Fx.Snap(paths: new[] { @"D:\Indie\Puzzle\GameGuard" }), false, true, true, new[] { indie });
        Situation("unidentified window", new GameTarget(null, null, null), Fx.Snap(), false, true, true);
        Situation("another game's anti-cheat running: EAC (scope unknown)", puzzle, Fx.Snap(new[] { "puzzle", "EasyAntiCheat_EOS" }), false, false, false);
        Situation("another game's anti-cheat running: BattlEye service (scope unknown)", puzzle, Fx.Snap(new[] { "puzzle" }, new[] { "BEService" }), false, false, false);
        Situation("Vanguard alone, no Riot game", puzzle, Fx.Snap(new[] { "puzzle", "vgc", "vgtray" }, new[] { "vgc", "vgk" }), true, true, true);
        Situation("process list unread", puzzle, Fx.Snap(read: false), false, false, false);

        Test("EAC and BattlEye stay of unknown scope in the shipped list", () =>
        {
            foreach (var id in new[] { "eac", "battleye" }) Equal(AntiCheatScope.Unknown, db.AntiCheat(id)!.Scope, id);
        });

        // ------------------------------------------------ the whole-PC rule
        Test("pc-wide: a game the app knows but that runs without anti-cheat files blocks nothing", () =>
            Check(CompatPcWide.Block(CompatFeature.Overclock, db, Fx.Snap(new[] { "puzzle" }), new[] { indie }) == null, "puzzle"));

        Test("pc-wide: an emergency block for every game counts with no game running; for one game only while it runs", () =>
        {
            CompatDb Em(string game, string feature) => V2.Db("\"emergency\": []",
                $"\"emergency\": [{{ \"id\": \"e\", \"game\": \"{game}\", \"feature\": \"{feature}\", \"reason\": \"확인 중\", \"from\": \"2026-12-10\" }}]");
            foreach (var f in new[] { CompatFeature.FpsMeasurement, CompatFeature.Overclock })
            {
                Check(CompatPcWide.Block(f, Em("*", CompatText.Code(f)), V2.Snap())?.Contains("긴급 차단") == true, "all games: " + f);
                Check(CompatPcWide.Block(f, Em("*", "*"), V2.Snap())?.Contains("긴급 차단") == true, "every risky feature: " + f);
                Check(CompatPcWide.Block(f, Em("*", "frameGeneration"), V2.Snap()) == null, "frame generation's block is not this one's: " + f);
                Check(CompatPcWide.Block(f, Em("cs", CompatText.Code(f)), V2.Snap()) == null, "one game, not running: " + f);
                Check(CompatPcWide.Block(f, Em("cs", CompatText.Code(f)), V2.Snap(new[] { "counter" })) != null, "one game, running: " + f);
            }
        });

        Test("a block of frame generation alone leaves everything else open, the measurement baseline too", () =>
        {
            var em = V2.Db("\"emergency\": []", "\"emergency\": [{ \"id\": \"e\", \"game\": \"*\", \"feature\": \"frameGeneration\", \"reason\": \"확인 중\", \"from\": \"2026-12-10\" }]");
            var d = CompatDetector.Detect(em, puzzle, V2.Snap(new[] { "puzzle" }));
            foreach (var f in CompatText.All) Equal(f != CompatFeature.FrameGeneration, CompatPolicy.Decide(f, d, em.Revision).Allowed, f.ToString());
            Check(CompatPolicy.DecideEngine(EngineRequest.ForRun("off", false, "wgc"), d, em.Revision).Allowed, "baseline (capture only)");
            Check(CompatPolicy.DecideEngine(EngineRequest.ForRun("off", true, "wgc"), d, em.Revision).Allowed, "upscaling only");
        });

        // ------------------------------------------------ reasons
        Test("reasons: overclock names the anti-cheat once and what to do when it stays", () =>
        {
            var why = CompatPcWide.Block(CompatFeature.Overclock, db, Fx.Snap(services: new[] { "xhunter1" }))!;
            Check(why.StartsWith("안티치트(XIGNCODE3)") && why.Contains("다시 시작"), why);
        });

        Test("reasons: an unread process list is said as that, not as an unknown game", () =>
        {
            var why = CompatPolicy.Decide(CompatFeature.FrameGeneration, CompatDetector.Detect(db, puzzle, Fx.Snap(read: false)), db.Revision).Reason;
            Check(why.Contains("프로그램 목록을 읽지 못해서") && !why.Contains("어떤 게임인지"), why);
        });

        Test("reasons: the runtime stop names what was running", () =>
        {
            var d = CompatDetector.Detect(db, puzzle, Fx.Snap(new[] { "EasyAntiCheat" }));
            Check(CompatPolicy.RuntimeStop(EngineRequest.ForRun("x2", true, "wgc"), d, 1)!.StartsWith("프레임 생성 · 업스케일을 바로"), "both");
            Check(CompatPolicy.RuntimeStop(EngineRequest.ForRun("off", false, "wgc"), d, 1)!.StartsWith("화면 캡처를 바로"), "measurement baseline");
        });

        // ------------------------------------------------ putting back
        Test("per-game settings made before a game was blocked: exactly those go back", () =>
        {
            BoostBackup B(string feature, string kind, string target) => new() { Feature = feature, Kind = kind, Target = target };
            var all = new List<BoostBackup>
            {
                B("cpu.priority", "ifeo", "cs2.exe"), B("gpu.driver", "nv", "cs2.exe"), B("cpu.priority", "ifeo", "puzzle.exe"),
                B("gpu.hags", "hags", ""), B("gpu.oc", "oc", ""), B("cpu.power", "power", ""), B("gpu.highperf", "hkcu", @"D:\x\cs2.exe"),
            };
            var asked = new List<string>();
            var back = RestoreRules.BlockedPerGame(all, new[] { indie }, t => { asked.Add(t); return t == "cs2.exe" ? "blocked" : null; });
            Check(back.SequenceEqual(all.Take(2)), string.Join(", ", back.Select(b => b.Feature + " " + b.Target)));
            Check(asked.Contains(indie), "judged by its full path when the list of games has it");
        });

        Test("an engine that ignores quit is ended and Exited still fires (cursor, frame limit and page depend on it)", () =>
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
            if (string.Equals(System.IO.Path.GetFileNameWithoutExtension(psi.FileName), "dotnet", StringComparison.OrdinalIgnoreCase))
                psi.ArgumentList.Add(typeof(AuditTests).Assembly.Location);
            psi.ArgumentList.Add(Hang);
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            int exited = 0;
            p.Exited += (_, _) => Interlocked.Increment(ref exited);
            p.Start();
            bool asked = false;
            EngineEnd.Stop(p, () => asked = true, waitMs: 300);
            Check(asked, "asked to quit first");
            Equal(1, exited, "Exited, before Stop returned");
        });
    }

    /// A remote switch (Services/Update/RemoteSwitches.cs) and protection mode end a running engine the same way: one
    /// watch asks both, and Stop, the only way out, goes through EngineEnd (the clean-up tested above).
    private static void OneWayToStop()
    {
        Test("a remote switch and protection mode end the engine through the same clean-up", () =>
        {
            var s = System.IO.File.ReadAllText(System.IO.Path.Combine(NamesTests.AppDir(), "Services", "FrameGenEngine.cs")).ReplaceLineEndings("\n");
            var watch = s[s.IndexOf("private void CompatWatch(", StringComparison.Ordinal)..s.IndexOf("private void Watch(", StringComparison.Ordinal)];
            Check(watch.Contains("RemoteSwitches.BlockedFor(request, measure) ?? GameCompat.GameCompatGuard.RuntimeStop(target, request)"), "one watch asks both");
            Check(watch.Contains("CompatStopped?.Invoke(reason);\n                Stop();") && !watch.Contains("Kill("), "either reason: Stop");
            var stop = s[s.IndexOf("public void Stop()", StringComparison.Ordinal)..s.IndexOf("public void Dispose()", StringComparison.Ordinal)];
            Check(stop.Contains("EngineEnd.Stop(p,") && !stop.Contains("p.Dispose()"), "Stop ends the engine through EngineEnd");
        });
    }

    /// Main's argument for the child that will not quit.
    public const string Hang = "--hang";
}
