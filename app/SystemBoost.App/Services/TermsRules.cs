// The licence agreement's rules without the app around them (no Avalonia, no files): the versions in
// Assets/terms.json, Korean calendar days, the text hash, the consent record in eula.json and what the app must ask.
// Eula.cs uses these; app/SystemBoost.Terms.Tests tests them. server/license-worker/terms_meta.mjs is the same logic for
// the server, the site and the release gate.
//
// Article 13: a change is announced 30 days before it is in force and agreed to again in the app. Until the effective
// date the earlier agreement binds, so someone who has not agreed yet may keep using the app ("나중에"); from that day
// the app asks and a "no" ends the use. Someone with no record at all (a new install) agrees before the first use.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SystemBoost.App.Services;

public static class TermsRules
{
    /// Korea has no daylight saving: KST is always +09:00.
    public static readonly TimeSpan Kst = TimeSpan.FromHours(9);

    /// After "나중에", the change is not shown again for this many days (전자상거래법 제21조의2 and its decree ask a
    /// "don't ask again" choice of at least 7 days for repeated requests), unless the effective date comes first.
    public const int RemindDays = 7;

    public static DateOnly TodayKst(DateTimeOffset now) => DateOnly.FromDateTime(now.ToOffset(Kst).DateTime);

    public static DateOnly Day(string ymd) =>
        DateOnly.ParseExact(ymd, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None);

    public static DateOnly EarliestEffective(DateOnly notice, int noticeDays, int marginDays) => notice.AddDays(noticeDays + marginDays);

    public static string KoDate(DateOnly d) => $"{d.Year}년 {d.Month}월 {d.Day}일";

    /// SHA-256 (hex) of the text as the gate hashes it: no BOM, CRLF and CR turned into LF, UTF-8.
    public static string Sha256(string text)
    {
        var t = text.TrimStart('﻿').Replace("\r\n", "\n").Replace('\r', '\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(t))).ToLowerInvariant();
    }

    // ------------------------------------------------------------ terms.json
    public sealed record Version(
        [property: JsonPropertyName("version")] string Id,
        [property: JsonPropertyName("noticeDate")] string NoticeDate,
        [property: JsonPropertyName("effectiveDate")] string EffectiveDate,
        [property: JsonPropertyName("sha256")] string? Sha256 = null,
        [property: JsonPropertyName("otherSha256")] string[]? OtherSha256 = null,
        [property: JsonPropertyName("file")] string? File = null,
        [property: JsonPropertyName("articles")] string? Articles = null,
        [property: JsonPropertyName("adverse")] bool Adverse = true,
        [property: JsonPropertyName("pending")] bool Pending = false,
        [property: JsonPropertyName("summary")] string[]? Summary = null);

    public sealed record Meta(
        [property: JsonPropertyName("schema")] int Schema,
        [property: JsonPropertyName("noticeDays")] int NoticeDays,
        [property: JsonPropertyName("marginDays")] int MarginDays,
        [property: JsonPropertyName("current")] string Current,
        [property: JsonPropertyName("versions")] Version[] Versions)
    {
        public Version CurrentVersion => Versions.Single(v => v.Id == Current);
        public Version? Find(string? id) => Versions.FirstOrDefault(v => v.Id == id);
        /// The versions after `accepted` (all of them for null), oldest first.
        public IEnumerable<Version> Newer(string? accepted) =>
            Versions.Where(v => accepted is null || string.CompareOrdinal(v.Id, accepted) > 0).OrderBy(v => v.Id, StringComparer.Ordinal);
    }

    public static Meta ParseMeta(string json)
    {
        var m = JsonSerializer.Deserialize<Meta>(json) ?? throw new FormatException("terms.json is empty");
        if (m.Schema != 1) throw new FormatException("terms.json: unknown schema " + m.Schema);
        if (m.Versions is not { Length: > 0 } || m.Find(m.Current) is null) throw new FormatException("terms.json: no current version");
        foreach (var v in m.Versions) { Day(v.NoticeDate); Day(v.EffectiveDate); }
        return m;
    }

    // ------------------------------------------------------------ eula.json
    /// One agreement: the version, when (with the PC's offset), in which app version, and the hash of the text shown.
    public sealed record Entry(string Version, DateTimeOffset AcceptedAt, string AppVersion, string? Sha256 = null);

    /// eula.json. Version / AcceptedAt / AppVersion stay at the top level, as apps before this one wrote and read them
    /// (an older app opened after this one still finds its fields); History keeps every agreement in order.
    /// DeferredVersion / DeferredAt: the last "나중에" for a change not in force yet.
    public sealed record Record(
        string Version, DateTimeOffset AcceptedAt, string AppVersion, string? Sha256 = null,
        List<Entry>? History = null, string? DeferredVersion = null, DateTimeOffset? DeferredAt = null)
    {
        public IReadOnlyList<Entry> All => History is { Count: > 0 } ? History : new List<Entry> { new(Version, AcceptedAt, AppVersion, Sha256) };
    }

    private static readonly JsonSerializerOptions Write = new() { WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// Reads every eula.json written so far: the one-line record of 0.8.6 to 0.8.22 and this one. Null when missing
    /// or unreadable (a damaged record counts as no agreement).
    public static Record? ReadRecord(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var r = JsonSerializer.Deserialize<Record>(json);
            if (r is null || string.IsNullOrEmpty(r.Version)) return null;
            return r;
        }
        catch (Exception) { return null; }
    }

    public static string WriteRecord(Record r) => JsonSerializer.Serialize(r, Write);

    /// The hash a version's text had, for records written before hashes were kept: only when the version shipped one text.
    public static string? KnownSha256(Meta meta, string version) =>
        meta.Find(version) is { Sha256: { Length: 64 } h, OtherSha256: null or { Length: 0 } } ? h : null;

    public static Record Accept(Record? old, Meta meta, string appVersion, string textSha256, DateTimeOffset now)
    {
        var history = new List<Entry>();
        if (old is not null)
            history.AddRange(old.All.Select(e => e.Sha256 is null && KnownSha256(meta, e.Version) is { } h ? e with { Sha256 = h } : e));
        var entry = new Entry(meta.Current, now, appVersion, textSha256);
        history.Add(entry);
        return new Record(entry.Version, entry.AcceptedAt, entry.AppVersion, entry.Sha256, history);
    }

    public static Record Defer(Record old, Meta meta, DateTimeOffset now) => old with { DeferredVersion = meta.Current, DeferredAt = now };

    // ------------------------------------------------------------ what to ask
    public enum Ask
    {
        None,       // agreed to the current version
        First,      // no agreement on this PC: agree before the first use, "no" quits
        Change,     // a newer version, not in force yet: show it, "나중에" keeps the earlier agreement
        Later,      // as Change, but "나중에" was chosen less than RemindDays ago: ask at a later start
        Required,   // a newer version is in force (or the record is unknown): agree or stop using
    }

    public sealed record Decision(Ask Ask, DateOnly? Deadline, IReadOnlyList<Version> Changes);

    /// The day re-consent is required for someone whose last agreement is `accepted`: the earliest effective date of
    /// the newer versions (terms_meta.mjs consentDeadline). Null when nothing is newer.
    public static DateOnly? ConsentDeadline(Meta meta, string? accepted)
    {
        var newer = meta.Newer(accepted).ToList();
        return newer.Count == 0 ? null : newer.Min(v => Day(v.EffectiveDate));
    }

    public static Decision Decide(Record? record, Meta meta, DateTimeOffset now)
    {
        if (record is null) return new Decision(Ask.First, null, Array.Empty<Version>());
        if (record.Version == meta.Current) return new Decision(Ask.None, null, Array.Empty<Version>());
        var changes = meta.Newer(record.Version).ToList();
        // A version this app does not know (newer than its own, or never released): ask as before 0.8.23.
        if (meta.Find(record.Version) is null || changes.Count == 0) return new Decision(Ask.Required, null, changes);
        var deadline = ConsentDeadline(meta, record.Version)!.Value;
        var today = TodayKst(now);
        if (today >= deadline) return new Decision(Ask.Required, deadline, changes);
        if (record.DeferredVersion == meta.Current && record.DeferredAt is { } at && now >= at && now - at < TimeSpan.FromDays(RemindDays)
            && today < deadline.AddDays(-1))
            return new Decision(Ask.Later, deadline, changes);
        return new Decision(Ask.Change, deadline, changes);
    }
}
