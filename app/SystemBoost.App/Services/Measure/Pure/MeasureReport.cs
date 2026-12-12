// 실제 게임 측정: the result card's words and numbers, from a session's summaries. Only measured values; the one
// estimate (added latency) says it is one and how it was made. Pure (app/SystemBoost.Measure.Tests).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SystemBoost.App.Services.Measure;

public sealed record MeasureRow(string Label, string Baseline, string FrameGen);

public static class MeasureReport
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public const string None = "—";

    public static string Fps(double? v) => v is double d && d > 0 ? d.ToString("0.0", Inv) + " fps" : None;
    public static string Ms(double? v) => v is double d && double.IsFinite(d) ? d.ToString("0.0", Inv) + " ms" : None;
    public static string Pct(double? v) => v is double d && double.IsFinite(d) ? d.ToString("0", Inv) + "%" : None;

    public const string LatencyHow =
        "추정 추가 지연 = 원본 프레임 1장 간격 + 엔진 GPU 처리 시간(분석 + 생성 + GPU 간 전송)이에요. 보간은 다음 원본 프레임을 기다려야 해서 그만큼 늦게 보여요. " +
        "'프레임 생성' 화면의 '추가 지연'은 이 식이 아니라, 엔진이 캡처한 게임 화면을 다시 내보내기까지 걸린 시간을 엔진 안에서 잰 값이에요. " +
        "둘 다 게임 화면이 캡처되기 전과 모니터 표시를 기다리는 시간은 빠져 있어서 실제로는 더 클 수 있고, " +
        "마우스·키보드 입력부터 화면까지의 지연은 재지 않았어요.";

    public const string Limits =
        "원본 fps는 SystemBoost가 게임 창을 캡처하면서 받은 프레임으로 셌어요. 게임 안을 읽지 않아서, 캡처가 놓친 프레임은 빠지고 " +
        "모니터 주사율보다 높게는 잘 안 나와요. 출력 fps는 SystemBoost가 화면에 보낸 프레임이에요(실제로 모니터에 표시된 시각은 아니고, 모니터 주사율보다 많으면 넘는 만큼은 표시되지 않아요). " +
        "기준 측정도 캡처는 켜져 있어서, 캡처 자체가 게임 fps를 조금 낮출 수 있어요.";

    public static List<MeasureRow> Rows(MeasureSessionInfo s)
    {
        var b = s.Baseline;
        var f = s.FrameGen;
        string Base(Func<PhaseSummary, string> pick) => b == null ? None : pick(b);
        string Gen(Func<PhaseSummary, string> pick) => f == null ? None : pick(f);
        bool fgShown = f is { ShownSeconds: > 0 };
        return new List<MeasureRow>
        {
            new("측정한 시간", Base(p => Sec(p.Seconds)), Gen(p => Sec(p.Seconds) + (p.ShownSeconds > 0 ? $" (생성 화면 {Sec(p.ShownSeconds)})" : ""))),
            new("게임 원본 fps (캡처로 잰 값)", Base(p => Fps(p.SrcFps)), Gen(p => Fps(p.ShownSrcFps ?? p.SrcFps))),
            new("화면에 나간 fps", Base(p => Fps(p.SrcFps) + " (게임 그대로)"), fgShown ? Fps(f!.ShownOutFps) : Gen(_ => "생성 프레임이 안 나갔어요")),
            new("원본 1% low", Base(p => Fps(p.Source.Low1Fps)), Gen(p => Fps(p.Source.Low1Fps))),
            new("원본 0.1% low", Base(p => Fps(p.Source.Low01Fps)), Gen(p => Fps(p.Source.Low01Fps))),
            new("출력 1% low", Base(_ => None), fgShown ? Fps(f!.Output.Low1Fps) : None),
            new("출력 0.1% low", Base(_ => None), fgShown ? Fps(f!.Output.Low01Fps) : None),
            new("원본 프레임 간격 (중앙값 / 99%)", Base(p => Gap(p.Source)), Gen(p => Gap(p.Source))),
            new("출력 프레임 간격 (중앙값 / 99%)", Base(_ => None), fgShown ? Gap(f!.Output) : None),
            new("엔진 처리 시간 (프레임당 GPU)", Base(_ => None), Gen(p => Ms(p.ProcessMs))),
            new("GPU 사용률 (전체 3D)", Base(p => Pct(p.GpuPercent)), Gen(p => Pct(p.GpuPercent))),
            new("추가 지연 (추정)", Base(_ => "없음 (생성 안 함)"), Gen(p => Ms(p.EstAddedLatencyMs))),
            new("늦은 출력 프레임", Base(_ => None), Gen(p => p.Late.ToString(Inv))),
        };
    }

    private static string Sec(double s) => s.ToString("0", Inv) + "초";
    private static string Gap(FrameTimeSummary t) =>
        t.Count == 0 ? None : $"{t.MedianMs.ToString("0.0", Inv)} / {t.P99Ms.ToString("0.0", Inv)} ms";

    /// One or two plain sentences on what the numbers say. Null when there is nothing to compare yet.
    public static string? Verdict(MeasureSessionInfo s)
    {
        var b = s.Baseline;
        var f = s.FrameGen;
        if (f == null) return b == null ? null : $"생성 없이 잰 게임은 평균 {Fps(b.SrcFps)}였어요. 이어서 '프레임 생성 측정'을 해 보세요.";
        if (f.ShownSeconds <= 0)
        {
            var states = string.Join(", ", f.StateSeconds.OrderByDescending(kv => kv.Value)
                .Select(kv => $"{MeasureState.Korean(kv.Key)} {Sec(kv.Value)}"));
            return "이번 측정에서는 생성한 프레임이 화면에 나간 시간이 없었어요" + (states.Length > 0 ? $" ({states})." : ".") +
                   " 지금 엔진은 프레임 생성이 켜져 있고 게임 창이 앞에 있으면 생성 프레임을 늘 내보내요. 배수가 '끄기'였는지 확인해 주세요.";
        }
        var share = f.Seconds > 0 ? f.ShownSeconds / f.Seconds : 0;
        string shown = $"생성 프레임이 화면에 나간 {Sec(f.ShownSeconds)}({(share * 100).ToString("0", Inv)}%) 동안 평균 {Fps(f.ShownOutFps)}를 화면에 보냈어요.";
        if (b == null || b.SrcFps <= 0) return shown + " 비교하려면 '기준 측정'도 해 주세요.";
        string ratio = f.ShownOutFps is double o ? $" 생성 없이 잰 게임 {Fps(b.SrcFps)}의 {(o / b.SrcFps).ToString("0.00", Inv)}배예요." : "";
        string cost = "";
        if (f.ShownSrcFps is double src)
        {
            double change = (src / b.SrcFps - 1) * 100;
            string how = Math.Abs(change) < 0.5 ? "와 거의 같았어요"
                : change < 0 ? $"보다 {(-change).ToString("0", Inv)}% 낮았어요" : $"보다 {change.ToString("0", Inv)}% 높았어요";
            cost = $" 그동안 게임 원본은 {Fps(src)}로, 생성 없이 잰 값{how}.";
        }
        return shown + ratio + cost;
    }
}
