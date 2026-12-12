// Tests for the licence agreement's rules (Services/TermsRules.cs): Korean calendar days, the effective date, the text
// hash, the consent record in eula.json (old and new form) and what the app asks (Article 13), plus the repository's own
// terms.json, eula.txt, earlier texts and Eula.Version agreeing with each other.
// Run: dotnet run --project app/SystemBoost.Terms.Tests -c Release
// Prints each failure, then "N passed, M failed"; the exit code is 1 when anything failed.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using SystemBoost.App.Services;
using static SystemBoost.App.Services.TermsRules;

namespace SystemBoost.Terms.Tests;

internal static class Program
{
    private static int _passed, _failed;

    private static void Check(bool ok, string what)
    {
        if (ok) _passed++;
        else { _failed++; Console.WriteLine("FAIL " + what); }
    }

    private static void Same<T>(T expected, T actual, string what) =>
        Check(EqualityComparer<T>.Default.Equals(expected, actual), $"{what}: expected [{expected}], got [{actual}]");

    private static DateTimeOffset At(string iso) => DateTimeOffset.Parse(iso, System.Globalization.CultureInfo.InvariantCulture);

    public static int Main()
    {
        var groups = new (string Name, Action Run)[]
        {
            ("KST days", KstDays), ("effective date", Effective), ("hash", Hash), ("terms.json", ParseMetaTests),
            ("old records", OldRecords), ("accept", AcceptTests), ("decide", DecideTests), ("defer", DeferTests),
            ("repository", Repository),
        };
        foreach (var (name, run) in groups)
        {
            try { run(); }
            catch (Exception e) { Check(false, $"{name} threw {e.GetType().Name}: {e.Message}"); }
        }
        Console.WriteLine($"{_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------ dates
    private static void KstDays()
    {
        Same(new DateOnly(2026, 12, 10), TodayKst(At("2026-12-10T14:59:59Z")), "14:59:59 UTC is still the 10th in Korea");
        Same(new DateOnly(2026, 12, 11), TodayKst(At("2026-12-10T15:00:00Z")), "15:00 UTC is the 11th in Korea");
        Same(new DateOnly(2027, 1, 1), TodayKst(At("2026-12-31T15:00:00Z")), "new year in Korea first");
        Same(new DateOnly(2026, 12, 11), TodayKst(At("2026-12-10T10:30:00-05:00")), "any offset: 15:30 UTC");
        Same(new DateOnly(2026, 3, 9), TodayKst(At("2026-03-08T16:00:00-07:00")), "US DST change day makes no difference");
        Same(new DateOnly(2026, 10, 25), TodayKst(At("2026-10-25T00:59:00+01:00")), "EU DST change day makes no difference");
        Same(TimeSpan.FromHours(9), Kst, "KST is +09:00");
        Same(new DateOnly(2027, 1, 16), Day("2027-01-16"), "parse");
        Check(Throws(() => Day("2027-02-30")), "no 30 February");
        Check(Throws(() => Day("2027-1-6")), "only YYYY-MM-DD");
        Same("2027년 1월 16일", KoDate(new DateOnly(2027, 1, 16)), "Korean date");
    }

    private static bool Throws(Action a) { try { a(); return false; } catch (Exception) { return true; } }

    private static void Effective()
    {
        Same(new DateOnly(2027, 1, 16), EarliestEffective(new DateOnly(2026, 12, 10), 30, 7), "10 Dec + 37");
        Same(new DateOnly(2027, 1, 9), EarliestEffective(new DateOnly(2026, 12, 10), 30, 0), "30 days alone");
        Same(new DateOnly(2028, 3, 8), EarliestEffective(new DateOnly(2028, 1, 31), 30, 7), "leap year February has 29 days");
        Same(new DateOnly(2027, 3, 9), EarliestEffective(new DateOnly(2027, 1, 31), 30, 7), "common year February has 28 days");
        Same(new DateOnly(2027, 2, 6), EarliestEffective(new DateOnly(2026, 12, 31), 30, 7), "across the year");
        // a notice sent late in the evening in Korea counts on that Korean day, never on the UTC day before
        Same(new DateOnly(2027, 1, 17), EarliestEffective(TodayKst(At("2026-12-10T22:54:00+09:00").AddHours(2)), 30, 7), "after midnight KST");
    }

    private static void Hash()
    {
        Same("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", Sha256("abc"), "SHA-256 of abc");
        Same(Sha256("가\n나\n"), Sha256("가\r\n나\r\n"), "CRLF = LF");
        Same(Sha256("가\n나\n"), Sha256("﻿가\n나\n"), "BOM ignored");
        Same(Sha256("가\n나"), Sha256("가\r나"), "lone CR = LF");
        Check(Sha256("가\n나\n") != Sha256("가\n나"), "the last line end counts");
    }

    // ------------------------------------------------------------ terms.json
    private const string MetaJson = """
    { "schema": 1, "noticeDays": 30, "marginDays": 7, "current": "2026-12-15",
      "versions": [
        { "version": "2026-11-06", "initial": true, "noticeDate": "2026-11-06", "effectiveDate": "2026-11-06", "sha256": "1111111111111111111111111111111111111111111111111111111111111111" },
        { "version": "2026-11-20", "noticeDate": "2026-11-20", "effectiveDate": "2027-01-01", "sha256": "2222222222222222222222222222222222222222222222222222222222222222", "otherSha256": ["2222222222222222222222222222222222222222222222222222222222222223"] },
        { "version": "2026-12-05", "noticeDate": "2026-12-05", "effectiveDate": "2027-01-08", "sha256": "3333333333333333333333333333333333333333333333333333333333333333", "file": "terms/eula-2026-12-05.txt" },
        { "version": "2026-12-15", "noticeDate": "2026-12-15", "effectiveDate": "2027-01-21", "sha256": "4444444444444444444444444444444444444444444444444444444444444444", "file": "eula.txt", "summary": ["제5조 제4항: ..."] }
      ] }
    """;

    private static Meta M => ParseMeta(MetaJson);

    private static void ParseMetaTests()
    {
        var m = M;
        Same("2026-12-15", m.CurrentVersion.Id, "current");
        Same(4, m.Versions.Length, "versions");
        Same(2, m.Newer("2026-11-20").Count(), "newer than 2026-11-20");
        Same(4, m.Newer(null).Count(), "newer than nothing");
        Same(new DateOnly(2027, 1, 8), ConsentDeadline(m, "2026-11-20"), "earliest newer effective date");
        Same(new DateOnly(2027, 1, 21), ConsentDeadline(m, "2026-12-05"), "the newest one");
        Same<DateOnly?>(null, ConsentDeadline(m, "2026-12-15"), "nothing newer");
        Check(Throws(() => ParseMeta(MetaJson.Replace("\"schema\": 1", "\"schema\": 2"))), "unknown schema");
        Check(Throws(() => ParseMeta(MetaJson.Replace("\"current\": \"2026-12-15\"", "\"current\": \"2026-12-16\""))), "current must exist");
        Check(Throws(() => ParseMeta(MetaJson.Replace("2027-01-21", "2027-01-32"))), "dates must be days");
        Same("3333333333333333333333333333333333333333333333333333333333333333", KnownSha256(m, "2026-12-05"), "one text, one hash");
        Same<string?>(null, KnownSha256(m, "2026-11-20"), "two texts shipped under one version: no hash guessed");
        Same<string?>(null, KnownSha256(m, "2026-10-01"), "unknown version");
    }

    // ------------------------------------------------------------ eula.json
    private const string Old = """{"Version":"2026-12-05","AcceptedAt":"2026-12-06T10:00:00+09:00","AppVersion":"0.8.22"}""";

    private static void OldRecords()
    {
        var r = ReadRecord(Old)!;
        Same("2026-12-05", r.Version, "0.8.22 record: version");
        Same(At("2026-12-06T01:00:00Z"), r.AcceptedAt, "0.8.22 record: time");
        Same(TimeSpan.FromHours(9), r.AcceptedAt.Offset, "the offset is kept");
        Same("0.8.22", r.AppVersion, "0.8.22 record: app");
        Same<string?>(null, r.Sha256, "no hash in old records");
        Same(1, r.All.Count, "an old record is one agreement");
        Same<TermsRules.Record?>(null, ReadRecord(null), "missing");
        Same<TermsRules.Record?>(null, ReadRecord(""), "empty");
        Same<TermsRules.Record?>(null, ReadRecord("{not json"), "damaged");
        Same<TermsRules.Record?>(null, ReadRecord("""{"AcceptedAt":"2026-12-06T10:00:00+09:00"}"""), "no version");
        Same<TermsRules.Record?>(null, ReadRecord("[]"), "not an object");
    }

    private sealed record OldAppRecord(string Version, DateTimeOffset AcceptedAt, string AppVersion);

    private static void AcceptTests()
    {
        var m = M;
        var now = At("2026-12-20T21:30:00+09:00");
        var r = Accept(ReadRecord(Old), m, "0.8.23", new string('a', 64), now);
        Same("2026-12-15", r.Version, "the current version");
        Same(now, r.AcceptedAt, "when");
        Same("0.8.23", r.AppVersion, "app version");
        Same(new string('a', 64), r.Sha256, "hash of the text shown");
        Same(2, r.All.Count, "history keeps the earlier agreement");
        Same("2026-12-05", r.All[0].Version, "earlier first");
        Same("3333333333333333333333333333333333333333333333333333333333333333", r.All[0].Sha256, "the earlier agreement gets its known hash");
        Same<string?>(null, r.DeferredVersion, "agreeing clears a deferral");

        var json = WriteRecord(r);
        var back = ReadRecord(json)!;
        Same(r.Version, back.Version, "round trip: version");
        Same(r.AcceptedAt, back.AcceptedAt, "round trip: time with offset");
        Same(2, back.All.Count, "round trip: history");
        Same(r.All[1], back.All[1], "round trip: entry");
        Check(json.Contains("\"AcceptedAt\":\"2026-12-20T21:30:00+09:00\""), "written with its offset: " + json);
        // an older app (0.8.22) opening this file still finds its three fields
        var old = JsonSerializer.Deserialize<OldAppRecord>(json)!;
        Same("2026-12-15", old.Version, "older app reads the version");
        Same("0.8.23", old.AppVersion, "older app reads the app version");

        var first = Accept(null, m, "0.8.23", new string('b', 64), now);
        Same(1, first.All.Count, "first agreement");
        var again = Accept(ReadRecord("""{"Version":"2026-11-20","AcceptedAt":"2026-11-21T10:00:00+09:00","AppVersion":"0.8.19"}"""), m, "0.8.23", new string('c', 64), now);
        Same<string?>(null, again.All[0].Sha256, "2026-11-20 shipped two texts: the hash stays unknown");
    }

    private static void DecideTests()
    {
        var m = M;
        TermsRules.Record R(string v) => new(v, At("2026-11-21T10:00:00+09:00"), "0.8.x");
        Same(Ask.First, Decide(null, m, At("2026-12-20T12:00:00+09:00")).Ask, "no record: agree first");
        Same(Ask.None, Decide(R("2026-12-15"), m, At("2026-12-20T12:00:00+09:00")).Ask, "agreed to this version");

        var d = Decide(R("2026-12-05"), m, At("2026-12-20T12:00:00+09:00"));
        Same(Ask.Change, d.Ask, "a newer version not in force yet");
        Same<DateOnly?>(new DateOnly(2027, 1, 21), d.Deadline, "until its effective date");
        Same(1, d.Changes.Count, "one version changes");

        Same(Ask.Change, Decide(R("2026-12-05"), m, At("2027-01-20T14:59:59Z")).Ask, "the day before, 23:59:59 KST");
        Same(Ask.Required, Decide(R("2026-12-05"), m, At("2027-01-20T15:00:00Z")).Ask, "the effective day, 00:00 KST");
        Same(Ask.Required, Decide(R("2026-12-05"), m, At("2027-03-01T12:00:00+09:00")).Ask, "after it");

        var older = Decide(R("2026-11-20"), m, At("2026-12-20T12:00:00+09:00"));
        Same(Ask.Change, older.Ask, "two versions behind, none in force");
        Same<DateOnly?>(new DateOnly(2027, 1, 8), older.Deadline, "the earlier effective date decides");
        Same(2, older.Changes.Count, "both changes are shown");
        Same(Ask.Required, Decide(R("2026-11-20"), m, At("2027-01-08T00:00:00+09:00")).Ask, "2027-01-08 is in force");

        Same(Ask.Required, Decide(R("2026-11-06"), m, At("2027-01-08T00:00:00+09:00")).Ask, "initial version, later change in force");
        Same(Ask.Change, Decide(R("2026-11-06"), m, At("2026-12-20T00:00:00+09:00")).Ask, "initial version, no change in force yet");
        Same(Ask.Required, Decide(R("2026-10-01"), m, At("2026-12-20T12:00:00+09:00")).Ask, "a version this app does not know");
        Same(Ask.Required, Decide(R("2027-02-01"), m, At("2026-12-20T12:00:00+09:00")).Ask, "a newer app's version (downgrade)");
    }

    private static void DeferTests()
    {
        var m = M;
        var r = new TermsRules.Record("2026-12-05", At("2026-12-06T10:00:00+09:00"), "0.8.22");
        var at = At("2026-12-20T12:00:00+09:00");
        var d = Defer(r, m, at);
        Same("2026-12-15", d.DeferredVersion, "deferral names the version");
        Same("2026-12-05", d.Version, "the agreement itself does not change");
        Same(Ask.Later, Decide(d, m, at.AddDays(1)).Ask, "a day later: not asked");
        Same(Ask.Later, Decide(d, m, at.AddDays(RemindDays).AddSeconds(-1)).Ask, "just under 7 days");
        Same(Ask.Change, Decide(d, m, at.AddDays(RemindDays)).Ask, "7 days: asked again");
        Same(Ask.Change, Decide(d, m, At("2027-01-20T09:00:00+09:00")).Ask, "the last day before: asked again");
        Same(Ask.Required, Decide(d, m, At("2027-01-21T09:00:00+09:00")).Ask, "the effective day: required");
        Same(Ask.Change, Decide(d, m, at.AddHours(-1)).Ask, "clock set back: asked");
        var late = Defer(r, m, At("2027-01-19T09:00:00+09:00"));
        Same(Ask.Later, Decide(late, m, At("2027-01-19T20:00:00+09:00")).Ask, "deferred two days before: not asked that day");
        Same(Ask.Change, Decide(late, m, At("2027-01-20T09:00:00+09:00")).Ask, "the last day before the effective date: asked again");
        var forOlder = r with { DeferredVersion = "2026-12-10", DeferredAt = at };
        Same(Ask.Change, Decide(forOlder, m, at.AddDays(1)).Ask, "a deferral of another version does not count");
        var back = ReadRecord(WriteRecord(d))!;
        Same(d.DeferredAt, back.DeferredAt, "deferral round trip");
    }

    // ------------------------------------------------------------ the repository's own files
    private static string? Repo()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "app", "SystemBoost.App", "Assets", "terms.json"))) return dir.FullName;
        return null;
    }

    private static void Repository()
    {
        var root = Repo();
        Check(root is not null, "repository found from " + AppContext.BaseDirectory);
        if (root is null) return;
        var assets = Path.Combine(root, "app", "SystemBoost.App", "Assets");
        var m = ParseMeta(File.ReadAllText(Path.Combine(assets, "terms.json")));
        var eulaCs = File.ReadAllText(Path.Combine(root, "app", "SystemBoost.App", "Services", "Eula.cs"));
        var v = Regex.Match(eulaCs, "public const string Version = \"([^\"]+)\";").Groups[1].Value;
        Same(m.Current, v, "Eula.Version is terms.json's current version");
        var cur = m.CurrentVersion;
        Same("eula.txt", cur.File, "the current text is eula.txt");
        var eula = File.ReadAllText(Path.Combine(assets, "eula.txt"));
        Same(cur.Sha256, Sha256(eula), "eula.txt has the current version's hash");
        Check(Day(cur.EffectiveDate) >= EarliestEffective(Day(cur.NoticeDate), 30, 7), "current: effective >= notice + 30 + 7");
        var header = $"개정 시행일: {KoDate(Day(cur.EffectiveDate))} ({cur.Articles})";
        Check(eula.Replace("\r\n", "\n").Split('\n').Contains(header), "eula.txt names the effective date: " + header);
        string? prev = null;
        foreach (var x in m.Versions)
        {
            Check(prev is null || string.CompareOrdinal(x.Id, prev) > 0, x.Id + ": in order");
            Same(x.Id, x.NoticeDate, x.Id + ": the version is its notice date");
            Check(x.Id == "2026-11-06" || Day(x.EffectiveDate).DayNumber - Day(x.NoticeDate).DayNumber >= 30, x.Id + ": 30 days' notice");
            if (x.File is { } f && f != "eula.txt")
                Same(x.Sha256, Sha256(File.ReadAllText(Path.Combine(assets, f.Replace('/', Path.DirectorySeparatorChar)))), x.Id + ": " + f + " matches");
            prev = x.Id;
        }
        // the earlier version still binding until the current one is in force is kept in the app
        var before = m.Versions[^2];
        Check(before.File is not null, before.Id + ": its text ships with the app");
        // the csproj packs terms.json and the earlier texts
        var csproj = File.ReadAllText(Path.Combine(root, "app", "SystemBoost.App", "SystemBoost.App.csproj"));
        Check(csproj.Contains(@"<AvaloniaResource Include=""Assets\terms.json"" />") && csproj.Contains(@"<AvaloniaResource Include=""Assets\terms\*.txt"" />"), "csproj packs terms.json and terms/*.txt");
        // a user who agreed to the 0.8.22 version: asked about the change, may wait until its effective date
        var d = Decide(new TermsRules.Record(before.Id, At("2026-12-06T10:00:00+09:00"), "0.8.22"), m, At(cur.NoticeDate + "T12:00:00+09:00"));
        Same(Ask.Change, d.Ask, "0.8.22 users on the notice day");
        Same<DateOnly?>(Day(cur.EffectiveDate), d.Deadline, "0.8.22 users: until the new effective date");
    }
}
