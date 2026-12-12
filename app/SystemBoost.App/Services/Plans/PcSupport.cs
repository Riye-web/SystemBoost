// 호환성 검사, before buying: what this PC can use, from the real requirements in the code, for any plan.
//   Windows      10 version 2004 (build 19041) or later, 64-bit: window capture (native/sbfe2/src/live/Capture.cpp).
//   Graphics     Direct3D 11 feature level 11_0 or higher on a graphics adapter: sb_framegen creates its device with
//                11_1 or 11_0 (native/sbfe2/src/gpu/GpuKit.cpp). Frame generation and upscaling both run there.
//   Dual GPU     an integrated and a separate graphics adapter, both at 11_0 or higher (the 프레임 생성 page's GPU list).
//   GPU tuning   an NVIDIA card (NVML and the driver API); AMD desktop cards only in builds with the AMD driver
//                features (AmdBuild.DriverFeatures), never AMD laptops or APUs (GpuCards); Intel: none.
//   Boost items  sb_helper.exe next to the app (BoostHelper) for some of them: without it the rest still works, which is
//                일부 사용 가능 with both lists named. GPU tuning needs it too. The frame engine sb_framegen.exe for frame generation.
//   RAM, VRAM    no minimum in the code: shown as read, never used to promise anything.
// Each feature line: 사용 가능 (this PC and this plan), "<plan>에서 열려요" (this PC can, the plan cannot), or
// 이 PC에서 미지원 (the reason). "막힘" is not used here: it means a game's anti-cheat, which no plan opens. No frame rates, no uplift: none is measured here. Nothing is sent anywhere.
// Pure (SystemBoost.Plans.Tests links this folder).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SystemBoost.App.Services;

public sealed record GpuFacts(string Name, string Vendor, bool Integrated, long VramMB, int FeatureLevel);

/// What 호환성 검사 reads on this PC. OsBuild 0 / RamMB 0 / FeatureLevel 0: not read.
public sealed record PcFacts(string OsName, int OsMajor, int OsBuild, bool Os64, string CpuName, int Cores, int Threads,
                             long RamMB, IReadOnlyList<GpuFacts> Gpus, bool Laptop, bool EngineFile, bool HelperFile);

public enum Verdict { Available, Partial, Blocked, Unsupported }

public sealed record SupportLine(string Feature, string Plan, Verdict Verdict, string Reason)
{
    public string Word => Verdict switch { Verdict.Available => "사용 가능", Verdict.Partial => "일부 사용 가능", Verdict.Blocked => Plan + "에서 열려요", _ => "이 PC에서 미지원" };
}

/// One requirement and whether this PC meets it ("" detail when not read).
public sealed record Requirement(string What, string Needed, string ThisPc, bool? Met);

public static class PcSupport
{
    public const int MinWindowsBuild = 19041;      // Windows 10 version 2004
    public const int MinFeatureLevel = 0xb000;     // Direct3D 11 feature level 11_0

    public static string LevelText(int fl) => fl <= 0 ? "확인 못 함" : $"{fl >> 12}_{(fl >> 8) & 0xf}";

    public static string Vendor(string v) => v switch { "nvidia" => "NVIDIA", "amd" => "AMD", "intel" => "Intel", _ => "기타" };

    public static bool WindowsOk(PcFacts pc) => pc.OsMajor >= 10 && pc.OsBuild >= MinWindowsBuild && pc.Os64;
    public static IEnumerable<GpuFacts> Capable(PcFacts pc) => pc.Gpus.Where(g => g.FeatureLevel >= MinFeatureLevel);

    /// The checks the page lists first, each with this PC's value.
    public static IReadOnlyList<Requirement> Requirements(PcFacts pc)
    {
        var list = new List<Requirement>
        {
            new("Windows", $"Windows 10 버전 2004(빌드 {MinWindowsBuild}) 이상, 64비트",
                pc.OsBuild > 0 ? $"{pc.OsName} (빌드 {pc.OsBuild}{(pc.Os64 ? ", 64비트" : ", 32비트")})" : "확인 못 함",
                pc.OsBuild > 0 ? WindowsOk(pc) : null),
            new("그래픽 (Direct3D 11)", "기능 수준 11_0 이상인 그래픽 장치 하나 이상",
                pc.Gpus.Count == 0 ? "그래픽 장치를 읽지 못함" : string.Join(", ", pc.Gpus.Select(g => $"{g.Name} ({LevelText(g.FeatureLevel)})")),
                pc.Gpus.Count == 0 || pc.Gpus.All(g => g.FeatureLevel == 0) ? null : Capable(pc).Any()),
            new("CPU", "정해진 최소 사양 없음",
                pc.CpuName.Length > 0 ? $"{pc.CpuName}{(pc.Cores > 0 ? $" · {pc.Cores}코어 {pc.Threads}스레드" : "")}" : "확인 못 함", true),
            new("RAM", "정해진 최소 용량 없음", pc.RamMB > 0 ? Gb(pc.RamMB) : "확인 못 함", true),
            new("그래픽 메모리(VRAM)", "정해진 최소 용량 없음",
                pc.Gpus.Count == 0 ? "확인 못 함" : string.Join(", ", pc.Gpus.Select(g => $"{g.Name} {(g.VramMB > 0 ? Gb(g.VramMB) : g.Integrated ? "공유 메모리" : "확인 못 함")}")), true),
            new("SystemBoost 구성 요소", "프레임 생성 엔진(sb_framegen.exe), 부스트 도우미(sb_helper.exe)",
                (pc.EngineFile ? "엔진 있음" : "엔진 없음") + " · " + (pc.HelperFile ? "도우미 있음" : "도우미 없음"), pc.EngineFile && pc.HelperFile),
        };
        return list;
    }

    private static string Gb(long mb) => (mb / 1024.0).ToString(mb % 1024 == 0 ? "0" : "0.0", CultureInfo.InvariantCulture) + "GB";

    /// Why frame generation and upscaling cannot run on this PC; null when they can.
    public static string? FrameGenMissing(PcFacts pc)
    {
        var why = new List<string>();
        if (pc.OsBuild > 0 && !WindowsOk(pc)) why.Add($"Windows 10 버전 2004(빌드 {MinWindowsBuild}) 이상 64비트가 필요해요 (이 PC: 빌드 {pc.OsBuild})");
        if (pc.Gpus.Count > 0 && pc.Gpus.Any(g => g.FeatureLevel > 0) && !Capable(pc).Any())
            why.Add("Direct3D 11 기능 수준 11_0 이상인 그래픽 장치가 없어요");
        if (!pc.EngineFile) why.Add("프레임 생성 엔진(sb_framegen.exe)이 없어요. 앱을 다시 설치해 주세요");
        return why.Count == 0 ? null : string.Join(" · ", why);
    }

    public static string? DualGpuMissing(PcFacts pc)
    {
        if (FrameGenMissing(pc) is { } fg) return fg;
        var ok = Capable(pc).ToList();
        if (!ok.Any(g => g.Integrated) || !ok.Any(g => !g.Integrated))
            return "내장 그래픽과 외장 그래픽이 모두 있는 PC에서만 돼요 (이 PC: " + (pc.Gpus.Count == 0 ? "그래픽 장치를 읽지 못함" : string.Join(", ", pc.Gpus.Select(g => (g.Integrated ? "내장 " : "외장 ") + g.Name))) + ")";
        return null;
    }

    public static string? GpuTuningMissing(PcFacts pc, bool amdDriverFeatures)
    {
        if (pc.Gpus.Any(g => g.Vendor == "nvidia" && !g.Integrated)) return null;
        if (amdDriverFeatures && !pc.Laptop && pc.Gpus.Any(g => g.Vendor == "amd" && !g.Integrated)) return null;
        return amdDriverFeatures ? "NVIDIA 그래픽카드나 데스크톱 AMD 그래픽카드가 필요해요" : "NVIDIA 그래픽카드가 필요해요 (AMD · Intel은 아직 지원하지 않아요)";
    }

    private static string? Both(string? a, string? b) => a == null ? b : b == null ? a : a + " · " + b;

    public static string? HelperMissing(PcFacts pc) =>
        pc.HelperFile ? null : "부스트 도우미(sb_helper.exe)가 없어요. 앱을 다시 설치해 주세요";

    /// The free boost items (BoostCatalog) that work without sb_helper.exe, and those that do not. "게임 중 알림·업데이트
    /// 일시정지" is in both: the notifications stop, Windows Update does not (WindowsBoostBackend.ApplyAsync).
    /// SystemBoost.Plans.Tests compares them with the catalog.
    public static readonly IReadOnlyList<string> WithoutHelper = new[]
    {
        "백그라운드 작업 집합 정리", "게임을 고성능 GPU로 지정", "백그라운드를 E코어로", "고성능 전원 계획", "대용량 다운로드 감지",
        "Windows 게임 모드", "Xbox 백그라운드 녹화 끄기", "게임 중 알림 일시정지",
    };
    public static readonly IReadOnlyList<string> NeedHelper = new[]
    {
        "대기 메모리 정리", "하드웨어 가속 GPU 스케줄링", "드라이버 게임 프로필", "게임 우선순위 '보통 이상'", "네트워크 어댑터 절전 끄기", "Windows 업데이트 일시정지",
    };
    public static string HelperPartly =>
        $"부스트 도우미(sb_helper.exe)가 없어서 일부만 돼요. 되는 것: {string.Join(", ", WithoutHelper)}. 안 되는 것: {string.Join(", ", NeedHelper)}. 앱을 다시 설치하면 모두 쓸 수 있어요";

    /// Every feature of the plan comparison, for this PC and the plan in force (tier).
    public static IReadOnlyList<SupportLine> Lines(PcFacts pc, PlanTier tier, bool amdDriverFeatures)
    {
        var lines = new List<SupportLine>();
        void Add(string feature, PremiumFeature? gate, string? missing, string ok)
        {
            var need = gate is { } g ? PlanRules.MinTier(g) : PlanTier.Free;
            string plan = need == PlanTier.Free ? "무료" : PlanRules.Name(need) + (need == PlanTier.Biz ? "" : " 이상");
            if (missing != null) lines.Add(new(feature, plan, Verdict.Unsupported, missing));
            else if (tier < need) lines.Add(new(feature, plan, Verdict.Blocked, $"이 PC는 지원하지만 {PlanRules.Name(need)} 플랜 기능이에요" +
                (gate is PremiumFeature.AutoAndHighMultiplier or PremiumFeature.UltraMultiplier or PremiumFeature.QualityMode or PremiumFeature.DualGpu
                         or PremiumFeature.PerGameProfiles or PremiumFeature.Overclock ? ". 안티치트가 있는 게임에서는 플랜을 사도 막혀요" : "")));
            else lines.Add(new(feature, plan, Verdict.Available, ok));
        }
        const string fgOk = "이 PC가 요구 사항을 충족해요. 안티치트가 있는 게임에서는 보호 모드가 막아요";
        var fg = FrameGenMissing(pc);
        Add("프레임 생성 2배", null, fg, fgOk);
        Add("프레임 생성 자동 · 3 · 4배", PremiumFeature.AutoAndHighMultiplier, fg, fgOk);
        Add("프레임 생성 6 · 8배", PremiumFeature.UltraMultiplier, fg, fgOk);
        Add("품질 모드 '품질'", PremiumFeature.QualityMode, fg, fgOk);
        Add("업스케일링 + 선명화", null, fg, fgOk);
        Add("듀얼 GPU", PremiumFeature.DualGpu, DualGpuMissing(pc), "내장 · 외장 그래픽이 모두 있어요. 빨라진다는 뜻은 아니고 느려질 수도 있으니, 켜기 전과 후를 재 보세요. 안티치트가 있는 게임에서는 보호 모드가 막아요");
        Add("FPS 표시 · 모니터링 · 벤치마크", null, null, "Windows와 드라이버가 주는 값을 읽어요. 안티치트가 있는 게임에서는 FPS 표시와 FPS 측정을 보호 모드가 막아요");
        if (!pc.HelperFile) lines.Add(new("게임 부스트 (일반 최적화)", "무료", Verdict.Partial, HelperPartly));
        else Add("게임 부스트 (일반 최적화)", null, null, "안티치트가 있는 게임에서도 써요. 다만 게임 실행 파일에 붙는 항목(게임 우선순위, 드라이버 게임 프로필)은 그런 게임에 적용하지 않아요. 일부 항목은 관리자 확인 창을 한 번 띄워요");
        Add("자원 분배 (사용량 그래프 · 우선/낮춤)", null, null, "게임과 안티치트 프로그램은 건드리지 않아요");
        Add("자원 분배 · CPU 최대 사용량 제한", PremiumFeature.CpuLimit, null, "게임과 안티치트 프로그램은 건드리지 않아요");
        Add("게임별 자동 최적화", PremiumFeature.PerGameProfiles, HelperMissing(pc), "안티치트가 있는 게임에는 적용하지 않아요");
        Add("GPU 오버클럭 / 전력 제한", PremiumFeature.Overclock, Both(GpuTuningMissing(pc, amdDriverFeatures), HelperMissing(pc)), "안내에 동의해야 켜지고, 안티치트가 있는 게임이 실행 중인 동안에는 바꾸지 않아요");
        Add("PC 맞춤 추천", PremiumFeature.PcCheck, null, "사양을 읽고 짧은 측정을 한 뒤 추천해요. 결과는 이 PC에만 남아요");
        Add("방송 모드", PremiumFeature.StreamMode, null, "방송 프로그램이 켜져 있는 동안만 바뀌어요");
        Add("업무 모드", PremiumFeature.WorkMode, null, "화상 회의 · 고른 업무 프로그램이 켜져 있는 동안만 바뀌어요");
        Add("시작 프로그램 정리", PremiumFeature.StartupApps, null, "Windows와 함께 시작하는 프로그램을 끄고 켜요");
        return lines;
    }

    /// The fixed sentences of the page: some games are not supported, and no numbers are promised.
    public static readonly IReadOnlyList<string> Notes = new[]
    {
        "모든 게임을 지원하지는 않아요. 안티치트가 있는 게임에서는 게임사가 공식적으로 허용한다고 확인되지 않는 한 프레임 생성, 업스케일, 화면 캡처, FPS 표시, FPS 측정, 게임별 설정이 막히고, 전체 화면 전용 게임은 캡처되지 않을 수 있어요.",
        "이 검사는 이 PC가 기능을 켤 수 있는지만 보여 줘요. 게임에서 얼마나 빨라지는지는 게임과 설정마다 달라서 미리 알려 드리지 않아요. 구매 전에 무료 플랜의 2배 프레임 생성과 '실제 게임 측정'으로 직접 확인해 보세요.",
        "검사에 쓴 정보(사양, 설치된 게임, 실행 중인 프로그램 이름)는 이 PC에서만 쓰고 어디에도 보내지 않아요.",
    };
}
