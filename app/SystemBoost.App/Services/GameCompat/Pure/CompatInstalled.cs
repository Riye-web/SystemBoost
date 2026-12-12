// '호환성 검사': which listed games are installed or running on this PC, by file existence only (the install folders
// the list names, under the stores' library folders GameCompatGuard.LibraryRoots finds) and by process names. Nothing
// is opened, read inside or sent anywhere. And what protection mode does when it stops a run (CompatStopPlan).
using System;
using System.Collections.Generic;
using System.Linq;

namespace SystemBoost.App.Services.GameCompat;

/// A listed game on this PC. Where: the library folder it was found under (null when only seen running).
public sealed record InstalledGame(GameEntry Entry, bool Installed, bool Running, string? Where);

public static class CompatInstalled
{
    /// Listed games found under the library roots (root\folder exists) or running now, in the list's order.
    public static IReadOnlyList<InstalledGame> Find(CompatDb db, IReadOnlyList<string> libraryRoots, SystemSnapshot snap)
    {
        var found = new List<InstalledGame>();
        foreach (var g in db.Games)
        {
            string? where = null;
            foreach (var root in libraryRoots)
            {
                foreach (var f in g.Folders)
                {
                    bool exists;
                    try { exists = snap.PathExists(root.TrimEnd('\\') + "\\" + f); }
                    catch (Exception) { exists = false; }
                    if (exists) { where = root; break; }
                }
                if (where != null) break;
            }
            bool running = g.Exe.Any(x => CompatDetector.Running(snap.Processes, x));
            if (where != null || running) found.Add(new InstalledGame(g, where != null, running, where));
        }
        return found;
    }

    /// A detection for a listed game as if it were the target (for the per-feature table of an installed game that
    /// is not running): its own program name, the list's anti-cheat, nothing running assumed beyond the snapshot.
    public static CompatDetection DetectFor(CompatDb db, GameEntry g, SystemSnapshot snap) =>
        CompatDetector.Detect(db, new GameTarget(g.Exe[0], null, null), snap);
}

/// What happens when protection mode stops a frame-generation run, in this order. FrameGenViewModel and
/// FrameGenEngine carry out exactly these steps; the tests hold the list.
public enum StopStep { ShowReason, NoAutoRestart, StopEngine, RemoveOutputWindow, RestoreCursor, RestoreDriverFrameLimit, RecheckGame }

public static class CompatStopPlan
{
    /// driverLimitSet: SystemBoost set a driver frame limit for this game during the run.
    public static IReadOnlyList<StopStep> For(bool driverLimitSet)
    {
        var steps = new List<StopStep> { StopStep.ShowReason, StopStep.NoAutoRestart, StopStep.StopEngine,
                                         StopStep.RemoveOutputWindow, StopStep.RestoreCursor };
        if (driverLimitSet) steps.Add(StopStep.RestoreDriverFrameLimit);
        steps.Add(StopStep.RecheckGame);
        return steps;
    }
}
