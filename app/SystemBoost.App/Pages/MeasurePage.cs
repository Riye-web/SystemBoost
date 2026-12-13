// 실제 게임 측정 (Windows, every plan): the owner plays a game and measures it twice, once without generated frames and
// once with the 프레임 생성 page's settings, and compares. MeasureRunner runs the engine; the numbers and words come
// from Services/Measure/Pure. Results stay in <DataDir>\measurements on this PC.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using SystemBoost.App.Services;
using SystemBoost.App.Services.Measure;
using SystemBoost.App.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace SystemBoost.App.Pages;

public sealed class MeasurePage : UserControl
{
    private static readonly IBrush Orange = new SolidColorBrush(Color.Parse("#FF7A1A"));
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly (int Value, string Label)[] Lengths =
        { (15, "15초"), (30, "30초"), (60, "60초"), (MeasureStability.LongRunChoiceSeconds, "30분 (안정성)") };
    private static readonly (string Value, string Label)[] Presets =
        { (MeasurePreset.Unset, "안 고름"), (MeasurePreset.Low, "저사양"), (MeasurePreset.Mid, "중사양"), (MeasurePreset.High, "고사양") };

    private readonly FrameGenViewModel _fg;
    private readonly MeasureRunner _runner = new();
    private readonly ObservableCollection<GameWindow> _windows = new();
    private readonly ComboBox _window = new() { MinWidth = 320, PlaceholderText = "게임 창을 고르세요" };
    private int _seconds = 30, _reps = 1;
    private string _preset = MeasurePreset.Unset;
    private readonly TextBlock _conditions = Ui.Text("", "muted", wrap: true);
    private readonly HashSet<string> _compare = new();
    private readonly TextBlock _exportStatus = Ui.Text("", "muted", wrap: true);
    private readonly BenchSceneLauncher _scene = new();
    private readonly TextBlock _settings = Ui.Text("", "muted", wrap: true);
    private readonly Button _baseline = Ui.Button("1. 기준 측정 (생성 없이)", "primary");
    private readonly Button _framegen = Ui.Button("2. 프레임 생성 측정", "primary");
    private readonly Button _cancel = Ui.Button("측정 멈추기", "ghost");
    private readonly Button _new = Ui.Button("새로 측정", "ghost");
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 1, Height = 6, Foreground = Orange, IsVisible = false };
    private readonly TextBlock _progress = Ui.Text("", "label", wrap: true);
    private readonly TextBlock _status = Ui.Text("", "muted", wrap: true);
    private readonly StackPanel _result = new() { Spacing = 10 };
    private readonly StackPanel _saved = new() { Spacing = 10 };
    private readonly TextBlock _savedStatus = Ui.Text("", "muted", wrap: true);
    private bool _listing, _asking;

    public MeasurePage(FrameGenViewModel fg)
    {
        _fg = fg;
        var root = new StackPanel { Spacing = 16 };
        var header = Ui.Header("실제 게임 측정",
            "게임을 하면서 프레임 생성 없이 한 번, 켜고 한 번 재서 비교해요. 게임 안을 읽거나 게임에 무언가를 넣지 않고, " +
            "SystemBoost가 게임 창을 캡처하면서 본 것만 세요. 결과는 이 PC에만 저장되고 어디로도 보내지 않아요.");
        header.Margin = new Thickness(0, 0, 0, 4);
        root.Children.Add(header);
        root.Children.Add(Ui.Card(MeasureCard()));
        root.Children.Add(Ui.Card(_result));
        root.Children.Add(Ui.Card(SceneCard()));
        root.Children.Add(Ui.Card(SavedCard()));
        Content = new ScrollViewer { Content = root };

        _runner.Changed += ShowProgress;
        _runner.Finished += text =>
        {
            _status.Text = text;
            ShowProgress();
            ShowResult(_runner.Session);
            LoadSaved();
        };
        AttachedToVisualTree += async (_, _) =>
        {
            ShowSettings();
            ShowProgress();
            if (!_runner.Running) await RefreshAsync();
        };
        _window.DropDownOpened += async (_, _) => { if (!_runner.Running) await RefreshAsync(); };
        _window.SelectionChanged += (_, _) => ShowConditions();
        ShowResult(null);
        LoadSaved();
    }

    // ------------------------------------------------------------ measuring
    private Control MeasureCard()
    {
        var p = new StackPanel { Spacing = 12 };
        p.Children.Add(Ui.Text("측정하기", "h2"));
        p.Children.Add(Ui.Text(
            "버튼을 누른 뒤 게임 창을 눌러 맨 앞으로 가져와 평소처럼 플레이하세요. 게임 창이 앞에 있을 때만 재요. " +
            "두 번 다 같은 장면에서 비슷하게 움직여야 비교가 맞아요. 게임은 테두리 없는 창 또는 창 모드로 실행하세요.", "muted", wrap: true));

        _window.ItemsSource = _windows;
        var refresh = Ui.Button("↻", "ghost");
        refresh.Click += async (_, _) => await RefreshAsync();
        var pick = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        pick.Children.Add(_window);
        pick.Children.Add(refresh);
        var rows = new StackPanel();
        rows.Children.Add(Ui.Row("게임 창", "측정할 게임의 창이에요", pick, first: true));

        rows.Children.Add(Ui.Row("측정 길이",
            "각 측정마다 이만큼 재요. 프레임 생성 측정의 처음 몇 초는 준비 시간이라 계산에 넣지 않아요. " +
            "30분은 오래 켜 둘 때 fps가 떨어지는지(안정성)와 끊김 횟수를 보는 측정이에요",
            Segment(Lengths, () => _seconds, v => _seconds = v)));
        rows.Children.Add(Ui.Row("반복",
            "같은 측정을 이만큼 되풀이해서 평균과 흩어짐(표준편차)을 보여 줘요. 반복마다 엔진을 새로 켜요",
            Segment(MeasureRepeat.Choices.Select(n => (n, $"{n}번")).ToArray(), () => _reps, v => _reps = v)));
        rows.Children.Add(Ui.Row("게임 그래픽 설정",
            "게임 안에서 고른 그래픽 설정을 직접 골라 주세요. SystemBoost가 짐작하지 않고, 기록에 조건으로만 남겨요",
            Segment(Presets, () => _preset, v => { _preset = v; ShowConditions(); })));
        p.Children.Add(rows);
        p.Children.Add(_conditions);
        p.Children.Add(_settings);

        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var b in new[] { _baseline, _framegen, _cancel, _new })
        {
            b.Margin = new Thickness(0, 0, 10, 6);
            buttons.Children.Add(b);
        }
        p.Children.Add(buttons);
        p.Children.Add(_bar);
        p.Children.Add(_progress);
        p.Children.Add(_status);

        _baseline.Click += async (_, _) => await StartAsync(MeasurePhase.Baseline);
        _framegen.Click += async (_, _) => await StartAsync(MeasurePhase.FrameGen);
        _cancel.Click += (_, _) => _runner.Cancel();
        _new.Click += (_, _) =>
        {
            _runner.NewSession();
            _status.Text = "새 측정을 시작해요. '기준 측정'부터 눌러 주세요";
            ShowResult(null);
            ShowProgress();
        };
        return p;
    }

    /// A row of toggle buttons with one chosen. Changes nothing while a measurement runs.
    private Control Segment<T>((T Value, string Label)[] items, Func<T> get, Action<T> set)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        void Sync() { foreach (var b in panel.Children.OfType<ToggleButton>()) b.IsChecked = Equals(b.Tag, get()); }
        foreach (var (value, label) in items)
        {
            var t = new ToggleButton { Content = label, Tag = value };
            t.Classes.Add("seg");
            t.Click += (_, _) => { if (!_runner.Running) set(value); Sync(); };
            panel.Children.Add(t);
        }
        Sync();
        var box = new Border { Child = panel };
        box.Classes.Add("segbox");
        return box;
    }

    private void ShowConditions()
    {
        var w = _window.SelectedItem as GameWindow;
        var parts = new List<string>();
        if (w != null)
        {
            parts.Add("해상도 " + MeasureConditions.Resolution(w.Width, w.Height) + " (게임 창 크기)");
            if (MeasureConditions.SceneOf(w.Title) == MeasureConditions.SceneBench) parts.Add("SystemBoost 테스트 장면");
        }
        parts.Add("그래픽 설정 " + MeasurePreset.Korean(_preset));
        _conditions.Text = "기록할 조건: " + string.Join(" · ", parts);
    }

    private MeasureSettings CurrentSettings() =>
        new(_fg.Mode, _fg.MaxMul, _fg.Quality, _fg.Upscale, _fg.Capture, _fg.TargetFps, _fg.SelectedGpu?.Value ?? "same");

    private void ShowSettings() =>
        _settings.Text = $"프레임 생성 측정은 '프레임 생성' 화면의 지금 설정으로 재요: {CurrentSettings().Korean()}. 바꾸려면 '프레임 생성' 화면에서 고르세요. " +
        "설정을 바꿔 '프레임 생성 측정'을 다시 누르면, 같은 기준 측정과 비교하는 새 기록이 생겨요.";

    private async Task RefreshAsync()
    {
        if (_listing) return;
        _listing = true;
        try
        {
            var keep = (_window.SelectedItem as GameWindow)?.Id ?? _fg.SelectedWindow?.Id;
            var (list, err) = await FrameGenEngine.ListWindowsAsync();
            _windows.Clear();
            foreach (var w in list) _windows.Add(w);
            _window.SelectedItem = _windows.FirstOrDefault(w => w.Id == keep) ?? _windows.FirstOrDefault();
            if (err != null) _status.Text = "창 목록을 읽지 못했어요: " + err;
            else if (_windows.Count == 0) _status.Text = "창을 찾지 못했어요. 게임을 켠 뒤 ↻를 누르세요";
        }
        finally { _listing = false; }
    }

    private async Task StartAsync(string phase)
    {
        if (_runner.Running) return;
        if (_fg.Running) { _status.Text = "'프레임 생성' 화면에서 돌고 있는 프레임 생성을 먼저 멈춰 주세요. 둘이 같이 돌면 값이 섞여요"; return; }
        if (_window.SelectedItem is not GameWindow w) { _status.Text = "게임 창을 먼저 고르세요"; return; }
        // protection mode, before the notice (the engine decides again when it starts, and while it runs)
        var pre = CurrentSettings();
        var request = phase == MeasurePhase.FrameGen
            ? Services.GameCompat.EngineRequest.ForRun(pre.Mode, pre.Upscale, pre.Capture)
            : Services.GameCompat.EngineRequest.ForRun("off", false, pre.Capture);   // the baseline only captures: judged as that
        // the user's consent for a protected game counts here as on the 프레임 생성 page, and the session records it
        var (detected, compat) = Services.GameCompat.GameCompatGuard.Check(w, request);
        if (!compat.Allowed)
        {
            bool canAsk = detected != null && Services.GameCompat.CompatConsent.CanAsk(request, detected, Services.GameCompat.GameCompatGuard.Db, Services.GameCompat.GameCompatGuard.ConsentOff).can;
            _status.Text = "측정을 시작하지 않았어요: " + compat.Reason +
                           (canAsk ? " 이 게임에서 쓰려면 '프레임 생성' 화면에서 이 게임에 직접 동의할 수 있어요. 동의한 측정은 기록에 그렇게 남아요." : "");
            return;
        }
        if (!await ConfirmGameUseAsync()) return;
        ShowSettings();
        var settings = CurrentSettings();
        var options = phase == MeasurePhase.Baseline
            ? new FrameGenOptions("off", 2, "balanced", false, 0.5, "same", settings.Capture, 0)   // capture only, nothing shown
            : new FrameGenOptions(settings.Mode, settings.MaxMul, settings.Quality, settings.Upscale, _fg.Sharpness,
                                  settings.GenGpu, settings.Capture, settings.TargetFps);
        var error = _runner.Start(w, phase, options, settings, _seconds, _reps, _preset);
        _status.Text = error ?? "";
        ShowProgress();
    }

    /// The game notice, as the 프레임 생성 page asks it: this runs the same engine on the game's window.
    private async Task<bool> ConfirmGameUseAsync()
    {
        var path = Path.Combine(Platform.DataDir, GameNotice.FileName);
        if (!GameNotice.ShouldAsk(path)) return true;
        if (_asking || TopLevel.GetTopLevel(this) is not Window owner) return false;
        _asking = true;
        try
        {
            var dialog = new GameNoticeDialog(ask: true);
            bool start = GameNotice.Decide(await dialog.ShowDialog<bool>(owner), dialog.DontShowAgain, path);
            if (!start) _status.Text = "측정을 시작하지 않았어요.";
            return start;
        }
        finally { _asking = false; }
    }

    private void ShowProgress()
    {
        bool running = _runner.Running;
        _baseline.IsEnabled = _framegen.IsEnabled = _new.IsEnabled = !running;
        _window.IsEnabled = !running;
        _cancel.IsVisible = running;
        _bar.IsVisible = running;
        if (!running) { _progress.Text = ""; return; }
        string name = _runner.Phase == MeasurePhase.Baseline ? "기준 측정 (생성 없이)" : "프레임 생성 측정";
        double all = _runner.Target * _runner.Repetitions;
        _bar.Value = all > 0 ? Math.Min(1, ((_runner.RunNumber - 1) * _runner.Target + _runner.Counted) / all) : 0;
        if (_runner.Repetitions > 1) name += $" · 반복 {_runner.RunNumber}/{_runner.Repetitions}";
        string live = "";
        if (_runner.Last is { } s)
        {
            live = $" · 원본 {s.SrcFps.ToString("0", Inv)}fps";
            if (MeasureState.OnScreen(s.State)) live += $" · 화면 {s.OutFps.ToString("0", Inv)}fps";
            if (_runner.Phase == MeasurePhase.FrameGen) live += $" · {MeasureState.Korean(s.State)}";
        }
        _progress.Text = $"{name}: {_runner.Counted.ToString("0", Inv)} / {_runner.Target.ToString("0", Inv)}초{live}";
        if (_runner.Note.Length > 0) _progress.Text += "\n" + _runner.Note;
    }

    // ------------------------------------------------------------ the result
    private static Border Table(string head1, string head2, System.Collections.Generic.IEnumerable<MeasureRow> rows)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,*,*") };
        int row = 0;
        void Add(string a, string b, string c, string cls)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var cells = new[] { Ui.Text(a, cls, wrap: true), Ui.Text(b, cls, wrap: true), Ui.Text(c, cls, wrap: true) };
            for (int i = 0; i < 3; i++)
            {
                var cell = new Border { Child = cells[i], Padding = new Thickness(0, 6, 10, 6) };
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, i);
                grid.Children.Add(cell);
            }
            row++;
        }
        Add("", head1, head2, "muted");
        foreach (var r in rows) Add(r.Label, r.Baseline, r.FrameGen, "label");
        var tile = new Border { Child = grid };
        tile.Classes.Add("tile");
        return tile;
    }

    private void ShowResult(MeasureSessionInfo? s)
    {
        _result.Children.Clear();
        _result.Children.Add(Ui.Text("결과", "h2"));
        if (s == null || (s.Baseline == null && s.FrameGen == null))
        {
            _result.Children.Add(Ui.Text("아직 측정한 결과가 없어요. '기준 측정'과 '프레임 생성 측정'을 차례로 해 보세요. " +
                                         "아래 '저장한 측정'에서 '결과 보기'를 누르면 지난 결과가 여기에 나와요.", "muted", wrap: true));
            return;
        }
        var meta = $"{s.Created:yyyy-MM-dd HH:mm} · {s.WindowTitle} · {MeasureConditions.Resolution(s.WindowWidth, s.WindowHeight)}";
        if (s.GenGpuName.Length > 0) meta += $" · {s.GenGpuName}";
        if (s.RefreshHz > 0) meta += $" · {Math.Round(s.RefreshHz).ToString("0", Inv)}Hz";
        if (s.Settings != null) meta += $" · {s.Settings.Korean()}";
        meta += $" · 그래픽 설정 {MeasurePreset.Korean(s.Preset)}";
        if (s.Repetitions > 1) meta += $" · {s.Repetitions}번 반복";
        _result.Children.Add(Ui.Text(meta, "muted", wrap: true));

        if (MeasureReport.Verdict(s) is { } verdict)
        {
            var v = Ui.Text(verdict, "label", wrap: true);
            v.Foreground = Orange;
            _result.Children.Add(v);
        }
        _result.Children.Add(Ui.Text("실측 (이 PC에서 잰 값)", "label"));
        _result.Children.Add(Table("기준 (생성 없이)", "프레임 생성", MeasureReport.Rows(s)));

        if (s.BaselineRuns.Count > 1 || s.FrameGenRuns.Count > 1)
        {
            var b = MeasureRepeat.Rows(s.BaselineRuns).ToDictionary(r => r.Key);
            var rows = MeasureRepeat.Rows(s.FrameGenRuns).Select(r => new MeasureRow($"{r.Label} ({r.Unit})",
                b.TryGetValue(r.Key, out var br) && br.Spread != null ? br.Spread.Format() : MeasureReport.None,
                r.Spread?.Format() ?? MeasureReport.None));
            _result.Children.Add(Ui.Text("반복 측정: 평균 ± 표준편차 (최소–최대, 횟수)", "label"));
            _result.Children.Add(Table("기준 (생성 없이)", "프레임 생성", rows));
        }

        _result.Children.Add(Ui.Text("시스템 (평균, 괄호는 최고)", "label"));
        _result.Children.Add(Table("기준 (생성 없이)", "프레임 생성", MeasureDetail.SystemRows(s)));

        var longRun = new[] { s.Baseline, s.FrameGen }.Any(p => p?.Stability is { } st && st.Minutes * 60 >= MeasureStability.LongRunSeconds);
        if (longRun)
        {
            _result.Children.Add(Ui.Text("안정성 (게임 원본 프레임)", "label"));
            _result.Children.Add(Table("기준 (생성 없이)", "프레임 생성", MeasureDetail.StabilityRows(s)));
            _result.Children.Add(Ui.Text(StabilitySummary.HitchRule, "muted", wrap: true));
        }

        if (s.FrameGen is { StateSeconds.Count: > 0 } f)
        {
            var states = string.Join(" · ", f.StateSeconds.OrderByDescending(kv => kv.Value)
                .Select(kv => $"{MeasureState.Korean(kv.Key)} {kv.Value.ToString("0", Inv)}초"));
            _result.Children.Add(Ui.Text("프레임 생성 측정 중 엔진 상태: " + states, "muted", wrap: true));
        }
        _result.Children.Add(ExternalLatency(s));
        var notes = new Border
        {
            Child = Ui.Text("· " + MeasureReport.LatencyHow + "\n· " + MeasureReport.Limits +
                            "\n· 1% low는 가장 느린 1% 프레임 간격의 평균을 fps로 바꾼 값이에요. 0.1% low는 프레임이 1000장 넘게 잡혔을 때만 보여 줘요." +
                            "\n· GPU 온도·전력은 NVIDIA 그래픽카드에서만 읽어요. CPU 온도는 재지 않아요(드라이버 없이 읽는 공식 방법이 없어요).",
                            "muted", wrap: true),
        };
        notes.Classes.Add("note");
        _result.Children.Add(notes);
    }

    /// 외부 측정: the owner types an input latency measured with other equipment. Kept apart from 실측 and 추정.
    private Control ExternalLatency(MeasureSessionInfo s)
    {
        var p = new StackPanel { Spacing = 6 };
        p.Children.Add(Ui.Text("입력 지연 (외부 측정, 직접 적는 값)", "label"));
        p.Children.Add(Ui.Text(MeasureDetail.ExternalHow + " 비워 두고 저장하면 지워요.", "muted", wrap: true));
        var ms = new TextBox { Width = 110, Watermark = "ms", Text = s.ExternalLatencyMs?.ToString("0.#", Inv) ?? "" };
        var note = new TextBox { MinWidth = 260, Watermark = "잰 방법 (예: 240fps 카메라, 클릭 20번 평균)", Text = s.ExternalLatencyNote };
        var save = Ui.Button("저장", "ghost");
        var status = Ui.Text("", "muted", wrap: true);
        save.Click += (_, _) =>
        {
            var text = (ms.Text ?? "").Trim().Replace(',', '.');
            double? value = null;
            if (text.Length > 0)
            {
                if (!double.TryParse(text, NumberStyles.Float, Inv, out var v)) { status.Text = "숫자로 적어 주세요 (ms)"; return; }
                value = v;
            }
            status.Text = MeasureRunner.SetExternalLatency(s, value, note.Text ?? "");
            LoadSaved();
        };
        var line = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var c in new Control[] { ms, note, save })
        {
            c.Margin = new Thickness(0, 0, 8, 4);
            line.Children.Add(c);
        }
        p.Children.Add(line);
        p.Children.Add(status);
        var b = new Border { Child = p };
        b.Classes.Add("tile");
        return b;
    }

    // ------------------------------------------------------------ the test scene
    private Control SceneCard()
    {
        var p = new StackPanel { Spacing = 12 };
        p.Children.Add(Ui.Text("테스트 장면", "h2"));
        p.Children.Add(Ui.Text(
            "온라인 게임 없이 늘 같은 조건으로 재고 싶을 때 쓰는 SystemBoost의 테스트 장면이에요. 움직이는 무늬, 공, 글자 같은 줄, " +
            "고정된 HUD가 정해진 fps로 그려지고 몇 초마다 장면이 바뀌어요. 인터넷과 관리자 권한이 필요 없어요. " +
            "켠 뒤 위의 '게임 창'에서 'SystemBoost 테스트 장면'을 고르고 측정하세요. 창 크기가 화면보다 크면 '테두리 없음'을 고르세요.",
            "muted", wrap: true));
        var rows = new StackPanel();
        rows.Children.Add(Ui.Row("fps", "장면이 그리는 프레임 수예요", Segment(BenchSceneLauncher.FpsChoices.Select(f => (f, f.ToString(Inv))).ToArray(),
            () => _scene.Fps, v => _scene.Fps = v), first: true));
        rows.Children.Add(Ui.Row("해상도", "장면 창 안쪽 크기예요", Segment(BenchSceneLauncher.Resolutions, () => _scene.Resolution, v => _scene.Resolution = v)));
        rows.Children.Add(Ui.Row("창", "테두리 없음은 화면 왼쪽 위에 딱 맞게 띄워요", Segment(new[] { ("windowed", "창"), ("borderless", "테두리 없음") },
            () => _scene.Mode, v => _scene.Mode = v)));
        rows.Children.Add(Ui.Row("부하", "GPU가 픽셀마다 하는 일의 양이에요. 무거울수록 GPU를 많이 써요", Segment(new[] { ("light", "가벼움"), ("medium", "보통"), ("heavy", "무거움") },
            () => _scene.Load, v => _scene.Load = v)));
        p.Children.Add(rows);
        var run = Ui.Button("테스트 장면 실행", "primary");
        var close = Ui.Button("테스트 장면 닫기", "ghost");
        var status = Ui.Text("", "muted", wrap: true);
        run.Click += async (_, _) =>
        {
            status.Text = _scene.Start();
            if (!_scene.Running) return;
            await Task.Delay(1500);   // its window appears, then pick it
            if (_runner.Running) return;
            await RefreshAsync();
            var w = _windows.FirstOrDefault(x => MeasureConditions.SceneOf(x.Title) == MeasureConditions.SceneBench);
            if (w != null) _window.SelectedItem = w;
        };
        close.Click += (_, _) => status.Text = _scene.Close();
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        run.Margin = new Thickness(0, 0, 10, 6);
        buttons.Children.Add(run);
        buttons.Children.Add(close);
        p.Children.Add(buttons);
        p.Children.Add(status);
        return p;
    }

    // ------------------------------------------------------------ saved sessions
    private Control SavedCard()
    {
        var p = new StackPanel { Spacing = 12 };
        p.Children.Add(Ui.Text("저장한 측정", "h2"));
        p.Children.Add(Ui.Text($"측정마다 폴더 하나에 초당 기록(samples.csv), 모든 프레임 간격(frametimes.csv), 요약(summary.json)을 저장해요. 위치: {MeasureRunner.Root}",
                               "muted", wrap: true));
        p.Children.Add(Ui.Text("'내보내기'는 고른 폴더에 보고서(HTML), CSV, JSON을 함께 만들어요. 여러 측정에 '비교'를 체크하고 " +
                               "'비교 내보내기'를 누르면 한 보고서로 비교해요. 보고서는 실측, 추정, 외부 측정을 나눠서 보여 줘요.", "muted", wrap: true));
        var compare = Ui.Button("비교 내보내기", "ghost");
        compare.Click += async (_, _) =>
        {
            var all = MeasureFiles.LoadAll(MeasureRunner.Root).Where(x => _compare.Contains(x.Id)).OrderBy(x => x.Created).ToList();
            if (all.Count < 2) { _exportStatus.Text = "비교하려면 두 개 이상 '비교'에 체크해 주세요"; return; }
            await ExportAsync(all, $"SystemBoost 측정 비교 {DateTime.Now:yyyyMMdd-HHmmss}", "측정 비교");
        };
        p.Children.Add(compare);
        p.Children.Add(_exportStatus);
        p.Children.Add(_savedStatus);
        p.Children.Add(_saved);
        return p;
    }

    private void LoadSaved()
    {
        _saved.Children.Clear();
        var list = MeasureFiles.LoadAll(MeasureRunner.Root);
        _compare.IntersectWith(list.Select(x => x.Id));
        if (list.Count == 0)
        {
            _saved.Children.Add(Ui.Text("저장한 측정이 아직 없어요.", "muted"));
            return;
        }
        foreach (var s in list.Take(50)) _saved.Children.Add(SavedRow(s));
    }

    private Control SavedRow(MeasureSessionInfo s)
    {
        var left = new StackPanel { Spacing = 3 };
        left.Children.Add(Ui.Text($"{s.Created:yyyy-MM-dd HH:mm} · {s.WindowTitle}", "label", wrap: true));
        var meta = string.Join(" · ", new[]
        {
            MeasureConditions.Resolution(s.WindowWidth, s.WindowHeight), MeasurePreset.Normalize(s.Preset).Length > 0 ? MeasurePreset.Korean(s.Preset) : "",
            s.Repetitions > 1 ? $"{s.Repetitions}번 반복" : "", s.Settings?.Korean() ?? "", s.GenGpuName,
        }.Where(x => x.Length > 0));
        if (meta.Length > 0) left.Children.Add(Ui.Text(meta, "muted", wrap: true));
        var nums = $"기준 원본 {MeasureReport.Fps(s.Baseline?.SrcFps)}";
        if (s.FrameGen is { } f)
            nums += f.ShownSeconds > 0 ? $" · 생성 중 화면 {MeasureReport.Fps(f.ShownOutFps)} (원본 {MeasureReport.Fps(f.ShownSrcFps)})"
                                       : " · 생성 프레임이 화면에 안 나갔어요";
        left.Children.Add(Ui.Text(nums, "muted", wrap: true));

        var pick = new CheckBox { Content = "비교", IsChecked = _compare.Contains(s.Id), VerticalAlignment = VerticalAlignment.Center };
        pick.IsCheckedChanged += (_, _) => { if (pick.IsChecked == true) _compare.Add(s.Id); else _compare.Remove(s.Id); };
        var show = Ui.Button("결과 보기", "ghost");
        show.Click += (_, _) => ShowResult(s);
        var export = Ui.Button("내보내기", "ghost");
        export.Click += async (_, _) => await ExportAsync(new[] { s }, $"SystemBoost 측정 {s.Id}", "측정 보고서");
        var open = Ui.Button("폴더 열기", "ghost");
        open.Click += (_, _) => OpenFolder(Path.Combine(MeasureRunner.Root, s.Id));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(pick);
        buttons.Children.Add(show);
        buttons.Children.Add(export);
        buttons.Children.Add(open);

        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        g.Children.Add(left);
        Grid.SetColumn(buttons, 1);
        g.Children.Add(buttons);
        var b = new Border { Child = g };
        b.Classes.Add("tile");
        return b;
    }

    /// HTML report, CSV (with a BOM) and JSON into a folder the owner picks.
    private async Task ExportAsync(System.Collections.Generic.IReadOnlyList<MeasureSessionInfo> sessions, string baseName, string title)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        try
        {
            var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "보고서를 저장할 폴더", AllowMultiple = false });
            if (picked.Count == 0 || picked[0].TryGetLocalPath() is not { } dir) return;
            var hw = sessions.Select(x => x.Hardware).FirstOrDefault(x => x != null);
            var (_, _, html) = MeasureExport.WriteAll(dir, baseName, title, sessions, hw, DateTime.Now, Updater.CurrentVersion.Split('+')[0]);
            _exportStatus.Text = $"저장했어요: {html} (같은 폴더에 .csv, .json도 있어요)";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _exportStatus.Text = "저장하지 못했어요. 다른 폴더를 골라 주세요";
        }
    }

    private void OpenFolder(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) { _savedStatus.Text = "폴더가 없어요. 지워졌을 수 있어요"; return; }
            using var p = Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception) { _savedStatus.Text = $"폴더를 열지 못했어요. 탐색기에서 이 위치를 열어 주세요: {dir}"; }
    }
}
