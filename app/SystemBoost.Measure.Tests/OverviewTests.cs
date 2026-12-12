// The dashboard's '최근 측정' card (MeasureOverview): the newest session, and only measured numbers in its words.
using System;
using System.Collections.Generic;
using System.Linq;
using SystemBoost.App.Services.Measure;

namespace SystemBoost.Measure.Tests;

internal static class OverviewTests
{
    private static PhaseSummary Phase(string phase, double src, double shownSec, double? shownSrc, double? shownOut) =>
        new(phase, 30, src, shownSec, shownSrc, shownOut, null, null, null, null, 0, 0, new Dictionary<string, double>(),
            FrameTimeSummary.Empty, FrameTimeSummary.Empty);

    private static MeasureSessionInfo Info(DateTime at, string title, PhaseSummary? b, PhaseSummary? f, string scene = "game") => new()
    {
        Id = at.ToString("yyyyMMdd-HHmmss"), Created = at, WindowTitle = title, WindowWidth = 1920, WindowHeight = 1080,
        Baseline = b, FrameGen = f, Scene = scene,
    };

    public static void Run()
    {
        T.Test("overview: no session -> null", () => T.Check(MeasureOverview.Latest(Array.Empty<MeasureSessionInfo>()) == null, "null"));

        T.Test("overview: newest session by its time, not by list order", () =>
        {
            var old = Info(new DateTime(2026, 12, 1, 9, 0, 0), "old", null, null);
            var nu = Info(new DateTime(2026, 12, 9, 9, 0, 0), "new", null, null);
            T.Equal("new", MeasureOverview.Latest(new[] { old, nu, old })!.WindowTitle, "latest");
        });

        T.Test("overview: title has the time, window and resolution; the test scene by its name", () =>
        {
            var s = Info(new DateTime(2026, 12, 10, 21, 30, 0), "My Game", null, null);
            T.Check(MeasureOverview.Title(s).StartsWith("2026-12-10 21:30 · My Game · "), MeasureOverview.Title(s));
            var bench = Info(new DateTime(2026, 12, 10, 21, 30, 0), "SystemBoost bench", null, null, MeasureConditions.SceneBench);
            T.Check(MeasureOverview.Title(bench).Contains("SystemBoost 테스트 장면"), MeasureOverview.Title(bench));
        });

        T.Test("overview: a phase not measured says so, no number is made up", () =>
        {
            var s = Info(DateTime.Now, "g", Phase("baseline", 60, 0, null, null), null);
            var n = MeasureOverview.Numbers(s);
            T.Check(n.Contains("60.0 fps") && n.Contains("프레임 생성 측정: 안 함"), n);
            var none = MeasureOverview.Numbers(Info(DateTime.Now, "g", null, null));
            T.Check(none.Contains("기준 측정: 안 함") && !none.Any(char.IsDigit), none);
        });

        T.Test("overview: frame generation shown -> screen and source fps; not shown -> said plainly", () =>
        {
            var shown = MeasureOverview.Numbers(Info(DateTime.Now, "g", Phase("baseline", 60, 0, null, null), Phase("framegen", 58, 25, 57, 114)));
            T.Check(shown.Contains("화면 114.0 fps") && shown.Contains("게임 원본 57.0 fps"), shown);
            var not = MeasureOverview.Numbers(Info(DateTime.Now, "g", null, Phase("framegen", 58, 0, null, null)));
            T.Check(not.Contains("나가지 않았어요"), not);
        });
    }
}
