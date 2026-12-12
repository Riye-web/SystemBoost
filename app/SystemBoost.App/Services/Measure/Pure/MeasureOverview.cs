// The dashboard's '최근 측정' card: the newest session saved by 실제 게임 측정, in words, with only what was measured.
// Nothing is filled in: a phase that was not measured says so. Pure (app/SystemBoost.Measure.Tests).
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SystemBoost.App.Services.Measure;

public static class MeasureOverview
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// The newest session, null when none was saved.
    public static MeasureSessionInfo? Latest(IEnumerable<MeasureSessionInfo> sessions) =>
        sessions.OrderByDescending(s => s.Created).FirstOrDefault();

    /// "2026-12-10 21:30 · 게임 창 제목 · 1920×1080" (the parts that are known).
    public static string Title(MeasureSessionInfo s)
    {
        var parts = new List<string> { s.Created.ToString("yyyy-MM-dd HH:mm", Inv) };
        var title = s.Scene == MeasureConditions.SceneBench ? MeasureConditions.SceneKorean(s.Scene) : s.WindowTitle.Trim();
        if (title.Length > 0) parts.Add(title.Length > 48 ? title[..47] + "…" : title);
        if (s.WindowWidth > 0 && s.WindowHeight > 0) parts.Add(s.ResolutionText);
        return string.Join(" · ", parts);
    }

    /// The measured numbers: the game alone, and what went to the screen with frame generation.
    public static string Numbers(MeasureSessionInfo s)
    {
        var b = s.Baseline;
        var f = s.FrameGen;
        string baseline = b == null ? "기준 측정: 안 함" : $"기준(생성 없음): 게임 {MeasureReport.Fps(b.SrcFps)}";
        string gen = f == null ? "프레임 생성 측정: 안 함"
            : f.ShownSeconds > 0 ? $"프레임 생성: 화면 {MeasureReport.Fps(f.ShownOutFps)} (게임 원본 {MeasureReport.Fps(f.ShownSrcFps ?? f.SrcFps)})"
            : "프레임 생성: 생성 프레임이 화면에 나가지 않았어요";
        return baseline + " · " + gen;
    }

    public const string Scope = "이 PC, 이 장면, 이 설정에서 잰 값이에요. 다른 게임이나 PC에서 같은 결과를 뜻하지 않아요.";
}
