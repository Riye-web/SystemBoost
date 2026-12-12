// The payment layer (src/pay/) with the mock provider: one-time purchase, subscription, renewal, failed renewals with
// retries and the end of the subscription, cancellation by the buyer and by the seller, refunds under the licence
// agreement's rules, history, and the abuse cases: forged or stale webhook signatures, a replayed webhook, a changed
// amount, a double click, two webhooks at once, a refund twice, a cancel after the end, mode gates.
// Fake KV, the real Stats class on node:sqlite (fake_stats.mjs), a throwaway signing key. Global fetch refuses:
// nothing leaves this machine.
//   node test_pay.mjs
import assert from "node:assert/strict";
import { createHash, generateKeyPairSync } from "node:crypto";
import worker from "./src/index.js";
import { fakeStats } from "./fake_stats.mjs";
import { _forgetIpLimits } from "./src/iplimit.js";
import { mockFailNext, mockPay, mockWebhook } from "./src/pay/providers/mock.js";
import { PRICE_WON } from "./src/pay/prices.js";

globalThis.fetch = async url => assert.fail("no network in this test: " + url);
const kv = new Map(), md = new Map();
const st = fakeStats();
const { privateKey } = generateKeyPairSync("ec", { namedCurve: "P-256" });
const TOKEN = "made-up-admin-token-0123456789";
const env = {
  LICENSES: {
    get: async k => kv.get(k) ?? null,
    getWithMetadata: async k => ({ value: kv.get(k) ?? null, metadata: md.get(k) ?? null }),
    put: async (k, v, o) => {
      if (o?.metadata && Buffer.byteLength(JSON.stringify(o.metadata)) > 1024) throw new Error("KV metadata over 1024 bytes: " + k);
      kv.set(k, v); md.set(k, o?.metadata ?? null);
    },
    delete: async k => { kv.delete(k); md.delete(k); },
    list: async ({ prefix, limit = 1000 }) => ({ keys: [...kv.keys()].filter(k => k.startsWith(prefix)).sort().slice(0, limit).map(name => ({ name, metadata: md.get(name) })), list_complete: true }),
  },
  STATS: st.binding,
  LICENSE_PRIVATE_KEY: privateKey.export({ type: "pkcs8", format: "pem" }),
  ADMIN_TOKEN: TOKEN,
  PUBLIC_URL: "https://lic.example",
  SALES_MODE: "test",
  PAY_MOCK: "1",
};
let ipN = 0;
const call = (path, init = {}, ip) => worker.fetch(new Request("https://lic.example" + path,
  { ...init, headers: { "CF-Connecting-IP": ip || "10.7." + (++ipN & 255) + "." + ((ipN >> 8) & 255), ...(init.headers || {}) } }), env, { waitUntil() {} });
const j = async (path, init, ip) => { const r = await call(path, init, ip); return { http: r.status, ...(await r.json()) }; };
const post = (path, b, ip) => j(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(b) }, ip);
const adm = (path, b) => j("/admin/api" + path, { method: b ? "POST" : "GET", headers: { Authorization: "Bearer " + TOKEN, "Content-Type": "application/json" }, body: b ? JSON.stringify(b) : undefined });
const kid = key => createHash("sha256").update(key.trim()).digest("hex").slice(0, 16);
const payload = key => JSON.parse(Buffer.from(key.split(".")[0], "base64url"));
const lics = () => [...kv.keys()].filter(k => k.startsWith("lic:")).length;
const rec = k => JSON.parse(kv.get(k) || "null");
const setRec = (k, f) => { const r = rec(k); f(r); kv.set(k, JSON.stringify(r)); md.set(k, { ...(md.get(k) || {}), st: r.status, nx: r.next || "", pe: r.periodEnd || "" }); };
const cron = async at => { const w = []; await worker.scheduled({ scheduledTime: at }, env, { waitUntil: p => w.push(p) }); await Promise.allSettled(w); };
const sendHook = async (body, opts, tamper) => {
  const h = await mockWebhook(env, body, opts);
  if (tamper) tamper(h);
  const r = await call("/pay/webhook/mock", { method: "POST", headers: h.headers, body: h.raw });
  return { http: r.status, ...(await r.json()) };
};
// a whole purchase in the browser: checkout page -> the mock company's button -> the redirect back -> /thanks
async function buy(plan, kind, extra = {}) {
  const c = await post("/pay/checkout", { plan, kind, ...extra });
  assert.equal(c.http, 200, JSON.stringify(c));
  const pg = await call("/pay/page/" + c.code);
  assert.equal(pg.status, 200);
  const act = await post("/pay/mock/act", { code: c.code, outcome: "pay" });
  const back = await call(new URL(act.url).pathname + new URL(act.url).search);
  return { ...c, back, claim: await post("/claim", { session: c.code }) };
}
let n = 0;
const ok = (cond, what) => { assert.ok(cond, what); n++; };

// ------------------------------------------------------------ status and gates
let s = await j("/pay/status");
ok(s.mode === "test" && s.providers.length === 1 && s.providers[0].id === "mock", "test mode offers the mock only");
ok(s.plans.yearly.once === 19900 && s.plans.monthly.once === null && s.plans.ultra_monthly.sub === 8900 && s.plans.biz_yearly.sub === 89900, "the price table");
delete env.PAY_MOCK;
ok((await j("/pay/status")).providers.length === 0, "PAY_MOCK unset: nothing offered in test mode");
ok((await post("/pay/checkout", { plan: "yearly", kind: "once" })).http === 503, "checkout closed without PAY_MOCK");
env.PAY_MOCK = "1";
env.SALES_MODE = "off";
ok((await post("/pay/checkout", { plan: "yearly", kind: "once" })).http === 503, "checkout closed in off mode");
ok((await post("/pay/mock/act", { code: "SB-AAAA-AAAA", outcome: "pay" })).http === 404, "the mock company is not there in off mode");
ok((await call("/pay/webhook/mock", { method: "POST", body: "{}" })).status === 404, "no mock webhook in off mode");
env.SALES_MODE = "live";
ok((await post("/pay/checkout", { plan: "yearly", kind: "once" })).http === 503, "live mode with no company configured (and no seller details)");
ok((await call("/pay/webhook/toss", { method: "POST", body: "{}" })).status === 404, "an unconfigured company's webhook is not there");
env.SALES_MODE = "test";

// ------------------------------------------------------------ amount and plan from the server
let c = await post("/pay/checkout", { plan: "yearly", kind: "once", amount: 1, price: 1 });
ok(c.amount === 19900, "the amount comes from the price table, not the request");
ok((await post("/pay/checkout", { plan: "monthly", kind: "once" })).http === 400, "a monthly plan is not sold as a one-time payment");
ok((await post("/pay/checkout", { plan: "yearly_x5", kind: "sub" })).http === 400, "bundles are not sold here");
ok((await post("/pay/checkout", { plan: "__proto__", kind: "sub" })).http === 400, "not a plan");
ok((await post("/pay/checkout", { plan: "yearly", kind: "forever" })).http === 400, "not a kind");

// ------------------------------------------------------------ one-time purchase (yearly key)
const L0 = lics();
let b1 = await buy("yearly", "once");
ok(b1.back.status === 302 && b1.back.headers.get("location") === "https://lic.example/thanks?session=" + b1.code, "back to /thanks");
ok(b1.claim.status === "ready", "the app's /claim gets the key");
const k1 = b1.claim.key;
ok(payload(k1).plan === "premium" && payload(k1).test === true && !payload(k1).sub, "a test key of the plan bought, no subscription");
ok(lics() === L0 + 1, "one key");
let o1 = (await adm("/orders?status=all")).orders.find(o => o.code === b1.code);
ok(o1.status === "approved" && o1.method === "pg" && o1.provider === "mock" && o1.amount === 19900, "the order is approved");
let p1 = (await adm("/pay/payment?id=" + b1.code)).payment;
ok(p1.status === "paid" && p1.keyId === kid(k1) && p1.receipt.startsWith("https://"), "the payment record with a receipt address");
// the redirect again (reload): the same key, nothing new
ok((await call("/pay/return/mock?order=" + b1.code + "&pid=" + b1.code + "&ppid=mock_" + b1.code)).status === 302 && lics() === L0 + 1, "a reload of the redirect issues nothing");
// "I paid" and a manual approval do nothing to a company order
ok((await post("/order/paid", { code: b1.code, payer: "x" })).status === "approved", "'I paid' on a card order changes nothing");
const c2 = await post("/pay/checkout", { plan: "yearly", kind: "once" });
ok((await adm("/orders/approve", { code: c2.code })).http === 409, "the seller cannot approve an unpaid company order by hand");

// ------------------------------------------------------------ webhooks: signature, replay, stale
const evPaid = code => ({ type: "Transaction.Paid", timestamp: new Date().toISOString(), data: { paymentId: code, storeId: "mock", transactionId: "t" + code } });
let w = await sendHook(evPaid(b1.code));
ok(w.http === 200 && lics() === L0 + 1, "the webhook of a payment already applied issues nothing");
ok((await sendHook(evPaid(b1.code))).ignored === "repeat", "the same webhook again is a replay");
ok((await sendHook(evPaid(b1.code), { id: "msg_forged" }, h => { h.headers["webhook-signature"] = "v1," + Buffer.alloc(32).toString("base64"); })).http === 401, "forged signature");
ok((await sendHook(evPaid(b1.code), { id: "msg_body" }, h => { h.raw = h.raw.replace("Transaction.Paid", "Transaction.Cancelled"); })).http === 401, "body changed after signing");
ok((await sendHook(evPaid(b1.code), { id: "msg_nosig" }, h => { delete h.headers["webhook-signature"]; })).http === 401, "no signature");
ok((await sendHook(evPaid(b1.code), { id: "msg_old", ts: String(Math.floor(Date.now() / 1000) - 3600) })).http === 401, "a signature an hour old (replay after the window)");
ok((await sendHook(evPaid(b1.code), { id: "msg_v2" }, h => { h.headers["webhook-signature"] = h.headers["webhook-signature"].replace("v1,", "v2,"); })).http === 401, "unknown signature version");

// ------------------------------------------------------------ amount tampering (a changed request in the browser)
let ct = await post("/pay/checkout", { plan: "ultra_yearly", kind: "once" });
await mockPay(env, { pid: ct.code, amount: 100, outcome: "pay", kind: "once" });   // paid 100 won instead of 59,900
const L1 = lics();
let r = await call(`/pay/return/mock?order=${ct.code}&pid=${ct.code}&ppid=mock_${ct.code}`);
ok(r.status === 400 && lics() === L1, "a payment of another amount gives no key");
ok((await post("/claim", { session: ct.code })).status !== "ready", "nothing to claim");
ok((await adm("/pay/payment?id=" + ct.code)).payment.status === "mismatch", "recorded as a mismatch");
ok(rec("pay:mock:" + ct.code).status === "cancelled", "and cancelled at the company");
ok((await sendHook(evPaid(ct.code))).http === 200 && lics() === L1, "its webhook issues nothing either");

// ------------------------------------------------------------ double click: one order per idempotency key
const idem = "click-" + "a".repeat(20);
const d1 = await post("/pay/checkout", { plan: "yearly", kind: "once", idem });
const d2 = await post("/pay/checkout", { plan: "yearly", kind: "once", idem });
ok(d1.code && d1.code === d2.code, "the same idempotency key gives the same order");
const both = await Promise.all([1, 2].map(() => post("/pay/checkout", { plan: "yearly", kind: "once", idem: "click-" + "b".repeat(20) })));
ok(new Set(both.filter(x => x.code).map(x => x.code)).size === 1 && both.every(x => x.code || (x.http === 409 && x.error === "busy")), "two clicks at once: one order");
ok((await post("/pay/checkout", { plan: "yearly", kind: "once", idem: "short" })).http === 400, "a malformed idempotency key");

// ------------------------------------------------------------ race: the redirect and two webhooks at the same moment
const cr = await post("/pay/checkout", { plan: "biz_yearly", kind: "once" });
await mockPay(env, { pid: cr.code, amount: PRICE_WON.biz_yearly, outcome: "pay", kind: "once" });
const L2 = lics();
await Promise.all([
  call(`/pay/return/mock?order=${cr.code}&pid=${cr.code}&ppid=mock_${cr.code}`),
  sendHook(evPaid(cr.code), { id: "race-1" }), sendHook(evPaid(cr.code), { id: "race-2" }), sendHook(evPaid(cr.code), { id: "race-1" }),
]);
await sendHook(evPaid(cr.code), { id: "race-3" });   // a webhook after a "busy" answer: the company sends it again
ok(lics() === L2 + 1, "one key for one payment, whatever arrives at once");
ok((await post("/claim", { session: cr.code })).status === "ready", "and it is claimable");

// ------------------------------------------------------------ subscription: start, status, one per key
const L3 = lics();
const sb = await buy("ultra_monthly", "sub");
ok(sb.claim.status === "ready" && lics() === L3 + 1, "a subscription's first key");
const ks1 = sb.claim.key, subId = payload(ks1).sub;
ok(/^9\d{18}$/.test(subId) && payload(ks1).plan === "ultra", "the key names the subscription (19 digits from 9) and the tier");
ok(kv.get("sub:" + subId) === ks1 && kv.get("subplan:" + subId) === "ultra_monthly", "/renew and the price notice find it");
let v = await post("/pay/subscription", { key: ks1 });
ok(v.subscription.status === "active" && v.subscription.next.amount === 8900 && v.subscription.next.date === v.subscription.periodEnd, "status: next charge date and amount");
ok(Date.parse(v.subscription.next.noticeFrom) === Date.parse(v.subscription.next.date) - 7 * 864e5, "pre-renewal notice data: 7 days before (monthly)");
ok(v.manage === "https://lic.example/pay/manage" && v.history.startsWith(v.manage), "links to the self-service page");
ok((await post("/pay/checkout", { plan: "ultra_monthly", kind: "sub", key: ks1 })).http === 409, "one running subscription per key");
ok((await post("/pay/subscription", { key: ks1.slice(0, -2) + (ks1.endsWith("A") ? "BB" : "AA") })).http === 403, "a changed key shows nothing");
ok((await post("/subscription/change", { key: ks1, plan: "biz_monthly" })).error === "change unsupported", "plan change in place is not offered for these");
let up = (await adm("/pay/upcoming?days=40")).upcoming;
ok(up.some(x => x.id === subId && x.amount === 8900), "the dashboard's upcoming renewals (notice data)");
ok(!JSON.stringify(await adm("/pay/sub?id=" + subId)).includes("mock_bk_"), "the billing key is never shown");

// ------------------------------------------------------------ renewal
const next1 = Date.parse(v.subscription.next.date);
await cron(next1 - 3600e3);
ok(kv.get("sub:" + subId) === ks1, "nothing charged before the date");
await cron(next1 + 60e3);
const ks2 = kv.get("sub:" + subId);
ok(ks2 && ks2 !== ks1 && payload(ks2).sub === subId, "renewed: a new key");
ok((await post("/renew", { sub: subId, key: ks1 })).key === ks2, "the app's /renew hands it over (as 0.8.x apps do)");
let srec = rec("pay:s:" + subId);
ok(srec.cycle === 2 && srec.periodStart === new Date(next1).toISOString().replace(/\.\d+Z$/, "Z"), "the new period starts where the old one ended");
await cron(next1 + 120e3);
ok(kv.get("sub:" + subId) === ks2 && rec("pay:s:" + subId).cycle === 2, "the cron again: no second charge");

// ------------------------------------------------------------ failed renewals: retry, grace, recovery
const next2 = Date.parse(srec.next);
await mockFailNext(env, 2);
await cron(next2 + 60e3);
srec = rec("pay:s:" + subId);
ok(srec.status === "past_due" && srec.fails === 1 && Date.parse(srec.next) === next2 + 864e5, "first failure: tried again a day later");
ok(kv.get("sub:" + subId) === ks2, "the current key stays the subscription's while it is tried again (it carries its grace days)");
v = await post("/pay/subscription", { key: ks2 });
ok(v.subscription.status === "past_due" && v.subscription.retry.fails === 1, "the holder sees the failure and the retry");
await cron(next2 + 864e5 + 60e3);
srec = rec("pay:s:" + subId);
ok(srec.fails === 2 && Date.parse(srec.next) === next2 + 2 * 864e5, "second failure: two days after the period end");
await cron(next2 + 2 * 864e5 + 60e3);
srec = rec("pay:s:" + subId);
const ks3 = kv.get("sub:" + subId);
ok(srec.status === "active" && srec.fails === 0 && srec.cycle === 3 && ks3 !== ks2, "third try paid: active again with a new key");
ok(Date.parse(srec.periodStart) === next2, "no days lost or gained: the period counts from the old end");
const hist = await post("/pay/history", { key: ks1 });
ok(hist.items.length === 5 && hist.items.filter(i => i.status === "failed").length === 2 && hist.items.filter(i => i.status === "paid").length === 3, "history: 3 paid, 2 failed");
ok(hist.items.every(i => !("billingKey" in i) && !("keyId" in i)), "history shows no billing key or key ids");

// ------------------------------------------------------------ failed until the end
const next3 = Date.parse(srec.next);
await mockFailNext(env, 3);
for (const d of [0, 1, 2]) await cron(next3 + d * 864e5 + 60e3);
srec = rec("pay:s:" + subId);
ok(srec.status === "expired" && !kv.has("sub:" + subId), "three failures: the subscription ends");
ok((await post("/renew", { sub: subId, key: ks3 })).status === "inactive", "/renew gives nothing more");
await cron(next3 + 30 * 864e5);
ok(rec("pay:s:" + subId).status === "expired", "no charge after the end");
ok((await post("/pay/cancel", { key: ks3 })).error === "ended", "cancel after the end: 409 ended");
ok((await post("/pay/subscription", { key: ks3 })).subscription.status === "ended", "status: ended");

// ------------------------------------------------------------ cancellation by the buyer
const sc = await buy("monthly", "sub");
const kc = sc.claim.key, subC = payload(kc).sub, endC = rec("pay:s:" + subC).periodEnd;
let x = await post("/pay/cancel", { key: kc });
ok(x.ok && x.cancelAt === endC, "cancelled: runs to the end of the paid period");
ok(rec("pay:mock:bk:mock_bk_" + sc.code).on === false, "the card's billing key is deleted at the company");
ok((await post("/pay/cancel", { key: kc })).already === true, "cancel again: already");
v = await post("/pay/subscription", { key: kc });
ok(v.subscription.status === "cancelled" && v.subscription.next === null && !v.subscription.canCancel, "status: cancelled, no next charge");
await cron(Date.parse(endC) + 60e3);
ok(rec("pay:s:" + subC).cycle === 1, "no charge after a cancel");
ok((await post("/pay/checkout", { plan: "monthly", kind: "sub", key: kc })).http === 200, "a new subscription may start after a cancel");
ok((await post("/pay/cancel", { key: "not a key" })).http === 403, "a cancel needs a key of this server");

// ------------------------------------------------------------ cancellation by the seller, and by the company (card removed)
const sa = await buy("biz_monthly", "sub");
const subA = payload(sa.claim.key).sub;
x = await adm("/pay/cancel", { sub: subA, why: "test" });
ok(x.ok && rec("pay:s:" + subA).status === "cancelled" && rec("pay:s:" + subA).cancelledBy === "admin", "the seller cancels");
const sd = await buy("monthly", "sub");
const subD = payload(sd.claim.key).sub;
ok((await sendHook({ type: "BillingKey.Deleted", data: { billingKey: "mock_bk_" + sd.code, storeId: "mock" } })).http === 200 && rec("pay:s:" + subD).status === "cancelled",
   "the company's 'billing key deleted' cancels it");

// ------------------------------------------------------------ refunds
// one-time payment, 청약철회 (제9조 제1항): the whole amount, the key blocked, the order refunded
x = await adm("/pay/refund", { payment: b1.code, rule: "withdrawal" })
ok(x.ok && x.refunded === 19900 && x.left === 0, "withdrawal refunds the whole amount");
ok(kv.has("revoked:" + kid(k1)) && !kv.has("session:" + b1.code), "the key is blocked and no longer claimable");
ok((await adm("/orders?status=all")).orders.find(o => o.code === b1.code).status === "refunded", "the order is refunded");
ok((await adm("/pay/refund", { payment: b1.code, rule: "withdrawal" })).http === 409, "refund twice: 409");
ok((await adm("/pay/refund", { payment: b1.code, rule: "midterm", amount: 1 })).http === 409, "nothing left to refund");
// past the withdrawal days
const lateKey = (await buy("yearly", "once")).code;
setRec("pay:p:" + lateKey, r => { r.paidAt = new Date(Date.now() - 8 * 864e5).toISOString(); });
ok((await adm("/pay/refund", { payment: lateKey, rule: "withdrawal" })).http === 409, "withdrawal after 7 days is refused");
ok((await adm("/pay/refund", { payment: lateKey, rule: "midterm" })).http === 400, "제9조의2: the seller must type the amount");
ok((await adm("/pay/refund", { payment: lateKey, rule: "midterm", amount: 19901 })).http === 400, "never more than was paid");
ok((await adm("/pay/refund", { payment: lateKey, rule: "made-up" })).http === 400, "a rule the agreement does not have");
x = await adm("/pay/refund", { payment: lateKey, rule: "midterm", amount: 15000, reason: "기간 중 해지" });
ok(x.ok && x.left === 4900 && x.state === "partial_cancelled", "a partial refund (amount typed by the seller)");
ok(rec("pay:mock:" + lateKey).cancelled === 15000, "the company got the partial amount");
// a subscription payment refunded: every key of it blocked, the subscription ended
const sr = await buy("yearly", "sub");
const kr = sr.claim.key, subR = payload(kr).sub;
// two refunds at the same moment: one goes through
const race = await Promise.all([adm("/pay/refund", { payment: sr.code, rule: "withdrawal" }), adm("/pay/refund", { payment: sr.code, rule: "withdrawal" })]);
ok(race.filter(y => y.ok).length === 1 && race.filter(y => y.http === 409).length === 1, "two refunds at once: one");
ok(rec("pay:mock:" + sr.code).cancelled === 19900, "the company refunded once");
ok(kv.has("revoked:" + kid(kr)) && rec("pay:s:" + subR).status === "refunded" && !kv.has("sub:" + subR), "the subscription's key blocked, the subscription ended");
ok((await post("/pay/cancel", { key: kr })).http === 403, "a blocked key cancels nothing");
await cron(Date.parse(rec("pay:s:" + subR).periodEnd) + 60e3);
ok(rec("pay:s:" + subR).cycle === 1, "no renewal after a refund");
// a refund made in the company's console arrives by webhook
const bw = await buy("yearly", "once");
const mk = rec("pay:mock:" + bw.code); mk.cancelled = mk.amount; mk.status = "cancelled"; kv.set("pay:mock:" + bw.code, JSON.stringify(mk));
await sendHook({ type: "Transaction.Cancelled", data: { paymentId: bw.code, storeId: "mock" } });
ok(kv.has("revoked:" + kid(bw.claim.key)) && (await adm("/pay/payment?id=" + bw.code)).payment.refunded === 19900, "a refund at the company blocks the key");

// ------------------------------------------------------------ history: only what the key proves
const other = await post("/pay/history", { key: bw.claim.key });
ok(other.items.length === 1 && other.items[0].id === bw.code, "one key, its own payment only");
ok((await post("/pay/history", {})).http === 400 && (await post("/pay/history", { key: "x.y" })).http === 403, "no key, no history");
const manualKey = (await adm("/issue", { plan: "yearly", note: "gift" })).key;
ok((await post("/pay/history", { key: manualKey })).items.length === 0 && (await post("/pay/subscription", { key: manualKey })).subscription === null, "a hand-issued key: no subscription, no payments");

// ------------------------------------------------------------ price change consent (existing notice, new subscriptions)
const sp = await buy("monthly", "sub");
const kp = sp.claim.key, subP = payload(kp).sub;
const eff = new Date(Date.now() + 9 * 36e5 + 31 * 864e5).toISOString().slice(0, 10);
const notice = await adm("/price", { plan: "monthly", oldPrice: 2900, newPrice: 3300, effective: eff, variant: "" });
ok(notice.notice?.id, "a price notice without a Lemon Squeezy product (payment-layer subscriptions only)");
ok((await post("/sub/price", { key: kp })).notice.newPrice === 3300, "the holder sees the notice");
ok((await post("/sub/price/choose", { key: kp, id: notice.notice.id, choice: "agree" })).ok, "and agrees");
const realNow = Date.now;
Date.now = () => realNow() + 32 * 864e5;
try {
  x = await adm("/price/move", { id: notice.notice.id, sub: subP });
  ok(x.ok && rec("pay:s:" + subP).amount === 3300, "moved: the next charges use the new price");
} finally { Date.now = realNow; }
const sq = await buy("monthly", "sub");
ok((await post("/sub/price/choose", { key: sq.claim.key, id: notice.notice.id, choice: "cancel" })).cancelled === true &&
   rec("pay:s:" + payload(sq.claim.key).sub).status === "cancelled", "answering 'cancel' to a price notice cancels it here too");
ok(rec("pay:s:" + payload(sq.claim.key).sub).amount === 2900, "no answer or a cancel: the old price, never the new one");

// ------------------------------------------------------------ admin API needs the password; public pages carry no key
ok((await j("/admin/api/pay/config")).http === 401, "the admin API needs the password");
const cfg = await adm("/pay/config");
ok(cfg.providers.toss.configured === false && cfg.providers.portone.configured === false && cfg.mock.on === true, "config: which companies are set up (no secrets)");
const mp = await call("/pay/manage");
ok(mp.status === 200 && /nonce-/.test(mp.headers.get("content-security-policy")) && !(await mp.text()).includes("?key="), "the self-service page: CSP, the key goes in a POST body");

_forgetIpLimits();
console.log(`payment layer tests passed (${n} checks)`);
