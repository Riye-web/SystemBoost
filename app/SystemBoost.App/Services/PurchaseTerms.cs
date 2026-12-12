// The words a buyer reads before paying and keeps afterwards (Pages/PurchaseInfo.cs shows them): withdrawal, refunds,
// what happens when something sold is taken away later, minors, disputes, and the lines of the purchase confirmation.
// They summarise 사용권 계약 제9조 and 제9조의2 and never say less than those do.
// No Avalonia here: SystemBoost.Account.Tests compiles this file as it is. Korean only.
using System;
using System.Collections.Generic;

namespace SystemBoost.App.Services;

/// What is known about a purchase when its key arrives. Empty or null: not known, and said so instead of guessed.
public sealed record PurchaseFacts(string Plan, int Keys, string OrderCode, string Price, DateTime? Received, DateTime? Expires, bool Subscription,
                                   string KeyId, bool KeyRead = true);

public static class PurchaseTerms
{
    /// 사용권 계약 제9조 제1항. The dashboard may announce a longer period, never a shorter one.
    public const int LegalDays = 7;

    public static string Withdraw(int days) =>
        $"청약철회: 키를 받은 날부터 {Math.Max(LegalDays, days)}일 안에 철회하면, 키를 이미 썼더라도 낸 돈을 모두 돌려드려요(사용권 계약 제9조).";
    public const string RefundWhen = "환급 시기: 청약철회한 날부터 3영업일 안에 돌려드려요. 늦어지면 법이 정한 지연배상금을 더해서 드리고, 카드 결제는 결제 취소를 요청해요(제9조의2).";
    public const string TakenAway = "판매자가 구매할 때 쓸 수 있던 기능이나 게임을 나중에 막거나 없애면, 바뀐 날부터 30일 안에 요청해 주세요. 지금 이용 기간에 낸 돈과 바뀐 날 뒤에 자동 결제된 돈을 3영업일 안에 모두 돌려드려요. 법이 정한 권리는 이와 별개로 그대로예요.";
    public const string NotAsShown = "표시·광고와 다르거나 계약과 다르게 제공되면 받은 날부터 3개월, 그 사실을 안 날부터 30일 안에 철회할 수 있어요(제9조 제3항).";
    public const string HowToAsk = "환불은 앱의 고객센터 → '환불 요청'이나 판매자 서버의 도움말 페이지(/help)에서 요청해요.";
    public const string Disputes = "분쟁: 먼저 고객센터에서 처리해요. 해결되지 않으면 1372 소비자상담센터나 한국소비자원에 상담과 피해구제를 신청할 수 있어요.";
    public const string Minors = "미성년자가 법정대리인의 동의 없이 결제하면 미성년자 본인이나 법정대리인이 그 계약을 취소할 수 있어요(사용권 계약 제3조 제11항).";
    public const string KoreaOnly = "SystemBoost는 대한민국에서만 판매해요.";
    private const string RegisteredAtOnce = "결제가 확인되면 앱이 키를 이 PC에 바로 등록해요.";

    /// Before paying, in order (the seller's details and the blocked games stand above these).
    public static IReadOnlyList<string> BeforePaying(int days) => new[]
    {
        Withdraw(days), RefundWhen, TakenAway, NotAsShown, RegisteredAtOnce, HowToAsk, Disputes, Minors, KoreaOnly,
    };

    /// The purchase confirmation. sellerAddress: the seller's address is shown with it; without one the law counts the
    /// withdrawal days from the day the buyer learns it, so no last day is given.
    public static IReadOnlyList<string> Confirmation(PurchaseFacts p, int days, bool sellerAddress, string eulaVersion, string helpUrl)
    {
        days = Math.Max(LegalDays, days);
        var lines = new List<string>();
        if (p.KeyRead)
        {
            const string unknown = "이 PC에 기록이 없어요. 고객센터에서 확인해 드려요";
            lines.Add(p.Keys > 1 ? $"플랜: {p.Plan} · 키 {p.Keys}개 (PC 한 대에 키 하나)" : $"플랜: {p.Plan}");
            lines.Add("주문 코드: " + (p.OrderCode.Length > 0 ? p.OrderCode : unknown));
            lines.Add("가격: " + (p.Price.Length > 0 ? p.Price + " (주문할 때 앱에 나온 가격)" : unknown));
            if (p.Received is DateTime got) lines.Add($"키를 받은 날: {got.ToLocalTime():yyyy-MM-dd}");
            lines.Add(p.Expires is DateTime end ? $"사용 기간: {end.ToLocalTime():yyyy-MM-dd}까지" : "사용 기간: 기간 제한 없음");
            lines.Add(p.Subscription ? "결제 방식: 카드 구독 · 해지할 때까지 같은 기간마다 자동으로 결제돼요" : "결제 방식: 직접 결제 · 자동으로 결제되지 않아요");
            if (p.Keys == 1) lines.Add($"키 식별 번호: {p.KeyId}");
        }
        lines.Add(Withdraw(days));
        if (!sellerAddress) lines.Add($"판매자 주소를 아직 불러오지 못해서 마지막 날을 적지 않았어요. 주소를 알게 된 날부터 {days}일 안에 철회할 수 있어요.");
        else if (p.KeyRead && p.Received is DateTime at) lines.Add($"청약철회 마지막 날: {at.ToLocalTime().AddDays(days):yyyy-MM-dd}");
        lines.AddRange(new[] { RefundWhen, TakenAway, NotAsShown, HowToAsk, Disputes, Minors });
        lines.Add($"사용권 계약: {eulaVersion} 판 (앱의 '설정' → '사용권 계약 보기')");
        lines.Add($"고객센터: {helpUrl}");
        return lines;
    }
}
