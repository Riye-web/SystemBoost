// '호환성 문제 신고': only the program name, statuses and versions; never a folder, window title or user name.
using System.Text.Json;
using SystemBoost.App.Services.GameCompat;
using static SystemBoost.GameCompat.Tests.T;

namespace SystemBoost.GameCompat.Tests;

internal static class ReportTests
{
    public static void Run()
    {
        var db = Fx.SmallDb();

        Test("report keeps the program name and drops its folder", () =>
        {
            var target = new GameTarget("prot.exe", @"C:\Users\홍길동\Games\ProtGame\prot.exe", "ProtWindowClass");
            var d = CompatDetector.Detect(db, target, Fx.Snap(new[] { "EasyAntiCheat" }));
            var dec = CompatPolicy.Decide(CompatFeature.FrameGeneration, d, db.Revision);
            var p = CompatReport.Build("0.8.22", db.Revision, "Windows 10.0.26100.0", d, dec);
            var text = CompatReport.Text(p, d.Entry?.Name, "정책 미확인");
            Check(!text.Contains("홍길동") && !text.Contains("Users") && !text.Contains("ProtGame\\"), text);
            Check(!text.Contains("ProtWindowClass"), "window class");
            Check(text.Contains("prot.exe") && text.Contains("0.8.22") && text.Contains("정책 미확인"), text);
            Equal("blocked", p.Decision, "decision");
            Equal("unknown", p.Status, "status code");
        });

        Test("report JSON is format 1 with camelCase fields a server can take", () =>
        {
            var d = CompatDetector.Detect(db, Fx.Exe("indie.exe"), Fx.Snap());
            var p = CompatReport.Build("0.8.22", 7, "Windows", d, CompatPolicy.Decide(CompatFeature.FrameGeneration, d, 7));
            using var doc = JsonDocument.Parse(CompatReport.Json(p));
            var r = doc.RootElement;
            Equal(1, r.GetProperty("format").GetInt32(), "format");
            Equal("indie.exe", r.GetProperty("exe").GetString(), "exe");
            Equal(7, r.GetProperty("dbRevision").GetInt32(), "revision");
            Equal("allowed", r.GetProperty("decision").GetString(), "decision");
            Equal(JsonValueKind.Null, r.GetProperty("gameId").ValueKind, "no entry");
            Equal(0, r.GetProperty("antiCheats").GetArrayLength(), "no anti-cheat");
        });

        Test("ExeOnly strips any folder", () =>
        {
            Equal("a.exe", CompatReport.ExeOnly(@"C:\x\y\a.exe"), "backslash");
            Equal("a.exe", CompatReport.ExeOnly("/x/a.exe"), "slash");
            Equal("unknown", CompatReport.ExeOnly(null), "null");
        });

        Test("report goes to the official Discord", () => Equal("https://discord.gg/zUyeV2SJwm", CompatReport.DiscordUrl, "url"));
    }
}
