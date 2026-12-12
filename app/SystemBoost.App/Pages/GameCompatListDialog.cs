// '알려진 게임 목록' on the frame-generation page: the games in the compatibility list (Assets/game-compat.json), each
// with its status, anti-cheat, the date it was checked and the official pages it rests on. Black with the orange
// accent like GameNoticeDialog. Read-only: nothing here changes a decision.
using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using SystemBoost.App.Services.GameCompat;

namespace SystemBoost.App.Pages;

public sealed class GameCompatListDialog : Window
{
    private static readonly IBrush Orange = new SolidColorBrush(Color.Parse("#FF7A1A"));

    public GameCompatListDialog()
    {
        Title = "알려진 게임 목록";
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://SystemBoost/Assets/SystemBoost.ico")));
        Width = 720;
        Height = 640;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var db = GameCompatGuard.Db;
        var p = new StackPanel { Spacing = 12, Margin = new Thickness(24, 20) };
        var title = Ui.Text("게임 호환성 목록", "h2");
        title.Foreground = Orange;
        p.Children.Add(title);
        p.Children.Add(Ui.Text(db.LoadError.Length > 0
            ? "호환성 목록을 읽지 못했어요. 안티치트 감지만으로 판단해요."
            : $"목록 {db.Revision}판 · {db.Updated} 기준. 게임사 약관과 정책은 바뀔 수 있어요. 이 목록은 법률 자문이 아니고, 상태가 '공식 허용 확인'이 아니면 안티치트가 있는 게임에서 프레임 생성, 업스케일, 화면 캡처, FPS 표시 창, FPS 측정, 게임별 설정을 켜지 않아요. 기능별 이유는 '호환성 검사'에서 볼 수 있어요.",
            "muted", wrap: true));

        foreach (var g in db.Games.OrderBy(g => g.Name, StringComparer.CurrentCulture))
        {
            var card = new StackPanel { Spacing = 4 };
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(Ui.Text(g.Name, "label"));
            card.Children.Add(head);
            var acs = string.Join(", ", g.AntiCheat.Select(id => db.AntiCheat(id)?.Name ?? id));
            card.Children.Add(Ui.Text($"실행 파일: {string.Join(", ", g.Exe)}", "muted", wrap: true));
            card.Children.Add(Ui.Text($"안티치트: {(acs.Length > 0 ? acs : "목록에 없음")} · 확인일 {g.Checked}", "muted", wrap: true));
            var d = new CompatDetection(new GameTarget(g.Exe[0], null, null), g, Array.Empty<AntiCheatHit>(), true)
            {
                Emergency = db.Emergency.Where(e => e.Game == "*" || e.Game == g.Id).ToList(),
                EntryExpired = g.ExpiredOn(DateTime.Now.ToString("yyyy-MM-dd")),
            };
            // the result first, then why: every status but an official allowance ends in the same block
            head.Children.Add(Ui.Badge((CompatPolicy.Decide(CompatFeature.FrameGeneration, d, db.Revision).Allowed ? "프레임 생성 켤 수 있어요" : "프레임 생성 안 돼요") + " · " + CompatText.Korean(g.Status)));
            string On(CompatFeature f) => CompatPolicy.Decide(f, d, db.Revision).Allowed ? "켤 수 있어요" : "안 돼요";
            card.Children.Add(Ui.Text($"프레임 생성: {On(CompatFeature.FrameGeneration)} · 업스케일: {On(CompatFeature.Upscaling)} · " +
                                      $"FPS 표시 창: {On(CompatFeature.Overlay)} · 모니터링: {On(CompatFeature.CpuMonitoring)}" +
                                      (g.ValidUntil.Length > 0 ? $" · 다음 확인 예정 {g.ValidUntil}" : ""), "muted", wrap: true));
            if (g.Notes.Length > 0) card.Children.Add(Ui.Text("메모: " + g.Notes, "muted", wrap: true));
            foreach (var s in g.Sources)
            {
                var link = Ui.Button(s.Url, "ghost");
                link.HorizontalAlignment = HorizontalAlignment.Left;
                link.FontSize = 11;
                link.Click += async (_, _) => await Ui.OpenUrl(link, s.Url);
                card.Children.Add(link);
            }
            p.Children.Add(Ui.Card(card));
        }

        var close = Ui.Button("닫기", "ghost");
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.IsDefault = close.IsCancel = true;
        close.Click += (_, _) => Close();
        p.Children.Add(close);
        Content = new ScrollViewer { Content = p };
        Ui.FitScreen(this);
    }
}
