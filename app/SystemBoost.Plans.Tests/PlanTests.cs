// One table for every plan: PlanRules decides every gate (License.Allowed asks it), the comparison rows (PlanMatrix)
// agree with it, and no paid feature needs a higher plan than in 0.8.22.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using SystemBoost.App.Services;

namespace SystemBoost.Plans.Tests;

internal static class PlanTests
{
    private static readonly PlanTier[] Tiers = { PlanTier.Free, PlanTier.Pro, PlanTier.Ultra, PlanTier.Biz };

    /// 0.8.22 (9cfe537) License.cs: UltraOnly and BizOnly; everything else Pro.
    private static readonly Dictionary<PremiumFeature, PlanTier> V0822 = new()
    {
        [PremiumFeature.AutoAndHighMultiplier] = PlanTier.Pro, [PremiumFeature.QualityMode] = PlanTier.Pro, [PremiumFeature.CpuLimit] = PlanTier.Pro,
        [PremiumFeature.UltraMultiplier] = PlanTier.Ultra, [PremiumFeature.DualGpu] = PlanTier.Ultra, [PremiumFeature.PerGameProfiles] = PlanTier.Ultra,
        [PremiumFeature.Overclock] = PlanTier.Ultra, [PremiumFeature.PcCheck] = PlanTier.Ultra,
        [PremiumFeature.StreamMode] = PlanTier.Biz, [PremiumFeature.WorkMode] = PlanTier.Biz, [PremiumFeature.StartupApps] = PlanTier.Biz,
    };

    public static void Run()
    {
        T.Test("plans: no feature needs a higher plan than in 0.8.22, and none was added without a row in the table", () =>
        {
            foreach (PremiumFeature f in Enum.GetValues<PremiumFeature>())
            {
                T.Check(V0822.ContainsKey(f), f + " is new: add it to the 0.8.22 table only if it existed then");
                T.Check(PlanRules.MinTier(f) <= V0822[f], $"{f}: {PlanRules.MinTier(f)} now, {V0822[f]} in 0.8.22");
                T.Equal(V0822[f], PlanRules.MinTier(f), f + " moved");
            }
        });

        T.Test("plans: a higher plan has everything of a lower one", () =>
        {
            foreach (PremiumFeature f in Enum.GetValues<PremiumFeature>())
                for (int i = 1; i < Tiers.Length; i++)
                    T.Check(!PlanRules.Allowed(f, Tiers[i - 1]) || PlanRules.Allowed(f, Tiers[i]), f + " lost going up");
            foreach (PremiumFeature f in Enum.GetValues<PremiumFeature>()) T.Check(!PlanRules.Allowed(f, PlanTier.Free), f + " free");
            foreach (PremiumFeature f in Enum.GetValues<PremiumFeature>()) T.Check(PlanRules.Allowed(f, PlanTier.Biz), f + " not in Biz");
        });

        T.Test("plans: names as the pages say them", () =>
        {
            T.Equal("프로", PlanRules.PlanOf(PremiumFeature.QualityMode), "pro");
            T.Equal("울트라", PlanRules.PlanOf(PremiumFeature.PcCheck), "ultra");
            T.Equal("산업", PlanRules.PlanOf(PremiumFeature.StartupApps), "biz");
            T.Equal(PlanTier.Biz, PlanRules.OfKeyPlan("biz"), "biz key");
            T.Equal(PlanTier.Ultra, PlanRules.OfKeyPlan("ultra"), "ultra key");
            T.Equal(PlanTier.Pro, PlanRules.OfKeyPlan("premium"), "premium key");
        });

        T.Test("matrix: every gated row shows '—' exactly in the plans below its gate", () =>
        {
            foreach (var r in PlanMatrix.AllRows.Where(r => r.Gate != null))
                foreach (var t in Tiers)
                    T.Check((r.Cell(t) == "—") == !PlanRules.Allowed(r.Gate!.Value, t), $"{r.Feature} / {t}: '{r.Cell(t)}'");
        });

        T.Test("matrix: rows without a gate are open in every plan; part-gated rows grow with the plan", () =>
        {
            foreach (var r in PlanMatrix.AllRows.Where(r => r.Gate == null))
                foreach (var t in Tiers) T.Check(r.Cell(t) != "—", $"{r.Feature} / {t}");
            foreach (var (id, gates) in PlanMatrix.PartGates)
            {
                var r = PlanMatrix.AllRows.Single(x => x.Id == id);
                foreach (var g in gates)
                {
                    var below = PlanRules.MinTier(g) - 1;
                    T.Check(r.Cell(below) != r.Cell(PlanRules.MinTier(g)), $"{r.Feature}: {g} changes nothing between {below} and {PlanRules.MinTier(g)}");
                }
            }
        });

        T.Test("matrix: every paid feature has its row", () =>
        {
            var shown = PlanMatrix.AllRows.Where(r => r.Gate != null).Select(r => r.Gate!.Value).Concat(PlanMatrix.PartGates.Values.SelectMany(x => x)).ToHashSet();
            foreach (PremiumFeature f in Enum.GetValues<PremiumFeature>()) T.Check(shown.Contains(f), f + " has no row");
            T.Equal(PlanMatrix.AllRows.Count, PlanMatrix.AllRows.Select(r => r.Id).Distinct().Count(), "ids unique");
        });

        T.Test("matrix: the Mac shows no Windows-only row and every Biz-only row is Windows-only", () =>
        {
            T.Check(PlanMatrix.Rows(windows: false).All(r => !r.WindowsOnly), "mac");
            foreach (var r in PlanMatrix.AllRows.Where(r => r.Gate is { } g && PlanRules.MinTier(g) == PlanTier.Biz)) T.Check(r.WindowsOnly, r.Feature);
        });

        T.Test("source: License decides through PlanRules only; no gate of its own", () =>
        {
            var lic = File.ReadAllText(Path.Combine(T.AppDir(), "Services", "License.cs"));
            T.Check(lic.Contains("public static bool Allowed(PremiumFeature f) => PlanRules.Allowed(f, Tier);"), "Allowed");
            T.Check(lic.Contains("public static string PlanOf(PremiumFeature f) => PlanRules.PlanOf(f);"), "PlanOf");
            T.Check(!lic.Contains("UltraOnly(") && !lic.Contains("BizOnly("), "old private tables");
        });

        T.Test("source: one engine and one page set for every plan (no plan-specific program or page)", () =>
        {
            var app = T.AppDir();
            var main = File.ReadAllText(Path.Combine(app, "MainWindow.axaml.cs"));
            // nav entries are never added by plan: a plan only opens gates inside a page
            foreach (var line in main.Split('\n').Where(l => l.Contains("AddNav(")))
                T.Check(!Regex.IsMatch(line, @"License\.|IsPremium|IsUltra|IsBiz"), "nav by plan: " + line.Trim());
            T.Check(main.Contains("\"compat\", () => new CompatCheckPage()"), "호환성 검사 for every plan");
            var engine = File.ReadAllText(Path.Combine(app, "Services", "FrameGenEngine.cs"));
            T.Check(!Regex.IsMatch(engine, @"License\.(IsPremium|IsUltra|IsBiz)"), "the engine does not look at the plan");
        });

        T.Test("site: the pricing page reads the rows from PlanMatrix.cs, one line each", () =>
        {
            var src = File.ReadAllText(Path.Combine(T.AppDir(), "Services", "Plans", "PlanMatrix.cs"));
            var block = Regex.Match(src, @"AllRows = new PlanRow\[\]\s*\{(.*?)\n\s*\};", RegexOptions.Singleline);
            T.Check(block.Success, "AllRows block");
            int n = block.Groups[1].Value.Split('\n').Count(l => l.Trim().StartsWith("new("));
            T.Equal(PlanMatrix.AllRows.Count, n, "one row per line");
        });
    }

    /// FREE_VS_PAID: the comparison as the code has it, with the gate behind each row.
    public static string Markdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine("| 기능 | 무료 | 프로 | 울트라 | 산업 | 게이트 (PremiumFeature → 최소 플랜) | Windows 전용 |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var r in PlanMatrix.AllRows)
        {
            string gate = r.Gate is { } g ? $"{g} → {PlanRules.Name(PlanRules.MinTier(g))}"
                : PlanMatrix.PartGates.TryGetValue(r.Id, out var gs) ? string.Join(", ", gs.Select(x => $"{x} → {PlanRules.Name(PlanRules.MinTier(x))}"))
                : "없음 (모든 플랜)";
            sb.AppendLine($"| {r.Feature} | {r.Free} | {r.Premium} | {r.Ultra} | {r.Biz} | {gate} | {(r.WindowsOnly ? "예" : "아니요")} |");
        }
        sb.AppendLine();
        sb.AppendLine("| PremiumFeature | 0.8.22 최소 플랜 | 0.9.0 최소 플랜 |");
        sb.AppendLine("|---|---|---|");
        foreach (PremiumFeature f in Enum.GetValues<PremiumFeature>())
            sb.AppendLine($"| {f} | {PlanRules.Name(V0822[f])} | {PlanRules.Name(PlanRules.MinTier(f))} |");
        return sb.ToString();
    }
}
