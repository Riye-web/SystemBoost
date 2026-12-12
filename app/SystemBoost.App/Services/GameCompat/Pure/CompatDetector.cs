// Finds the game in the list and the anti-cheat around it from a snapshot of this PC (GameCompatGuard takes it with
// read-only Windows calls). The game itself is never opened, read or changed: only its program path, the names of
// running processes and services, and whether certain files exist next to the game's program.
//
// Identification, in order (Identify):
//   1  SystemBoost's own window (the guard sees its own process id)                    -> Self
//   2  the test scene tools/bench-scene/sb_bench_scene.exe, in a bench-scene folder,
//      with no anti-cheat files around it and in no listed game's folder              -> Self
//   3  the program name in the list                                                   -> the game
//   4  the install folder from the store's layout (steamapps\common\<X>, Epic Games\<X>, Epic\<X>,
//      Riot Games\<X>, Nexon\<X>, Smilegate\<X>, STOVE\<X>, Rockstar Games\<X>, GOG Galaxy\Games\<X>,
//      Program Files (x86)\<X> for Battle.net, ...)
//      in the list's folders: a renamed program or a child process of the game         -> the game
//   5  a folder hint in the path                                                      -> the game
//   6  a launcher (built in, or the list's launchers)                                 -> Launcher
//   7  the window class                                                               -> the game
//   otherwise an unlisted game; with no program name at all, not identified.
//
// Anti-cheat and the game (Detect): a sign is "linked" (protection mode applies) when it is in the game's folder,
// the list names it for the game, or a running instance cannot be put down to another game. A running instance is
// put down to another game ONLY when the list gives the anti-cheat a PerGame scope (backed by a statement or our
// analysis, CompatDb checks scopeNote) AND a listed game that uses it is running AND the target is not that game and
// has no files of that anti-cheat. Resident anti-cheats (Vanguard, FACEIT) run whatever is played and tie only the
// games the list names them for. Anything else keeps the block: the owner's rule is that an anti-cheat counts for
// every game unless it is established that it does not.
//
// An anti-cheat the list does not know (UnknownAntiCheat, at the end of this file): a program or driver in the game's
// own folder, or a running service or driver, whose file details call it an anti-cheat counts the same way, linked.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace SystemBoost.App.Services.GameCompat;

public static class CompatDetector
{
    /// How far up from the game's program the anti-cheat files are looked for: games keep their program in
    /// Binaries\Win64 and the anti-cheat folder at the top.
    public const int MaxLevelsUp = 3;

    public const string BenchSceneExe = "sb_bench_scene.exe";

    // Folders that hold many games or programs: an anti-cheat folder in there belongs to the PC, not to this game
    // (Easy Anti-Cheat installs itself to C:\Program Files (x86)\EasyAntiCheat). A store's or publisher's folder is one
    // of them (D:\Games\Epic\<game>): the game's folder is the one below it, never the store's own.
    private static readonly HashSet<string> Containers = new(StringComparer.OrdinalIgnoreCase)
    {
        "common", "steamapps", "SteamLibrary", "Steam", "Program Files", "Program Files (x86)", "Games", "Epic Games",
        "Riot Games", "XboxGames", "WindowsApps", "Nexon", "Smilegate", "Kakao Games", "Netmarble", "NCSOFT", "PlayNC",
        "Ubisoft Game Launcher", "games", "EA Games", "Electronic Arts", "Users", "AppData", "Local", "Roaming",
        "Epic", "STOVE", "Rockstar Games", "GOG Galaxy", "GOG Games", "GOG", "Ubisoft", "Origin Games", "Battle.net",
        "Blizzard", "Amazon Games", "Wargaming.net", "Daum Games", "Pearl Abyss", "Krafton", "Neowiz",
    };

    // The folder right below one of these is a game's install folder (steamapps\common\<X>, Epic Games\<X>, ...).
    // Program Files (x86) is where Battle.net puts its games (Overwatch, Diablo IV).
    private static readonly string[] Layouts =
    {
        @"\steamapps\common\", @"\Epic Games\", @"\Riot Games\", @"\Nexon\", @"\Smilegate\", @"\Kakao Games\",
        @"\XboxGames\", @"\Ubisoft Game Launcher\games\", @"\EA Games\", @"\Electronic Arts\", @"\NCSOFT\", @"\PlayNC\",
        @"\Netmarble\", @"\Program Files (x86)\", @"\Program Files\", @"\Games\",
        @"\Epic\", @"\STOVE\", @"\Rockstar Games\", @"\GOG Games\", @"\GOG\", @"\Origin Games\", @"\Battle.net\",
        @"\Blizzard\", @"\Amazon Games\Library\", @"\Nexon\Library\", @"\Wargaming.net\", @"\Daum Games\",
        @"\Pearl Abyss\", @"\Krafton\", @"\Neowiz\",
    };

    /// Launchers every list knows: their windows are not games.
    public static readonly IReadOnlyList<LauncherInfo> BuiltInLaunchers = new[]
    {
        new LauncherInfo("steam", "Steam", new[] { "steam.exe", "steamwebhelper.exe" }),
        new LauncherInfo("epic", "Epic Games Launcher", new[] { "EpicGamesLauncher.exe", "EpicWebHelper.exe" }),
        new LauncherInfo("battlenet", "Battle.net", new[] { "Battle.net.exe", "Battle.net Launcher.exe" }),
        new LauncherInfo("riot-client", "Riot Client", new[] { "RiotClientServices.exe", "RiotClientUx.exe", "Riot Client.exe" }),
        new LauncherInfo("ea-app", "EA app", new[] { "EADesktop.exe" }),
        new LauncherInfo("ubisoft", "Ubisoft Connect", new[] { "upc.exe", "UbisoftConnect.exe" }),
        new LauncherInfo("gog", "GOG GALAXY", new[] { "GalaxyClient.exe" }),
        new LauncherInfo("stove", "STOVE", new[] { "STOVE.exe", "StoveClient.exe" }),
        new LauncherInfo("nexon-launcher", "넥슨 런처", new[] { "nexon_launcher.exe", "NexonPlug.exe" }),
        new LauncherInfo("xbox", "Xbox 앱", new[] { "XboxPcApp.exe" }),
    };

    /// The folders checked for anti-cheat files: the program's folder and up to MaxLevelsUp above it, never a
    /// drive's top folder, a folder that holds many games, or anything above the game's install folder by the
    /// stores' layouts. A game right under a drive's top folder (E:\Escape from Tarkov) has that folder checked.
    public static IReadOnlyList<string> GameFolders(string? exePath)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(exePath)) return list;
        var path = exePath.Replace('/', '\\').TrimEnd('\\');
        var install = InstallPath(path);
        var parts = path.Split('\\', StringSplitOptions.None).ToList();
        if (parts.Count < 2) return list;
        parts.RemoveAt(parts.Count - 1);   // the program file
        for (int level = 0; level <= MaxLevelsUp && parts.Count > 1; level++)
        {
            if (Containers.Contains(parts[^1]) || parts[^1].Length == 0) break;
            var folder = string.Join('\\', parts);
            list.Add(folder);
            if (install != null && string.Equals(folder, install, StringComparison.OrdinalIgnoreCase)) break;
            parts.RemoveAt(parts.Count - 1);
        }
        return list;
    }

    /// Install folder names a path lies in, by the stores' layouts, innermost layout first.
    public static IReadOnlyList<string> InstallFolders(string? exePath)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(exePath)) return list;
        var path = exePath.Replace('/', '\\');
        foreach (var layout in Layouts)
        {
            int at = path.LastIndexOf(layout, StringComparison.OrdinalIgnoreCase);
            if (at < 0) continue;
            var rest = path[(at + layout.Length)..];
            int cut = rest.IndexOf('\\');
            if (cut <= 0) continue;   // the program sits right in the layout folder: no install folder
            var name = rest[..cut];
            if (!list.Contains(name, StringComparer.OrdinalIgnoreCase)) list.Add(name);
        }
        return list;
    }

    /// The install folder itself, by the innermost store layout around the program; null outside every layout, and
    /// when the folder below the layout is itself a store's folder with no game folder below it.
    public static string? InstallPath(string exePath)
    {
        exePath = exePath.Replace('/', '\\');
        int best = -1;
        foreach (var layout in Layouts)
        {
            int at = exePath.LastIndexOf(layout, StringComparison.OrdinalIgnoreCase);
            if (at < 0) continue;
            int start = at + layout.Length, cut = exePath.IndexOf('\\', start);
            if (cut > start && start > best && !Containers.Contains(exePath[start..cut])) best = start;
        }
        return best < 0 ? null : exePath[..exePath.IndexOf('\\', best)];
    }

    public sealed record Identity(CompatIdentity Kind, GameEntry? Entry, string MatchedBy, string? LauncherName);

    public static Identity Identify(CompatDb db, GameTarget t, SystemSnapshot snap)
    {
        if (t.OwnProcess) return new(CompatIdentity.Self, null, "SystemBoost 창", null);
        if (IsBenchScene(db, t, snap)) return new(CompatIdentity.Self, null, "SystemBoost 테스트 장면", null);
        if (!string.IsNullOrEmpty(t.ExeName) && db.MatchExe(t.ExeName) is { } byExe)
            return new(CompatIdentity.Game, byExe, "실행 파일 이름", null);
        foreach (var folder in InstallFolders(t.ExePath))
            if (db.MatchFolder(folder) is { } byFolder)
                return new(CompatIdentity.Game, byFolder, "설치 폴더", null);
        if (!string.IsNullOrEmpty(t.ExePath) && db.MatchPathHint(t.ExePath) is { } byHint)
            return new(CompatIdentity.Game, byHint, "설치 경로", null);
        if (!string.IsNullOrEmpty(t.ExeName))
            foreach (var l in db.Launchers.Concat(BuiltInLaunchers))
                if (l.Exe.Any(x => string.Equals(x, t.ExeName, StringComparison.OrdinalIgnoreCase)))
                    return new(CompatIdentity.Launcher, null, "런처", l.Name);
        if (!string.IsNullOrEmpty(t.WindowClass) &&
            db.Games.FirstOrDefault(g => g.WindowClasses.Any(c => string.Equals(c, t.WindowClass, StringComparison.Ordinal))) is { } byClass)
            return new(CompatIdentity.Game, byClass, "창 종류", null);
        return new(CompatIdentity.Game, null, "", null);
    }

    /// Our own test scene: its name, in a bench-scene folder, with no anti-cheat file around it and in no listed
    /// game's install folder, so a game's program renamed to sb_bench_scene.exe stays that game.
    private static bool IsBenchScene(CompatDb db, GameTarget t, SystemSnapshot snap)
    {
        if (!string.Equals(t.ExeName, BenchSceneExe, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(t.ExePath)) return false;
        var path = t.ExePath.Replace('/', '\\');
        if (!path.Contains(@"\bench-scene\", StringComparison.OrdinalIgnoreCase)) return false;
        if (InstallFolders(path).Any(f => db.MatchFolder(f) != null) || db.MatchPathHint(path) != null) return false;
        return !AnyAntiCheatFile(db, path, snap);
    }

    private static bool AnyAntiCheatFile(CompatDb db, string? exePath, SystemSnapshot snap) =>
        GameFolders(exePath).Any(folder => db.AntiCheats.Any(ac => ac.Files.Any(f => Exists(snap, folder + "\\" + f))));

    private static bool Exists(SystemSnapshot snap, string path)
    {
        try { return snap.PathExists(path); }
        catch (Exception) { return false; }
    }

    /// Listed games running now (by program name), for putting a per-game anti-cheat down to its own game.
    public static IReadOnlyList<GameEntry> RunningGames(CompatDb db, SystemSnapshot snap) =>
        db.Games.Where(g => g.Exe.Any(x => Running(snap.Processes, x))).ToList();

    public static CompatDetection Detect(CompatDb db, GameTarget target, SystemSnapshot snap)
    {
        var id = Identify(db, target, snap);
        var entry = id.Entry;
        var hits = new List<AntiCheatHit>();
        var listed = new HashSet<string>(entry?.AntiCheat ?? Array.Empty<string>());
        var running = RunningGames(db, snap).Where(g => g.Id != entry?.Id).ToList();

        // files first: an anti-cheat with files around the target is the target's own, never another game's
        var own = new HashSet<string>();
        foreach (var folder in GameFolders(target.ExePath))
            foreach (var ac in db.AntiCheats)
                foreach (var f in ac.Files)
                    if (Exists(snap, folder + "\\" + f))
                    {
                        hits.Add(new AntiCheatHit(ac.Id, ac.Name, "게임 폴더에 있음: " + f, true));
                        own.Add(ac.Id);
                    }

        foreach (var ac in db.AntiCheats)
        {
            var evidence = new List<string>();
            foreach (var p in ac.Processes)
                if (Running(snap.Processes, p)) evidence.Add("실행 중: " + p);
            foreach (var s in ac.Services)
                if (snap.RunningServices.Contains(s)) evidence.Add("서비스 실행 중: " + s);
            if (evidence.Count == 0) continue;
            var (linked, owner) = Link(ac, listed.Contains(ac.Id) || own.Contains(ac.Id), running);
            foreach (var e in evidence)
                hits.Add(new AntiCheatHit(ac.Id, ac.Name, owner != null ? $"{e} ({owner}의 안티치트)" : e, linked, owner));
        }

        // anti-cheats the list has no name for, by what their files say about themselves
        if (id.Kind == CompatIdentity.Game)
            hits.AddRange(UnknownAntiCheat.Look(db, target, snap));

        // the list says so even when nothing runs yet (VAC lives inside Steam and shows no process of its own)
        foreach (var acId in listed)
            if (!hits.Any(h => h.AntiCheatId == acId) && db.AntiCheat(acId) is { } ac)
                hits.Add(new AntiCheatHit(ac.Id, ac.Name, "호환성 목록", true));

        // the target is identified when its program name is known; a protected entry matched by path or class counts too
        bool identified = !string.IsNullOrWhiteSpace(target.ExeName) || entry != null || id.Kind == CompatIdentity.Self;
        // a process list that could not be read hides running anti-cheats: protection mode treats it as unidentified
        if (!snap.ProcessListRead) identified = false;
        return new CompatDetection(target, entry, Dedup(hits), identified)
        {
            Kind = id.Kind, MatchedBy = id.MatchedBy, LauncherName = id.LauncherName,
            EntryExpired = entry != null && entry.ExpiredOn(snap.Today),
            Emergency = db.Emergency.Where(e => e.Game == "*" || e.Game == entry?.Id).ToList(),
            ListRead = snap.ProcessListRead,
        };
    }

    /// A running anti-cheat instance: linked to the target, or put down to another running game.
    private static (bool linked, string? owner) Link(AntiCheatInfo ac, bool ownOrListed, IReadOnlyList<GameEntry> running)
    {
        if (ownOrListed) return (true, null);
        switch (ac.Scope)
        {
            case AntiCheatScope.Resident:
                return (false, null);   // runs whatever is played: it ties only the games the list names it for
            case AntiCheatScope.PerGame:
                var owners = running.Where(g => g.AntiCheat.Contains(ac.Id)).Select(g => g.Name).ToList();
                return owners.Count > 0 ? (false, string.Join(", ", owners)) : (true, null);
            default:
                return (true, null);    // not established that it leaves other games alone: it counts
        }
    }

    /// Process names as Windows lists them: "BEService" for BEService.exe, "GameMon.des" for GameMon.des.
    public static bool Running(IReadOnlySet<string> processes, string name)
    {
        if (processes.Contains(name)) return true;
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && processes.Contains(name[..^4]);
    }

    private static IReadOnlyList<AntiCheatHit> Dedup(List<AntiCheatHit> hits)
    {
        // one line per anti-cheat: a linked sign first, the first evidence of that kind
        // an unlisted service that starts with Windows keeps a line of its own: the advice names each one
        return hits.GroupBy(h => h.StartsWithWindows ? h.AntiCheatId + "|" + h.Service : h.AntiCheatId)
                   .Select(g =>
                   {
                       bool linked = g.Any(h => h.Linked);
                       return g.OrderByDescending(h => h.Linked).First() with
                       {
                           Evidence = string.Join(", ", g.Select(h => h.Evidence).Distinct().Take(3)),
                           Linked = linked,
                           OwnerGame = linked ? null : g.First().OwnerGame,
                       };
                   })
                   .ToList();
    }
}

/// Anti-cheats the list does not name. A program or driver whose version details (description, product, company,
/// original name) or own file name say "anti-cheat" counts, linked to the game, in three places:
///   the game's own folder   programs (.exe) and drivers (.sys) up to ScanDepth folders below its install folder; also a
///                           library (.dll) whose name says so (EasyAntiCheat_x64.dll) and any file the list names for an
///                           anti-cheat (BEClient_x64.dll), which then keeps that anti-cheat's name
///   running services        and running drivers, by the file each one is registered with; one that starts with Windows
///                           says so (StartsWithWindows), as restarting the PC does not end it
///   running programs        whose own name says so and that the list does not name
/// Read-only: directory listings, the version details of files, the names of running services (the service manager's
/// list, SC_MANAGER_ENUMERATE_SERVICE) and their registered file. No process is opened. Remembered for KeepFor.
/// Left out: SystemBoost's own files, launchers (never asked for them), and in the services the anti-cheats the list
/// knows: those have their own rules (a resident one such as Vanguard ties only the games the list names it for).
public static class UnknownAntiCheat
{
    public const string Id = "unknown-anticheat";
    public const int ScanDepth = 3, MaxFolders = 400, MaxFiles = 400;
    public static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(10);

    /// A file that calls itself an anti-cheat. Where: what the reason shows (a path below the game's folder, or the service).
    public sealed record Sign(string Where, string FileName, string Says);

    /// The running services and drivers: (name, registered file). Replaced in tests; a list that cannot be read is empty.
    public static Func<IReadOnlyList<(string name, string file)>> RunningServices = DefaultServices;
    public static IReadOnlyList<(string name, string file)> DefaultServices() => ServiceList.Running();
    /// A file's version details joined, "" when it has none or cannot be read. Replaced in tests.
    public static Func<string, string> Details = ReadDetails;
    /// Whether a service or driver starts with Windows (its start type is boot, system or automatic). Replaced in tests.
    public static Func<string, bool> StartsWithWindows = ServiceList.StartsWithWindows;

    private static readonly ConcurrentDictionary<string, (DateTime at, IReadOnlyList<Sign> signs)> Folders = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, (DateTime at, Sign? sign)> Services = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, (DateTime at, bool anticheat)> Programs = new(StringComparer.OrdinalIgnoreCase);
    public static void Forget() { Folders.Clear(); Services.Clear(); Programs.Clear(); }

    /// Whether one program is an anti-cheat by what it says itself: its name, or the name and version details of its file.
    /// The boosts leave such a program alone like a listed one (ResourceManagers, StartupApps). Read-only; the list is not
    /// asked, so a launcher or a game is not meant here. `file` null or not there: the name alone decides.
    public static bool IsProgram(string? name, string? file)
    {
        if (Names(name ?? "")) return true;
        if (string.IsNullOrEmpty(file)) return false;
        if (Programs.TryGetValue(file, out var kept) && DateTime.UtcNow - kept.at < KeepFor) return kept.anticheat;
        bool yes;
        try { yes = Names(file[(file.LastIndexOfAny(new[] { '\\', '/' }) + 1)..]) || Names(Details(file)); }
        catch (Exception) { return false; }
        if (Programs.Count > 4000) Programs.Clear();
        Programs[file] = (DateTime.UtcNow, yes);
        return yes;
    }

    private static string Letters(string s) => new(s.Where(char.IsLetter).Select(char.ToLowerInvariant).ToArray());

    /// Whether a text names an anti-cheat: "Anti-Cheat", "AntiCheat", "Anti Cheat", "안티치트", "안티 치트".
    public static bool Names(string text) { var t = Letters(text); return t.Contains("anticheat") || t.Contains("안티치트"); }

    /// The listed anti-cheat a file belongs to, by its file name or by the list's name for it in the details; null: none.
    private static AntiCheatInfo? Listed(CompatDb db, string fileName, string says)
    {
        var text = Letters(says);
        return db.AntiCheats.FirstOrDefault(a => a.Processes.Concat(a.Files).Any(x => string.Equals(x, fileName, StringComparison.OrdinalIgnoreCase)))
               ?? db.AntiCheats.FirstOrDefault(a => Letters(a.Name) is { Length: >= 5 } n && text.Contains(n));
    }

    public static IEnumerable<AntiCheatHit> Look(CompatDb db, GameTarget target, SystemSnapshot snap)
    {
        var hits = new List<AntiCheatHit>();
        var listedFiles = new HashSet<string>(db.AntiCheats.SelectMany(a => a.Files.Concat(a.Processes)), StringComparer.OrdinalIgnoreCase);
        foreach (var s in InFolder(InstallRoot(target.ExePath), listedFiles).Take(3))
            hits.Add(Listed(db, s.FileName, s.Says) is { } ac
                ? new AntiCheatHit(ac.Id, ac.Name, "게임 폴더에 있음: " + s.Where, true)
                : new AntiCheatHit(Id, $"목록에 없는 안티치트({s.FileName})", $"게임 폴더에 안티치트라고 적힌 파일이 있음: {s.Where}{Quote(s.Says)}", true));
        // a look that leaves out what runs (GameCompatGuard.PerGameStandingBlock) has no processes at all
        if (snap.Processes.Count > 0)
        {
            foreach (var s in Running(db).Take(3))
            {
                bool starts;
                try { starts = StartsWithWindows(s.Where); } catch (Exception) { starts = false; }
                hits.Add(new AntiCheatHit(Id, $"목록에 없는 안티치트({s.FileName})",
                                          $"안티치트라고 적힌 서비스 실행 중: {s.Where}{Quote(s.Says)}" + (starts ? " · Windows가 켜질 때 같이 시작돼요" : ""), true)
                         { Service = s.Where, StartsWithWindows = starts });
            }
            // a program the list does not name, whose own name says anti-cheat (only names are known of what runs)
            var listedNames = AntiCheatNames.Of(db.AntiCheats);
            foreach (var p in snap.Processes.Where(p => Names(p) && !listedNames.Contains(p)).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).Take(3))
                hits.Add(new AntiCheatHit(Id, $"목록에 없는 안티치트({p})", $"안티치트라고 적힌 프로그램 실행 중: {p}", true));
        }
        return hits;
    }
    private static string Quote(string says) => says.Length == 0 ? "" : $" \"{(says.Length > 60 ? says[..60] : says)}\"";

    // Folders the game's program usually sits in, below the folder that is the game's: \Game\Binaries\Win64\game.exe
    private static readonly HashSet<string> Inner = new(StringComparer.OrdinalIgnoreCase)
    { "Win64", "Win32", "WinGDK", "x64", "x86", "bin", "bin64", "bin32", "Binaries", "Release", "Retail", "_retail_", "Game", "Client" };
    // Folders that are not a game's even when a program lies right in them
    private static readonly HashSet<string> Shared = new(StringComparer.OrdinalIgnoreCase)
    { "Desktop", "Downloads", "Documents", "Windows", "System32", "SysWOW64", "Temp", "바탕 화면", "다운로드", "문서", "ProgramData" };

    /// The folder to look in: the install folder of a store's layout (steamapps\common\X), else the program's folder,
    /// or the one above its Binaries\Win64. Null when there is none of its own (a drive's top, Downloads, a library).
    public static string? InstallRoot(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        var path = exePath.Replace('/', '\\');
        if (CompatDetector.InstallPath(path) is { } install) return install;
        var folders = CompatDetector.GameFolders(path);
        int i = 0;
        while (i + 1 < folders.Count && Inner.Contains(Last(folders[i]))) i++;
        return i < folders.Count && !Shared.Contains(Last(folders[i])) && !Inner.Contains(Last(folders[i])) ? folders[i] : null;
    }
    private static string Last(string folder) => folder[(folder.LastIndexOf('\\') + 1)..];

    /// listed: file names the list gives anti-cheats; such a file counts whatever its kind (BEClient_x64.dll).
    public static IReadOnlyList<Sign> InFolder(string? root, IReadOnlySet<string>? listed = null)
    {
        if (root == null) return Array.Empty<Sign>();
        var cacheKey = root + "|" + (listed?.Count ?? 0);
        if (Folders.TryGetValue(cacheKey, out var kept) && DateTime.UtcNow - kept.at < KeepFor) return kept.signs;
        var found = new List<Sign>();
        var own = AppContext.BaseDirectory.TrimEnd('\\', '/');
        try
        {
            var queue = new Queue<(string dir, int depth)>();
            if (Directory.Exists(root)) queue.Enqueue((root, 0));
            int folders = 0, files = 0;
            while (queue.Count > 0 && folders++ < MaxFolders && files < MaxFiles)
            {
                var (dir, depth) = queue.Dequeue();
                if (dir.StartsWith(own, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                    {
                        if (e is DirectoryInfo d)
                        {
                            if (depth < ScanDepth && (d.Attributes & FileAttributes.ReparsePoint) == 0) queue.Enqueue((d.FullName, depth + 1));
                        }
                        else if ((e.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) || e.Extension.Equals(".sys", StringComparison.OrdinalIgnoreCase)) && files++ < MaxFiles)
                        {
                            var says = Details(e.FullName);
                            if (Names(e.Name) || Names(says) || listed?.Contains(e.Name) == true) found.Add(new Sign(Path.GetRelativePath(root, e.FullName), e.Name, First(says)));
                        }
                        // other files by their name only, no details read: a DLL that says so, or a file the list names
                        else if ((e.Extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) && Names(e.Name)) || listed?.Contains(e.Name) == true)
                            found.Add(new Sign(Path.GetRelativePath(root, e.FullName), e.Name, ""));
                    }
                }
                catch (Exception) { }   // a folder that may not be listed
            }
        }
        catch (Exception) { }
        Folders[cacheKey] = (DateTime.UtcNow, found);
        return found;
    }

    private static IEnumerable<Sign> Running(CompatDb db)
    {
        IReadOnlyList<(string name, string file)> list;
        try { list = RunningServices(); } catch (Exception) { yield break; }
        foreach (var (name, file) in list)
        {
            var key = name + "|" + file;
            if (!Services.TryGetValue(key, out var kept) || DateTime.UtcNow - kept.at >= KeepFor)
            {
                Sign? sign = null;
                var fileName = file[(file.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];
                try
                {
                    var says = file.Length == 0 ? "" : Details(file);
                    if (Names(name) || Names(fileName) || Names(says)) sign = new Sign(name, fileName.Length > 0 ? fileName : name, First(says));
                }
                catch (Exception) { }
                Services[key] = kept = (DateTime.UtcNow, sign);
            }
            if (kept.sign is not { } s) continue;
            if (db.AntiCheats.Any(a => a.Services.Contains(name, StringComparer.OrdinalIgnoreCase)) || Listed(db, s.FileName, s.Says) != null) continue;
            yield return s;
        }
    }

    private static string First(string says) => says.Split('\n').FirstOrDefault(Names) ?? says.Split('\n')[0];

    private static string ReadDetails(string file)
    {
        try
        {
            var v = FileVersionInfo.GetVersionInfo(file);
            return string.Join('\n', new[] { v.FileDescription, v.ProductName, v.CompanyName, v.InternalName, v.OriginalFilename }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct());
        }
        catch (Exception) { return ""; }
    }

    /// The running services and drivers with the file each is registered with.
    private static class ServiceList
    {
        private const uint ENUMERATE = 0x0004, WIN32_AND_DRIVERS = 0x0000003B, ACTIVE = 1;

        public static IReadOnlyList<(string name, string file)> Running()
        {
            if (_last is { } l && DateTime.UtcNow - l.at < TimeSpan.FromSeconds(4)) return l.list;   // the runtime watch asks every 2 seconds
            var list = Read();
            _last = (DateTime.UtcNow, list);
            return list;
        }
        private static (DateTime at, IReadOnlyList<(string, string)> list)? _last;

        private static IReadOnlyList<(string name, string file)> Read()
        {
            var list = new List<(string, string)>();
            if (!OperatingSystem.IsWindows()) return list;
            var scm = OpenSCManagerW(null, null, ENUMERATE);
            if (scm == IntPtr.Zero) return list;
            var buf = IntPtr.Zero;
            try
            {
                // Windows gives at most 256 KB per call (ERROR_MORE_DATA and a resume point after that), so a PC with many
                // services and drivers is read in parts; a single call came back empty there.
                const int MaxBuffer = 256 * 1024, MoreData = 234;
                buf = Marshal.AllocHGlobal(MaxBuffer);
                int step = Marshal.SizeOf<ENUM_SERVICE>();
                uint resume = 0;
                for (int part = 0; part < 64; part++)
                {
                    bool ok = EnumServicesStatusExW(scm, 0, WIN32_AND_DRIVERS, ACTIVE, buf, MaxBuffer, out _, out uint n, ref resume, null);
                    bool more = !ok && Marshal.GetLastWin32Error() == MoreData;
                    if (!ok && !more) break;
                    for (int i = 0; i < n; i++)
                    {
                        var name = Marshal.PtrToStringUni(Marshal.PtrToStructure<ENUM_SERVICE>(buf + i * step).Name) ?? "";
                        if (name.Length > 0) list.Add((name, FileOf(name)));
                    }
                    if (!more) break;
                }
            }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); CloseServiceHandle(scm); }
            return list;
        }

        /// The service's Start value: 0 boot, 1 system, 2 automatic start with Windows; 3 manual and 4 off do not.
        public static bool StartsWithWindows(string name)
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name);
                return key?.GetValue("Start") is int start && start is >= 0 and <= 2;
            }
            catch (Exception) { return false; }
        }

        private static readonly ConcurrentDictionary<string, (DateTime at, string file)> Known = new(StringComparer.OrdinalIgnoreCase);
        private static string FileOf(string name)
        {
            if (!OperatingSystem.IsWindows()) return "";
            if (Known.TryGetValue(name, out var k) && DateTime.UtcNow - k.at < KeepFor) return k.file;
            string file = "";
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name);
                file = PlainPath(key?.GetValue("ImagePath") as string ?? "");
            }
            catch (Exception) { }
            Known[name] = (DateTime.UtcNow, file);
            return file;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ENUM_SERVICE { public IntPtr Name, Display; public uint Type, State, Accepted, Exit, SpecificExit, CheckPoint, WaitHint, Pid, Flags; }
        [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenSCManagerW(string? machine, string? db, uint access);
        [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool EnumServicesStatusExW(IntPtr scm, int level, uint type, uint state, IntPtr buf, uint size, out uint need, out uint n, ref uint resume, string? group);
        [DllImport("advapi32")] private static extern bool CloseServiceHandle(IntPtr h);
    }

    /// The file of a service's ImagePath: without quotes, arguments and the kernel's own prefixes; svchost: "" (shared).
    public static string PlainPath(string image)
    {
        var p = Environment.ExpandEnvironmentVariables(image.Trim());
        if (p.StartsWith('"')) p = p.IndexOf('"', 1) is > 0 and var q ? p[1..q] : p[1..];
        else if (System.Text.RegularExpressions.Regex.Match(p, @"^.*?\.(exe|sys)(?=\s|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } m) p = m.Value;
        if (p.StartsWith(@"\??\")) p = p[4..];
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (p.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) p = win + p[11..];
        else if (p.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase)) p = win + "\\" + p;
        return p.EndsWith(@"\svchost.exe", StringComparison.OrdinalIgnoreCase) ? "" : p;
    }
}
