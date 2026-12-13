// Protection mode with the user's consent (CompatConsent): what consent opens, what it never opens, and when a run
// that it opened stops. The list the app ships is checked too: its officially restricted games stay blocked.
using System;
using System.IO;
using System.Linq;
using SystemBoost.App.Services.GameCompat;
using static SystemBoost.GameCompat.Tests.T;

namespace SystemBoost.GameCompat.Tests;

internal static class ConsentTests
{
    private static readonly string[] Forbidden = { "안전", "정지되지 않", "탐지되지 않", "우회", "걱정 없", "반응하지 않아요", "문제없" };
    private static readonly EngineRequest Fg = new(true, false, false), Up = new(false, true, false),
                                          Capture = new(false, false, false), Dxgi = new(true, true, true);

    private static ConsentRecord Agree(CompatDetection d, CompatDb db) =>
        CompatConsent.Record(d, "0.9.2", db.Revision, new DateTime(2026, 12, 13, 10, 0, 0)) ?? throw new CheckFailed("no record for " + d.GameName);

    public static void Run()
    {
        var db = Fx.SmallDb();
        CompatDetection D(string exe, string[]? procs = null, string? dir = null, string[]? paths = null) =>
            CompatDetector.Detect(db, Fx.Exe(exe, dir), Fx.Snap(procs, paths: paths));

        // -------------------------------------------------------------------------------- the default stays blocked
        Test("consent: a protected game without consent stays blocked (no record, a record of another game)", () =>
        {
            var d = D("prot.exe");
            Check(!CompatConsent.Decide(Fg, d, db, null, null).Allowed, "no record");
            var other = Agree(D("notrec.exe"), db);
            var dec = CompatConsent.Decide(Fg, d, db, other, null);
            Check(!dec.Allowed && dec.Consent == null, "another game's consent opened it");
        });

        // -------------------------------------------------------------------------------- what consent opens
        void Opens(string name, CompatDetection d, CompatDb list)
        {
            Test("consent: opens " + name, () =>
            {
                Check(!CompatPolicy.DecideEngine(Fg, d, list.Revision).Allowed, "blocked without consent to begin with");
                var (can, why) = CompatConsent.CanAsk(Fg, d, list, null);
                Check(can, "the dialog is not offered: " + why);
                var c = Agree(d, list);
                foreach (var r in new[] { Fg, Up, Capture, Dxgi })
                {
                    var dec = CompatConsent.Decide(r, d, list, c, null);
                    Check(dec.Allowed && dec.Consent == c, $"{string.Join("+", r.Features())}: {dec.Reason}");
                    foreach (var bad in Forbidden) Check(!dec.Reason.Contains(bad), "reason promises: " + bad);
                }
            });
        }
        Opens("status 'policy unknown' with a listed anti-cheat (EAC)", D("prot.exe"), db);
        Opens("status 'under review' with a running anti-cheat (EAC, scope unknown)", D("review.exe", new[] { "EasyAntiCheat" }), db);
        Opens("status 'not recommended'", D("notrec.exe"), db);
        Opens("a resident kernel anti-cheat the list names for the game (Vanguard)", D("riot.exe", new[] { "vgc" }), db);
        Opens("an unlisted game with anti-cheat files in its folder", D("puzzle.exe", dir: @"D:\Indie\Puzzle", paths: new[] { @"D:\Indie\Puzzle\GameGuard" }), db);
        Opens("an unlisted game while another program's anti-cheat runs (BattlEye-like, unknown scope)", D("puzzle.exe", new[] { "GameMon.des" }, @"D:\Indie\Puzzle"), db);
        Opens("an anti-cheat the list does not know, by its own name", D("puzzle.exe", new[] { "FooAntiCheatService" }, @"D:\Indie\Puzzle"), db);

        // -------------------------------------------------------------------------------- what it never opens
        Test("consent: never for a game the list marks officially restricted (even with a record made for it)", () =>
        {
            var d = D("restr.exe", new[] { "EasyAntiCheat" });
            var (can, why) = CompatConsent.CanAsk(Fg, d, db, null);
            Check(!can && why.Contains("공식적으로 제한"), why);
            var forged = new ConsentRecord { Game = CompatConsent.GameKey(d)!, Name = d.GameName, AntiCheats = CompatConsent.Families(d).ToList() };
            foreach (var r in new[] { Fg, Up, Capture, Dxgi }) Check(!CompatConsent.Decide(r, d, db, forged, null).Allowed, "opened " + string.Join("+", r.Features()));
        });

        Test("consent: never for a feature the list restricts in that game (upscaling in 'Allowed Game')", () =>
        {
            var d = D("ok.exe");
            var forged = new ConsentRecord { Game = CompatConsent.GameKey(d)!, Name = d.GameName, AntiCheats = CompatConsent.Families(d).ToList() };
            Check(CompatConsent.Decide(Fg, d, db, forged, null).Allowed, "frame generation is officially allowed there anyway");
            Check(!CompatConsent.Decide(Up, d, db, forged, null).Allowed, "upscaling opened");
            Check(!CompatConsent.CanAsk(Up, d, db, null).can, "offered for upscaling");
        });

        Test("consent: never over an emergency block, a launcher, SystemBoost, an unknown window or an unread process list", () =>
        {
            var em = Fx.SmallWith("\"games\": [", "\"emergency\": [{ \"id\": \"e\", \"game\": \"prot\", \"feature\": \"*\", \"reason\": \"확인 중\", \"from\": \"2026-12-10\" }], \"games\": [").db!;
            var de = CompatDetector.Detect(em, Fx.Exe("prot.exe"), Fx.Snap());
            Check(!CompatConsent.CanAsk(Fg, de, em, null).can, "emergency: offered");
            Check(!CompatConsent.Decide(Fg, de, em, Agree(de, em), null).Allowed, "emergency: opened");
            Check(CompatConsent.GameKey(CompatDetector.Detect(db, Fx.Exe("steam.exe"), Fx.Snap(new[] { "EasyAntiCheat" }))) == null, "launcher has a key");
            Check(CompatConsent.GameKey(CompatDetector.Detect(db, new GameTarget("SystemBoost.exe", null, null, true), Fx.Snap())) == null, "self has a key");
            var unknown = CompatDetector.Detect(db, new GameTarget(null, null, null), Fx.Snap(new[] { "EasyAntiCheat" }));
            Check(CompatConsent.GameKey(unknown) == null && !CompatConsent.CanAsk(Fg, unknown, db, null).can, "an unidentified window");
            var unread = CompatDetector.Detect(db, Fx.Exe("prot.exe"), Fx.Snap(read: false));
            Check(CompatConsent.GameKey(unread) == null && !CompatConsent.CanAsk(Fg, unread, db, null).can, "an unread process list");
        });

        Test("consent: covers frame generation, upscaling and capture only (not the overlay, FPS measurement, per-game settings, overclocking)", () =>
        {
            foreach (var f in CompatText.All)
                Equal(f is CompatFeature.FrameGeneration or CompatFeature.Upscaling or CompatFeature.ScreenCapture, CompatConsent.Covers(f), f.ToString());
            Check(CompatConsent.WhyNot(CompatFeature.Overlay, D("prot.exe"), db) != null, "overlay");
        });

        // -------------------------------------------------------------------------------- the shipped list
        Test("consent: in the shipped list the five officially restricted games stay blocked, the other ten can be agreed to", () =>
        {
            var shipped = Fx.Shipped();
            var restricted = shipped.Games.Where(g => g.Status == CompatStatus.OfficiallyRestricted).Select(g => g.Id).OrderBy(x => x).ToList();
            Check(restricted.SequenceEqual(new[] { "maplestory", "once-human", "overwatch-2", "pubg", "wardogs" }), string.Join(",", restricted));
            int open = 0;
            foreach (var g in shipped.Games)
            {
                var d = CompatDetector.Detect(shipped, Fx.Exe(g.Exe[0]), Fx.Snap());
                Check(!CompatPolicy.DecideEngine(Fg, d, shipped.Revision).Allowed, g.Id + " is not blocked to begin with");
                var (can, why) = CompatConsent.CanAsk(Fg, d, shipped, null);
                var forged = new ConsentRecord { Game = CompatConsent.GameKey(d)!, Name = d.GameName, AntiCheats = CompatConsent.Families(d).ToList() };
                bool opened = CompatConsent.Decide(Fg, d, shipped, forged, null).Allowed;
                if (g.Status == CompatStatus.OfficiallyRestricted) Check(!can && !opened, g.Id + " opened by consent");
                else { Check(can && opened, g.Id + ": " + why); open++; }
            }
            Equal(10, open, "games consent can open");
        });

        Test("consent: kernel anti-cheats of the shipped list (EAC, BattlEye, Vanguard, Tarkov) are consentable", () =>
        {
            var shipped = Fx.Shipped();
            foreach (var (id, procs) in new[] { ("elden-ring", new[] { "EasyAntiCheat" }), ("escape-from-tarkov", new[] { "BEService" }),
                                                ("valorant", new[] { "vgc" }), ("fortnite", new[] { "EasyAntiCheat_EOS", "BEService" }) })
            {
                var g = shipped.Game(id) ?? throw new CheckFailed("not in the list: " + id);
                var d = CompatDetector.Detect(shipped, Fx.Exe(g.Exe[0]), Fx.Snap(procs));
                var dec = CompatConsent.Decide(Fg, d, shipped, Agree(d, shipped), null);
                Check(dec.Allowed && dec.Consent != null, id + ": " + dec.Reason);
            }
        });

        // -------------------------------------------------------------------------------- withdrawal, list changes, the switch
        Test("consent: withdrawn, the game is blocked again; given again, it opens", () => WithFile(path =>
        {
            var d = D("prot.exe");
            var key = CompatConsent.GameKey(d)!;
            Check(ConsentBook.Give(path, Agree(d, db)), "written");
            Check(CompatConsent.Decide(Fg, d, db, ConsentBook.Load(path).Find(key), null).Allowed, "given");
            Check(ConsentBook.Withdraw(path, key, DateTime.Now), "withdrawn");
            var book = ConsentBook.Load(path);
            Check(book.Find(key) == null && !CompatConsent.Decide(Fg, d, db, book.Find(key), null).Allowed, "still open after withdrawal");
            Check(book.History.Count == 2 && book.History[0].Contains("동의") && book.History[1].Contains("철회"), string.Join(" / ", book.History));
        }));

        Test("consent: the list later marking the game officially restricted blocks it again", () =>
        {
            var d = D("prot.exe");
            var c = Agree(d, db);
            Check(CompatConsent.Decide(Fg, d, db, c, null).Allowed, "given");
            int a = Fx.Small.IndexOf("\"id\": \"prot\"", StringComparison.Ordinal), b = Fx.Small.IndexOf("\"features\": {} }", a, StringComparison.Ordinal);
            var json = Fx.Small[..a] + Fx.Small[a..b].Replace("\"status\": \"unknown\"", "\"status\": \"restricted\"")
                           .Replace("\"sources\": []", "\"sources\": [{ \"url\": \"https://example.com/tos2\", \"checked\": \"2026-12-10\", \"official\": true, \"note\": \"\" }]") + Fx.Small[b..];
            var later = CompatDb.Parse(json.Replace("\"revision\": 7", "\"revision\": 8"), out var errors) ?? throw new CheckFailed(string.Join("; ", errors));
            var now = CompatDetector.Detect(later, Fx.Exe("prot.exe"), Fx.Snap());
            Check(!CompatConsent.Decide(Fg, now, later, c, null).Allowed, "opened after the list restricted it");
            Check(CompatConsent.RuntimeStop(Fg, now, later, c, null) is { } stop && stop.Contains("공식적으로 제한"), "a running one does not stop");
        });

        Test("consent: the remote switch off blocks every consented game, offers nothing, and stops a running one", () =>
        {
            var d = D("notrec.exe");
            var c = Agree(d, db);
            const string off = "시험용 스위치";
            var dec = CompatConsent.Decide(Fg, d, db, c, off);
            Check(!dec.Allowed && dec.Reason.Contains(off), dec.Reason);
            Check(!CompatConsent.CanAsk(Fg, d, db, off).can, "offered while off");
            Check(CompatConsent.RuntimeStop(Fg, d, db, c, off) != null, "kept running");
        });

        // -------------------------------------------------------------------------------- while it runs
        Test("consent: the same anti-cheat family appearing keeps a consented run, a different one stops it and asks again", () =>
        {
            var c = Agree(D("prot.exe"), db);   // covers EAC, the list's anti-cheat for the game
            Check(c.AntiCheats.SequenceEqual(new[] { "eac" }), string.Join(",", c.AntiCheats));
            Check(CompatConsent.RuntimeStop(Fg, D("prot.exe", new[] { "EasyAntiCheat" }), db, c, null) == null, "EAC running stopped it");
            var other = CompatConsent.RuntimeStop(Fg, D("prot.exe", new[] { "GameMon.des" }), db, c, null);
            Check(other != null && other.Contains("동의할 때 없던") && other.Contains("nProtect GameGuard") && other.Contains("다시 동의"), other ?? "kept running");
            var unknown = CompatConsent.RuntimeStop(Fg, D("prot.exe", new[] { "FooAntiCheatService" }), db, c, null);
            Check(unknown != null && unknown.Contains("동의할 때 없던"), unknown ?? "an unlisted anti-cheat kept it running");
            Check(CompatConsent.CanAsk(Fg, D("prot.exe", new[] { "GameMon.des" }), db, null).can, "asked again");
        });

        Test("consent: the record keeps the date, app version, list revision, anti-cheats and the wording shown", () =>
        {
            var c = Agree(D("prot.exe"), db);
            Check(c.Game == "list:prot" && c.At == "2026-12-13 10:00:00" && c.AppVersion == "0.9.2" && c.ListRevision == db.Revision, c.ToString());
            Check(c.Status == "unknown" && c.AntiCheatLabels.SequenceEqual(new[] { "Easy Anti-Cheat" }) && c.TextId == ConsentText.TextId, c.ToString());
            var u = Agree(D("puzzle.exe", dir: @"D:\Indie\Puzzle", paths: new[] { @"D:\Indie\Puzzle\GameGuard" }), db);
            Check(u.Game == @"path:d:\indie\puzzle\puzzle.exe" && u.Status == "", u.Game);
            Check(CompatConsent.GameKey(D("puzzle.exe", dir: @"E:\Other\Puzzle")) != u.Game, "two programs of the same name are one game");
        });

        Test("consent: the book holds one record per game, renews it, and an unreadable file holds none", () => WithFile(path =>
        {
            Check(ConsentBook.Give(path, Agree(D("prot.exe"), db)), "first");
            Check(ConsentBook.Give(path, Agree(D("prot.exe", new[] { "GameMon.des" }), db)), "again, with another anti-cheat");
            Check(ConsentBook.Give(path, Agree(D("notrec.exe"), db)), "another game");
            var book = ConsentBook.Load(path);
            Equal(2, book.Games.Count, "records");
            Check(book.Find("list:prot")!.AntiCheats.SequenceEqual(new[] { "eac", "gameguard" }), "renewed");
            File.WriteAllText(path, "{ not json");
            Check(ConsentBook.Load(path).Games.Count == 0, "garbage holds consent");
            File.WriteAllText(path, "{\"Format\": 9, \"Games\": [{\"Game\": \"list:prot\"}]}");
            Check(ConsentBook.Load(path).Find("list:prot") == null, "an unknown format holds consent");
        }));

        Test("consent: the wording says what can happen and promises nothing", () =>
        {
            var d = D("prot.exe");
            var all = string.Join("\n", ConsentText.Lines(d)) + ConsentText.Title + ConsentText.Agreement + ConsentText.Marker;
            foreach (var bad in Forbidden) Check(!all.Contains(bad), "promises: " + bad);
            foreach (var must in new[] { "안티치트", "확인되지 않았어요", "경고", "이용 정지", "영구 정지", "메모리와 파일을 건드리지 않고", "약속할 수 없어요",
                                         "제5조", "사용자의 책임", "환불 규정은 바뀌지 않아요", "철회" })
                Check(all.Contains(must), "missing: " + must);
            Equal("위 내용을 이해했고, 이 게임에서 제 책임으로 사용할게요", ConsentText.Agreement, "checkbox");
            Check(ConsentText.WaitSeconds >= 5, "wait");
            Check(ConsentText.About(D("notrec.exe")).Contains("사용 비권장"), "not recommended said");
        });
    }

    private static void WithFile(Action<string> body)
    {
        var dir = Path.Combine(Path.GetTempPath(), "sb-consent-test-" + Guid.NewGuid().ToString("N"));
        try { body(Path.Combine(dir, CompatConsent.FileName)); }
        finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
    }
}
