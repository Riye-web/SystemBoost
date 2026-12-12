// The one-time game notice (GameNotice): '다시 보지 않기' holds only for the wording that was confirmed.
using System;
using System.IO;
using SystemBoost.App.Services;
using static SystemBoost.GameCompat.Tests.T;

namespace SystemBoost.GameCompat.Tests;

internal static class NoticeTests
{
    private static void WithFile(Action<string> body)
    {
        var dir = Path.Combine(Path.GetTempPath(), "sb-notice-" + Guid.NewGuid().ToString("N"));
        try { body(Path.Combine(dir, GameNotice.FileName)); }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    public static void Run()
    {
        Test("notice: asked when there is no file", () => WithFile(p => Check(GameNotice.ShouldAsk(p), "no file asks")));
        Test("notice: '다시 보지 않기' with a start stops asking for this wording", () => WithFile(p =>
        {
            Check(GameNotice.Decide(true, true, p), "start");
            Check(!GameNotice.ShouldAsk(p), "not asked again");
        }));
        Test("notice: cancel or no tick keeps asking", () => WithFile(p =>
        {
            Check(!GameNotice.Decide(false, true, p), "cancel does not start");
            Check(GameNotice.ShouldAsk(p), "cancel with tick still asks");
            Check(GameNotice.Decide(true, false, p), "start");
            Check(GameNotice.ShouldAsk(p), "start without tick still asks");
        }));
        Test("notice: a file from 0.8.22 (no wording id) asks once more", () => WithFile(p =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, "{\"DontShowAgain\":true,\"At\":\"2026-12-06T10:00:00+09:00\"}");
            Check(GameNotice.ShouldAsk(p), "old file asks again");
        }));
        Test("notice: another wording id asks again; a broken file asks", () => WithFile(p =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, "{\"DontShowAgain\":true,\"At\":\"2026-12-06T10:00:00+09:00\",\"Text\":\"0000000000000000\"}");
            Check(GameNotice.ShouldAsk(p), "different wording asks");
            File.WriteAllText(p, "{not json");
            Check(GameNotice.ShouldAsk(p), "broken file asks");
        }));
        Test("notice: the wording id is 16 hex digits and stable", () =>
        {
            Equal(16, GameNotice.TextId.Length, "length");
            Equal(GameNotice.TextId, GameNotice.TextId, "stable");
        });
    }
}
