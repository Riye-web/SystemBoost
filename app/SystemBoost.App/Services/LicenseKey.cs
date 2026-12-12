// Reading a licence key: <payload>.<signature>, both base64url. The payload is JSON the shop signed (ECDSA P-256,
// SHA-256): plan, email, expires, issued, sub. License.cs passes the shop's public key and the time; nothing here
// touches files or the network. No Avalonia: SystemBoost.Account.Tests compiles this file as it is and checks it with
// a key pair of its own (SystemBoost.Wiring.Tests checks that License really asks).
using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SystemBoost.App.Services;

public sealed record LicenseInfo(string Plan, string Email, DateTime? Expires, string Source, string? Sub = null, DateTime? Issued = null);

public static class LicenseKey
{
    /// What the key says, or null with a message: not signed by the holder of publicKey (SubjectPublicKeyInfo, DER,
    /// base64), not a key at all, or run out (unless allowExpired: a subscription renews from a key that ran out).
    public static LicenseInfo? Verify(string key, string publicKey, DateTime utcNow, out string error, bool allowExpired = false)
    {
        error = "";
        if (string.IsNullOrEmpty(publicKey)) { error = "아직 결제 연동 전이라 키를 확인할 수 없어요"; return null; }
        var parts = key.Split('.');
        if (parts.Length != 2) { error = "키 형식이 맞지 않아요"; return null; }
        byte[] payload, sig;
        try { payload = B64Url(parts[0]); sig = B64Url(parts[1]); }
        catch (FormatException) { error = "키 형식이 맞지 않아요"; return null; }
        using var ec = ECDsa.Create();
        ec.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
        if (!ec.VerifyData(payload, sig, HashAlgorithmName.SHA256)) { error = "올바른 키가 아니에요"; return null; }
        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(payload));
        var r = doc.RootElement;
        DateTime? exp = r.TryGetProperty("expires", out var e) && e.ValueKind == JsonValueKind.String ? DateTime.Parse(e.GetString()!).ToUniversalTime() : null;
        if (!allowExpired && exp != null && exp < utcNow)
        {
            error = r.TryGetProperty("sub", out var s0) && s0.ValueKind == JsonValueKind.String
                ? "기간이 끝난 카드 구독 키예요. 구독이 이어지고 있다면 '등록'을 누를 때 새 키를 받아 와요"
                : "기간이 끝난 키예요. '★ 플랜'에서 새로 구매하세요";
            return null;
        }
        DateTime? issued = r.TryGetProperty("issued", out var i) && i.ValueKind == JsonValueKind.String && DateTime.TryParse(i.GetString(),
                               CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var at) ? at : null;
        return new LicenseInfo(r.GetProperty("plan").GetString() ?? "premium", r.TryGetProperty("email", out var m) ? m.GetString() ?? "" : "", exp, "key",
                               r.TryGetProperty("sub", out var sb) ? sb.GetString() : null, issued);
    }

    /// GET /check: only a plain {"revoked": true} takes a key away. Anything else changes nothing.
    public static bool Revoked(JsonElement answer) =>
        answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("revoked", out var rv) && rv.ValueKind == JsonValueKind.True;

    public static byte[] B64Url(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}
