// What can be bought now, from the licence server's GET /status ("state", server/license-worker/src/sales_state.js): the
// same answer the site's price page reads. Only what the server names is open. No answer (Unknown), or one without a
// state this version knows, as an older server gives (Unsaid): nothing is open, and the page says which of the two it is.
// The app orders through /order, so a plan also has to be in the old "methods" field, which names what /order takes:
//   manual  a payment link the seller checks by hand       card  the card subscription opened by the server's checkout
//   bank    계좌이체 to the seller's account, the member logged in (single plans only; the state code counts it as manual)
// A plan that only a payment company sells (src/pay/ on the server) is therefore not offered here yet, and the site's
// price page (sale.js) follows the same rule: it never opens a button for something the app cannot sell.
// No Avalonia here: SystemBoost.Account.Tests compiles this file as it is.
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace SystemBoost.App.Services;

public sealed record SalesState(string Code, string Note, IReadOnlySet<string> Manual, IReadOnlySet<string> Card, IReadOnlyDictionary<string, string> PlanCodes)
{
    private static readonly Dictionary<string, string> Labels = new()
    {
        ["preparing"] = "판매 준비 중", ["free"] = "무료 다운로드 가능", ["manual"] = "수동 결제 가능", ["card"] = "카드 결제 가능",
        ["subscription"] = "정기구독 가능", ["paused"] = "신규 판매 일시 중단", ["maintenance"] = "점검 중",
    };

    public static readonly SalesState Unknown = new("", "", new HashSet<string>(), new HashSet<string>(), new Dictionary<string, string>());

    /// The server answered, but said nothing this version can read about sales: the internet connection is not the reason.
    public static readonly SalesState Unsaid = Unknown with { Answered = true };
    public bool Answered { get; private init; }

    /// Plans open for 계좌이체 (BankTransfer.cs): empty from a server that does not offer it.
    public IReadOnlySet<string> Bank { get; private init; } = new HashSet<string>();

    public bool Known => Code.Length > 0;
    public string Label => !Known ? "판매 상태를 확인하지 못했어요" : !Selling ? Labels[Code]
                        : !AnyOpen ? "지금은 앱에서 살 수 없어요" : Labels[Card.Count > 0 ? "subscription" : "manual"];   // what the app can sell now
    private bool Selling => Code is "manual" or "card" or "subscription";
    public bool AnyOpen => Manual.Count > 0 || Card.Count > 0 || Bank.Count > 0;
    public IReadOnlySet<string> For(string method) => method switch { "card" => Card, "bank" => Bank, _ => Manual };

    /// The buy button of a plan that is not open.
    public string ClosedButton(string plan) => !Known ? "판매 상태 확인 못 함" : (Code is "paused" or "maintenance" ? Code : PlanCodes.TryGetValue(plan, out var c) ? c : "") switch
    {
        "paused" => "신규 판매 일시 중단", "maintenance" => "점검 중", _ => "결제 준비 중",
    };

    /// The plan page's line while nothing is open.
    public string ClosedText() => Label + (Known ? Selling ? "." : ". 지금은 앱에서 살 수 있는 플랜이 없어요." : Answered ? ". 지금은 팔지 않아요. 판매를 시작하면 여기에 나와요."
                                                                          : ". 판매자 서버에 연결하지 못했어요. 인터넷 연결을 확인하고 이 화면을 다시 열어 주세요.") +
                                  (Note.Length > 0 ? " 판매자 안내: " + Note : "") + " 키를 받았다면 여기에 등록하세요.";

    public static SalesState Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("state", out var s) || s.ValueKind != JsonValueKind.Object ||
            Text(s, "code") is not { } code || !Labels.ContainsKey(code) || !s.TryGetProperty("products", out var products) || products.ValueKind != JsonValueKind.Object)
            return Unsaid;
        var manual = new HashSet<string>();
        var card = new HashSet<string>();
        var bank = new HashSet<string>();
        var codes = new Dictionary<string, string>();
        bool selling = code is "manual" or "card" or "subscription";
        HashSet<string> orderManual = Ordered(root, "manual"), orderCard = Ordered(root, "card"), orderBank = Ordered(root, "bank");
        foreach (var p in products.EnumerateObject())
        {
            if (p.Value.ValueKind != JsonValueKind.Object) continue;
            if (Text(p.Value, "code") is { } c) codes[p.Name] = c;
            if (!selling || !p.Value.TryGetProperty("buy", out var buy) || buy.ValueKind != JsonValueKind.True) continue;
            var methods = Strings(p.Value, "methods");
            if (methods.Contains("manual") && orderManual.Contains(p.Name)) manual.Add(p.Name);
            if (methods.Contains("subscription") && orderCard.Contains(p.Name)) card.Add(p.Name);
            if (methods.Contains("bank") && orderBank.Contains(p.Name)) bank.Add(p.Name);
        }
        var note = (Text(s, "note") ?? "").Trim();
        return new SalesState(code, note.Length > 200 ? note[..200] : note, manual, card, codes) { Bank = bank };
    }

    private static HashSet<string> Ordered(JsonElement root, string method) =>
        root.TryGetProperty("methods", out var m) && m.ValueKind == JsonValueKind.Object ? Strings(m, method) : new HashSet<string>();

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static HashSet<string> Strings(JsonElement e, string name)
    {
        var set = new HashSet<string>();
        if (e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array)
            foreach (var x in a.EnumerateArray()) if (x.ValueKind == JsonValueKind.String) set.Add(x.GetString()!);
        return set;
    }
}
