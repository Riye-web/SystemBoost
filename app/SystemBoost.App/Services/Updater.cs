// Automatic updates for the direct-download builds (installer, portable) with Velopack.
// Releases live on GitHub Releases; CI packs them with `vpk pack` and uploads them (see build.yml).
// Two repositories (0.8.14): the public release-only repository (ReleasesRepo) and the code repository the apps
// up to 0.8.13 read (CodeRepo). Both are asked and the newer release wins, so this works before the release
// repository exists, while both carry the same release, and after the code repository turns private (then it
// answers 404, which counts as "nothing there").
//
//  - Checks 15 s after start and then every 6 hours (can be turned off in Settings).
//  - Channels (0.9.0, Services/Update/Pure/UpdateChannels.cs): 안정판 (Velopack channel "win", what 0.8.x apps read),
//    베타 ("win-beta") and 개발판 ("win-dev"), chosen in Settings. Stable is the default and reads exactly what it read before.
//  - Before anything is downloaded, the release's manifest must carry the owner's signature (Pure/UpdateManifest.cs) and
//    the feed must name the signed files. A release without a manifest is waited for, one with a wrong manifest refused.
//  - Downloads in the background (only the changed parts when a signed delta exists), then checks the package against the
//    manifest, and Authenticode in signed builds (Pure/PackageIntegrity.cs). A package that fails is deleted, never applied.
//  - Before the first download of a new version, the full package of the running version is kept in
//    <app root>\rollback with its own feed, so going back needs no download (Services/Update/StartGuard.cs offers it
//    after failed starts; Settings and a remote switch can offer it too). Otherwise the previous version comes from GitHub.
//  - Never interrupts: shows a bar; the user picks "restart now", or it is applied when the app closes.
//  - A background check that fails stays silent; errors show only after the user presses "check now".
//  - Dev builds are not Velopack installs (IsInstalled = false): this does nothing there.
//  - Settings, license key and records are outside the app folder, so updates and rollbacks keep them.
//  - SB_UPDATE_FEED (environment variable): a local folder with Velopack release files, used instead of GitHub
//    (testing an update without publishing; the same checks apply, so the folder needs signed manifests too).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SystemBoost.App.Services.Update;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace SystemBoost.App.Services;

public enum UpdateState { Unsupported, Idle, Checking, UpToDate, Downloading, Ready, Failed }

public static class Updater
{
    public const string ReleasesRepo = "https://github.com/Riye-web/SystemBoost-releases";
    public const string CodeRepo = "https://github.com/Riye-web/SystemBoost";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 1_000_000 };   // manifests only
    /// The repositories asked, in this order. Set elsewhere only by SystemBoost.UpdateFlow.Tests (a pretend GitHub).
    internal static string[] GitHubRepos = { ReleasesRepo, CodeRepo };

    private static UpdateManager? _mgr;
    private static bool _mgrTried;
    // Only for "is this an installed copy, which version": the default channel, like 0.8.x.
    private static UpdateManager? Mgr
    {
        get
        {
            if (_mgrTried) return _mgr;
            _mgrTried = true;
            try { _mgr = new UpdateManager(new GithubSource(ReleasesRepo, null, false)); }
            catch (Exception) { _mgr = null; }
            return _mgr;
        }
    }

    private static string? LocalFeed
    {
        get
        {
            var f = Environment.GetEnvironmentVariable("SB_UPDATE_FEED");
            return string.IsNullOrWhiteSpace(f) || !Directory.Exists(f.Trim()) ? null : f.Trim();
        }
    }

    private static IUpdateSource SourceFor(string repo, UpdateChannel feed) =>
        LocalFeed is { } dir ? new SimpleFileSource(new DirectoryInfo(dir)) : new GithubSource(repo, null, UpdateChannels.Prerelease(feed));

    private static IEnumerable<string> Repos => LocalFeed != null ? new[] { "local" } : GitHubRepos;

    // The manager that found the update in use; downloads and applies go through it.
    private static UpdateManager? _from;

    // Asks one source. A repository that does not exist, or has no releases, answers 404: nothing there.
    private static async Task<(UpdateInfo? info, Exception? error)> AskAsync(UpdateManager? m)
    {
        if (m == null) return (null, null);
        try { return (await m.CheckForUpdatesAsync(), null); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { return (null, null); }
        catch (Exception e) { return (null, e); }
    }

    /// Installed with the Velopack installer or portable zip (not a dev build).
    public static bool Supported { get { try { return Mgr?.IsInstalled == true; } catch (Exception) { return false; } } }
    public static bool IsPortable { get { try { return Mgr?.IsPortable == true; } catch (Exception) { return false; } } }
    public static string CurrentVersion
    {
        get
        {
            try { if (Mgr?.CurrentVersion is { } v) return v.ToString(); } catch (Exception) { }
            var a = typeof(Updater).Assembly.GetName().Version;
            return a == null ? "?" : $"{a.Major}.{a.Minor}.{a.Build}";
        }
    }

    public static UpdateState State { get; private set; } = UpdateState.Idle;
    public static string? NewVersion { get; private set; }
    public static bool NewIsDowngrade { get; private set; }
    public static string ReleaseNotes { get; private set; } = "";
    public static int Progress { get; private set; }
    public static string? Error { get; private set; }
    public static DateTime? LastCheck { get; private set; }
    /// Raised on the UI thread whenever State / Progress changes.
    public static event Action? Changed;

    private static UpdateInfo? _info;
    private static readonly SemaphoreSlim Busy = new(1, 1);
    private static Timer? _timer;
    private static bool _userAsked;

    public static UpdateFiles Files => new(Path.Combine(Platform.DataDir, "update"));

    /// What signed manifests have taught this PC: the lowest version still allowed, retired keys.
    private static UpdateTrust Trust
    {
        get { var t = Files.Load<UpdateTrust>("trust.json"); return t is { MinVersion: not null, Retired: not null } ? t : UpdateTrust.Fresh; }
    }

    private static void Learn(UpdateTrust was, UpdateTrust now)
    {
        if (ReferenceEquals(was, now)) return;
        try { Files.Save("trust.json", now); Files.Log("trust", $"가장 낮은 허용 버전 {UpdateTrust.Floor(now)}, 그만 쓰는 서명 열쇠 {now.Retired.Count}개"); } catch (Exception) { }
    }

    // ------------------------------------------------------------ settings (update.json; 0.8.x reads "Auto" only)
    private static string PrefsFile => Path.Combine(Platform.DataDir, "update.json");
    public static UpdatePrefs Prefs
    {
        get { try { return File.Exists(PrefsFile) ? JsonSerializer.Deserialize<UpdatePrefs>(File.ReadAllText(PrefsFile)) ?? new UpdatePrefs() : new UpdatePrefs(); } catch (Exception) { return new UpdatePrefs(); } }
        private set { try { File.WriteAllText(PrefsFile, JsonSerializer.Serialize(value)); } catch (Exception) { } }
    }

    public static bool AutoCheck
    {
        get => Prefs.Auto;
        set
        {
            Prefs = Prefs with { Auto = value };
            if (value) Start(); else { _timer?.Dispose(); _timer = null; }
        }
    }

    public static UpdateChannel Channel => Prefs.ChannelValue;

    /// Settings: picks a channel. downgradeNow (only when stepping down from the installed version's channel): the
    /// next check installs that channel's newest version even when it is older (full download).
    public static void SetChannel(UpdateChannel c, bool downgradeNow)
    {
        var plan = UpdateChannels.PlanSwitch(CurrentVersion, c);
        Prefs = Prefs with { Channel = UpdateChannels.Key(c), DowngradeOnce = downgradeNow && plan.StepsDown };
        Files.Log("channel", UpdateChannels.Label(c) + (downgradeNow && plan.StepsDown ? " (지금 되돌리기)" : ""));
        if (State is UpdateState.UpToDate or UpdateState.Failed) Set(UpdateState.Idle);
    }

    /// Call once at app start.
    public static void Start()
    {
        if (!Supported) { State = UpdateState.Unsupported; return; }
        if (!AutoCheck || _timer != null) return;
        _timer = new Timer(_ => _ = CheckAndDownloadAsync(), null, TimeSpan.FromSeconds(15), TimeSpan.FromHours(6));
    }

    /// Checks GitHub Releases on the chosen channel's feeds; if a newer version exists, downloads and checks it.
    /// userAsked: the user pressed "check now", so a failure is shown instead of ignored.
    public static async Task CheckAndDownloadAsync(bool userAsked = false)
    {
        if (!Supported) { Set(UpdateState.Unsupported); return; }
        if (State is UpdateState.Ready) return;                       // already downloaded, waiting for restart
        if (userAsked) _userAsked = true;                             // also covers a check already running
        if (!await Busy.WaitAsync(0)) return;
        try
        {
            Error = null;
            Set(UpdateState.Checking);
            var prefs = Prefs;
            var chosen = prefs.ChannelValue;
            bool downgrade = prefs.DowngradeOnce && UpdateChannels.PlanSwitch(CurrentVersion, chosen).StepsDown;
            var feeds = downgrade ? new[] { chosen } : UpdateChannels.Feeds(chosen).ToArray();
            var found = new List<(UpdateInfo Info, UpdateManager From, string Feed)>();
            Exception? lastError = null;
            foreach (var feed in feeds)
                foreach (var repo in Repos)
                {
                    UpdateManager m;
                    try
                    {
                        m = new UpdateManager(SourceFor(repo, feed), new UpdateOptions
                        {
                            ExplicitChannel = UpdateChannels.FeedName(feed),
                            AllowVersionDowngrade = downgrade,
                        });
                    }
                    catch (Exception e) { lastError = e; continue; }
                    var (info, error) = await AskAsync(m);
                    if (error != null) { lastError = error; continue; }
                    if (info == null) continue;
                    var v = info.TargetFullRelease.Version.ToString();
                    if (!downgrade && prefs.Skips(v)) { Files.Log("skip", $"{v}: 이 PC에서 되돌린 버전이라 건너뛰었어요"); continue; }
                    found.Add((info, m, UpdateChannels.FeedName(feed)));
                }
            LastCheck = DateTime.Now;
            // the newest one the owner signed (Velopack gives the newest of each repository and feed)
            Accepted? best = null; UpdateManager? bestFrom = null;
            string? waiting = null, refused = null;
            foreach (var (info, m, feed) in found.OrderByDescending(x => x.Info.TargetFullRelease.Version))
            {
                var (ok, outcome, message) = await AcceptAsync(info, feed, downgrade ? UpdateIntent.GoBack : UpdateIntent.Update);
                if (ok != null) { (best, bestFrom) = (ok, m); break; }
                if (outcome == ManifestOutcome.Missing) waiting ??= message; else refused ??= message;
            }
            if (best == null)
            {
                if (refused != null) { Error = refused; Set(UpdateState.Failed); return; }   // shown even after a background check: the person should know
                if (waiting != null) { Error = waiting; Set(_userAsked ? UpdateState.Failed : UpdateState.Idle); return; }
                if (lastError != null) throw lastError;   // a repository could not be asked: unknown, not "up to date"
                if (downgrade) Prefs = Prefs with { DowngradeOnce = false };
                Set(UpdateState.UpToDate);
                return;
            }
            NewVersion = best.Info.TargetFullRelease.Version.ToString();
            NewIsDowngrade = best.Info.IsDowngrade;
            ReleaseNotes = best.Info.TargetFullRelease.NotesMarkdown ?? "";
            Progress = 0;
            Set(UpdateState.Downloading);
            KeepCurrentPackage();
            var verdict = await DownloadAndVerifyAsync(bestFrom!, best, p => { Progress = p; Set(UpdateState.Downloading); });
            Files.Log(verdict.Ok ? "download" : "refused", verdict.Log);
            if (!verdict.Ok) { Error = verdict.UserMessage; Set(UpdateState.Failed); return; }   // shown, as above
            _info = best.Info; _from = bestFrom;   // only now: nothing unchecked can be applied
            if (downgrade) Prefs = Prefs with { DowngradeOnce = false };
            Set(UpdateState.Ready);
        }
        catch (Exception e)
        {
            Files.Log("error", e.GetType().Name + ": " + e.Message);
            if (!_userAsked) { Set(UpdateState.Idle); return; }
            Error = e is HttpRequestException ? "업데이트 서버에 연결하지 못했어요" : "업데이트를 확인하지 못했어요";
            Set(UpdateState.Failed);
        }
        finally { _userAsked = false; Busy.Release(); }
    }

    /// Restarts into the new version now. Call the app's own shutdown first (frame generation, resource limits).
    public static void ApplyAndRestart()
    {
        if (State != UpdateState.Ready || _info == null) return;
        _applied = true;
        Files.Log("apply", $"{CurrentVersion} -> {_info.TargetFullRelease.Version} (지금 다시 시작)");
        (_from ?? Mgr)!.ApplyUpdatesAndRestart(_info.TargetFullRelease);
    }

    private static bool _applied;
    /// Called when the app closes: a downloaded update is applied after exit, without restarting.
    public static void ApplyOnExit()
    {
        if (_applied || State != UpdateState.Ready || _info == null) return;
        _applied = true;
        try
        {
            Files.Log("apply", $"{CurrentVersion} -> {_info.TargetFullRelease.Version} (앱을 끌 때)");
            (_from ?? Mgr)!.WaitExitThenApplyUpdates(_info.TargetFullRelease, true, false);
        }
        catch (Exception) { }
    }

    // ------------------------------------------------------------ integrity
    private static string? PackagePath(VelopackAsset a)
    {
        try { return Path.Combine(VelopackLocator.Current.PackagesDir ?? throw new DirectoryNotFoundException(), a.FileName); } catch (Exception) { return null; }
    }

    private static void DeleteDownloaded(VelopackAsset a)
    {
        try { if (PackagePath(a) is { } p && File.Exists(p)) File.Delete(p); } catch (Exception) { }
    }

    /// The release's signed manifest, null when it has none yet. A failure to read one that is there throws.
    private static async Task<string?> ManifestTextAsync(VelopackAsset a)
    {
        var name = UpdateManifest.AssetName(a.Version.ToString());
        if (LocalFeed is { } dir)
        {
            var f = Path.Combine(dir, name);
            return File.Exists(f) ? await File.ReadAllTextAsync(f) : null;
        }
        var url = ReleaseOf.Get(a)?.Assets?.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))?.BrowserDownloadUrl;
        return string.IsNullOrEmpty(url) ? null : await Http.GetStringAsync(url);
    }

    /// An update whose files are the signed ones; Info has the deltas only when every one of them is signed.
    private sealed record Accepted(UpdateInfo Info, UpdateManifest Manifest, int Deltas);

    /// Before any download: the signature, the version and channel rules, and the feed against the manifest.
    private static async Task<(Accepted? ok, ManifestOutcome outcome, string? message)> AcceptAsync(UpdateInfo info, string feed, UpdateIntent intent)
    {
        var a = info.TargetFullRelease;
        var trust = Trust;
        var r = ManifestCheck.Decide(await ManifestTextAsync(a), a.Version.ToString(), feed, CurrentVersion, intent, trust, UpdateKeys.Current, UpdateKeys.Next);
        Files.Log(r.Ok ? "manifest" : r.Outcome == ManifestOutcome.Missing ? "waiting" : "refused", r.Log);
        if (!r.Ok) return (null, r.Outcome, r.UserMessage);
        if (PackageIntegrity.FeedProblem(r.Manifest!, Feed(a)) is { } bad) { Files.Log("refused", bad.Log); return (null, ManifestOutcome.Unreadable, bad.UserMessage); }
        Learn(trust, r.Trust);
        var deltas = info.DeltasToTarget ?? Array.Empty<VelopackAsset>();
        bool useDeltas = !info.IsDowngrade && PackageIntegrity.DeltasSigned(r.Manifest!, deltas.Select(Feed).ToList());
        return (new Accepted(useDeltas ? info : new UpdateInfo(a, info.IsDowngrade), r.Manifest!, useDeltas ? deltas.Length : 0), r.Outcome, null);
    }

    private static FeedFile Feed(VelopackAsset a) => new(a.FileName, a.SHA256, a.Size);

    /// Downloads an accepted update and checks the file; one that fails is deleted.
    private static async Task<IntegrityVerdict> DownloadAndVerifyAsync(UpdateManager m, Accepted u, Action<int> progress)
    {
        await m.DownloadUpdatesAsync(u.Info, progress);
        var a = u.Info.TargetFullRelease;
        var path = PackagePath(a);
        if (path == null || !File.Exists(path))
            return new IntegrityVerdict(false, $"{a.FileName}: 받은 파일이 없어요", "받은 업데이트 파일을 찾지 못했어요. 다음에 다시 받을게요.");
        IntegrityVerdict v;
        try { v = PackageIntegrity.Decide(u.Manifest, a.FileName, PackageIntegrity.FileSha256(path), new FileInfo(path).Length, u.Deltas, ProgramSignatures(path)); }
        catch (Exception) { DeleteDownloaded(a); throw; }
        if (!v.Ok) DeleteDownloaded(a);
        return v;
    }

    private static List<(string, SignatureCheck)> ProgramSignatures(string package) =>
        SignedBuild.Enforced && OperatingSystem.IsWindows()
            ? Authenticode.CheckPackage(package, Path.Combine(Path.GetTempPath(), "sb-verify-" + Guid.NewGuid().ToString("N")),
                                        Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "SystemBoost.exe"))
            : new List<(string, SignatureCheck)>();

    // ------------------------------------------------------------ rollback
    /// <app root>\rollback: the full package of the version that ran before the last update, plus a feed for it.
    public static string? RollbackDir
    {
        get { try { return Path.Combine(VelopackLocator.Current.RootAppDir ?? throw new DirectoryNotFoundException(), "rollback"); } catch (Exception) { return null; } }
    }

    /// The version kept in RollbackDir, or null.
    public static string? KeptVersion
    {
        get
        {
            try
            {
                var dir = RollbackDir;
                var feed = dir == null ? null : Path.Combine(dir, "releases.win.json");
                if (feed == null || !File.Exists(feed)) return null;
                var a = VelopackAssetFeed.FromJson(File.ReadAllText(feed)).Assets?.FirstOrDefault();
                return a != null && File.Exists(Path.Combine(dir!, a.FileName)) ? a.Version.ToString() : null;
            }
            catch (Exception) { return null; }
        }
    }

    // Copies the running version's full package aside before a newer one replaces it in the packages folder.
    private static void KeepCurrentPackage()
    {
        try
        {
            var loc = VelopackLocator.Current;
            var cur = loc.GetLatestLocalFullPackage();
            if (cur == null || !string.Equals(cur.Version.ToString(), CurrentVersion, StringComparison.OrdinalIgnoreCase)) return;
            if (string.Equals(KeptVersion, CurrentVersion, StringComparison.OrdinalIgnoreCase)) return;
            if (loc.PackagesDir is not { } pkgs) return;
            var src = Path.Combine(pkgs, cur.FileName);
            var dir = RollbackDir;
            if (dir == null || !File.Exists(src)) return;
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.GetFiles(dir)) File.Delete(old);
            var dest = Path.Combine(dir, cur.FileName);
            File.Copy(src, dest + ".partial", true);
            File.Move(dest + ".partial", dest, true);
            string sha256, sha1;
            using (var s = File.OpenRead(dest)) sha256 = Convert.ToHexString(SHA256.HashData(s));
            using (var s = File.OpenRead(dest)) sha1 = Convert.ToHexString(SHA1.HashData(s));
            var feed = new { Assets = new[] { new { PackageId = cur.PackageId, Version = cur.Version.ToString(), Type = "Full",
                                                    FileName = cur.FileName, SHA1 = sha1, SHA256 = sha256, Size = new FileInfo(dest).Length } } };
            File.WriteAllText(Path.Combine(dir, "releases.win.json"), JsonSerializer.Serialize(feed));
            Files.Log("keep", $"{cur.Version}: 되돌리기용 패키지를 보관했어요");
        }
        catch (Exception e) { Files.Log("keep", "되돌리기용 패키지를 보관하지 못했어요: " + e.GetType().Name); }
    }

    /// The version a rollback would go back to: the remote switch's choice, else the kept package, else the version
    /// that ran before this one (StartGuard), else null.
    public static string? RollbackTarget()
    {
        var cur = CurrentVersion;
        var floor = UpdateTrust.Floor(Trust);
        string? Older(string? v) => v != null && AppVersionOrder.Compare(v, cur) < 0 && AppVersionOrder.Compare(v, floor) >= 0 ? v : null;
        return Older(RemoteSwitches.View.RollbackTo) ?? Older(KeptVersion) ?? Older(StartGuard.PreviousVersion);
    }

    /// What going back to `target` changes, for the question before it. Apps before 0.9.0 cannot skip one version, so their
    /// automatic check is turned off; it stays off until the person turns it on there.
    public static string RollbackEffect(string target) => TurnsAutoOff(target)
        ? $"{target}에서는 자동 업데이트 확인이 꺼져요. 그대로 두면 고친 새 버전도 받지 않아요. 새 버전이 나왔다는 소식을 보면 설정의 '업데이트'에서 " +
          "'새 버전을 자동으로 확인하고 미리 받아 두기'를 다시 켜 주세요. 바로 켜면 되돌리기 전의 버전을 다시 받아요."
        : "되돌린 뒤에는 이 버전을 자동으로 다시 받지 않고, 더 새 버전이 나오면 받아요.";

    private static bool TurnsAutoOff(string target) => AppVersionOrder.Compare(target, "0.9.0") < 0;

    /// Goes back to `target` and restarts into it. Only a person's choice calls this (the question after failed starts,
    /// the button in Settings); a remote switch can suggest a version, never install one. Returns an error text when it could not (then nothing changed);
    /// on success the app exits. Settings and records stay where they are.
    public static async Task<string?> RollbackAsync(string target, string why, Action<int>? progress = null, Action? beforeRestart = null)
    {
        if (!Supported) return "이 버전은 자동 업데이트를 쓰지 않아서 되돌릴 수 없어요. 다운로드 페이지에서 이전 버전을 받아 주세요.";
        var from = CurrentVersion;
        if (AppVersionOrder.Compare(target, from) >= 0) return "되돌릴 버전이 지금 버전보다 새로워요.";
        if (AppVersionOrder.Compare(target, UpdateTrust.Floor(Trust)) < 0) return $"{target}은(는) 이제 설치할 수 없는 오래된 버전이에요.";
        await Busy.WaitAsync();
        try
        {
            var tries = new List<(string what, IUpdateSource src, string channel)>();
            const string mine = "보관한 패키지";   // the package this PC installed and kept; its own feed has its hash, no manifest needed
            if (string.Equals(KeptVersion, target, StringComparison.OrdinalIgnoreCase) && RollbackDir is { } kept)
                tries.Add((mine, new PinnedSource(new SimpleFileSource(new DirectoryInfo(kept)), target), "win"));
            var tch = UpdateChannels.OfVersion(target);
            foreach (var repo in Repos)
                tries.Add((repo == "local" ? "로컬 폴더" : "GitHub", new PinnedSource(SourceFor(repo, tch), target), UpdateChannels.FeedName(tch)));
            string last = "이전 버전을 찾지 못했어요.";
            foreach (var (what, src, channel) in tries)
            {
                try
                {
                    var m = new UpdateManager(src, new UpdateOptions { ExplicitChannel = channel, AllowVersionDowngrade = true });
                    var info = await m.CheckForUpdatesAsync();
                    if (info == null || !string.Equals(info.TargetFullRelease.Version.ToString(), target, StringComparison.OrdinalIgnoreCase))
                    { last = $"{what}에 {target}이 없어요."; continue; }
                    var a = info.TargetFullRelease;
                    Accepted? accepted; string? no = null;
                    if (what == mine) accepted = new Accepted(new UpdateInfo(a, true), new UpdateManifest(target, channel, "", "0.0.0", new[] { new SignedFile(a.FileName, "full", a.Size, a.SHA256 ?? "") }), 0);
                    else (accepted, _, no) = await AcceptAsync(info, channel, UpdateIntent.GoBack);
                    if (accepted == null) { last = no ?? "확인 실패"; continue; }
                    var verdict = await DownloadAndVerifyAsync(m, accepted, p => progress?.Invoke(p));
                    Files.Log(verdict.Ok ? "rollback-download" : "refused", $"{what}: {verdict.Log}");
                    if (!verdict.Ok) { last = verdict.UserMessage ?? "확인 실패"; continue; }
                    // The version going back to must not update straight back into this one. Apps before 0.9.0 do not
                    // know SkipVersion, so their automatic check is turned off (they read "Auto"); Settings turns it on.
                    var older = TurnsAutoOff(target);
                    var p0 = Prefs;
                    Prefs = p0 with { SkipVersion = from, SkipReason = why, DowngradeOnce = false, Auto = !older && p0.Auto };
                    StartGuard.NoteRollback(from);
                    Files.Log("rollback", $"{from} -> {target} ({what}, {why})" + (older ? ", 자동 확인 끔" : ""));
                    _applied = true;
                    beforeRestart?.Invoke();   // the app's own shutdown: engine, limits and boosts go back first
                    m.ApplyUpdatesAndRestart(info.TargetFullRelease);
                    return null;
                }
                catch (Exception e) { last = $"{what}에서 받지 못했어요 ({e.GetType().Name})."; Files.Log("rollback-error", last + " " + e.Message); }
            }
            return last;
        }
        finally { Busy.Release(); }
    }

    /// Settings: lets the version rolled back from be installed again.
    public static void ClearSkip() { Prefs = Prefs with { SkipVersion = null, SkipReason = null }; }

    private static void Set(UpdateState s)
    {
        State = s;
        try { Avalonia.Threading.Dispatcher.UIThread.Post(() => Changed?.Invoke()); } catch (Exception) { }
    }
}
