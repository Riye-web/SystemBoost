// Protection mode with the user's consent (CompatConsent): what consent opens, what it never opens, and when a run
// that it opened stops. Officially restricted games, features and anti-cheats open only with the separate, stronger
// consent (ConsentRecord.Restricted); a plain one never opens them. The list the app ships is checked too.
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

    private static ConsentRecord Agree(CompatDetection d, CompatDb db, bool restricted = false) =>
        CompatConsent.Record(d, "0.9.2", db.Revision, new DateTime(2026, 12, 13, 10, 0, 0), restricted) ?? throw new CheckFailed("no record for " + d.GameName);
    private static ConsentRecord Forged(CompatDetection d, bool restricted = false) =>
        new() { Game = CompatConsent.GameKey(d)!, Name = d.GameName, AntiCheats = CompatConsent.Families(d).ToList(), Restricted = restricted };
    private static readonly CompatFeature[] Others = { CompatFeature.Overlay, CompatFeature.FpsMeasurement, CompatFeature.PerGameSettings, CompatFeature.Overclock };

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
        Test("consent: a game the list marks officially restricted opens only with the separate consent, never with a plain one", () =>
        {
            var d = D("restr.exe", new[] { "EasyAntiCheat" });
            var (can, why) = CompatConsent.CanAsk(Fg, d, db, null);
            Check(can, "the dialog is not offered: " + why);
            Check(CompatConsent.Official(d, db).SequenceEqual(new[] { "게임사" }), string.Join(",", CompatConsent.Official(d, db)));
            foreach (var r in new[] { Fg, Up, Capture, Dxgi })
            {
                var plain = CompatConsent.Decide(r, d, db, Forged(d), null);
                Check(!plain.Allowed && plain.Reason.Contains("공식 제한 게임용 동의"), "plain opened " + string.Join("+", r.Features()) + ": " + plain.Reason);
                var strong = CompatConsent.Decide(r, d, db, Agree(d, db, restricted: true), null);
                Check(strong.Allowed && strong.Consent?.Restricted == true, "strong: " + strong.Reason);
                Check(strong.Reason.Contains("약관") && strong.Reason.Contains("허용한다는 뜻이 아니에요"), strong.Reason);
                foreach (var bad in Forbidden) Check(!strong.Reason.Contains(bad), "reason promises: " + bad);
            }
            foreach (var f in Others)
            {
                Check(!CompatConsent.DecideFeature(f, d, db, Forged(d), null).Allowed, "plain opened " + f);
                Check(CompatConsent.DecideFeature(f, d, db, Forged(d, true), null).Allowed, "strong did not open " + f);
            }
        });

        Test("consent: a feature the list restricts in that game (upscaling in 'Allowed Game') needs the separate consent", () =>
        {
            var d = D("ok.exe");
            Check(CompatConsent.Decide(Fg, d, db, Forged(d), null).Allowed, "frame generation is officially allowed there anyway");
            Check(!CompatConsent.Decide(Up, d, db, Forged(d), null).Allowed, "upscaling opened by a plain consent");
            Check(CompatConsent.CanAsk(Up, d, db, null).can && CompatConsent.Official(d, db).Count > 0, "not offered as the separate consent");
            Check(CompatConsent.Decide(Up, d, db, Forged(d, true), null).Allowed, "the separate consent did not open upscaling");
        });

        Test("consent: an anti-cheat whose operator officially restricts such programs needs the separate consent", () =>
        {
            var (rdb, errors) = Fx.SmallWith("\"files\": [\"GameGuard\"], \"status\": \"unknown\", \"sources\": []",
                "\"files\": [\"GameGuard\"], \"status\": \"restricted\", \"sources\": [{ \"url\": \"https://example.com/gg\", \"checked\": \"2026-12-10\", \"official\": true, \"note\": \"\" }]");
            Check(rdb != null, string.Join("; ", errors));
            var d = CompatDetector.Detect(rdb!, Fx.Exe("puzzle.exe", @"D:\Indie\Puzzle"), Fx.Snap(paths: new[] { @"D:\Indie\Puzzle\GameGuard" }));
            Check(CompatConsent.Official(d, rdb!).SequenceEqual(new[] { "nProtect GameGuard 운영사" }), string.Join(",", CompatConsent.Official(d, rdb!)));
            Check(CompatConsent.CanAsk(Fg, d, rdb!, null).can, "not offered");
            Check(!CompatConsent.Decide(Fg, d, rdb!, Forged(d), null).Allowed, "plain opened it");
            Check(CompatConsent.Decide(Fg, d, rdb!, Forged(d, true), null).Allowed, "strong did not open it");
            Check(ConsentText.StrongAbout(d, CompatConsent.Official(d, rdb!)).Contains("nProtect GameGuard 운영사가"), ConsentText.StrongAbout(d, CompatConsent.Official(d, rdb!)));
        });

        Test("consent: never over an emergency block, a launcher, SystemBoost, an unknown window or an unread process list", () =>
        {
            var em = Fx.SmallWith("\"games\": [", "\"emergency\": [{ \"id\": \"e\", \"game\": \"prot\", \"feature\": \"*\", \"reason\": \"확인 중\", \"from\": \"2026-12-10\" }], \"games\": [").db!;
            var de = CompatDetector.Detect(em, Fx.Exe("prot.exe"), Fx.Snap());
            Check(!CompatConsent.CanAsk(Fg, de, em, null).can, "emergency: offered");
            Check(!CompatConsent.Decide(Fg, de, em, Agree(de, em), null).Allowed, "emergency: opened");
            Check(!CompatConsent.Decide(Fg, de, em, Forged(de, true), null).Allowed, "emergency: opened by the separate consent");
            foreach (var f in Others) Check(!CompatConsent.DecideFeature(f, de, em, Forged(de, true), null).Allowed, "emergency: opened " + f);
            Check(CompatConsent.GameKey(CompatDetector.Detect(db, Fx.Exe("steam.exe"), Fx.Snap(new[] { "EasyAntiCheat" }))) == null, "launcher has a key");
            Check(CompatConsent.GameKey(CompatDetector.Detect(db, new GameTarget("SystemBoost.exe", null, null, true), Fx.Snap())) == null, "self has a key");
            var unknown = CompatDetector.Detect(db, new GameTarget(null, null, null), Fx.Snap(new[] { "EasyAntiCheat" }));
            Check(CompatConsent.GameKey(unknown) == null && !CompatConsent.CanAsk(Fg, unknown, db, null).can, "an unidentified window");
            var unread = CompatDetector.Detect(db, Fx.Exe("prot.exe"), Fx.Snap(read: false));
            Check(CompatConsent.GameKey(unread) == null && !CompatConsent.CanAsk(Fg, unread, db, null).can, "an unread process list");
        });

        Test("consent: covers frame generation, upscaling, capture, the FPS window, FPS measurement, per-game settings and overclocking", () =>
        {
            var covered = new[] { CompatFeature.FrameGeneration, CompatFeature.Upscaling, CompatFeature.ScreenCapture, CompatFeature.Overlay,
                                  CompatFeature.FpsMeasurement, CompatFeature.PerGameSettings, CompatFeature.Overclock };
            foreach (var f in CompatText.All) Equal(covered.Contains(f), CompatConsent.Covers(f), f.ToString());
            Check(CompatConsent.WhyNot(CompatFeature.CpuMonitoring, D("prot.exe"), db) != null, "monitoring");
            var d = D("prot.exe");
            var c = Agree(d, db);
            foreach (var f in Others)
            {
                Check(!CompatPolicy.Decide(f, d, db.Revision).Allowed, f + " is not blocked to begin with");
                Check(CompatConsent.WhyNot(f, d, db) == null, "not consentable: " + f);
                var dec = CompatConsent.DecideFeature(f, d, db, c, null);
                Check(dec.Allowed && dec.Consent == c, f + ": " + dec.Reason);
                Check(!CompatConsent.DecideFeature(f, d, db, c, "꺼짐").Allowed, "switch off: " + f);
                Check(!CompatConsent.DecideFeature(f, d, db, null, null).Allowed, "no record: " + f);
            }
        });

        Test("consent: the whole-PC rule (overclocking, FPS measurement) lets a consented running game through, nothing else", () =>
        {
            var snap = Fx.Snap(new[] { "prot", "EasyAntiCheat" });
            var prot = CompatDetector.Detect(db, Fx.Exe("prot.exe"), snap);
            var c = Agree(prot, db);
            ConsentRecord? Of(CompatDetection x) => CompatConsent.GameKey(x) == c.Game ? c : null;
            foreach (var f in new[] { CompatFeature.Overclock, CompatFeature.FpsMeasurement, CompatFeature.PerGameSettings })
            {
                Check(CompatPcWide.Block(f, db, snap) != null, "not blocked without consent: " + f);
                Check(CompatPcWide.Block(f, db, snap, null, Of, null) == null, "consent did not open " + f + ": " + CompatPcWide.Block(f, db, snap, null, Of, null));
                Check(CompatPcWide.Block(f, db, snap, null, Of, "꺼짐") != null, "switch off: " + f);
                Check(CompatPcWide.Block(f, db, Fx.Snap(new[] { "prot", "EasyAntiCheat", "GameMon.des" }), null, Of, null) != null, "another anti-cheat: " + f);
                Check(CompatPcWide.Block(f, db, Fx.Snap(new[] { "prot", "EasyAntiCheat", "riot", "vgc" }), null, Of, null) != null, "another protected game: " + f);
                Check(CompatPcWide.Block(f, db, Fx.Snap(new[] { "prot", "EasyAntiCheat" }, read: false), null, Of, null) != null, "unread list: " + f);
            }
            var em = Fx.SmallWith("\"games\": [", "\"emergency\": [{ \"id\": \"e\", \"game\": \"*\", \"feature\": \"*\", \"reason\": \"확인 중\", \"from\": \"2026-12-10\" }], \"games\": [").db!;
            Check(CompatPcWide.Block(CompatFeature.Overclock, em, snap, null, x => Forged(x, true), null)?.Contains("긴급 차단") == true, "emergency opened by consent");
        });

        // -------------------------------------------------------------------------------- the shipped list
        Test("consent: in the shipped list every game can be agreed to; the five officially restricted ones only with the separate consent", () =>
        {
            var shipped = Fx.Shipped();
            var restricted = shipped.Games.Where(g => g.Status == CompatStatus.OfficiallyRestricted).Select(g => g.Id).OrderBy(x => x).ToList();
            Check(restricted.SequenceEqual(new[] { "maplestory", "once-human", "overwatch-2", "pubg", "wardogs" }), string.Join(",", restricted));
            int open = 0, strongOnly = 0;
            foreach (var g in shipped.Games)
            {
                var d = CompatDetector.Detect(shipped, Fx.Exe(g.Exe[0]), Fx.Snap());
                Check(!CompatPolicy.DecideEngine(Fg, d, shipped.Revision).Allowed, g.Id + " is not blocked to begin with");
                var (can, why) = CompatConsent.CanAsk(Fg, d, shipped, null);
                Check(can, g.Id + ": " + why);
                bool plain = CompatConsent.Decide(Fg, d, shipped, Forged(d), null).Allowed;
                bool strong = CompatConsent.Decide(Fg, d, shipped, Forged(d, true), null).Allowed;
                Check(strong, g.Id + " not opened by the separate consent");
                bool official = CompatConsent.Official(d, shipped).Count > 0;
                if (g.Status == CompatStatus.OfficiallyRestricted) { Check(official && !plain, g.Id + " opened by a plain consent"); strongOnly++; }
                else if (!official) { Check(plain, g.Id + " not opened by a plain consent"); open++; }
            }
            Equal(5, strongOnly, "games only the separate consent opens");
            Equal(10, open, "games a plain consent opens");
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
            Check(CompatConsent.RuntimeStop(Fg, now, later, c, null) is { } stop && stop.Contains("공식적으로 제한") && stop.Contains("공식 제한 게임용 동의"), "a running one does not stop");
            Check(CompatConsent.CanAsk(Fg, now, later, null).can && CompatConsent.Official(now, later).Count > 0, "the separate consent is not asked");
            var again = Agree(now, later, restricted: true);
            Check(CompatConsent.Decide(Fg, now, later, again, null).Allowed && CompatConsent.RuntimeStop(Fg, now, later, again, null) == null, "the separate consent did not open it");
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
            Check(c.Status == "unknown" && c.AntiCheatLabels.SequenceEqual(new[] { "Easy Anti-Cheat" }) && c.TextId == ConsentText.TextId && !c.Restricted, c.ToString());
            var s = Agree(D("restr.exe"), db, restricted: true);
            Check(s.Restricted && s.TextId == ConsentText.StrongTextId && s.TextId != ConsentText.TextId && s.Summary.Contains("공식 제한 게임 동의"), s.ToString());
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
            Check(ConsentText.Limits.Contains("공식 제한 게임용 동의를 따로 다시 물어요") && !ConsentText.Limits.Contains("동의와 상관없이 다시 막아요"), ConsentText.Limits);
            foreach (var must in new[] { "FPS 표시 창", "FPS 측정", "게임별 설정", "오버클럭", "되돌려요" }) Check(ConsentText.Features.Contains(must), "features miss: " + must);
            Check(ConsentText.About(D("notrec.exe")).Contains("사용 비권장"), "not recommended said");

            var r = D("restr.exe");
            var strong = string.Join("\n", ConsentText.StrongLines(r, CompatConsent.Official(r, db))) + ConsentText.StrongTitle + ConsentText.StrongAcknowledge +
                         ConsentText.StrongMarker + ConsentText.StrongAgreeButton;
            foreach (var bad in Forbidden.Append("안티치트에 안전").Append("정지되지 않는다")) Check(!strong.Contains(bad), "strong promises: " + bad);
            foreach (var must in new[] { "공식적으로 제한", "이용 약관", "어기는 일", "경고, 이용 정지, 영구 정지", "가능성이", "높아요", "허용한다는 뜻이 아니에요",
                                         "권하지 않아요", "제5조", "환불 규정은 바뀌지 않아요", "철회", "Restricted Game" })
                Check(strong.Contains(must), "strong misses: " + must);
            Check(ConsentText.StrongWaitSeconds >= 10 && ConsentText.StrongWaitSeconds > ConsentText.WaitSeconds, "strong wait");
            Equal("공식 제한 게임 · 동의하고 사용 중", ConsentText.StrongMarker, "strong marker");
            Equal(ConsentText.StrongMarker, ConsentText.MarkerFor(Forged(r, true)), "marker for a strong record");
            Equal(ConsentText.Marker, ConsentText.MarkerFor(Forged(D("prot.exe"))), "marker for a plain record");
        });
    }

    private static void WithFile(Action<string> body)
    {
        var dir = Path.Combine(Path.GetTempPath(), "sb-consent-test-" + Guid.NewGuid().ToString("N"));
        try { body(Path.Combine(dir, CompatConsent.FileName)); }
        finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
    }
}
