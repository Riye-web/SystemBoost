// The end-user licence agreement: which version this PC accepted, and when.
// The text ships inside the app (Assets/eula.txt) with its versions in Assets/terms.json (the one source of truth the
// server's /terms and the site read too) and the earlier texts in Assets/terms/. When its meaning changes, a new
// version is added to terms.json and server/license-worker/terms_meta.mjs stamps it at release (notice date, effective
// date, Version below); the release gate (build/windows/check_terms_gate.ps1) refuses a release where they disagree.
// The record (eula.json) stays on this PC; nothing is sent.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Platform;

namespace SystemBoost.App.Services;

public static class Eula
{
    // First shipped in 0.8.12 (0.8.11 asks for "2026-11-09"): Articles 1, 3.2/3.3/3.10/3.11, 8, 9.2/9.5 and 10.3, in force 2027-01-01.
    // server/license-worker/src/purchase_note.js quotes this version on the /thanks page; test_purchase_note.mjs compares them.
    // 2026-11-19 (made for 0.8.17, never released; first shipped inside 2026-11-20): adds Article 6-2 (the overclocking notice, word for word, and its consent) and Article 12-2,
    // the terms AMD's ADLX licence asks for (section 3, Schedule B), in force
    // 2027-01-01 with the other revisions (Article 13: 30 days' notice).
    // 2026-11-20 (0.8.18): Article 8 adds email accounts, 2-step login, devices, the security log, account recovery,
    // mail through Resend, key resend, price-change answers and the seller's Discord alerts; Article 6-2(6) the member's
    // server copy of the overclocking consent. Same 2027-01-01 revision, so its notice is due by 2026-12-02.
    // 2026-12-05 (0.8.22): Article 5(4)(5), the user's responsibility for bans and restrictions by game companies or
    // anti-cheat (the seller's intent or gross negligence excepted), in force 2027-01-08 (Article 13: 30 days' notice).
    // Next (pending in terms.json until the release stamps it): Article 5(4) rewritten so the seller's liability for
    // its own fault and consumer rights stay, Articles 3(3), 9-2 (new), 10, 11(2) and 13; in force notice + 37 days.
    // terms_meta.mjs stamp rewrites this constant; do not edit it by hand.
    public const string Version = "2026-12-13";

    private static readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static TermsRules.Record? _record = ReadRecord();

    /// terms.json from the app's own resources. A broken file falls back to "this version only", which asks everyone
    /// without an agreement to this version, as apps before this one did.
    public static TermsRules.Meta Meta { get; } = LoadMeta();

    static Eula()
    {
        if (MayUse) Done.TrySetResult();
    }

    private static string RecordFile => Path.Combine(Platform.DataDir, "eula.json");

    /// What to ask at this start (TermsRules.Decide).
    public static TermsRules.Decision Decision => TermsRules.Decide(_record, Meta, DateTimeOffset.Now);

    /// Agreed to this version.
    public static bool Accepted => _record?.Version == Version;

    /// May use the app now: agreed to this version, or to an earlier one that still binds (Article 13) after "나중에".
    public static bool MayUse => Decision.Ask is TermsRules.Ask.None or TermsRules.Ask.Later;

    public static DateTimeOffset? AcceptedAt => _record?.AcceptedAt;
    public static string? AcceptedVersion => _record?.Version;

    // Whatever must not run before the agreement waits on this.
    public static Task WhenAccepted => Done.Task;

    public static void Accept()
    {
        _record = TermsRules.Accept(_record, Meta, Updater.CurrentVersion, TermsRules.Sha256(Text()), DateTimeOffset.Now);
        Save();
        Done.TrySetResult();
    }

    /// "나중에": keep using under the earlier agreement until the effective date. Only while a change is not in force.
    public static void Defer()
    {
        if (_record is null || Decision.Ask is not (TermsRules.Ask.Change or TermsRules.Ask.Later)) return;
        _record = TermsRules.Defer(_record, Meta, DateTimeOffset.Now);
        Save();
        Done.TrySetResult();
    }

    private static void Save()
    {
        try
        {
            var tmp = RecordFile + ".tmp";
            File.WriteAllText(tmp, TermsRules.WriteRecord(_record!));
            File.Move(tmp, RecordFile, true);
        }
        catch (Exception) { }   // a read-only folder asks again next time; it must not lock the user out
    }

    // The agreement is the Korean text, the only one the app ships.
    public static string Text() => Asset("avares://SystemBoost/Assets/eula.txt") ?? "";

    public static string[] Lines() => Split(Text());

    /// The text of an earlier version the app keeps (Assets/terms/), or null.
    public static string[]? LinesOf(string? version) =>
        Meta.Find(version)?.File is { } f && f != "eula.txt" && Asset(AssetsUri + f) is { } t ? Split(t) : null;

    private static string[] Split(string text) => text.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

    private const string AssetsUri = "avares://SystemBoost/Assets/";

    private static string? Asset(string uri)
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri(uri));
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (Exception) { return null; }
    }

    private static TermsRules.Meta LoadMeta()
    {
        try
        {
            var m = TermsRules.ParseMeta(Asset(AssetsUri + "terms.json") ?? "");
            if (m.Current == Version) return m;
        }
        catch (Exception) { }
        return new TermsRules.Meta(1, 30, 7, Version, new[] { new TermsRules.Version(Version, Version, Version) });
    }

    private static TermsRules.Record? ReadRecord()
    {
        try { if (File.Exists(RecordFile)) return TermsRules.ReadRecord(File.ReadAllText(RecordFile)); }
        catch (Exception) { }   // a damaged record counts as not accepted
        return null;
    }
}
