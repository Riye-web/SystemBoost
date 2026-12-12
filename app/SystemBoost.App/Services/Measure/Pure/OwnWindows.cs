// The game pickers ('실제 게임 측정' and 프레임 생성) list top-level windows from sb_framegen --list-windows, which
// knows nothing about SystemBoost. This leaves out every window of SystemBoost itself: the app's own process, every
// process it started (its process tree: the engine's output window, the helper, anything they start) and, by name,
// the helper and the engine even when Windows reports another parent (an elevated helper). The test scene
// (sb_bench_scene.exe) stays in the list although the app starts it: it is what a measurement is taken of.
// A window whose process id could not be read is left out too (it is gone, or it cannot be told apart from ours).
// Pure (Measure.Tests): the process table comes from a snapshot (Services/Measure/Win/ProcessTable.cs).
using System;
using System.Collections.Generic;
using System.Linq;

namespace SystemBoost.App.Services.Measure;

/// One process of a snapshot: its id, its parent's id and its program name ("sb_helper.exe").
public sealed record ProcEntry(int Pid, int ParentPid, string Name);

public static class OwnWindows
{
    /// SystemBoost's programs: never offered as a game, whoever started them.
    public static readonly IReadOnlyList<string> OwnPrograms = new[] { "SystemBoost.exe", "sb_helper.exe", "sb_framegen.exe" };

    /// Started by the app, but the thing being measured.
    public const string TestScene = "sb_bench_scene.exe";

    /// The process ids whose windows are left out: selfPid, its descendants (except the test scene and what it starts)
    /// and every process named in OwnPrograms.
    public static HashSet<int> Excluded(int selfPid, IReadOnlyCollection<ProcEntry> procs)
    {
        var excluded = new HashSet<int> { selfPid };
        var children = procs.Where(p => p.Pid != p.ParentPid).ToLookup(p => p.ParentPid);
        var queue = new Queue<int>();
        queue.Enqueue(selfPid);
        var seen = new HashSet<int> { selfPid };
        while (queue.Count > 0)
        {
            foreach (var c in children[queue.Dequeue()])
            {
                if (!seen.Add(c.Pid)) continue;   // a reused id can make a loop
                if (string.Equals(c.Name, TestScene, StringComparison.OrdinalIgnoreCase)) continue;
                excluded.Add(c.Pid);
                queue.Enqueue(c.Pid);
            }
        }
        foreach (var p in procs)
            if (OwnPrograms.Any(n => string.Equals(n, p.Name, StringComparison.OrdinalIgnoreCase))) excluded.Add(p.Pid);
        return excluded;
    }

    /// The windows a picker may offer. pidOf: the window's process id, 0 when it could not be read.
    public static List<T> Filter<T>(IEnumerable<T> windows, Func<T, int> pidOf, int selfPid, IReadOnlyCollection<ProcEntry> procs)
    {
        var excluded = Excluded(selfPid, procs);
        return windows.Where(w => pidOf(w) is var pid && pid > 0 && !excluded.Contains(pid)).ToList();
    }
}
