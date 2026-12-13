// '이 게임에서 내 책임으로 사용하기': the consent for one protected game (Services/GameCompat/Pure/CompatConsent.cs), black
// with the orange accent like OverclockConsentDialog. ShowDialog<bool> is true only from '동의하고 사용하기', which needs
// the box ticked (never ticked when the window opens) and ConsentText.WaitSeconds since it opened (the countdown is on
// the button). '취소' is the default and the cancel button and has the focus; Enter never agrees (GuardEnter); the X
// and Esc are '취소' too. The caller writes the record (GameCompatGuard.GiveConsent), for this one game only.
using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using SystemBoost.App.Services.GameCompat;

namespace SystemBoost.App.Pages;

public sealed class ProtectedConsentDialog : Window
{
    private static readonly IBrush Orange = new SolidColorBrush(Color.Parse("#FF7A1A"));

    private readonly CheckBox _box;
    private readonly Button _agree;
    private readonly Stopwatch _shown = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };

    public ProtectedConsentDialog(CompatDetection d)
    {
        Title = ConsentText.Title;
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://SystemBoost/Assets/SystemBoost.ico")));
        Width = 620;
        MinWidth = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        if (Screens.Primary is { } screen) MaxHeight = Math.Max(360, screen.WorkingArea.Height / screen.Scaling - 60);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Margin = new Thickness(24, 20) };

        var head = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 14) };
        var title = Ui.Text(ConsentText.Title, "h1", wrap: true);
        title.FontSize = 22;
        title.FontWeight = FontWeight.Bold;
        title.Foreground = Orange;
        head.Children.Add(title);
        head.Children.Add(Ui.Text(d.GameName, "sub", wrap: true));
        Add(grid, head, 0);

        var body = new StackPanel { Spacing = 10, Margin = new Thickness(14, 12) };
        bool first = true;
        foreach (var line in ConsentText.Lines(d))
        {
            var t = Ui.Text(line, "label", wrap: true);
            t.LineHeight = 22;
            if (first) t.FontWeight = FontWeight.Bold;
            first = false;
            body.Children.Add(t);
        }
        var box = new Border { Child = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } };
        box.Classes.Add("tile");
        Add(grid, box, 1);

        var footer = new StackPanel { Spacing = 12, Margin = new Thickness(0, 14, 0, 0) };
        _box = new CheckBox { IsChecked = false, Content = new TextBlock { Text = ConsentText.Agreement, TextWrapping = TextWrapping.Wrap } };
        _box.IsCheckedChanged += (_, _) => Update();
        footer.Children.Add(_box);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = Ui.Button("취소", "ghost");
        cancel.IsDefault = true;
        cancel.IsCancel = true;
        cancel.Click += (_, _) => Close(false);
        row.Children.Add(cancel);
        _agree = Ui.Button(Countdown(ConsentText.WaitSeconds), "primary");
        _agree.IsEnabled = false;
        _agree.Click += (_, _) => { if (Ready) Close(true); };
        row.Children.Add(_agree);
        footer.Children.Add(row);
        Add(grid, footer, 2);
        Content = grid;

        _timer.Tick += (_, _) => Update();
        OverclockConsentDialog.GuardEnter(this, _agree, () => Close(false));
        Opened += (_, _) =>
        {
            _shown.Start();
            _timer.Start();
            Update();
            Dispatcher.UIThread.Post(() => cancel.Focus(), DispatcherPriority.Input);
        };
        Closed += (_, _) => _timer.Stop();
    }

    private static string Countdown(int left) => left > 0 ? $"{ConsentText.AgreeButton} ({left})" : ConsentText.AgreeButton;

    private int SecondsLeft => _shown.IsRunning ? Math.Max(0, ConsentText.WaitSeconds - (int)Math.Floor(_shown.Elapsed.TotalSeconds)) : ConsentText.WaitSeconds;

    private bool Ready => _box.IsChecked == true && SecondsLeft == 0;

    private void Update()
    {
        int left = SecondsLeft;
        var text = Countdown(left);
        if (_agree.Content as string != text) _agree.Content = text;
        _agree.IsEnabled = Ready;
        if (left == 0 && _box.IsChecked == true) _timer.Stop();
    }

    private static void Add(Grid grid, Control child, int row)
    {
        Grid.SetRow(child, row);
        grid.Children.Add(child);
    }
}
