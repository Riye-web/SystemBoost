// The plan comparison: one row per feature, what each plan gets. '★ 플랜' (PremiumPage), the plan dialog
// (PlanDialog) and the site's pricing page (site src/app_facts.py reads AllRows from this file) show these rows.
// A row with a Gate is checked against PlanRules by SystemBoost.Plans.Tests: "—" exactly in the plans below the
// gate's tier. Rows without a gate are open in every plan. WindowsOnly: macOS does not allow these (MacBoostBackend);
// Biz adds only Windows features, so a Mac shows no Biz column and sells no Biz.
// Pure (SystemBoost.Plans.Tests links this folder). Keep each row on one line: the site reads them with a pattern.
using System.Collections.Generic;
using System.Linq;

namespace SystemBoost.App.Services;

public sealed record PlanRow(string Feature, string Free, string Premium, string Ultra, string Biz, bool WindowsOnly,
                             string Id = "", PremiumFeature? Gate = null)
{
    public string Cell(PlanTier t) => t switch { PlanTier.Free => Free, PlanTier.Pro => Premium, PlanTier.Ultra => Ultra, _ => Biz };
}

public static class PlanMatrix
{
    public static readonly IReadOnlyList<PlanRow> AllRows = new PlanRow[]
    {
        new("프레임 생성 배수", "2배", "자동 · 2 · 3 · 4배", "자동 · 2 · 3 · 4 · 6 · 8배", "자동 · 2 · 3 · 4 · 6 · 8배", false, "fg.multiplier"),
        new("품질 모드", "저사양 · 성능 · 균형", "저사양 · 성능 · 균형 · 품질", "저사양 · 성능 · 균형 · 품질", "저사양 · 성능 · 균형 · 품질", false, "fg.quality"),
        new("업스케일링 + 선명화", "●", "●", "●", "●", false, "fg.upscale"),
        new("게임 부스트", "●", "●", "●", "●", false, "boost"),
        new("모니터링 · 벤치마크", "●", "●", "●", "●", false, "monitor"),
        new("자원 분배 (사용량 그래프 · 우선/낮춤)", "●", "●", "●", "●", false, "share"),
        new("자원 분배 · CPU 최대 사용량 제한", "—", "●", "●", "●", true, "share.cpulimit", PremiumFeature.CpuLimit),
        new("듀얼 GPU (내장 + 외장 그래픽이 모두 있는 PC만)", "—", "—", "●", "●", false, "fg.dualgpu", PremiumFeature.DualGpu),
        new("게임별 자동 최적화 (측정해서 효과 있는 것만)", "—", "—", "●", "●", true, "boost.profiles", PremiumFeature.PerGameProfiles),
        new(AmdBuild.DriverFeatures ? "GPU 오버클럭 / 전력 제한 (Windows, NVIDIA · AMD)" : "GPU 오버클럭 / 전력 제한 (Windows, NVIDIA만)", "—", "—", "●", "●", true, "gpu.tuning", PremiumFeature.Overclock),
        new("PC 맞춤 추천 (사양 측정 · 벤치마크 · 한 번에 적용)", "—", "—", "●", "●", true, "pccheck", PremiumFeature.PcCheck),
        new("방송 모드 (방송 프로그램 우선 · 방송 중 알림 끄기)", "—", "—", "—", "●", true, "biz.stream", PremiumFeature.StreamMode),
        new("업무 모드 (화상 회의 · 업무 프로그램 우선)", "—", "—", "—", "●", true, "biz.work", PremiumFeature.WorkMode),
        new("시작 프로그램 정리", "—", "—", "—", "●", true, "biz.startup", PremiumFeature.StartupApps),
    };

    /// The gates behind the rows that are open in part: the multiplier row (Pro: auto, x3, x4; Ultra: x6, x8) and the
    /// quality row (Pro: "quality").
    public static readonly IReadOnlyDictionary<string, PremiumFeature[]> PartGates = new Dictionary<string, PremiumFeature[]>
    {
        ["fg.multiplier"] = new[] { PremiumFeature.AutoAndHighMultiplier, PremiumFeature.UltraMultiplier },
        ["fg.quality"] = new[] { PremiumFeature.QualityMode },
    };

    public static IReadOnlyList<PlanRow> Rows(bool windows) => AllRows.Where(r => windows || !r.WindowsOnly).ToList();

    public const string BoostRow = "게임 부스트";
}
