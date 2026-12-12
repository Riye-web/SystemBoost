// What a buyer sees before paying and can keep afterwards: the seller's details, the licence agreement, the
// withdrawal and refund terms, and the minors notice. The words are in Services/PurchaseTerms.cs. Same on Windows and macOS.
// The seller's details are the dashboard's 고객센터 settings (config:support, GET /support/info), the same as
// 고객센터 → 판매자 정보 and /help. Only fields with a value are shown: an empty field gets no line, so nothing hints
// at a registration number that does not exist.
//   BlockedGames()  ★ 플랜 and the plan window, above the prices: the paid features stay off in games with an anti-cheat
//   BeforePaying()  ★ 플랜, in the buy card above the pay button
//   Receipt(...)    KeyDialog, once a key arrived: a purchase confirmation to copy or save
//   Seller(...)     the seller's details as rows (고객센터 → 판매자 정보 uses it too)
// The screen and the copied or saved text are Korean only.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using SystemBoost.App.Services;

namespace SystemBoost.App.Pages;

internal static class PurchaseInfo
{
    public static int WithdrawDays(SupportInfo info) => Math.Max(PurchaseTerms.LegalDays, info.RefundDays);

    private const string NotEntered = "판매자가 아직 입력하지 않았어요";
    private const string NotLoaded = "판매자 정보를 불러오지 못했어요. 인터넷에 연결되면 다시 보여요.";

    // ------------------------------------------------------------ the games it does not work in
    /// Counted from the compatibility list in use (CompatOverview.BuyingNote), with the list one click away.
    public static Control BlockedGames()
    {
        var p = new StackPanel { Spacing = 8 };
        var note = Ui.Text(BlockedGamesText(), "label", wrap: true);
        p.Children.Add(note);
        var list = Ui.Button("막힌 게임 목록 보기", "ghost");
        list.HorizontalAlignment = HorizontalAlignment.Left;
        list.Click += async (_, _) => { if (TopLevel.GetTopLevel(list) is Window owner) await new GameCompatListDialog().ShowDialog(owner); };
        p.Children.Add(list);
        p.AttachedToVisualTree += (_, _) => note.Text = BlockedGamesText();   // a newer list may have arrived
        var card = Ui.Card(p, "note");
        card.BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#FF7A1A"));
        card.BorderThickness = new Thickness(1);
        return card;
    }
    private static string BlockedGamesText() => Services.GameCompat.CompatOverview.Of(Services.GameCompat.GameCompatGuard.Db).BuyingNote();

    // ------------------------------------------------------------ the seller
    /// Only the fields the seller filled in, labelled as on 고객센터 and /help.
    public static List<(string Label, string Value)> SellerRows(SupportSeller s) => s.Rows();   // SellerInfo.cs

    /// The filled-in fields as rows; with none, one line that says why.
    public static Control Seller(SupportSeller s, bool reachable)
    {
        var rows = SellerRows(s);
        if (rows.Count == 0) return Ui.Text(reachable ? NotEntered : NotLoaded, "muted", wrap: true);
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("170,*"), RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", rows.Count))) };
        for (int i = 0; i < rows.Count; i++)
        {
            var left = Ui.Text(rows[i].Label, "muted");
            var right = new SelectableTextBlock { Text = rows[i].Value, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
            right.Classes.Add("label");
            Grid.SetRow(left, i);
            Grid.SetRow(right, i);
            Grid.SetColumn(right, 1);
            g.Children.Add(left);
            g.Children.Add(right);
        }
        return g;
    }

    // ------------------------------------------------------------ before paying (★ 플랜)
    /// The seller, the agreement and the withdrawal terms, filled in once the seller's details have loaded.
    public static Control BeforePaying()
    {
        var p = new StackPanel { Spacing = 6 };
        var head = Ui.Text("결제 전에 확인해 주세요", "label");
        head.FontWeight = Avalonia.Media.FontWeight.Bold;
        p.Children.Add(head);
        p.Children.Add(Ui.Text("판매자", "muted"));
        var seller = new ContentControl { Content = Ui.Text("불러오는 중…", "muted") };
        p.Children.Add(seller);
        p.Children.Add(Ui.Text(BlockedGamesText(), "label", wrap: true));
        var terms = new StackPanel { Spacing = 6 };
        void Terms(int days)
        {
            terms.Children.Clear();
            foreach (var (line, i) in PurchaseTerms.BeforePaying(days).Select((l, i) => (l, i))) terms.Children.Add(Ui.Text(line, i < 3 ? "label" : "muted", wrap: true));
        }
        Terms(PurchaseTerms.LegalDays);
        p.Children.Add(terms);
        p.Children.Add(Links());
        p.AttachedToVisualTree += async (_, _) =>
        {
            var info = await Support.InfoAsync();
            seller.Content = Seller(info.Seller, info.Reachable);
            Terms(WithdrawDays(info));
        };
        var card = Ui.Card(p, "note");
        card.Margin = new Thickness(0, 4, 0, 0);
        return card;
    }

    /// "사용권 계약 보기" and "개인정보 처리방침 보기".
    private static Control Links()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var eula = Ui.Button("사용권 계약 보기", "ghost");
        eula.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(eula) is Window owner) await new EulaDialog(consent: false).ShowDialog(owner);
        };
        row.Children.Add(eula);
        var status = Ui.Text("", "muted", wrap: true);
        status.IsVisible = false;
        row.Children.Add(Ui.PrivacyButton(status));
        var p = new StackPanel { Spacing = 6 };
        p.Children.Add(row);
        p.Children.Add(status);
        return p;
    }

    // ------------------------------------------------------------ after the key arrived (KeyDialog)
    /// A purchase confirmation the buyer can copy or save: plan, order code, price, dates, how it is paid, the
    /// agreement's version, the withdrawal and refund terms and the seller. keys = how many keys the order gave (a bundle has one per PC).
    public static Control Receipt(string key, int keys)
    {
        var typed = License.Inspect(key, out _);
        var p = new StackPanel { Spacing = 6 };
        p.Children.Add(Ui.Text("구매 확인서 (보관용)", "h2"));
        p.Children.Add(Ui.Text("계약 내용이에요. 복사하거나 파일로 저장해 두세요.", "muted", wrap: true));
        var body = new StackPanel { Spacing = 4 };
        foreach (var line in Lines(key, typed, keys, Support.Fallback)) body.Children.Add(Ui.Text(line, "label", wrap: true));
        p.Children.Add(body);
        var seller = new ContentControl();
        p.Children.Add(Ui.Text("판매자", "muted"));
        p.Children.Add(seller);

        var info = Support.Fallback;
        p.AttachedToVisualTree += async (_, _) =>
        {
            info = await Support.InfoAsync();
            body.Children.Clear();
            foreach (var line in Lines(key, typed, keys, info)) body.Children.Add(Ui.Text(line, "label", wrap: true));
            seller.Content = Seller(info.Seller, info.Reachable);
        };
        seller.Content = Ui.Text("불러오는 중…", "muted");

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var copy = Ui.Button("확인서 복사", "ghost");
        copy.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(copy)?.Clipboard is { } board) await board.SetTextAsync(Text(key, typed, keys, info));
            copy.Content = "복사했어요";
        };
        bar.Children.Add(copy);
        var save = Ui.Button("확인서 저장", "ghost");
        save.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(save)?.StorageProvider is not { } storage) return;
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Lang.T("구매 확인서 저장"), SuggestedFileName = Lang.T("SystemBoost 구매 확인서.txt"), DefaultExtension = "txt",
                FileTypeChoices = new[] { new FilePickerFileType(Lang.T("텍스트")) { Patterns = new[] { "*.txt" } } },
            });
            if (file == null) return;
            await using var s = await file.OpenWriteAsync();
            await using var w = new System.IO.StreamWriter(s, new System.Text.UTF8Encoding(false));
            await w.WriteAsync(Text(key, typed, keys, info));
            save.Content = "저장했어요";
        };
        bar.Children.Add(save);
        var eula = Ui.Button("사용권 계약 보기", "ghost");
        eula.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(eula) is Window owner) await new EulaDialog(consent: false).ShowDialog(owner);
        };
        bar.Children.Add(eula);
        p.Children.Add(bar);
        // scrolls by itself: the key window has no scroll bar and grows with its content (a bundle's key box is taller)
        return new ScrollViewer { Content = Ui.Card(p, "note"), MaxHeight = keys > 1 ? 240 : 360, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }

    private static string PlanName(string plan) => plan switch { "biz" => "산업", "ultra" => "울트라", _ => "프로" };

    /// The confirmation's lines in Korean (controls translate themselves; Text() translates for the clipboard).
    private static IReadOnlyList<string> Lines(string key, TypedKey? typed, int keys, SupportInfo info)
    {
        var k = typed?.Info;
        var facts = new PurchaseFacts(k == null ? "" : PlanName(k.Plan), keys, License.OrderOf(key) ?? "", License.PriceOf(key) ?? "",
                                      k?.Issued, k?.Expires, k?.Sub != null, typed?.Id ?? "", KeyRead: k != null);
        return PurchaseTerms.Confirmation(facts, WithdrawDays(info), info.Seller.Address.Trim().Length > 0, Eula.Version, License.ServerUrl + "/help");
    }

    private static string Text(string key, TypedKey? typed, int keys, SupportInfo info)
    {
        var all = new List<string> { Lang.T("SystemBoost 구매 확인서"), "" };
        all.AddRange(Lines(key, typed, keys, info).Select(Lang.T));
        all.Add("");
        all.Add(Lang.T("판매자"));
        var rows = SellerRows(info.Seller);
        if (rows.Count == 0) all.Add(Lang.T(info.Reachable ? NotEntered : NotLoaded));
        foreach (var (label, value) in rows) all.Add($"{Lang.T(label)}: {value}");
        return string.Join(Environment.NewLine, all) + Environment.NewLine;
    }
}
