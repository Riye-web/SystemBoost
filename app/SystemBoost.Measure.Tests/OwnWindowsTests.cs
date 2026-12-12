// The game pickers never offer SystemBoost's own windows (OwnWindows): the app, its process tree, the helper and the
// engine by name; the test scene stays because it is what a measurement is taken of.
using System.Collections.Generic;
using System.Linq;
using SystemBoost.App.Services.Measure;

namespace SystemBoost.Measure.Tests;

internal static class OwnWindowsTests
{
    private sealed record Win(ulong Id, int Pid, string Title);

    private const int App = 4000;
    private static readonly ProcEntry[] Procs =
    {
        new(1, 0, "System"),
        new(900, 1, "explorer.exe"),
        new(App, 900, "SystemBoost.exe"),
        new(4100, App, "sb_framegen.exe"),          // the engine: its output window
        new(4200, App, "sb_bench_scene.exe"),       // the test scene: measured, so offered
        new(4300, 4200, "conhost.exe"),             // whatever the scene starts is not ours to offer either way
        new(4400, App, "msedgewebview2.exe"),       // anything else the app starts
        new(4500, 4400, "msedgewebview2.exe"),      // and its children
        new(5000, 777, "sb_helper.exe"),            // elevated: Windows reports another parent
        new(5100, 900, "sb_framegen.exe"),          // an engine of another SystemBoost run
        new(6000, 900, "Game.exe"),
        new(6100, 900, "notepad.exe"),
    };

    private static List<Win> Windows() => new()
    {
        new(1, App, "SystemBoost"), new(2, 4100, "SB Frame Engine"), new(3, 4200, "SystemBoost Test Scene"),
        new(4, 4400, "WebView"), new(5, 4500, "WebView child"), new(6, 5000, "helper"), new(7, 5100, "other engine"),
        new(8, 6000, "My Game"), new(9, 6100, "Notepad"), new(10, 0, "gone"), new(11, 4300, "console of the scene"),
    };

    private static List<string> Kept(IReadOnlyCollection<ProcEntry> procs) =>
        OwnWindows.Filter(Windows(), w => w.Pid, App, procs).Select(w => w.Title).ToList();

    public static void Run()
    {
        T.Test("picker: own window, engine, helper and the app's process tree are left out", () =>
        {
            var kept = Kept(Procs);
            foreach (var t in new[] { "SystemBoost", "SB Frame Engine", "WebView", "WebView child", "helper", "other engine" })
                T.Check(!kept.Contains(t), t + " offered");
        });

        T.Test("picker: games, other programs and the test scene stay", () =>
        {
            var kept = Kept(Procs);
            foreach (var t in new[] { "My Game", "Notepad", "SystemBoost Test Scene", "console of the scene" })
                T.Check(kept.Contains(t), t + " missing");
        });

        T.Test("picker: a window whose process id cannot be read is left out", () =>
            T.Check(!Kept(Procs).Contains("gone"), "gone offered"));

        T.Test("picker: names match whatever their case", () =>
        {
            var procs = Procs.Select(p => p with { Name = p.Name.ToUpperInvariant() }).ToArray();
            var kept = Kept(procs);
            T.Check(!kept.Contains("helper") && !kept.Contains("SB Frame Engine") && kept.Contains("SystemBoost Test Scene"), string.Join(",", kept));
        });

        T.Test("picker: without parents (fallback list) the app and its programs still go by id and name", () =>
        {
            var flat = Procs.Select(p => p with { ParentPid = 0 }).ToArray();
            var kept = Kept(flat);
            T.Check(!kept.Contains("SystemBoost") && !kept.Contains("helper") && !kept.Contains("SB Frame Engine"), string.Join(",", kept));
            T.Check(kept.Contains("My Game") && kept.Contains("SystemBoost Test Scene"), string.Join(",", kept));
        });

        T.Test("picker: a parent id loop (reused ids) ends", () =>
        {
            var loop = new[] { new ProcEntry(App, 4700, "SystemBoost.exe"), new ProcEntry(4700, App, "x.exe"), new ProcEntry(6000, 900, "Game.exe") };
            var ex = OwnWindows.Excluded(App, loop);
            T.Check(ex.Contains(4700) && !ex.Contains(6000), "loop");
        });
    }
}
