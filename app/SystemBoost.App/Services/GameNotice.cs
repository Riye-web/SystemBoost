// The game-use notice: using SystemBoost with a game is the user's choice and responsibility; bans and restrictions by a
// game company or its anti-cheat are not the seller's (licence agreement Article 5(4)(5), in force 2027-01-08).
// Shown on the frame-generation page at all times (Short + '자세히') and, before frame generation or upscaling is
// started from that page, in GameNoticeDialog until the user ticks '다시 보지 않기' and confirms. That choice is kept in
// game-notice.json in the data folder, on this PC only; nothing is sent.
using System;
using System.IO;
using System.Text.Json;

namespace SystemBoost.App.Services;

public static class GameNotice
{
    public const string FileName = "game-notice.json";

    public const string Title = "게임에서 쓰기 전에 꼭 읽어 주세요";

    public const string Game =
        "SystemBoost를 게임과 함께 쓰는 것은 사용자의 선택이고, 그 책임은 사용자에게 있어요. " +
        "게임사나 안티치트가 계정 정지, 이용 제한, 접속 차단 같은 조치를 하더라도 판매자는 책임지지 않아요. " +
        "쓰기 전에 그 게임의 약관과 규정을 직접 확인하세요. 안티치트가 있는 게임과 경쟁 게임에서는 쓰지 않는 것을 권해요.";

    public const string Fact =
        "SystemBoost는 게임 파일이나 메모리를 건드리지 않고 화면 위에 따로 그려요. " +
        "그래도 게임사가 어떻게 판단할지는 보장할 수 없어요. 안티치트가 있는 게임에서는 시험하지 않았어요.";

    public const string Short =
        "게임과 함께 쓰는 책임은 사용자에게 있어요. 안티치트나 게임사의 계정 정지 · 이용 제한은 판매자가 책임지지 않아요.";

    public const string More = "자세히";

    private sealed record State(bool DontShowAgain, DateTimeOffset At);

    /// True until '다시 보지 않기' was ticked and confirmed once. An unreadable file asks again.
    public static bool ShouldAsk(string path)
    {
        try
        {
            if (!File.Exists(path)) return true;
            var s = JsonSerializer.Deserialize<State>(File.ReadAllText(path));
            return s is not { DontShowAgain: true };
        }
        catch { return true; }
    }

    /// The dialog's answer: start = '확인하고 켜기'. Ticking '다시 보지 않기' is kept only together with a start.
    public static bool Decide(bool start, bool dontShowAgain, string path)
    {
        if (start && dontShowAgain)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, JsonSerializer.Serialize(new State(true, DateTimeOffset.Now)));
            }
            catch { /* asked again next time */ }
        }
        return start;
    }
}
