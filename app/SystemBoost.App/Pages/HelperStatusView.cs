// 부스트 기능 연결: the real state of sb_helper.exe for the dashboard and the settings page. It says "연결됨" only
// when the file is there, its process runs and it answered a ping within the time limit (HelperProbe); otherwise
// the state (파일 없음 / 시작 실패 / 응답 없음 / 권한 거부), the cause, what to do, and '다시 연결'.
// Looking never brings up the administrator prompt: a running administrator helper is pinged, otherwise a plain one
// (no prompt, this user's rights) is started, pinged and closed. Only '다시 연결' after a refused or failed
// administrator start asks Windows again, and not while a game is in front (BoostHelper.EnsureAsync).
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SystemBoost.App.Services;
using System;
using System.IO;
using System.Runtime.Versioning;
using System.Threading.Tasks;

namespace SystemBoost.App.Pages;

[SupportedOSPlatform("windows")]
public sealed class HelperStatusView : UserControl
{
    private static readonly IBrush Orange = new SolidColorBrush(Color.Parse("#FF7A1A"));
    private static readonly IBrush Green = new SolidColorBrush(Color.Parse("#4CC38A"));

    private readonly TextBlock _state = Ui.Text("확인하는 중…", "label");
    private readonly TextBlock _cause = Ui.Text("", "muted", wrap: true);
    private readonly TextBlock _hint = Ui.Text("", "muted", wrap: true);
    private readonly Button _retry = Ui.Button("다시 연결", "ghost");
    private bool _busy;

    public HelperStatusView(bool compact = false)
    {
        var p = new StackPanel { Spacing = 2 };
        p.Children.Add(Ui.Text("부스트 기능 연결", "muted"));
        p.Children.Add(_state);
        p.Children.Add(_cause);
        p.Children.Add(_hint);
        _retry.HorizontalAlignment = HorizontalAlignment.Left;
        _retry.Margin = new Avalonia.Thickness(0, 4, 0, 0);
        p.Children.Add(_retry);
        Content = p;
        _retry.Click += async (_, _) => await RefreshAsync(retry: true);
        AttachedToVisualTree += async (_, _) => await RefreshAsync(retry: false);
        BoostHelper.StatusChanged += OnChanged;
        DetachedFromVisualTree += (_, _) => BoostHelper.StatusChanged -= OnChanged;
    }

    private void OnChanged() => Dispatcher.UIThread.Post(() => { if (!_busy) Show(BoostHelper.Admin.LastReport.State == HelperState.NotChecked ? null : BoostHelper.Admin.LastReport); });

    /// The state now. retry: after a refused or failed administrator start, ask Windows again.
    public static async Task<HelperReport> CurrentAsync(bool retry)
    {
        if (!File.Exists(BoostHelper.HelperPath))
            return new HelperReport(HelperState.FileMissing, "sb_helper.exe가 앱 폴더에 없어요");
        var admin = BoostHelper.Admin;
        if (admin.Running) return await admin.CheckAsync();
        if (admin.LastReport.State is HelperState.Denied or HelperState.StartFailed or HelperState.NoResponse)
        {
            if (!retry) return admin.LastReport;
            var e = await admin.EnsureAsync();
            if (e == BoostHelper.DeferredText) return new HelperReport(admin.LastReport.State, "게임 화면이 앞에 있어서 관리자 확인 창을 띄우지 않았어요", true);
            return admin.LastReport;
        }
        using var plain = new BoostHelper(elevated: false);
        await plain.EnsureAsync();
        return plain.LastReport;
    }

    private async Task RefreshAsync(bool retry)
    {
        if (_busy) return;
        _busy = true;
        _retry.IsEnabled = false;
        _state.Text = retry ? "다시 연결하는 중…" : "확인하는 중…";
        _state.Foreground = null;
        try { Show(await CurrentAsync(retry)); }
        catch (Exception ex) { Show(new HelperReport(HelperState.NoResponse, "확인하지 못했어요: " + ex.Message)); }
        finally { _busy = false; _retry.IsEnabled = true; }
    }

    private void Show(HelperReport? r)
    {
        if (r == null) return;
        _state.Text = r.Label;
        _state.Foreground = r.Connected ? Green : Orange;
        _cause.Text = r.Cause;
        _hint.Text = r.Hint;
        _retry.Content = r.Connected ? "다시 확인" : "다시 연결";
    }
}
