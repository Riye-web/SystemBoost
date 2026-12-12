// The list: the shipped file passes every check, and a broken list is refused.
using System.Linq;
using SystemBoost.App.Services.GameCompat;
using static SystemBoost.GameCompat.Tests.T;

namespace SystemBoost.GameCompat.Tests;

internal static class DbTests
{
    public static void Run()
    {
        Test("shipped list parses with no errors", () =>
        {
            var db = Fx.Shipped();
            Check(db.Revision >= 1, "revision");
            Equal("", db.LoadError, "load error");
            Check(db.Games.Count >= 12, "12 games or more");
        });

        Test("shipped list: the researched games and their statuses", () =>
        {
            var db = Fx.Shipped();
            CompatStatus S(string id) => db.Games.Single(g => g.Id == id).Status;
            Equal(CompatStatus.NotRecommended, S("league-of-legends"), "LoL");
            Equal(CompatStatus.NotRecommended, S("valorant"), "VALORANT");
            Equal(CompatStatus.OfficiallyRestricted, S("pubg"), "PUBG");
            Equal(CompatStatus.OfficiallyRestricted, S("maplestory"), "MapleStory");
            Equal(CompatStatus.PolicyUnknown, S("lost-ark"), "Lost Ark");
            Equal(CompatStatus.OfficiallyRestricted, S("overwatch-2"), "Overwatch 2");
            Equal(CompatStatus.PolicyUnknown, S("fortnite"), "Fortnite (its page could not be read)");
            Equal(CompatStatus.NotRecommended, S("apex-legends"), "Apex");
            Equal(CompatStatus.NotRecommended, S("counter-strike-2"), "CS2");
            Equal(CompatStatus.PolicyUnknown, S("dota-2"), "Dota 2");
            Equal(CompatStatus.NotRecommended, S("genshin-impact"), "Genshin");
            Equal(CompatStatus.PolicyUnknown, S("elden-ring"), "Elden Ring");
            Equal(CompatStatus.OfficiallyRestricted, S("wardogs"), "WARDOGS");
            Equal(CompatStatus.OfficiallyRestricted, S("once-human"), "Once Human");
        });

        // a status that names the game company rests on a page that was opened
        Test("shipped list: no status from a page that was not read, no address that leads nowhere", () =>
        {
            var db = Fx.Shipped();
            foreach (var g in db.Games)
            {
                if (g.Status is CompatStatus.OfficiallyRestricted or CompatStatus.OfficiallyAllowed)
                    Check(g.Sources.Any(s => s.Official && !s.Note.Contains("not fetched") && !s.Note.Contains("search results")), g.Id + ": no source that was read");
                Check(g.Sources.Count > 0 || g.Notes.Contains("확인하지 못했어요"), g.Id + ": no source and no word about it");
            }
            foreach (var s in db.Games.SelectMany(g => g.Sources).Concat(db.AntiCheats.SelectMany(a => a.Sources)))
                Check(!s.Url.EndsWith("/null"), s.Url);
            Check(db.Games.Single(g => g.Id == "lost-ark").Notes.Contains("글로벌판"), "Lost Ark names the edition");
        });

        Test("shipped list: frame generation, upscaling and capture are blocked in every listed game", () =>
        {
            var db = Fx.Shipped();
            foreach (var g in db.Games)
                foreach (var f in new[] { CompatFeature.FrameGeneration, CompatFeature.Upscaling, CompatFeature.ScreenCapture, CompatFeature.Overclock })
                    Check(!CompatPolicy.Decide(f, CompatDetector.Detect(db, Fx.Exe(g.Exe[0]), Fx.Snap()), db.Revision).Allowed, $"{g.Id} {f}");
        });

        Test("shipped list: nothing is officially allowed, every game is protected", () =>
        {
            var db = Fx.Shipped();
            foreach (var g in db.Games)
            {
                Check(g.Status != CompatStatus.OfficiallyAllowed, g.Id + " allowed");
                Check(g.Features.Values.All(v => v != CompatStatus.OfficiallyAllowed), g.Id + " feature allowed");
                Check(g.Protected, g.Id + " not protected");
                Check(g.AntiCheat.Count > 0, g.Id + " has no anti-cheat");
            }
        });

        Test("shipped list: every source is https with a checked date", () =>
        {
            var db = Fx.Shipped();
            foreach (var s in db.Games.SelectMany(g => g.Sources).Concat(db.AntiCheats.SelectMany(a => a.Sources)))
            {
                Check(s.Url.StartsWith("https://"), s.Url);
                Check(string.CompareOrdinal(s.Checked, db.Updated) <= 0, s.Url + " checked later than the list");
            }
        });

        Test("shipped list: no wording that promises safety", () =>
        {
            var json = Fx.ShippedJson;
            foreach (var bad in new[] { "안전", "정지되지 않", "밴 걱정", "탐지되지 않", "우회", "safe to use", "undetect", "bypass" })
                Check(!json.Contains(bad, System.StringComparison.OrdinalIgnoreCase), "contains " + bad);
        });

        Test("small list parses", () => Equal(7, Fx.SmallDb().Revision, "revision"));

        Test("refused: another format", () =>
        {
            var (db, errors) = Fx.SmallWith("\"format\": 1", "\"format\": 2");
            Check(db == null && Fx.HasError(errors, "format"), string.Join(";", errors));
        });

        Test("refused: unknown status", () =>
        {
            var (db, errors) = Fx.SmallWith("\"status\": \"reviewing\"", "\"status\": \"fine\"");
            Check(db == null && Fx.HasError(errors, "not a known status"), string.Join(";", errors));
        });

        Test("refused: allowed without an official source", () =>
        {
            var (db, errors) = Fx.SmallWith("\"official\": true, \"note\": \"allows overlays\"", "\"official\": false, \"note\": \"allows overlays\"");
            Check(db == null && Fx.HasError(errors, "official source"), string.Join(";", errors));
        });

        Test("refused: restricted without an official source", () =>
        {
            var (db, errors) = Fx.SmallWith("\"status\": \"notRecommended\"", "\"status\": \"restricted\"");
            Check(db == null && Fx.HasError(errors, "official source"), string.Join(";", errors));
        });

        Test("refused: exe that is not a file name", () =>
        {
            var (db, errors) = Fx.SmallWith("[\"review.exe\"]", "[\"C:\\\\Games\\\\review.exe\"]");
            Check(db == null && Fx.HasError(errors, "must be a file name"), string.Join(";", errors));
        });

        Test("refused: the same exe in two games", () =>
        {
            var (db, errors) = Fx.SmallWith("[\"review.exe\"]", "[\"prot.exe\"]");
            Check(db == null && Fx.HasError(errors, "more than one game"), string.Join(";", errors));
        });

        Test("refused: unknown anti-cheat id", () =>
        {
            var (db, errors) = Fx.SmallWith("\"antiCheat\": [\"eac\"]", "\"antiCheat\": [\"nope\"]");
            Check(db == null && Fx.HasError(errors, "unknown anti-cheat"), string.Join(";", errors));
        });

        Test("refused: anti-cheat listed but not protected", () =>
        {
            var (db, errors) = Fx.SmallWith("\"antiCheat\": [\"eac\"], \"protected\": true", "\"antiCheat\": [\"eac\"], \"protected\": false");
            Check(db == null && Fx.HasError(errors, "not protected"), string.Join(";", errors));
        });

        Test("refused: checked after the list's date", () =>
        {
            var (db, errors) = Fx.SmallWith("\"checked\": \"2026-12-09\"", "\"checked\": \"2027-01-01\"");
            Check(db == null && Fx.HasError(errors, "after updated"), string.Join(";", errors));
        });

        Test("refused: a source that is not https", () =>
        {
            var (db, errors) = Fx.SmallWith("https://example.com/tos", "http://example.com/tos");
            Check(db == null && Fx.HasError(errors, "https"), string.Join(";", errors));
        });

        Test("refused: a file marker with a folder in it", () =>
        {
            var (db, errors) = Fx.SmallWith("\"files\": [\"GameGuard\"]", "\"files\": [\"..\\\\GameGuard\"]");
            Check(db == null && Fx.HasError(errors, "plain name"), string.Join(";", errors));
        });

        Test("refused: unknown feature", () =>
        {
            var (db, errors) = Fx.SmallWith("\"upscaling\": \"restricted\"", "\"warp\": \"restricted\"");
            Check(db == null && Fx.HasError(errors, "unknown feature"), string.Join(";", errors));
        });

        Test("refused: not JSON; Load gives an empty list with the reason", () =>
        {
            Check(CompatDb.Parse("{ nope", out var errors) == null && errors.Count == 1, "parse");
            var db = CompatDb.Load("{ nope");
            Check(db.LoadError.Length > 0 && db.Games.Count == 0 && db.Revision == 0, "empty");
        });

        Test("a newer list replaces only with a higher revision and no errors", () =>
        {
            var cur = Fx.SmallDb();
            var (older, _) = Fx.SmallWith("\"revision\": 7", "\"revision\": 6");
            var (newer, _) = Fx.SmallWith("\"revision\": 7", "\"revision\": 8");
            Check(!CompatDb.IsNewer(older!, cur), "older");
            Check(!CompatDb.IsNewer(cur, cur), "same");
            Check(CompatDb.IsNewer(newer!, cur), "newer");
            Check(!CompatDb.IsNewer(CompatDb.Empty("x"), cur), "broken");
        });

        Test("feature rule falls back to the game's status", () =>
        {
            var ok = Fx.SmallDb().Games.Single(g => g.Id == "ok");
            Equal(CompatStatus.OfficiallyAllowed, ok.StatusFor(CompatFeature.FrameGeneration), "fg");
            Equal(CompatStatus.OfficiallyRestricted, ok.StatusFor(CompatFeature.Upscaling), "up");
            Equal(CompatStatus.PolicyUnknown, ok.StatusFor(CompatFeature.DxgiCapture), "dxgi");
        });

        Test("status codes and Korean names", () =>
        {
            foreach (CompatStatus s in System.Enum.GetValues(typeof(CompatStatus)))
            {
                Check(CompatText.TryParseStatus(CompatText.Code(s), out var back) && back == s, "round trip " + s);
            }
            Equal("공식 허용 확인", CompatText.Korean(CompatStatus.OfficiallyAllowed), "allowed");
            Equal("공식 제한 확인", CompatText.Korean(CompatStatus.OfficiallyRestricted), "restricted");
            Equal("호환성 검증 중", CompatText.Korean(CompatStatus.UnderReview), "reviewing");
            Equal("정책 미확인", CompatText.Korean(CompatStatus.PolicyUnknown), "unknown");
            Equal("사용 비권장", CompatText.Korean(CompatStatus.NotRecommended), "notRecommended");
        });
    }
}
