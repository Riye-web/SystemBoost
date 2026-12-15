// Premium subscription window: plan comparison, monthly / yearly, bundles for several PCs, buy, enter key.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using SystemBoost.App.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace SystemBoost.App.Pages;

public sealed class PremiumPage : UserControl
{
    // Prices shown in the app. TODO: set real prices (must match the shop / Steam).
    public const string PriceMonthly = "₩2,900 / 월";
    public const string PriceYearly = "₩19,900 / 년";
    public const string PriceUltraMonthly = "₩8,900 / 월";
    public const string PriceUltraYearly = "₩59,900 / 년";
    public const string PriceBizMonthly = "₩12,900 / 월";
    public const string PriceBizYearly = "₩89,900 / 년";
    public const string PriceSteamDlc = "₩14,000";
    // Yearly bundles, one key per PC: the price per PC is the yearly price 15% off (5 PCs) or 25% off (10 PCs),
    // rounded down to 100 won, so the discount is at least that.
    // Must match the payment links in the dashboard.
    private static readonly Dictionary<(string tier, int seats), (int total, int each)> Bundles = new()
    {
        [("premium", 5)] = (84_500, 16_900), [("premium", 10)] = (149_000, 14_900),
        [("ultra", 5)] = (254_500, 50_900), [("ultra", 10)] = (449_000, 44_900),
        [("biz", 5)] = (382_000, 76_400), [("biz", 10)] = (674_000, 67_400),
    };
    private static readonly int[] SeatChoices = { 1, 5, 10 };

    private readonly TextBlock _state = Ui.Text("", "h2");
    private readonly TextBlock _stateSub = Ui.Text("", "sub", wrap: true);
    private readonly TextBlock _price = Ui.Text(PriceMonthly, "big");
    private readonly TextBox _key = new() { Watermark = "받은 라이선스 키를 붙여 넣으세요", MinWidth = 360 };
    // this PC's key: hidden until '보기', so a screenshot or a screen share does not show it
    private readonly StackPanel _currentPanel = new() { Spacing = 6, IsVisible = false };
    private readonly TextBlock _currentInfo = Ui.Text("", "muted", wrap: true);
    private readonly TextBox _current = new() { IsReadOnly = true, PasswordChar = '•', MinWidth = 360 };
    private readonly Button _currentShow = Ui.Button("보기", "ghost");
    // the key a logout took off this PC that the account cannot give back (License.Released with its text): shown here
    // to copy or register again, so logging out never loses it
    private readonly StackPanel _releasedPanel = new() { Spacing = 6, IsVisible = false };
    private readonly TextBlock _releasedInfo = Ui.Text("", "muted", wrap: true);
    private readonly TextBox _claim = new() { Watermark = "SB-XXXX-XXXX", MaxLength = 40, MinWidth = 200 };
    private readonly TextBlock _claimMsg = Ui.Text("", "muted", wrap: true);
    private readonly StackPanel _otherOrders = new() { Spacing = 6, IsVisible = false };
    private string? _shown;   // the order the order panel shows; null = the newest
    private readonly Button _cancelBtn = Ui.Button("주문 취소", "ghost");
    // Two clicks for what cannot be undone from here: the first click says what will happen, the second does it.
    private readonly Dictionary<Button, object?> _armed = new();
    private bool Confirmed(Button b, string again)
    {
        if (_armed.Remove(b, out var original)) { b.Content = original; return true; }
        _armed[b] = b.Content;
        b.Content = again;
        return false;
    }
    private void Disarm(Button b) { if (_armed.Remove(b, out var original)) b.Content = original; }
    private readonly TextBlock _msg = Ui.Text("", "muted", wrap: true);
    private readonly TextBlock _buyMsg = Ui.Text("", "muted", wrap: true);
    private readonly CheckBox _ticketBox = new() { IsVisible = false };
    private int _ticketPercent;
    private string _plan = "yearly";
    private string _tier = "premium";   // premium, ultra, pro
    private int _seats = 1;             // 5 or 10 = a yearly bundle
    private string PlanId => IdOf(_tier, _plan, _seats);
    private static string IdOf(string tier, string period, int seats) =>
        (tier == "premium" ? "" : tier + "_") + period + (seats > 1 ? "_x" + seats : "");
    private readonly Button _buyBtn = Ui.Button("결제 준비 중", "primary");
    private SalesState _sales = SalesState.Unknown;   // nothing is open until the server says so
    private readonly TextBlock _saleNote = Ui.Text("", "muted", wrap: true);
    private string _method = "card";
    private readonly StackPanel _methodP = new() { Orientation = Orientation.Horizontal };
    private readonly Border _methodBox = new() { HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false };
    private readonly TextBlock _methodNote = Ui.Text("", "muted", wrap: true);
    private readonly StackPanel _paidPanel = new() { Spacing = 8 };
    private readonly TextBox _payer = new() { Watermark = "입금자명 / 결제자 이름", MinWidth = 200, MaxLength = 40 };
    private readonly TextBox _memo = new() { Watermark = "메모 (선택: 결제 수단, 시각 등)", MinWidth = 240, MaxLength = 100 };
    private readonly StackPanel _orderPanel = new() { Spacing = 8, IsVisible = false };
    private readonly TextBlock _orderCode = Ui.Text("", "big");
    private readonly TextBlock _orderSub = Ui.Text("", "muted", wrap: true);
    private readonly TextBlock _keyNote = Ui.Text("", "muted", wrap: true);
    private readonly Border _buyCard;   // always there: the prices ship with the app; closed, it says nothing is sold now
    private readonly TextBlock _notSold = Ui.Text("", "label", wrap: true);
    private readonly Control _beforePaying = PurchaseInfo.BeforePaying();   // seller, agreement, withdrawal and minors notice
    private bool _seller;   // the seller's details are known (SellerInfo.EnoughToSell): without them nothing is sold
    private readonly Border _keyCard;
    private readonly StackPanel _tierP = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _periodP = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _seatsP = new() { Orientation = Orientation.Horizontal };
    private readonly Border _seatsBox = new() { HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false };
    private readonly TextBlock _bundleNote = Ui.Text("", "muted", wrap: true);

    // The rows: Services/Plans/PlanMatrix.cs (checked against PlanRules by SystemBoost.Plans.Tests; the site reads it too).
    internal static readonly PlanRow[] Rows = PlanMatrix.Rows(Platform.IsWindows).ToArray();
    internal static bool SellsBiz => Platform.IsWindows;
    internal const string BoostRow = PlanMatrix.BoostRow;
    private readonly bool _boostReady;

    private Control ReferralCard()
    {
        var p = new StackPanel { Spacing = 10 };
        p.Children.Add(Ui.Text("추천 코드", "h2"));
        p.Children.Add(Ui.Text("추천 코드가 있으면 적어 주세요. 코드에 정해진 플랜을 그 기간 동안 쓸 수 있어요. 기기 한 대에 한 번만 쓸 수 있고, 코드와 무작위 기기 번호를 판매자 서버로 보내요.", "muted", wrap: true));
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var box = new TextBox { Watermark = "추천 코드" };   // no length cap: a key pasted here is told where it goes, not cut off
        var apply = Ui.Button("적용", "primary");
        apply.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(apply, 1);
        var msg = Ui.Text("", "muted", wrap: true);
        apply.Click += async (_, _) =>
        {
            if ((box.Text ?? "").Contains('.')) { msg.Text = "라이선스 키는 위 '라이선스 키' 칸에 넣어 주세요."; return; }
            if (License.NormalizeOrderCode(box.Text) != null) { msg.Text = "주문 코드는 위 '주문 코드로 키 받기' 칸에 넣어 주세요."; return; }
            apply.IsEnabled = false;
            var err = await License.RedeemReferralAsync(box.Text ?? "");
            apply.IsEnabled = true;
            msg.Text = err ?? PlanStatus.Rank switch
            {
                3 => "산업이 켜졌어요. 남은 기간은 위에 표시돼요.",
                2 => "울트라가 켜졌어요. 남은 기간은 위에 표시돼요.",
                _ => "프로가 켜졌어요. 남은 기간은 위에 표시돼요.",
            };
            if (err == null) box.Text = "";
            Refresh();
        };
        row.Children.Add(box);
        row.Children.Add(apply);
        p.Children.Add(row);
        p.Children.Add(msg);
        return p;
    }

    public PremiumPage(bool boostReady)
    {
        _boostReady = boostReady;
        var root = new StackPanel();
        root.Children.Add(Ui.Header("플랜", Platform.IsWindows
            ? "무료로도 기본 기능은 계속 쓸 수 있어요. 프로는 자동·3·4배와 품질 모드를 열고, 울트라는 여기에 6·8배, 듀얼 GPU, 게임별 자동 최적화, GPU 오버클럭, PC 맞춤 추천까지 더해요. 산업은 울트라에 방송 모드, 업무 모드, 시작 프로그램 정리를 더해요. 효과는 게임과 PC마다 달라요. 무료 플랜의 프레임 생성 2배와 벤치마크로 이 PC에서 먼저 확인해 보세요. 유료 플랜에만 있는 기능은 구매 전에 써 볼 수 없어요."
            : "무료로도 기본 기능은 계속 쓸 수 있어요. 프로는 자동·3·4배와 품질 모드를 열고, 울트라는 여기에 6·8배와 듀얼 GPU(내장 + 외장 그래픽이 있는 Intel Mac)까지 더해요. 효과는 게임과 Mac마다 달라요. 무료 플랜의 프레임 생성 2배와 벤치마크로 이 Mac에서 먼저 확인해 보세요. 유료 플랜에만 있는 기능은 구매 전에 써 볼 수 없어요."));

        var status = new StackPanel { Spacing = 4 };
        status.Children.Add(_state);
        status.Children.Add(_stateSub);
        root.Children.Add(Ui.Card(status));
        var blocked = PurchaseInfo.BlockedGames();   // before any price: where the paid features do not work
        blocked.Margin = new Thickness(0, 12);
        root.Children.Add(blocked);
        _priceCard.Child = _priceP;
        _priceCard.Classes.Add("tile");
        _priceCard.Padding = new Thickness(16);
        _priceCard.IsVisible = false;
        root.Children.Add(_priceCard);
        _subCard.Child = _subP;
        _subCard.Classes.Add("tile");
        _subCard.Padding = new Thickness(16);
        _subCard.IsVisible = false;
        root.Children.Add(_subCard);

        // comparison
        var table = new Grid { ColumnDefinitions = new ColumnDefinitions(SellsBiz ? "*,150,195,195,195" : "*,150,195,195") };
        void Cell(string text, int row, int col, bool head = false, bool accent = false)
        {
            var t = Ui.Text(text, head ? "h2" : "label", wrap: true);   // a small window leaves the first column little room
            if (accent) t.Foreground = new SolidColorBrush(Color.Parse("#FF7A1A"));
            if (text is "—" or "준비 중") t.Foreground = new SolidColorBrush(Color.Parse("#5D5C60"));
            var b = new Border { Child = t, Padding = new Thickness(0, 10), BorderBrush = new SolidColorBrush(Color.Parse("#232327")),
                                 BorderThickness = new Thickness(0, row == 0 ? 0 : 1, 0, 0) };
            if (col > 0) t.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetRow(b, row); Grid.SetColumn(b, col);
            table.Children.Add(b);
        }
        table.RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", Rows.Length + 1)));
        Cell("기능", 0, 0, true); Cell("무료", 0, 1, true); Cell("프로", 0, 2, true, true); Cell("울트라", 0, 3, true, true);
        if (SellsBiz) Cell("산업", 0, 4, true, true);
        for (int i = 0; i < Rows.Length; i++)
        {
            var r = Rows[i];
            bool pending = !_boostReady && r.Feature == BoostRow;
            Cell(r.Feature, i + 1, 0);
            Cell(pending ? "준비 중" : r.Free, i + 1, 1);
            Cell(pending ? "준비 중" : r.Premium, i + 1, 2, accent: !pending && r.Premium != "—");
            Cell(pending ? "준비 중" : r.Ultra, i + 1, 3, accent: !pending && r.Ultra != "—");
            if (SellsBiz) Cell(pending ? "준비 중" : r.Biz, i + 1, 4, accent: !pending && r.Biz != "—");
        }
        root.Children.Add(Ui.Card(table));

        // buy
        var buy = new StackPanel { Spacing = 12 };
        buy.Children.Add(Ui.Text("가격", "h2"));
        _notSold.Foreground = new SolidColorBrush(Color.Parse("#FF7A1A"));
        buy.Children.Add(_notSold);
        var tierBox = new Border { Child = _tierP, HorizontalAlignment = HorizontalAlignment.Left };
        tierBox.Classes.Add("segbox");
        var tiers = SellsBiz ? new[] { ("premium", "프로"), ("ultra", "울트라"), ("biz", "산업 (모든 기능)") }
                             : new[] { ("premium", "프로"), ("ultra", "울트라 (모든 기능)") };
        foreach (var (tier, text) in tiers)
        {
            var t = new ToggleButton { Content = text, IsChecked = tier == _tier, Tag = tier };
            t.Classes.Add("seg");
            t.Click += (_, _) =>
            {
                _tier = tier;
                foreach (var o in _tierP.Children.OfType<ToggleButton>()) o.IsChecked = o == t;
                UpdateBuy();
            };
            _tierP.Children.Add(t);
        }
        buy.Children.Add(tierBox);
        var periodBox = new Border { Child = _periodP, HorizontalAlignment = HorizontalAlignment.Left };
        periodBox.Classes.Add("segbox");
        foreach (var (plan, text) in new[] { ("monthly", "월간"), ("yearly", "연간") })
        {
            var t = new ToggleButton { Content = text, IsChecked = plan == _plan, Tag = plan };
            t.Classes.Add("seg");
            t.Click += (_, _) =>
            {
                _plan = plan;
                foreach (var o in _periodP.Children.OfType<ToggleButton>()) o.IsChecked = o == t;
                UpdateBuy();
            };
            _periodP.Children.Add(t);
        }
        _price.Text = Price();
        buy.Children.Add(periodBox);
        // bundles: yearly keys for several PCs, shown only while the shop sells them
        _seatsBox.Child = _seatsP;
        _seatsBox.Classes.Add("segbox");
        foreach (var seats in SeatChoices)
        {
            var t = new ToggleButton { Content = seats == 1 ? "1대" : $"{seats}대 묶음", IsChecked = seats == _seats, Tag = seats };
            t.Classes.Add("seg");
            t.Click += (_, _) => { _seats = seats; UpdateBuy(); };
            _seatsP.Children.Add(t);
        }
        buy.Children.Add(_seatsBox);
        _price.Foreground = new SolidColorBrush(Color.Parse("#FF7A1A"));
        buy.Children.Add(_price);
        buy.Children.Add(_bundleNote);
        _ticketBox.Click += (_, _) => ShowPrice();
        buy.Children.Add(_ticketBox);
        buy.Children.Add(Ui.Text("월간·연간은 그 기간 동안 써요.", "muted", wrap: true));   // no Steam edition is sold (README)
        // payment method: card (saved card, automatic) or bank transfer / direct payment (seller approves)
        _methodBox.Child = _methodP;
        _methodBox.Classes.Add("segbox");
        foreach (var (m, text) in new[] { ("card", "카드 결제"), ("manual", ManualLabel), ("bank", "계좌이체") })
        {
            var t = new ToggleButton { Content = text, IsChecked = m == _method, Tag = m };
            t.Classes.Add("seg");
            t.Click += (_, _) => { _method = m; UpdateBuy(); };
            _methodP.Children.Add(t);
        }
        buy.Children.Add(_methodBox);
        buy.Children.Add(_saleNote);
        buy.Children.Add(_methodNote);
        buy.Children.Add(_beforePaying);
        _buyBtn.HorizontalAlignment = HorizontalAlignment.Left;
        _buyBtn.IsEnabled = false;
        _buyBtn.Click += async (_, _) => await Buy();
        buy.Children.Add(_buyBtn);
        buy.Children.Add(_buyMsg);

        // order code: the buyer writes it in the payment memo so the seller can match the payment
        _orderCode.Foreground = new SolidColorBrush(Color.Parse("#FF7A1A"));
        _orderPanel.Children.Add(Ui.Text("주문 코드", "label"));
        var codeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        codeRow.Children.Add(_orderCode);
        var copyCode = Ui.Button("코드 복사", "ghost");
        copyCode.Click += async (_, _) =>
        {
            var cb = TopLevel.GetTopLevel(this)?.Clipboard;
            if (cb != null) await cb.SetTextAsync(_orderCode.Text ?? "");
            copyCode.Content = "복사했어요";
        };
        codeRow.Children.Add(copyCode);
        _reopen.Click += async (_, _) =>
        {
            if (License.PendingOrders.FirstOrDefault(o => o.Code == _shown) is { Url.Length: > 0 } o) await Open(o.Url);
        };
        codeRow.Children.Add(_reopen);
        _cancelBtn.Click += (_, _) =>
        {
            if (_shown is not { } code) return;
            if (!Confirmed(_cancelBtn, "한 번 더 누르면 지워요"))
            {
                _buyMsg.Text = $"주문 {code}을 이 PC에서 지울까요? 이미 결제했다면 지우지 마세요. 지운 뒤에도 판매자가 승인하면 이 화면을 열 때 키를 받아 와요.";
                return;
            }
            License.ForgetPending(code);   // kept aside: a late approval still reaches this PC
            _shown = null;
            ShowPending();
            _buyMsg.Text = $"이 PC에서 주문 {code}을 지웠어요. 이미 결제했다면 고객센터 '문의하기'로 주문 코드를 보내 주세요.";
        };
        codeRow.Children.Add(_cancelBtn);
        _orderPanel.Children.Add(codeRow);
        _orderPanel.Children.Add(_orderSub);
        // manual payments: "I paid" so the order shows up as 결제 확인 요청 in the seller's dashboard
        var paidRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        paidRow.Children.Add(_payer);
        paidRow.Children.Add(_memo);
        // 0.8.14: the order turns into 결제 확인 요청 and the support form opens filled in (입금 확인, the order code);
        // the seller's 24 hours count from this notice
        var paidBtn = Ui.Button("고객센터에 입금 알리기", "primary");
        paidBtn.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_payer.Text)) { _buyMsg.Text = "판매자가 결제를 찾을 수 있게 입금자명(결제자 이름)을 적어 주세요."; return; }
            paidBtn.IsEnabled = false;
            var code = _shown;
            var err = code == null ? "주문이 없어요" : await License.MarkPaidAsync(_payer.Text!.Trim(), (_memo.Text ?? "").Trim(), code);
            paidBtn.IsEnabled = true;
            _buyMsg.Text = err ?? "주문을 '결제 확인 요청'으로 바꿨어요. 이어서 고객센터 문의를 보내 주세요.";
            ShowPending();
            if (err == null && code != null) AskDeposit(code, _payer.Text!.Trim());
        };
        paidRow.Children.Add(paidBtn);
        _paidPanel.Children.Add(Ui.Text("입금을 마쳤다면 고객센터에 알려 주세요", "label"));
        _paidPanel.Children.Add(paidRow);
        _orderPanel.Children.Add(_paidPanel);
        BuildBankPanel();
        _orderPanel.Children.Add(_bankPanel);
        _askAgain.Click += (_, _) => { if (_shown is { } c) AskDeposit(c, ""); };
        _orderPanel.Children.Add(_askAgain);
        _orderPanel.Children.Add(_otherOrders);   // a new order never replaces one still waiting: each is listed
        buy.Children.Add(_orderPanel);
        _buyCard = Ui.Card(buy);
        ShowSale();   // nothing is open until the server has answered
        root.Children.Add(_buyCard);

        // key
        var keyP = new StackPanel { Spacing = 10 };
        keyP.Children.Add(Ui.Text("라이선스 키", "h2"));
        keyP.Children.Add(_keyNote);
        // the key registered here, to copy for a reinstall or before it is replaced
        _currentPanel.Children.Add(Ui.Text("이 PC의 키", "label"));
        _currentPanel.Children.Add(_currentInfo);
        var currentRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        currentRow.Children.Add(_current);
        _currentShow.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(_currentShow, 1);
        _currentShow.Click += (_, _) =>
        {
            _current.RevealPassword = !_current.RevealPassword;
            _currentShow.Content = _current.RevealPassword ? "숨기기" : "보기";
        };
        currentRow.Children.Add(_currentShow);
        var copyKey = Ui.Button("키 복사", "ghost");
        copyKey.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(copyKey, 2);
        copyKey.Click += async (_, _) =>
        {
            var cb = TopLevel.GetTopLevel(this)?.Clipboard;
            if (cb != null && License.KeyText() is { } k) { await cb.SetTextAsync(License.Canonical(k)); copyKey.Content = "복사했어요"; }
        };
        currentRow.Children.Add(copyKey);
        _currentPanel.Children.Add(currentRow);
        keyP.Children.Add(_currentPanel);
        _releasedPanel.Children.Add(Ui.Text("로그아웃할 때 해제한 키", "label"));
        _releasedPanel.Children.Add(_releasedInfo);
        var releasedRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var again = Ui.Button("다시 등록", "primary");
        again.Click += (_, _) =>
        {
            if (License.Released is not { Key.Length: > 0 } r) { ShowReleased(); return; }
            _msg.Text = License.RestoreReleased(r.Key) ?? "키를 이 PC에 다시 등록했어요";
            Refresh();
        };
        var copyReleased = Ui.Button("키 복사", "ghost");
        copyReleased.Click += async (_, _) =>
        {
            var cb = TopLevel.GetTopLevel(this)?.Clipboard;
            if (cb != null && License.Released is { Key.Length: > 0 } r) { await cb.SetTextAsync(r.Key); copyReleased.Content = "복사했어요"; }
        };
        var drop = Ui.Button("지우기", "ghost");
        drop.Click += (_, _) =>
        {
            if (!Confirmed(drop, "한 번 더 누르면 지워요"))
            {
                _msg.Text = "지우면 이 PC에서는 이 키를 다시 찾을 수 없어요. 다시 쓰려면 먼저 '키 복사'로 복사해 두세요.";
                return;
            }
            License.ForgetReleased();
            _msg.Text = "보관한 키를 지웠어요";
            Refresh();
        };
        releasedRow.Children.Add(again);
        releasedRow.Children.Add(copyReleased);
        releasedRow.Children.Add(drop);
        _releasedPanel.Children.Add(releasedRow);
        keyP.Children.Add(_releasedPanel);
        keyP.Children.Add(Ui.Text("키 등록", "label"));
        var keyRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };   // keeps a long key inside the card
        keyRow.Children.Add(_key);
        var act = Ui.Button("등록", "primary");
        act.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(act, 1);
        act.Click += async (_, _) =>
        {
            // a key that would replace a better one here (a lower plan, an earlier end, one key of a bundle, a card
            // subscription key) is asked about first; the second click registers it
            bool confirmed = _armed.ContainsKey(act);
            Disarm(act);
            act.IsEnabled = false;
            var r = await License.RegisterTypedAsync(_key.Text ?? "", confirmed);
            act.IsEnabled = true;
            if (r.Confirm != null)
            {
                Confirmed(act, "한 번 더 누르면 바꿔요");
                _msg.Text = r.Confirm;
                return;
            }
            if (r.Error != null) { _msg.Text = r.Error; return; }
            _key.Text = "";   // the key is a secret: shown again only under '이 PC의 키'
            _msg.Text = PlanStatus.Rank switch
            {
                3 => "산업이 켜졌어요. 모든 기능을 바로 쓸 수 있어요.",
                2 => "울트라가 켜졌어요. 울트라 기능을 바로 쓸 수 있어요.",
                _ => "프로가 켜졌어요. 고급 기능을 바로 쓸 수 있어요.",
            };
            Refresh();
        };
        _key.TextChanged += (_, _) => Disarm(act);
        keyRow.Children.Add(act);
        var off = Ui.Button("이 기기에서 해제", "ghost");
        off.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(off, 2);
        off.Click += (_, _) =>
        {
            if (License.KeyText() == null) { _msg.Text = "이 PC에 등록된 키가 없어요"; return; }
            if (!Confirmed(off, "한 번 더 누르면 해제해요"))
            {
                _msg.Text = "이 PC에서 키를 해제할까요? 다시 쓰려면 키가 필요하니 먼저 '이 PC의 키'에서 복사해 두세요." +
                            (License.Info?.Sub != null ? " " + License.SubscriptionGoesOn : "");
                return;
            }
            License.Deactivate();
            _msg.Text = "이 기기에서 키를 해제했어요";
            Refresh();
        };
        keyRow.Children.Add(off);
        keyP.Children.Add(keyRow);
        keyP.Children.Add(_msg);
        // an order whose key did not pop up here: ordered on another PC, cancelled here, or the app was closed too long
        keyP.Children.Add(Ui.Text("주문 코드로 키 받기", "label"));
        keyP.Children.Add(Ui.Text("결제했는데 키가 이 PC에 뜨지 않았다면 주문 코드(SB-로 시작)를 넣으세요. 승인된 주문의 키는 계좌이체 30일, 카드 결제 7일 동안 받을 수 있어요. 아직 승인 전이면 승인될 때까지 기다려요.", "muted", wrap: true));
        var claimRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        claimRow.Children.Add(_claim);
        var claimBtn = Ui.Button("키 받기", "ghost");
        claimBtn.Click += async (_, _) =>
        {
            claimBtn.IsEnabled = false;
            _claimMsg.Text = "확인하는 중…";
            var err = await License.ClaimOrderAsync(_claim.Text ?? "");
            claimBtn.IsEnabled = true;
            _claimMsg.Text = err ?? "키를 받았어요.";
            if (err == null) _claim.Text = "";
            ShowPending();
        };
        claimRow.Children.Add(claimBtn);
        keyP.Children.Add(claimRow);
        keyP.Children.Add(_claimMsg);
        _keyCard = Ui.Card(keyP);
        root.Children.Add(_keyCard);
        root.Children.Add(Ui.Card(ReferralCard()));

        Content = new ScrollViewer { Content = root };
        License.Changed += Refresh;
        Account.Changed += UpdateBuy;   // 계좌이체 needs the member logged in
        Refresh();
        ShowPending();
        AttachedToVisualTree += async (_, _) => await LoadShop();   // links may change in the dashboard
        AttachedToVisualTree += async (_, _) => await LoadPriceNotice();
        AttachedToVisualTree += async (_, _) => await LoadPayStatus();
        AttachedToVisualTree += async (_, _) => await LoadTicket();
        AttachedToVisualTree += async (_, _) => await License.CheckStoppedAsync();   // an order approved after it stopped being watched
    }

    /// From the plan window: that plan selected, and the place to pay in view.
    public async void Choose(string tier, string period)
    {
        _tier = tier;
        _plan = period;
        _seats = 1;
        foreach (var o in _tierP.Children.OfType<ToggleButton>()) o.IsChecked = (string?)o.Tag == tier;
        foreach (var o in _periodP.Children.OfType<ToggleButton>()) o.IsChecked = (string?)o.Tag == period;
        UpdateBuy();
        await LoadShop();
        // 기간 연장 of a key that does not renew by itself: a bank-transfer order continues from the key's end, a card
        // subscription starts on the day it is paid
        int rank = tier switch { "biz" => 3, "ultra" => 2, _ => 1 };
        if (rank == PlanStatus.Rank && PlanStatus.CanExtend)
        {
            if (_sales.Manual.Contains(PlanId)) { _method = "manual"; UpdateBuy(); }
            else if (_sales.Bank.Contains(PlanId)) { _method = "bank"; UpdateBuy(); }
        }
        Avalonia.Threading.Dispatcher.UIThread.Post(_buyCard.BringIntoView, Avalonia.Threading.DispatcherPriority.Background);
    }

    private async System.Threading.Tasks.Task LoadShop()
    {
        var info = Support.InfoAsync();
        _sales = await License.GetSalesStateAsync();
        _seller = (await info) is { Reachable: true } i && i.Seller.EnoughToSell;
        UpdateBuy();
        ShowSale();
    }

    private void ShowSale()
    {
        bool closed = !_sales.AnyOpen || !_seller;
        _saleNote.Text = "판매 상태: " + _sales.Label + (_sales.Note.Length > 0 ? " · 판매자 안내: " + _sales.Note : "");
        _saleNote.IsVisible = !closed;
        _notSold.IsVisible = closed;
        _notSold.Text = "지금은 팔지 않아요. 아래는 앱에 들어 있는 가격이고, 판매를 시작할 때 바뀔 수 있어요." +
                        (_sales.AnyOpen && !_seller ? " 판매자 정보(상호, 주소, 연락처)를 확인하지 못하면 결제를 열지 않아요." : "");
        _beforePaying.IsVisible = !closed;
        _keyNote.IsVisible = closed;
        _keyNote.Text = _sales.AnyOpen ? "키를 받았다면 여기에 등록하세요." : _sales.ClosedText();
    }

    private void UpdateBuy()
    {
        // a bundle is yearly and only while the shop sells it for this tier
        var bundles = SeatChoices.Where(n => n > 1 && _plan == "yearly" && _sales.Manual.Contains(IdOf(_tier, _plan, n))).ToHashSet();
        if (_seats > 1 && !bundles.Contains(_seats)) _seats = 1;
        _seatsBox.IsVisible = bundles.Count > 0;
        foreach (var t in _seatsP.Children.OfType<ToggleButton>())
        {
            var n = (int)t.Tag!;
            t.IsVisible = n == 1 || bundles.Contains(n);
            t.IsChecked = n == _seats;
        }
        _bundleNote.IsVisible = _seats > 1;
        _bundleNote.Text = $"PC마다 쓸 키 {_seats}개를 받아요. 키 하나는 PC 한 대에 넣고, 회사나 가족처럼 구매자가 관리하는 PC에만 써요. 묶음은 계좌이체 · 직접 결제로 사는 연간 키이고 할인 티켓은 쓸 수 없어요.";
        var card = _sales.Card.Contains(PlanId);
        var manual = _sales.Manual.Contains(PlanId);
        var bank = _seats == 1 && _sales.Bank.Contains(PlanId);   // single plans only: the server never opens a bundle for it
        var methods = new[] { ("card", card), ("manual", manual), ("bank", bank) }.Where(x => x.Item2).Select(x => x.Item1).ToList();
        if (methods.Count > 0 && !methods.Contains(_method)) _method = methods[0];   // fall back to what is open for this plan
        _methodBox.IsVisible = methods.Count > 1;                                   // choice only when more than one is open
        foreach (var t in _methodP.Children.OfType<ToggleButton>())
        {
            t.IsVisible = methods.Contains((string)t.Tag!);
            t.IsChecked = (string?)t.Tag == _method;
            if ((string?)t.Tag == "manual") t.Content = bank ? "결제 링크 · 직접 결제" : ManualLabel;   // two buttons never both say 계좌이체
        }
        // 계좌이체 sends the key to the member's account too: it needs the login
        bool needLogin = _method == "bank" && bank && Account.Token == null;
        var open = _seller && (_method switch { "card" => card, "bank" => bank, _ => manual }) && !needLogin;
        // a running card subscription changes its plan instead of starting a second one next to it
        bool change = _method == "card" && _seats == 1 && License.SubscriptionActive;
        Disarm(_buyBtn);
        _buyBtn.IsEnabled = open;
        _buyBtn.Content = needLogin && _seller ? "계좌이체는 로그인한 뒤에 할 수 있어요"
                        : !open ? (methods.Count > 0 ? "판매자 정보 확인 못 함" : _sales.ClosedButton(PlanId))
                        : change ? "구독 플랜 바꾸기" : _method == "card" ? "카드로 결제하기" : "결제하기";
        _ticketBox.IsVisible = _ticketPercent > 0 && open && _method == "manual" && _seats == 1;   // a card checkout, a bank transfer and a bundle cannot take it
        ShowPrice();
        _methodNote.IsVisible = open || (needLogin && _seller);
        if (_method == "bank")
        {
            var note = needLogin
                ? "계좌이체는 '◈ 계정'에서 로그인한 뒤에 할 수 있어요. 키는 이 PC와 계정에 와요."
                : "계좌이체는 이렇게 해요: 결제하기를 누르면 입금할 계좌, 금액, 입금자명 코드, 입금 기한(48시간)을 알려 드려요 → 정확히 그 금액을 그 입금자명으로 보내 주세요 → 판매자가 입금을 확인하면 키가 이 PC와 계정에 와요. 자동으로 다시 결제되지 않아요. 할인 티켓은 쓸 수 없어요.";
            if (License.ExtendsFrom(PlanId, "bank") is DateTime end)
                note += " " + $"지금 키가 끝나는 {end.ToLocalTime():yyyy-MM-dd}부터 이어서 새 기간이 더해져요.";
            else if (!needLogin)
                note += PlanStatus.Rank > 0 ? " 키의 기간은 판매자가 승인한 날부터 시작해요. 지금 키의 남은 기간은 더해지지 않아요."
                                            : " 키의 기간은 판매자가 승인한 날부터 시작해요.";
            if (License.SubscriptionActive) note += " " + License.SubscriptionGoesOn;
            _methodNote.Text = note;
        }
        else if (change)
            _methodNote.Text = "지금 쓰는 카드 구독의 플랜을 바꿔요. 구독이 하나 더 생기지 않고, 새 플랜의 키는 몇 분 안에 자동으로 받아 와요. 금액 차이는 카드 결제 서비스가 정산해요.";
        else if (_method == "card")
            _methodNote.Text = "카드를 등록하면 해지할 때까지 기간마다 자동으로 결제되고, 앱을 켜면 새 기간의 키를 자동으로 받아 와요. 해지는 '고객센터 → 구독 관리'나 결제할 때 안내한 구독 관리 페이지에서 언제든 할 수 있어요. " +
                              "카드 구독은 결제한 날부터 시작해요(지금 키의 남은 기간은 더해지지 않아요).";
        else
        {
            var note = "계좌이체는 이렇게 해요: 결제하기를 눌러 주문 코드(SB-XXXX-XXXX)를 받고 → 판매자 계좌로 입금하고 → '고객센터에 입금 알리기'를 누르면 → 판매자가 확인한 뒤 24시간 안에 키를 보내요. 24시간은 입금을 알린 때부터예요.";
            if (License.ExtendsFrom(PlanId, "manual") is DateTime end)
                note += " " + $"지금 키가 끝나는 {end.ToLocalTime():yyyy-MM-dd}부터 이어서 새 기간이 더해져요.";
            else if (_seats == 1)
                note += PlanStatus.Rank > 0 ? " 키의 기간은 판매자가 승인한 날부터 시작해요. 지금 키의 남은 기간은 더해지지 않아요."
                                            : " 키의 기간은 판매자가 승인한 날부터 시작해요.";
            if (License.SubscriptionActive) note += " " + License.SubscriptionGoesOn;
            _methodNote.Text = note;
        }
    }

    private void ShowPending()
    {
        var all = License.PendingOrders;   // newest first
        var o = all.FirstOrDefault(x => x.Code == _shown) ?? all.FirstOrDefault();
        if (o?.Code != _shown) Disarm(_cancelBtn);
        _shown = o?.Code;
        _orderPanel.IsVisible = o != null;
        _otherOrders.Children.Clear();
        _otherOrders.IsVisible = all.Length > 1;
        if (o == null) return;
        _orderCode.Text = o.Code;
        var plan = o.Plan.Length > 0 ? PlanLabel(o.Plan) : "주문 코드로 확인한";   // a code typed in: the plan is not known here
        var auto = o.Method is "card" or "auto";
        var bankOrder = o.Method == "bank";
        _reopen.IsVisible = o.Url.Length > 0;
        _paidPanel.IsVisible = !auto && !bankOrder && o.Status != "paid";
        _askAgain.IsVisible = !auto && !bankOrder && o.Status == "paid";
        _bankPanel.IsVisible = bankOrder;
        if (bankOrder) ShowBank(o);
        _orderSub.Text = auto
            ? $"{plan} 카드 결제 · 결제창에서 결제를 마치면 키가 자동으로 만들어져 이 앱에 떠요. 앱을 껐다 켜도 이어서 기다려요."
            : bankOrder
                ? o.Status == "paid"
                    ? $"{plan} 계좌이체 주문 · 판매자에게 알렸어요. 입금을 확인하면 키가 이 PC와 계정에 자동으로 와요."
                    : $"{plan} 계좌이체 주문 · 아래 계좌로 입금하고 '입금했어요'를 눌러 주세요. 판매자가 입금을 확인하면 키가 이 PC와 계정에 자동으로 와요."
            : o.Status == "paid"
                ? $"{plan} 주문 · 결제 확인 요청을 보냈어요. 판매자가 확인한 뒤 입금을 알린 때부터 24시간 안에 키를 보내요. 키는 이 앱에 자동으로 떠요. 고객센터 문의를 아직 보내지 않았다면 아래 버튼으로 보내 주세요."
                : $"{plan} 주문 · 입금할 때 받는 분 통장 표시(메모)에 이 코드를 꼭 적어 주세요. 입금한 뒤 아래에 입금자명을 적고 '고객센터에 입금 알리기'를 누르면 판매자가 확인해요.";
        if (o.Extends is DateTime end) _orderSub.Text += "\n" + $"지금 키가 끝나는 {end.ToLocalTime():yyyy-MM-dd}부터 이어서 새 기간이 더해져요.";
        if (all.Length < 2) return;
        _otherOrders.Children.Add(Ui.Text("기다리는 다른 주문 · 누르면 그 주문을 보여 줘요", "label"));
        foreach (var other in all.Where(x => x.Code != o.Code))
        {
            var b = Ui.Button(other.Code + " · " + (other.Plan.Length > 0 ? PlanLabel(other.Plan) : "주문") + (other.Method == "bank" ? " · 계좌이체" : "") + (other.Status == "paid" ? " · 결제 확인 중" : ""), "ghost");
            b.HorizontalAlignment = HorizontalAlignment.Left;
            b.Click += (_, _) => { _shown = other.Code; ShowPending(); };
            _otherOrders.Children.Add(b);
        }
    }

    private async System.Threading.Tasks.Task Open(string url)
    {
        // the address comes from the server (or from the orders kept on this PC): only https goes to the browser
        if (!await Ui.OpenUrl(this, url)) _buyMsg.Text = "결제 페이지를 열지 못했어요. 주소가 올바르지 않거나 브라우저가 열리지 않았어요. 주문은 그대로 있으니 '결제 페이지 다시 열기'를 눌러 보고, 계속 이러면 고객센터로 알려 주세요.";
    }

    private async System.Threading.Tasks.Task LoadTicket()
    {
        _ticketPercent = 0;
        if (Account.SignedIn && (await Account.ProfileAsync()).profile is { TicketPercent: int percent } p)
        {
            _ticketPercent = percent;
            _ticketBox.Content = $"할인 티켓 {percent}% 쓰기 ({p.TicketExpires?.LocalDateTime:yyyy-MM-dd}까지)";
            _ticketBox.IsChecked = true;
        }
        UpdateBuy();
    }

    private bool UseTicket => _ticketBox.IsVisible && _ticketBox.IsChecked == true;

    private void ShowPrice()
    {
        var text = Price();
        if (UseTicket)
        {
            var m = System.Text.RegularExpressions.Regex.Match(text, @"₩([\d,]+)");
            var won = int.Parse(m.Groups[1].Value.Replace(",", ""), System.Globalization.CultureInfo.InvariantCulture);
            var sale = won * (100 - _ticketPercent) / 100;
            text = text.Replace(m.Value, "₩" + sale.ToString("N0", System.Globalization.CultureInfo.InvariantCulture));
        }
        _price.Text = text;
    }

    private string Price()
    {
        if (_seats > 1 && Bundles.TryGetValue((_tier, _seats), out var b))
            return $"₩{b.total.ToString("N0", CultureInfo.InvariantCulture)} / 년 · {_seats}대 (대당 ₩{b.each.ToString("N0", CultureInfo.InvariantCulture)})";
        return (_tier, _plan) switch
        {
            ("biz", "monthly") => PriceBizMonthly, ("biz", _) => PriceBizYearly,
            ("ultra", "monthly") => PriceUltraMonthly, ("ultra", _) => PriceUltraYearly,
            (_, "monthly") => PriceMonthly, _ => PriceYearly,
        };
    }

    /// "산업 연간 10대 묶음" for biz_yearly_x10, as orders name plans.
    internal static string PlanLabel(string plan)
    {
        var tier = plan.StartsWith("ultra_") ? "울트라 " : plan.StartsWith("biz_") ? "산업 " : "프로 ";
        var seats = Regex.Match(plan, @"_x(\d+)$");
        var period = Regex.Replace(Regex.Replace(plan, "^(ultra|biz)_", ""), @"_x\d+$", "") switch { "monthly" => "월간", "lifetime" => "평생", _ => "연간" };
        return tier + period + (seats.Success ? $" {seats.Groups[1].Value}대 묶음" : "");
    }

    /// Gets an order code, shows it, opens the seller's payment page. The key arrives later (License.KeyArrived).
    private async System.Threading.Tasks.Task Buy()
    {
        if (_method == "card" && _seats == 1 && License.SubscriptionActive)
        {   // a running card subscription: its plan changes, a second checkout would bill twice
            if (!Confirmed(_buyBtn, "한 번 더 누르면 플랜을 바꿔요"))
            {
                _buyMsg.Text = $"지금 카드 구독을 {PlanLabel(PlanId)}(으)로 바꿔요. 구독이 하나 더 생기지 않아요.";
                return;
            }
            _buyBtn.IsEnabled = false;
            _buyMsg.Text = "플랜을 바꾸는 중…";
            var error = await License.ChangeSubscriptionAsync(PlanId);
            UpdateBuy();
            _buyMsg.Text = error ?? "플랜 변경을 요청했어요. 새 플랜의 키는 몇 분 안에 자동으로 받아 와요.";
            return;
        }
        if (_method == "bank")
        {
            if (Account.Token == null) { _buyMsg.Text = "계좌이체는 '◈ 계정'에서 로그인한 뒤에 할 수 있어요."; return; }
            // the same plan already ordered and not reported paid, still within its deadline: that order, not a second one
            if (License.PendingOrders.FirstOrDefault(o => o.Plan == PlanId && o.Method == "bank" && o.Status != "paid" &&
                                                          !(License.BankOrderOf(o.Code)?.Due is { } due && due < DateTimeOffset.UtcNow)) is { } open)
            {
                _shown = open.Code;
                ShowPending();
                _buyMsg.Text = $"이미 만든 계좌이체 주문 {open.Code}이 있어요. 아래 안내대로 입금해 주세요.";
                return;
            }
        }
        if (License.PendingOrders.FirstOrDefault(o => o.Plan == PlanId && o.Method == _method && o.Ticket == UseTicket && o.Url.Length > 0 && o.Status != "paid") is { } prev)
        {   // same plan already ordered and not paid yet: reuse the code instead of making a new one
            _shown = prev.Code;
            ShowPending();
            _buyMsg.Text = $"이미 만든 주문 {prev.Code}이 있어요. 같은 주문으로 결제하세요.";
            await Open(prev.Url);
            return;
        }
        // an order reported as paid keeps waiting next to a new one: said before a second payment
        if (License.PaidPending is { } paid && !Confirmed(_buyBtn, "한 번 더 누르면 새로 주문해요"))
        {
            _buyMsg.Text = $"결제 확인을 기다리는 주문 {paid.Code}이 있어요. 새로 주문해도 그 주문은 계속 기다려요. 같은 플랜을 두 번 결제하지 않게 주의하세요.";
            return;
        }
        Disarm(_buyBtn);
        _buyBtn.IsEnabled = false;
        _buyMsg.Text = "주문을 만드는 중…";
        if (_method == "bank")
        {
            var (order, error) = await License.CreateBankOrderAsync(PlanId, _price.Text ?? "");
            UpdateBuy();
            if (order == null) { _buyMsg.Text = error ?? "주문을 만들지 못했어요."; return; }
            _shown = order.Code;
            ShowPending();
            _buyMsg.Text = order.Bank != null
                ? $"주문 {order.Code}을 만들었어요. 아래 계좌로 입금해 주세요."
                : $"주문 {order.Code}을 만들었지만 계좌를 받지 못했어요. 아직 입금하지 말고 잠시 뒤 '입금 안내 다시 불러오기'를 눌러 주세요.";
            Avalonia.Threading.Dispatcher.UIThread.Post(_bankPanel.BringIntoView, Avalonia.Threading.DispatcherPriority.Background);
            return;
        }
        var (code, url, err) = await License.CreateOrderAsync(PlanId, _method, UseTicket, _price.Text ?? "");
        UpdateBuy();
        if (code == null || url == null) { _buyMsg.Text = err ?? "주문을 만들지 못했어요."; return; }
        _shown = code;
        ShowPending();
        if (License.PendingOrders.FirstOrDefault(o => o.Code == code)?.Method is "card" or "auto")
            _buyMsg.Text = "카드 결제창이 열려요. 결제가 끝나면 키가 자동으로 떠요.";
        else
        {
            var cb = TopLevel.GetTopLevel(this)?.Clipboard;
            if (cb != null) await cb.SetTextAsync(code);
            _buyMsg.Text = $"주문 코드 {code}를 복사해 뒀어요. 결제 페이지의 요청사항(메모)에 붙여 넣어 주세요.";
        }
        await Open(url);
    }

    // ------------------------------------------------------------ 계좌이체 (BankTransfer.cs)
    // The account, amount, depositor code and deadline of the order shown. They live in memory only (License.BankOrderOf);
    // after a restart they are asked again from the server (/order/bank).
    private const string ManualLabel = "계좌이체 · 직접 결제";
    private readonly Button _reopen = Ui.Button("결제 페이지 다시 열기", "ghost");
    private readonly StackPanel _bankPanel = new() { Spacing = 8, IsVisible = false };
    private readonly StackPanel _bankAccount = new() { Spacing = 6 };
    private readonly StackPanel _bankOrder = new() { Spacing = 6 };
    private readonly TextBlock _bankName = Ui.Text("", "label"), _bankNumber = Ui.Text("", "label"), _bankHolder = Ui.Text("", "label");
    private readonly TextBlock _bankAmount = Ui.Text("", "label"), _bankDepositor = Ui.Text("", "label"), _bankDue = Ui.Text("", "label");
    private readonly TextBlock _bankInstr = Ui.Text("", "label", wrap: true);
    private readonly TextBlock _bankMsg = Ui.Text("", "muted", wrap: true);
    private readonly Button _bankPaid = Ui.Button("입금했어요", "primary");
    private readonly Button _bankReload = Ui.Button("입금 안내 다시 불러오기", "ghost");
    private readonly HashSet<string> _bankAsked = new();                    // asked /order/bank in this session
    private readonly Dictionary<string, string> _bankNotes = new();        // why an order has no instructions

    private void BuildBankPanel()
    {
        Control Row(string label, TextBlock value, Func<string?>? copy = null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            var l = Ui.Text(label, "muted");
            l.Width = 90;
            l.VerticalAlignment = VerticalAlignment.Center;
            value.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(l);
            row.Children.Add(value);
            if (copy != null)
            {
                var b = Ui.Button("복사", "ghost");
                b.Click += async (_, _) =>
                {
                    var cb = TopLevel.GetTopLevel(this)?.Clipboard;
                    if (cb != null && copy() is { Length: > 0 } text) { await cb.SetTextAsync(text); b.Content = "복사했어요"; }
                };
                row.Children.Add(b);
            }
            return row;
        }
        BankOrder? Shown() => _shown is { } c ? License.BankOrderOf(c) : null;
        _bankPanel.Children.Add(Ui.Text("입금 안내", "label"));
        _bankAccount.Children.Add(Row("은행", _bankName));
        _bankAccount.Children.Add(Row("계좌번호", _bankNumber, () => Shown()?.Bank?.Number));
        _bankAccount.Children.Add(Row("예금주", _bankHolder));
        _bankPanel.Children.Add(_bankAccount);
        _bankAmount.Foreground = new SolidColorBrush(Color.Parse("#FF7A1A"));
        _bankOrder.Children.Add(Row("금액", _bankAmount, () => Shown() is { } o ? BankTransfer.Digits(o.Amount) : null));
        _bankOrder.Children.Add(Row("입금자명", _bankDepositor, () => Shown()?.Depositor));
        _bankOrder.Children.Add(Row("기한", _bankDue));
        _bankPanel.Children.Add(_bankOrder);
        _bankPanel.Children.Add(_bankInstr);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        _bankPaid.Click += async (_, _) =>
        {
            if (_shown is not { } code) return;
            _bankPaid.IsEnabled = false;
            var err = await License.MarkPaidAsync("", "", code);   // the depositor code names the transfer: no payer needed
            _bankPaid.IsEnabled = true;
            _buyMsg.Text = err ?? "판매자에게 알렸어요. 입금을 확인하면 키가 자동으로 와요.";
            ShowPending();
        };
        _bankReload.Click += (_, _) =>
        {
            if (_shown is not { } code) return;
            _bankAsked.Remove(code);
            _bankNotes.Remove(code);
            ShowPending();
        };
        actions.Children.Add(_bankPaid);
        actions.Children.Add(_bankReload);
        _bankPanel.Children.Add(actions);
        _bankPanel.Children.Add(_bankMsg);
    }

    private void ShowBank(License.PendingOrder o)
    {
        var b = License.BankOrderOf(o.Code);
        if (b == null && !_bankAsked.Contains(o.Code)) _ = LoadBank(o.Code);
        var account = b?.Bank;
        bool paid = o.Status == "paid" || b?.Status == "paid";
        bool late = !paid && b?.Due is { } end && end < DateTimeOffset.UtcNow;
        _bankAccount.IsVisible = account != null;
        _bankOrder.IsVisible = b != null;
        _bankInstr.IsVisible = account != null && !paid && !late;
        _bankPaid.IsVisible = account != null && !paid;
        _bankReload.IsVisible = b == null || account == null;
        if (account != null) { _bankName.Text = account.Name; _bankNumber.Text = account.Number; _bankHolder.Text = account.Holder; }
        else { _bankName.Text = _bankNumber.Text = _bankHolder.Text = ""; }   // nothing of an account is kept once the server stops sending it
        if (b != null)
        {
            _bankAmount.Text = BankTransfer.Won(b.Amount);
            _bankDepositor.Text = b.Depositor;
            _bankDue.Text = b.Due is { } due
                ? BankTransfer.DueText(due, TimeZoneInfo.Local) + (due < DateTimeOffset.UtcNow ? " · 기한이 지났어요" : "")
                : $"주문하고 {b.Hours}시간 안";
            _bankInstr.Text = BankTransfer.Instruction(b);
        }
        _bankMsg.Text = b == null
            ? _bankNotes.TryGetValue(o.Code, out var why) ? why : "입금 안내를 불러오는 중…"
            : paid ? "판매자에게 알렸어요. 입금을 확인하면 키가 자동으로 와요."
            : late && account != null ? "입금 기한이 지났어요. 아직 입금하지 않았다면 입금하지 말고 새로 주문해 주세요. 기한 안에 입금했다면 '입금했어요'를 눌러 주세요."
            : account == null ? "지금은 판매자가 계좌이체를 닫아서 계좌를 보여 줄 수 없어요. 아직 입금하지 않았다면 입금하지 마세요. 이미 입금했다면 확인될 때까지 기다려 주세요."
            : "입금한 뒤 '입금했어요'를 눌러 주세요. 판매자가 입금을 확인하면 키가 이 PC와 계정에 자동으로 와요. 자동으로 다시 결제되지 않아요.";
    }

    private async System.Threading.Tasks.Task LoadBank(string code)
    {
        if (!_bankAsked.Add(code)) return;
        var r = await License.BankOrderAsync(code);
        if (r.Message != null) _bankNotes[code] = r.Message;
        else _bankNotes.Remove(code);
        if (_shown == code) ShowPending();
    }

    private readonly Border _priceCard = new();
    private readonly StackPanel _priceP = new() { Spacing = 10 };

    // A price change for this card subscription: both answers look the same and nothing is chosen for the user.
    private async System.Threading.Tasks.Task LoadPriceNotice()
    {
        var n = await License.GetPriceNoticeAsync();
        _priceP.Children.Clear();
        _priceCard.IsVisible = n != null;
        if (n == null) return;
        _priceP.Children.Add(Ui.Text("구독 가격 변경 안내", "h2"));
        if (n.Text.Length > 0) _priceP.Children.Add(Ui.Text(n.Text, "label", wrap: true));
        _priceP.Children.Add(Ui.Text($"{PlanLabel(n.Plan)} · 지금 가격 {n.OldPrice} → 새 가격 {n.NewPrice} · {n.Effective}부터", "label", wrap: true));
        _priceP.Children.Add(Ui.Text("동의하면 시행일 뒤 첫 결제부터 새 가격으로 결제돼요. 동의하지 않으면 이미 결제한 기간이 끝날 때 구독이 해지되고 더 결제되지 않아요. 고르지 않으면 판매자는 새 가격으로 결제하지 않아요.", "muted", wrap: true));
        var msg = Ui.Text(n.Choice switch
        {
            "agree" => "새 가격에 동의했어요.",
            "cancel" => "동의하지 않고 해지를 골랐어요. 이미 결제한 기간이 끝나면 구독이 끝나요.",
            _ => "",
        }, "muted", wrap: true);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        foreach (var (agree, text) in new[] { (true, "새 가격에 동의해요"), (false, "동의하지 않고 해지해요") })
        {
            var b = Ui.Button(text, "ghost");   // the same style for both: no answer is pushed
            b.Click += async (_, _) =>
            {
                foreach (var x in row.Children.OfType<Button>()) x.IsEnabled = false;
                var err = await License.ChoosePriceAsync(n.Id, agree);
                foreach (var x in row.Children.OfType<Button>()) x.IsEnabled = true;
                msg.Text = err ?? (agree ? "새 가격에 동의했어요." : "동의하지 않고 해지를 골랐어요. 이미 결제한 기간이 끝나면 구독이 끝나요.");
            };
            row.Children.Add(b);
        }
        _priceP.Children.Add(row);
        _priceP.Children.Add(msg);
    }
    private readonly Border _subCard = new();
    private readonly StackPanel _subP = new() { Spacing = 8 };

    // A subscription paid through a payment company: its state, the next charge (date and amount), and links to the
    // self-service page where it is cancelled and its payment history (with the company's receipts) is shown.
    private async System.Threading.Tasks.Task LoadPayStatus()
    {
        var s = await License.GetPayStatusAsync();
        _subP.Children.Clear();
        _subCard.IsVisible = s != null;
        if (s == null) return;
        _subP.Children.Add(Ui.Text("구독", "h2"));
        foreach (var line in s.Lines()) _subP.Children.Add(Ui.Text(line, "label", wrap: true));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        if (s.ManageUrl.Length > 0)
        {
            var manage = Ui.Button(s.CanCancel ? "구독 관리 · 해지" : "구독 관리", "ghost");
            manage.Click += async (_, _) => await Ui.OpenUrl(manage, s.ManageUrl);
            row.Children.Add(manage);
        }
        if (s.HistoryUrl.Length > 0)
        {
            var hist = Ui.Button("결제 내역 · 영수증", "ghost");
            hist.Click += async (_, _) => await Ui.OpenUrl(hist, s.HistoryUrl);
            row.Children.Add(hist);
        }
        _subP.Children.Add(row);
        _subP.Children.Add(Ui.Text("해지는 구독 관리 페이지에서 언제든 할 수 있고, 이미 결제한 기간이 끝날 때까지 써요. 페이지에 이 PC의 라이선스 키를 붙여 넣어요.", "muted", wrap: true));
    }
    private readonly Button _askAgain = Ui.Button("고객센터 입금 확인 문의 열기", "ghost");

    private void AskDeposit(string code, string payer)
    {
        var plan = License.PendingOrders.FirstOrDefault(o => o.Code == code) is { Plan.Length: > 0 } o ? PlanLabel(o.Plan) : "";
        // what the buyer sends
        var text = $"주문 코드 {code}" + (plan.Length > 0 ? $" ({plan})" : "") + "의 금액을 입금했어요." + (payer.Length > 0 ? $" 입금자명은 {payer}예요." : "") + " 확인 부탁드려요.";
        SupportPage.RequestDeposit(new SupportPage.Prefill(code, "입금 확인 · " + code, text));
    }

    private void Refresh()
    {
        var info = License.Info is { } i && (i.Expires == null || i.Expires > DateTime.UtcNow) ? i : null;   // a key that ran out is shown below only
        if (License.IsPremium)
        {
            _state.Text = PlanStatus.Rank switch { 3 => "산업 사용 중 ★", 2 => "울트라 사용 중 ★", _ => "프로 사용 중 ★" };
            _stateSub.Text = info?.Expires is DateTime e ? $"{e.ToLocalTime():yyyy-MM-dd}까지 · {info.Email}" : "기간 없는 키";
        }
        else
        {
            _state.Text = "무료 플랜";
            _stateSub.Text = _boostReady ? "프레임 생성 2배, 업스케일, 게임 부스트, 모니터링을 쓸 수 있어요."
                                         : "프레임 생성 2배, 업스케일, 모니터링을 쓸 수 있어요.";
        }
        if (License.Notice != null) _msg.Text = License.Notice;
        ShowCurrent();
        ShowReleased();
        ShowPending();
        UpdateBuy();   // a card subscription key arriving or ending changes what the buy button does
    }

    private void ShowReleased()
    {
        var r = License.Released;
        _releasedPanel.IsVisible = r is { Key.Length: > 0 } && License.KeyId != r.Id;
        if (!_releasedPanel.IsVisible) return;
        _releasedInfo.Text = "계정에 연결되지 않은 키라 로그아웃할 때 이 PC에 보관해 뒀어요. 같은 계정으로 다시 로그인하면 다시 등록돼요. " +
                             "로그인하지 않고 쓰려면 '다시 등록'을 누르세요.";
    }

    private void ShowCurrent()
    {
        var raw = License.KeyText();
        var info = License.Info;
        _currentPanel.IsVisible = raw != null && info != null;
        if (raw == null || info == null) { _current.Text = ""; return; }
        var text = License.Canonical(raw);
        if (_current.Text != text) { _current.Text = text; _current.RevealPassword = false; _currentShow.Content = "보기"; }
        var parts = new List<string> { License.Describe(info) };
        if (info.Sub != null) parts.Add("카드 구독");
        if (info.Expires is DateTime e && e < DateTime.UtcNow) parts.Add("기간이 끝났어요");
        _currentInfo.Text = string.Join(" · ", parts);
    }
}
