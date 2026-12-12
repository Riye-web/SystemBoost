using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SystemBoost.App.Services.Update;
using static SystemBoost.Update.Tests.T;

namespace SystemBoost.Update.Tests;

internal static class StartGuardTests
{
    private static readonly DateTime T0 = new(2026, 12, 10, 3, 0, 0, DateTimeKind.Utc);

    // Coming from 0.8.22, which wrote no starts.json: the first start seeds Previous from the agreement record, as StartGuard
    // does (the wiring itself: SystemBoost.UpdateFlow.Tests).
    private static StartGuardState First(string? agreedIn, string version, DateTime at)
    {
        var s = StartGuardRules.OnStart(StartGuardState.Fresh, version, at);
        return s with { Previous = StartGuardRules.BeforeRecords(agreedIn, version) };
    }

    // A PC on 0.9.0 that starts well, about to get 0.9.1.
    private static StartGuardState Updated() => StartGuardRules.MarkReached(StartGuardRules.OnStart(StartGuardState.Fresh, "0.9.0", T0), "0.9.0");

    public static void Run()
    {
        Test("0.8.22 to 0.9.0: no start records, the agreement record names the version to go back to", () =>
        {
            var t = T0.AddHours(1);
            var s = First("0.8.22", "0.9.0", t);
            s = StartGuardRules.OnStart(s, "0.9.0", t.AddMinutes(1));
            Check(!StartGuardRules.ShouldOffer(s, "0.9.0", t.AddMinutes(1)), "second: no");
            s = StartGuardRules.OnStart(s, "0.9.0", t.AddMinutes(2));
            Check(StartGuardRules.ShouldOffer(s, "0.9.0", t.AddMinutes(2)), "third: offer");
            Equal("0.8.22", StartGuardRules.RollbackTarget(s, "0.9.0"), "target");
        });
        Test("the agreement record: an older version still published, else 0.8.22; not this version, a newer one or junk", () =>
        {
            Equal("0.8.21", StartGuardRules.BeforeRecords("0.8.21", "0.9.0"), "published");
            Equal("0.8.22", StartGuardRules.BeforeRecords("0.8.9", "0.9.0"), "no longer published");
            foreach (var v in new[] { "0.9.0", "0.9.1", "", null, "?", "junk" }) Check(StartGuardRules.BeforeRecords(v, "0.9.0") == null, v ?? "null");
        });
        Test("three failed starts of a new version within 10 minutes offer the previous version", () =>
        {
            var s = Updated();
            var t = T0.AddHours(1);
            s = StartGuardRules.OnStart(s, "0.9.1", t);
            Check(!StartGuardRules.ShouldOffer(s, "0.9.1", t), "first start: no");
            s = StartGuardRules.OnStart(s, "0.9.1", t.AddMinutes(1));
            Check(!StartGuardRules.ShouldOffer(s, "0.9.1", t.AddMinutes(1)), "second: no");
            s = StartGuardRules.OnStart(s, "0.9.1", t.AddMinutes(2));
            Check(StartGuardRules.ShouldOffer(s, "0.9.1", t.AddMinutes(2)), "third: offer");
            Equal("0.9.0", StartGuardRules.RollbackTarget(s, "0.9.1"), "target");
        });
        Test("a start that reached the main window breaks the series", () =>
        {
            var s = Updated();
            var t = T0.AddHours(1);
            s = StartGuardRules.OnStart(s, "0.9.1", t);
            s = StartGuardRules.OnStart(s, "0.9.1", t.AddMinutes(1));
            s = StartGuardRules.MarkReached(s, "0.9.1");
            s = StartGuardRules.OnStart(s, "0.9.1", t.AddMinutes(2));
            Check(!StartGuardRules.ShouldOffer(s, "0.9.1", t.AddMinutes(2)), "no offer");
        });
        Test("failed starts spread over more than the window are not a crash loop", () =>
        {
            var s = Updated();
            var t = T0.AddHours(1);
            s = StartGuardRules.OnStart(s, "0.9.1", t);
            s = StartGuardRules.OnStart(s, "0.9.1", t.AddMinutes(6));
            s = StartGuardRules.OnStart(s, "0.9.1", t.AddMinutes(11));
            Check(!StartGuardRules.ShouldOffer(s, "0.9.1", t.AddMinutes(11)), "11 minutes");
        });
        Test("a first install (no previous version) is never offered a rollback", () =>
        {
            var s = StartGuardState.Fresh;
            for (int i = 0; i < 3; i++) s = StartGuardRules.OnStart(s, "0.9.1", T0.AddMinutes(i));
            Check(StartGuardRules.CrashLoop(s, "0.9.1", T0.AddMinutes(2)), "it is a crash loop");
            Check(!StartGuardRules.ShouldOffer(s, "0.9.1", T0.AddMinutes(2)), "but nothing to go back to");
        });
        Test("'no' is remembered for this version only", () =>
        {
            var s = Updated();
            for (int i = 0; i < 3; i++) s = StartGuardRules.OnStart(s, "0.9.1", T0.AddHours(1).AddMinutes(i));
            s = StartGuardRules.Declined(s, "0.9.1");
            s = StartGuardRules.OnStart(s, "0.9.1", T0.AddHours(1).AddMinutes(3));
            Check(!StartGuardRules.ShouldOffer(s, "0.9.1", T0.AddHours(1).AddMinutes(3)), "declined");
            for (int i = 0; i < 3; i++) s = StartGuardRules.OnStart(s, "0.9.2", T0.AddHours(2).AddMinutes(i));
            Check(StartGuardRules.ShouldOffer(s, "0.9.2", T0.AddHours(2).AddMinutes(2)), "next version asks again");
            Equal("0.9.1", StartGuardRules.RollbackTarget(s, "0.9.2"), "previous is 0.9.1 now");
        });
        Test("a clock set back does not create a crash loop", () =>
        {
            var s = Updated();
            for (int i = 0; i < 3; i++) s = StartGuardRules.OnStart(s, "0.9.1", T0.AddHours(1).AddMinutes(i));
            Check(!StartGuardRules.CrashLoop(s, "0.9.1", T0), "now before the first start");
        });
        Test("the record keeps at most Keep starts", () =>
        {
            var s = Updated();
            for (int i = 0; i < 50; i++) s = StartGuardRules.OnStart(s, "0.9.1", T0.AddDays(i));
            Equal(StartGuardRules.Keep, s.Starts.Count, "kept");
        });
        Test("start records survive the file round trip", () =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "sbupd-" + Guid.NewGuid().ToString("N"));
            try
            {
                var f = new UpdateFiles(dir);
                var s = Updated();
                f.Save("starts.json", s);
                var back = f.Load<StartGuardState>("starts.json")!;
                Equal("0.9.0", back.Current, "current");
                Check(back.Starts.Single().Reached, "reached kept");
                File.WriteAllText(Path.Combine(dir, "starts.json"), "{broken");
                Check(f.Load<StartGuardState>("starts.json") == null, "a broken file reads as none");
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        });
    }
}
