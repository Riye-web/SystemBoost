// Which plan opens which paid feature: the one table every gate asks (License.Allowed / License.PlanOf) and the plan
// comparison (PlanMatrix, shown on '★ 플랜', in the plan dialog and on the site's pricing page) is checked against.
// One engine and one UI for every plan: a feature is never a different program, only a gate here.
// Pure (SystemBoost.Plans.Tests links this folder).
namespace SystemBoost.App.Services;

public enum PremiumFeature
{
    AutoAndHighMultiplier,   // auto, x3, x4 (x2 stays free)
    UltraMultiplier,         // x6, x8
    QualityMode,             // "quality" preset
    DualGpu,                 // frame generation on another GPU
    CpuLimit,                // resource sharing: hard CPU cap
    PerGameProfiles,
    Overclock,
    StreamMode,              // Biz: streaming app first, notifications off while streaming
    WorkMode,                // Biz: video calls and chosen work apps first
    StartupApps,             // Biz: turn programs that start with Windows off and on
    PcCheck,                 // Ultra: PC 맞춤 추천 (read the specs, measure, recommend, apply at once)
}

/// Free < Pro (key plan "premium", or the Steam DLC) < Ultra < Biz. Each plan has everything of the ones below it.
public enum PlanTier { Free = 0, Pro = 1, Ultra = 2, Biz = 3 }

public static class PlanRules
{
    public static PlanTier MinTier(PremiumFeature f) => f switch
    {
        PremiumFeature.StreamMode or PremiumFeature.WorkMode or PremiumFeature.StartupApps => PlanTier.Biz,
        PremiumFeature.UltraMultiplier or PremiumFeature.DualGpu or PremiumFeature.PerGameProfiles or PremiumFeature.Overclock
            or PremiumFeature.PcCheck => PlanTier.Ultra,
        _ => PlanTier.Pro,
    };

    public static bool Allowed(PremiumFeature f, PlanTier tier) => tier >= MinTier(f);

    /// The plan's name on the pages: 무료, 프로, 울트라, 산업.
    public static string Name(PlanTier t) => t switch { PlanTier.Biz => "산업", PlanTier.Ultra => "울트라", PlanTier.Pro => "프로", _ => "무료" };

    public static string PlanOf(PremiumFeature f) => Name(MinTier(f));

    /// The tier of a key's plan field ("premium", "ultra", "biz"); anything else in a valid key counts as Pro, as
    /// License has always read it (IsUltra only for "ultra" or "biz", IsBiz only for "biz").
    public static PlanTier OfKeyPlan(string? plan) => plan switch { "biz" => PlanTier.Biz, "ultra" => PlanTier.Ultra, _ => PlanTier.Pro };
}
