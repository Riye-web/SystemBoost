// One list of anti-cheat programs (AntiCheatNames): ResourceManagers.AntiCheat derives from game-compat.json, and the
// SystemBoost test scene (tools/bench-scene) counts as an identified game without anti-cheat, never as unknown.
using System;
using System.IO;
using System.Linq;
using SystemBoost.App.Services.GameCompat;
using static SystemBoost.GameCompat.Tests.T;

namespace SystemBoost.GameCompat.Tests;

internal static class NamesTests
{
    // ResourceManagers.AntiCheat as 0.8.22 shipped it (a hand-written list then): none may go missing.
    private static readonly string[] Names0822 =
    {
        "EasyAntiCheat", "EasyAntiCheat_EOS", "EasyAntiCheat_Setup", "start_protected_game", "BEService", "BEService_x64",
        "vgc", "vgtray", "vgm", "FACEITClient", "faceit", "FACEITService", "ESEAClient",
        "EAAntiCheat.GameService", "EAAntiCheat.GameServiceLauncher", "PnkBstrA", "PnkBstrB",
        "GameMon", "GameMon.des", "GameMon64", "GameMon64.des", "GameGuard.des", "npggNT.des",
        "xcoronahost.xem", "xxd-0.xem", "x3.xem", "BlackCipher.aes", "BlackCipher64.aes", "BlackCall.aes", "BlackCall64.aes",
        "SGuard64", "SGuardSvc64", "ACE-Tray", "NeacClient",
    };

    internal static string AppDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var app = Path.Combine(d.FullName, "SystemBoost.App");
            if (File.Exists(Path.Combine(app, "SystemBoost.App.csproj"))) return app;
        }
        throw new CheckFailed("app/SystemBoost.App not found above " + AppContext.BaseDirectory);
    }

    public static void Run()
    {
        var shipped = Fx.Shipped();

        Test("anti-cheat names: the shipped list holds every name ResourceManagers.AntiCheat had in 0.8.22", () =>
        {
            var set = AntiCheatNames.FromJson(Fx.ShippedJson);
            var missing = Names0822.Where(n => !set.Contains(n)).ToList();
            Check(missing.Count == 0, "missing: " + string.Join(", ", missing));
        });

        Test("anti-cheat names: the lenient read equals the checked list's processes", () =>
        {
            var a = AntiCheatNames.FromJson(Fx.ShippedJson);
            var b = AntiCheatNames.Of(shipped.AntiCheats);
            Check(a.SetEquals(b), $"{a.Count} vs {b.Count}");
        });

        Test("anti-cheat names: as Windows lists processes (.exe dropped, own extensions kept and also without)", () =>
        {
            var s = AntiCheatNames.Normalize(new[] { "BEService.exe", "GameMon.des", " vgc.EXE ", "", "NeacClient" });
            foreach (var n in new[] { "BEService", "GameMon.des", "GameMon", "vgc", "NeacClient" }) Check(s.Contains(n), n);
            Check(!s.Contains("BEService.exe") && !s.Contains(""), "no .exe, no empty name");
            Check(s.Contains("beservice"), "case-insensitive");
        });

        Test("anti-cheat names: a list that fails its checks still names the programs the boost leaves alone", () =>
        {
            var broken = Fx.Small.Replace("\"format\": 1", "\"format\": 9");
            Check(CompatDb.Parse(broken, out _) == null, "the broken list is refused by CompatDb");
            var s = AntiCheatNames.FromJson(broken);
            Check(s.Contains("EasyAntiCheat") && s.Contains("GameMon.des") && s.Contains("vgc"), string.Join(",", s));
            Check(AntiCheatNames.FromJson("not json").Count == 0 && AntiCheatNames.FromJson(null).Count == 0, "garbage reads empty");
        });

        Test("anti-cheat names: ResourceManager has no hand-written list and the embedded resource name matches", () =>
        {
            var app = AppDir();
            var rm = File.ReadAllText(Path.Combine(app, "Services", "ResourceManager.cs"));
            Check(rm.Contains("AntiCheatNames.FromJson(GameCompat.GameCompatGuard.ShippedJson())"), "ResourceManagers.AntiCheat derives from the list");
            Check(!rm.Contains("\"BEService\"") && !rm.Contains("\"GameMon.des\""), "an old hand-written name is still in ResourceManager.cs");
            var guard = File.ReadAllText(Path.Combine(app, "Services", "GameCompat", "GameCompatGuard.cs"));
            var csproj = File.ReadAllText(Path.Combine(app, "SystemBoost.App.csproj"));
            const string name = "SystemBoost.App.Assets.game-compat.json";
            Check(guard.Contains($"ResourceName = \"{name}\""), "GameCompatGuard.ResourceName");
            Check(csproj.Contains($"LogicalName=\"{name}\""), "csproj LogicalName");
        });

        // The scene the 실제 게임 측정 page starts ('테스트 장면 실행') and the matrix runner measures.
        var installed = new GameTarget("sb_bench_scene.exe", @"C:\Users\u\AppData\Local\SystemBoost\current\tools\sb_bench_scene.exe", "SystemBoostBenchScene");
        var portable = new GameTarget("sb_bench_scene.exe", @"D:\SystemBoost-Windows-Portable\current\tools\sb_bench_scene.exe", "SystemBoostBenchScene");

        Test("test scene: identified, no list entry, not protected, frame generation and upscaling allowed", () =>
        {
            foreach (var t in new[] { installed, portable })
            {
                var d = CompatDetector.Detect(shipped, t, Fx.Snap());
                Check(d.Identified && d.Entry == null && !d.Protected, $"{t.ExePath}: identified {d.Identified}, entry {d.Entry?.Id}, protected {d.Protected}");
                var run = CompatPolicy.DecideEngine(new EngineRequest(true, true, true), d, shipped.Revision);
                Check(run.Allowed, run.Reason);
            }
        });

        Test("test scene: a resident anti-cheat running elsewhere does not block it, an active one does", () =>
        {
            var vg = CompatDetector.Detect(shipped, installed, Fx.Snap(new[] { "vgc" }, new[] { "vgk" }));
            Check(CompatPolicy.DecideEngine(new EngineRequest(true, false, false), vg, shipped.Revision).Allowed, "Vanguard resident");
            var eac = CompatDetector.Detect(shipped, installed, Fx.Snap(new[] { "EasyAntiCheat" }));
            Check(!CompatPolicy.DecideEngine(new EngineRequest(true, false, false), eac, shipped.Revision).Allowed, "EAC running blocks");
        });

        Test("test scene: a window whose program cannot be read is still blocked (no exception for a title)", () =>
        {
            var d = CompatDetector.Detect(shipped, new GameTarget(null, null, "SystemBoostBenchScene"), Fx.Snap());
            Check(!CompatPolicy.DecideEngine(new EngineRequest(true, false, false), d, shipped.Revision).Allowed, "unidentified");
        });
    }
}
