using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using SystemBoost.App.Services;
using SystemBoost.App.Services.GameCompat;
using SystemBoost.App.ViewModels;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace SystemBoost.App.Pages;

public partial class FrameGenPage : UserControl
{
    private readonly FrameGenViewModel _vm;

    public FrameGenPage() : this(new FrameGenViewModel()) { }   // designer

    public FrameGenPage(FrameGenViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        DataContext = vm;

        Segment(ModeSeg, vm.Mode, v =>
        {
            if (v is "x6" or "x8" && !License.Allowed(PremiumFeature.UltraMultiplier)) return LockedUltra("6배·8배는");
            if (v is "auto" or "x3" or "x4" && !License.Allowed(PremiumFeature.AutoAndHighMultiplier)) return Locked("자동·3배·4배");
            vm.Mode = v; return true;
        });
        Segment(MaxSeg, vm.MaxMul.ToString(CultureInfo.InvariantCulture), v =>
        {
            if (v is "6" or "8" && !License.Allowed(PremiumFeature.UltraMultiplier)) return LockedUltra("6배·8배는");
            if (v != "2" && !License.Allowed(PremiumFeature.AutoAndHighMultiplier)) return Locked("자동 최대 3·4배");
            vm.MaxMul = int.Parse(v, CultureInfo.InvariantCulture); return true;
        });
        Segment(QualitySeg, vm.Quality, v =>
        {
            if (v == "quality" && !License.Allowed(PremiumFeature.QualityMode)) return Locked("품질 모드");
            vm.Quality = v; return true;
        });
        Segment(CaptureSeg, vm.Capture, v => { vm.Capture = v; return true; });
        Segment(TargetSeg, vm.TargetFps.ToString(CultureInfo.InvariantCulture), v =>
        {
            vm.TargetFps = int.Parse(v, CultureInfo.InvariantCulture);
            TargetBox.Text = "";
            return true;
        });
        TargetBox.LostFocus += (_, _) => ApplyTarget();
        TargetBox.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) ApplyTarget(); };
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.Mode)) Select(ModeSeg, vm.Mode);
            if (e.PropertyName == nameof(vm.MaxMul)) Select(MaxSeg, vm.MaxMul.ToString(CultureInfo.InvariantCulture));
            if (e.PropertyName == nameof(vm.Quality)) Select(QualitySeg, vm.Quality);
            if (e.PropertyName == nameof(vm.SelectedGpu) && vm.SelectedGpu is { Value: not "same" } &&
                !License.Allowed(PremiumFeature.DualGpu))
            {
                LockedUltra("듀얼 GPU는");
                vm.SelectedGpu = vm.Gpus.FirstOrDefault();
            }
        };

        // Starting goes through protection mode and then the game notice (stopping does not). Protection mode is
        // decided again inside the engine's start, so this check only spares a notice for a start that cannot happen.
        StartButton.Click += async (_, _) => { if (vm.Running || (CompatAllows() && await ConfirmGameUseAsync())) vm.Toggle(); };
        AmdSoftwareButton.Click += (_, _) => vm.OpenAmd();
        RefreshButton.Click += async (_, _) => await vm.RefreshAsync();
        ApplyButton.Click += async (_, _) => { if (vm.Running || (CompatAllows() && await ConfirmGameUseAsync())) vm.Restart(); };
        CompatNoteText.Text = CompatNote;
        ConsentButton.Click += async (_, _) => await AskConsentAsync();
        WithdrawConsentButton.Click += (_, _) => vm.WithdrawConsent();
        CompatReportButton.Click += async (_, _) => await ReportAsync();
        CompatListButton.Click += async (_, _) => { if (TopLevel.GetTopLevel(this) is Window owner) await new GameCompatListDialog().ShowDialog(owner); };
        GameNoteText.Text = GameNotice.Short;
        GameNoteMore.Content = GameNotice.More;
        GameNoteMore.Click += async (_, _) => { if (TopLevel.GetTopLevel(this) is Window owner) await new GameNoticeDialog(ask: false).ShowDialog(owner); };
        DefaultsButton.Click += (_, _) =>
        {
            vm.DlssMode = false;
            vm.ForgetChoice();   // the choice PC 맞춤 추천 saved: the page starts from the plan's defaults again
            vm.Mode = FrameGenViewModel.DefaultMode; vm.MaxMul = FrameGenViewModel.DefaultMaxMul; vm.Quality = "balanced"; vm.Upscale = false; vm.Sharpness = 0.5; vm.Capture = "wgc"; vm.TargetFps = 0;
            TargetBox.Text = ""; Select(TargetSeg, "0");
            Select(ModeSeg, vm.Mode); Select(MaxSeg, vm.MaxMul.ToString(CultureInfo.InvariantCulture)); Select(QualitySeg, "balanced"); Select(CaptureSeg, "wgc");
        };
        vm.HistoryChanged += () => Chart.SetData(vm.History);

        PageScroll.SizeChanged += (_, e) => Arrange(e.NewSize);

        // Windows: native/sbfe2 (output = source x multiplier, no wait for the refresh, never rests or stops by itself,
        // quality steps down under load, added latency measured inside the engine). macOS: native/framegen-mac.
        bool win = Platform.IsWindows;
        if (win)
        {
            LatencyLabel.Text = "추가 지연 (엔진 측정)";
            ModeHint.Text = "자동 = 마지막으로 고른 배수, 처음에는 2배 · 배수는 직접 고른 대로만 바뀌어요";
        }
        NoteText.Text =
            (win
                ? "· 보간은 다음 프레임을 기다려서 지연이 늘어나요(원본 1프레임 + 처리 시간). 경쟁 게임에는 권장하지 않아요. '추가 지연'은 엔진이 게임 화면을 받은 때부터 그 화면을 다시 내보낼 때까지 엔진 안에서 잰 시간이에요. 게임 화면이 캡처되기 전, 모니터 표시, 마우스 · 키보드 입력에 걸리는 시간은 빠져 있어서 실제로는 더 커요.\n"
                : "· 보간은 다음 프레임을 기다려서 지연이 늘어나요(원본 1프레임 + 처리 시간). 경쟁 게임에는 권장하지 않아요. '추가 지연 (추정)'은 잰 값이 아니고, 캡처, 모니터 표시, 마우스 · 키보드 입력에 걸리는 시간은 빠져 있어서 실제로는 더 클 수 있어요.\n") +
            "· HDR은 지원하지 않아요. 켜면 밝기와 색이 달라질 수 있으니 Windows와 게임의 HDR을 끄고 쓰세요.\n" +
            "· 6배·8배와 듀얼 GPU는 울트라 플랜 전용이에요.\n" +
            (win
                ? "· 출력은 원본 FPS × 배수예요. 엔진은 모니터 주사율에 맞춰 기다리지 않아서, 주사율이 고정된 모니터에서 출력이 주사율과 맞지 않으면 화면 간격이 고르지 않게 보일 수 있어요. G-SYNC · FreeSync 같은 가변 주사율(VRR) 모니터를 권해요. 주사율보다 많은 프레임은 표시되지 않고 GPU만 더 써요.\n" +
                  "· 엔진은 프레임 생성을 스스로 쉬거나 끄지 않아요. 그래픽카드가 따라가지 못하면 품질을 한 단계씩 낮추고, 가장 낮은 단계에서도 느리면 한 번 알려 드려요. 그때 게임이 끊기면 프레임 생성을 끄거나 게임 그래픽 설정을 낮춰 보세요.\n"
                : "· '출력 프레임'을 고르지 않으면 모니터 주사율까지 나와요. 모니터는 주사율만큼만 보여 줘서, 그보다 높게 고른 프레임은 표시되지 않고 GPU만 더 써요.\n" +
                  "· 프레임 생성에는 GPU 여유가 필요해요. 게임이 GPU를 다 쓰면 출력이 원본보다 적어질 수 있어서, 그때는 생성을 멈추고 게임 화면을 그대로 보여 줘요. 게임 프레임을 제한하면 여유가 생기고 결과도 더 고르게 나와요. 그래픽 카드 사양이 낮으면 게임 프레임을 지금의 4분의 3쯤으로 제한하고 2배부터 시작해 보세요.\n") +
            "· 듀얼 GPU는 느려질 수도 있어요. 켜기 전과 후를 재서 효과가 있을 때만 쓰세요.\n" +
            (Platform.IsMac
                ? "· macOS: 처음 실행할 때 '화면 기록' 권한이 필요해요. 업스케일 중에는 실제 커서가 게임 창 안에 머물러요."
                : "· 게임은 테두리 없는 창 또는 창 모드로 실행하세요.");
        if (Platform.IsMac) UpscaleHint.Text = "화면 비율 유지 · 마우스 커서가 있는 게임은 커서 위치가 다르게 보일 수 있어요";

        // a game started after the last look has to reach the list without the user knowing about ↻
        AttachedToVisualTree += async (_, _) => { if (!vm.Running) await vm.RefreshAsync(); };
        WindowBox.DropDownOpened += async (_, _) => { if (!vm.Running) await vm.RefreshAsync(); };
    }

    // Two columns side by side need this much; below it the settings go under the measurements. The height is what the
    // columns need before they would cut something off: a lower window scrolls the page.
    private const double TwoColumnsWidth = 1120, BodyHeight = 980;
    private bool? _stacked;

    private void Arrange(Avalonia.Size room)
    {
        bool stacked = room.Width < TwoColumnsWidth;
        PageBody.Height = stacked ? double.NaN : Math.Max(room.Height, BodyHeight);
        if (stacked == _stacked) return;
        _stacked = stacked;
        PageColumns.ColumnDefinitions = new ColumnDefinitions(stacked ? "*" : "1.25*,20,*");
        PageColumns.RowDefinitions = new RowDefinitions(stacked ? "Auto,20,Auto" : "*");
        Grid.SetColumn(SettingsCard, stacked ? 0 : 2);
        Grid.SetRow(SettingsCard, stacked ? 2 : 0);
    }

    public const string CompatNote =
        "안티치트가 있거나 목록에서 제한·비권장인 게임에서는 기본으로 프레임 생성과 업스케일을 켜지 않아요. 설정이나 유료 플랜으로는 풀리지 않고, " +
        "사용자가 그 게임 하나에 직접 동의했을 때만 켤 수 있어요. 게임사가 공식적으로 제한한 게임은 약관 위반과 계정 조치 가능성을 따로 알리는 별도 동의(두 항목 확인, 10초 대기)를 해야 켜져요. " +
        "실행 중에 안티치트가 나타나면 바로 멈춰요(동의한 게임은 동의할 때 없던 안티치트일 때). 감지는 놓칠 수 있고, 여기서 켤 수 있다고 나와도 계정 조치가 없다는 뜻은 아니에요.";

    /// '이 게임에서 내 책임으로 사용하기…': the consent dialog for the chosen game, then the record (looked at again).
    private bool _askingConsent;
    private async Task AskConsentAsync()
    {
        if (_askingConsent || TopLevel.GetTopLevel(this) is not Window owner) return;
        await _vm.UpdateCompatAsync();
        if (!_vm.ConsentOffer || _vm.CompatDetection is not { } d) return;
        _askingConsent = true;
        try
        {
            var dialog = new ProtectedConsentDialog(d, CompatConsent.Official(d, GameCompatGuard.Db));
            if (await dialog.ShowDialog<bool>(owner)) _vm.GiveConsent(dialog.Strong);
            else _vm.Notice("동의하지 않았어요. 이 게임은 그대로 막혀 있어요.");
        }
        finally { _askingConsent = false; }
    }

    private bool CompatAllows()
    {
        if (_vm.CompatPreCheck() is not { } reason) return true;
        _vm.Notice("켜지 않았어요: " + reason);
        return false;
    }

    /// '호환성 문제 신고': the report text (no personal data) to the clipboard, then the official Discord.
    private async Task ReportAsync()
    {
        if (_vm.CompatDetection is not { } d || _vm.CompatDecisionNow is not { } decision)
        {
            await _vm.UpdateCompatAsync();
            if (_vm.CompatDetection is not { } d2 || _vm.CompatDecisionNow is not { } dec2) { _vm.Notice("게임 창을 먼저 고르세요. 고른 게임의 정보를 신고에 넣어요."); return; }
            (d, decision) = (d2, dec2);
        }
        var p = CompatReport.Build(Updater.CurrentVersion.Split('+')[0], GameCompatGuard.Db.Revision, GameCompatGuard.OsText, d, decision);
        var text = CompatReport.Text(p, d.Entry?.Name, d.Entry is { } e ? CompatText.Korean(e.Status) : null);
        bool copied = false;
        try { if (TopLevel.GetTopLevel(this)?.Clipboard is { } board) { await board.SetTextAsync(text); copied = true; } }
        catch (Exception) { }
        bool opened = await Ui.OpenUrl(this, CompatReport.DiscordUrl);
        _vm.Notice((copied ? "신고 내용을 복사했어요(게임 실행 파일 이름, 상태, 앱 버전만 들어 있어요). " : "신고 내용을 복사하지 못했어요. ") +
                   (opened ? "열린 Discord에 붙여 넣어 주세요." : $"브라우저를 열지 못했어요. 이 주소로 들어가 붙여 넣어 주세요: {CompatReport.DiscordUrl}"));
    }

    /// A number typed in the box: Enter or leaving it. Empty leaves the choice as it is.
    private bool _asking;

    /// Before frame generation or upscaling starts from this page: the game notice, until '다시 보지 않기' was ticked
    /// with a confirm (game-notice.json). True = start. '취소', the X or a second click while it is open = do not start.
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
            if (!start) _vm.Notice("프레임 생성을 켜지 않았어요.");
            return start;
        }
        finally { _asking = false; }
    }

    private void ApplyTarget()
    {
        var text = TargetBox.Text?.Trim() ?? "";
        if (text.Length == 0) return;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int fps) ||
            fps < FrameGenViewModel.MinTargetFps || fps > FrameGenViewModel.MaxTargetFps)
        {
            _vm.Notice($"출력 프레임은 {FrameGenViewModel.MinTargetFps}에서 {FrameGenViewModel.MaxTargetFps} 사이 숫자로 적어 주세요.");
            TargetBox.Text = "";
            return;
        }
        _vm.TargetFps = fps;
        Select(TargetSeg, fps.ToString(CultureInfo.InvariantCulture));
    }

    private bool Locked(string what)
    {
        _vm.Notice($"{what}은(는) 프로 기능이에요. 왼쪽 '★ 플랜'에서 열 수 있어요.");
        return false;
    }

    private bool LockedUltra(string what)
    {
        _vm.Notice($"{what} 울트라 플랜 전용이에요. 왼쪽 '★ 플랜'에서 확인하세요.");
        return false;
    }

    /// onPick returns false to refuse the choice (selection snaps back).
    private static void Segment(StackPanel group, string current, Func<string, bool> onPick)
    {
        group.Tag = current;
        foreach (var t in group.Children.OfType<ToggleButton>())
        {
            t.IsChecked = (string?)t.Tag == current;
            t.Click += (s, _) =>
            {
                var picked = (ToggleButton)s!;
                if (onPick((string)picked.Tag!)) group.Tag = picked.Tag;
                Select(group, (string)group.Tag!);
            };
        }
    }

    private static void Select(StackPanel group, string value)
    {
        group.Tag = value;   // a refused pick snaps back to this
        foreach (var t in group.Children.OfType<ToggleButton>()) t.IsChecked = (string?)t.Tag == value;
    }
}
