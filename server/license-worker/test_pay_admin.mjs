// The dashboard's side of the payment layer: the payment and subscription lists, the masked buyer, refunds and cancels
// as the dashboard sends them, the password and the 2-step session on every route, a bound on KV list calls, and
// 운영 지표 (src/metrics.js) reading the records that src/pay/core.js really writes (live mode, a fake Toss API).
//   node test_pay_admin.mjs
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { generateKeyPairSync } from "node:crypto";
import { Script } from "node:vm";
import worker from "./src/index.js";
import { fakeStats } from "./fake_stats.mjs";
import { kvRollup } from "./src/metrics.js";
import { getPay, maskBuyer } from "./src/pay/core.js";

let n = 0;
const ok = (c, what) => { assert.ok(c, what); n++; };
const eq = (a, b, what) => { assert.deepEqual(a, b, what); n++; };
const kv = new Map(), md = new Map(), ops = { list: 0, get: 0 };
let endless = "";   // a prefix whose list never completes
kv.set("config:support", JSON.stringify({ seller: { name: "Test Seller", rep: "Test Rep", address: "Test Address 1", bizNo: "123-45-67891", mailOrderNo: "2026-Test-0000", email: "s@example.com", phone: "02-0000-0000" } }));
const TOKEN = "made-up-admin-token-0123456789";
const env = {
  LICENSES: {
    get: async k => { ops.get++; return kv.get(k) ?? null; }, getWithMetadata: async k => ({ value: kv.get(k) ?? null, metadata: md.get(k) ?? null }),
    put: async (k, v, o) => { if (o?.metadata) assert.ok(Buffer.byteLength(JSON.stringify(o.metadata)) <= 1024, "KV metadata limit"); kv.set(k, v); md.set(k, o?.metadata ?? null); },
    delete: async k => { kv.delete(k); md.delete(k); },
    list: async ({ prefix }) => { ops.list++; return { keys: [...kv.keys()].filter(k => k.startsWith(prefix)).map(name => ({ name, metadata: md.get(name) })), list_complete: prefix !== endless, cursor: "c" }; },
  },
  STATS: fakeStats().binding, LICENSE_PRIVATE_KEY: generateKeyPairSync("ec", { namedCurve: "P-256" }).privateKey.export({ type: "pkcs8", format: "pem" }),
  ADMIN_TOKEN: TOKEN, PUBLIC_URL: "https://lic.example", SALES_MODE: "live",
  TOSS_CLIENT_KEY: "client-made-up", TOSS_SECRET_KEY: "secret-made-up", TOSS_WEBHOOK_SECRET: "hook-made-up",   // not test_: counted as real sales
};
// ---- a Toss that approves what it is asked to, or declines
let decline = false;
const paid = new Map();
globalThis.fetch = async (url, init = {}) => {
  const u = String(url), b = init.body ? JSON.parse(init.body) : {}, out = (o, s = 200) => new Response(JSON.stringify(o), { status: s, headers: { "content-type": "application/json" } });
  assert.ok(u.startsWith("https://api.tosspayments.com/"), "only the fake payment company: " + u);
  const view = p => ({ paymentKey: p.key, orderId: p.id, status: p.left === 0 ? "CANCELED" : p.left < p.total ? "PARTIAL_CANCELED" : "DONE", currency: "KRW", totalAmount: p.total, balanceAmount: p.left, receipt: { url: "https://receipt.example/" + p.id } });
  if (u.endsWith("/authorizations/issue")) return out({ billingKey: "bk_" + b.authKey });
  if (init.method === "DELETE") return out({});
  const g = init.method === "GET" && /\/payments\/(orders\/)?([^/]+)$/.exec(u);
  if (g) { const p = g[1] ? [...paid.values()].find(x => x.id === g[2]) : paid.get(g[2]); return p ? out(view(p)) : out({ code: "NOT_FOUND_PAYMENT" }, 404); }
  const c = /\/payments\/([^/]+)\/cancel$/.exec(u);
  if (c) { const p = paid.get(c[1]); p.left -= b.cancelAmount ?? p.left; return out(view(p)); }
  if (decline) return out({ code: "REJECT_CARD_COMPANY" }, 403);
  const p = { key: "pk" + (paid.size + 1), id: b.orderId, total: b.amount, left: b.amount };
  paid.set(p.key, p);
  return out(view(p));
};
let ip = 0;
const call = (path, init = {}, e = env) => worker.fetch(new Request("https://lic.example" + path, { ...init, headers: { "CF-Connecting-IP": "10.8.0." + (++ip & 255), ...(init.headers || {}) } }), e, { waitUntil() {} });
const j = async r => ({ http: r.status, ...(await r.json()) });
const post = async (path, b) => j(await call(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(b) }));
const adm = async (path, b, { token = TOKEN, e = env } = {}) => j(await call("/admin/api" + path, { method: b ? "POST" : "GET", headers: { Authorization: "Bearer " + token, "Content-Type": "application/json" }, body: b ? JSON.stringify(b) : undefined }, e));
async function buy(plan, kind) {
  const c = await post("/pay/checkout", { plan, kind });
  assert.equal(c.http, 200, JSON.stringify(c));
  const back = kind === "once" ? `&paymentKey=x&orderId=${c.code}&amount=${c.amount}` : `&authKey=a${c.code}&customerKey=${md.get("ord:" + c.code).customerKey}`;
  await call(`/pay/return/toss?order=${c.code}${back}`);
  return c.code;
}

// ------------------------------------------------------------ 1. real records
const once = await buy("yearly", "once"), refunded = await buy("ultra_yearly", "once"), part = await buy("biz_yearly", "once"), sub1 = await buy("ultra_monthly", "sub"), sub2 = await buy("monthly", "sub");
decline = true;
const failed = await buy("biz_monthly", "sub");   // card registered, first charge declined: a "pending" subscription
decline = false;
ok((await getPay(env, once)).status === "paid" && (await getPay(env, sub1)).sub, "payments recorded");
const subOf = code => JSON.parse(kv.get("pay:p:" + code)).sub;

// ------------------------------------------------------------ 2. lists: from metadata, newest first, no billing key
ops.list = ops.get = 0;
let r = await adm("/pay/payments");
eq([r.http, r.complete, r.total], [200, true, r.payments.length], "payments listed");
const row = r.payments.find(p => p.id === once);
eq([row.planName, row.amount, row.refunded, row.status, row.kind, row.test], ["프로 연간", 19900, 0, "paid", "once", false], "a row says plan, amount, state");
eq(ops.list, 1, "one KV list for the payments");
r = await adm("/pay/subs");
eq(r.subs.filter(s => s.status === "active").map(s => s.amount).sort((a, b) => a - b), [2900, 8900], "subscriptions with their own amount");
ok(r.subs.some(s => s.status === "pending"), "the declined one is pending");
endless = "pay:p:"; ops.list = 0;
r = await adm("/pay/payments");
ok(ops.list === 5 && r.complete === false, "at most 5 KV lists a request, and it says the list is cut");
endless = "pay:s:"; ops.list = 0;
r = await adm("/pay/upcoming?days=400");
ok(ops.list === 5 && r.complete === false && r.upcoming.length <= 300, "upcoming charges: bounded the same way");
endless = "";
r = await adm("/pay/upcoming?days=40");
eq(r.upcoming.map(x => x.amount).sort((a, b) => a - b), [2900, 8900], "upcoming charges with each subscription's own amount");

// ------------------------------------------------------------ 3. the buyer is masked; billing keys and member ids stay on the server
eq([maskBuyer({ member: "gamer_kim", keyId: "0123456789abcdef" }), maskBuyer({ keyId: "0123456789abcdef" }), maskBuyer({ order: "SB-ABCD-EFGH" }), maskBuyer({})],
   ["회원 ga***", "키 0123…ef", "주문 SB-AB**…", "기록 없음"], "buyer references");
const s1 = JSON.parse(kv.get("pay:s:" + subOf(sub1))); s1.member = "gamer_kim"; kv.set("pay:s:" + s1.id, JSON.stringify(s1));
r = await adm("/pay/payment?id=" + sub1);
eq([r.buyer, r.planName, r.left], ["회원 ga***", "울트라 월간", 8900], "a payment: buyer masked, plan, what is left");
ok(!JSON.stringify(r).includes("gamer_kim"), "no member id");
r = await adm("/pay/sub?id=" + s1.id);
ok(r.buyer === "회원 ga***" && r.view.canCancel && !/gamer_kim|bk_a|"customerKey"/.test(JSON.stringify(r)), "a subscription: no member id, billing key or customer key");

// ------------------------------------------------------------ 4. refund and cancel as the dashboard sends them
r = await adm("/pay/refund", { payment: refunded, rule: "withdrawal", amount: 59900 });
ok(r.ok && r.left === 0, "the confirmed amount is refunded");
r = await adm("/pay/refund", { payment: part, rule: "midterm", amount: 30000 });
ok(r.ok && r.left === 59900 && r.state === "partial_cancelled", "a partial refund");
r = await adm("/pay/refund", { payment: part, rule: "defect", amount: 89900 });
ok(r.http === 409 && JSON.parse(kv.get("pay:p:" + part)).refunded === 30000, "the amount on the seller's screen is out of date: nothing refunded");
r = await adm("/pay/cancel", { sub: subOf(sub2) });
ok(r.ok && JSON.parse(kv.get("pay:s:" + subOf(sub2))).status === "cancelled", "cancelled");

// ------------------------------------------------------------ 5. same gate as every other dashboard route
for (const [p, b] of [["/pay/config"], ["/pay/payments"], ["/pay/subs"], ["/pay/payment?id=" + once], ["/sales-state"], ["/sales-state", { state: "paused" }], ["/pay/refund", { payment: once, rule: "withdrawal" }], ["/pay/cancel", { sub: s1.id }]]) {
  eq((await adm(p, b, { token: "wrong-" + p })).http, 401, "wrong password: " + p);
  const t = await adm(p, b, { e: { ...env, ADMIN_TOTP_SECRET: "JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP" } });
  eq([t.http, t.error], [401, "otp"], "2-step on, no session: " + p);
}
ok(JSON.parse(kv.get("pay:p:" + once)).refunded === 0 && !kv.has("config:sales_state"), "and nothing was done");

// ------------------------------------------------------------ 6. 운영 지표 from these records
ops.list = ops.get = 0;
const { data } = await kvRollup(env);
eq(data.pay, { payments: 5, paid: 5, paidWon: 19900 + 59900 + 89900 + 8900 + 2900, paid30Won: 19900 + 59900 + 89900 + 8900 + 2900, refunds: 2, refundedWon: 59900 + 30000,
               test: 0, skipped: 0, subs: 2, subsActive: 1, subsEnded30: 1, mrr: 8900 }, "payments, refunds (full and partial), a declined first charge leaves no payment, a pending subscription not counted");
eq([data.rev.gross, data.rev.refunded, data.rev.paidOrders, data.rev.refundedOrders, data.rev.unpriced], [181500, 89900, 5, 2, 0], "each sale once: not from its order and its payment");
eq([data.rev.mrr, data.rev.mrrUnpriced], [8900, 0], "payment-layer subscriptions are priced, none is 'no amount'");
eq(data.orders.method, { card: 6 }, "their orders are card orders");
eq([ops.list, ops.get], [5, 0], "five lists, no get per record");
// records without metadata still count, a get each, up to the cap
md.set("pay:p:" + once, null);
const again = await kvRollup(env);
eq([again.data.pay.paidWon, again.ops.get], [181500, 1], "a record without metadata is read");
// a Toss test key takes no money: left out
env.TOSS_SECRET_KEY = "test_made_up";
await buy("yearly", "once");
const t = (await kvRollup(env)).data;
eq([t.pay.test, t.pay.paid, t.rev.gross], [1, 5, 181500], "test payments are left out");

// ------------------------------------------------------------ 7. the dashboard page: a refund and a cancel need the dialog first
{
  const html = readFileSync(new URL("./admin/admin.html", import.meta.url), "utf8");
  // the page is one script: a name declared twice would stop all of it (the browser says so, no test did)
  const code = [...html.matchAll(/<script nonce="__NONCE__">([\s\S]*?)<\/script>/g)].map(m => m[1]);
  eq(code.length, 1, "one script");
  new Script(code[0]); n++;
  for (const [route, words] of [["/pay/refund", ["플랜", "환불할 금액", "구매자"]], ["/pay/cancel", ["플랜", "금액", "구매자"]]]) {
    const at = html.indexOf(`await api("${route}"`), dialog = html.slice(html.lastIndexOf("if (!(await ask(", at), at);
    ok(at > 0 && html.indexOf(`await api("${route}"`, at + 1) < 0 && dialog.includes("return;") && dialog.length < 1200, route + ": one call, behind a dialog");
    for (const w of words) ok(dialog.includes(`["${w}"`), route + " dialog names " + w);
    ok(dialog.includes("esc(r.buyer)"), route + " dialog shows the masked buyer");
  }
  ok(/const TABS = .*"shop"/.test(html) && !/loadAll\(\) \{[^}]*loadShop/.test(html), "the lists load with their tab, not with the whole dashboard");
}
console.log(`payment dashboard tests passed (${n} checks)`);
