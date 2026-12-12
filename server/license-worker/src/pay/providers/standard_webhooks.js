// Standard Webhooks signatures (https://github.com/standard-webhooks/standard-webhooks/blob/main/spec/standard-webhooks.md,
// read 2026-12-10), used by PortOne V2 webhooks and by the mock provider:
//   webhook-id, webhook-timestamp (Unix seconds), webhook-signature: space-separated "v1,<base64 HMAC-SHA256>"
//   signed content "<id>.<timestamp>.<raw body>", key = base64-decoded secret after "whsec_".
import { b64, enc, hmacSha256, safeEqual, unb64 } from "../util.js";

const TOLERANCE_S = 5 * 60;
export function secretBytes(secret) {
  const s = String(secret || "");
  if (!s) return null;
  const body = s.startsWith("whsec_") ? s.slice(6) : s;
  try { const b = unb64(body); if (b.length >= 16) return b; } catch { /* not base64: the text itself */ }
  return enc.encode(s);
}
export async function swSign(secret, id, ts, raw) {
  return "v1," + b64(await hmacSha256(secretBytes(secret), `${id}.${ts}.${raw}`));
}
export async function swVerify(secret, headers, raw, now = Date.now()) {
  const key = secretBytes(secret);
  const id = headers.get("webhook-id") || "", ts = headers.get("webhook-timestamp") || "", sig = headers.get("webhook-signature") || "";
  if (!key || !id || id.length > 200 || !/^\d{1,12}$/.test(ts) || !sig || sig.length > 2000) return { ok: false, reason: "signature" };
  if (Math.abs(now / 1000 - Number(ts)) > TOLERANCE_S) return { ok: false, reason: "time" };
  const want = await hmacSha256(key, `${id}.${ts}.${raw}`);
  let good = false;
  for (const part of sig.split(" ")) {
    const [v, s] = part.split(",");
    if (v !== "v1" || !s) continue;
    let got;
    try { got = unb64(s); } catch { continue; }
    if (safeEqual(want, got)) good = true;   // every value is compared: no early exit
  }
  return good ? { ok: true, id: "w:" + id } : { ok: false, reason: "signature" };
}
