// 실제 게임 측정: runs sb_framegen for one phase and keeps what it reports. Its own engine, never the 프레임 생성 page's:
// the two never run at once (Busy, FrameGenViewModel.Toggle). Nothing is read from the game process: the engine
// captures the game's window like frame generation does (WGC or DXGI) and lists the gaps between captured frames and
// between the frames it hands to the screen. Every second SystemSampler (Win/WinMeasure.cs) reads CPU, RAM, GPU use,
// VRAM and, on NVIDIA, GPU temperature and power. A phase can be repeated: each repetition starts the engine anew
// (frame generation reads the game alone again), and the session keeps one summary per repetition plus all pooled.
// The session is written under <DataDir>\measurements and goes nowhere else.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SystemBoost.App.Services.Measure;

public sealed class MeasureRunner : IDisposable
{
    /// A measurement engine is running: the 프레임 생성 page does not start its own then.
    public static bool Busy { get; private set; }

    public static string Root => Path.Combine(Platform.DataDir, MeasureFiles.Folder);

    private readonly FrameGenEngine _engine = new();
    private readonly List<MeasureSample> _samples = new();
    private readonly List<MeasureGap> _gaps = new();
    private MeasureSessionInfo? _info;
    private string? _phase;          // the phase running now, null when none
    private double _target, _counted, _at;
    private int _run, _reps = 1;
    private GameWindow? _window;
    private FrameGenOptions? _options;
    private Timer? _sysTimer;
    private SystemSampler? _sampler;
    private SystemSnapshot? _sysNow;
    private static MeasureHardware? _hardware;
    // The engine sends nothing while the game is behind another window: after this long, say so.
    private readonly Avalonia.Threading.DispatcherTimer _quiet = new() { Interval = TimeSpan.FromSeconds(1) };
    private long _lastStats;
    private bool _passing;           // Note is about a capture that may come back
    private const long QuietMs = 2500;
    private const string FrontHint = "게임 창을 눌러 맨 앞으로 가져와 플레이하세요. 게임 창이 앞에 있을 때만 재요";
    private const string Starting = "측정 엔진을 켜는 중…";

    /// Progress or a message changed (UI thread).
    public event Action? Changed;
    /// A phase ended. The text says how; the session is saved when anything was measured (UI thread).
    public event Action<string>? Finished;

    public MeasureSessionInfo? Session => _info;
    public bool Running => _phase != null;
    public string? Phase => _phase;
    public double Counted => _counted;
    public double Target => _target;
    public int RunNumber => _run;
    public int Repetitions => _reps;
    public MeasureSample? Last => _samples.Count > 0 && _samples[^1].Phase == _phase ? _samples[^1] : null;
    public string Note { get; private set; } = "";

    public MeasureRunner()
    {
        if (OperatingSystem.IsWindows() && _hardware == null)
            _ = Task.Run(() => { try { if (OperatingSystem.IsWindows()) _hardware = HardwareReader.Read(); } catch (Exception) { } });
        _engine.Stats += OnStats;
        _engine.Ready += r =>
        {
            if (_info == null) return;
            string S(string k) => r.TryGetProperty(k, out var v) ? v.GetString() ?? "" : "";
            _info.GenGpuName = S("genGpu");
            _info.DisplayGpuName = S("displayGpu");
            _info.CaptureApi = S("capture");
            if (r.TryGetProperty("refreshHz", out var hz)) _info.RefreshHz = hz.GetDouble();
            Note = FrontHint;
            Changed?.Invoke();
        };
        _quiet.Tick += (_, _) =>
        {
            if (!Running || Note.Length > 0 || Environment.TickCount64 - _lastStats < QuietMs) return;
            Note = FrontHint;
            Changed?.Invoke();
        };
        _engine.Message += (type, msg) =>
        {
            Note = (type == "error" ? "오류: " : "알림: ") + (ViewModels.FrameGenViewModel.CaptureEnded(msg) ? ViewModels.FrameGenViewModel.CaptureEndedText : msg.StartsWith("wgc_failed") ? ViewModels.FrameGenViewModel.WgcFailedText : EngineWords.Korean(msg) ?? msg);
            _passing = EngineWords.Passing(msg);
            Changed?.Invoke();
        };
        _engine.Stalled += () => { Note = "오류: 측정 엔진이 멈춰서 껐어요"; Changed?.Invoke(); };
        // protection mode ended the run (an anti-cheat appeared): the phase ends with the reason
        _engine.CompatStopped += reason => { Note = "오류: " + reason; Changed?.Invoke(); };
        _engine.Exited += () =>
        {
            if (_phase == null) return;   // stopped here
            End(Note.StartsWith("오류") ? Note : "측정 엔진이 끝났어요. 게임 창을 닫았거나 엔진이 멈췄을 수 있어요");
        };
    }

    /// A new session: the next phase starts a new folder.
    public void NewSession() { if (!Running) _info = null; }

    /// Starts a phase, repeated reps times (each repetition seconds long). preset: MeasurePreset, as the owner chose.
    /// Null when it started, otherwise why not.
    public string? Start(GameWindow window, string phase, FrameGenOptions options, MeasureSettings settings, int seconds,
                         int reps = 1, string preset = "")
    {
        if (Running) return "측정이 이미 돌고 있어요";
        if (!Platform.EngineAvailable) return $"엔진 파일이 없어요: {Platform.EnginePath}";
        // A phase of a session already measured once starts a new session; so does another window. Frame generation
        // measured again (other settings, say) keeps the baseline of the same window, so it compares with it.
        if (_info == null || _info.WindowTitle != window.Title ||
            (phase == MeasurePhase.Baseline ? _info.Baseline != null : _info.FrameGen != null))
        {
            var keep = phase == MeasurePhase.FrameGen && _info?.WindowTitle == window.Title ? _info : null;
            var now = DateTime.Now;
            _info = new MeasureSessionInfo
            {
                Id = MeasureFiles.NewId(now), Created = now, AppVersion = Updater.CurrentVersion.Split('+')[0],
                Baseline = keep?.Baseline, BaselineRuns = keep?.BaselineRuns ?? new(),
            };
            if (keep == null) { _samples.Clear(); _gaps.Clear(); }
            else
            {
                _samples.RemoveAll(s => s.Phase != MeasurePhase.Baseline);
                _gaps.RemoveAll(g => g.Phase != MeasurePhase.Baseline);
            }
        }
        _info.WindowTitle = window.Title;
        _info.WindowWidth = window.Width;
        _info.WindowHeight = window.Height;
        _info.Settings = settings;
        _info.Preset = MeasurePreset.Normalize(preset);
        _info.Scene = MeasureConditions.SceneOf(window.Title);
        _info.Repetitions = Math.Max(1, reps);
        _info.Hardware ??= _hardware;
        _samples.RemoveAll(s => s.Phase == phase);
        _gaps.RemoveAll(g => g.Phase == phase);
        _phase = phase;
        _window = window;
        _options = options;
        _target = seconds;
        _reps = Math.Max(1, reps);
        _run = 1;
        _counted = _at = 0;
        Note = Starting;
        Busy = true;
        _lastStats = Environment.TickCount64;
        _quiet.Start();
        StartSystem();
        try { _engine.Start(window, options, measure: true); }   // protection mode decides inside (GameCompatGuard)
        catch (Exception e)
        {
            _phase = null;
            Busy = false;
            _quiet.Stop();
            StopSystem();
            return e is GameCompat.GameCompatBlockedException ? e.Message : "측정을 시작하지 못했어요: " + e.Message;
        }
        NoteConsent();
        Changed?.Invoke();
        return null;
    }

    /// A run the user's consent for a protected game opened is recorded as such in the session (summary.json, report).
    private void NoteConsent()
    {
        if (_info != null && _engine.RunConsent is { } c) _info.ProtectedConsent = $"{c.Name} · {c.Summary}";
    }

    public void Cancel()
    {
        if (!Running) return;
        End("측정을 취소했어요. 잰 만큼은 저장했어요");
    }

    /// 외부 측정: the owner's own input latency figure for a saved session (null clears it). Saved to summary.json.
    public static string SetExternalLatency(MeasureSessionInfo s, double? ms, string note)
    {
        if (ms is double v && (!double.IsFinite(v) || v <= 0 || v > 1000)) return "0보다 크고 1000보다 작은 ms 값을 적어 주세요";
        s.ExternalLatencyMs = ms;
        s.ExternalLatencyNote = (note ?? "").Trim();
        try
        {
            MeasureFiles.SaveSummary(Root, s);
            return ms == null ? "외부 측정 값을 지웠어요" : "외부 측정 값을 저장했어요";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "저장하지 못했어요: " + e.Message;
        }
    }

    private void OnStats(FrameGenStats s)
    {
        if (_phase is not { } phase || _info == null) return;
        _lastStats = Environment.TickCount64;
        double sec = s.MeasuredSec > 0 ? s.MeasuredSec : 1;
        _at += sec;
        var src = s.SrcGapsMs ?? Array.Empty<double>();
        var outp = s.OutGapsMs ?? Array.Empty<double>();
        bool onScreen = MeasureState.OnScreen(s.State);
        var sys = Volatile.Read(ref _sysNow);
        _samples.Add(new MeasureSample(phase, _at, sec, s.State, s.SrcFps, onScreen ? s.OutFps : 0, s.GenMs, s.AnalyzeMs,
                                       s.TransferMs, onScreen ? s.AddedLatencyMs : 0, s.Late, s.Skipped,
                                       sys?.GpuPercent ?? double.NaN, src.Length, onScreen ? outp.Length : 0, _run, sys));
        foreach (var g in src) _gaps.Add(new MeasureGap(phase, _run, "source", g));
        if (onScreen) foreach (var g in outp) _gaps.Add(new MeasureGap(phase, _run, "output", g));
        // the first seconds of frame generation read the game alone: they do not count toward its length
        if (!(phase == MeasurePhase.FrameGen && s.State == MeasureState.Alone)) _counted += sec;
        if (Note is FrontHint or Starting || (_passing && s.SrcFps > 0)) Note = "";   // a warning from the engine stays
        if (s.SrcFps > 0) _passing = false;
        Changed?.Invoke();
        if (_counted < _target) return;
        if (_run < _reps) NextRun();
        else End(null);
    }

    /// The next repetition: a fresh engine, so frame generation starts over (reads the game alone, trial run).
    private void NextRun()
    {
        _engine.Stop();
        _run++;
        _counted = 0;
        Note = $"반복 {_run}/{_reps}: " + Starting;
        _lastStats = Environment.TickCount64;
        // every repetition is a new engine start, so protection mode decides again (GameCompatGuard inside Start)
        try { _engine.Start(_window!, _options!, measure: true); }
        catch (Exception e)
        {
            End(e is GameCompat.GameCompatBlockedException ? "오류: " + e.Message : "오류: 다음 반복을 시작하지 못했어요: " + e.Message);
            return;
        }
        NoteConsent();
        Changed?.Invoke();
    }

    private void End(string? why)
    {
        var phase = _phase;
        _phase = null;
        _engine.Stop();
        _quiet.Stop();
        StopSystem();
        Busy = false;
        string text;
        if (phase == null || _info == null) return;
        var samples = _samples.Where(s => s.Phase == phase).ToList();
        if (samples.Count == 0)
        {
            text = why ?? "측정된 시간이 없어요";
            if (phase == MeasurePhase.Baseline) { _info.Baseline = null; _info.BaselineRuns = new(); }
            else { _info.FrameGen = null; _info.FrameGenRuns = new(); }
            Finished?.Invoke(why != null && why.StartsWith("오류") ? why : text + ". 게임 창이 앞에 있어야 재요");
            return;
        }
        var gaps = _gaps.Where(g => g.Phase == phase).ToList();
        var summary = MeasureStats.Summarize(phase, samples,
            gaps.Where(g => g.Kind == "source").Select(g => g.Ms).ToList(), gaps.Where(g => g.Kind == "output").Select(g => g.Ms));
        var runs = samples.Select(s => s.Run).Distinct().OrderBy(r => r).Select(r => MeasureStats.Summarize(phase,
            samples.Where(s => s.Run == r).ToList(),
            gaps.Where(g => g.Run == r && g.Kind == "source").Select(g => g.Ms).ToList(),
            gaps.Where(g => g.Run == r && g.Kind == "output").Select(g => g.Ms))).ToList();
        if (phase == MeasurePhase.Baseline) { _info.Baseline = summary; _info.BaselineRuns = runs; }
        else { _info.FrameGen = summary; _info.FrameGenRuns = runs; }
        try
        {
            MeasureFiles.Save(Root, _info, _samples, _gaps);
            text = why ?? (phase == MeasurePhase.Baseline ? "기준 측정을 마쳤어요" : "프레임 생성 측정을 마쳤어요");
            if (why == null && runs.Count > 1) text += $" ({runs.Count}번 반복)";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            text = "측정 결과를 저장하지 못했어요: " + e.Message;
        }
        Finished?.Invoke(text);
    }

    // System readings on a thread pool timer: the counters can take tens of milliseconds.
    private void StartSystem()
    {
        Volatile.Write(ref _sysNow, null);
        if (!OperatingSystem.IsWindows()) return;
        try { _sampler ??= new SystemSampler(); }
        catch (Exception) { _sampler = null; }
        if (_sampler == null) return;
        var sampler = _sampler;
        int busy = 0;
        _sysTimer = new Timer(_ =>
        {
            if (Interlocked.Exchange(ref busy, 1) == 1) return;
            try { if (OperatingSystem.IsWindows()) Volatile.Write(ref _sysNow, sampler.Read(_engine.ProcessId)); }
            catch (Exception) { }
            finally { Interlocked.Exchange(ref busy, 0); }
        }, null, 0, 1000);
    }

    private void StopSystem()
    {
        _sysTimer?.Dispose();
        _sysTimer = null;
        Volatile.Write(ref _sysNow, null);
    }

    public void Dispose()
    {
        _phase = null;
        _quiet.Stop();
        Busy = false;
        StopSystem();
        _engine.Dispose();
        if (OperatingSystem.IsWindows()) _sampler?.Dispose();
    }
}
