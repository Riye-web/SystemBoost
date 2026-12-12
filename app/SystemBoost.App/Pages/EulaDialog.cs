// The licence agreement inside the app, the same on Windows and macOS.
// consent: true  - asked at first start (no agreement on this PC); Close(true) needs the box ticked, the X counts as no.
// consent: false - read again from Settings (and the earlier version, while it still binds).
// EulaDialog(decision) - a newer version (Article 13): what changes and from when. Before the effective date "나중에"
//   keeps the earlier agreement (Answer.Later, the X too); from that day the choice is agree or stop (Answer.Quit), with
//   the right to stop using and the refund route spelled out.
// eula.txt is whole lines: "## " heading, "! " bold line. No inline runs, so the text
// stays readable by screen readers.
using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using SystemBoost.App.Services;

namespace SystemBoost.App.Pages;

public sealed class EulaDialog : Window
{
    public enum Answer { Agree, Later, Quit }

    // "꼭 확인할 내용": a summary shown above the contract, not contract text. Changing it does not change
    // Eula.Version, so nobody is asked to agree again; the agreement itself is Assets/eula.txt.
    private static string[] Important()
    {
        var eff = TermsRules.KoDate(TermsRules.Day(Eula.Meta.CurrentVersion.EffectiveDate));
        return new[]
        {
            "잠금을 풀거나 프로그램과 키를 재배포하면 안 돼요. 어기면 키가 막히고 사용권이 끝날 수 있어요. 막힌 이유를 알리고, 고객센터에서 이의를 제기할 수 있어요(제11조 제2항).",
            $"SystemBoost는 모든 게임, 안티치트와 완전히 호환된다고 보장하지 않아요. 쓰기 전에 그 게임의 이용약관과 운영정책을 확인해 주세요. 판매자의 잘못 없이 게임사의 정책이나 정책 위반으로 생긴 계정 정지 · 이용 제한은 법이 허용하는 범위에서 판매자의 책임이 제한될 수 있지만, 판매자의 고의나 과실에 따른 책임과 소비자의 법정 권리는 그대로예요(제5조 제4항, {eff} 시행). 안티치트를 쓰는 게임에서는 시험하지 않았어요.",
            "오버클럭은 게임 강제 종료, 시스템 멈춤, 드라이버 오류를 일으킬 수 있고 보증에 영향을 줄 수 있어요.",
            "키를 받은 날부터 7일 안에 청약을 철회하면, 키를 이미 썼더라도 낸 돈을 모두 돌려드려요. 판매자가 구매할 때 쓸 수 있던 기능이나 게임을 나중에 막거나 없애면, 바뀐 날부터 30일 안에 요청해 지금 이용 기간에 낸 돈과 바뀐 날 뒤에 자동 결제된 돈을 모두 돌려받을 수 있어요(제9조, 제9조의2).",
            $"판매자의 고의나 과실로 생긴 손해는 법령에 따라 배상해요. 경과실은 통상의 손해까지, 지급한 금액과 10만 원 가운데 큰 금액이 한도예요(무료 플랜만 쓰면 10만 원). 생명 · 신체 손해나 표시와 다르게 제공해 생긴 손해에는 이 한도가 없어요(제10조, 바뀐 문구는 {eff} 시행).",
            "사용 통계는 선택이고 처음에는 꺼져 있어요. 아래 '사용 통계 보내기'를 켜면 앱이 켜져 있는 동안 무작위 설치 번호로 판매자 서버에 보내고, 끄면 아무것도 보내지 않아요. 키, 메일, 게임 이름은 보내지 않아요.",
            "추천 코드를 입력하면 코드와 무작위 기기 번호를 판매자 서버로 보내요. 기기 번호는 90일 뒤 지워요.",
        };
    }

    private bool _answered;
    public Answer? Result { get; private set; }

    public EulaDialog(bool consent)
    {
        Init();
        var grid = Frame();
        var head = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 14) };
        head.Children.Add(Ui.Text("사용권 계약", "h1"));
        head.Children.Add(Ui.Text(consent ? "앱을 쓰려면 아래 계약에 동의해야 해요. 동의하지 않으면 앱이 종료돼요." : AcceptedLine(), "sub", wrap: true));
        if (!consent && EarlierStillBinding() is { } earlier) head.Children.Add(earlier);
        Add(grid, head, 0);
        Add(grid, Scroll(Body(consent ? Summary() : null, Eula.Lines())), 1);
        Add(grid, consent ? ConsentFooter() : ReadFooter(), 2);
        Content = grid;
    }

    /// A newer version than the one agreed to (TermsRules.Ask.Change or Required). ShowDialog<Answer>.
    public EulaDialog(TermsRules.Decision change)
    {
        Init();
        var required = change.Ask == TermsRules.Ask.Required;
        var date = change.Deadline is { } d ? TermsRules.KoDate(d) : null;
        var grid = Frame();
        var head = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 14) };
        head.Children.Add(Ui.Text("사용권 계약이 바뀌어요", "h1"));
        head.Children.Add(Ui.Text(
            required
                ? (date is null ? "이 PC에 남은 동의 기록의 판을 확인할 수 없어요. 계속 쓰려면 지금 계약에 동의해 주세요."
                                : $"바뀐 계약이 {date}부터 적용되고 있어요. 계속 쓰려면 바뀐 계약에 동의해 주세요.")
                : $"바뀐 계약은 {date}부터 적용돼요. 그 전까지는 지금까지 동의한 계약이 그대로 적용돼요.",
            "sub", wrap: true));
        Add(grid, head, 0);

        var top = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        top.Children.Add(Changes(change.Changes));
        top.Children.Add(Ui.Card(Rights(required, date), "note"));
        Add(grid, Scroll(Body(top, Eula.Lines())), 1);
        Add(grid, ChangeFooter(required), 2);
        Content = grid;
        // The X: before the effective date the earlier agreement still binds, so it means "나중에"; after, "끝내기".
        Closing += (_, _) =>
        {
            if (_answered) return;
            _answered = true;
            Result = required ? Answer.Quit : Answer.Later;
        };
    }

    private void Init()
    {
        Title = "SystemBoost 사용권 계약";
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://SystemBoost/Assets/SystemBoost.ico")));
        Width = 760; Height = 700;
        MinWidth = 520; MinHeight = 440;
        // The buttons sit at the bottom: they must stay on a small or scaled screen.
        if (Screens.Primary is { } screen)
            Height = Math.Min(Height, screen.WorkingArea.Height / screen.Scaling - 60);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
    }

    private static Grid Frame() => new() { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Margin = new Thickness(24, 20) };

    // The summary scrolls with the contract: outside it, a small window has no room left for the text.
    private static Control Scroll(Control content)
    {
        var body = new Border { Child = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } };
        body.Classes.Add("tile");
        body.Padding = new Thickness(0);
        return body;
    }

    private static void Add(Grid grid, Control child, int row)
    {
        Grid.SetRow(child, row);
        grid.Children.Add(child);
    }

    private static string AcceptedLine() =>
        Eula.AcceptedAt is { } at
            ? $"{at.LocalDateTime.ToString("yyyy년 M월 d일 HH:mm")}에 {Eula.AcceptedVersion} 판 계약에 동의했어요." +
              (Eula.Accepted ? "" : $" 지금 판({Eula.Version})에는 아직 동의하지 않았어요.")
            : "이 PC에 동의 기록이 없어요.";

    // While the agreed version still binds (a newer one is not in force yet), its text is one click away.
    private Control? EarlierStillBinding()
    {
        if (Eula.Accepted || Eula.AcceptedVersion is not { } v || Eula.LinesOf(v) is not { } lines) return null;
        if (TermsRules.ConsentDeadline(Eula.Meta, v) is not { } deadline || TermsRules.TodayKst(DateTimeOffset.Now) >= deadline) return null;
        var b = Ui.Button($"지금 적용되는 계약 보기 ({v} 판, {TermsRules.KoDate(deadline)} 전까지)", "ghost");
        b.HorizontalAlignment = HorizontalAlignment.Left;
        b.Click += async (_, _) => await ReadOnly($"{v} 판 사용권 계약", lines).ShowDialog(this);
        return b;
    }

    private static Window ReadOnly(string title, string[] lines)
    {
        var w = new Window
        {
            Title = title, Width = 720, Height = 640, MinWidth = 480, MinHeight = 400,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://SystemBoost/Assets/SystemBoost.ico"))),
        };
        var grid = Frame();
        Add(grid, Ui.Text(title, "h1"), 0);
        Add(grid, Scroll(Body(null, lines)), 1);
        var close = Ui.Button("닫기", "ghost");
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 12, 0, 0);
        close.Click += (_, _) => w.Close();
        Add(grid, close, 2);
        w.Content = grid;
        return w;
    }

    private static Control Summary()
    {
        var p = new StackPanel { Spacing = 5 };
        p.Children.Add(Ui.Text("꼭 확인할 내용", "h2 accent"));
        foreach (var line in Important()) p.Children.Add(Ui.Text("· " + line, "label", wrap: true));
        var card = Ui.Card(p, "note");
        card.Margin = new Thickness(0, 0, 0, 8);
        return card;
    }

    // What changes, oldest version first, from terms.json (the same summary /terms and the site show).
    private static Control Changes(IReadOnlyList<TermsRules.Version> versions)
    {
        var p = new StackPanel { Spacing = 5 };
        p.Children.Add(Ui.Text("바뀌는 내용", "h2 accent"));
        foreach (var v in versions)
        {
            var when = $"{TermsRules.KoDate(TermsRules.Day(v.EffectiveDate))} 시행 ({v.Id} 판)";
            if (v.Summary is { Length: > 0 } items)
            {
                p.Children.Add(Ui.Text(when, "label", wrap: true));
                foreach (var s in items) p.Children.Add(Ui.Text("· " + s, "label", wrap: true));
            }
            else p.Children.Add(Ui.Text($"{when}: {(string.IsNullOrEmpty(v.Articles) ? "아래 계약 머리말의 개정 시행일을 보세요" : v.Articles)}", "label", wrap: true));
        }
        return Ui.Card(p, "note");
    }

    // The user's choices in plain words (draft wording, to be reviewed before release).
    private static Control Rights(bool required, string? date)
    {
        var p = new StackPanel { Spacing = 5 };
        p.Children.Add(Ui.Text("동의하지 않으면", "h2 accent"));
        if (!required)
        {
            p.Children.Add(Ui.Text($"· {date} 전까지는 지금까지 동의한 계약대로 앱을 그대로 쓸 수 있어요. '나중에'를 누르면 {TermsRules.RemindDays}일 뒤 다시 물어봐요.", "label", wrap: true));
            p.Children.Add(Ui.Text($"· {date}부터는 바뀐 계약에 동의해야 앱을 쓸 수 있어요.", "label", wrap: true));
        }
        else p.Children.Add(Ui.Text("· '동의하지 않고 끝내기'를 누르면 앱이 종료돼요. 앱이 바꾼 설정은 끝낼 때 되돌려요.", "label", wrap: true));
        p.Children.Add(Ui.Text("· 바뀐 계약에 동의하지 않으면 앱 사용을 그만두고 계약을 해지할 수 있어요. 이미 결제한 대금은 관계 법령과 사용권 계약(제9조, 제9조의2)에 따라 돌려받기를 요청할 수 있어요.", "label", wrap: true));
        p.Children.Add(Ui.Text($"· 요청은 앱의 고객센터 '환불 요청'에서, 앱 없이도 {License.ServerUrl}/help 의 '문의하기'(문의 종류 '환불')에서 할 수 있어요.", "label", wrap: true));
        return p;
    }

    private static Control Body(Control? top, string[] lines)
    {
        var p = new StackPanel { Spacing = 6, Margin = new Thickness(18, 14, 26, 18) };   // ScrollViewer padding would push the text past the right edge
        if (top is not null) p.Children.Add(top);
        foreach (var line in lines)
        {
            if (line.Length == 0) continue;
            if (line.StartsWith("## "))
            {
                var heading = Ui.Text(line[3..], "h2 accent", wrap: true);
                heading.Margin = new Thickness(0, 12, 0, 2);
                p.Children.Add(heading);
            }
            else if (line.StartsWith("! "))
            {
                var strong = Ui.Text(line[2..], "label", wrap: true);
                strong.FontWeight = FontWeight.Bold;
                p.Children.Add(strong);
            }
            else p.Children.Add(Ui.Text(line, "label", wrap: true));
        }
        return p;
    }

    private Control ConsentFooter()
    {
        var p = new StackPanel { Spacing = 10, Margin = new Thickness(0, 12, 0, 0) };
        // Usage statistics are a choice of their own, made here before anything is sent (Telemetry waits for this
        // dialog). Always unticked: someone who sent them before chooses again too.
        var stats = new CheckBox { Content = "사용 통계 보내기 (선택)", IsChecked = false };
        p.Children.Add(stats);
        p.Children.Add(Ui.Text("무작위 설치 번호, 앱 버전, 운영체제, 플랜, 프레임 생성 배수, 원클릭 게임 부스트 사용 여부예요. 꺼도 앱은 똑같이 쓸 수 있고, 나중에 설정에서 바꿀 수 있어요.", "muted", wrap: true));
        var agree = new CheckBox { Content = "계약 내용을 읽었고 이 계약에 동의합니다" };
        p.Children.Add(agree);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
        var refuse = Ui.Button("동의하지 않고 끝내기", "ghost");
        refuse.Click += (_, _) => Close(false);
        var accept = Ui.Button("동의하고 시작", "primary");
        accept.IsEnabled = false;
        agree.IsCheckedChanged += (_, _) => accept.IsEnabled = agree.IsChecked == true;
        accept.Click += (_, _) =>
        {
            Telemetry.Choose(stats.IsChecked == true);
            Close(true);
        };
        row.Children.Add(refuse);
        row.Children.Add(accept);
        p.Children.Add(row);
        return p;
    }

    // A change: the usage-statistics choice made earlier stays (Settings changes it), so only the agreement is asked.
    private Control ChangeFooter(bool required)
    {
        var p = new StackPanel { Spacing = 10, Margin = new Thickness(0, 12, 0, 0) };
        var agree = new CheckBox { Content = "바뀐 계약 내용을 읽었고 이 계약에 동의합니다" };
        p.Children.Add(agree);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
        if (!required && Eula.AcceptedVersion is { } v && Eula.LinesOf(v) is { } lines)
        {
            var old = Ui.Button($"지금 적용되는 계약 보기 ({v} 판)", "ghost");
            old.Click += async (_, _) => await ReadOnly($"{v} 판 사용권 계약", lines).ShowDialog(this);
            row.Children.Add(old);
        }
        var no = Ui.Button(required ? "동의하지 않고 끝내기" : "나중에", "ghost");
        no.Click += (_, _) => Finish(required ? Answer.Quit : Answer.Later);
        var yes = Ui.Button("동의하고 계속", "primary");
        yes.IsEnabled = false;
        agree.IsCheckedChanged += (_, _) => yes.IsEnabled = agree.IsChecked == true;
        yes.Click += (_, _) => Finish(Answer.Agree);
        row.Children.Add(no);
        row.Children.Add(yes);
        p.Children.Add(row);
        return p;
    }

    private void Finish(Answer a)
    {
        _answered = true;
        Result = a;
        Close(a);
    }

    private Control ReadFooter()
    {
        var close = Ui.Button("닫기", "ghost");
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 12, 0, 0);
        close.Click += (_, _) => Close();
        return close;
    }
}
