// How long each order and payment record stays (src/pay/util.js KEEP_PAID, KEEP_UNPAID), seen in the KV expiry that the
// server really writes, and that the privacy policy, the notice on the policy of now and the agreement say the same.
// Fake KV, the Stats object on node:sqlite, the mock payment company. Global fetch refuses.
//   node test_retention.mjs
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { generateKeyPairSync } from "node:crypto";
import { SELLER_SET } from "./fake_seller.mjs";
import worker from "./src/index.js";
import { fakeStats } from "./fake_stats.mjs";
import { mockFailNext, mockPay } from "./src/pay/providers/mock.js";
import { _forgetIpLimits } from "./src/iplimit.js";

globalThis.fetch = async url => assert.fail("no network in this test: " + url);
const DAY = 86400, YEARS5 = 1827 * DAY, DAYS90 = 90 * DAY;
let n = 0, ip = 0, lists = 0;
const eq = (a, b, what) => { assert.deepEqual(a, b, what); n++; };
const ok = (c, what) => { assert.ok(c, what); n++; };
const kv = new Map(), md = new Map(), ttl = new Map();   // ttl: seconds given at the last write (undefined: none)
kv.set("config:support", SELLER_SET);   // without the seller's details nothing is for sale
const env = {
  LICENSES: {
    get: async k => kv.get(k) ?? null, getWithMetadata: async k => ({ value: kv.get(k) ?? null, metadata: md.get(k) ?? null }),
    put: async (k, v, o) => { kv.set(k, v); md.set(k, o?.metadata ?? null); ttl.set(k, o?.expirationTtl); },
    delete: async k => { kv.delete(k); md.delete(k); ttl.delete(k); },
    list: async ({ prefix, cursor, limit = 1000 }) => { lists++; const all = [...kv.keys()].filter(k => k.startsWith(prefix)).sort(), at = Number(cursor || 0);
      return { keys: all.slice(at, at + limit).map(name => ({ name, metadata: md.get(name) })), list_complete: at + limit >= all.length, cursor: String(at + limit) }; },
  },
  STATS: fakeStats().binding, LICENSE_PRIVATE_KEY: generateKeyPairSync("ec", { namedCurve: "P-256" }).privateKey.export({ type: "pkcs8", format: "pem" }),
  ADMIN_TOKEN: "made-up-admin-token-0123456789", PUBLIC_URL: "https://lic.example", SALES_MODE: "test", PAY_MOCK: "1",
};
const call = (path, init = {}) => worker.fetch(new Request("https://lic.example" + path, { ...init, headers: { "CF-Connecting-IP": "10.9.0." + (++ip & 255), ...(init.headers || {}) } }), env, { waitUntil() {} });
const j = async (path, b, auth) => { const r = await call(path, { method: b ? "POST" : "GET", headers: { "Content-Type": "application/json", ...(auth ? { Authorization: "Bearer " + env.ADMIN_TOKEN } : {}) }, body: b ? JSON.stringify(b) : undefined }); return { http: r.status, ...(await r.json()) }; };
const adm = (path, b) => j("/admin/api" + path, b, true);
const keep = k => { assert.ok(kv.has(k), "written: " + k); return ttl.get(k); };

// ------------------------------------------------------------ bank transfer orders
await adm("/pay-links", { monthly: "https://pay.example/m", yearly: "https://pay.example/y" });
const order = async () => (await j("/order?plan=yearly&method=manual", {})).code;
const a = await order(), b = await order();
eq([keep("ord:" + a), keep("ord:" + b)], [DAYS90, DAYS90], "a new order: 90 days");
await j("/order/paid", { code: a, payer: "김결제", msg: "메모" });
eq(keep("ord:" + a), DAYS90, "'I paid' is the buyer's word, not a confirmed payment: 90 days");
await adm("/orders/reject", { code: b });
eq(keep("ord:" + b), DAYS90, "rejected, no payment found: 90 days");
const before = Object.keys(md.get("ord:" + a)).sort();
ok((await adm("/orders/approve", { code: a })).key, "approved");
eq(keep("ord:" + a), YEARS5, "a confirmed payment: 5 years");
eq(Object.keys(md.get("ord:" + a)).filter(k => !before.includes(k)).sort(), ["approvedAt", "email", "keyId"], "the same fields as before this change, nothing more");
eq((await adm("/orders/delete", { code: a })).http, 409, "a paid order cannot be deleted from the dashboard");
ok(kv.has("ord:" + a), "and is still there");
ok((await adm("/orders/delete", { code: b })).ok && !kv.has("ord:" + b), "an unpaid one can");

// ------------------------------------------------------------ the payment layer: one-time payment, refund, wrong amount
async function buy(plan, kind) {
  const c = await j("/pay/checkout", { plan, kind });
  assert.equal(c.http, 200, JSON.stringify(c));
  eq(keep("ord:" + c.code), DAYS90, "a checkout that was not paid yet: 90 days");
  const u = new URL((await j("/pay/mock/act", { code: c.code, outcome: "pay" })).url);
  await call(u.pathname + u.search);
  return c.code;
}
const once = await buy("yearly", "once");
eq([keep("ord:" + once), keep("pay:p:" + once)], [YEARS5, YEARS5], "paid: the order and the payment, 5 years");
ok((await adm("/pay/refund", { payment: once, rule: "withdrawal" })).ok, "refunded");
eq([md.get("ord:" + once).status, keep("ord:" + once), keep("pay:p:" + once)], ["refunded", YEARS5, YEARS5], "a withdrawal: 5 years again from the refund");
eq((await adm("/orders/delete", { code: once })).http, 409, "a refunded order cannot be deleted either");
const wrong = await j("/pay/checkout", { plan: "yearly", kind: "once" });
await mockPay(env, { pid: wrong.code, amount: 100, outcome: "pay", kind: "once" });
await call(`/pay/return/mock?order=${wrong.code}&pid=${wrong.code}&ppid=mock_${wrong.code}`);
eq([md.get("ord:" + wrong.code).status, keep("ord:" + wrong.code), keep("pay:p:" + wrong.code)], ["rejected", YEARS5, YEARS5], "paid with a wrong amount and sent back (cancelled after payment): 5 years");
const open = await j("/pay/checkout", { plan: "yearly", kind: "once" });
await mockPay(env, { pid: open.code, amount: open.amount, outcome: "fail", kind: "once" });
await call(`/pay/return/mock?order=${open.code}&pid=${open.code}&ppid=mock_${open.code}`);
eq([keep("ord:" + open.code), keep("pay:p:" + open.code)], [DAYS90, DAYS90], "a declined payment: 90 days");

// ------------------------------------------------------------ subscriptions
const sc = await buy("monthly", "sub"), sid = JSON.parse(kv.get("pay:p:" + sc)).sub;
eq(keep("pay:s:" + sid), undefined, "a running subscription has no end");
ok([...kv.keys()].filter(k => k.startsWith("pay:bk:")).every(k => ttl.get(k) === YEARS5), "the link from the (hashed) card registration: 5 years");
const s = JSON.parse(kv.get("pay:s:" + sid)), real = Date.now;
await mockFailNext(env, 1);
Date.now = () => Date.parse(s.next) + 60e3;
try { await adm("/pay/renew", { sub: sid }); } finally { Date.now = real; }
const failed = [...kv.keys()].find(k => k.startsWith("pay:p:R"));
eq([JSON.parse(kv.get(failed)).status, keep(failed), JSON.parse(kv.get("pay:s:" + sid)).status, keep("pay:s:" + sid)], ["failed", DAYS90, "past_due", undefined], "a failed renewal: 90 days; the subscription goes on");
ok((await adm("/pay/cancel", { sub: sid })).ok, "cancelled");
eq(keep("pay:s:" + sid), YEARS5, "a cancelled subscription: 5 years");
await mockFailNext(env, 1);
const pend = await j("/pay/checkout", { plan: "monthly", kind: "sub" }), pu = new URL((await j("/pay/mock/act", { code: pend.code, outcome: "pay" })).url);
await call(pu.pathname + pu.search);
const ps = [...kv.keys()].find(k => k.startsWith("pay:s:") && JSON.parse(kv.get(k)).order === pend.code);
eq([JSON.parse(kv.get(ps)).status, keep(ps)], ["pending", DAYS90], "a card registered, the first payment declined: 90 days");

// ------------------------------------------------------------ years of paid orders must not hide today's deposits
for (let i = 0; i < 1500; i++) { const k = "ord:SB-AAAA-" + String(i).padStart(4, "0"); kv.set(k, ""); md.set(k, { status: "approved", plan: "yearly", at: "2026-01-01T00:00:00Z" }); }
_forgetIpLimits();
const late = "ord:SB-ZZZZ-ZZZZ"; kv.set(late, ""); md.set(late, { status: "paid", plan: "yearly", at: new Date().toISOString(), paidAt: new Date().toISOString() });
lists = 0;
const sum = await adm("/summary");
ok(sum.deposits.some(d => d.code === "SB-ZZZZ-ZZZZ") && sum.counts.ordersPaid === 1 && !sum.counts.ordersMore, "an order past the first 1,000 is still on the to-do list");
ok(lists <= 6, "one more KV list for the second 1,000 (" + lists + ")");

// ------------------------------------------------------------ what we say
const text = async q => (await (await call("/privacy" + q)).text());
env.ACCOUNTS_V2_FROM = "2099-01-01T00:00:00+09:00";
const prev = await text(""), next = await text("?next=1");
env.ACCOUNTS_V2_FROM = "2020-01-01T00:00:00+09:00";
const now = await text("");
ok(prev.includes('id="order-keep"') && prev.includes("5년 동안 보관해요") && prev.includes("주문이 마지막으로 바뀐 날부터 90일"), "the policy in force until accounts v2: the notice above it");
for (const [p, what] of [[next, "the next policy"], [now, "the new policy"]]) {
  for (const w of ["<td>결제가 확인된 주문과 환불한 주문</td><td>주문이 마지막으로 바뀐 날(승인, 환불)부터 5년", "거절한 주문)</td><td>주문이 마지막으로 바뀐 날부터 90일</td>",
                   "결제한 것과 환불한 것은 마지막으로 바뀐 날부터 5년, 결제되지 않은 시도는 90일", "첫 결제가 되지 않은 것은 90일"]) ok(p.includes(w), what + " says: " + w);
  ok(!p.includes('id="order-keep"'), what + " needs no extra notice");
}
const eula = readFileSync(new URL("../../app/SystemBoost.App/Assets/eula.txt", import.meta.url), "utf8");
ok(/주문이 마지막으로 바뀐 날부터 5년 동안, 결제가 확인되지 않은 주문은 주문이 마지막으로 바뀐 날부터 90일 동안/.test(eula), "the agreement's Article 8 says the same");
console.log(`retention tests passed (${n} checks)`);
