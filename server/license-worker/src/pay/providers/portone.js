// PortOne V2 adapter, written from the public developer docs (read 2026-12-10):
//   https://developers.portone.io/opi/ko/integration/start/v2/checkout       browser SDK, GET /payments/{paymentId}, amount check
//   https://developers.portone.io/opi/ko/integration/start/v2/billing/issue  POST /billing-keys, "Authorization: PortOne <secret>"
//   https://developers.portone.io/opi/ko/integration/start/v2/billing/payment POST /payments/{paymentId}/billing-key
//   https://developers.portone.io/api/rest-v2/payment                       cancel: POST /payments/{paymentId}/cancel
//   https://developers.portone.io/api/rest-v2/payment.billingKey            DELETE /billing-keys/{billingKey}
//   https://developers.portone.io/opi/ko/integration/webhook/readme-v2      Standard Webhooks, re-query the payment
// PortOne itself needs a contract with a PG behind it (channel key). Off unless the owner adds PORTONE_STORE_ID,
// PORTONE_CHANNEL_KEY (vars), PORTONE_API_SECRET and PORTONE_WEBHOOK_SECRET (secrets).
// Card numbers never reach this server: the buyer types them in the PG's window opened by PortOne's browser SDK.
import { swVerify } from "./standard_webhooks.js";

const API = "https://api.portone.io";
const SDK = "https://cdn.portone.io/v2/browser-sdk.js";

async function call(env, method, path, body) {
  let res;
  try {
    res = await fetch(API + path, {
      method,
      headers: { Authorization: "PortOne " + String(env.PORTONE_API_SECRET), "Content-Type": "application/json" },
      body: body ? JSON.stringify(body) : undefined,
      signal: AbortSignal.timeout(60000),
    });
  } catch { return { ok: false, status: 0, network: true }; }
  const j = await res.json().catch(() => null);
  return res.ok ? { ok: true, status: res.status, body: j } : { ok: false, status: res.status, code: j?.type || "", message: String(j?.message || "").slice(0, 200) };
}
const STATUS = { PAID: "paid", FAILED: "failed", CANCELLED: "cancelled", PARTIAL_CANCELLED: "partial_cancelled" };
function norm(p) {
  if (!p || typeof p !== "object") return null;
  const total = Number(p.amount?.total), cancelled = Number(p.amount?.cancelled || 0);
  return { ppid: String(p.id || ""), pid: String(p.id || ""), status: STATUS[p.status] || "pending",
           amount: Number.isFinite(total) ? total : 0, cancelled: Number.isFinite(cancelled) ? cancelled : 0,
           receipt: typeof p.receiptUrl === "string" && /^https:\/\//.test(p.receiptUrl) ? p.receiptUrl : "" };
}
// A payment is only worth a key when it is in won, at this store and through the channel set up here: the browser picks
// the channel, the currency and the billing key, and every channel of a store is public. A channel of type TEST takes no
// real money: with the owner's own test channel the keys are test keys (24 hours, as with Toss's test_ keys), any other
// is refused. (API schema: status PAID has storeId, currency and channel {type: LIVE | TEST, key?}.)
function problemOf(env, p) {
  if (p.storeId !== String(env.PORTONE_STORE_ID)) return "다른 상점의 결제";
  if (p.currency !== "KRW") return "원화가 아닌 결제(" + String(p.currency ?? "통화 없음").slice(0, 10) + ")";
  const ch = p.channel || {}, own = ch.key === String(env.PORTONE_CHANNEL_KEY);
  if (ch.type !== "LIVE" && !(ch.type === "TEST" && own)) return "실제 결제 채널이 아닌 결제(" + String(ch.type ?? "채널 없음").slice(0, 10) + ")";
  if (ch.key !== undefined && !own) return "설정하지 않은 채널의 결제";
  return "";
}
const full = (env, b) => { const n = norm(b); return n && { ...n, problem: problemOf(env, b), test: b.channel?.type !== "LIVE" }; };
const store = env => ({ storeId: String(env.PORTONE_STORE_ID) });
const q = env => "?storeId=" + encodeURIComponent(String(env.PORTONE_STORE_ID));
const fetchPayment = async (env, { pid }) => {
  const r = await call(env, "GET", "/payments/" + encodeURIComponent(pid) + q(env));
  return r.ok ? { ok: true, payment: full(env, r.body) } : r;
};
// What the company says when the card will not be charged whatever is tried again (besides a payment in state FAILED)
const DECLINED = new Set(["BILLING_KEY_NOT_FOUND", "BILLING_KEY_ALREADY_DELETED"]);

export const portone = {
  id: "portone",
  name: "포트원",
  configured: env => !!(env.PORTONE_STORE_ID && env.PORTONE_CHANNEL_KEY && env.PORTONE_API_SECRET && env.PORTONE_WEBHOOK_SECRET),
  page(env, o, urls) {
    const common = `storeId: ${JSON.stringify(String(env.PORTONE_STORE_ID))}, channelKey: ${JSON.stringify(String(env.PORTONE_CHANNEL_KEY))}`;
    const go = o.kind === "sub"
      ? `PortOne.requestIssueBillingKey({ ${common}, billingKeyMethod: "CARD", issueId: ${JSON.stringify(o.pid)}, issueName: ${JSON.stringify(o.orderName)},
           customer: { customerId: ${JSON.stringify(o.customerKey)} }, redirectUrl: ${JSON.stringify(urls.success)} })`
      : `PortOne.requestPayment({ ${common}, paymentId: ${JSON.stringify(o.pid)}, orderName: ${JSON.stringify(o.orderName)},
           totalAmount: ${Number(o.amount)}, currency: "KRW", payMethod: "CARD", redirectUrl: ${JSON.stringify(urls.success)} })`;
    // In a desktop browser the SDK answers in the page instead of redirecting: go to the same return address.
    const code = `function start() { Promise.resolve(${go}).then(r => { if (!r) return;
  const u = new URL(${JSON.stringify(urls.success)}); for (const k of ["paymentId", "billingKey", "code", "message"]) if (r[k]) u.searchParams.set(k, r[k]);
  location.href = u.toString(); }); }`;
    return { scripts: [SDK], connect: ["https://*.portone.io"], frames: ["https://*.portone.io"], code };
  },
  // redirectUrl gets ?paymentId (payment) or ?billingKey (billing); "code" means it failed or was closed
  returnParams: q => ({ pid: q.get("paymentId") || "", ppid: q.get("paymentId") || "", billingKey: q.get("billingKey") || "",
                        failed: !!q.get("code") }),
  // No confirm step: the payment is fetched and its amount compared with the order (core.js).
  confirm: (env, { pid }) => fetchPayment(env, { pid }),
  // The billing key comes back from the browser; it is only used to charge (which fails for a key of another store).
  issueBilling: async (env, { billingKey }) => typeof billingKey === "string" && billingKey.length > 0 && billingKey.length <= 200
    ? { ok: true, billingKey } : { ok: false, code: "no billing key" },
  async charge(env, { billingKey, customerKey, pid, amount, orderName }) {
    const r = await call(env, "POST", "/payments/" + encodeURIComponent(pid) + "/billing-key",
                         { ...store(env), billingKey, orderName, customer: { id: customerKey }, amount: { total: amount }, currency: "KRW" });
    if (!r.ok) return r;
    return fetchPayment(env, { pid });   // the answer of the charge is checked by fetching the payment
  },
  declined: r => DECLINED.has(r?.code),
  fetchPayment,
  // left: what can still be cancelled before this request. PortOne only cancels while that is true, so the same request
  // arriving twice cancels once (CANCELLABLE_AMOUNT_CONSISTENCY_BROKEN the second time).
  async refund(env, { pid, amount, reason, full, left }) {
    const r = await call(env, "POST", "/payments/" + encodeURIComponent(pid) + "/cancel",
                         { ...store(env), reason: String(reason || "환불").slice(0, 200), ...(full ? {} : { amount }), ...(left > 0 ? { currentCancellableAmount: left } : {}) });
    return r.ok ? fetchPayment(env, { pid }) : r;
  },
  async deleteBilling(env, { billingKey }) {
    const r = await call(env, "DELETE", "/billing-keys/" + encodeURIComponent(billingKey) + q(env));
    return { ok: r.ok || r.status === 404, status: r.status };
  },
  verifyWebhook: (env, headers, raw, now) => swVerify(env.PORTONE_WEBHOOK_SECRET, headers, raw, now),
  // webhook version 2024-04-25: {type, timestamp, data: {storeId, paymentId, transactionId, billingKey?}}
  mapWebhook(body) {
    const t = String(body?.type || ""), d = body?.data || {};
    if (/^Transaction\./.test(t)) return { type: "payment", pid: String(d.paymentId || ""), ppid: String(d.paymentId || "") };
    if (t === "BillingKey.Deleted") return { type: "billing_deleted", billingKey: String(d.billingKey || "") };
    return { type: "ignore", what: t };
  },
};
