// The game-use notice (GameNotice) in a window, black with the orange accent like OverclockConsentDialog.
//   ask: true   before frame generation or upscaling starts from the frame-generation page: '확인하고 켜기' gives true,
//               '취소' (default and cancel button, with the focus; Enter never starts) and the X give false.
//               '다시 보지 않기' is read with DontShowAgain after it closes.
//   ask: false  '자세히' on the page: the same text and '닫기'.
using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using SystemBoost.App.Services;

namespace SystemBoost.App.Pages;

public sealed class GameNoticeDialog : Window
{
    private static readonly IBrush Orange = new SolidColorBrush(Color.Parse("#FF7A1A"));
    private readonly CheckBox? _again;

    public bool DontShowAgain => _again?.IsChecked == true;

    public GameNoticeDialog(bool ask)
    {
        Title = "게임과 함께 쓰기";
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://SystemBoost/Assets/SystemBoost.ico")));
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var p = new StackPanel { Spacing = 12, Margin = new Thickness(24, 20) };
        var title = Ui.Text(GameNotice.Title, "h2", wrap: true);
        title.Foreground = Orange;
        title.FontWeight = FontWeight.Bold;
        p.Children.Add(title);
        var game = Ui.Text(GameNotice.Game, "label", wrap: true);
        game.FontWeight = FontWeight.Bold;
        game.LineHeight = 22;
        p.Children.Add(game);
        var fact = Ui.Text(GameNotice.Fact, "label", wrap: true);
        fact.LineHeight = 22;
        p.Children.Add(fact);
        p.Children.Add(Ui.Text("사용권 계약 제5조(게임과 안티치트)에 같은 내용이 있어요.", "muted", wrap: true));

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        var cancel = Ui.Button(ask ? "취소" : "닫기", "ghost");
        cancel.IsDefault = true;
        cancel.IsCancel = true;
        cancel.Click += (_, _) => Close(false);
        Button? start = null;
        if (ask)
        {
            _again = new CheckBox { Content = "다시 보지 않기", VerticalAlignment = VerticalAlignment.Center };
            p.Children.Add(_again);
            start = Ui.Button("확인하고 켜기", "primary");
            start.Click += (_, _) => Close(true);
        }
        row.Children.Add(cancel);
        if (start != null) row.Children.Add(start);
        p.Children.Add(row);
        Content = new ScrollViewer { Content = p, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Ui.FitScreen(this);

        OverclockConsentDialog.GuardEnter(this, start, () => Close(false));
        Opened += (_, _) => Dispatcher.UIThread.Post(() => cancel.Focus(), DispatcherPriority.Input);
    }
}
