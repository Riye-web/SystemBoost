// Frame generation value by value (FgPlan) against the plan table (PlanMatrix): each plan gets exactly the multipliers,
// quality presets and generating GPUs its row lists, and every way into the engine asks the same check.
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using SystemBoost.App.Services;

namespace SystemBoost.Plans.Tests;

internal static class FgPlanTests
{
    private static readonly PlanTier[] Tiers = { PlanTier.Free, PlanTier.Pro, PlanTier.Ultra, PlanTier.Biz };
    private static readonly string[] Modes = { "auto", "x2", "x3", "x4", "x6", "x8" };

    // The cell's words for a mode: "자동 · 2 · 3 · 4배" lists auto, x2, x3, x4.
    private static bool CellHas(string cell, string mode)
    {
        var words = cell.Replace("배", "").Split('·', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return words.Contains(mode == "auto" ? "자동" : mode[1..]);
    }

    private static string Row(string id, PlanTier t) => PlanMatrix.AllRows.Single(r => r.Id == id).Cell(t);

    public static void Run()
    {
        T.Test("fg plan: each plan gets exactly the multipliers of its '프레임 생성 배수' cell (Free: x2 only, no auto)", () =>
        {
            foreach (var t in Tiers)
                foreach (var m in Modes)
                    T.Equal(CellHas(Row("fg.multiplier", t), m), FgPlan.ModeAllowed(m, t), $"{m} on {t} ('{Row("fg.multiplier", t)}')");
            foreach (var t in Tiers) T.Check(FgPlan.ModeAllowed("off", t), "off on " + t);
            T.Equal(2, FgPlan.HighestMultiplier(PlanTier.Free), "Free's highest");
            T.Equal(4, FgPlan.HighestMultiplier(PlanTier.Pro), "Pro's highest");
            T.Equal(8, FgPlan.HighestMultiplier(PlanTier.Ultra), "Ultra's highest");
        });

        T.Test("fg plan: the quality preset follows the '품질 모드' row, the others are every plan's", () =>
        {
            foreach (var t in Tiers)
            {
                T.Equal(Row("fg.quality", t).Contains("품질"), FgPlan.QualityAllowed("quality", t), "quality on " + t);
                foreach (var q in new[] { "low", "performance", "balanced" }) T.Check(FgPlan.QualityAllowed(q, t), q + " on " + t);
            }
        });

        T.Test("fg plan: another generating GPU follows the '듀얼 GPU' row; the display's GPU is every plan's", () =>
        {
            foreach (var t in Tiers)
            {
                bool open = Row("fg.dualgpu", t) != "—";
                foreach (var g in new[] { "0", "1", "igpu", "warp" }) T.Equal(open, FgPlan.GenGpuAllowed(g, t), $"{g} on {t}");
                T.Check(FgPlan.GenGpuAllowed("same", t), "same on " + t);
            }
        });

        T.Test("fg plan: fitting brings every value down to the plan and leaves allowed ones alone", () =>
        {
            foreach (var t in Tiers)
                foreach (var m in Modes.Append("off").Append("x5").Append("X8").Append(""))
                {
                    var fit = FgPlan.FitMode(m, t);
                    T.Check(FgPlan.ModeAllowed(fit, t), $"{m} on {t} fits to {fit}, which the plan lacks");
                    if (FgPlan.ModeAllowed(m, t) && m.Length > 0) T.Equal(m.ToLowerInvariant(), fit, $"{m} on {t} changed");
                }
            T.Equal("x2", FgPlan.FitMode("x8", PlanTier.Free), "x8 on Free");
            T.Equal("x2", FgPlan.FitMode("auto", PlanTier.Free), "auto on Free");
            T.Equal("x4", FgPlan.FitMode("x8", PlanTier.Pro), "x8 on Pro");
            T.Equal("x8", FgPlan.FitMode("x8", PlanTier.Ultra), "x8 on Ultra");
            T.Equal("x2", FgPlan.FitMode("x5", PlanTier.Pro), "an unknown multiplier below Ultra");
            T.Equal(2, FgPlan.FitMaxMul(8, PlanTier.Free), "max 8 on Free");
            T.Equal(4, FgPlan.FitMaxMul(8, PlanTier.Pro), "max 8 on Pro");
            T.Equal(8, FgPlan.FitMaxMul(8, PlanTier.Biz), "max 8 on Biz");
            T.Equal("balanced", FgPlan.FitQuality("quality", PlanTier.Free), "quality on Free");
            T.Equal("quality", FgPlan.FitQuality("quality", PlanTier.Pro), "quality on Pro");
            T.Equal("same", FgPlan.FitGenGpu("1", PlanTier.Pro), "GPU 1 on Pro");
            T.Equal("1", FgPlan.FitGenGpu("1", PlanTier.Ultra), "GPU 1 on Ultra");
            T.Equal(null, FgPlan.Missing("x2", 2, "balanced", "same", PlanTier.Free), "Free's own values");
            T.Equal(PremiumFeature.UltraMultiplier, FgPlan.Missing("x8", 8, "quality", "1", PlanTier.Pro), "Pro asked for x8");
            T.Equal(PremiumFeature.QualityMode, FgPlan.Missing("x2", 2, "quality", "same", PlanTier.Free), "Free asked for quality");
            T.Equal(PremiumFeature.DualGpu, FgPlan.Missing("x4", 4, "quality", "igpu", PlanTier.Pro), "Pro asked for igpu");
        });

        T.Test("source: every way into frame generation asks the plan where it is used, not only on the page", () =>
        {
            var app = T.AppDir();
            string Read(params string[] p) => File.ReadAllText(Path.Combine(new[] { app }.Concat(p).ToArray()));
            string Body(string src, string signature)
            {
                int i = src.IndexOf(signature, StringComparison.Ordinal);
                T.Check(i >= 0, "missing: " + signature);
                return src.Substring(i, Math.Min(1200, src.Length - i));
            }
            var engine = Read("Services", "FrameGenEngine.cs");
            T.Check(Body(engine, "public void Start(GameWindow window, FrameGenOptions o").Contains("o.FitTo(License.Tier)"), "FrameGenEngine.Start fits the options to the plan");
            T.Check(Body(engine, "public void SetMode(string mode)").Contains("FgPlan.NeedOfMode(mode)"), "FrameGenEngine.SetMode asks the plan");
            T.Check(Regex.Matches(engine, @"new ProcessStartInfo\(Platform\.EnginePath, args\)").Count == 1, "one place starts the live engine");
            var vm = Read("ViewModels", "FrameGenViewModel.cs");
            foreach (var (prop, check) in new[] { ("public string Mode", "FgPlan.NeedOfMode(value)"), ("public int MaxMul", "FgPlan.MaxMulAllowed(value"),
                                                  ("public string Quality", "FgPlan.QualityAllowed(value"), ("public GpuItem? SelectedGpu", "FgPlan.GenGpuAllowed(value.Value") })
                T.Check(Body(vm, prop).Contains(check), prop + " asks the plan");
            T.Check(Body(vm, "public void Toggle()").Contains("EnforcePlan();"), "the start holds the values to the plan");
            T.Check(vm.Contains("License.Changed += OnLicenseChanged"), "a plan change holds the values to the plan");
            var runner = Read("Services", "PcCheck", "PcCheckRunner.cs");
            T.Check(Body(runner, "public async Task<IReadOnlyList<ApplyResult>> ApplyAsync(").Contains("CannotApply()"), "PC 맞춤 추천's apply asks the plan");
            var backend = Read("Services", "WindowsBoostBackend.cs");
            T.Check(Body(backend, "private async Task TickAsync()").Contains("await DropUnpaidAsync();"), "the boost watch holds saved switches to the plan");
            T.Check(Body(backend, "public async Task StartAsync()").Contains("await DropUnpaidAsync();"), "the start holds saved switches to the plan");
        });
    }
}
