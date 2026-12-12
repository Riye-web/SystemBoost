// A feature judged for the whole PC rather than one window: overclocking / undervolting / power limits, the FPS
// measurement session (it sees every program's frames) and the driver settings that apply to every game (AMD 3D).
// Pure: GameCompatGuard.PcWideBlock hands in the snapshot. An installed game that is not running never counts.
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
    public static string? Block(CompatFeature feature, CompatDb db, SystemSnapshot snap, IEnumerable<string>? knownGames = null)
    {
        string what = CompatText.Korean(feature);
        var pc = CompatDetector.Detect(db, new GameTarget(null, null, null), snap);
        if (feature == CompatFeature.Overclock || pc.Emergency.Any(e => e.Covers(feature, null)))
        {
            var dec = CompatPolicy.Decide(feature, pc, db.Revision);
            if (!dec.Allowed) return dec.Reason;
        }
        else if (!pc.ListRead)
            return $"실행 중인 프로그램 목록을 읽지 못해서 {what}{CompatPolicy.Eul(what)} 멈췄어요.";
        else if (pc.Hits.Where(h => h.Linked).Select(h => h.Name).Distinct().ToList() is { Count: > 0 } acs)
            return $"안티치트({string.Join(", ", acs)})가 실행 중이라 {what}{CompatPolicy.Eul(what)} 멈췄어요." +
                   (CompatPolicy.StartupAdvice(pc) is { Length: > 0 } startup ? " " + startup : "");

        var targets = CompatDetector.RunningGames(db, snap)
            .Select(g => new GameTarget(g.Exe.First(x => CompatDetector.Running(snap.Processes, x)), null, null))
            .Concat((knownGames ?? Array.Empty<string>())
                .Select(path => new GameTarget(path[(path.LastIndexOfAny(new[] { '\\', '/' }) + 1)..], path, null))
                .Where(t => CompatDetector.Running(snap.Processes, t.ExeName!)));
        foreach (var t in targets)
        {
            var dec = CompatPolicy.Decide(feature, CompatDetector.Detect(db, t, snap), db.Revision);
            if (!dec.Allowed) return dec.Reason;
        }
        return null;
    }
}
