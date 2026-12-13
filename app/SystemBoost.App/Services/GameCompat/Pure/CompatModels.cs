// Game compatibility (protection mode): the types shared by the list (CompatDb), the detection (CompatDetector) and
// the decision (CompatPolicy). Pure: no Avalonia, no Windows calls, so app/SystemBoost.GameCompat.Tests runs them.
using System;
using System.Collections.Generic;
using System.Linq;

namespace SystemBoost.App.Services.GameCompat;

/// The five statuses of a game or of one feature in a game. Only OfficiallyAllowed ever lets frame generation or
/// upscaling run where an anti-cheat is involved, and it needs an official statement (CompatDb checks the source).
public enum CompatStatus { OfficiallyAllowed, OfficiallyRestricted, UnderReview, PolicyUnknown, NotRecommended }

/// Every SystemBoost feature protection mode decides on, each with its own rule (CompatFeatures says which kind of
/// feature it is and why). The last four names are those of the first list format; they stay readable as aliases
/// (DxgiCapture = ScreenCapture, FpsOverlay = Overlay, GameBoost = WindowsOptimization, Monitoring = CpuMonitoring).
public enum CompatFeature
{
    FrameGeneration, Upscaling, ScreenCapture, Overlay, FpsMeasurement, TemperatureMonitoring, CpuMonitoring,
    GpuMonitoring, WindowsOptimization, PerGameSettings, SettingsRecommendation, Overclock,
    DxgiCapture = ScreenCapture, FpsOverlay = Overlay, GameBoost = WindowsOptimization, Monitoring = CpuMonitoring,
}

/// What the window in front (or the chosen one) is: a game (listed or not), a launcher, or SystemBoost's own
/// window or test scene.
public enum CompatIdentity { Unknown, Game, Launcher, Self }

/// How far an anti-cheat reaches. Resident: runs from PC start whatever is played (Vanguard, FACEIT); running alone
/// it says nothing about the game in front. PerGame: started by its game and tied to that game's process, which the
/// list must back with a statement or an analysis (ScopeNote); only then does an instance that belongs to ANOTHER
/// running game leave an unrelated game alone. Unknown: any instance that runs counts for every game.
public enum AntiCheatScope { Unknown, PerGame, Resident }

public static class CompatText
{
    public static string Korean(CompatStatus s) => s switch
    {
        CompatStatus.OfficiallyAllowed => "공식 허용 확인",
        CompatStatus.OfficiallyRestricted => "공식 제한 확인",
        CompatStatus.UnderReview => "호환성 검증 중",
        CompatStatus.PolicyUnknown => "정책 미확인",
        _ => "사용 비권장",
    };

    public static string Code(CompatStatus s) => s switch
    {
        CompatStatus.OfficiallyAllowed => "allowed",
        CompatStatus.OfficiallyRestricted => "restricted",
        CompatStatus.UnderReview => "reviewing",
        CompatStatus.PolicyUnknown => "unknown",
        _ => "notRecommended",
    };

    public static bool TryParseStatus(string? code, out CompatStatus s)
    {
        switch (code)
        {
            case "allowed": s = CompatStatus.OfficiallyAllowed; return true;
            case "restricted": s = CompatStatus.OfficiallyRestricted; return true;
            case "reviewing": s = CompatStatus.UnderReview; return true;
            case "unknown": s = CompatStatus.PolicyUnknown; return true;
            case "notRecommended": s = CompatStatus.NotRecommended; return true;
            default: s = CompatStatus.PolicyUnknown; return false;
        }
    }

    public static string Korean(CompatFeature f) => f switch
    {
        CompatFeature.FrameGeneration => "프레임 생성",
        CompatFeature.Upscaling => "업스케일",
        CompatFeature.ScreenCapture => "화면 캡처",
        CompatFeature.Overlay => "FPS 표시 창",
        CompatFeature.FpsMeasurement => "FPS 측정",
        CompatFeature.TemperatureMonitoring => "온도 모니터링",
        CompatFeature.CpuMonitoring => "CPU 모니터링",
        CompatFeature.GpuMonitoring => "GPU 모니터링",
        CompatFeature.WindowsOptimization => "Windows 최적화",
        CompatFeature.PerGameSettings => "게임별 설정",
        CompatFeature.SettingsRecommendation => "게임 설정 추천",
        _ => "오버클럭·언더볼트",
    };

    public static string Code(CompatFeature f) => f switch
    {
        CompatFeature.FrameGeneration => "frameGeneration",
        CompatFeature.Upscaling => "upscaling",
        CompatFeature.ScreenCapture => "screenCapture",
        CompatFeature.Overlay => "overlay",
        CompatFeature.FpsMeasurement => "fpsMeasurement",
        CompatFeature.TemperatureMonitoring => "temperatureMonitoring",
        CompatFeature.CpuMonitoring => "cpuMonitoring",
        CompatFeature.GpuMonitoring => "gpuMonitoring",
        CompatFeature.WindowsOptimization => "windowsOptimization",
        CompatFeature.PerGameSettings => "perGameSettings",
        CompatFeature.SettingsRecommendation => "settingsRecommendation",
        _ => "overclock",
    };

    /// The twelve features once each (the enum's aliases left out), in the order the pages list them.
    public static IReadOnlyList<CompatFeature> All { get; } = new[]
    {
        CompatFeature.FrameGeneration, CompatFeature.Upscaling, CompatFeature.ScreenCapture, CompatFeature.Overlay,
        CompatFeature.FpsMeasurement, CompatFeature.TemperatureMonitoring, CompatFeature.CpuMonitoring,
        CompatFeature.GpuMonitoring, CompatFeature.WindowsOptimization, CompatFeature.PerGameSettings,
        CompatFeature.SettingsRecommendation, CompatFeature.Overclock,
    };

    /// A feature code, also the first format's names (dxgiCapture, fpsOverlay, gameBoost, monitoring).
    public static bool TryParseFeature(string? code, out CompatFeature f)
    {
        foreach (var v in All)
            if (Code(v) == code) { f = v; return true; }
        switch (code)
        {
            case "dxgiCapture": f = CompatFeature.ScreenCapture; return true;
            case "fpsOverlay": f = CompatFeature.Overlay; return true;
            case "gameBoost": f = CompatFeature.WindowsOptimization; return true;
            case "monitoring": f = CompatFeature.CpuMonitoring; return true;
        }
        f = CompatFeature.CpuMonitoring;
        return false;
    }
}

/// Where a status comes from. Official = the game company's or the anti-cheat vendor's own page.
public sealed record PolicySource(string Url, string Checked, bool Official, string Note);

/// An anti-cheat and how it is recognised without touching any game: process names (as Windows lists them,
/// with .exe or the vendor's own extension), service or driver names (read-only status), and files or folders
/// next to a game's program (existence only). Scope: see AntiCheatScope; ScopeNote says what a PerGame scope rests
/// on (an official statement in ScopeSources, or our own analysis of how the vendor starts it).
public sealed record AntiCheatInfo(string Id, string Name, bool Resident, IReadOnlyList<string> Processes,
                                   IReadOnlyList<string> Services, IReadOnlyList<string> Files, CompatStatus Status,
                                   IReadOnlyList<PolicySource> Sources)
{
    public AntiCheatScope Scope { get; init; } = Resident ? AntiCheatScope.Resident : AntiCheatScope.Unknown;
    public string ScopeNote { get; init; } = "";
    public IReadOnlyList<PolicySource> ScopeSources { get; init; } = Array.Empty<PolicySource>();
}

public sealed record GameEntry(string Id, string Name, IReadOnlyList<string> Exe, IReadOnlyList<string> PathHints,
                               IReadOnlyList<string> WindowClasses, IReadOnlyList<string> AntiCheat, bool Protected,
                               CompatStatus Status, string Checked, IReadOnlyList<PolicySource> Sources, string Notes,
                               IReadOnlyDictionary<CompatFeature, CompatStatus> Features)
{
    /// Install folder names as the stores lay them out (steamapps\common\<name>, Epic Games\<name>, Riot Games\<name>,
    /// Nexon\<name>, ...): a renamed or unlisted program inside one of them is still this game.
    public IReadOnlyList<string> Folders { get; init; } = Array.Empty<string>();
    /// yyyy-MM-dd after which the entry no longer counts as checked (format 2). Empty: format 1, no end.
    public string ValidUntil { get; init; } = "";
    public IReadOnlyDictionary<CompatFeature, string> FeatureNotes { get; init; } = new Dictionary<CompatFeature, string>();

    /// The status of one feature in this game: its own rule when the list has one, else the game's.
    public CompatStatus StatusFor(CompatFeature f) => Features.TryGetValue(f, out var s) ? s : Status;

    /// The entry's check ran out on this day (yyyy-MM-dd). Never expired without a date to compare.
    public bool ExpiredOn(string? today) =>
        ValidUntil.Length > 0 && !string.IsNullOrEmpty(today) && string.CompareOrdinal(today, ValidUntil) > 0;
}

/// A launcher, not a game (Steam, Epic Games Launcher, Battle.net, Riot Client, ...). Frame generation over a
/// launcher's window does nothing useful and the game it starts runs as its own process with its own window.
public sealed record LauncherInfo(string Id, string Name, IReadOnlyList<string> Exe);

/// An immediate block from the signed list: one feature or every risky one ("*"), in one game or all ("*").
/// Always wins, even over an official allowance. From: yyyy-MM-dd it took effect.
public sealed record EmergencyBlock(string Id, string Game, string Feature, string Reason, string From)
{
    public bool Covers(CompatFeature f, string? gameId) =>
        (Game == "*" || (gameId != null && Game == gameId)) &&
        (Feature == "*" ? CompatFeatures.Risky(f)
                        : CompatText.TryParseFeature(Feature, out var g) && g == f);
}

/// The window frame generation would attach to, as far as Windows shows it without opening the game for anything
/// but its path (PROCESS_QUERY_LIMITED_INFORMATION). Null where unknown. Never sent anywhere.
/// OwnProcess: the window belongs to SystemBoost itself.
public sealed record GameTarget(string? ExeName, string? ExePath, string? WindowClass, bool OwnProcess = false);

/// What runs on this PC right now. Process and service names compare without case. PathExists answers
/// File.Exists || Directory.Exists for a full path. ProcessListRead false: the list could not be read.
/// Today: yyyy-MM-dd for the list's validity dates (null: no entry expires in this look).
public sealed record SystemSnapshot(IReadOnlySet<string> Processes, IReadOnlySet<string> RunningServices,
                                    Func<string, bool> PathExists, bool ProcessListRead = true, string? Today = null)
{
    public static SystemSnapshot Empty => new(new HashSet<string>(), new HashSet<string>(), _ => false);
}

/// One sign of an anti-cheat. Linked: tied to this game (its folder, its list entry, or an anti-cheat that is not
/// shown to belong to another game). OwnerGame: the running game an unlinked per-game anti-cheat was put down to.
/// Service: the running service or driver this sign is, when it is one the list does not name. StartsWithWindows: that
/// service starts with Windows, so neither closing a game nor restarting the PC ends it.
public sealed record AntiCheatHit(string AntiCheatId, string Name, string Evidence, bool Linked, string? OwnerGame = null)
{
    public string? Service { get; init; }
    public bool StartsWithWindows { get; init; }
}

public sealed record CompatDetection(GameTarget Target, GameEntry? Entry, IReadOnlyList<AntiCheatHit> Hits, bool Identified)
{
    public CompatIdentity Kind { get; init; } = CompatIdentity.Game;
    /// How the entry or identity was found ("실행 파일 이름", "설치 폴더", ...); empty for an unlisted game.
    public string MatchedBy { get; init; } = "";
    public string? LauncherName { get; init; }
    /// The entry's validity ran out: an official allowance in it no longer counts.
    public bool EntryExpired { get; init; }
    /// The list's emergency blocks that apply to this target (any feature).
    public IReadOnlyList<EmergencyBlock> Emergency { get; init; } = Array.Empty<EmergencyBlock>();
    /// The process list was read; false hides running anti-cheats, so the pc-wide checks fail closed.
    public bool ListRead { get; init; } = true;

    /// Protection mode applies: the list marks the game as protected, or an anti-cheat tied to it was found.
    public bool Protected => Entry is { Protected: true } || Hits.Any(h => h.Linked);
    public string GameName => Kind == CompatIdentity.Self ? "SystemBoost" : Entry?.Name ?? LauncherName ?? Target.ExeName ?? "알 수 없는 게임";

    /// The status that counts for a feature: an expired entry's allowance falls back to "정책 미확인".
    public CompatStatus? StatusFor(CompatFeature f)
    {
        if (Entry is not { } e) return null;
        var s = e.StatusFor(f);
        return EntryExpired && s == CompatStatus.OfficiallyAllowed ? CompatStatus.PolicyUnknown : s;
    }
}

/// Allowed with NeedsNotice: the one-time game notice (GameNotice) is still asked. A blocked decision has no
/// switch that opens it: no parameter, no setting and no dialog answer goes into CompatPolicy.
/// Consent: set only by CompatConsent.Decide, when the run is allowed because the user agreed to use it in this
/// protected game (the record that allowed it); null for every decision CompatPolicy makes.
public sealed record CompatDecision(CompatFeature Feature, bool Allowed, bool NeedsNotice, CompatStatus? Status,
                                    string Reason, int DbRevision)
{
    public ConsentRecord? Consent { get; init; }
}

/// What one engine run asks for. The engine always captures the game's window; frame generation and upscaling are
/// judged on their own, and the capture is judged on its own when the run neither generates nor upscales
/// (measuring the game alone) or uses DXGI desktop duplication. An allowance for frame generation or upscaling
/// covers the window capture (WGC) that feature needs.
public sealed record EngineRequest(bool FrameGeneration, bool Upscaling, bool Dxgi)
{
    /// The first version's reading, kept for its callers: every run counts as frame generation (the multiplier can
    /// be switched on while the engine runs).
    public static EngineRequest From(string mode, bool upscale, string capture) =>
        new(true, upscale, string.Equals(capture, "dxgi", StringComparison.OrdinalIgnoreCase));

    /// The run as it is asked for: frame generation only when the mode generates frames. Switching the multiplier on
    /// later goes through FrameGenEngine.SetMode, which decides frame generation again before it sends anything.
    public static EngineRequest ForRun(string mode, bool upscale, string capture) =>
        new(!string.Equals(mode, "off", StringComparison.OrdinalIgnoreCase), upscale,
            string.Equals(capture, "dxgi", StringComparison.OrdinalIgnoreCase));

    public IEnumerable<CompatFeature> Features()
    {
        if (FrameGeneration) yield return CompatFeature.FrameGeneration;
        if (Upscaling) yield return CompatFeature.Upscaling;
        if (Dxgi || (!FrameGeneration && !Upscaling)) yield return CompatFeature.ScreenCapture;
    }
}
