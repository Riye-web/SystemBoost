// 계좌이체 (bank transfer) orders: the licence server's answers to POST /order?method=bank and POST /order/bank, the
// amount and deadline as the plan page shows them, and the refund account a support refund request may carry.
// The seller's account (bank, number, holder) is never written to disk: the app keeps it in memory and asks
// /order/bank again after a restart. A reply without "bank" (the seller switched bank transfer off) shows no account.
// No Avalonia here: SystemBoost.Account.Tests compiles this file as it is.
using System;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SystemBoost.App.Services;

/// The account to pay into, as the server gives it.
public sealed record BankAccount(string Name, string Number, string Holder);

/// A bank-transfer order. Depositor: the code the buyer writes as 입금자명. Bank: null when the server did not send it.
/// Status: "requested" or "paid" ("입금했어요" was pressed).
public sealed record BankOrder(string Code, int Amount, string Depositor, DateTimeOffset? Due, int Hours, BankAccount? Bank,
                               DateTime? Extends = null, string Status = "requested");

/// The account a bank-transfer purchase is refunded to (support refund request, "refundAccount").
public sealed record RefundAccount(string Bank, string Number, string Holder);

public static class BankTransfer
{
    public const int MaxBankName = 20, MaxHolder = 20, MinNumber = 6, MaxNumber = 30;

    /// The answer to /order (method bank) or /order/bank; null when it is not a bank order this version can read.
    public static BankOrder? Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || Text(root, "code") is not { Length: > 0 } code) return null;
        if (!root.TryGetProperty("amount", out var a) || a.ValueKind != JsonValueKind.Number || !a.TryGetInt32(out var amount) || amount <= 0) return null;
        var depositor = (Text(root, "depositor") ?? "").Trim();
        if (depositor.Length == 0) return null;
        DateTimeOffset? due = Text(root, "due") is { } d && DateTimeOffset.TryParse(d, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;
        int hours = root.TryGetProperty("hours", out var h) && h.ValueKind == JsonValueKind.Number && h.TryGetInt32(out var hh) && hh > 0 ? hh : 48;
        BankAccount? bank = null;
        if (root.TryGetProperty("bank", out var b) && b.ValueKind == JsonValueKind.Object &&
            Text(b, "name") is { } name && Text(b, "number") is { } number && Text(b, "holder") is { } holder &&
            name.Trim().Length > 0 && number.Trim().Length > 0 && holder.Trim().Length > 0)
            bank = new BankAccount(name.Trim(), number.Trim(), holder.Trim());
        DateTime? extends = Text(root, "extends") is { } x &&
                            DateTime.TryParse(x, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var xe) ? xe : null;
        var status = Text(root, "status") == "paid" ? "paid" : "requested";
        return new BankOrder(code, amount, depositor, due, hours, bank, extends, status);
    }

    /// 19900 -> "19,900원".
    public static string Won(int amount) => amount.ToString("N0", CultureInfo.InvariantCulture) + "원";

    /// 19900 -> "19900": what the amount's copy button puts on the clipboard (banking apps take digits only).
    public static string Digits(int amount) => amount.ToString(CultureInfo.InvariantCulture);

    /// "12월 17일 12:00까지" in the given time zone (the PC's own on screen).
    public static string DueText(DateTimeOffset due, TimeZoneInfo zone)
    {
        var t = TimeZoneInfo.ConvertTime(due, zone);
        return $"{t.Month}월 {t.Day}일 {t.Hour:00}:{t.Minute:00}까지";
    }

    /// The one line that says how to pay.
    public static string Instruction(BankOrder o) =>
        $"입금자명을 {o.Depositor}로 바꿔서 정확히 {Won(o.Amount)}을 보내 주세요. 금액이나 입금자명이 다르면 확인이 늦어질 수 있어요.";

    /// What /order (method bank) answered with an error, for the screen.
    public static string OrderError(int status, string? error) => status switch
    {
        401 => "계좌이체는 로그인한 뒤에 할 수 있어요. '◈ 계정'에서 먼저 로그인해 주세요.",
        429 => "주문이 많아요. 잠시 뒤 다시 시도하세요.",
        503 when error == "seller info" => "판매자 정보를 확인하지 못해서 지금은 계좌이체를 할 수 없어요.",
        503 => "지금은 이 플랜을 계좌이체로 살 수 없어요. 이 화면을 다시 열면 판매 상태를 새로 확인해요.",
        _ => "주문을 만들지 못했어요. 잠시 뒤 다시 시도하세요.",
    };

    /// What /order/bank said about an order that is no longer open (409): approved, or rejected with a reason.
    public static string ClosedText(string code, string? status, string? reason) => status == "approved"
        ? $"주문 {code}은 승인됐어요. 키가 곧 이 PC에 와요."
        : $"주문 {code}은 닫혔어요: {(string.IsNullOrWhiteSpace(reason) ? "입금을 확인하지 못했어요" : reason!.Trim())}. 입금했다면 고객센터 '문의하기'로 주문 코드를 보내 주세요.";

    /// The refund account typed into the refund form. All three empty: nothing is sent (null, null).
    /// Otherwise either the account to send or a message saying what to fix.
    public static (RefundAccount? account, string? error) CheckRefundAccount(string? bank, string? number, string? holder)
    {
        bank = (bank ?? "").Trim();
        holder = (holder ?? "").Trim();
        number = Regex.Replace((number ?? "").Trim(), @"\s+", "");
        if (bank.Length == 0 && number.Length == 0 && holder.Length == 0) return (null, null);
        if (bank.Length == 0 || number.Length == 0 || holder.Length == 0)
            return (null, "환불 받을 계좌는 은행, 계좌번호, 예금주를 모두 적어 주세요. 계좌이체로 사지 않았다면 모두 비워 두세요.");
        if (bank.Length > MaxBankName) return (null, $"은행 이름은 {MaxBankName}자까지 적을 수 있어요.");
        if (holder.Length > MaxHolder) return (null, $"예금주는 {MaxHolder}자까지 적을 수 있어요.");
        if (number.Length < MinNumber || number.Length > MaxNumber || !Regex.IsMatch(number, "^[0-9-]+$") || !Regex.IsMatch(number, "[0-9]"))
            return (null, $"계좌번호는 숫자와 -만 써서 {MinNumber}~{MaxNumber}자로 적어 주세요.");
        return (new RefundAccount(bank, number, holder), null);
    }

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
