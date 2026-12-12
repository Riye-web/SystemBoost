// '호환성 문제 신고': the text the user copies into the official Discord. Only what is needed to look at the game:
// the program name (never its folder, which can hold the Windows user name), the list entry, the status, what was
// detected and decided, the app and list versions. No window title, no PC name, no account, no key.
// The JSON part is format 1 of a report a server endpoint could take later as it is (POST, application/json).
using System.Linq;
using System.Text.Json;

namespace SystemBoost.App.Services.GameCompat;

public static class CompatReport
{
    public const int Format = 1;
    public const string DiscordUrl = "https://discord.gg/zUyeV2SJwm";

    public sealed record Payload(int Format, string AppVersion, int DbRevision, string Os, string Exe, string? GameId,
                                 string? Status, string[] AntiCheats, string Feature, string Decision, string UserNote);

    public static Payload Build(string appVersion, int dbRevision, string os, CompatDetection d, CompatDecision decision) =>
        new(Format, appVersion, dbRevision, os, ExeOnly(d.Target.ExeName), d.Entry?.Id,
            d.Entry is { } e ? CompatText.Code(e.Status) : null,
            d.Hits.Select(h => h.AntiCheatId).Distinct().ToArray(),
            CompatText.Code(decision.Feature), decision.Allowed ? "allowed" : "blocked", "");

    /// The file name only, whatever came in.
    public static string ExeOnly(string? exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return "unknown";
        var s = exe.Replace('/', '\\');
        int i = s.LastIndexOf('\\');
        return i >= 0 ? s[(i + 1)..] : s;
    }

    public static string Json(Payload p) =>
        JsonSerializer.Serialize(p, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

    /// The text for the clipboard: a few Korean lines to fill in, then the JSON.
    public static string Text(Payload p, string? gameName, string? statusKorean) =>
        "[SystemBoost 호환성 문제 신고]\n" +
        $"게임 실행 파일: {p.Exe}\n" +
        $"게임: {gameName ?? "목록에 없음"}\n" +
        $"정책 상태: {statusKorean ?? "목록에 없음"}\n" +
        $"감지된 안티치트: {(p.AntiCheats.Length == 0 ? "없음" : string.Join(", ", p.AntiCheats))}\n" +
        $"SystemBoost {p.AppVersion} · 호환성 목록 {p.DbRevision}\n" +
        "어떤 문제였는지 적어 주세요: \n\n" +
        "```json\n" + Json(p) + "\n```\n";
}
