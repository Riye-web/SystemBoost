// The mock provider: a stand-in payment company for tests and the local test mode. No network; deterministic.
// Its "company side" lives in KV under pay:mock:* (payments, billing keys, a switch that makes the next charges fail),
// so a whole purchase -> webhook -> key -> renewal -> failure -> cancel -> refund cycle runs inside one Worker.
// On only when SALES_MODE (or the dashboard's sales mode) is "test" AND env.PAY_MOCK is "1" (core.js mockOn): it
// hands out keys for clicks, so it must never answer in production (keys it gives are test keys, 24 hours).
// Webhooks are signed like PortOne's (Standard Webhooks) with PAY_MOCK_SECRET (a fixed test secret when unset).
import { swSign, swVerify } from "./standard_webhooks.js";

export const MOCK_SECRET_DEFAULT = "whsec_bW9jay13ZWJob29rLXNlY3JldC0wMTIzNDU2Nzg5";   // base64 of a made-up test secret
const secret = env => env.PAY_MOCK_SECRET || MOCK_SECRET_DEFAULT;
const TTL = 60 * 60 * 24 * 30;
const get = async (env, pid) => { try { return JSON.parse((await env.LICENSES.get("pay:mock:" + pid)) || "null"); } catch { return null; } };
const put = (env, p) => env.LICENSES.put("pay:mock:" + p.pid, JSON.stringify(p), { expirationTtl: TTL });
const view = p => ({ ppid: p.ppid, pid: p.pid, status: p.status, amount: p.amount, cancelled: p.cancelled || 0, receipt: "https://mock.invalid/receipt/" + p.pid });

/** The "company side" of the mock: what a buyer's click on the mock page does. outcome "pay" | "fail". */
export async function mockPay(env, { pid, amount, outcome, kind, customerKey }) {
  const p = { ppid: "mock_" + pid, pid, amount, cancelled: 0, status: outcome === "pay" ? "paid" : "failed" };
  if (kind === "sub") {   // a card was registered; the first payment is charged by the server with the billing key
    if (outcome !== "pay") return { billingKey: "" };
    const billingKey = "mock_bk_" + pid;
    await env.LICENSES.put("pay:mock:bk:" + billingKey, JSON.stringify({ customerKey, on: true }), { expirationTtl: TTL });
    return { billingKey };
  }
  await put(env, p);
  return { ppid: p.ppid };
}
/** Make the next `n` billing charges fail (renewal failure tests). */
export const mockFailNext = (env, n) => env.LICENSES.put("pay:mock:ctl", JSON.stringify({ fail: Math.max(0, Math.floor(n)) }), { expirationTtl: TTL });
/** A signed mock webhook, as the company would send it: {headers, raw}. */
export async function mockWebhook(env, body, { id, ts } = {}) {
  const raw = JSON.stringify(body);
  id = id || "msg_" + (body?.data?.paymentId || body?.data?.billingKey || "x") + "_" + String(body?.type || "");
  ts = ts || String(Math.floor(Date.now() / 1000));
  return { raw, headers: { "webhook-id": id, "webhook-timestamp": ts, "webhook-signature": await swSign(secret(env), id, ts, raw) } };
}

export const mock = {
  id: "mock",
  name: "테스트 결제(모의)",
  configured: () => true,   // core.js mockOn decides whether it is offered
  page(env, o) {
    // Two buttons that play the payment company; the server records the outcome and sends the buyer back.
    const code = `function start() {}
for (const b of document.querySelectorAll("button[data-outcome]")) b.addEventListener("click", async () => {
  const r = await fetch("/pay/mock/act", { method: "POST", headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ code: ${JSON.stringify(o.code)}, outcome: b.dataset.outcome }) });
  const j = await r.json(); if (j.url) location.href = j.url; else document.getElementById("msg").textContent = j.error || "오류";
});`;
    return { scripts: [], connect: ["'self'"], frames: [], code, mock: true };
  },
  returnParams: q => ({ pid: q.get("pid") || "", ppid: q.get("ppid") || "", billingKey: q.get("billingKey") || "", failed: q.get("fail") === "1" }),
  async confirm(env, { pid }) { return this.fetchPayment(env, { pid }); },
  async issueBilling(env, { billingKey }) {
    const b = billingKey ? JSON.parse((await env.LICENSES.get("pay:mock:bk:" + billingKey)) || "null") : null;
    return b?.on ? { ok: true, billingKey } : { ok: false, code: "no billing key" };
  },
  async charge(env, { billingKey, pid, amount }) {
    const b = JSON.parse((await env.LICENSES.get("pay:mock:bk:" + billingKey)) || "null");
    if (!b?.on) return { ok: false, status: 400, code: "NOT_FOUND_BILLING_KEY" };
    const was = await get(env, pid);
    if (was) return { ok: true, payment: view(was) };   // the same payment id twice: the company answers the first result
    let ctl = {};
    try { ctl = JSON.parse((await env.LICENSES.get("pay:mock:ctl")) || "{}"); } catch {}
    const fail = (ctl.fail || 0) > 0;
    if (fail) await mockFailNext(env, ctl.fail - 1);
    const p = { ppid: "mock_" + pid, pid, amount, cancelled: 0, status: fail ? "failed" : "paid" };
    await put(env, p);
    return fail ? { ok: false, status: 400, code: "REJECT_CARD_PAYMENT", payment: view(p) } : { ok: true, payment: view(p) };
  },
  declined: r => ["NOT_FOUND_BILLING_KEY", "REJECT_CARD_PAYMENT"].includes(r?.code),
  async fetchPayment(env, { pid }) {
    const p = await get(env, pid);
    return p ? { ok: true, payment: view(p) } : { ok: false, status: 404, code: "NOT_FOUND_PAYMENT" };
  },
  async refund(env, { pid, amount, full }) {
    const p = await get(env, pid);
    if (!p || !["paid", "partial_cancelled"].includes(p.status)) return { ok: false, status: 400, code: "NOT_CANCELABLE" };
    const left = p.amount - (p.cancelled || 0), take = full ? left : amount;
    if (!(take > 0 && take <= left)) return { ok: false, status: 400, code: "INVALID_CANCEL_AMOUNT" };
    p.cancelled = (p.cancelled || 0) + take;
    p.status = p.cancelled >= p.amount ? "cancelled" : "partial_cancelled";
    await put(env, p);
    return { ok: true, payment: view(p) };
  },
  async deleteBilling(env, { billingKey }) {
    await env.LICENSES.put("pay:mock:bk:" + billingKey, JSON.stringify({ on: false }), { expirationTtl: TTL });
    return { ok: true };
  },
  verifyWebhook: (env, headers, raw, now) => swVerify(secret(env), headers, raw, now),
  mapWebhook(body) {
    const t = String(body?.type || ""), d = body?.data || {};
    if (/^Transaction\./.test(t)) return { type: "payment", pid: String(d.paymentId || ""), ppid: "mock_" + String(d.paymentId || "") };
    if (t === "BillingKey.Deleted") return { type: "billing_deleted", billingKey: String(d.billingKey || "") };
    return { type: "ignore", what: t };
  },
};
