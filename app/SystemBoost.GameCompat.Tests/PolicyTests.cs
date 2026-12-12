// The decision matrix, no override, and the runtime stop.
using System;
using System.Linq;
using System.Reflection;
using SystemBoost.App.Services.GameCompat;
using static SystemBoost.GameCompat.Tests.T;

namespace SystemBoost.GameCompat.Tests;

internal static class PolicyTests
{
    private static readonly string[] Forbidden = { "안전", "정지되지 않", "탐지되지 않", "우회", "걱정 없" };

    private static void NoPromise(CompatDecision d)
    {
        foreach (var bad in Forbidden) Check(!d.Reason.Contains(bad), $"reason promises: {bad} in {d.Reason}");
    }

    public static void Run()
    {
        var db = Fx.SmallDb();
        CompatDetection D(string exe, string[]? procs = null, string[]? services = null) =>
            CompatDetector.Detect(db, Fx.Exe(exe), Fx.Snap(procs, services));
        CompatDecision Fg(CompatDetection d) => CompatPolicy.Decide(CompatFeature.FrameGeneration, d, db.Revision);
        CompatDecision Up(CompatDetection d) => CompatPolicy.Decide(CompatFeature.Upscaling, d, db.Revision);

        Test("unknown game without anti-cheat: allowed with the one-time notice", () =>
        {
            var d = Fg(D("indie.exe"));
            Check(d.Allowed && d.NeedsNotice, "allowed+notice");
            Check(d.Reason.Contains("없다는 뜻은 아니에요"), d.Reason);
            NoPromise(d);
        });

        Test("unknown game with a running anti-cheat: blocked (protection mode)", () =>
        {
            var d = Fg(D("indie.exe", new[] { "EasyAntiCheat" }));
            Check(!d.Allowed && d.Reason.Contains("보호 모드") && d.Reason.Contains("Easy Anti-Cheat"), d.Reason);
            NoPromise(d);
            // it is not said to have an anti-cheat itself, and the next steps are named
            Check(!d.Reason.Contains("안티치트가 있는 게임이에요") && !d.Reason.Contains("있는 게임이에요"), "no claim about the game: " + d.Reason);
            foreach (var w in new[] { "다른 프로그램의 안티치트", "실행 중", "끈 뒤", "다시 시작" }) Check(d.Reason.Contains(w), w + ": " + d.Reason);
            Check(Fg(D("prot.exe")).Reason.Contains("있는 게임이에요"), "a listed game still says what it is");
        });

        Test("policy unknown + protected: blocked", () => Check(!Fg(D("prot.exe")).Allowed, "prot"));

        Test("under review + anti-cheat found: blocked", () => Check(!Fg(D("review.exe", new[] { "GameMon.des" })).Allowed, "review+ac"));

        Test("under review without anti-cheat: allowed with notice", () =>
        {
            var d = Fg(D("review.exe"));
            Check(d.Allowed && d.NeedsNotice && d.Reason.Contains("호환성 검증 중"), d.Reason);
        });

        Test("officially restricted: blocked, even without anti-cheat", () =>
        {
            var d = Fg(D("restr.exe"));
            Check(!d.Allowed && d.Status == CompatStatus.OfficiallyRestricted, d.Reason);
            NoPromise(d);
        });

        Test("not recommended: blocked, even without anti-cheat", () => Check(!Fg(D("notrec.exe")).Allowed, "notrec"));

        Test("officially allowed for the feature: allowed despite the anti-cheat, notice still asked", () =>
        {
            var d = Fg(D("ok.exe"));
            Check(d.Allowed && d.NeedsNotice && d.Reason.Contains("약관은 바뀔 수 있으니"), d.Reason);
            NoPromise(d);
        });

        Test("allowed for frame generation does not open upscaling restricted for the same game", () =>
        {
            Check(!Up(D("ok.exe")).Allowed, "upscaling");
            var run = CompatPolicy.DecideEngine(new EngineRequest(true, true, false), D("ok.exe"), db.Revision);
            Check(!run.Allowed && run.Feature == CompatFeature.Upscaling, "engine run with upscale");
            Check(CompatPolicy.DecideEngine(new EngineRequest(true, false, false), D("ok.exe"), db.Revision).Allowed, "fg only");
        });

        Test("DXGI capture follows the game's status (protected unknown: blocked)", () =>
        {
            var run = CompatPolicy.DecideEngine(new EngineRequest(true, false, true), D("ok.exe"), db.Revision);
            Check(!run.Allowed && run.Feature == CompatFeature.DxgiCapture, run.Reason);
        });

        Test("game not identified: blocked", () =>
        {
            var d = CompatDetector.Detect(db, new GameTarget(null, null, null), Fx.Snap());
            Check(!Fg(d).Allowed, "unidentified");
        });

        // v2: the FPS window over a protected game is a TouchesGameWindow feature and is blocked there by default
        // (the first version let it through without a rule of its own)
        Test("monitoring and game boost stay allowed for a restricted, protected game; the overlay is blocked there", () =>
        {
            var d = D("restr.exe", new[] { "EasyAntiCheat" });
            Check(CompatPolicy.Decide(CompatFeature.Monitoring, d, 1).Allowed, "monitoring");
            Check(CompatPolicy.Decide(CompatFeature.GameBoost, d, 1).Allowed, "boost");
            Check(!CompatPolicy.Decide(CompatFeature.FpsOverlay, d, 1).Allowed, "overlay over a protected game");
        });

        Test("FPS overlay blocked only by its own rule", () =>
        {
            var (rdb, _) = Fx.SmallWith("\"features\": { \"frameGeneration\": \"allowed\", \"upscaling\": \"restricted\" }",
                                        "\"features\": { \"frameGeneration\": \"allowed\", \"upscaling\": \"restricted\", \"fpsOverlay\": \"notRecommended\" }");
            var d = CompatDetector.Detect(rdb!, Fx.Exe("ok.exe"), Fx.Snap());
            Check(!CompatPolicy.Decide(CompatFeature.FpsOverlay, d, rdb!.Revision).Allowed, "overlay rule");
        });

        Test("every engine request: any frame generation run is judged as frame generation", () =>
        {
            Check(EngineRequest.From("off", true, "wgc").FrameGeneration, "upscale only still counts as fg (mode can change live)");
            Check(EngineRequest.From("off", false, "wgc").FrameGeneration, "measurement baseline");
            Check(EngineRequest.From("x2", false, "DXGI").Dxgi, "dxgi");
            Check(!EngineRequest.From("x2", false, "wgc").Upscaling, "no upscale");
        });

        Test("no override: the decision takes no switch, setting or dialog answer", () =>
        {
            foreach (var m in typeof(CompatPolicy).GetMethods(BindingFlags.Public | BindingFlags.Static))
                foreach (var p in m.GetParameters())
                {
                    Check(p.ParameterType != typeof(bool), $"{m.Name} has a bool parameter {p.Name}");
                    Check(p.ParameterType == typeof(CompatFeature) || p.ParameterType == typeof(CompatDetection) ||
                          p.ParameterType == typeof(EngineRequest) || p.ParameterType == typeof(int) || p.ParameterType == typeof(string),
                          $"{m.Name} takes {p.ParameterType.Name}");
                }
            foreach (var t in typeof(CompatPolicy).Assembly.GetTypes().Where(t => t.Namespace == typeof(CompatPolicy).Namespace))
                foreach (var name in t.GetMembers().Select(x => x.Name))
                    foreach (var bad in new[] { "Override", "Force", "Bypass", "Ignore", "DontShow", "Unblock" })
                        Check(!name.Contains(bad, StringComparison.OrdinalIgnoreCase), $"{t.Name}.{name}");
        });

        Test("the same inputs give the same decision every time (nothing is remembered)", () =>
        {
            var d = D("prot.exe");
            var a = Fg(d);
            for (int i = 0; i < 5; i++) Check(Fg(d) == a, "same");
        });

        Test("matrix: blocked unless officially allowed, wherever protection applies", () =>
        {
            foreach (CompatStatus s in Enum.GetValues(typeof(CompatStatus)))
            {
                var (sdb, errors) = Fx.SmallWith("\"antiCheat\": [\"eac\"], \"protected\": true, \"status\": \"unknown\", \"checked\": \"2026-12-10\", \"sources\": []",
                    $"\"antiCheat\": [\"eac\"], \"protected\": true, \"status\": \"{CompatText.Code(s)}\", \"checked\": \"2026-12-10\", \"sources\": [{{ \"url\": \"https://example.com/p\", \"checked\": \"2026-12-10\", \"official\": true, \"note\": \"\" }}]");
                Check(sdb != null, string.Join(";", errors));
                foreach (var f in new[] { CompatFeature.FrameGeneration, CompatFeature.Upscaling, CompatFeature.DxgiCapture })
                {
                    var dec = CompatPolicy.Decide(f, CompatDetector.Detect(sdb!, Fx.Exe("prot.exe"), Fx.Snap()), sdb!.Revision);
                    Equal(s == CompatStatus.OfficiallyAllowed, dec.Allowed, $"{s} {f}");
                    NoPromise(dec);
                }
            }
        });

        Test("runtime: anti-cheat appears while running -> stop with the reason", () =>
        {
            var req = new EngineRequest(true, false, false);
            Check(CompatPolicy.RuntimeStop(req, D("indie.exe"), db.Revision) == null, "keeps running");
            var why = CompatPolicy.RuntimeStop(req, D("indie.exe", new[] { "EasyAntiCheat" }), db.Revision);
            Check(why != null && why.Contains("바로 멈췄어요") && why.Contains("Easy Anti-Cheat") && why.Contains("원래대로"), why ?? "null");
        });

        Test("runtime: resident Vanguard starting does not stop an unrelated game", () =>
            Check(CompatPolicy.RuntimeStop(new EngineRequest(true, false, false), D("indie.exe", new[] { "vgc" }), db.Revision) == null, "kept"));

        Test("runtime: a new list revision that restricts the game stops it", () =>
        {
            var (newer, _) = Fx.SmallWith("\"status\": \"reviewing\"", "\"status\": \"notRecommended\"");
            Check(newer != null, "newer list");
            var req = new EngineRequest(true, false, false);
            Check(CompatPolicy.RuntimeStop(req, D("review.exe"), db.Revision) == null, "allowed under the old list");
            Check(CompatPolicy.RuntimeStop(req, CompatDetector.Detect(newer!, Fx.Exe("review.exe"), Fx.Snap()), 8) != null, "stopped under the new one");
        });

        Test("shipped list: all researched games are blocked for frame generation and upscaling", () =>
        {
            var s = Fx.Shipped();
            foreach (var g in s.Games)
            {
                var d = CompatDetector.Detect(s, new GameTarget(g.Exe[0], null, null), Fx.Snap());
                Check(!CompatPolicy.Decide(CompatFeature.FrameGeneration, d, s.Revision).Allowed, g.Id + " fg");
                Check(!CompatPolicy.Decide(CompatFeature.Upscaling, d, s.Revision).Allowed, g.Id + " up");
                NoPromise(CompatPolicy.Decide(CompatFeature.FrameGeneration, d, s.Revision));
            }
        });

        Test("Korean object particle", () =>
        {
            Equal("을", CompatPolicy.Eul("프레임 생성"), "생성");
            Equal("을", CompatPolicy.Eul("업스케일"), "업스케일");
            Equal("를", CompatPolicy.Eul("화면 캡처(DXGI)"), "캡처");
            Equal("를", CompatPolicy.Eul("FPS 표시"), "표시");
        });
    }
}
