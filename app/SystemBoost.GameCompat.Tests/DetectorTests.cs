// Detection: which game, which anti-cheat, from names, services and files only.
using System.Linq;
using SystemBoost.App.Services.GameCompat;
using static SystemBoost.GameCompat.Tests.T;

namespace SystemBoost.GameCompat.Tests;

internal static class DetectorTests
{
    public static void Run()
    {
        var db = Fx.SmallDb();

        Test("match by exe name, any case", () =>
            Equal("prot", CompatDetector.Detect(db, Fx.Exe("PROT.EXE"), Fx.Snap()).Entry?.Id, "entry"));

        Test("match by folder hint", () =>
            Equal("prot", CompatDetector.Detect(db, new GameTarget("launcher2.exe", @"D:\Games\ProtGame\bin\launcher2.exe", null), Fx.Snap()).Entry?.Id, "entry"));

        Test("match by window class", () =>
            Equal("prot", CompatDetector.Detect(db, new GameTarget("other.exe", null, "ProtWindowClass"), Fx.Snap()).Entry?.Id, "entry"));

        Test("unknown game, nothing running: no hits, not protected", () =>
        {
            var d = CompatDetector.Detect(db, Fx.Exe("indie.exe", @"D:\Games\Indie"), Fx.Snap(new[] { "explorer", "steam" }));
            Check(d.Entry == null && d.Hits.Count == 0 && !d.Protected && d.Identified, "clean");
        });

        Test("EasyAntiCheat folder two levels above the program", () =>
        {
            var d = CompatDetector.Detect(db, Fx.Exe("indie.exe", @"D:\Games\Indie\Binaries\Win64"),
                                          Fx.Snap(paths: new[] { @"D:\Games\Indie\EasyAntiCheat" }));
            Check(d.Protected && d.Hits.Single().AntiCheatId == "eac", "eac by folder");
        });

        Test("folders checked stop at a games container and near the drive", () =>
        {
            var f = CompatDetector.GameFolders(@"C:\Program Files (x86)\Indie\bin\indie.exe");
            Check(f.SequenceEqual(new[] { @"C:\Program Files (x86)\Indie\bin", @"C:\Program Files (x86)\Indie" }), string.Join("|", f));
            var g = CompatDetector.GameFolders(@"D:\SteamLibrary\steamapps\common\Game\game.exe");
            Check(g.SequenceEqual(new[] { @"D:\SteamLibrary\steamapps\common\Game" }), string.Join("|", g));
            Check(CompatDetector.GameFolders(@"C:\game.exe").Count == 0, "drive root");
            Check(CompatDetector.GameFolders(null).Count == 0, "null");
        });

        Test("EAC installed for the PC (Program Files (x86)\\EasyAntiCheat) is not this game's", () =>
        {
            var d = CompatDetector.Detect(db, Fx.Exe("indie.exe", @"C:\Program Files (x86)\Indie"),
                                          Fx.Snap(paths: new[] { @"C:\Program Files (x86)\EasyAntiCheat" }));
            Check(!d.Protected && d.Hits.Count == 0, "not linked");
        });

        Test("a running per-game anti-cheat process counts for any game", () =>
        {
            var d = CompatDetector.Detect(db, Fx.Exe("indie.exe"), Fx.Snap(new[] { "EasyAntiCheat" }));
            Check(d.Protected && d.Hits.Single().Evidence.Contains("EasyAntiCheat.exe"), "process");
        });

        Test("process names with their own extension (GameMon.des)", () =>
        {
            var d = CompatDetector.Detect(db, Fx.Exe("indie.exe"), Fx.Snap(new[] { "GameMon.des" }));
            Check(d.Protected && d.Hits.Single().AntiCheatId == "gameguard", "gameguard");
        });

        Test("a running anti-cheat service counts", () =>
        {
            var d = CompatDetector.Detect(db, Fx.Exe("indie.exe"), Fx.Snap(services: new[] { "npggsvc" }));
            Check(d.Protected, "service");
        });

        Test("resident Vanguard alone does not tie an unrelated game", () =>
        {
            var d = CompatDetector.Detect(db, Fx.Exe("indie.exe"), Fx.Snap(new[] { "vgc" }, new[] { "vgk" }));
            Check(!d.Protected && d.Hits.Count == 1 && !d.Hits[0].Linked, "shown, not linked");
        });

        Test("resident Vanguard ties a game listed with it", () =>
        {
            var d = CompatDetector.Detect(db, Fx.Exe("riot.exe"), Fx.Snap(new[] { "vgc" }));
            Check(d.Protected && d.Hits.Single().Linked, "linked");
        });

        Test("listed anti-cheat without a process (VAC) still counts", () =>
        {
            var d = CompatDetector.Detect(db, Fx.Exe("ok.exe"), Fx.Snap());
            Check(d.Protected && d.Hits.Single().AntiCheatId == "vac", "vac from the list");
        });

        Test("unreadable process list: not identified", () =>
            Check(!CompatDetector.Detect(db, Fx.Exe("indie.exe"), Fx.Snap(read: false)).Identified, "identified"));

        Test("no program name and no entry: not identified", () =>
            Check(!CompatDetector.Detect(db, new GameTarget(null, null, "SomeClass"), Fx.Snap()).Identified, "identified"));

        Test("a file check that throws is a miss, not a crash", () =>
        {
            var snap = Fx.Snap() with { PathExists = _ => throw new System.IO.IOException("denied") };
            var d = CompatDetector.Detect(db, Fx.Exe("indie.exe", @"D:\Games\Indie"), snap);
            Check(d.Hits.Count == 0, "no hits");
        });

        Test("one line per anti-cheat, evidence joined", () =>
        {
            var d = CompatDetector.Detect(db, Fx.Exe("prot.exe", @"D:\Games\ProtGame"),
                                          Fx.Snap(new[] { "EasyAntiCheat" }, new[] { "EasyAntiCheat" }, new[] { @"D:\Games\ProtGame\EasyAntiCheat" }));
            Check(d.Hits.Count == 1, "one hit");
            Check(d.Hits[0].Evidence.Contains("실행 중") && d.Hits[0].Evidence.Contains("서비스"), d.Hits[0].Evidence);
        });

        Test("shipped list: real names map to their games", () =>
        {
            var s = Fx.Shipped();
            Equal("valorant", s.Match(new GameTarget("VALORANT-Win64-Shipping.exe", null, null))?.Id, "valorant");
            Equal("pubg", s.Match(new GameTarget("TslGame.exe", null, null))?.Id, "pubg");
            Equal("counter-strike-2", s.Match(new GameTarget("cs2.exe", null, null))?.Id, "cs2");
            Equal("maplestory", s.Match(new GameTarget("MapleStory.exe", null, null))?.Id, "maple");
            Equal("fortnite", s.Match(new GameTarget("FortniteClient-Win64-Shipping.exe", null, null))?.Id, "fortnite");
            Equal(null, s.Match(new GameTarget("notepad.exe", @"C:\Windows\notepad.exe", "Notepad"))?.Id, "notepad");
        });

        Test("shipped list: BattlEye folder in an unlisted game", () =>
        {
            var d = CompatDetector.Detect(Fx.Shipped(), Fx.Exe("mod.exe", @"E:\Games\Mod\Bin"), Fx.Snap(paths: new[] { @"E:\Games\Mod\BattlEye" }));
            Check(d.Protected && d.Hits.Any(h => h.AntiCheatId == "battleye"), "battleye");
        });

        Test("store and publisher folders hold games: the game's folder is the one below, never the store's", () =>
        {
            void Install(string exe, string? want) => Equal(want, CompatDetector.InstallPath(exe), exe);
            Install(@"D:\Games\Epic\Single\Binaries\Win64\single.exe", @"D:\Games\Epic\Single");
            Install(@"D:\Epic\Single\single.exe", @"D:\Epic\Single");
            Install(@"C:\Program Files\Rockstar Games\Grand Theft Auto V\GTA5.exe", @"C:\Program Files\Rockstar Games\Grand Theft Auto V");
            Install(@"C:\Program Files (x86)\GOG Galaxy\Games\Witcher\bin\x64\w.exe", @"C:\Program Files (x86)\GOG Galaxy\Games\Witcher");
            Install(@"D:\STOVE\LostArk\Binaries\x.exe", @"D:\STOVE\LostArk");
            Install(@"C:\Program Files (x86)\Smilegate\Games\LOSTARK\Binaries\Win64\LOSTARK.exe", @"C:\Program Files (x86)\Smilegate\Games\LOSTARK");
            Install(@"D:\Ubisoft\Ubisoft Game Launcher\games\Rainbow\r.exe", @"D:\Ubisoft\Ubisoft Game Launcher\games\Rainbow");
            Install(@"C:\Nexon\Library\maplestory\appdata\MapleStory.exe", @"C:\Nexon\Library\maplestory");
            Install(@"D:\Battle.net\Overwatch\_retail_\Overwatch.exe", @"D:\Battle.net\Overwatch");
            Install(@"D:\Kakao Games\Odin\odin.exe", @"D:\Kakao Games\Odin");
            Install(@"C:\Program Files (x86)\Battle.net\Battle.net.exe", null);
            Install(@"D:\Games\Epic\launcher.exe", null);
            foreach (var exe in new[] { @"D:\Games\Epic\Single\Binaries\Win64\single.exe", @"C:\Nexon\Library\maplestory\appdata\a\MapleStory.exe",
                                        @"D:\Rockstar Games\GTA\x\y\gta.exe", @"D:\GOG Galaxy\Games\W\a\b\w.exe" })
            {
                var f = CompatDetector.GameFolders(exe);
                Check(f.Count > 0 && f.All(x => x.Length >= CompatDetector.InstallPath(exe)!.Length), exe + " -> " + string.Join("|", f));
            }
            Equal(@"D:\Games\Epic\Single", UnknownAntiCheat.InstallRoot(@"D:\Games\Epic\Single\single.exe"), "root");
            Equal(null, UnknownAntiCheat.InstallRoot(@"D:\Games\Epic\single.exe"), "a program right in the store's folder");
        });

        Test("a neighbouring game's anti-cheat in the store's folder does not block a single-player game", () =>
        {
            var d = CompatDetector.Detect(db, Fx.Exe("single.exe", @"D:\Games\Epic\Single\Binaries\Win64"),
                                          Fx.Snap(new[] { "explorer" }, paths: new[] { @"D:\Games\Epic\EasyAntiCheat", @"D:\Games\Epic\Other\EasyAntiCheat" }));
            Check(!d.Protected && d.Hits.Count == 0, string.Join("; ", d.Hits.Select(h => h.Evidence)));
            var own = CompatDetector.Detect(db, Fx.Exe("other.exe", @"D:\Games\Epic\Other\Binaries\Win64"),
                                            Fx.Snap(new[] { "explorer" }, paths: new[] { @"D:\Games\Epic\Other\EasyAntiCheat" }));
            Check(own.Protected, "the game with it is still blocked");
        });

        Test("a game right under a drive's top folder is looked at (E:\\Escape from Tarkov\\BattlEye)", () =>
        {
            Check(CompatDetector.GameFolders(@"E:\Other Game\other.exe").SequenceEqual(new[] { @"E:\Other Game" }), "folders");
            var d = CompatDetector.Detect(db, Fx.Exe("other.exe", @"E:\Other Game"), Fx.Snap(new[] { "explorer" }, paths: new[] { @"E:\Other Game\EasyAntiCheat" }));
            Check(d.Protected && d.Hits.Single().AntiCheatId == "eac", "eac");
            var s = Fx.Shipped();
            var b = CompatDetector.Detect(s, Fx.Exe("renamed.exe", @"E:\Some Shooter"), Fx.Snap(new[] { "explorer" }, paths: new[] { @"E:\Some Shooter\BattlEye" }));
            Check(b.Protected && b.Hits.Any(h => h.AntiCheatId == "battleye"), "battleye");
            Equal(@"E:\Some Shooter", UnknownAntiCheat.InstallRoot(@"E:\Some Shooter\renamed.exe"), "the folder looked in");
            Equal(null, UnknownAntiCheat.InstallRoot(@"D:\Downloads\setup.exe"), "Downloads stays shared");
            Equal(null, UnknownAntiCheat.InstallRoot(@"C:\Windows\notepad.exe"), "Windows stays shared");
        });

        Test("an anti-cheat that is only a DLL next to the game (BEClient_x64.dll, EasyAntiCheat_x64.dll)", () =>
        {
            var s = Fx.Shipped();
            var be = CompatDetector.Detect(s, Fx.Exe("other.exe", @"D:\Play\Other"), Fx.Snap(new[] { "explorer" }, paths: new[] { @"D:\Play\Other\BEClient_x64.dll" }));
            Check(be.Protected && be.Hits.Any(h => h.AntiCheatId == "battleye"), "BEClient_x64.dll");
            var eac = CompatDetector.Detect(s, Fx.Exe("other.exe", @"D:\Play\Other\Binaries\Win64"), Fx.Snap(new[] { "explorer" }, paths: new[] { @"D:\Play\Other\Binaries\Win64\EasyAntiCheat_x64.dll" }));
            Check(eac.Protected && eac.Hits.Any(h => h.AntiCheatId == "eac"), "EasyAntiCheat_x64.dll");
        });

        Test("a running program the list does not know, whose name says anti-cheat, counts", () =>
        {
            var d = CompatDetector.Detect(db, Fx.Exe("indie.exe"), Fx.Snap(new[] { "explorer", "FooAntiCheat" }));
            Check(d.Protected && d.Hits.Single() is { AntiCheatId: UnknownAntiCheat.Id, Linked: true } h && h.Evidence.Contains("FooAntiCheat"), string.Join("; ", d.Hits.Select(x => x.Evidence)));
            var listed = CompatDetector.Detect(db, Fx.Exe("indie.exe"), Fx.Snap(new[] { "explorer", "EasyAntiCheat" }));
            Check(listed.Hits.Single().AntiCheatId == "eac", "a listed one keeps its own name");
            Check(!CompatDetector.Detect(db, Fx.Exe("indie.exe"), Fx.Snap(new[] { "explorer", "Antivirus", "CheatEngineHelp" })).Protected, "other names do not");
        });

        Test("shipped list: Escape from Tarkov by name and by its folder", () =>
        {
            var s = Fx.Shipped();
            var d = CompatDetector.Detect(s, Fx.Exe("EscapeFromTarkov.exe", @"E:\Escape from Tarkov"), Fx.Snap(new[] { "explorer" }));
            Check(d.Entry?.Id == "escape-from-tarkov" && d.Protected && d.Hits.Any(h => h.AntiCheatId == "battleye"), "listed");
            Check(!CompatPolicy.Decide(CompatFeature.FrameGeneration, d, s.Revision).Allowed, "blocked");
        });
    }
}
