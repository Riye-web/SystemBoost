// Protection mode, the part that looks at this PC. Every engine start goes through Check (FrameGenEngine.Start throws
// GameCompatBlockedException when it says no), and the engine's runtime watch takes a new snapshot every
// WatchSeconds while it runs. The FPS window (Overlay, FpsMeasurement), overclocking (OcConsent), per-game settings
// (IFEO priority, NVIDIA profile, driver frame limit) and '자원 분배' ask here too. Read-only throughout:
//   the game's program   window -> process id (GetWindowThreadProcessId) -> path with PROCESS_QUERY_LIMITED_INFORMATION
//                        (ResourceManagers.ImagePath, the right Task Manager uses); the window's class name
//   running processes    the names Process.GetProcesses lists (no process is opened)
//   services, drivers    the status of the names in the list (ServiceController.Status, query only)
//   files                File.Exists / Directory.Exists next to the game's program and in the stores' library folders
// Never: reading game memory, a handle with any other right to the game or to an anti-cheat, hiding anything.
//
// The list in use: the newer of the one shipped in the app and the last signed copy from the server that still
// verifies (CompatStore.LoadBest); CompatUpdater replaces it when a newer signed list arrives.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace SystemBoost.App.Services.GameCompat;

public sealed class GameCompatBlockedException : Exception
{
    public CompatDecision Decision { get; }
    public GameCompatBlockedException(CompatDecision decision) : base(decision.Reason) { Decision = decision; }
}

public static class GameCompatGuard
{
    public const string ResourceName = "SystemBoost.App.Assets.game-compat.json";
    public const int WatchSeconds = 2;

    private static readonly object Gate = new();
    private static CompatDb? _db, _shipped;
    private static string _source = "shipped";

    /// The list shipped in the app. A list that fails its checks is not used (Empty): detection alone decides then.
    public static CompatDb Shipped { get { lock (Gate) return _shipped ??= LoadShipped(); } }

    /// The list in use now.
    public static CompatDb Db
    {
        get
        {
            lock (Gate)
            {
                if (_db != null) return _db;
                var shipped = _shipped ??= LoadShipped();
                try { (_db, _source) = Store.LoadBest(shipped, CompatKey.PublicKeySpki, AppVersionText); }
                catch (Exception) { (_db, _source) = (shipped, "shipped"); }
                return _db;
            }
        }
    }

    /// "shipped" or "server".
    public static string Source { get { _ = Db; lock (Gate) return _source; } }

    /// A newer list arrived (CompatUpdater): used from the next decision on. Raised on any thread.
    public static event Action? DbChanged;

    internal static void Replace(CompatDb db)
    {
        lock (Gate)
        {
            if (_db != null && db.Revision <= _db.Revision) return;   // never back to an older list
            _db = db;
            _source = "server";
        }
        DbChanged?.Invoke();
    }

    public static CompatStore Store => new(Path.Combine(Platform.DataDir, "compat"));
    public static string AppVersionText => Updater.CurrentVersion.Split('+')[0];

    private static CompatDb LoadShipped()
    {
        var json = ShippedJson();
        return json == null ? CompatDb.Empty("the list is missing from the app") : CompatDb.Load(json);
    }

    /// The text of the list shipped in the app, null when it cannot be read. ResourceManagers.AntiCheat reads its
    /// program names from here too (AntiCheatNames.FromJson).
    public static string? ShippedJson()
    {
        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);
            if (s == null) return null;
            using var r = new StreamReader(s, Encoding.UTF8);
            return r.ReadToEnd();
        }
        catch (Exception) { return null; }
    }

    /// The game behind a window, as far as Windows shows it.
    public static GameTarget TargetOf(GameWindow w)
    {
        if (!OperatingSystem.IsWindows())
            return new GameTarget(string.IsNullOrEmpty(w.App) ? null : w.App, null, null);
        return TargetOfHwnd((IntPtr)(long)w.Id);
    }

    public static GameTarget TargetOfHwnd(IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows()) return new GameTarget(null, null, null);
        string? exe = null, path = null, cls = null;
        bool own = false;
        try
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            own = pid != 0 && pid == (uint)Environment.ProcessId;
            if (pid != 0 && !own)
            {
                path = ResourceManagers.ImagePath((int)pid);
                if (path != null) exe = Path.GetFileName(path);
                else
                {
                    using var p = Process.GetProcessById((int)pid);   // the name from the system's process list
                    exe = p.ProcessName + ".exe";
                }
            }
            var sb = new StringBuilder(256);
            if (GetClassName(hwnd, sb, sb.Capacity) > 0) cls = sb.ToString();
        }
        catch (Exception) { }
        return new GameTarget(exe, path, cls, own);
    }

    /// Running processes and the listed services that run now.
    public static SystemSnapshot Snapshot(CompatDb db)
    {
        var procs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool read = true;
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try { procs.Add(p.ProcessName); }
                catch (Exception) { }
                finally { p.Dispose(); }
            }
        }
        catch (Exception) { read = false; }
        var services = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (OperatingSystem.IsWindows())
            foreach (var name in db.AntiCheats.SelectMany(a => a.Services).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    using var sc = new System.ServiceProcess.ServiceController(name);
                    if (sc.Status is System.ServiceProcess.ServiceControllerStatus.Running or System.ServiceProcess.ServiceControllerStatus.StartPending)
                        services.Add(name);
                }
                catch (Exception) { }   // not installed
            }
        return new SystemSnapshot(procs, services, p => File.Exists(p) || Directory.Exists(p), read, DateTime.Now.ToString("yyyy-MM-dd"));
    }

    public static CompatDetection Detect(GameTarget target) => Detect(target, Db);

    private static CompatDetection Detect(GameTarget target, CompatDb db)
    {
        var d = CompatDetector.Detect(db, target, Snapshot(db));
        // an unlisted game known by its folder only: PcWideBlock looks at it again while it runs
        if (d.Entry == null && d.Protected && target.ExePath is { Length: > 0 } path && d.Hits.Any(h => h.Linked && h.Evidence.Contains("게임 폴더")))
            SeenGames[path] = 0;
        return d;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> SeenGames = new(StringComparer.OrdinalIgnoreCase);

    public static CompatDetection Detect(GameWindow w) => Detect(TargetOf(w));

    /// The decision for one engine run on this window, the user's consent for a protected game included
    /// (CompatConsent). Anything going wrong while looking says no.
    public static (CompatDetection? detection, CompatDecision decision) Check(GameWindow w, EngineRequest request)
    {
        GameTarget target;
        try { target = TargetOf(w); }
        catch (Exception) { return (null, Failed(request.Features().First())); }
        return CheckTarget(target, request);
    }

    /// The same for a target already looked up (the engine's SetMode asks for the run's own target).
    public static (CompatDetection? detection, CompatDecision decision) CheckTarget(GameTarget target, EngineRequest request)
    {
        try
        {
            var db = Db;
            var d = Detect(target, db);
            return (d, CompatConsent.Decide(request, d, db, ConsentOf(d), ConsentOff));
        }
        catch (Exception)
        {
            return (null, Failed(request.Features().First()));
        }
    }

    // ---- consent for a protected game (Pure/CompatConsent.cs): protected-consent.json in the data folder, this PC only

    public static string ConsentPath => Path.Combine(Platform.DataDir, CompatConsent.FileName);

    /// Why consent is off now (the remote switch 'protected.consent', or a switch for the whole version), null when on.
    public static string? ConsentOff => Update.RemoteSwitches.Blocked(Update.RemoteFeature.ProtectedConsent);

    /// Raised when a consent is given or withdrawn (on the caller's thread).
    public static event Action? ConsentChanged;

    /// The record for the game behind this detection, or null. An unreadable file holds none.
    public static ConsentRecord? ConsentOf(CompatDetection? d)
    {
        if (d == null || CompatConsent.GameKey(d) is not { } key) return null;
        lock (ConsentGate) return ConsentBook.Load(ConsentPath).Find(key);
    }

    /// Every game agreed to, for the lists on the pages.
    public static IReadOnlyList<ConsentRecord> Consents()
    {
        lock (ConsentGate) return ConsentBook.Load(ConsentPath).Games.ToList();
    }

    /// The user ticked the box, waited and agreed in the dialog: the game behind the target is looked at again now and
    /// its record written. Null when it holds, else why not (nothing is written then).
    /// restricted: the dialog shown was the separate one for officially restricted games (ConsentText.Strong*). A game
    /// that needs it (CompatConsent.Official) is not agreed to from the plain dialog.
    public static string? GiveConsent(GameTarget target, EngineRequest request, bool restricted = false)
    {
        try
        {
            var db = Db;
            var d = Detect(target, db);
            var (can, why) = CompatConsent.CanAsk(request, d, db, ConsentOff);
            if (!can) return why;
            if (!restricted && CompatConsent.Official(d, db).Count > 0)
                return "게임사나 안티치트 운영사가 이 게임에서 이런 프로그램을 공식적으로 제한하고 있어요. 공식 제한 게임용 동의를 다시 열어 주세요. 동의는 저장하지 않았어요.";
            if (CompatConsent.Record(d, AppVersionText, db.Revision, DateTime.Now, restricted) is not { } record) return "어떤 게임인지 확인하지 못해서 동의를 저장하지 않았어요.";
            bool ok;
            lock (ConsentGate) ok = ConsentBook.Give(ConsentPath, record);
            if (!ok) return "동의를 저장하지 못했어요. 데이터 폴더에 쓸 수 없는지 확인해 주세요.";
            ConsentChanged?.Invoke();
            return null;
        }
        catch (Exception) { return "게임과 안티치트를 다시 확인하지 못해서 동의를 저장하지 않았어요."; }
    }

    /// Takes a game's consent back. A run it opened stops at the next watch (WatchSeconds). Null when done, else why not.
    public static string? WithdrawConsent(string gameKey)
    {
        bool ok;
        lock (ConsentGate) ok = ConsentBook.Withdraw(ConsentPath, gameKey, DateTime.Now);
        ConsentChanged?.Invoke();
        return ok ? null : "철회를 저장하지 못했어요. 데이터 폴더에 쓸 수 없는지 확인해 주세요.";
    }

    private static readonly object ConsentGate = new();

    /// One feature for one target, the user's consent for that game counted (CompatConsent). Fails closed.
    public static CompatDecision Decide(CompatFeature feature, GameTarget target)
    {
        try
        {
            var db = Db;
            var d = Detect(target, db);
            return CompatConsent.DecideFeature(feature, d, db, ConsentOf(d), ConsentOff);
        }
        catch (Exception) { return Failed(feature); }
    }

    private static CompatDecision Failed(CompatFeature f) =>
        new(f, false, false, null, $"게임과 안티치트를 확인하지 못해서 {CompatText.Korean(f)}{CompatPolicy.Eul(CompatText.Korean(f))} 켜지 않았어요. 잠시 뒤 다시 시도해 주세요.", Db.Revision);

    /// For the runtime watch: null = keep running, else why it stops. A run the user's consent opened keeps running
    /// only while that consent holds (same game, same anti-cheat families, switch on, the separate consent where the list
    /// marks it officially restricted).
    /// Fails closed.
    public static string? RuntimeStop(GameTarget target, EngineRequest request)
    {
        try
        {
            var db = Db;
            var d = Detect(target, db);
            return CompatConsent.RuntimeStop(request, d, db, ConsentOf(d), ConsentOff);
        }
        catch (Exception) { return "프레임 생성을 멈췄어요. 실행 중에 게임과 안티치트를 다시 확인하지 못했어요."; }
    }

    /// A feature judged for the whole PC rather than one window (CompatPcWide has the rules).
    /// Null = allowed, else the reason. Fails closed.
    public static string? PcWideBlock(CompatFeature feature)
    {
        string what = CompatText.Korean(feature);
        try
        {
            var db = Db;
            return CompatPcWide.Block(feature, db, Snapshot(db), ResourceManagers.GamePaths.Concat(SeenGames.Keys), ConsentOf, ConsentOff);
        }
        catch (Exception)
        {
            return "실행 중인 게임과 안티치트를 확인하지 못해서 " +
                   (feature == CompatFeature.Overclock ? what + " 값은 바꾸지 않았어요." : what + CompatPolicy.Eul(what) + " 멈췄어요.");
        }
    }

    /// Any protected game (or an anti-cheat not put down to another game) runs now. Fails closed (true).
    public static bool ProtectedGameRunning() => PcWideBlock(CompatFeature.Overclock) != null;

    /// Per-game settings (IFEO priority, NVIDIA profile, driver frame limit) for a game's program, by its path or
    /// name. Null = allowed, else the reason.
    public static string? PerGameBlock(string exePathOrName)
    {
        var dec = Decide(CompatFeature.PerGameSettings, ProgramTarget(exePathOrName));
        return dec.Allowed ? null : dec.Reason;
    }

    /// The same by the list and the files next to the program only, whatever runs now: for settings already made, which
    /// must not go back just because another game's anti-cheat is running at the moment.
    public static string? PerGameStandingBlock(string exePathOrName)
    {
        try
        {
            var db = Db;
            var snap = new SystemSnapshot(new HashSet<string>(), new HashSet<string>(), p => File.Exists(p) || Directory.Exists(p), true, DateTime.Now.ToString("yyyy-MM-dd"));
            var d = CompatDetector.Detect(db, ProgramTarget(exePathOrName), snap);
            var dec = CompatConsent.DecideFeature(CompatFeature.PerGameSettings, d, db, ConsentOf(d), ConsentOff);
            return dec.Allowed ? null : dec.Reason;
        }
        catch (Exception) { return null; }
    }

    private static GameTarget ProgramTarget(string exePathOrName)
    {
        var name = Path.GetFileName(exePathOrName);
        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name += ".exe";
        return new GameTarget(name, Path.IsPathRooted(exePathOrName) ? exePathOrName : null, null);
    }

    /// Anti-cheat processes and listed game programs (name without .exe, as Windows lists them): '자원 분배',
    /// memory clean-up and other background changes leave these alone.
    public static bool IsGameOrAntiCheatProcess(string processName)
    {
        try
        {
            var db = Db;
            bool Same(string listed) => string.Equals(listed, processName, StringComparison.OrdinalIgnoreCase) ||
                                        (listed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && string.Equals(listed[..^4], processName, StringComparison.OrdinalIgnoreCase));
            return db.AntiCheats.Any(a => a.Processes.Any(Same)) || db.Games.Any(g => g.Exe.Any(Same));
        }
        catch (Exception) { return false; }
    }

    /// The stores' library folders on this PC (Steam libraries from libraryfolders.vdf, Epic, Riot, Battle.net's
    /// Program Files (x86), Nexon, Smilegate, Xbox), each one that exists. Read-only.
    public static IReadOnlyList<string> LibraryRoots()
    {
        var roots = new List<string>();
        void Add(string? p) { if (!string.IsNullOrEmpty(p) && Directory.Exists(p) && !roots.Contains(p, StringComparer.OrdinalIgnoreCase)) roots.Add(p); }
        try
        {
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            foreach (var steam in new[] { Path.Combine(pf86, "Steam"), Path.Combine(pf, "Steam") })
            {
                Add(Path.Combine(steam, "steamapps", "common"));
                var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                    foreach (var line in File.ReadLines(vdf))
                    {
                        var t = line.Trim();
                        if (!t.StartsWith("\"path\"", StringComparison.OrdinalIgnoreCase)) continue;
                        var parts = t.Split('"', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 3) Add(Path.Combine(parts[^1].Replace(@"\\", @"\"), "steamapps", "common"));
                    }
            }
            Add(Path.Combine(pf, "Epic Games"));
            Add(pf86);
            Add(pf);
            foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            {
                var r = d.RootDirectory.FullName;
                Add(Path.Combine(r, "Riot Games")); Add(Path.Combine(r, "Nexon")); Add(Path.Combine(r, "Smilegate"));
                Add(Path.Combine(r, "Smilegate", "Games")); Add(Path.Combine(r, "XboxGames")); Add(Path.Combine(r, "Games"));
                Add(Path.Combine(r, "SteamLibrary", "steamapps", "common")); Add(Path.Combine(r, "Epic Games"));
            }
        }
        catch (Exception) { }
        return roots;
    }

    public static string OsText => OperatingSystem.IsWindows() ? "Windows " + Environment.OSVersion.Version : Platform.Name;

    [DllImport("user32", SetLastError = true)] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
}
