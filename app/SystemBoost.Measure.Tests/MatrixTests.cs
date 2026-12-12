// The measurement matrix's plan: options, cells, run order and the time it takes (tools/bench-scene/runner/MatrixPlan.cs).
using System;
using System.Linq;
using SystemBoost.BenchRunner;

namespace SystemBoost.Measure.Tests;

internal static class MatrixTests
{
    public static void Run()
    {
        T.Test("matrix defaults: 3 resolutions x 3 rates, baseline + x2/x3/x4, 3 repetitions of 20 s", () =>
        {
            var (o, err) = MatrixPlan.Parse(Array.Empty<string>());
            T.Check(err == null && o != null, "parsed");
            T.Equal(3, o!.Resolutions.Count, "resolutions");
            T.Equal("30,45,60", string.Join(",", o.Fps), "fps");
            T.Equal("off,x2,x3,x4", string.Join(",", o.Modes), "modes");
            T.Equal(3, o.Reps, "reps");
            T.Equal(20, o.Seconds, "seconds");
            T.Check(!o.DryRun && !o.AllowOversize, "flags off");
        });
        T.Test("matrix options parse and refuse bad values", () =>
        {
            var (o, _) = MatrixPlan.Parse(new[] { "--res", "1080p,2560x1440", "--fps", "60", "--modes", "off,X2", "--reps", "1", "--seconds", "10", "--dry-run" });
            T.Equal((2560, 1440), o!.Resolutions[1], "WxH");
            T.Equal("off,x2", string.Join(",", o.Modes), "modes lower-cased");
            T.Check(o.DryRun, "dry run");
            foreach (var bad in new[] { new[] { "--fps", "5" }, new[] { "--modes", "x5" }, new[] { "--reps", "0" }, new[] { "--seconds", "2" },
                                        new[] { "--res", "100x100" }, new[] { "--load", "ultra" }, new[] { "--bogus", "1" }, new[] { "--out" } })
                T.Check(MatrixPlan.Parse(bad).Error != null, "refused: " + string.Join(" ", bad));
        });
        T.Test("cells larger than the screen are skipped unless allowed", () =>
        {
            var (o, _) = MatrixPlan.Parse(Array.Empty<string>());
            var (run, skipped) = MatrixPlan.Cells(o!, 3840, 1080);
            T.Equal(3, run.Count, "only 1080p fits a 3840x1080 screen");
            T.Equal(6, skipped.Count, "1440p and 4K skipped");
            var (all, none) = MatrixPlan.Cells(o! with { AllowOversize = true }, 3840, 1080);
            T.Equal(9, all.Count, "all when allowed");
            T.Equal(0, none.Count, "none skipped");
            T.Equal(9, MatrixPlan.Cells(o!, 3840, 2160).Run.Count, "a 4K screen runs all");
            T.Equal("1920x1080-30fps", run[0].Id, "cell id");
        });
        T.Test("run order: every repetition runs every mode", () =>
        {
            var (o, _) = MatrixPlan.Parse(new[] { "--reps", "2", "--modes", "off,x2" });
            var order = MatrixPlan.RunOrder(o!);
            T.Equal("1off 1x2 2off 2x2", string.Join(" ", order.Select(r => r.Rep + r.Mode)), "order");
        });
        T.Test("time estimate of the default matrix", () =>
        {
            var (o, _) = MatrixPlan.Parse(Array.Empty<string>());
            // a run: start 2.5 + 20 + stop 1.5 (+3 alone for frame generation); a cell: 2 + 3 + 3 x (24 + 3 x 27) + 1
            T.Near(24, MatrixPlan.RunSeconds(o!, "off"), 1e-9, "baseline run");
            T.Near(27, MatrixPlan.RunSeconds(o!, "x2"), 1e-9, "frame generation run");
            T.Near(321, MatrixPlan.CellSeconds(o!), 1e-9, "cell");
            T.Near(2889, MatrixPlan.TotalSeconds(o!, 9), 1e-9, "nine cells");
            T.Equal("48분 9초", MatrixPlan.Duration(2889), "duration words");
            T.Equal("1시간 5분", MatrixPlan.Duration(3900), "hours");
        });
        T.Test("scene load is recorded as the preset, never guessed", () =>
        {
            T.Equal("low", MatrixPlan.PresetOfLoad("light"), "light");
            T.Equal("mid", MatrixPlan.PresetOfLoad("medium"), "medium");
            T.Equal("high", MatrixPlan.PresetOfLoad("heavy"), "heavy");
        });
    }
}
