// v2: per-feature policy, game identification, anti-cheat ownership, the signed list from the server.
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SystemBoost.App.Services.GameCompat;
using static SystemBoost.GameCompat.Tests.T;

namespace SystemBoost.GameCompat.Tests;

internal static class V2Tests
{
    private static readonly string[] Forbidden = { "안전", "정지되지 않", "탐지되지 않", "우회", "걱정 없" };

    private static CompatDetection D(CompatDb db, string exe, string[]? procs = null, string[]? services = null,
                                     string? dir = null, string[]? paths = null, string? today = "2026-12-10") =>
        CompatDetector.Detect(db, Fx.Exe(exe, dir), V2.Snap(procs, services, paths, today: today));

    private static bool Allowed(CompatFeature f, CompatDetection d, CompatDb db) => CompatPolicy.Decide(f, d, db.Revision).Allowed;

    public static void Run()
    {
        Features();
        Identification();
        Ownership();
        Runtime();
        Lists();
        Signed();
    }

    // ------------------------------------------------------------------ per-feature policy
    private static void Features()
    {
        var db = V2.Db();
        var safe = new[] { CompatFeature.CpuMonitoring, CompatFeature.GpuMonitoring, CompatFeature.TemperatureMonitoring,
                           CompatFeature.WindowsOptimization, CompatFeature.SettingsRecommendation };
        var risky = new[] { CompatFeature.FrameGeneration, CompatFeature.Upscaling, CompatFeature.ScreenCapture, CompatFeature.Overlay,
                            CompatFeature.FpsMeasurement, CompatFeature.PerGameSettings };

        Test("v2 per feature: protected game blocks every game-touching feature and keeps the reading ones", () =>
        {
            var d = D(db, "owner.exe");
            foreach (var f in risky) Check(!Allowed(f, d, db), "blocked: " + f);
            foreach (var f in safe) Check(Allowed(f, d, db), "allowed: " + f);
        });

        Test("v2 per feature: the same for a game the list restricts officially (no anti-cheat found)", () =>
        {
            var r = Fx.SmallDb();
            var d = CompatDetector.Detect(r, Fx.Exe("restr.exe"), Fx.Snap());
            foreach (var f in risky) Check(!CompatPolicy.Decide(f, d, r.Revision).Allowed, "blocked: " + f);
            foreach (var f in safe) Check(CompatPolicy.Decide(f, d, r.Revision).Allowed, "allowed: " + f);
        });

        Test("v2 per feature: a game without anti-cheat gets everything; only window features ask the notice", () =>
        {
            var d = D(db, "indie.exe");
            foreach (var f in CompatText.All)
            {
                var dec = CompatPolicy.Decide(f, d, db.Revision);
                Check(dec.Allowed, "allowed: " + f);
                Equal(f is CompatFeature.FrameGeneration or CompatFeature.Upscaling or CompatFeature.ScreenCapture, dec.NeedsNotice, "notice " + f);
            }
        });

        Test("v2 per feature: a rule of one feature blocks only that feature, even a reading one", () =>
        {
            var r = V2.Db("\"features\": {} },\n    { \"id\": \"gg\"", "\"features\": { \"gpuMonitoring\": \"notRecommended\" } },\n    { \"id\": \"gg\"");
            var d = CompatDetector.Detect(r, Fx.Exe("owner.exe"), V2.Snap());
            Check(!CompatPolicy.Decide(CompatFeature.GpuMonitoring, d, r.Revision).Allowed, "gpu monitoring by its own rule");
            Check(CompatPolicy.Decide(CompatFeature.CpuMonitoring, d, r.Revision).Allowed, "cpu monitoring");
        });

        Test("v2 per feature: an official restriction needs an official source (refused list)", () =>
        {
            var (bad, errors) = V2.Try("\"features\": {} },\n    { \"id\": \"gg\"", "\"features\": { \"overlay\": \"restricted\" } },\n    { \"id\": \"gg\"");
            Check(bad == null && Fx.HasError(errors, "official source"), string.Join(";", errors));
        });

        Test("v2 frame generation and upscaling have separate policies", () =>
        {
            var fg = D(db, "fgok.exe");
            Check(Allowed(CompatFeature.FrameGeneration, fg, db), "fg allowed in fgok");
            Check(!Allowed(CompatFeature.Upscaling, fg, db), "upscaling not in fgok");
            var up = D(db, "upok.exe");
            Check(Allowed(CompatFeature.Upscaling, up, db), "upscaling allowed in upok");
            Check(!Allowed(CompatFeature.FrameGeneration, up, db), "fg not in upok");
            // an upscale-only run in upok asks upscaling only; switching the multiplier on is judged then
            var run = EngineRequest.ForRun("off", true, "wgc");
            Check(!run.FrameGeneration && run.Features().SequenceEqual(new[] { CompatFeature.Upscaling }), "upscale-only run");
            Check(CompatPolicy.DecideEngine(run, up, db.Revision).Allowed, "upscale-only allowed in upok");
            Check(!CompatPolicy.DecideEngine(EngineRequest.ForRun("x2", true, "wgc"), up, db.Revision).Allowed, "fg+upscale blocked in upok");
            Check(!CompatPolicy.DecideEngine(EngineRequest.ForRun("x2", false, "dxgi"), fg, db.Revision).Allowed, "dxgi capture judged on its own");
            Check(EngineRequest.ForRun("off", false, "wgc").Features().SequenceEqual(new[] { CompatFeature.ScreenCapture }), "measure baseline = capture");
        });

        Test("v2 overclock: blocked while a protected game runs, allowed when none does", () =>
        {
            var pc = CompatDetector.Detect(db, new GameTarget(null, null, null), V2.Snap(new[] { "explorer" }));
            Check(Allowed(CompatFeature.Overclock, pc, db), "nothing running");
            var running = D(db, "owner.exe", new[] { "owner" });
            var dec = CompatPolicy.Decide(CompatFeature.Overclock, running, db.Revision);
            Check(!dec.Allowed && dec.Reason.Contains("끈 뒤"), dec.Reason);
            var acOnly = CompatDetector.Detect(db, new GameTarget(null, null, null), V2.Snap(new[] { "GameMon.des" }));
            Check(!Allowed(CompatFeature.Overclock, acOnly, db), "an anti-cheat of unknown scope running");
            var vg = CompatDetector.Detect(db, new GameTarget(null, null, null), V2.Snap(new[] { "vgc" }));
            Check(Allowed(CompatFeature.Overclock, vg, db), "resident Vanguard alone");
            var unread = CompatDetector.Detect(db, new GameTarget(null, null, null), V2.Snap(read: false));
            Check(!Allowed(CompatFeature.Overclock, unread, db), "process list unread fails closed");
        });

        Test("v2 per-game settings (IFEO, driver profile, frame limit) are blocked in protected games", () =>
        {
            Check(!Allowed(CompatFeature.PerGameSettings, D(db, "owner.exe"), db), "protected");
            Check(Allowed(CompatFeature.PerGameSettings, D(db, "indie.exe"), db), "no anti-cheat");
            Equal(FeatureKind.GameSpecificSettings, CompatFeatures.KindOf(CompatFeature.PerGameSettings), "kind");
        });

        Test("v2 FPS measurement (ETW) is not counted as untouched: blocked in protected games", () =>
        {
            Equal(FeatureKind.ObservesGame, CompatFeatures.KindOf(CompatFeature.FpsMeasurement), "kind");
            Check(!Allowed(CompatFeature.FpsMeasurement, D(db, "owner.exe"), db), "protected");
        });

        Test("v2 every feature has how/why texts without promises, and twelve features are listed once", () =>
        {
            Equal(12, CompatText.All.Count, "count");
            Equal(12, CompatText.All.Distinct().Count(), "distinct");
            foreach (var f in CompatText.All)
            {
                Check(CompatFeatures.How(f).Length > 10 && CompatFeatures.Why(f).Length > 10, "text " + f);
                foreach (var bad in Forbidden) Check(!CompatFeatures.How(f).Contains(bad) && !CompatFeatures.Why(f).Contains(bad), $"{f}: {bad}");
                Check(CompatText.TryParseFeature(CompatText.Code(f), out var back) && back == f, "code round trip " + f);
            }
            Check(CompatFeatures.How(CompatFeature.Upscaling).Contains("커서"), "upscaling names the cursor change");
        });

        Test("v2 decisions never promise safety, for every feature and fixture game", () =>
        {
            foreach (var exe in new[] { "owner.exe", "gg.exe", "riot.exe", "fgok.exe", "upok.exe", "counter.exe", "indie.exe" })
                foreach (var dec in CompatPolicy.DecideAll(D(db, exe, new[] { "EasyAntiCheat" }), db.Revision))
                    foreach (var bad in Forbidden) Check(!dec.Reason.Contains(bad), $"{exe} {dec.Feature}: {bad}");
        });
    }

    // ------------------------------------------------------------------ identification
    private static void Identification()
    {
        var db = V2.Db();

        Test("v2 identify: a renamed program in a listed install folder is that game", () =>
        {
            var d = CompatDetector.Detect(db, new GameTarget("renamed.exe", @"D:\SteamLibrary\steamapps\common\Counter Game Folder\bin\win64\renamed.exe", null), V2.Snap());
            Check(d.Entry?.Id == "cs" && d.MatchedBy == "설치 폴더", d.Entry?.Id + " " + d.MatchedBy);
        });

        Test("v2 identify: a child process in an Epic / Nexon / Riot layout folder", () =>
        {
            foreach (var path in new[] { @"C:\Program Files\Epic Games\Owner Game\Binaries\Win64\owner-child.exe",
                                         @"C:\Nexon\Owner Game\child.exe", @"C:\Riot Games\Owner Game\live\child.exe",
                                         @"C:\Program Files (x86)\Owner Game\_retail_\child.exe", @"C:\Smilegate\Owner Game\Binaries\x.exe" })
                Equal("owner", CompatDetector.Detect(db, new GameTarget(Path.GetFileName(path), path, null), V2.Snap()).Entry?.Id, path);
        });

        Test("v2 identify: a listed program name wins over its folder (misidentification guard)", () =>
        {
            var d = CompatDetector.Detect(db, new GameTarget("owner.exe", @"D:\Games\Counter Game Folder\owner.exe", null), V2.Snap());
            Equal("owner", d.Entry?.Id, "by exe");
        });

        Test("v2 identify: an unrelated program in a plain folder stays unlisted (no over-blocking)", () =>
        {
            var d = CompatDetector.Detect(db, new GameTarget("notepad++.exe", @"C:\Program Files\Notepad++\notepad++.exe", null), V2.Snap());
            Check(d.Entry == null && !d.Protected && Allowed(CompatFeature.FrameGeneration, d, db), "unlisted, allowed");
        });

        Test("v2 identify: launchers are not games (built in and from the list)", () =>
        {
            foreach (var exe in new[] { "steam.exe", "EpicGamesLauncher.exe", "Battle.net.exe", "RiotClientServices.exe", "MyLauncher.exe" })
            {
                var d = CompatDetector.Detect(db, new GameTarget(exe, null, null), V2.Snap());
                Equal(CompatIdentity.Launcher, d.Kind, exe);
                var dec = CompatPolicy.Decide(CompatFeature.FrameGeneration, d, db.Revision);
                Check(!dec.Allowed && dec.Reason.Contains("런처"), dec.Reason);
            }
        });

        Test("v2 identify: the bench scene and SystemBoost's own window are always allowed", () =>
        {
            var bench = CompatDetector.Detect(db, new GameTarget("sb_bench_scene.exe", @"C:\dev\SystemBoost\tools\bench-scene\build\sb_bench_scene.exe", null),
                                              V2.Snap(new[] { "EasyAntiCheat" }));
            Equal(CompatIdentity.Self, bench.Kind, "bench");
            foreach (var f in CompatText.All.Where(f => f != CompatFeature.Overclock))
                Check(Allowed(f, bench, db), "bench " + f);
            var own = CompatDetector.Detect(db, new GameTarget(null, null, null, OwnProcess: true), V2.Snap());
            Check(own.Kind == CompatIdentity.Self && own.Identified && Allowed(CompatFeature.FrameGeneration, own, db), "own window");
        });

        Test("v2 identify: a game renamed to sb_bench_scene.exe stays the game", () =>
        {
            var inGame = CompatDetector.Detect(db, new GameTarget("sb_bench_scene.exe", @"D:\SteamLibrary\steamapps\common\Owner Game\bench-scene\sb_bench_scene.exe", null), V2.Snap());
            Check(inGame.Kind == CompatIdentity.Game && inGame.Entry?.Id == "owner", "owner folder");
            var withAc = CompatDetector.Detect(db, new GameTarget("sb_bench_scene.exe", @"E:\x\bench-scene\sb_bench_scene.exe", null),
                                               V2.Snap(paths: new[] { @"E:\x\bench-scene\EasyAntiCheat" }));
            Check(withAc.Kind == CompatIdentity.Game && withAc.Protected, "anti-cheat files next to it");
            var elsewhere = CompatDetector.Detect(db, new GameTarget("sb_bench_scene.exe", @"E:\x\sb_bench_scene.exe", null), V2.Snap());
            Check(elsewhere.Kind == CompatIdentity.Game, "not in a bench-scene folder");
        });

        Test("v2 identify: install folder layouts", () =>
        {
            Check(CompatDetector.InstallFolders(@"D:\SteamLibrary\steamapps\common\PUBG\TslGame\Binaries\Win64\TslGame.exe").Contains("PUBG"), "steam");
            Check(CompatDetector.InstallFolders(@"C:\Program Files\Epic Games\Fortnite\FortniteGame\x.exe").Contains("Fortnite"), "epic");
            Check(CompatDetector.InstallFolders(@"C:\game.exe").Count == 0, "drive root");
            Check(CompatDetector.InstallFolders(null).Count == 0, "null");
        });

        Test("v2 shipped list: real install folders map to their games", () =>
        {
            var s = Fx.Shipped();
            Equal("counter-strike-2", CompatDetector.Detect(s, new GameTarget("x.exe", @"D:\SteamLibrary\steamapps\common\Counter-Strike Global Offensive\game\bin\win64\x.exe", null), Fx.Snap()).Entry?.Id, "cs2");
            Equal("fortnite", CompatDetector.Detect(s, new GameTarget("y.exe", @"C:\Program Files\Epic Games\Fortnite\FortniteGame\Binaries\Win64\y.exe", null), Fx.Snap()).Entry?.Id, "fortnite");
            Equal("valorant", CompatDetector.Detect(s, new GameTarget("z.exe", @"C:\Riot Games\VALORANT\live\z.exe", null), Fx.Snap()).Entry?.Id, "valorant");
            Equal("overwatch-2", CompatDetector.Detect(s, new GameTarget("w.exe", @"C:\Program Files (x86)\Overwatch\_retail_\w.exe", null), Fx.Snap()).Entry?.Id, "overwatch");
            Equal("maplestory", CompatDetector.Detect(s, new GameTarget("m.exe", @"C:\Nexon\MapleStory\m.exe", null), Fx.Snap()).Entry?.Id, "maple");
            Equal("lost-ark", CompatDetector.Detect(s, new GameTarget("l.exe", @"C:\Smilegate\Games\LOSTARK\Binaries\Win64\l.exe", null), Fx.Snap()).Entry?.Id, "lost ark");
        });
    }

    // ------------------------------------------------------------------ anti-cheat ownership
    private static void Ownership()
    {
        var db = V2.Db();

        Test("v2 another game's per-game anti-cheat (EAC, owner running) does not block an unrelated game", () =>
        {
            var d = D(db, "indie.exe", new[] { "owner", "EasyAntiCheat" });
            Check(!d.Protected, "not protected");
            Check(d.Hits.Single().OwnerGame == "Owner Game", "put down to its game");
            var dec = CompatPolicy.Decide(CompatFeature.FrameGeneration, d, db.Revision);
            Check(dec.Allowed && dec.Reason.Contains("다른 게임(Owner Game)"), dec.Reason);
            Check(CompatPolicy.Describe(d).Any(l => l.Contains("판단에서 뺐어요")), "shown on the page");
        });

        Test("v2 the same anti-cheat with no game of its own running keeps the block", () =>
        {
            var dec = CompatPolicy.Decide(CompatFeature.FrameGeneration, D(db, "indie.exe", new[] { "EasyAntiCheat" }), db.Revision);
            Check(!dec.Allowed && dec.Reason.Contains("확인되지 않아서"), dec.Reason);
        });

        Test("v2 an anti-cheat of unknown scope (GameGuard) blocks even while its game runs", () =>
        {
            var d = D(db, "indie.exe", new[] { "gg", "GameMon.des" });
            Check(d.Protected && d.Hits.Single().OwnerGame == null, "still linked");
        });

        Test("v2 a target with the anti-cheat's own files stays blocked though another game owns a running instance", () =>
        {
            var d = D(db, "mod.exe", new[] { "owner", "EasyAntiCheat" }, dir: @"E:\Games\Mod", paths: new[] { @"E:\Games\Mod\EasyAntiCheat" });
            Check(d.Protected && d.Hits.Single().Linked, "own files win");
        });

        Test("v2 the owner game itself is still protected", () =>
            Check(D(db, "owner.exe", new[] { "owner", "EasyAntiCheat" }).Protected, "owner"));

        Test("v2 a format 1 list (no scope) keeps blocking for any game", () =>
        {
            var old = Fx.SmallDb();
            var d = CompatDetector.Detect(old, Fx.Exe("indie.exe"), Fx.Snap(new[] { "prot", "EasyAntiCheat" }));
            Check(d.Protected, "format 1 eac counts");
        });

        Test("v2 refused: a perGame scope without what it rests on", () =>
        {
            var (bad, errors) = V2.Try("\"scopeNote\": \"Started by the protected game's bootstrapper for that game's session and stops after it.\",", "");
            Check(bad == null && Fx.HasError(errors, "scopeNote"), string.Join(";", errors));
        });

        Test("v2 refused: scope and resident disagree", () =>
        {
            var (bad, errors) = V2.Try("\"resident\": true, \"scope\": \"resident\"", "\"resident\": true, \"scope\": \"unknown\"");
            Check(bad == null && Fx.HasError(errors, "disagree"), string.Join(";", errors));
        });
    }

    // ------------------------------------------------------------------ while running
    private static void Runtime()
    {
        var db = V2.Db();
        var req = EngineRequest.ForRun("x2", false, "wgc");

        Test("v2 runtime: the game exits and starts again: the same decision each time", () =>
        {
            var target = new GameTarget("indie.exe", @"D:\Games\Indie\indie.exe", null);
            Check(CompatPolicy.RuntimeStop(req, CompatDetector.Detect(db, target, V2.Snap(new[] { "indie" })), db.Revision) == null, "running");
            Check(CompatPolicy.RuntimeStop(req, CompatDetector.Detect(db, target, V2.Snap()), db.Revision) == null, "exited");
            Check(CompatPolicy.RuntimeStop(req, CompatDetector.Detect(db, target, V2.Snap(new[] { "indie" })), db.Revision) == null, "restarted");
            var prot = new GameTarget("owner.exe", null, null);
            Check(CompatPolicy.RuntimeStop(req, CompatDetector.Detect(db, prot, V2.Snap(new[] { "owner" })), db.Revision) != null, "protected running");
            Check(CompatPolicy.RuntimeStop(req, CompatDetector.Detect(db, prot, V2.Snap()), db.Revision) != null, "protected restarted later");
        });

        Test("v2 runtime: anti-cheat state changes while running", () =>
        {
            Check(CompatPolicy.RuntimeStop(req, D(db, "indie.exe", new[] { "indie" }), db.Revision) == null, "clean");
            // another game starts with its own EAC: keeps running
            Check(CompatPolicy.RuntimeStop(req, D(db, "indie.exe", new[] { "indie", "owner", "EasyAntiCheat" }), db.Revision) == null, "owner's EAC");
            // that game exits but its EAC is still there: nothing to put it down to, so stop
            var why = CompatPolicy.RuntimeStop(req, D(db, "indie.exe", new[] { "indie", "EasyAntiCheat" }), db.Revision);
            Check(why != null && why.Contains("Easy Anti-Cheat") && why.Contains("원래대로"), why ?? "null");
            // GameGuard appears
            Check(CompatPolicy.RuntimeStop(req, D(db, "indie.exe", new[] { "indie", "GameMon.des" }), db.Revision) != null, "gameguard");
        });

        Test("v2 runtime: an emergency block in a new list stops a running game at once", () =>
        {
            var em = V2.Db("\"emergency\": []", "\"emergency\": [{ \"id\": \"e1\", \"game\": \"*\", \"feature\": \"frameGeneration\", \"reason\": \"엔진 오류 확인 중\", \"from\": \"2026-12-10\" }]");
            var why = CompatPolicy.RuntimeStop(req, D(em, "indie.exe"), em.Revision);
            Check(why != null && why.Contains("긴급 차단") && why.Contains("엔진 오류 확인 중"), why ?? "null");
        });

        Test("v2 stop plan: reason, no restart, engine and its window gone, cursor and driver frame limit back", () =>
        {
            var plan = CompatStopPlan.For(driverLimitSet: true);
            foreach (var s in new[] { StopStep.ShowReason, StopStep.NoAutoRestart, StopStep.StopEngine, StopStep.RemoveOutputWindow,
                                      StopStep.RestoreCursor, StopStep.RestoreDriverFrameLimit })
                Check(plan.Contains(s), "missing " + s);
            Check(plan.ToList().IndexOf(StopStep.NoAutoRestart) < plan.ToList().IndexOf(StopStep.StopEngine), "no restart before stopping");
            Check(!CompatStopPlan.For(false).Contains(StopStep.RestoreDriverFrameLimit), "no limit, nothing to put back");
            Check(CompatStopPlan.For(false).Contains(StopStep.RestoreCursor), "cursor always");
        });
    }

    // ------------------------------------------------------------------ lists: validity, emergency, format 2 rules
    private static void Lists()
    {
        Test("v2 expired entry: an official allowance stops counting after validUntil", () =>
        {
            var db = V2.Db();
            Check(Allowed(CompatFeature.FrameGeneration, D(db, "fgok.exe", today: "2027-01-31"), db), "last valid day");
            var after = D(db, "fgok.exe", today: "2027-02-01");
            Check(after.EntryExpired, "expired");
            var dec = CompatPolicy.Decide(CompatFeature.FrameGeneration, after, db.Revision);
            Check(!dec.Allowed && dec.Reason.Contains("기간"), dec.Reason);
            Check(Allowed(CompatFeature.CpuMonitoring, after, db), "reading features unchanged");
        });

        Test("v2 emergency: global, per game, per feature; wins over an official allowance", () =>
        {
            var db = V2.Db("\"emergency\": []",
                "\"emergency\": [{ \"id\": \"e1\", \"game\": \"fgok\", \"feature\": \"frameGeneration\", \"reason\": \"게임사 문의 중\", \"from\": \"2026-12-10\" }," +
                " { \"id\": \"e2\", \"game\": \"*\", \"feature\": \"overlay\", \"reason\": \"표시 창 점검\", \"from\": \"2026-12-10\" }]");
            Check(!Allowed(CompatFeature.FrameGeneration, D(db, "fgok.exe"), db), "official allowance overruled");
            Check(Allowed(CompatFeature.FrameGeneration, D(db, "indie.exe"), db), "other games keep frame generation");
            Check(!Allowed(CompatFeature.Overlay, D(db, "indie.exe"), db), "global overlay block");
            Check(Allowed(CompatFeature.CpuMonitoring, D(db, "indie.exe"), db), "monitoring untouched");
            var all = V2.Db("\"emergency\": []", "\"emergency\": [{ \"id\": \"e3\", \"game\": \"*\", \"feature\": \"*\", \"reason\": \"점검\", \"from\": \"2026-12-10\" }]");
            Check(!Allowed(CompatFeature.Upscaling, D(all, "indie.exe"), all) && Allowed(CompatFeature.GpuMonitoring, D(all, "indie.exe"), all), "* = risky features only");
        });

        Test("v2 refused: emergency for an unknown game or feature, or without a reason", () =>
        {
            foreach (var (from, to, err) in new[]
            {
                ("\"emergency\": []", "\"emergency\": [{ \"id\": \"e\", \"game\": \"nope\", \"feature\": \"*\", \"reason\": \"x\", \"from\": \"2026-12-10\" }]", "unknown game"),
                ("\"emergency\": []", "\"emergency\": [{ \"id\": \"e\", \"game\": \"*\", \"feature\": \"warp\", \"reason\": \"x\", \"from\": \"2026-12-10\" }]", "unknown feature"),
                ("\"emergency\": []", "\"emergency\": [{ \"id\": \"e\", \"game\": \"*\", \"feature\": \"*\", \"reason\": \" \", \"from\": \"2026-12-10\" }]", "no reason"),
            })
            {
                var (bad, errors) = V2.Try(from, to);
                Check(bad == null && Fx.HasError(errors, err), string.Join(";", errors));
            }
        });

        Test("v2 refused: format 2 entry without validUntil, or ending before it was checked; format 3", () =>
        {
            var (a, ea) = V2.Try("\"checked\": \"2026-12-10\", \"validUntil\": \"2027-03-10\", \"sources\": [], \"notes\": \"\", \"features\": {} },\n    { \"id\": \"gg\"",
                                 "\"checked\": \"2026-12-10\", \"sources\": [], \"notes\": \"\", \"features\": {} },\n    { \"id\": \"gg\"");
            Check(a == null && Fx.HasError(ea, "validUntil"), string.Join(";", ea));
            var (b, eb) = V2.Try("\"validUntil\": \"2027-03-10\", \"sources\": [], \"notes\": \"\", \"features\": {} },\n    { \"id\": \"gg\"",
                                 "\"validUntil\": \"2026-01-01\", \"sources\": [], \"notes\": \"\", \"features\": {} },\n    { \"id\": \"gg\"");
            Check(b == null && Fx.HasError(eb, "before checked"), string.Join(";", eb));
            var (c, ec) = V2.Try("\"format\": 2", "\"format\": 3");
            Check(c == null && Fx.HasError(ec, "format"), string.Join(";", ec));
        });

        Test("v2 shipped list: format 2, every game has a validity date and install folders; no anti-cheat is per game", () =>
        {
            var s = Fx.Shipped();
            Equal(2, s.FileFormat, "format");
            foreach (var g in s.Games)
            {
                Check(CompatDb.IsDate(g.ValidUntil) && string.CompareOrdinal(g.ValidUntil, g.Checked) >= 0, g.Id + " validUntil");
                Check(g.Folders.Count > 0, g.Id + " folders");
            }
            // no vendor has stated that a running instance leaves other games alone: every non-resident anti-cheat
            // counts for every game until the list carries such a statement (scopeSources) and says perGame
            Equal(AntiCheatScope.Unknown, s.AntiCheat("eac")!.Scope, "eac");
            Equal(AntiCheatScope.Unknown, s.AntiCheat("battleye")!.Scope, "battleye");
            foreach (var ac in s.AntiCheats)
                Check(ac.Scope != AntiCheatScope.PerGame, ac.Id + " is not per game");
            Equal(AntiCheatScope.Unknown, s.AntiCheat("gameguard")!.Scope, "gameguard");
            Equal(AntiCheatScope.Resident, s.AntiCheat("vanguard")!.Scope, "vanguard");
            Check(s.Emergency.Count == 0, "no emergency in the shipped list");
        });

        Test("v2 shipped list: every researched game blocks every game-touching feature", () =>
        {
            var s = Fx.Shipped();
            foreach (var g in s.Games)
            {
                var d = CompatDetector.Detect(s, new GameTarget(g.Exe[0], null, null), Fx.Snap() with { Today = "2026-12-10" });
                foreach (var f in CompatText.All.Where(CompatFeatures.Risky).Where(f => f != CompatFeature.Overclock))
                    Check(!CompatPolicy.Decide(f, d, s.Revision).Allowed, $"{g.Id} {f}");
            }
        });

        Test("v2 shipped list: a running EAC or BattlEye keeps blocking an unlisted game while a listed game that uses it runs", () =>
        {
            var s = Fx.Shipped();
            foreach (var (acId, proc) in new[] { ("eac", "EasyAntiCheat"), ("battleye", "BEService") })
            {
                var owner = s.Games.First(g => g.AntiCheat.Contains(acId));
                var running = new[] { System.IO.Path.GetFileNameWithoutExtension(owner.Exe[0]), proc };
                var d = CompatDetector.Detect(s, new GameTarget("indie.exe", @"E:\Indie\indie.exe", null),
                                              Fx.Snap(running) with { Today = "2026-12-10" });
                Check(d.Protected, acId + ": protected");
                Check(d.Hits.Any(h => h.AntiCheatId == acId && h.Linked && h.OwnerGame == null), acId + ": counted for the target");
                var dec = CompatPolicy.Decide(CompatFeature.FrameGeneration, d, s.Revision);
                Check(!dec.Allowed, acId + ": " + dec.Reason);
            }
        });

        Test("v2 shipped list with EAC switched to perGame (an official statement listed) puts it down to its game", () =>
        {
            // the scoping mechanism stays for when a vendor states it: only the list changes
            string json = Fx.ShippedJson;
            int at = json.IndexOf("\"id\": \"eac\"", StringComparison.Ordinal);
            int sc = json.IndexOf("\"scope\": \"unknown\"", at, StringComparison.Ordinal);
            json = json[..sc] + "\"scope\": \"perGame\"" + json[(sc + "\"scope\": \"unknown\"".Length)..];
            var s = CompatDb.Parse(json, out var errors);
            Check(s != null, string.Join("; ", errors));
            var owner = s!.Games.First(g => g.AntiCheat.Contains("eac"));
            var running = new[] { System.IO.Path.GetFileNameWithoutExtension(owner.Exe[0]), "EasyAntiCheat" };
            var d = CompatDetector.Detect(s, new GameTarget("indie.exe", @"E:\Indie\indie.exe", null),
                                          Fx.Snap(running) with { Today = "2026-12-10" });
            Check(!d.Protected && d.Hits.Single(h => h.AntiCheatId == "eac").OwnerGame == owner.Name, "put down to " + owner.Name);
        });

        Test("v2 installed games: by install folder under library roots, or running", () =>
        {
            var db = V2.Db();
            var snap = V2.Snap(new[] { "gg" }, paths: new[] { @"D:\SteamLibrary\steamapps\common\Owner Game" });
            var found = CompatInstalled.Find(db, new[] { @"C:\Program Files\Epic Games", @"D:\SteamLibrary\steamapps\common" }, snap);
            Check(found.Any(f => f.Entry.Id == "owner" && f.Installed && !f.Running && f.Where == @"D:\SteamLibrary\steamapps\common"), "owner installed");
            Check(found.Any(f => f.Entry.Id == "gg" && f.Running && !f.Installed), "gg running");
            Check(found.All(f => f.Entry.Id is "owner" or "gg"), "nothing else");
        });
    }

    // ------------------------------------------------------------------ the signed list
    private static void Signed()
    {
        var shipped = V2.Db();   // revision 10 stands for the list in use
        var key = V2.PublicKey;

        Test("v2 signed: a good newer list is accepted", () =>
        {
            var r = CompatUpdate.Evaluate(V2.Sign(V2.WithRevision(11)), shipped, 0, key, "0.9.0");
            Check(r.Accepted && r.Db!.Revision == 11, r.Message);
        });

        Test("v2 signed: bad signature (other key, tampered payload, no key in the app)", () =>
        {
            Equal(UpdateOutcome.BadSignature, CompatUpdate.Evaluate(V2.Sign(V2.WithRevision(11), V2.OtherKey), shipped, 0, key, "0.9.0").Outcome, "other key");
            var tampered = V2.Sign(V2.WithRevision(11), payloadOverride: V2.WithRevision(11).Replace("\"protected\": true", "\"protected\": false"));
            Equal(UpdateOutcome.BadSignature, CompatUpdate.Evaluate(tampered, shipped, 0, key, "0.9.0").Outcome, "tampered");
            Equal(UpdateOutcome.BadSignature, CompatUpdate.Evaluate(V2.Sign(V2.WithRevision(11)), shipped, 0, "", "0.9.0").Outcome, "no key");
        });

        Test("v2 signed: corrupt data (broken envelope, signed broken list)", () =>
        {
            Equal(UpdateOutcome.BadEnvelope, CompatUpdate.Evaluate("{ not json", shipped, 0, key, "0.9.0").Outcome, "envelope");
            Equal(UpdateOutcome.BadEnvelope, CompatUpdate.Evaluate("{\"format\":\"sb-compat-signed-1\",\"alg\":\"ES256\",\"payload\":\"!!\",\"sig\":\"x\"}", shipped, 0, key, "0.9.0").Outcome, "base64");
            Equal(UpdateOutcome.BadSchema, CompatUpdate.Evaluate(V2.Sign("{\"format\": 2, \"revision\": 11"), shipped, 0, key, "0.9.0").Outcome, "list");
            Equal(UpdateOutcome.BadSchema, CompatUpdate.Evaluate(V2.Sign(V2.WithRevision(11).Replace("\"status\": \"reviewing\"", "\"status\": \"fine\"")), shipped, 0, key, "0.9.0").Outcome, "schema");
        });

        Test("v2 signed: rollback is refused, also after the local copy is gone", () =>
        {
            Equal(UpdateOutcome.Rollback, CompatUpdate.Evaluate(V2.Sign(V2.WithRevision(9)), shipped, 0, key, "0.9.0").Outcome, "older");
            Equal(UpdateOutcome.NotNewer, CompatUpdate.Evaluate(V2.Sign(V2.WithRevision(10)), shipped, 0, key, "0.9.0").Outcome, "same");
            Equal(UpdateOutcome.Rollback, CompatUpdate.Evaluate(V2.Sign(V2.WithRevision(11)), shipped, 12, key, "0.9.0").Outcome, "below the highest seen");
        });

        Test("v2 signed: a list for a newer app is not used", () =>
            Equal(UpdateOutcome.NeedsNewerApp, CompatUpdate.Evaluate(V2.Sign(V2.WithRevision(11).Replace("\"minAppVersion\": \"0.8.22\"", "\"minAppVersion\": \"9.0.0\"")), shipped, 0, key, "0.9.0").Outcome, "min app"));

        var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        Task<CompatFetched> Answer(CompatFetched f) => Task.FromResult(f);

        Test("v2 sync: server unreachable keeps the list and never relaxes", () =>
        {
            var o = CompatSync.RunAsync(shipped, SyncState.Fresh, _ => throw new System.Net.Http.HttpRequestException("offline"), key, "0.9.0", now).Result;
            Check(ReferenceEquals(o.Db, shipped) && !o.Changed && o.State.LastCheckUtc == now && o.State.ETag == null, o.Log);
            foreach (var status in new[] { 500, 503, 429, 403 })
            {
                var e = CompatSync.RunAsync(shipped, SyncState.Fresh, _ => Answer(new(status, null, "oops")), key, "0.9.0", now).Result;
                Check(ReferenceEquals(e.Db, shipped) && !e.Changed, status + " " + e.Log);
            }
        });

        Test("v2 sync: without a public key the server is not asked", () =>
        {
            int asked = 0;
            foreach (var none in new[] { "", " " })
            {
                var o = CompatSync.RunAsync(shipped, SyncState.Fresh, _ => { asked++; return Answer(new(200, null, "{}")); }, none, "0.9.0", now).Result;
                Check(ReferenceEquals(o.Db, shipped) && !o.Changed && o.State == SyncState.Fresh && o.Log == CompatSync.NoKey, o.Log);
            }
            Equal(0, asked, "requests");
            Check(CompatSync.CanVerify(key), "with a key it is");
        });

        Test("v2 sync: ETag sent, 304 keeps the list, accepted list moves ETag and the highest revision", () =>
        {
            string? sent = null;
            var o = CompatSync.RunAsync(shipped, SyncState.Fresh with { ETag = "\"r10\"" }, et => { sent = et; return Answer(new(304, null, null)); }, key, "0.9.0", now).Result;
            Check(sent == "\"r10\"" && !o.Changed && o.State.ETag == "\"r10\"" && o.State.LastSuccessUtc == now, o.Log);
            var a = CompatSync.RunAsync(shipped, SyncState.Fresh, _ => Answer(new(200, "\"r11\"", V2.Sign(V2.WithRevision(11)))), key, "0.9.0", now).Result;
            Check(a.Changed && a.Db.Revision == 11 && a.State.ETag == "\"r11\"" && a.State.HighestSeen == 11 && a.EnvelopeToKeep != null, a.Log);
        });

        Test("v2 sync: a refused list keeps the old ETag (it is asked for again, never trusted)", () =>
        {
            var o = CompatSync.RunAsync(shipped, SyncState.Fresh with { ETag = "\"r10\"" }, _ => Answer(new(200, "\"evil\"", V2.Sign(V2.WithRevision(11), V2.OtherKey))), key, "0.9.0", now).Result;
            Check(!o.Changed && o.State.ETag == "\"r10\"" && o.Log.Contains("서명"), o.Log);
        });

        Test("v2 sync: at most daily while running, at start after an hour", () =>
        {
            var s = SyncState.Fresh with { LastCheckUtc = now };
            Check(!CompatSync.Due(s, now.AddHours(23), false) && CompatSync.Due(s, now.AddHours(24), false), "daily");
            Check(!CompatSync.Due(s, now.AddMinutes(30), true) && CompatSync.Due(s, now.AddHours(2), true), "start");
            Check(CompatSync.Due(SyncState.Fresh, now, false), "never checked");
            Check(CompatSync.Due(s, now.AddHours(-3), false), "clock moved back");
        });

        Test("v2 store: a good local copy is used; a corrupted or unsigned one falls back to the shipped list", () =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "sb-compat-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new CompatStore(dir);
                Check(store.LoadBest(shipped, key, "0.9.0").Source == "shipped", "nothing stored");
                store.SaveEnvelope(V2.Sign(V2.WithRevision(12)));
                var (db, source) = store.LoadBest(shipped, key, "0.9.0");
                Check(source == "server" && db.Revision == 12, "stored copy");
                File.WriteAllText(Path.Combine(dir, "latest.json"), V2.Sign(V2.WithRevision(12)).Replace("\"sig\":\"", "\"sig\":\"A"));
                Check(store.LoadBest(shipped, key, "0.9.0").Source == "shipped", "edited copy ignored");
                File.WriteAllText(Path.Combine(dir, "latest.json"), "garbage");
                Check(store.LoadBest(shipped, key, "0.9.0").Db.Revision == 10, "garbage ignored");
                store.SaveEnvelope(V2.Sign(V2.WithRevision(8)));
                Check(store.LoadBest(shipped, key, "0.9.0").Source == "shipped", "older than the shipped list");
                store.SaveState(new SyncState("\"r12\"", now, now, 12));
                Check(store.LoadState().HighestSeen == 12, "state round trip");
                File.WriteAllText(Path.Combine(dir, "state.json"), "{ broken");
                Check(store.LoadState().HighestSeen == 0, "broken state = fresh");
                for (int i = 0; i < CompatSync.HistoryKeep + 5; i++) store.Log("check", "line " + i, 10);
                var h = store.ReadHistory();
                Check(h.Count == CompatSync.HistoryKeep && h[^1].Contains("line " + (CompatSync.HistoryKeep + 4)), "history kept short");
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        });

        Test("v2 signed: an envelope from the Node signing tool verifies in the app; one changed byte does not", () =>
        {
            using var j = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "node-signed.json")));
            var spki = j.RootElement.GetProperty("spki").GetString()!;
            var env = j.RootElement.GetProperty("envelope").GetString()!;
            var r = CompatUpdate.Evaluate(env, Fx.Shipped(), 0, spki, "0.9.0");
            Check(r.Accepted && r.Db!.Revision == 99, r.Message);
            Equal(UpdateOutcome.BadSignature, CompatUpdate.Evaluate(env, Fx.Shipped(), 0, key, "0.9.0").Outcome, "the test key is not the tool's key");
            var e = CompatSignature.Read(env, out _)!;
            e.Payload[10] ^= 1;
            Check(!CompatSignature.Verify(e, spki), "a changed byte");
        });

        Test("v2 versions", () =>
        {
            Check(AppVersion.AtLeast("0.9.0", "0.8.22") && AppVersion.AtLeast("0.8.22+abc", "0.8.22") && !AppVersion.AtLeast("0.8.21", "0.8.22"), "compare");
            Check(!AppVersion.AtLeast("x", "0.8.22") && !AppVersion.TryParse("7", out _), "bad");
        });
    }
}
