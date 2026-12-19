// A feature judged for the whole PC rather than one window: overclocking / undervolting / power limits, the FPS
// measurement session (it sees every program's frames) and the driver settings that apply to every game (AMD 3D).
// Pure: GameCompatGuard.PcWideBlock hands in the snapshot and the user's per-game consent. An installed game that is not running never counts.
using System;
using System.Collections.Generic;
using System.Linq;

namespace SystemBoost.App.Services.GameCompat;

public static class CompatPcWide
{
    /// Null = allowed, else the reason. Blocked while the process list cannot be read, while an anti-cheat runs that
    /// cannot be put down to another game, by an emergency block for all games, or while a game runs for which the
    /// feature is blocked: a listed one, or one of knownGames (full program paths the app has come across: '내 게임'
    /// and windows it found anti-cheat files next to), whose folder says what no running process shows.
    /// consentOf / consentOff: the user's per-game consent (CompatConsent). A running game the user agreed to (for this
    /// feature, its anti-cheats covered, the switch on) does not block, and neither do the anti-cheats it brings along;
    /// an emergency block, an unread process list and anything else running still do.
    public static string? Block(CompatFeature feature, CompatDb db, SystemSnapshot snap, IEnumerable<string>? knownGames = null,
                                Func<CompatDetection, ConsentRecord?>? consentOf = null, string? consentOff = null)
    {
        string what = CompatText.Korean(feature);
        var pc = CompatDetector.Detect(db, new GameTarget(null, null, null), snap);
        var games = CompatDetector.RunningGames(db, snap)
            .Select(g => new GameTarget(g.Exe.First(x => CompatDetector.Running(snap.Processes, x)), null, null))
            .Concat((knownGames ?? Array.Empty<string>())
                .Select(path => new GameTarget(path[(path.LastIndexOfAny(new[] { '\\', '/' }) + 1)..], path, null))
                .Where(t => CompatDetector.Running(snap.Processes, t.ExeName!)))
            .Select(t => CompatDetector.Detect(db, t, snap)).ToList();
        var consented = consentOf == null ? new List<CompatDetection>()
            : games.Where(g => CompatConsent.DecideFeature(feature, g, db, consentOf(g), consentOff) is { Allowed: true, Consent: not null }).ToList();
        var covered = new HashSet<string>(consented.SelectMany(CompatConsent.Families), StringComparer.OrdinalIgnoreCase);
        bool Open(AntiCheatHit h) => h.Linked && !covered.Contains(CompatConsent.Family(h));

        if (pc.Emergency.Any(e => e.Covers(feature, null)) || !pc.ListRead || (feature == CompatFeature.Overclock && pc.Hits.Any(Open)))
        {
            if (feature == CompatFeature.Overclock || pc.Emergency.Any(e => e.Covers(feature, null)))
            {
                var dec = CompatPolicy.Decide(feature, pc, db.Revision);
                if (!dec.Allowed) return dec.Reason;
            }
            else return $"실행 중인 프로그램 목록을 읽지 못해서 {what}{CompatPolicy.Eul(what)} 멈췄어요.";
        }
        else if (feature != CompatFeature.Overclock && pc.Hits.Where(Open).Select(h => h.Name).Distinct().ToList() is { Count: > 0 } acs)
            return $"안티치트({string.Join(", ", acs)})가 실행 중이라 {what}{CompatPolicy.Eul(what)} 멈췄어요." +
                   (CompatPolicy.StartupAdvice(pc) is { Length: > 0 } startup ? " " + startup : "");

        foreach (var g in games)
        {
            if (consented.Contains(g)) continue;
            var dec = CompatPolicy.Decide(feature, g, db.Revision);
            if (!dec.Allowed) return dec.Reason;
        }
        return null;
    }
}
