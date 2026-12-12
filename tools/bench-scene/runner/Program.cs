// The measurement matrix (tools/bench-scene/run_matrix.ps1 starts this): the SystemBoost test scene at each resolution
// and frame rate, measured by sb_framegen without frame generation (--mode off) and with it (x2, x3, x4), repeated.
// No app, no game, no admin rights, no network. It starts only its own two programs (the scene and the engine), puts
// both in a job object that ends them when this process ends, and stops them by their own process handles; it never
// looks processes up by name to end them. Capture needs the real desktop: on a hidden or locked desktop it stops
// before starting anything and says so.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using SystemBoost.App.Services.Measure;

namespace SystemBoost.BenchRunner;

internal static class Program
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly List<Process> Mine = new();   // every process this run started, ended in Cleanup
    private static Job? _job;
    private static volatile bool _cancel;
    private static string? _pidLog;   // <out>\processes.txt: every process this run started and how it ended

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        var (o, error) = MatrixPlan.Parse(args);
        if (o == null)
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine(MatrixPlan.Usage);
            return 2;
        }
        var (screenW, screenH, hz) = HardwareReader.PrimaryDisplay();
        var (cells, skipped) = MatrixPlan.Cells(o, screenW, screenH);
        PrintPlan(o, cells, skipped, screenW, screenH, hz);

        var problems = Checks(o);
        foreach (var p in problems) Console.WriteLine("확인 필요: " + p);
        if (o.DryRun)
        {
            Console.WriteLine(problems.Count == 0 ? "드라이런: 아무것도 실행하지 않았어요. 위 계획대로 잴 준비가 됐어요."
                                                  : "드라이런: 아무것도 실행하지 않았어요. 위 '확인 필요'를 먼저 해결하세요.");
            return 0;
        }
        if (problems.Count > 0) return 3;
        if (cells.Count == 0) { Console.WriteLine("잴 조건이 없어요 (모두 화면보다 커서 건너뜀)."); return 3; }

        Console.CancelKeyPress += (_, e) => { e.Cancel = true; _cancel = true; Console.WriteLine("멈추는 중… (지금 측정을 끝내고 정리해요)"); };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Cleanup();
        _job = Job.Create();
        try { return Run(o, cells, skipped); }
        finally { Cleanup(); }
    }

    private static void PrintPlan(MatrixOptions o, List<MatrixCell> cells, List<MatrixCell> skipped, int sw, int sh, double hz)
    {
        Console.WriteLine("SystemBoost 측정 매트릭스");
        Console.WriteLine($"  화면 {sw}x{sh} {hz.ToString("0", Inv)}Hz · 장면 부하 {o.Load} · 캡처 {o.Capture} · 품질 {o.Quality}");
        Console.WriteLine($"  조건 {cells.Count}개 × (모드 {string.Join("/", o.Modes)}) × 반복 {o.Reps}번 · 측정 {o.Seconds}초씩");
        foreach (var c in cells) Console.WriteLine($"    {c.Id}");
        foreach (var c in skipped) Console.WriteLine($"    {c.Id}  건너뜀: 화면({sw}x{sh})보다 커요 (--allow-oversize로 포함)");
        double total = MatrixPlan.TotalSeconds(o, cells.Count);
        Console.WriteLine($"  실행 횟수 {cells.Count * MatrixPlan.RunOrder(o).Count}번 · 예상 시간 약 {MatrixPlan.Duration(total)} " +
                          $"(조건 하나 약 {MatrixPlan.Duration(MatrixPlan.CellSeconds(o))})");
        Console.WriteLine($"  결과 폴더 {o.Out}");
    }

    private static List<string> Checks(MatrixOptions o)
    {
        var list = new List<string>();
        if (!File.Exists(o.Scene)) list.Add($"테스트 장면 파일이 없어요: {o.Scene}");
        if (!File.Exists(o.Engine)) list.Add($"측정 엔진 파일이 없어요: {o.Engine}");
        if (string.IsNullOrWhiteSpace(o.Out)) list.Add("결과 폴더(--out)가 없어요");
        if (!o.NoDesktopCheck && !Desktop.IsInteractive(out var why)) list.Add("캡처는 실제 화면에서만 돼요: " + why);
        if (File.Exists(o.Scene) && CompatBlock(o) is { } blocked) list.Add("보호 모드: " + blocked);
        // read-only: another engine (the app's frame generation) would mix its numbers in. Never ended here.
        try
        {
            var others = Process.GetProcessesByName("sb_framegen");
            if (others.Length > 0) list.Add("다른 sb_framegen이 돌고 있어요. SystemBoost 앱의 프레임 생성·측정을 먼저 멈춰 주세요");
            foreach (var p in others) p.Dispose();
        }
        catch (Exception) { }
        return list;
    }

    // ------------------------------------------------------------------ the run
    private sealed record RunData(MatrixCell Cell, string Mode, int Rep, List<MeasureSample> Samples, List<MeasureGap> Gaps,
                                  EngineReady? Ready, string Note, bool Ok);

    private static int Run(MatrixOptions o, List<MatrixCell> cells, List<MatrixCell> skipped)
    {
        var started = DateTime.Now;
        Directory.CreateDirectory(o.Out);
        var raw = Directory.CreateDirectory(Path.Combine(o.Out, "raw")).FullName;
        _pidLog = Path.Combine(o.Out, "processes.txt");
        var hardware = HardwareReader.Read();
        File.WriteAllText(Path.Combine(o.Out, "hardware.json"), JsonSerializer.Serialize(hardware, new JsonSerializerOptions { WriteIndented = true }));
        var all = new List<RunData>();
        var truth = new StringBuilder("cell,scene_frames,scene_missed,scene_seconds,scene_avg_fps,scene_gap_p99_ms,end\n");
        string? fatal = null;
        using var sampler = new SystemSampler();

        foreach (var cell in cells)
        {
            if (_cancel || fatal != null) break;
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {cell.Id}: 테스트 장면 시작");
            using var scene = StartScene(o, cell, out var hwnd, out var sceneOut, out var sceneError);
            if (scene == null) { Console.WriteLine("  테스트 장면을 열지 못했어요: " + sceneError); fatal = "scene"; break; }
            Desktop.BringToFront(hwnd);
            Sleep(o.WarmupSeconds * 1000);
            foreach (var (rep, mode) in MatrixPlan.RunOrder(o))
            {
                if (_cancel) break;
                if (scene.HasExited) { Console.WriteLine("  테스트 장면이 닫혔어요"); fatal = "scene closed"; break; }
                Desktop.BringToFront(hwnd);
                var dir = Directory.CreateDirectory(Path.Combine(raw, cell.Id, $"r{rep}-{mode}")).FullName;
                var r = RunEngine(o, cell, hwnd, mode, rep, sampler, dir);
                all.Add(r);
                Console.WriteLine($"  [{DateTime.Now:HH:mm:ss}] 반복 {rep} {mode,-3}: " + (r.Ok ? Brief(r) : "실패 — " + r.Note));
                if (r.Note.StartsWith("capture:", StringComparison.Ordinal)) { fatal = r.Note; break; }
            }
            StopScene(scene, hwnd);
            var last = sceneOut.LastOrDefault(l => l.Contains("\"frames\"")) ?? "";
            File.WriteAllText(Path.Combine(raw, cell.Id + "-scene.json"), last);
            truth.Append(cell.Id).Append(',').Append(SceneTruth(last)).Append('\n');
        }

        var sessions = Sessions(o, all, hardware);
        var title = $"테스트 장면 측정 매트릭스 {started:yyyy-MM-dd HH:mm}";
        var version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "";
        MeasureExport.WriteAll(o.Out, "results", title, sessions, hardware, DateTime.Now, version);
        File.WriteAllText(Path.Combine(o.Out, "scene-truth.csv"), truth.ToString(), MeasureExport.CsvEncoding);
        File.WriteAllText(Path.Combine(o.Out, "plan.txt"),
            $"started {started:s}\nended {DateTime.Now:s}\ncells {string.Join(" ", cells.Select(c => c.Id))}\n" +
            $"skipped {string.Join(" ", skipped.Select(c => c.Id))}\nmodes {string.Join(",", o.Modes)}\nreps {o.Reps}\nseconds {o.Seconds}\n" +
            $"load {o.Load}\ncapture {o.Capture}\nquality {o.Quality}\nstopped {(fatal ?? (_cancel ? "cancelled" : "no"))}\n");
        int ok = all.Count(r => r.Ok);
        Console.WriteLine($"끝났어요: 성공 {ok} / {all.Count}번 · 걸린 시간 {MatrixPlan.Duration((DateTime.Now - started).TotalSeconds)}");
        Console.WriteLine($"결과: {Path.Combine(o.Out, "results.html")}");
        if (fatal != null) Console.WriteLine("중간에 멈췄어요: " + fatal);
        return ok > 0 ? (fatal != null || _cancel ? 6 : 0) : 5;
    }

    private static string Brief(RunData r)
    {
        var p = MeasureStats.Summarize(r.Samples[0].Phase, r.Samples, r.Gaps.Where(g => g.Kind == "source").Select(g => g.Ms),
                                       r.Gaps.Where(g => g.Kind == "output").Select(g => g.Ms));
        string s = $"원본 {p.SrcFps.ToString("0.0", Inv)}fps";
        if (r.Mode != "off")
            s += p.ShownSeconds > 0 ? $" → 화면 {p.ShownOutFps?.ToString("0.0", Inv)}fps (생성 화면 {p.ShownSeconds.ToString("0", Inv)}초)"
                                    : " · 생성 프레임이 화면에 안 나감";
        return s;
    }

    private static string SceneTruth(string json)
    {
        try
        {
            using var d = JsonDocument.Parse(json);
            var r = d.RootElement;
            string N(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble().ToString("0.###", Inv) : "";
            string S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            return string.Join(",", N("frames"), N("missed"), N("seconds"), N("avgFps"), N("gapP99Ms"), MeasureFiles.CsvField(S("end")));
        }
        catch (JsonException) { return ",,,,,no exit line"; }
    }

    private static List<MeasureSessionInfo> Sessions(MatrixOptions o, List<RunData> all, MeasureHardware hw)
    {
        var sessions = new List<MeasureSessionInfo>();
        foreach (var cellRuns in all.Where(r => r.Ok).GroupBy(r => r.Cell))
        {
            var cell = cellRuns.Key;
            PhaseSummary Sum(IEnumerable<RunData> runs, string phase)
            {
                var list = runs.ToList();
                return MeasureStats.Summarize(phase, list.SelectMany(r => r.Samples).ToList(),
                    list.SelectMany(r => r.Gaps).Where(g => g.Kind == "source").Select(g => g.Ms).ToList(),
                    list.SelectMany(r => r.Gaps).Where(g => g.Kind == "output").Select(g => g.Ms).ToList());
            }
            var baseRuns = cellRuns.Where(r => r.Mode == "off").OrderBy(r => r.Rep).ToList();
            var bPooled = baseRuns.Count > 0 ? Sum(baseRuns, MeasurePhase.Baseline) : null;
            var bEach = baseRuns.Select(r => Sum(new[] { r }, MeasurePhase.Baseline)).ToList();
            var modes = cellRuns.Select(r => r.Mode).Where(m => m != "off").Distinct().ToList();
            var ready = cellRuns.Select(r => r.Ready).FirstOrDefault(x => x != null);
            MeasureSessionInfo New(string label) => new()
            {
                Id = $"{cell.Id}-{(label.Length > 0 ? label : "base")}", Created = DateTime.Now, Source = "matrix",
                WindowTitle = $"SystemBoost 테스트 장면 {cell.Width}x{cell.Height} {cell.Fps}fps {o.Load}",
                WindowWidth = cell.Width, WindowHeight = cell.Height, Scene = MeasureConditions.SceneBench,
                Preset = MatrixPlan.PresetOfLoad(o.Load), Repetitions = o.Reps, Hardware = hw, FrameGenLabel = label,
                Settings = new MeasureSettings(label.Length > 0 ? label : "off", 4, o.Quality, false, o.Capture, 0, "same"),
                GenGpuName = ready?.GenGpu ?? "", DisplayGpuName = ready?.DisplayGpu ?? "", CaptureApi = ready?.Capture ?? o.Capture,
                RefreshHz = ready?.RefreshHz ?? 0, AppVersion = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "",
                Baseline = bPooled, BaselineRuns = bEach,
            };
            if (modes.Count == 0) { sessions.Add(New("")); continue; }
            foreach (var m in modes)
            {
                var runs = cellRuns.Where(r => r.Mode == m).OrderBy(r => r.Rep).ToList();
                var s = New(m);
                s.FrameGen = Sum(runs, MeasurePhase.FrameGen);
                s.FrameGenRuns = runs.Select(r => Sum(new[] { r }, MeasurePhase.FrameGen)).ToList();
                sessions.Add(s);
            }
        }
        return sessions;
    }

    // ------------------------------------------------------------------ the scene
    private static Process? StartScene(MatrixOptions o, MatrixCell c, out IntPtr hwnd, out ConcurrentQueue<string> lines, out string error)
    {
        hwnd = IntPtr.Zero;
        lines = new ConcurrentQueue<string>();
        error = "";
        var psi = new ProcessStartInfo(o.Scene)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(o.Scene)!,
        };
        // windowed when the window with its title bar fits on the screen, else borderless at the top left (a 1080p scene
        // on a 1080-pixel-high screen); the client area is the asked size either way
        var (_, sh, _) = HardwareReader.PrimaryDisplay();
        string mode = sh > 0 && c.Height + 60 > sh ? "borderless" : "windowed";
        Console.WriteLine($"  창 모드 {mode}");
        foreach (var a in new[] { "--fps", c.Fps.ToString(Inv), "--res", $"{c.Width}x{c.Height}", "--mode", mode, "--load", o.Load })
            psi.ArgumentList.Add(a);
        var p = new Process { StartInfo = psi };
        var q = lines;
        var ready = new ManualResetEventSlim();
        p.OutputDataReceived += (_, e) => { if (e.Data == null) return; q.Enqueue(e.Data); if (e.Data.Contains("\"ready\"")) ready.Set(); };
        p.ErrorDataReceived += (_, _) => { };
        try { p.Start(); }
        catch (Exception e) { error = e.Message; p.Dispose(); return null; }
        Track(p);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        if (!ready.Wait(15000) || p.HasExited)
        {
            error = p.HasExited ? "장면이 바로 끝났어요: " + string.Join(" ", q) : "15초 안에 준비되지 않았어요";
            StopScene(p, IntPtr.Zero);
            p.Dispose();
            return null;
        }
        var line = q.First(l => l.Contains("\"ready\""));
        using var doc = JsonDocument.Parse(line);
        hwnd = new IntPtr(doc.RootElement.GetProperty("hwnd").GetInt64());
        return p;
    }

    private static void StopScene(Process p, IntPtr hwnd)
    {
        try
        {
            if (p.HasExited) return;
            // WM_CLOSE to the window it reported: the scene prints its exit line and ends
            if (hwnd != IntPtr.Zero) Desktop.Close(hwnd); else p.CloseMainWindow();
            if (!p.WaitForExit(5000)) p.Kill();
            if (p.WaitForExit(5000)) p.WaitForExit();   // ended: wait for the last output lines too
        }
        catch (Exception) { }
        finally { Untrack(p); }
    }

    // ------------------------------------------------------------------ protection mode
    /// The app's decision (Services/GameCompat/Pure) for the scene this run started: null = the engine may start.
    /// The scene is identified by its program and has no list entry, so only an anti-cheat that runs now and is not a
    /// resident one blocks it, as in the app. Service states are not read here (no ServiceController without a
    /// package); process names and files next to the scene are. Fails closed.
    private static string? CompatBlock(MatrixOptions o)
    {
        try
        {
            using var s = typeof(Program).Assembly.GetManifestResourceStream("game-compat.json");
            if (s == null) return "호환성 목록이 없어요";
            using var r = new StreamReader(s, Encoding.UTF8);
            var db = SystemBoost.App.Services.GameCompat.CompatDb.Load(r.ReadToEnd());
            if (db.LoadError.Length > 0) return "호환성 목록을 읽지 못했어요: " + db.LoadError;
            var procs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcesses()) { try { procs.Add(p.ProcessName); } catch (Exception) { } finally { p.Dispose(); } }
            var snap = new SystemBoost.App.Services.GameCompat.SystemSnapshot(procs, new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                                                                               x => File.Exists(x) || Directory.Exists(x));
            var path = Path.GetFullPath(o.Scene);
            var target = new SystemBoost.App.Services.GameCompat.GameTarget(Path.GetFileName(path), path, "SystemBoostBenchScene");
            var d = SystemBoost.App.Services.GameCompat.CompatDetector.Detect(db, target, snap);
            var request = SystemBoost.App.Services.GameCompat.EngineRequest.From("auto", false, o.Capture);
            var decision = SystemBoost.App.Services.GameCompat.CompatPolicy.DecideEngine(request, d, db.Revision);
            return decision.Allowed ? null : decision.Reason;
        }
        catch (Exception e) { return "게임과 안티치트를 확인하지 못했어요: " + e.Message; }
    }

    // ------------------------------------------------------------------ the engine
    private static RunData RunEngine(MatrixOptions o, MatrixCell cell, IntPtr hwnd, string mode, int rep, SystemSampler sampler, string dir)
    {
        string phase = mode == "off" ? MeasurePhase.Baseline : MeasurePhase.FrameGen;
        var samples = new List<MeasureSample>();
        var gaps = new List<MeasureGap>();
        EngineReady? ready = null;
        string note = "";
        // --always-active: the engine keeps measuring the scene even if another window takes the focus for a moment
        // (a notification). Only for this test scene; the app's page measures a game only while it is in front.
        var args = new[]
        {
            "--hwnd", ((ulong)hwnd.ToInt64()).ToString(Inv), "--mode", mode, "--max-mul", "4", "--quality", o.Quality,
            "--sharpness", "0.50", "--gen-gpu", "same", "--capture", o.Capture, "--parent-pid", Environment.ProcessId.ToString(Inv),
            "--frame-times", "--stats-ms", "1000", "--always-active",
        };
        var psi = new ProcessStartInfo(o.Engine)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(o.Engine)!,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var lines = new BlockingCollection<string>();
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lines.Add(e.Data); };
        p.ErrorDataReceived += (_, _) => { };
        // protection mode, as the app decides before every engine start (FrameGenEngine.Start -> GameCompatGuard)
        if (CompatBlock(o) is { } blocked) return new RunData(cell, mode, rep, samples, gaps, null, "보호 모드: " + blocked, false);
        try { p.Start(); }
        catch (Exception e) { return new RunData(cell, mode, rep, samples, gaps, null, "엔진을 시작하지 못했어요: " + e.Message, false); }
        Track(p);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        SystemSnapshot latest = SystemSnapshot.None;
        using var stopSampling = new CancellationTokenSource();
        var samplerThread = new Thread(() =>
        {
            while (!stopSampling.IsCancellationRequested)
            {
                try { Volatile.Write(ref latest, sampler.Read(SafePid(p))); } catch (Exception) { }
                stopSampling.Token.WaitHandle.WaitOne(1000);
            }
        }) { IsBackground = true, Name = "system sampler" };
        samplerThread.Start();

        using var log = new StreamWriter(Path.Combine(dir, "engine.jsonl"), false, new UTF8Encoding(false));
        double counted = 0, at = 0;
        var clock = Stopwatch.StartNew();
        long lastStats = 0;
        double limit = (o.Seconds * 3 + 30) * 1000.0;
        while (counted < o.Seconds && !_cancel)
        {
            if (clock.ElapsedMilliseconds > limit) { note = "시간 초과"; break; }
            if (clock.ElapsedMilliseconds - lastStats > 15000) { note = "15초 동안 측정 값이 없었어요 (장면을 캡처하지 못함)"; break; }
            if (!lines.TryTake(out var line, 500))
            {
                if (p.HasExited && lines.Count == 0) { note = note.Length > 0 ? note : $"엔진이 끝났어요 (종료 코드 {SafeExit(p)})"; break; }
                continue;
            }
            log.WriteLine(line);
            switch (EngineLine.TypeOf(line))
            {
                case "ready":
                    ready = EngineLine.Ready(line);
                    lastStats = clock.ElapsedMilliseconds;
                    break;
                case "error":
                case "warning":
                {
                    var msg = EngineLine.Message(line, out bool isError) ?? "";
                    if (isError && msg.StartsWith("wgc_failed", StringComparison.Ordinal)) note = "capture: 창 캡처(WGC)를 시작하지 못했어요 — " + msg;
                    else if (isError) note = "엔진 오류: " + msg;
                    break;
                }
                case "stats" when EngineLine.Stats(line) is { } s:
                {
                    lastStats = clock.ElapsedMilliseconds;
                    double sec = s.MeasuredSec > 0 ? s.MeasuredSec : 1;
                    at += sec;
                    bool onScreen = MeasureState.OnScreen(s.State);
                    var snap = Volatile.Read(ref latest);
                    samples.Add(new MeasureSample(phase, at, sec, s.State, s.SrcFps, onScreen ? s.OutFps : 0, s.GenMs, s.AnalyzeMs,
                        s.TransferMs, onScreen ? s.AddedLatencyMs : 0, s.Late, s.Skipped, snap.GpuPercent,
                        s.SrcMs.Length, onScreen ? s.OutMs.Length : 0, rep, snap));
                    foreach (var g in s.SrcMs) gaps.Add(new MeasureGap(phase, rep, "source", g));
                    if (onScreen) foreach (var g in s.OutMs) gaps.Add(new MeasureGap(phase, rep, "output", g));
                    if (!(phase == MeasurePhase.FrameGen && s.State == MeasureState.Alone)) counted += sec;
                    break;
                }
            }
            if (note.StartsWith("capture:", StringComparison.Ordinal)) break;
        }
        StopEngine(p);
        stopSampling.Cancel();
        samplerThread.Join(3000);

        using (var w = new StreamWriter(Path.Combine(dir, MeasureFiles.Samples), false, MeasureExport.CsvEncoding)) MeasureFiles.WriteSamples(w, samples);
        using (var w = new StreamWriter(Path.Combine(dir, MeasureFiles.FrameTimes), false, MeasureExport.CsvEncoding)) MeasureFiles.WriteFrameTimes(w, gaps);
        bool ok = counted >= o.Seconds && samples.Count > 0;
        if (!ok && note.Length == 0) note = _cancel ? "취소" : "측정 시간이 모자라요";
        return new RunData(cell, mode, rep, samples, gaps, ready, note, ok);
    }

    private static void StopEngine(Process p)
    {
        try
        {
            if (!p.HasExited)
            {
                try { p.StandardInput.WriteLine("quit"); p.StandardInput.Close(); } catch (Exception) { }
                if (!p.WaitForExit(5000)) p.Kill();   // our own process object only
                p.WaitForExit(5000);
            }
        }
        catch (Exception) { }
        finally { Untrack(p); }
        Sleep(1000);   // let the GPU and the capture settle before the next run
    }

    private static int? SafePid(Process p) { try { return p.HasExited ? null : p.Id; } catch (Exception) { return null; } }
    private static string SafeExit(Process p) { try { return p.ExitCode.ToString(Inv); } catch (Exception) { return "?"; } }

    private static void Sleep(int ms)
    {
        var end = Environment.TickCount64 + ms;
        while (!_cancel && Environment.TickCount64 < end) Thread.Sleep(100);
    }

    // ------------------------------------------------------------------ own processes
    private static void Track(Process p)
    {
        lock (Mine) Mine.Add(p);
        _job?.Add(p);
        PidLog(p, "started");
    }

    private static void Untrack(Process p)
    {
        lock (Mine) Mine.Remove(p);
        PidLog(p, "ended");
    }

    private static void PidLog(Process p, string what)
    {
        if (_pidLog == null) return;
        try
        {
            string exited = what == "ended" ? (p.HasExited ? $" exit={p.ExitCode}" : " STILL RUNNING") : "";
            File.AppendAllText(_pidLog, $"{DateTime.Now:HH:mm:ss.fff} {what} pid={p.Id} {Path.GetFileName(p.StartInfo.FileName)}{exited}\n");
        }
        catch (Exception) { }
    }

    private static void Cleanup()
    {
        List<Process> left;
        lock (Mine) { left = Mine.ToList(); Mine.Clear(); }
        foreach (var p in left)
        {
            try
            {
                if (p.HasExited) continue;
                p.CloseMainWindow();
                if (!p.WaitForExit(3000)) p.Kill();
                p.WaitForExit(3000);
                PidLog(p, "ended");
            }
            catch (Exception) { }
        }
        _job?.Dispose();   // KILL_ON_JOB_CLOSE: anything of ours still alive ends here
        _job = null;
    }
}

/// A job object that ends the processes in it when this process ends, even when it is ended from outside.
internal sealed class Job : IDisposable
{
    private IntPtr _h;
    private Job(IntPtr h) { _h = h; }

    public static Job? Create()
    {
        var h = CreateJobObjectW(IntPtr.Zero, null);
        if (h == IntPtr.Zero) return null;
        var info = new ExtendedLimit { Basic = new BasicLimit { LimitFlags = 0x2000 /* KILL_ON_JOB_CLOSE */ } };
        int size = Marshal.SizeOf<ExtendedLimit>();
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            if (!SetInformationJobObject(h, 9 /* JobObjectExtendedLimitInformation */, ptr, (uint)size)) { CloseHandle(h); return null; }
        }
        finally { Marshal.FreeHGlobal(ptr); }
        return new Job(h);
    }

    public void Add(Process p)
    {
        try { if (_h != IntPtr.Zero) AssignProcessToJobObject(_h, p.Handle); } catch (Exception) { }
    }

    public void Dispose()
    {
        if (_h != IntPtr.Zero) CloseHandle(_h);
        _h = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimit
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters { public ulong R, W, O, RB, WB, OB; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimit
    {
        public BasicLimit Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateJobObjectW(IntPtr attr, string? name);
    [DllImport("kernel32", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int cls, IntPtr info, uint size);
    [DllImport("kernel32", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32", SetLastError = true)] private static extern bool CloseHandle(IntPtr h);
}

/// Whether this process runs on the desktop that is on screen (capture needs it), and bringing a window to the front.
internal static class Desktop
{
    public static bool IsInteractive(out string why)
    {
        why = "";
        if (!Environment.UserInteractive) { why = "대화형 세션이 아니에요 (서비스나 예약 작업)"; return false; }
        var input = OpenInputDesktop(0, false, 0x0001 /* DESKTOP_READOBJECTS */);
        if (input == IntPtr.Zero) { why = "화면이 잠겨 있거나 보안 화면이에요"; return false; }
        try
        {
            string mine = Name(GetThreadDesktop(GetCurrentThreadId())), shown = Name(input);
            if (!string.Equals(mine, shown, StringComparison.OrdinalIgnoreCase))
            {
                why = $"이 창은 '{mine}' 데스크톱에서 돌고 있고 화면에는 '{shown}'이 나와 있어요 (숨은 데스크톱)";
                return false;
            }
            return true;
        }
        finally { CloseDesktop(input); }
    }

    public static void Close(IntPtr hwnd) => PostMessageW(hwnd, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);

    public static void BringToFront(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        ShowWindow(hwnd, 9 /* SW_RESTORE */);
        SetForegroundWindow(hwnd);
    }

    private static string Name(IntPtr desk)
    {
        var buf = new byte[512];
        return GetUserObjectInformationW(desk, 2 /* UOI_NAME */, buf, (uint)buf.Length, out var need)
            ? Encoding.Unicode.GetString(buf, 0, (int)Math.Min(need, (uint)buf.Length)).TrimEnd('\0') : "?";
    }

    [DllImport("user32", SetLastError = true)] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32", SetLastError = true)] private static extern bool CloseDesktop(IntPtr desk);
    [DllImport("user32", SetLastError = true)] private static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserObjectInformationW(IntPtr obj, int index, byte[] info, uint length, out uint needed);
    [DllImport("user32")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32")] private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32")] private static extern bool SetForegroundWindow(IntPtr hwnd);
}
