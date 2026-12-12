// The subscription status the server's payment layer reports for this PC's key (POST /pay/subscription,
// server/license-worker/src/pay/core.js): the plan, its state, the next charge (date and amount), and the addresses of
// the self-service page (status, payment history with receipts, cancel). No card data is ever in it.
// No Avalonia here, so SystemBoost.Account.Tests compiles this file as it is.
using System;
using System.Globalization;
using System.Text.Json;

namespace SystemBoost.App.Services;

public sealed record PayStatus(string PlanName, string State, DateTime? NextDate, long? NextAmount, DateTime? EndsAt,
                               int Fails, DateTime? RetryAt, bool CanCancel, string ManageUrl, string HistoryUrl)
{
    /// Null when the answer names no subscription (a key bought by bank transfer, a gift key, an older server).
    public static PayStatus? Parse(JsonElement r)
    {
        if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("subscription", out var s) || s.ValueKind != JsonValueKind.Object) return null;
        string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        DateTime? D(string v) => DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;
        long? N(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var x) ? x : null;
        DateTime? next = null; long? amount = null;
        if (s.TryGetProperty("next", out var nx) && nx.ValueKind == JsonValueKind.Object) { next = D(S(nx, "date")); amount = N(nx, "amount"); }
        int fails = 0; DateTime? retry = null;
        if (s.TryGetProperty("retry", out var rt) && rt.ValueKind == JsonValueKind.Object) { fails = (int)(N(rt, "fails") ?? 0); retry = D(S(rt, "next")); }
        var ends = D(S(s, "cancelAt"));
        string Url(string n) { var u = S(r, n); return u.StartsWith("https://", StringComparison.Ordinal) ? u : ""; }
        return new PayStatus(S(s, "planName"), S(s, "status"), next, amount, ends, fails, retry,
                             s.TryGetProperty("canCancel", out var c) && c.ValueKind == JsonValueKind.True, Url("manage"), Url("history"));
    }

    public static string Won(long n) => n.ToString("#,0", CultureInfo.InvariantCulture) + "원";

    /// The lines the plan page shows (Korean).
    public string[] Lines()
    {
        var state = State switch
        {
            "active" => "이용 중", "past_due" => "결제가 되지 않아 다시 시도하는 중", "cancelled" => "해지됨 (이미 결제한 기간까지 이용)",
            "ended" => "끝남", "pending" => "결제 대기", _ => State,
        };
        var lines = new System.Collections.Generic.List<string> { $"{PlanName} 구독 · {state}" };
        if (NextDate is DateTime d) lines.Add($"다음 자동 결제: {d.ToLocalTime():yyyy-MM-dd} · {(NextAmount is long a ? Won(a) : "-")}");
        if (State == "past_due" && RetryAt is DateTime r) lines.Add($"결제가 {Fails}번 되지 않았어요. {r.ToLocalTime():yyyy-MM-dd}에 다시 시도해요. 카드를 확인해 주세요.");
        if (State == "cancelled" && EndsAt is DateTime e) lines.Add($"{e.ToLocalTime():yyyy-MM-dd}까지 쓸 수 있고, 더 결제되지 않아요.");
        return lines.ToArray();
    }
}
