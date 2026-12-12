// 호환성 검사 before buying (PcSupport): the real requirements, three verdicts with reasons, no numbers promised.
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using SystemBoost.App.Services;

namespace SystemBoost.Plans.Tests;

internal static class SupportTests
{
    private static readonly GpuFacts Rtx = new("NVIDIA GeForce RTX 3060", "nvidia", false, 12288, 0xc100);
    private static readonly GpuFacts Igpu = new("Intel(R) UHD Graphics 770", "intel", true, 128, 0xc100);
    private static readonly GpuFacts Old = new("Old Card", "other", false, 512, 0xa100);
    private static readonly GpuFacts Rx = new("AMD Radeon RX 7800 XT", "amd", false, 16384, 0xc100);

    private static PcFacts Pc(params GpuFacts[] gpus) =>
        new("Windows 11", 10, 26300, true, "12th Gen Intel(R) Core(TM) i9-12900K", 16, 24, 32768, gpus, false, true, true);

    private static SupportLine Line(PcFacts pc, PlanTier t, string feature, bool amd = false) =>
        PcSupport.Lines(pc, t, amd).Single(l => l.Feature == feature);

    public static void Run()
    {
        T.Test("support: a capable PC on the free plan: 2배 usable, the rest blocked by plan with the plan named", () =>
        {
            var pc = Pc(Rtx);
            T.Equal(Verdict.Available, Line(pc, PlanTier.Free, "프레임 생성 2배").Verdict, "x2");
            var x4 = Line(pc, PlanTier.Free, "프레임 생성 자동 · 3 · 4배");
            T.Check(x4.Verdict == Verdict.Blocked && x4.Reason.Contains("프로") && x4.Word == "프로 이상에서 열려요", x4.Reason);
            // "막힘" belongs to the games with an anti-cheat alone: a plan must not look like the way past it
            foreach (var l in PcSupport.Lines(pc, PlanTier.Free, false))
            {
                T.Check(!l.Word.Contains("막"), l.Feature + ": " + l.Word);
                if (l.Verdict == Verdict.Blocked && l.Feature.StartsWith("프레임 생성")) T.Check(l.Reason.Contains("플랜을 사도 막혀요"), l.Reason);
            }
            T.Equal(Verdict.Blocked, Line(pc, PlanTier.Pro, "프레임 생성 6 · 8배").Verdict, "x8 on pro");
            T.Equal(Verdict.Available, Line(pc, PlanTier.Ultra, "프레임 생성 6 · 8배").Verdict, "x8 on ultra");
            T.Equal(Verdict.Available, Line(pc, PlanTier.Free, "게임 부스트 (일반 최적화)").Verdict, "general optimisation");
        });

        T.Test("support: Windows older than 2004 -> frame generation and upscaling 이 PC에서 미지원, with the build", () =>
        {
            var pc = Pc(Rtx) with { OsName = "Windows 10", OsBuild = 18363 };
            foreach (var f in new[] { "프레임 생성 2배", "업스케일링 + 선명화", "듀얼 GPU" })
            {
                var l = Line(pc, PlanTier.Biz, f);
                T.Check(l.Verdict == Verdict.Unsupported && l.Reason.Contains("19041") && l.Reason.Contains("18363"), f + ": " + l.Reason);
            }
            T.Equal(false, PcSupport.Requirements(pc).Single(r => r.What == "Windows").Met, "requirement");
        });

        T.Test("support: no Direct3D 11_0 adapter -> unsupported; an unread level is not called unsupported", () =>
        {
            var l = Line(Pc(Old), PlanTier.Free, "프레임 생성 2배");
            T.Check(l.Verdict == Verdict.Unsupported && l.Reason.Contains("11_0"), l.Reason);
            T.Equal("10_1", PcSupport.LevelText(0xa100), "level text");
            var unread = Pc(Rtx with { FeatureLevel = 0 });
            T.Equal(Verdict.Available, Line(unread, PlanTier.Free, "프레임 생성 2배").Verdict, "unread level");
            T.Equal(null, PcSupport.Requirements(unread).Single(r => r.What.StartsWith("그래픽 (")).Met, "unknown, not failed");
        });

        T.Test("support: dual GPU needs an integrated and a separate adapter", () =>
        {
            T.Equal(Verdict.Unsupported, Line(Pc(Rtx), PlanTier.Ultra, "듀얼 GPU").Verdict, "one card");
            T.Equal(Verdict.Available, Line(Pc(Rtx, Igpu), PlanTier.Ultra, "듀얼 GPU").Verdict, "both");
            T.Equal(Verdict.Blocked, Line(Pc(Rtx, Igpu), PlanTier.Pro, "듀얼 GPU").Verdict, "both, pro plan");
        });

        T.Test("support: GPU tuning needs NVIDIA (AMD desktop only with the AMD driver build)", () =>
        {
            T.Equal(Verdict.Available, Line(Pc(Rtx), PlanTier.Ultra, "GPU 오버클럭 / 전력 제한").Verdict, "nvidia");
            T.Equal(Verdict.Unsupported, Line(Pc(Rx), PlanTier.Ultra, "GPU 오버클럭 / 전력 제한").Verdict, "amd, no driver build");
            T.Equal(Verdict.Available, Line(Pc(Rx), PlanTier.Ultra, "GPU 오버클럭 / 전력 제한", amd: true).Verdict, "amd desktop with the build");
            T.Equal(Verdict.Unsupported, Line(Pc(Rx) with { Laptop = true }, PlanTier.Ultra, "GPU 오버클럭 / 전력 제한", amd: true).Verdict, "amd laptop");
            T.Equal(Verdict.Unsupported, Line(Pc(Igpu), PlanTier.Ultra, "GPU 오버클럭 / 전력 제한").Verdict, "intel");
        });

        T.Test("support: missing engine or helper files say so (reinstall)", () =>
        {
            var pc = Pc(Rtx) with { EngineFile = false, HelperFile = false };
            T.Check(Line(pc, PlanTier.Free, "프레임 생성 2배").Reason.Contains("sb_framegen.exe"), "engine");
            var b = Line(pc, PlanTier.Free, "게임 부스트 (일반 최적화)");
            T.Check(b.Verdict == Verdict.Partial && b.Word == "일부 사용 가능" && b.Reason.Contains("sb_helper.exe") && b.Reason.Contains("다시 설치"), b.Word + ": " + b.Reason);
            T.Check(b.Reason.Contains("되는 것: 백그라운드 작업 집합 정리") && b.Reason.Contains("안 되는 것: 대기 메모리 정리"), "both lists named");
            T.Equal(Verdict.Available, Line(Pc(Rtx), PlanTier.Free, "게임 부스트 (일반 최적화)").Verdict, "with the helper: all of it");
        });

        T.Test("support: GPU overclock without sb_helper.exe is unsupported on every plan and names the file", () =>
        {
            var pc = Pc(Rtx) with { HelperFile = false };
            foreach (var t in Enum.GetValues<PlanTier>())
            {
                var l = Line(pc, t, "GPU 오버클럭 / 전력 제한");
                T.Check(l.Verdict == Verdict.Unsupported && l.Reason.Contains("sb_helper.exe") && l.Reason.Contains("다시 설치"), t + ": " + l.Reason);
            }
            var both = Line(Pc(Igpu) with { HelperFile = false }, PlanTier.Ultra, "GPU 오버클럭 / 전력 제한").Reason;
            T.Check(both.Contains("NVIDIA 그래픽카드") && both.Contains("sb_helper.exe"), "both reasons: " + both);
            T.Equal(Verdict.Available, Line(Pc(Rtx), PlanTier.Ultra, "GPU 오버클럭 / 전력 제한").Verdict, "with the helper");
        });

        T.Test("source: the boost items that work without sb_helper.exe are the catalog's", () =>
        {
            var cat = File.ReadAllText(Path.Combine(T.AppDir(), "Services", "BoostCatalog.cs"));
            var items = Regex.Matches(cat, @"new\(""(?<id>(?:ram|gpu|cpu|net|sys)\.\w+)"", BoostCategory\.\w+, ""(?<t>[^""]+)""(?<rest>[\s\S]*?)\),\r?\n(?=        (?:new|//))")
                             .Select(m => (Id: m.Groups["id"].Value, Title: m.Groups["t"].Value, Admin: Regex.IsMatch(m.Groups["rest"].Value, @",\s*true\b"), Paid: m.Groups["rest"].Value.Contains("Needs:")))
                             .Where(i => !i.Paid && i.Id != "sys.focus").ToList();
            T.Equal(12, items.Count, "free items read from the catalog (besides sys.focus): " + string.Join(", ", items.Select(i => i.Id)));
            foreach (var i in items)
            {
                T.Equal(!i.Admin, PcSupport.WithoutHelper.Contains(i.Title), i.Title + " works without the helper");
                T.Equal(i.Admin, PcSupport.NeedHelper.Contains(i.Title), i.Title + " needs the helper");
            }
            T.Equal(items.Count + 2, PcSupport.WithoutHelper.Count + PcSupport.NeedHelper.Count, "nothing else named but the two halves of sys.focus");
        });

        T.Test("support: every feature of the plan table has a line, each with its plan and a reason", () =>
        {
            var lines = PcSupport.Lines(Pc(Rtx), PlanTier.Free, false);
            T.Check(lines.All(l => l.Reason.Length > 5 && l.Plan.Length > 0), "reasons");
            foreach (PremiumFeature f in Enum.GetValues<PremiumFeature>())
                T.Check(lines.Any(l => l.Plan.StartsWith(PlanRules.PlanOf(f))), f + " plan not shown");
            T.Equal(PlanMatrix.AllRows.Count(r => r.Gate != null) + PlanMatrix.PartGates.Values.Sum(g => g.Length),
                    lines.Count(l => l.Plan != "무료"), "paid lines = gated rows + part gates");
        });

        T.Test("support: no expected frame rate or uplift anywhere; some games are said to be unsupported", () =>
        {
            var texts = PcSupport.Notes.Concat(PcSupport.Lines(Pc(Rtx, Igpu), PlanTier.Free, false).SelectMany(l => new[] { l.Feature, l.Reason }))
                                       .Concat(PcSupport.Requirements(Pc(Rtx)).SelectMany(r => new[] { r.Needed, r.What }));
            var page = File.ReadAllText(Path.Combine(T.AppDir(), "Pages", "CompatCheckPage.cs"));
            foreach (var t in texts.Append(page))
                T.Check(!Regex.IsMatch(t, @"\d+\s*(fps|FPS|%)|향상|빨라져요|빨라집니다|예상 FPS"), "a number promised: " + t[..Math.Min(80, t.Length)]);
            T.Check(PcSupport.Notes.Any(n => n.Contains("모든 게임을 지원하지는 않아요")), "not every game");
            T.Check(PcSupport.Notes.Any(n => n.Contains("보내지 않아요")), "nothing sent");
        });

        T.Test("source: 호환성 검사 shows this PC's card on every plan (no licence gate on the page)", () =>
        {
            var page = File.ReadAllText(Path.Combine(T.AppDir(), "Pages", "CompatCheckPage.cs"));
            T.Check(page.Contains("PcSupport.Requirements(") && page.Contains("PcSupport.Lines("), "card");
            T.Check(!Regex.IsMatch(page, @"License\.(Allowed|IsPremium|IsUltra|IsBiz)"), "gated");
        });
    }
}
