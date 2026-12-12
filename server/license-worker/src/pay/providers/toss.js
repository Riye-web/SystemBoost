// Toss Payments adapter (core API v1), written from the public developer docs (read 2026-12-10):
//   https://docs.tosspayments.com/reference                         confirm, get, cancel, billing key issue/charge
//   https://docs.tosspayments.com/reference/using-api/authorization Basic auth (secret key + ":"), Idempotency-Key
//   https://docs.tosspayments.com/reference/using-api/webhook-events tosspayments-webhook-signature (HMAC-SHA256)
//   https://docs.tosspayments.com/guides/v2/webhook                 events, retries, 5-minute transmission-time check
//   https://docs.tosspayments.com/guides/v2/billing/integration     billing: Toss does not schedule, the merchant charges
// Off unless the owner adds TOSS_CLIENT_KEY (var), TOSS_SECRET_KEY and TOSS_WEBHOOK_SECRET (secrets). Never called with
// real keys in tests: the requests are checked against a stand-in for the API.
// Card numbers never reach this server: the buyer types them in Toss's own payment window (js.tosspayments.com).
import { b64, enc, hmacSha256, safeEqual, unb64 } from "../util.js";

const API = "https://api.tosspayments.com";
const SDK = "https://js.tosspayments.com/v2/standard";
const TOLERANCE_MS = 5 * 60 * 1000;

const auth = env => "Basic " + b64(enc.encode(String(env.TOSS_SECRET_KEY) + ":"));
async function call(env, method, path, body, idem) {
  let res;
  try {
    res = await fetch(API + path, {
      method,
      headers: { Authorization: auth(env), "Content-Type": "application/json", ...(idem ? { "Idempotency-Key": String(idem).slice(0, 300) } : {}) },
      body: body ? JSON.stringify(body) : undefined,
      signal: AbortSignal.timeout(60000),   // billing approval: at least 60 s (docs)
    });
  } catch { return { ok: false, status: 0, network: true }; }
  const j = await res.json().catch(() => null);
  return res.ok ? { ok: true, status: res.status, body: j } : { ok: false, status: res.status, code: j?.code || "", message: String(j?.message || "").slice(0, 200) };
}
const STATUS = { DONE: "paid", CANCELED: "cancelled", PARTIAL_CANCELED: "partial_cancelled", ABORTED: "failed", EXPIRED: "failed" };
function norm(p) {
  if (!p || typeof p !== "object") return null;
  const total = Number(p.totalAmount), balance = Number(p.balanceAmount ?? p.totalAmount);
  return { ppid: String(p.paymentKey || ""), pid: String(p.orderId || ""), status: STATUS[p.status] || "pending",
           amount: Number.isFinite(total) ? total : 0, cancelled: Number.isFinite(total - balance) ? Math.max(0, total - balance) : 0,
           receipt: typeof p.receipt?.url === "string" && /^https:\/\//.test(p.receipt.url) ? p.receipt.url : "" };
}
// The secret key belongs to one store, and its kind (test_, live_) says whether money moves (core.js); the currency is
// in the payment.
const done = r => r.ok ? { ok: true, payment: r.body && typeof r.body === "object" ? { ...norm(r.body), problem: r.body.currency === "KRW" ? "" : "원화가 아닌 결제(" + String(r.body.currency ?? "통화 없음").slice(0, 10) + ")" } : null } : r;
// 카드 자동결제 승인 error codes that say the card or the registration is refused (docs, error-codes, read 2026-12-11).
// Everything else (401, 5xx, FAILED_*, DUPLICATED_ORDER_ID, unknown codes) says nothing about the card.
const DECLINED = new Set(["INVALID_STOPPED_CARD", "INVALID_REJECT_CARD", "INVALID_CARD_EXPIRATION", "INVALID_CARD_NUMBER", "INVALID_CARD_LOST_OR_STOLEN",
  "INVALID_BILL_KEY_REQUEST", "NOT_SUPPORTED_CARD_TYPE", "NOT_REGISTERED_CARD_COMPANY", "NOT_MATCHES_CUSTOMER_KEY", "REJECT_CARD_PAYMENT",
  "REJECT_ACCOUNT_PAYMENT", "REJECT_CARD_COMPANY", "EXCEED_MAX_AUTH_COUNT", "KYC_BLOCKED"]);

export const toss = {
  id: "toss",
  name: "토스페이먼츠",
  configured: env => !!(env.TOSS_CLIENT_KEY && env.TOSS_SECRET_KEY && env.TOSS_WEBHOOK_SECRET),
  // The checkout page's script (the page itself is core.js checkoutPage). o: {pid, amount, kind, orderName, customerKey}
  page(env, o, urls) {
    const init = `const tp = TossPayments(${JSON.stringify(String(env.TOSS_CLIENT_KEY))});
const pay = tp.payment({ customerKey: ${JSON.stringify(o.customerKey)} });`;
    const go = o.kind === "sub"
      ? `pay.requestBillingAuth({ method: "CARD", successUrl: ${JSON.stringify(urls.success)}, failUrl: ${JSON.stringify(urls.fail)} })`
      : `pay.requestPayment({ method: "CARD", amount: { currency: "KRW", value: ${Number(o.amount)} }, orderId: ${JSON.stringify(o.pid)},
           orderName: ${JSON.stringify(o.orderName)}, successUrl: ${JSON.stringify(urls.success)}, failUrl: ${JSON.stringify(urls.fail)} })`;
    return { scripts: [SDK], connect: ["https://*.tosspayments.com"], frames: ["https://*.tosspayments.com"], code: init + "\nfunction start() { " + go + "; }" };
  },
  // successUrl gets ?paymentKey&orderId&amount (payment) or ?authKey&customerKey (billing). The amount is only compared.
  returnParams: q => ({ ppid: q.get("paymentKey") || "", pid: q.get("orderId") || "", amount: q.get("amount"),
                        authKey: q.get("authKey") || "", customerKey: q.get("customerKey") || "" }),
  // Payment confirm: the amount sent is the server's (the order's), never the redirect's.
  confirm: async (env, { pid, ppid, amount }) => done(await call(env, "POST", "/v1/payments/confirm", { paymentKey: ppid, orderId: pid, amount }, "confirm-" + pid)),
  async issueBilling(env, { authKey, customerKey }) {
    const r = await call(env, "POST", "/v1/billing/authorizations/issue", { authKey, customerKey });
    return r.ok && typeof r.body?.billingKey === "string" ? { ok: true, billingKey: r.body.billingKey } : { ok: false, status: r.status, code: r.code || "no billing key" };
  },
  // idem: another Idempotency-Key than the payment id, for a try after the payment was looked up and is not there (the
  // same key would only give the first answer again, also an error). The order id still stops a second payment.
  charge: async (env, { billingKey, customerKey, pid, amount, orderName, idem }) =>
    done(await call(env, "POST", "/v1/billing/" + encodeURIComponent(billingKey), { customerKey, amount, orderId: pid, orderName }, idem || pid)),
  declined: r => DECLINED.has(r?.code),
  fetchPayment: async (env, { ppid, pid }) => done(await (ppid ? call(env, "GET", "/v1/payments/" + encodeURIComponent(ppid))
                                                              : call(env, "GET", "/v1/payments/orders/" + encodeURIComponent(pid)))),
  // amount omitted = the whole remaining amount (full cancel)
  refund: async (env, { ppid, amount, reason, idem, full }) =>
    done(await call(env, "POST", "/v1/payments/" + encodeURIComponent(ppid) + "/cancel", { cancelReason: String(reason || "환불").slice(0, 200), ...(full ? {} : { cancelAmount: amount }) }, idem)),
  async deleteBilling(env, { billingKey }) {
    const r = await call(env, "DELETE", "/v1/billing/" + encodeURIComponent(billingKey));
    return { ok: r.ok || r.status === 404, status: r.status };
  },
  // tosspayments-webhook-signature: "v1:<base64>[,v1:<base64>…]" = HMAC-SHA256(security key, "<raw body>:<transmission time>").
  async verifyWebhook(env, headers, raw, now = Date.now()) {
    const sig = headers.get("tosspayments-webhook-signature") || "", time = headers.get("tosspayments-webhook-transmission-time") || "";
    if (!env.TOSS_WEBHOOK_SECRET || !sig || !time || sig.length > 2000) return { ok: false, reason: "signature" };
    const at = /^\d{10,13}$/.test(time) ? Number(time) * (time.length === 10 ? 1000 : 1) : Date.parse(time);
    if (!Number.isFinite(at) || Math.abs(now - at) > TOLERANCE_MS) return { ok: false, reason: "time" };
    const want = await hmacSha256(enc.encode(String(env.TOSS_WEBHOOK_SECRET)), raw + ":" + time);
    let good = false;
    for (const part of sig.split(",")) {
      let got;
      try { got = unb64(part.trim().replace(/^v1:/, "")); } catch { continue; }
      if (safeEqual(want, got)) good = true;   // every value is compared: no early exit
    }
    return good ? { ok: true, id: "t:" + time + ":" + sig.slice(0, 120) } : { ok: false, reason: "signature" };
  },
  // PAYMENT_STATUS_CHANGED carries the Payment object (orderId = our payment id); BILLING_DELETED the billing key.
  mapWebhook(body) {
    const t = body?.eventType, d = body?.data || {};
    if (t === "PAYMENT_STATUS_CHANGED" || t === "CANCEL_STATUS_CHANGED")
      return { type: "payment", pid: String(d.orderId || ""), ppid: String(d.paymentKey || "") };
    if (t === "BILLING_DELETED") return { type: "billing_deleted", billingKey: String(d.billingKey || "") };
    return { type: "ignore", what: String(t || "") };
  },
};
// for the signature tests
export const _tossSign = async (secret, raw, time) => "v1:" + b64(await hmacSha256(enc.encode(secret), raw + ":" + time));
