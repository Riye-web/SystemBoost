// What the plan opens of frame generation, value by value: the one check behind the 프레임 생성 page, its view model,
// the real-game measurement, PC 맞춤 추천's apply and the engine's own start (FrameGenEngine.Start and SetMode). The
// rows are PlanMatrix's "프레임 생성 배수" (Free x2; Pro auto, x3, x4; Ultra x6, x8), "품질 모드" (Pro "quality") and
// "듀얼 GPU" (Ultra: any generating GPU other than the display's).
// "auto" is a Pro value in every engine: in the Windows engine it repeats the last multiplier chosen, on a Free plan that
// can only be x2, and the table gives Free "2배" alone. "off" (no generation) is open in every plan.
// Pure (SystemBoost.Plans.Tests links this folder).
using System;

namespace SystemBoost.App.Services;

public static class FgPlan
{
    public const string SameGpu = "same";

    /// The gate a multiplier mode needs; null when every plan has it ("off", "x2"). A mode the app does not know
    /// needs the highest multiplier gate, so nothing unknown passes below Ultra.
    public static PremiumFeature? NeedOfMode(string? mode)
    {
        var m = (mode ?? "").Trim().ToLowerInvariant();
        if (m is "off" or "x2") return null;
        if (m is "auto" or "x3" or "x4") return PremiumFeature.AutoAndHighMultiplier;
        return PremiumFeature.UltraMultiplier;
    }

    public static bool ModeAllowed(string? mode, PlanTier t) => NeedOfMode(mode) is not { } f || PlanRules.Allowed(f, t);

    /// The mode as far as the plan allows it: x6 and x8 come down to x4 where the Pro multipliers are open, everything
    /// else that is closed to x2.
    public static string FitMode(string? mode, PlanTier t)
    {
        var m = (mode ?? "").Trim().ToLowerInvariant();
        if (ModeAllowed(m, t)) return m;
        if (m is "x6" or "x8" && PlanRules.Allowed(PremiumFeature.AutoAndHighMultiplier, t)) return "x4";
        return "x2";
    }

    /// The highest multiplier of the plan: auto's ceiling on macOS, and the --max-mul every engine is started with.
    public static int HighestMultiplier(PlanTier t) =>
        PlanRules.Allowed(PremiumFeature.UltraMultiplier, t) ? 8 : PlanRules.Allowed(PremiumFeature.AutoAndHighMultiplier, t) ? 4 : 2;

    public static bool MaxMulAllowed(int max, PlanTier t) => max <= HighestMultiplier(t);
    public static int FitMaxMul(int max, PlanTier t) => Math.Clamp(max, 2, HighestMultiplier(t));

    public static bool QualityAllowed(string? quality, PlanTier t) =>
        !string.Equals((quality ?? "").Trim(), "quality", StringComparison.OrdinalIgnoreCase) || PlanRules.Allowed(PremiumFeature.QualityMode, t);
    public static string FitQuality(string? quality, PlanTier t) => QualityAllowed(quality, t) ? quality ?? "balanced" : "balanced";

    /// "same" (the display's GPU) in every plan; any other generating GPU (an index, "igpu", "warp") is dual GPU.
    public static bool GenGpuAllowed(string? gpu, PlanTier t) =>
        string.IsNullOrEmpty(gpu) || gpu == SameGpu || PlanRules.Allowed(PremiumFeature.DualGpu, t);
    public static string FitGenGpu(string? gpu, PlanTier t) => GenGpuAllowed(gpu, t) ? (string.IsNullOrEmpty(gpu) ? SameGpu : gpu) : SameGpu;

    /// The first gate the values need and the plan lacks; null when the plan opens them all.
    public static PremiumFeature? Missing(string? mode, int maxMul, string? quality, string? gpu, PlanTier t)
    {
        if (!ModeAllowed(mode, t)) return NeedOfMode(mode);
        if (!MaxMulAllowed(maxMul, t)) return PlanRules.Allowed(PremiumFeature.AutoAndHighMultiplier, t) ? PremiumFeature.UltraMultiplier : PremiumFeature.AutoAndHighMultiplier;
        if (!QualityAllowed(quality, t)) return PremiumFeature.QualityMode;
        if (!GenGpuAllowed(gpu, t)) return PremiumFeature.DualGpu;
        return null;
    }

    /// The feature's name in the lines below.
    public static string Title(PremiumFeature f) => f switch
    {
        PremiumFeature.AutoAndHighMultiplier => "자동·3배·4배",
        PremiumFeature.UltraMultiplier => "6배·8배",
        PremiumFeature.QualityMode => "품질 모드",
        PremiumFeature.DualGpu => "듀얼 GPU",
        _ => f.ToString(),
    };

    /// Shown when a value was refused or brought down to the plan.
    public static string LockedText(PremiumFeature f) => $"{Title(f)}은(는) {PlanRules.PlanOf(f)} 기능이에요. 왼쪽 '★ 플랜'에서 열 수 있어요.";

    /// Shown when values chosen earlier (another key, a key that ran out or was stopped) were brought down to the plan.
    public static string FittedText(PlanTier t) =>
        $"지금 플랜({PlanRules.Name(t)})에 없는 프레임 생성 설정을 플랜에 맞게 바꿨어요. 왼쪽 '★ 플랜'에서 플랜을 확인하세요.";
}
