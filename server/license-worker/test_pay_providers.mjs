// The Toss Payments and PortOne V2 adapters (src/pay/providers/) against stand-ins for their APIs, built from their
// public docs (see the adapters' headers): the requests they send (address, method, auth header, body), how answers
// map to one payment shape, webhook signatures (good, forged, stale, several values), and a purchase through the
// worker in live mode for each, including a changed amount and a refund made in the company's console.
// No real company is called: global fetch answers only as the stand-ins, with made-up keys.
//   node test_pay_providers.mjs
import assert from "node:assert/strict";
import { createHmac, generateKeyPairSync } from "node:crypto";
import worker from "./src/index.js";
import { fakeStats } from "./fake_stats.mjs";
import { toss, _tossSign } from "./src/pay/providers/toss.js";
import { portone } from "./src/pay/providers/portone.js";
import { swSign, swVerify } from "./src/pay/providers/standard_webhooks.js";

let n = 0;
const ok = (c, what) => { assert.ok(c, what); n++; };
const calls = [];
let answer = () => ({ status: 404, body: { code: "NOT_FOUND" } });
globalThis.fetch = async (url, init = {}) => {
  url = String(url);
  assert.ok(url.startsWith("https://api.tosspayments.com/") || url.startsWith("https://api.portone.io/"), "only the stand-ins are called: " + url);
  const c = { url, method: init.method || "GET", headers: init.headers || {}, body: init.body ? JSON.parse(init.body) : null };
  calls.push(c);
  const a = answer(c);
  return new Response(JSON.stringify(a.body ?? {}), { status: a.status ?? 200, headers: { "content-type": "application/json" } });
};
const last = () => calls.at(-1);

// ------------------------------------------------------------ Toss: requests and mapping
const tenv = { TOSS_CLIENT_KEY: "test_ck_madeup", TOSS_SECRET_KEY: "test_sk_madeup", TOSS_WEBHOOK_SECRET: "made-up-security-key" };
ok(!toss.configured({}) && toss.configured(tenv), "Toss is off until all three values are there");
const tossPay = (o = {}) => ({ paymentKey: "pk_1", orderId: "SB-AAAA-BBBB", status: "DONE", currency: "KRW", totalAmount: 19900, balanceAmount: 19900, receipt: { url: "https://receipt.example/1" }, ...o });
answer = () => ({ body: tossPay() });
let r = await toss.confirm(tenv, { pid: "SB-AAAA-BBBB", ppid: "pk_1", amount: 19900 });
ok(last().url === "https://api.tosspayments.com/v1/payments/confirm" && last().method === "POST", "confirm: POST /v1/payments/confirm");
ok(last().headers.Authorization === "Basic " + Buffer.from("test_sk_madeup:").toString("base64"), "Basic auth = base64(secret key + ':')");
ok(JSON.stringify(last().body) === JSON.stringify({ paymentKey: "pk_1", orderId: "SB-AAAA-BBBB", amount: 19900 }), "confirm body");
ok(last().headers["Idempotency-Key"], "confirm carries an idempotency key");
ok(r.ok && r.payment.status === "paid" && r.payment.amount === 19900 && r.payment.cancelled === 0 && r.payment.receipt === "https://receipt.example/1", "DONE -> paid");
answer = () => ({ body: tossPay({ status: "PARTIAL_CANCELED", balanceAmount: 4900 }) });
r = await toss.refund(tenv, { ppid: "pk_1", amount: 15000, reason: "기간 중 해지", idem: "SB-AAAA-BBBB-rf1" });
ok(last().url === "https://api.tosspayments.com/v1/payments/pk_1/cancel" && last().body.cancelAmount === 15000 && last().body.cancelReason === "기간 중 해지", "partial cancel: cancelAmount");
ok(last().headers["Idempotency-Key"] === "SB-AAAA-BBBB-rf1", "a refund's idempotency key");
ok(r.payment.status === "partial_cancelled" && r.payment.cancelled === 15000, "PARTIAL_CANCELED -> partial_cancelled, cancelled = total - balance");
await toss.refund(tenv, { ppid: "pk_1", full: true, reason: "x", idem: "i" });
ok(!("cancelAmount" in last().body), "a full cancel sends no amount");
answer = () => ({ body: { billingKey: "bk_1", customerKey: "C1" } });
r = await toss.issueBilling(tenv, { authKey: "ak", customerKey: "C1" });
ok(last().url === "https://api.tosspayments.com/v1/billing/authorizations/issue" && last().body.authKey === "ak" && r.billingKey === "bk_1", "billing key issue");
answer = () => ({ body: tossPay({ orderId: "R9000000000000000001-2-0", totalAmount: 2900, balanceAmount: 2900 }) });
r = await toss.charge(tenv, { billingKey: "bk/1", customerKey: "C1", pid: "R9000000000000000001-2-0", amount: 2900, orderName: "x" });
ok(last().url === "https://api.tosspayments.com/v1/billing/bk%2F1" && last().body.orderId === "R9000000000000000001-2-0" && last().body.amount === 2900 && last().body.customerKey === "C1", "billing charge");
answer = () => ({ status: 200, body: {} });
await toss.deleteBilling(tenv, { billingKey: "bk_1" });
ok(last().method === "DELETE" && last().url === "https://api.tosspayments.com/v1/billing/bk_1", "billing key delete");
answer = () => ({ status: 400, body: { code: "REJECT_CARD_COMPANY", message: "거절" } });
r = await toss.charge(tenv, { billingKey: "b", customerKey: "C", pid: "p", amount: 1, orderName: "x" });
ok(!r.ok && r.code === "REJECT_CARD_COMPANY", "a declined charge");
for (const [s, want] of [["ABORTED", "failed"], ["EXPIRED", "failed"], ["CANCELED", "cancelled"], ["READY", "pending"]]) {
  answer = () => ({ body: tossPay({ status: s }) });
  ok((await toss.fetchPayment(tenv, { ppid: "pk_1" })).payment.status === want, s + " -> " + want);
}
// Toss webhook signature: v1:<base64 HMAC-SHA256(key, raw + ":" + time)>, several values, 5 minutes
const raw = JSON.stringify({ eventType: "PAYMENT_STATUS_CHANGED", createdAt: "2026-12-10T10:00:00.000000", data: tossPay() });
const time = new Date().toISOString();
const H = h => new Headers(h);
const good = await _tossSign(tenv.TOSS_WEBHOOK_SECRET, raw, time);
ok(good === "v1:" + createHmac("sha256", tenv.TOSS_WEBHOOK_SECRET).update(raw + ":" + time).digest("base64"), "the signature as the docs describe it");
ok((await toss.verifyWebhook(tenv, H({ "tosspayments-webhook-signature": good, "tosspayments-webhook-transmission-time": time }), raw)).ok, "good signature");
ok((await toss.verifyWebhook(tenv, H({ "tosspayments-webhook-signature": "v1:AAAA," + good, "tosspayments-webhook-transmission-time": time }), raw)).ok, "one of several values matches");
ok(!(await toss.verifyWebhook(tenv, H({ "tosspayments-webhook-signature": good, "tosspayments-webhook-transmission-time": time }), raw + " ")).ok, "body changed");
ok(!(await toss.verifyWebhook({ ...tenv, TOSS_WEBHOOK_SECRET: "other" }, H({ "tosspayments-webhook-signature": good, "tosspayments-webhook-transmission-time": time }), raw)).ok, "another key");
const old = new Date(Date.now() - 6 * 60e3).toISOString();
ok((await toss.verifyWebhook(tenv, H({ "tosspayments-webhook-signature": await _tossSign(tenv.TOSS_WEBHOOK_SECRET, raw, old), "tosspayments-webhook-transmission-time": old }), raw)).reason === "time", "older than 5 minutes");
ok(!(await toss.verifyWebhook(tenv, H({ "tosspayments-webhook-transmission-time": time }), raw)).ok, "no signature");
ok(toss.mapWebhook(JSON.parse(raw)).pid === "SB-AAAA-BBBB" && toss.mapWebhook({ eventType: "BILLING_DELETED", data: { billingKey: "b" } }).type === "billing_deleted"
   && toss.mapWebhook({ eventType: "payout.changed" }).type === "ignore", "event mapping");

// ------------------------------------------------------------ PortOne: requests and mapping
const penv = { PORTONE_STORE_ID: "store-made-up", PORTONE_CHANNEL_KEY: "channel-key-made-up", PORTONE_API_SECRET: "api-secret-made-up",
               PORTONE_WEBHOOK_SECRET: "whsec_" + Buffer.from("made-up-portone-webhook-secret").toString("base64") };
ok(!portone.configured({}) && portone.configured(penv), "PortOne is off until all four values are there");
const poPay = (o = {}) => ({ status: "PAID", id: "SB-AAAA-CCCC", storeId: "store-made-up", currency: "KRW", channel: { type: "LIVE", key: "channel-key-made-up", pgProvider: "TOSSPAYMENTS", pgMerchantId: "m" }, amount: { total: 59900, paid: 59900, cancelled: 0 }, receiptUrl: "https://receipt.example/p", ...o });
answer = () => ({ body: poPay() });
r = await portone.fetchPayment(penv, { pid: "SB-AAAA-CCCC" });
ok(last().url === "https://api.portone.io/payments/SB-AAAA-CCCC?storeId=store-made-up" && last().headers.Authorization === "PortOne api-secret-made-up", "GET /payments/{id}, Authorization: PortOne <secret>");
ok(r.payment.status === "paid" && r.payment.amount === 59900 && r.payment.receipt === "https://receipt.example/p", "PAID -> paid");
await portone.charge(penv, { billingKey: "bk-p", customerKey: "C2", pid: "R9000000000000000002-2-0", amount: 8900, orderName: "o" });
const ch = calls.at(-2);
ok(ch.url === "https://api.portone.io/payments/R9000000000000000002-2-0/billing-key" && ch.body.billingKey === "bk-p" && ch.body.amount.total === 8900 && ch.body.currency === "KRW" && ch.body.customer.id === "C2" && ch.body.storeId === "store-made-up",
   "billing-key payment body");
await portone.refund(penv, { pid: "SB-AAAA-CCCC", amount: 1000, reason: "r" });
ok(calls.at(-2).url === "https://api.portone.io/payments/SB-AAAA-CCCC/cancel" && calls.at(-2).body.amount === 1000 && calls.at(-2).body.reason === "r", "cancel body");
await portone.refund(penv, { pid: "SB-AAAA-CCCC", full: true, reason: "r" });
ok(!("amount" in calls.at(-2).body), "a full cancel sends no amount");
await portone.deleteBilling(penv, { billingKey: "bk-p" });
ok(last().method === "DELETE" && last().url.startsWith("https://api.portone.io/billing-keys/bk-p"), "billing key delete");
for (const [s, want] of [["FAILED", "failed"], ["CANCELLED", "cancelled"], ["PARTIAL_CANCELLED", "partial_cancelled"], ["VIRTUAL_ACCOUNT_ISSUED", "pending"]]) {
  answer = () => ({ body: poPay({ status: s }) });
  ok((await portone.fetchPayment(penv, { pid: "x" })).payment.status === want, s + " -> " + want);
}
// Standard Webhooks
const praw = JSON.stringify({ type: "Transaction.Paid", timestamp: new Date().toISOString(), data: { storeId: "store-made-up", paymentId: "SB-AAAA-CCCC", transactionId: "t" } });
const ts = String(Math.floor(Date.now() / 1000));
const sig = await swSign(penv.PORTONE_WEBHOOK_SECRET, "msg_1", ts, praw);
const keyBytes = Buffer.from("made-up-portone-webhook-secret");
ok(sig === "v1," + createHmac("sha256", keyBytes).update(`msg_1.${ts}.${praw}`).digest("base64"), "the signature as the spec describes it");
const ph = (s2, t = ts, id = "msg_1") => H({ "webhook-id": id, "webhook-timestamp": t, "webhook-signature": s2 });
ok((await swVerify(penv.PORTONE_WEBHOOK_SECRET, ph(sig), praw)).ok, "good");
ok((await swVerify(penv.PORTONE_WEBHOOK_SECRET, ph("v1,AAAA " + sig), praw)).ok, "one of several");
ok(!(await swVerify(penv.PORTONE_WEBHOOK_SECRET, ph(sig, ts, "msg_2"), praw)).ok, "another message id");
ok(!(await swVerify(penv.PORTONE_WEBHOOK_SECRET, ph(sig), praw.replace("Paid", "Failed"))).ok, "body changed");
ok((await swVerify(penv.PORTONE_WEBHOOK_SECRET, ph(sig, String(Number(ts) - 600)), praw)).reason === "time", "stale");
ok(portone.mapWebhook(JSON.parse(praw)).pid === "SB-AAAA-CCCC" && portone.mapWebhook({ type: "Unknown.Thing" }).type === "ignore", "event mapping (unknown types ignored)");

// ------------------------------------------------------------ through the worker, live mode
const kv = new Map(), md = new Map();
kv.set("config:support", JSON.stringify({ seller: { name: "Test Seller", rep: "Test Rep", address: "Test Address 1", bizNo: "123-45-67891", mailOrderNo: "2026-Test-0000", email: "s@example.com", phone: "02-0000-0000" } }));
const { privateKey } = generateKeyPairSync("ec", { namedCurve: "P-256" });
const env = {
  LICENSES: {
    get: async k => kv.get(k) ?? null, getWithMetadata: async k => ({ value: kv.get(k) ?? null, metadata: md.get(k) ?? null }),
    put: async (k, v, o) => { kv.set(k, v); md.set(k, o?.metadata ?? null); }, delete: async k => { kv.delete(k); md.delete(k); },
    list: async ({ prefix }) => ({ keys: [...kv.keys()].filter(k => k.startsWith(prefix)).map(name => ({ name, metadata: md.get(name) })), list_complete: true }),
  },
  STATS: fakeStats().binding, LICENSE_PRIVATE_KEY: privateKey.export({ type: "pkcs8", format: "pem" }), ADMIN_TOKEN: "made-up-admin-token-0123456789",
  PUBLIC_URL: "https://lic.example", SALES_MODE: "live", ...tenv,
};
let ip = 0;
const call = (path, init = {}) => worker.fetch(new Request("https://lic.example" + path, { ...init, headers: { "CF-Connecting-IP": "10.6.0." + (++ip & 255), ...(init.headers || {}) } }), env, { waitUntil() {} });
const post = async (path, b) => { const x = await call(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(b) }); return { http: x.status, ...(await x.json()) }; };
const lics = () => [...kv.keys()].filter(k => k.startsWith("lic:")).length;
const payload = key => JSON.parse(Buffer.from(key.split(".")[0], "base64url"));

let st = await (await call("/pay/status")).json();
ok(st.mode === "live" && st.providers.map(p => p.id).join() === "toss", "live: Toss offered when configured");
// one-time payment through Toss
let c = await post("/pay/checkout", { plan: "yearly", kind: "once" });
let pg = await call("/pay/page/" + c.code);
const html = await pg.text();
ok(pg.headers.get("content-security-policy").includes("https://js.tosspayments.com/v2/standard") && html.includes('"value": 19900'.replace('"value": ', "value: ")) && html.includes(c.code), "the page loads Toss's SDK with the server's amount");
ok(!/card(number|no)/i.test(html), "the page has no card fields");
calls.length = 0;
let back = await call(`/pay/return/toss?order=${c.code}&paymentKey=pk_9&orderId=${c.code}&amount=100`);
ok(back.status === 400 && calls.length === 0 && lics() === 0, "a changed amount in the redirect: no confirm call, no key");
answer = x => x.url.endsWith("/v1/payments/confirm") ? { body: tossPay({ paymentKey: "pk_9", orderId: c.code }) } : { status: 404, body: {} };
back = await call(`/pay/return/toss?order=${c.code}&paymentKey=pk_9&orderId=${c.code}&amount=19900`);
ok(back.status === 302 && calls.length === 1 && calls[0].body.amount === 19900 && lics() === 1, "confirmed with the order's amount, one key");
const kt = (await post("/claim", { session: c.code })).key;
ok(payload(kt).test === true, "Toss test keys (test_sk_) give test keys");
// a refund made in Toss's console arrives by webhook: the key is blocked
answer = x => x.url.includes("/v1/payments/pk_9") || x.url.includes("/v1/payments/orders/") ? { body: tossPay({ paymentKey: "pk_9", orderId: c.code, status: "CANCELED", balanceAmount: 0 }) } : { status: 404, body: {} };
const wraw = JSON.stringify({ eventType: "PAYMENT_STATUS_CHANGED", createdAt: "2026-12-10T10:00:00.000000", data: { paymentKey: "pk_9", orderId: c.code, status: "CANCELED" } });
const wt = new Date().toISOString();
let w = await call("/pay/webhook/toss", { method: "POST", body: wraw, headers: { "tosspayments-webhook-signature": await _tossSign(tenv.TOSS_WEBHOOK_SECRET, wraw, wt), "tosspayments-webhook-transmission-time": wt } });
ok(w.status === 200 && kv.has("revoked:" + (await (async () => { const { createHash } = await import("node:crypto"); return createHash("sha256").update(kt).digest("hex").slice(0, 16); })())), "Toss refund webhook blocks the key");
w = await call("/pay/webhook/toss", { method: "POST", body: wraw, headers: { "tosspayments-webhook-signature": "v1:" + Buffer.alloc(32).toString("base64"), "tosspayments-webhook-transmission-time": wt } });
ok(w.status === 401, "a forged Toss webhook");
// a subscription through Toss: card registration -> billing key -> first charge at once
c = await post("/pay/checkout", { plan: "ultra_monthly", kind: "sub" });
const cust = JSON.parse(JSON.stringify(md.get("ord:" + c.code))).customerKey;
ok(/^C[0-9a-f]{24}$/.test(cust), "an unguessable customer key per order");
back = await call(`/pay/return/toss?order=${c.code}&authKey=ak_1&customerKey=someone-else`);
ok(back.status === 400, "a redirect with another customer key is refused");
calls.length = 0;
answer = x => x.url.endsWith("/authorizations/issue") ? { body: { billingKey: "bk_9" } }
           : x.url.includes("/v1/billing/bk_9") ? { body: tossPay({ paymentKey: "pk_s", orderId: c.code, totalAmount: 8900, balanceAmount: 8900 }) } : { status: 404, body: {} };
back = await call(`/pay/return/toss?order=${c.code}&authKey=ak_1&customerKey=${cust}`);
ok(back.status === 302 && calls.length === 2 && calls[1].body.amount === 8900 && calls[1].body.orderId === c.code, "billing key issued, first period charged at the server's price");
const ks = (await post("/claim", { session: c.code })).key;
const sub = payload(ks).sub;
ok(/^9\d{18}$/.test(sub) && kv.get("sub:" + sub) === ks, "a Toss subscription");
calls.length = 0;
ok((await post("/pay/cancel", { key: ks })).ok && calls.some(x => x.method === "DELETE" && x.url.endsWith("/v1/billing/bk_9")), "a cancel deletes the billing key at Toss");

// PortOne as the chosen company, a fetched amount that differs from the order: no key, cancelled at PortOne
Object.assign(env, penv, { PAY_PROVIDER: "portone" });
st = await (await call("/pay/status")).json();
ok(st.providers.map(p => p.id).join() === "portone", "PAY_PROVIDER picks one company");
c = await post("/pay/checkout", { plan: "ultra_yearly", kind: "once" });
ok((await (await call("/pay/page/" + c.code)).text()).includes("totalAmount: 59900"), "PortOne page with the server's amount");
const before = lics();
calls.length = 0;
answer = x => x.method === "GET" ? { body: poPay({ id: c.code, amount: { total: 100, paid: 100, cancelled: 0 } }) } : { body: {} };
back = await call(`/pay/return/portone?order=${c.code}&paymentId=${c.code}`);
ok(back.status === 400 && lics() === before && calls.some(x => x.url.endsWith("/payments/" + c.code + "/cancel")), "PortOne: paid 100 instead of 59,900 -> no key, cancelled");
c = await post("/pay/checkout", { plan: "ultra_yearly", kind: "once" });
answer = x => x.method === "GET" ? { body: poPay({ id: c.code }) } : { body: {} };
back = await call(`/pay/return/portone?order=${c.code}&paymentId=${c.code}`);
ok(back.status === 302 && lics() === before + 1, "PortOne: the right amount -> a key");
const pwRaw = JSON.stringify({ type: "Transaction.Paid", timestamp: new Date().toISOString(), data: { storeId: "store-made-up", paymentId: c.code } });
const pts = String(Math.floor(Date.now() / 1000));
w = await call("/pay/webhook/portone", { method: "POST", body: pwRaw, headers: { "webhook-id": "m1", "webhook-timestamp": pts, "webhook-signature": await swSign(penv.PORTONE_WEBHOOK_SECRET, "m1", pts, pwRaw) } });
ok(w.status === 200 && lics() === before + 1, "PortOne webhook for an applied payment: nothing new");
w = await call("/pay/webhook/portone", { method: "POST", body: pwRaw, headers: { "webhook-id": "m1", "webhook-timestamp": pts, "webhook-signature": await swSign("whsec_" + Buffer.from("another-secret-1234567").toString("base64"), "m1", pts, pwRaw) } });
ok(w.status === 401, "PortOne webhook signed with another secret");

// the seller's details missing in live mode: nothing sold
kv.delete("config:support");
ok((await post("/pay/checkout", { plan: "yearly", kind: "once" })).http === 503, "live mode needs the seller's details");
console.log(`payment provider tests passed (${n} checks)`);
