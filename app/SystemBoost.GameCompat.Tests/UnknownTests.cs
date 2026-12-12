// Elytra and WARDOGS from the shipped list, and anti-cheats the list does not name (UnknownAntiCheat): files in the
// game's folder and running services whose own details say anti-cheat. Pretend files in a temporary folder, pretend
// services and pretend version details.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SystemBoost.App.Services.GameCompat;
using static SystemBoost.GameCompat.Tests.T;

namespace SystemBoost.GameCompat.Tests;

internal static class UnknownTests
{
    private static readonly Dictionary<string, string> Says = new(StringComparer.OrdinalIgnoreCase);
    private static bool Blocked(CompatDb db, GameTarget t, SystemSnapshot s, CompatFeature f = CompatFeature.FrameGeneration) =>
        !CompatPolicy.Decide(f, CompatDetector.Detect(db, t, s), db.Revision).Allowed;

    public static void Run()
    {
        var shipped = Fx.Shipped();
        Test("WARDOGS is blocked by name, by folder and while nothing runs", () =>
        {
            Check(Blocked(shipped, Fx.Exe("WardogsClient-Win64-Shipping.exe"), Fx.Snap()), "by name");
            Check(Blocked(shipped, Fx.Exe("renamed.exe", @"E:\SteamLibrary\steamapps\common\Wardogs\Wardogs\Binaries\Win64"), Fx.Snap()), "by folder");
        });
        Test("Elytra ties any game: its folder next to the game, its service running", () =>
        {
            Check(Blocked(shipped, Fx.Exe("other.exe", @"D:\Games\Other\Binaries\Win64"), Fx.Snap(paths: new[] { @"D:\Games\Other\Elytra" })), "folder");
            var d = CompatDetector.Detect(shipped, Fx.Exe("other.exe"), Fx.Snap(new[] { "explorer" }, new[] { "Elytra.Service" }));
            Check(d.Protected && d.Hits.Single().AntiCheatId == "elytra", "service");
            Check(Blocked(shipped, Fx.Exe("other.exe"), Fx.Snap(new[] { "explorer", "WardogsClient-Win64-Shipping" }, new[] { "Elytra.Service" })), "also beside a running WARDOGS");
        });
        Test("Once Human is blocked though nothing next to it names an anti-cheat", () =>
            Check(Blocked(shipped, Fx.Exe("ONCE_HUMAN.exe", @"E:\SteamLibrary\steamapps\common\Once Human"), Fx.Snap()), "blocked"));

        Test("what counts as a name for an anti-cheat", () =>
        {
            foreach (var t in new[] { "Elytra Anti-Cheat Framework", "EasyAntiCheat Setup", "Anti Cheat Service", "ANTICHEAT", "게임 안티치트", "안티 치트 모듈" }) Check(UnknownAntiCheat.Names(t), t);
            foreach (var t in new[] { "", "Antivirus", "Cheat sheet", "SystemBoost", "Anti-aliasing", "Steam Client Service" }) Check(!UnknownAntiCheat.Names(t), t);
        });
        Test("one program for the boosts: its name, its file's name or its file's details; nothing else", () =>
        {
            var was = UnknownAntiCheat.Details;
            int reads = 0;
            UnknownAntiCheat.Details = f => { reads++; return f.EndsWith("guard64.exe") ? "Foo Anti-Cheat Service\nFoo Inc." : f.EndsWith("gone.exe") ? throw new FileNotFoundException() : "Notes"; };
            UnknownAntiCheat.Forget();
            try
            {
                Check(UnknownAntiCheat.IsProgram("FooAntiCheat", null) && UnknownAntiCheat.IsProgram(null, @"C:\x\foo_anti-cheat.exe"), "by a name");
                Equal(0, reads, "the name is enough");
                Check(UnknownAntiCheat.IsProgram("guard64", @"C:\x\guard64.exe") && UnknownAntiCheat.IsProgram("guard64", @"C:\x\guard64.exe"), "by its file's details");
                Equal(1, reads, "read once");
                Check(!UnknownAntiCheat.IsProgram("notes", @"C:\x\notes.exe") && !UnknownAntiCheat.IsProgram("notes", null) && !UnknownAntiCheat.IsProgram(null, "") && !UnknownAntiCheat.IsProgram("gone", @"C:\x\gone.exe"), "everything else is not");
            }
            finally { UnknownAntiCheat.Details = was; UnknownAntiCheat.Forget(); }
        });
        Test("the folder looked in: the game's install folder, never a shared one", () =>
        {
            void Root(string exe, string? want) => Equal(want, UnknownAntiCheat.InstallRoot(exe), exe);
            Root(@"E:\SteamLibrary\steamapps\common\Wardogs\Wardogs\Binaries\Win64\w.exe", @"E:\SteamLibrary\steamapps\common\Wardogs");
            Root(@"C:\Program Files (x86)\Steam\steamapps\common\X\x.exe", @"C:\Program Files (x86)\Steam\steamapps\common\X");
            Root(@"D:\Play\Foo\Binaries\Win64\foo.exe", @"D:\Play\Foo");
            Root(@"D:\Play\Foo\foo.exe", @"D:\Play\Foo");
            Root(@"C:\Users\me\Downloads\foo.exe", null);
            Root(@"C:\Users\me\Desktop\foo.exe", null);
            Root(@"C:\foo.exe", null);
            Root(@"C:\Windows\System32\foo.exe", null);
            Root("", null);
        });
        Test("service paths", () =>
        {
            var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            Equal(@"C:\Program Files\A B\s.exe", UnknownAntiCheat.PlainPath("\"C:\\Program Files\\A B\\s.exe\" -run"), "quoted");
            Equal(@"C:\Program Files\A\s.exe", UnknownAntiCheat.PlainPath(@"C:\Program Files\A\s.exe -k x"), "arguments");
            Equal(@"C:\d\x.sys", UnknownAntiCheat.PlainPath(@"\??\C:\d\x.sys"), "driver");
            Equal(win + @"\System32\drivers\x.sys", UnknownAntiCheat.PlainPath(@"\SystemRoot\System32\drivers\x.sys"), "SystemRoot");
            Equal("", UnknownAntiCheat.PlainPath(win + @"\system32\svchost.exe -k netsvcs"), "svchost is shared");
        });

        var db = Fx.SmallDb();
        var (details, services) = (UnknownAntiCheat.Details, UnknownAntiCheat.RunningServices);
        var top = Path.Combine(Path.GetTempPath(), "sb-unknown-" + Guid.NewGuid().ToString("N"));
        try
        {
            UnknownAntiCheat.Details = f => Says.TryGetValue(f[(f.LastIndexOfAny(new[] { '\\', '/' }) + 1)..], out var s) ? s : "";   // Windows paths on any system
            string Game(string name, params string[] files)
            {
                foreach (var f in files.Append(name + ".exe"))
                {
                    var p = Path.Combine(top, "steamapps", "common", name, f.Replace('\\', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                    File.WriteAllText(p, "");
                }
                return Path.Combine(top, "steamapps", "common", name, name + ".exe");
            }
            GameTarget T(string path) => new(Path.GetFileName(path), path, null);
            Says["FooGuard.exe"] = "Foo Anti-Cheat Framework\nFoo";
            Says["foodrv.sys"] = "Foo\n안티치트 드라이버";
            Says["BarSetup.exe"] = "Easy Anti-Cheat Setup";
            Says["plain.exe"] = "Crash reporter";

            if (OperatingSystem.IsWindows())   // folders are told apart by "\"
            {
                Test("a program in the game's folder that says it is an anti-cheat blocks, and the reason names it", () =>
                {
                    var g = Game("foo", @"Guard\FooGuard.exe", "plain.exe");
                    var d = CompatDetector.Detect(db, T(g), Fx.Snap(new[] { "explorer" }));
                    Check(d.Protected && d.Hits.Single() is { Linked: true, AntiCheatId: UnknownAntiCheat.Id }, "linked");
                    Check(d.Hits[0].Evidence.Contains(@"Guard\FooGuard.exe") && d.Hits[0].Evidence.Contains("게임 폴더"), d.Hits[0].Evidence);
                    var no = CompatPolicy.Decide(CompatFeature.FrameGeneration, d, 1);
                    Check(!no.Allowed && no.Reason.Contains("FooGuard.exe"), no.Reason);
                    foreach (var f in new[] { CompatFeature.Upscaling, CompatFeature.ScreenCapture, CompatFeature.PerGameSettings, CompatFeature.Overclock }) Check(!CompatPolicy.Decide(f, d, 1).Allowed, f.ToString());
                    Check(CompatPolicy.Decide(CompatFeature.CpuMonitoring, d, 1).Allowed, "monitoring goes on");
                });
                Test("a driver, by Korean details", () => Check(Blocked(db, T(Game("drv", @"a\b\foodrv.sys")), Fx.Snap()), "driver"));
                Test("a file of a listed anti-cheat keeps that name", () =>
                    Equal("eac", CompatDetector.Detect(db, T(Game("bar", @"redist\BarSetup.exe")), Fx.Snap()).Hits.Single().AntiCheatId, "eac"));
                Test("nothing that says so: as before", () =>
                {
                    var d = CompatDetector.Detect(db, T(Game("clean", "plain.exe", @"tools\other.exe", @"doc\FooGuard.exe.txt")), Fx.Snap(new[] { "explorer" }));
                    Check(!d.Protected && d.Hits.Count == 0, "clean");
                });
                Test("too deep is not looked at; another game's folder does not count", () =>
                {
                    Check(!CompatDetector.Detect(db, T(Game("deep", @"1\2\3\4\FooGuard.exe")), Fx.Snap()).Protected, "deep");
                    Check(!CompatDetector.Detect(db, T(Game("neighbour")), Fx.Snap()).Protected, "neighbour of foo");
                });
                Test("a folder is read once, not at every look", () =>
                {
                    int reads = 0;
                    var was = UnknownAntiCheat.Details;
                    UnknownAntiCheat.Details = f => { reads++; return was(f); };
                    try
                    {
                        var t = T(Game("once", "plain.exe"));
                        for (int i = 0; i < 5; i++) CompatDetector.Detect(db, t, Fx.Snap(new[] { "explorer" }));
                        Equal(2, reads, "two programs, read once each");
                    }
                    finally { UnknownAntiCheat.Details = was; }
                });
                Test("a neighbour's anti-cheat in the same store folder (Games\\Epic) does not count", () =>
                {
                    string Put(string rel) { var p = Path.Combine(top, rel.Replace('\\', Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, ""); return p; }
                    var single = Put(@"Games\Epic\Single\Single.exe");
                    Put(@"Games\Epic\Shooter\Guard\FooGuard.exe");
                    var shooter = Put(@"Games\Epic\Shooter\Shooter.exe");
                    var d = CompatDetector.Detect(db, T(single), Fx.Snap(new[] { "explorer" }));
                    Check(!d.Protected, string.Join("; ", d.Hits.Select(h => h.Evidence)));
                    Check(CompatDetector.Detect(db, T(shooter), Fx.Snap(new[] { "explorer" })).Protected, "the shooter itself");
                });
                Test("a DLL that names an anti-cheat, or is a listed one's, deeper in the game's folder", () =>
                {
                    Check(Blocked(db, T(Game("dllonly", @"sub\EasyAntiCheat_x64.dll", "plain.exe")), Fx.Snap(new[] { "explorer" })), "by its name");
                    var d = CompatDetector.Detect(shipped, T(Game("bedll", @"x\y\BEClient_x64.dll")), Fx.Snap(new[] { "explorer" }));
                    Check(d.Protected && d.Hits.Any(h => h.AntiCheatId == "battleye"), string.Join("; ", d.Hits.Select(h => h.Evidence)));
                    Check(!CompatDetector.Detect(db, T(Game("dllclean", @"sub\UnityPlayer.dll", @"sub\steam_api64.dll")), Fx.Snap(new[] { "explorer" })).Protected, "other DLLs do not");
                });
                Test("launchers and SystemBoost itself are not looked at", () =>
                {
                    var steam = Game("steam", "FooGuard.exe");
                    Check(CompatDetector.Detect(db, T(steam), Fx.Snap()).Hits.Count == 0, "launcher");
                    Check(CompatDetector.Detect(db, new GameTarget("foo.exe", Game("self", "FooGuard.exe"), null, OwnProcess: true), Fx.Snap()).Hits.Count == 0, "own window");
                });
            }

            Test("a running service or driver that says so blocks every game, and the reason names its file", () =>
            {
                UnknownAntiCheat.Forget();
                UnknownAntiCheat.RunningServices = () => new[] { ("Spooler", @"C:\Windows\spoolsv.exe"), ("foosvc", @"C:\Program Files\Foo\FooGuard.exe") };
                var d = CompatDetector.Detect(db, Fx.Exe("indie.exe"), Fx.Snap(new[] { "explorer" }));
                Check(d.Protected && d.Hits.Single().Evidence.Contains("foosvc"), "service");
                Check(CompatPolicy.Decide(CompatFeature.FrameGeneration, d, 1).Reason.Contains("FooGuard.exe"), "reason");
                Check(CompatPcWide.Block(CompatFeature.Overclock, db, Fx.Snap(new[] { "explorer" })) != null, "overclocking");
            });
            Test("a service that starts with Windows: still blocks, names it, says a restart cannot help and what to do", () =>
            {
                var startsWas = UnknownAntiCheat.StartsWithWindows;
                try
                {
                    UnknownAntiCheat.Forget();
                    UnknownAntiCheat.RunningServices = () => new[] { ("foosvc", @"C:\Program Files\Foo\FooGuard.exe") };
                    UnknownAntiCheat.StartsWithWindows = name => name == "foosvc";
                    var d = CompatDetector.Detect(db, Fx.Exe("indie.exe"), Fx.Snap(new[] { "explorer" }));
                    Check(d.Protected && d.Hits.Single().StartsWithWindows && d.Hits[0].Service == "foosvc", "linked, known to start with Windows");
                    foreach (var f in new[] { CompatFeature.FrameGeneration, CompatFeature.Upscaling, CompatFeature.Overclock })
                    {
                        var no = CompatPolicy.Decide(f, d, 1);
                        Check(!no.Allowed, f + " blocked");
                        foreach (var part in new[] { "foosvc", "FooGuard.exe", "Windows가 켜질 때", "다시 시작해도", "지우", "시작 유형", "수동" })
                            Check(no.Reason.Contains(part), $"{f}: '{part}' missing in: {no.Reason}");
                        Check(!no.Reason.Contains("PC를 다시 시작하면 돼요") && !no.Reason.Contains("껐는데도 같으면"), $"{f}: restart advice: {no.Reason}");
                    }
                    var pc = CompatPcWide.Block(CompatFeature.FpsMeasurement, db, Fx.Snap(new[] { "explorer" }));
                    Check(pc != null && pc.Contains("foosvc") && pc.Contains("시작 유형"), "PC-wide: " + pc);
                    var oc = CompatPcWide.Block(CompatFeature.Overclock, db, Fx.Snap(new[] { "explorer" }));
                    Check(oc != null && oc.Contains("foosvc") && oc.Contains("Windows가 켜질 때"), "overclock: " + oc);

                    UnknownAntiCheat.Forget();
                    UnknownAntiCheat.StartsWithWindows = _ => false;   // started by its game: the old advice stays
                    var later = CompatPolicy.Decide(CompatFeature.FrameGeneration, CompatDetector.Detect(db, Fx.Exe("indie.exe"), Fx.Snap(new[] { "explorer" })), 1);
                    Check(!later.Allowed && later.Reason.Contains("다시 시작") && !later.Reason.Contains("시작 유형"), later.Reason);
                }
                finally { UnknownAntiCheat.StartsWithWindows = startsWas; UnknownAntiCheat.Forget(); }
            });
            Test("a look at the files only (settings already made) leaves the services out", () =>
                Check(!CompatDetector.Detect(db, Fx.Exe("indie.exe"), Fx.Snap()).Protected, "no processes in the snapshot"));
            Test("a listed resident anti-cheat's service keeps its own rule", () =>
            {
                Says["vgc.exe"] = "Riot Vanguard Anti-Cheat"; Says["vgother.exe"] = "Riot Vanguard Anti-Cheat tray";
                UnknownAntiCheat.RunningServices = () => new[] { ("vgc", @"C:\Program Files\Riot Vanguard\vgc.exe"), ("vgx", @"C:\x\vgother.exe") };
                var d = CompatDetector.Detect(db, Fx.Exe("indie.exe"), Fx.Snap(new[] { "explorer", "vgc" }, new[] { "vgc" }));
                Check(!d.Protected, string.Join("; ", d.Hits.Select(h => h.Evidence)));
            });
            Test("a service list that cannot be read changes nothing", () =>
            {
                UnknownAntiCheat.RunningServices = () => throw new InvalidOperationException();
                Check(!CompatDetector.Detect(db, Fx.Exe("indie.exe"), Fx.Snap(new[] { "explorer" })).Protected, "as before");
            });

            Test("this PC's own list: readable, and nothing but anti-cheats is found", () =>
            {
                UnknownAntiCheat.Forget();
                (UnknownAntiCheat.Details, UnknownAntiCheat.RunningServices) = (details, services);
                if (OperatingSystem.IsWindows()) { int read = UnknownAntiCheat.DefaultServices().Count; Check(read > 50, "services read: " + read); }
                UnknownAntiCheat.Forget();
            });
        }
        finally
        {
            (UnknownAntiCheat.Details, UnknownAntiCheat.RunningServices) = (details, services);
            UnknownAntiCheat.Forget();
            try { Directory.Delete(top, true); } catch (Exception) { }
        }
    }
}
