// Protection mode with the user's consent: frame generation, upscaling and the screen capture may run on a protected
// game the user explicitly agreed to use them in, at the user's own risk. The engine stays what it is (a separate
// process: screen capture of the game's window and its own output window); nothing here touches a game, an anti-cheat
// or its memory. Consent only lifts SystemBoost's own block, and only where these rules say it can:
//
//   never        an emergency block of the list, an official restriction (the game's, the feature's, or that of an
//                anti-cheat tied to the game), a launcher, SystemBoost itself, a window whose program is unknown, an
//                unread process list, the overlay, FPS measurement, per-game settings and overclocking
//   can          a protected game (an anti-cheat tied to it: listed or found) whose status is 'under review', 'policy
//                unknown' or 'not recommended', or that the list does not have; a game the list marks 'not recommended'
//   per game     one record per game (GameKey: the list's id, else the program's full path, else its name), given
//                one at a time from a dialog with a box to tick and a wait; never for all games
//   per family   the anti-cheats tied to the game when the user agreed (Families). Another one appearing later is not
//                covered: the run stops and the user is asked again
//   off          the remote switch 'protected.consent' (RemoteSwitches) turns the whole feature off: every record is
//                then as if there were none, and a running consented run stops at the next watch
//
// CompatPolicy itself is unchanged and still takes no switch or answer: CompatConsent asks it first and only ever turns
// a block it allows into a run "by consent" (CompatDecision.Consent), which the page shows and the measurement records.
// Decisions are never stored: a changed list (a game now officially restricted) applies at the next start or watch.
//
// The records live in protected-consent.json in the data folder, on this PC only; nothing is sent. ConsentBook below
// reads and writes it; an unreadable file holds no consent.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SystemBoost.App.Services.GameCompat;

/// One game the user agreed to use frame generation, upscaling and capture in. Game: CompatConsent.GameKey.
/// AntiCheats: the anti-cheat families the consent covers (CompatConsent.Families). At: local time, yyyy-MM-dd HH:mm:ss.
/// Status: the list's status code for the game then ("" for a game the list does not have). TextId: the wording shown.
public sealed record ConsentRecord
{
    public string Game { get; init; } = "";
    public string Name { get; init; } = "";
    public List<string> AntiCheats { get; init; } = new();
    public List<string> AntiCheatLabels { get; init; } = new();
    public string Status { get; init; } = "";
    public string At { get; init; } = "";
    public string AppVersion { get; init; } = "";
    public int ListRevision { get; init; }
    public string TextId { get; init; } = "";

    public string Summary => $"{At[..Math.Min(10, At.Length)]} 동의 · 앱 {AppVersion} · 목록 {ListRevision}판";
}

/// What the dialog says. Plain and factual: no promise about the anti-cheat or the account.
public static class ConsentText
{
    public const string Title = "보호 게임에서 내 책임으로 사용하기";
    public const string Agreement = "위 내용을 이해했고, 이 게임에서 제 책임으로 사용할게요";
    public const string AgreeButton = "동의하고 사용하기";
    public const int WaitSeconds = 5;
    public const string Marker = "보호 게임 · 동의하고 사용 중";

    public const string Account =
        "이 게임에서 쓰면 게임사나 안티치트가 게임 계정에 경고, 이용 정지, 영구 정지 같은 조치를 할 수 있어요.";
    public const string HowItWorks =
        "SystemBoost는 게임의 메모리와 파일을 건드리지 않고, 게임 창을 화면 캡처로 받아 따로 띄운 창에 보여 줘요. " +
        "그래도 게임의 안티치트가 반응하지 않는다고 약속할 수 없어요. 안티치트가 있는 게임에서는 시험하지 않았어요.";
    public const string Responsibility =
        "이 게임에서 쓸지는 사용자가 정하고, 그 결과는 사용권 계약 제5조(게임과 안티치트)에 따라 사용자의 책임이에요. " +
        "판매자의 잘못으로 생긴 손해에 대한 판매자의 책임은 그대로예요.";
    public const string Refund =
        "환불 규정은 바뀌지 않아요. 동의했거나 게임 계정에 조치가 있었다는 이유로 환불 기준이 달라지지 않아요.";
    public const string Scope =
        "동의는 이 게임에만 적용돼요. 동의한 날짜, 앱 버전, 호환성 목록 판과 함께 이 PC에만 저장되고 어디에도 보내지 않아요. " +
        "'프레임 생성' 화면이나 '호환성 검사' 화면에서 언제든 철회할 수 있어요.";
    public const string Limits =
        "게임사가 이런 프로그램을 공식적으로 제한한다고 목록이 바뀌면 동의와 상관없이 다시 막아요. " +
        "실행 중에 동의할 때 없던 다른 안티치트가 나타나면 바로 멈추고 다시 물어요. 판매자가 이 기능을 원격으로 끌 수도 있어요.";

    /// The first line: what is known about this game.
    public static string About(CompatDetection d)
    {
        var acs = CompatConsent.Labels(d);
        string ac = acs.Count > 0 ? $"안티치트({string.Join(", ", acs)})를 쓰는 게임이에요" : "안티치트가 있는 게임으로 보여요";
        string state = d.Entry is { } e
            ? e.Status == CompatStatus.NotRecommended
                ? " 호환성 목록에서 '사용 비권장'으로 정해 둔 게임이에요."
                : $" 호환성 목록의 상태는 '{CompatText.Korean(e.Status)}'이에요."
            : " 호환성 목록에 없는 게임이에요.";
        return $"{d.GameName}은(는) {ac}.{state} 게임사가 화면 캡처나 게임 위에 띄우는 창 같은 프로그램을 허용하는지 확인되지 않았어요.";
    }

    public static IReadOnlyList<string> Lines(CompatDetection d) => new[] { About(d), Account, HowItWorks, Responsibility, Refund, Scope, Limits };

    /// Identifies the fixed wording (everything but the game's own line): the first 16 hex digits of its SHA-256.
    public static string TextId { get; } = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Join("\n", Title, Account, HowItWorks, Responsibility, Refund, Scope, Limits, Agreement))))[..16].ToLowerInvariant();
}

public static class CompatConsent
{
    public const string FileName = "protected-consent.json";

    /// The features consent can open: those of the engine run (CompatFeatures: TouchesGameWindow but the overlay).
    public static bool Covers(CompatFeature f) =>
        f is CompatFeature.FrameGeneration or CompatFeature.Upscaling or CompatFeature.ScreenCapture;

    /// Who the game is for a consent: the list's entry, else the program's full path, else its name. Null when the
    /// window is no game that can be told apart (SystemBoost, a launcher, a program not known, an unread list).
    public static string? GameKey(CompatDetection d)
    {
        if (d.Kind != CompatIdentity.Game || !d.Identified || !d.ListRead) return null;
        if (d.Entry is { } e) return "list:" + e.Id;
        if (d.Target.ExePath is { Length: > 0 } path) return "path:" + path.Replace('/', '\\').ToLowerInvariant();
        if (d.Target.ExeName is { Length: > 0 } exe) return "exe:" + exe.ToLowerInvariant();
        return null;
    }

    /// The anti-cheat families tied to the game now: the list's id, or for one the list does not name, its own name.
    public static IReadOnlyList<string> Families(CompatDetection d) =>
        d.Hits.Where(h => h.Linked).Select(Family).Distinct(StringComparer.OrdinalIgnoreCase)
              .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();

    public static string Family(AntiCheatHit h) =>
        h.AntiCheatId == UnknownAntiCheat.Id ? UnknownAntiCheat.Id + ":" + h.Name.ToLowerInvariant() : h.AntiCheatId;

    public static IReadOnlyList<string> Labels(CompatDetection d) =>
        d.Hits.Where(h => h.Linked).Select(h => h.Name).Distinct().ToList();

    /// Why consent cannot open feature f in this game, or null when it can (or the feature is not blocked at all).
    public static string? WhyNot(CompatFeature f, CompatDetection d, CompatDb db)
    {
        string what = CompatText.Korean(f);
        if (!Covers(f)) return $"{what}{CompatPolicy.Eul(what)} 동의로 켤 수 없어요.";
        if (d.Kind == CompatIdentity.Launcher) return $"{d.GameName}은(는) 런처 창이라 동의로 켤 수 없어요. 게임을 실행한 뒤 게임 창을 골라 주세요.";
        if (!d.ListRead) return "실행 중인 프로그램 목록을 읽지 못해서 동의로도 켜지 않아요.";
        if (GameKey(d) == null) return "어떤 게임인지 확인하지 못해서 동의로도 켜지 않아요.";
        if (d.Emergency.Any(e => e.Covers(f, d.Entry?.Id))) return $"긴급 차단이 걸린 {what}{CompatPolicy.Eul(what)} 동의로 켤 수 없어요.";
        if (Restricted(f, d, db) is { } r) return r;
        return null;
    }

    /// The game, the feature or an anti-cheat tied to it is officially restricted by its company: never by consent.
    private static string? Restricted(CompatFeature f, CompatDetection d, CompatDb db)
    {
        if (d.Entry is { } e && (e.Status == CompatStatus.OfficiallyRestricted || e.StatusFor(f) == CompatStatus.OfficiallyRestricted))
            return $"{d.GameName}: 게임사가 이런 프로그램을 공식적으로 제한하고 있어서 동의해도 켤 수 없어요.";
        foreach (var h in d.Hits.Where(h => h.Linked))
            if (db.AntiCheat(h.AntiCheatId) is { Status: CompatStatus.OfficiallyRestricted } ac)
                return $"{d.GameName}: {ac.Name}의 운영사가 이런 프로그램을 공식적으로 제한하고 있어서 동의해도 켤 수 없어요.";
        return null;
    }

    /// Whether the dialog may be offered for this run: protection mode blocks it, and consent could open every blocked
    /// feature of it. consentOff: the remote switch's reason when the feature is off (null: on).
    public static (bool can, string why) CanAsk(EngineRequest r, CompatDetection d, CompatDb db, string? consentOff)
    {
        if (consentOff != null) return (false, "보호 게임 동의 기능이 지금 꺼져 있어요. " + consentOff);
        bool blocked = false;
        foreach (var f in r.Features())
        {
            if (CompatPolicy.Decide(f, d, db.Revision).Allowed) continue;
            blocked = true;
            if (WhyNot(f, d, db) is { } why) return (false, why);
        }
        return blocked ? (true, "") : (false, "막혀 있지 않아서 동의가 필요 없어요.");
    }

    /// One engine run with the user's consent taken into account. consent: the record for this game (GameKey) or null.
    public static CompatDecision Decide(EngineRequest r, CompatDetection d, CompatDb db, ConsentRecord? consent, string? consentOff)
    {
        var plain = CompatPolicy.DecideEngine(r, d, db.Revision);
        if (plain.Allowed || consent == null || GameKey(d) is not { } key || !string.Equals(consent.Game, key, StringComparison.OrdinalIgnoreCase))
            return plain;
        if (consentOff != null)
            return plain with { Reason = $"보호 게임 동의 기능이 지금 꺼져 있어서 동의한 게임도 막았어요. {consentOff} {plain.Reason}" };
        foreach (var f in r.Features())
        {
            if (CompatPolicy.Decide(f, d, db.Revision).Allowed) continue;
            if (WhyNot(f, d, db) is { } why) return plain with { Reason = why + " " + plain.Reason };
        }
        var added = Families(d).Where(x => !consent.AntiCheats.Contains(x, StringComparer.OrdinalIgnoreCase)).ToList();
        if (added.Count > 0)
        {
            var names = d.Hits.Where(h => h.Linked && added.Contains(Family(h), StringComparer.OrdinalIgnoreCase)).Select(h => h.Name).Distinct();
            return plain with { Reason = $"{d.GameName}: 동의할 때 없던 안티치트({string.Join(", ", names)})가 감지됐어요. 이 게임에 다시 동의해야 켤 수 있어요." };
        }
        return plain with
        {
            Allowed = true, NeedsNotice = true,
            Reason = $"{d.GameName}: 보호 게임이에요. {consent.Summary}한 대로 사용자의 책임으로 켤 수 있어요. 게임사가 허용한다는 뜻은 아니에요.",
            Consent = consent,
        };
    }

    /// While a run goes on: null = keep running, else why it stops (an anti-cheat not covered appeared, the consent was
    /// withdrawn, the list changed, the switch went off).
    public static string? RuntimeStop(EngineRequest r, CompatDetection now, CompatDb db, ConsentRecord? consent, string? consentOff)
    {
        if (consent == null) return CompatPolicy.RuntimeStop(r, now, db.Revision);   // as without this feature
        var decision = Decide(r, now, db, consent, consentOff);
        if (decision.Allowed) return null;
        var evidence = string.Join(", ", now.Hits.Where(h => h.Linked).Select(h => $"{h.Name} ({h.Evidence})").Take(3));
        string run = string.Join(" · ", r.Features().Select(CompatText.Korean));
        return $"{run}{CompatPolicy.Eul(run)} 바로 멈췄어요. " + (evidence.Length > 0 ? $"감지된 안티치트: {evidence}. " : "") +
               decision.Reason + " 게임 위의 창을 없애고, 바꿨던 커서와 게임 프레임 제한은 원래대로 돌려요.";
    }

    /// A new record for this game as it is now. Null when consent cannot be given here (see WhyNot).
    public static ConsentRecord? Record(CompatDetection d, string appVersion, int listRevision, DateTime now)
    {
        if (GameKey(d) is not { } key) return null;
        return new ConsentRecord
        {
            Game = key, Name = d.GameName, AntiCheats = Families(d).ToList(), AntiCheatLabels = Labels(d).ToList(),
            Status = d.Entry is { } e ? CompatText.Code(e.Status) : "", At = now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
            AppVersion = appVersion, ListRevision = listRevision, TextId = ConsentText.TextId,
        };
    }
}

/// protected-consent.json: the records in force and a short history of consents and withdrawals (kept for the user).
public sealed class ConsentBook
{
    public int Format { get; set; } = 1;
    public List<ConsentRecord> Games { get; set; } = new();
    public List<string> History { get; set; } = new();

    public const int KeepHistory = 200;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// The book in a file; a missing or unreadable file holds no consent.
    public static ConsentBook Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new ConsentBook();
            var b = JsonSerializer.Deserialize<ConsentBook>(File.ReadAllText(path));
            if (b == null || b.Format != 1) return new ConsentBook();
            b.Games = (b.Games ?? new()).Where(g => g != null && g.Game.Length > 0).ToList();
            b.History ??= new();
            return b;
        }
        catch (Exception) { return new ConsentBook(); }
    }

    public ConsentRecord? Find(string? gameKey) =>
        gameKey == null ? null : Games.FirstOrDefault(g => string.Equals(g.Game, gameKey, StringComparison.OrdinalIgnoreCase));

    /// Adds (or renews) one game's record and writes the file. False when it could not be written: then nothing holds.
    public static bool Give(string path, ConsentRecord record)
    {
        var b = Load(path);
        b.Games.RemoveAll(g => string.Equals(g.Game, record.Game, StringComparison.OrdinalIgnoreCase));
        b.Games.Add(record);
        b.Note($"{record.At} 동의 · {record.Name} ({record.Game}) · 안티치트 {string.Join(", ", record.AntiCheatLabels.DefaultIfEmpty("-"))} · 앱 {record.AppVersion} · 목록 {record.ListRevision}판");
        return b.Save(path);
    }

    /// Takes one game's consent back and writes the file. False when the file could not be written.
    public static bool Withdraw(string path, string gameKey, DateTime now)
    {
        var b = Load(path);
        var gone = b.Games.Where(g => string.Equals(g.Game, gameKey, StringComparison.OrdinalIgnoreCase)).ToList();
        if (gone.Count == 0) return true;
        b.Games.RemoveAll(g => gone.Contains(g));
        b.Note($"{now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)} 철회 · {gone[0].Name} ({gameKey})");
        return b.Save(path);
    }

    private void Note(string line)
    {
        History.Add(line);
        if (History.Count > KeepHistory) History.RemoveRange(0, History.Count - KeepHistory);
    }

    private bool Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json), new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception) { return false; }
    }
}
