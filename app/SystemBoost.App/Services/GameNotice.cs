// The game-use notice: SystemBoost is not guaranteed to be compatible with every game or anti-cheat, the user checks the
// game's terms and policies first, and bans by a game company or its anti-cheat that happen without the seller's fault
// may fall outside the seller's liability as far as the law allows; the seller's liability for its own fault (intent
// or negligence) and consumer rights stay (licence agreement Article 5(4), revised wording; the 2027-01-08 wording is
// not applied less favourably, see eula.txt's header).
// Shown on the frame-generation page at all times (Short + '자세히') and, before frame generation or upscaling is
// started from that page, in GameNoticeDialog until the user ticks '다시 보지 않기' and confirms. That choice is kept in
// game-notice.json in the data folder, on this PC only; nothing is sent.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SystemBoost.App.Services;

public static class GameNotice
{
    public const string FileName = "game-notice.json";

    public const string Title = "게임에서 쓰기 전에 꼭 읽어 주세요";

    public const string Game =
        "SystemBoost는 모든 게임, 안티치트와 완전히 호환된다고 보장하지 않아요. 쓰기 전에 그 게임의 이용약관과 운영정책을 직접 확인하세요. " +
        "게임사나 안티치트가 계정 정지, 이용 제한, 접속 차단 같은 조치를 할 수 있고, 판매자의 잘못 없이 게임사의 정책이나 정책 위반으로 생긴 조치는 " +
        "법이 허용하는 범위에서 판매자의 책임이 제한될 수 있어요. 판매자의 고의나 과실에 따른 책임과 청약철회 · 환불 같은 소비자의 권리는 그대로예요. " +
        "안티치트가 있는 게임과 경쟁 게임에서는 쓰지 않는 것을 권해요.";

    public const string Fact =
        "SystemBoost는 게임 파일이나 메모리를 건드리지 않고 화면 위에 따로 그려요. " +
        "그래도 게임사가 어떻게 판단할지는 보장할 수 없어요. 안티치트가 있는 게임에서는 시험하지 않았어요.";

    public const string Short =
        "쓰기 전에 게임의 이용약관과 운영정책을 확인하세요. 판매자의 잘못 없이 게임사가 계정을 정지하거나 이용을 제한하면 판매자의 책임이 제한될 수 있어요. 판매자의 잘못으로 생긴 손해는 책임지고, 환불 같은 소비자의 권리도 그대로예요.";

    public const string More = "자세히";

    // Text: the TextId of the notice the user confirmed. A file without it (written before the notice wording
    // changed) or with another TextId asks again once: '다시 보지 않기' holds only for the wording that was shown.
    private sealed record State(bool DontShowAgain, DateTimeOffset At, string? Text = null);

    /// Identifies the wording shown in the dialog (title, Game, Fact): the first 16 hex digits of its SHA-256.
    public static string TextId { get; } = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Title + "\n" + Game + "\n" + Fact)))[..16].ToLowerInvariant();

    /// True until '다시 보지 않기' was ticked and confirmed for the current wording. An unreadable file asks again.
    public static bool ShouldAsk(string path)
    {
        try
        {
            if (!File.Exists(path)) return true;
            var s = JsonSerializer.Deserialize<State>(File.ReadAllText(path));
            return s is not { DontShowAgain: true } || s.Text != TextId;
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
                File.WriteAllText(path, JsonSerializer.Serialize(new State(true, DateTimeOffset.Now, TextId)));
            }
            catch { /* asked again next time */ }
        }
        return start;
    }
}
