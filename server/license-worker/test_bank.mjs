// Bank transfer to the seller's own account (src/bank.js): hidden until the seller enters the account and switches it
// on; the order with its exact amount, unique deposit code and deadline; the dashboard's 입금 확인 (once only, also on a
// double click), 취소 and the deadline; delivery (/claim, the account's "email:" index, mail); the refund account of a
// bank-transfer refund (sealed, deleted after the refund); admin-only routes; no account number in any log line.
// Fake KV, the Stats object on node:sqlite, stand-ins for Supabase's RPC and Resend. Made-up values only.
//   node test_bank.mjs
import assert from "node:assert/strict";
import { generateKeyPairSync, createHash } from "node:crypto";
import { SELLER_SET } from "./fake_seller.mjs";
import worker from "./src/index.js";
import { fakeStats } from "./fake_stats.mjs";
import { BANK_HOURS, BANK_PLANS, EXPIRED_REASON } from "./src/bank.js";
import { PRICE_WON } from "./src/pay/prices.js";

// made-up account and buyer, so a leak shows up in the checks at the end
const ACCT = { name: "테스트은행", number: "000-1111-222233", holder: "테스트예금주" };
const BUYER = "buyer.made-up@example.test";
const RA = { bank: "환불테스트은행", number: "999-8888-777766", holder: "환불테스트" };

const sha = s => createHash("sha256").update(s).digest("hex");
const GOOD = "a".repeat(64), NOMAIL = "b".repeat(64);
const mails = [], logged = [];
const origLog = console.log;
console.log = (...a) => { logged.push(a.map(String).join(" ")); };
globalThis.fetch = async (url, init) => {
  if (String(url) === "https://api.resend.com/emails") { mails.push(JSON.parse(init.body)); return Response.json({ id: "m" + mails.length }); }
  const { action, b } = JSON.parse(init.body);
  if (action === "me") {
    if (b.token === sha(GOOD)) return Response.json({ id: "mtest0000001", email: BUYER, emailVerified: true });
    if (b.token === sha(NOMAIL)) return Response.json({ id: "mtest0000002", email: null, emailVerified: false });
    return Response.json({ status: 401, error: "session" });
  }
  return Response.json({ status: 404, error: "not found" });
};

const kv = new Map(), md = new Map();
const st = fakeStats();
const { privateKey } = generateKeyPairSync("ec", { namedCurve: "P-256" });
const TOKEN = "T".repeat(32);
const env = {
  LICENSES: {
    get: async k => kv.get(k) ?? null,
    getWithMetadata: async k => ({ value: kv.get(k) ?? null, metadata: md.get(k) ?? null }),
    put: async (k, v, o) => { kv.set(k, v); md.set(k, o?.metadata ?? null); },
    delete: async k => { kv.delete(k); md.delete(k); },
    list: async ({ prefix, limit = 1000 }) => ({ keys: [...kv.keys()].filter(k => k.startsWith(prefix)).sort().slice(0, limit).map(name => ({ name, metadata: md.get(name) })), list_complete: true }),
  },
  ACCOUNTS_V2_FROM: "2026-01-01T00:00:00+09:00",
  SUPABASE_URL: "https://project.supabase.example/", SUPABASE_SECRET_KEY: "made-up",
  RESEND_API_KEY: "made-up-mail", MAIL_FROM: "SystemBoost <no-reply@mail.example.com>",
  LICENSE_PRIVATE_KEY: privateKey.export({ type: "pkcs8", format: "pem" }),
  ADMIN_TOKEN: TOKEN, PUBLIC_URL: "https://lic.example", SALES_MODE: "off", STATS: st.binding,
};
kv.set("config:support", SELLER_SET);

let ipN = 0;
const call = (path, init = {}) => worker.fetch(new Request("https://lic.example" + path, { ...init, headers: { "CF-Connecting-IP": "10.9." + (ipN >> 8 & 255) + "." + (++ipN & 255), ...(init.headers || {}) } }), env);
const j = async (path, init) => { const r = await call(path, init); return { http: r.status, ...(await r.json()) }; };
const postJ = (path, b, h = {}) => j(path, { method: "POST", headers: { "Content-Type": "application/json", ...h }, body: JSON.stringify(b) });
const adm = (path, body, tok = TOKEN) => j("/admin/api" + path, { method: body ? "POST" : "GET", headers: { Authorization: "Bearer " + tok, "Content-Type": "application/json" }, body: body ? JSON.stringify(body) : undefined });
const bankOrder = (plan, token = GOOD) => j(`/order?plan=${plan}&method=bank`, { method: "POST", headers: token ? { Authorization: "Bearer " + token } : {} });
const claim = code => postJ("/claim", { session: code });
const status = () => j("/status");
const meta = code => md.get("ord:" + code);
const keyCount = () => [...kv.keys()].filter(k => k.startsWith("lic:")).length;

// 1. off by default: nothing in /status, /order refuses it, the dashboard says off
let s = await status();
assert.deepEqual(s.methods.bank, [], "no bank plans while unset");
for (const p of Object.values(s.state.products)) assert.ok(!p.methods.includes("bank"));
assert.equal((await bankOrder("yearly")).http, 503, "unset: /order refuses bank");
let g = await adm("/bank");
assert.equal(g.config.on, false);
assert.equal(g.config.complete, false);

// 2. admin only
for (const [p, b] of [["/bank"], ["/bank/config", { ...ACCT, on: true }], ["/bank/confirm", { code: "SB-AAAA-AAAA" }], ["/bank/cancel", { code: "SB-AAAA-AAAA" }]]) {
  assert.equal((await adm(p, b, "")).http, 401, p + " without the password");
  assert.equal((await adm(p, b, "W".repeat(32))).http, 401, p + " with a wrong password");
}
assert.equal(kv.get("config:bank"), undefined, "nothing saved by the refused calls");

// 3. settings: all three needed to switch on; entered but off stays hidden
assert.equal((await adm("/bank/config", { name: ACCT.name, number: "12", holder: ACCT.holder, on: true })).http, 400);
assert.equal((await adm("/bank/config", { name: "", number: ACCT.number, holder: ACCT.holder, on: true })).http, 400);
assert.equal((await adm("/bank/config", { name: ACCT.name, number: "12a-3456789", holder: ACCT.holder, on: true })).http, 400);
g = await adm("/bank/config", { ...ACCT, on: false });
assert.equal(g.http, 200);
assert.deepEqual([g.config.on, g.config.complete], [false, true]);
assert.deepEqual((await status()).methods.bank, [], "entered but off: hidden");
assert.equal((await bankOrder("yearly")).http, 503);
g = await adm("/bank/config", { ...ACCT, on: true });
assert.equal(g.config.on, true);
s = await status();
assert.deepEqual(s.methods.bank, BANK_PLANS);
assert.ok(s.state.products.yearly.methods.includes("bank"));
assert.equal(s.state.products.yearly.code, "manual", "bank shows as a code older apps know");
assert.equal(s.state.code, "manual");
assert.ok(!s.state.products.yearly_x5.methods.includes("bank"), "no bundles by bank transfer");
assert.ok(!JSON.stringify(s).includes(ACCT.number), "the account is not public in /status");

// seller details missing: hidden again
kv.delete("config:support");
assert.deepEqual((await status()).methods.bank, []);
assert.equal((await bankOrder("yearly")).http, 503);
kv.set("config:support", SELLER_SET);
// a paused plan: not offered
kv.set("config:sales_state", JSON.stringify({ state: "auto", plans: { monthly: "paused" } }));
assert.ok(!(await status()).methods.bank.includes("monthly"));
assert.equal((await bankOrder("monthly")).http, 503);
kv.delete("config:sales_state");

// 4. the order: a login is needed; the amount is the server's; a deposit code and a deadline
assert.deepEqual([(await bankOrder("yearly", "")).http, (await bankOrder("yearly", "")).error], [401, "login"]);
assert.deepEqual([(await bankOrder("yearly", "c".repeat(64))).http], [401], "an ended session");
assert.equal((await bankOrder("yearly_x5")).http, 503, "bundle");
const t0 = Date.now();
const A = await bankOrder("yearly");
assert.equal(A.http, 200, JSON.stringify(A));
assert.equal(A.method, "bank");
assert.equal(A.amount, PRICE_WON.yearly);
assert.match(A.depositor, /^SB\d{4}$/);
assert.ok(Math.abs(Date.parse(A.due) - (t0 + BANK_HOURS * 36e5)) < 5000, "deadline in 48 hours");
assert.deepEqual(A.bank, ACCT);
assert.equal(A.url, undefined);
assert.deepEqual([meta(A.code).method, meta(A.code).status, meta(A.code).amount, meta(A.code).email], ["bank", "requested", PRICE_WON.yearly, BUYER]);
assert.equal(kv.get("bank:dc:" + A.depositor), A.code);
// ?ticket=1 changes nothing for bank: full price
const At = await j(`/order?plan=monthly&method=bank&ticket=1`, { method: "POST", headers: { Authorization: "Bearer " + GOOD } });
assert.equal(At.amount, PRICE_WON.monthly);
// the instructions again
let v = await postJ("/order/bank", { code: A.code.toLowerCase() });
assert.deepEqual([v.http, v.status, v.depositor, v.amount, v.bank.number], [200, "requested", A.depositor, A.amount, ACCT.number]);
assert.equal((await postJ("/order/bank", { code: "SB-AAAA-AAAA" })).http, 404);
assert.equal((await postJ("/order/bank", { code: "nope" })).http, 400);

// 5. deposit codes are unique among open orders, also when the random number repeats
const deps = new Set([A.depositor, At.depositor]);
for (let i = 0; i < 40; i++) { const o = await bankOrder(i % 2 ? "monthly" : "ultra_yearly"); assert.equal(o.http, 200); deps.add(o.depositor); }
assert.equal(deps.size, 42, "every open order has its own deposit code");
const realRandom = crypto.getRandomValues.bind(crypto);
let forced = [1234, 1234, 1234, 4321];
crypto.getRandomValues = a => { if (a instanceof Uint16Array && forced.length) { a[0] = forced.shift(); return a; } return realRandom(a); };
const R1 = await bankOrder("monthly"), R2 = await bankOrder("monthly");
crypto.getRandomValues = realRandom;
assert.equal(R1.depositor, "SB1234");
assert.equal(R2.depositor, "SB4321", "a code still in use is skipped");
// the Stats object down: the KV index still keeps them apart
st.down = true;
forced = [1234, 5555];
crypto.getRandomValues = a => { if (a instanceof Uint16Array && forced.length) { a[0] = forced.shift(); return a; } return realRandom(a); };
const R3 = await bankOrder("monthly");
crypto.getRandomValues = realRandom;
st.down = false;
assert.equal(R3.depositor, "SB5555");

// 6. the dashboard's list
g = await adm("/bank");
assert.ok(g.orders.some(o => o.code === A.code && o.depositor === A.depositor && o.amount === A.amount && o.status === "requested" && !o.late));
assert.ok(!JSON.stringify(g.orders).includes(BUYER), "no e-mail in the list");

// 7. 입금했어요, then 입금 확인: the key goes to /claim, the account (email: index) and a mail
assert.deepEqual([(await claim(A.code)).status, (await claim(A.code)).order], ["pending", "requested"]);
assert.equal((await postJ("/order/paid", { code: A.code })).status, "paid");
assert.equal((await postJ("/order/bank", { code: A.code })).status, "paid");
let before = keyCount();
// a double click: two confirmations at once issue one key
const [c1, c2] = await Promise.all([adm("/bank/confirm", { code: A.code }), adm("/bank/confirm", { code: A.code })]);
assert.equal(keyCount(), before + 1, "one key for one payment");
assert.equal([c1, c2].filter(c => c.http === 200 && c.ok && !c.already).length, 1, JSON.stringify([c1, c2]));
const other = [c1, c2].find(c => !(c.http === 200 && !c.already));
assert.ok(other.http === 409 && other.busy || other.already, JSON.stringify(other));
// again, later: answered as done, nothing new
let c3 = await adm("/bank/confirm", { code: A.code });
assert.deepEqual([c3.http, c3.ok, c3.already], [200, true, true]);
assert.equal(keyCount(), before + 1);
// the 판매·키 approve button on a bank order takes the same once-only path
c3 = await adm("/orders/approve", { code: A.code });
assert.equal(c3.http, 409, "already approved");
assert.equal(keyCount(), before + 1);
const cl = await claim(A.code);
assert.equal(cl.status, "ready");
const payload = JSON.parse(Buffer.from(cl.key.split(".")[0], "base64url").toString());
assert.deepEqual([payload.plan, payload.email], ["premium", BUYER]);
assert.equal(kv.get("email:" + BUYER), cl.key, "the member's account page finds it");
assert.equal(meta(A.code).status, "approved");
assert.equal(kv.get("bank:dc:" + A.depositor), undefined, "the deposit code is free again");
await new Promise(r => setTimeout(r, 20));
assert.equal(mails.length, 1);
assert.equal(mails[0].to[0], BUYER);
assert.ok(mails[0].text.includes(cl.key));
// confirmation while the Stats object is down: refused, no key
const B = await bankOrder("ultra_monthly");
st.down = true;
before = keyCount();
assert.equal((await adm("/bank/confirm", { code: B.code })).http, 503);
st.down = false;
assert.equal(keyCount(), before);
assert.equal(meta(B.code).status, "requested");
// a member without an e-mail: the key goes to /claim only
const N = await bankOrder("monthly", NOMAIL);
assert.equal(meta(N.code).email, undefined);
const cn = await adm("/bank/confirm", { code: N.code });
assert.deepEqual([cn.http, cn.mailed], [200, false]);
assert.equal((await claim(N.code)).status, "ready");
// not a bank order
assert.equal((await adm("/bank/confirm", { code: "SB-AAAA-AAAA" })).http, 404);

// 8. 취소: closed with the reason, the code freed, no key afterwards
const C = await bankOrder("monthly");
let x = await adm("/bank/cancel", { code: C.code, reason: "주문을 다시 해 주세요" });
assert.equal(x.ok, true);
assert.deepEqual([(await claim(C.code)).status, (await claim(C.code)).reason], ["rejected", "주문을 다시 해 주세요"]);
assert.equal(kv.get("bank:dc:" + C.depositor), undefined);
assert.equal((await adm("/bank/confirm", { code: C.code })).http, 409);
assert.equal((await postJ("/order/bank", { code: C.code })).http, 409);
assert.equal((await adm("/bank/cancel", { code: A.code })).http, 409, "an order with a key is not cancelled");
const C2 = await bankOrder("monthly");
assert.equal((await adm("/orders/reject", { code: C2.code })).ok, true, "판매·키 reject = cancel");
assert.equal(kv.get("bank:dc:" + C2.depositor), undefined);

// 9. the deadline: closed by /claim at once, by the cron in KV; confirmable only as "late"
const E = await bankOrder("monthly"), P = await bankOrder("monthly");
await postJ("/order/paid", { code: P.code });
for (const c of [E.code, P.code]) md.set("ord:" + c, { ...meta(c), due: new Date(Date.now() - 60e3).toISOString().replace(/\.\d+Z$/, "Z") });
assert.deepEqual([(await claim(E.code)).status, (await claim(E.code)).reason], ["rejected", EXPIRED_REASON]);
let late = await adm("/bank/confirm", { code: E.code });
assert.deepEqual([late.http, late.late], [409, true]);
const waits = [];
await worker.scheduled({ scheduledTime: Date.now() }, env, { waitUntil: p => waits.push(p) });
await Promise.allSettled(waits);
assert.deepEqual([meta(E.code).status, meta(E.code).expired], ["rejected", 1]);
assert.equal(kv.get("bank:dc:" + E.depositor), undefined);
assert.equal(meta(P.code).status, "paid", "an order the buyer said was paid stays for the seller");
g = await adm("/bank");
assert.ok(g.orders.find(o => o.code === P.code).late);
assert.ok(g.orders.find(o => o.code === E.code).expired);
// the cron's short mark (15 s) has run out: time passes
st.db.exec("UPDATE counters SET exp = 0 WHERE name LIKE 'bank:ok:%'");
late = await adm("/bank/confirm", { code: E.code, late: true });
assert.equal(late.ok, true, JSON.stringify(late));
assert.equal((await claim(E.code)).status, "ready");

// 10. switched off: hidden again, open orders keep their code, the instructions lose the account
await adm("/bank/config", { ...ACCT, on: false });
assert.deepEqual((await status()).methods.bank, []);
v = await postJ("/order/bank", { code: B.code });
assert.deepEqual([v.http, v.bank], [200, undefined]);
assert.ok((await adm("/bank/confirm", { code: B.code })).ok, "an open order can still be confirmed");
await adm("/bank/config", { ...ACCT, on: true });

// 11. a refund of a bank transfer: the refund account, sealed, shown to the seller, deleted after the refund
const ticket = b => postJ("/support/ticket", { cat: "refund", subject: "환불해 주세요", text: "환불 부탁해요", consent: true, lang: "ko", refund: { reason: "change_mind" }, ...b });
assert.deepEqual([(await ticket({ order: B.code, refundAccount: { ...RA, number: "abc" } })).http, (await ticket({ order: B.code, refundAccount: { ...RA, number: "abc" } })).error], [400, "refundAccount"]);
const T = await ticket({ order: B.code, refundAccount: RA });
assert.equal(T.http, 201, JSON.stringify(T));
const sealed = kv.get("rfa:" + T.id);
assert.ok(sealed && !sealed.includes(RA.number) && !sealed.includes(RA.holder), "kept sealed");
assert.ok(!kv.get("tk:" + T.id).includes(RA.number), "not in the ticket");
let tv = await adm("/support/ticket?id=" + T.id);
assert.deepEqual(tv.refundAccount, RA);
assert.equal(tv.ticket.refund.method, "bank");
// the buyer corrects it on the open request
assert.equal((await postJ("/support/refund-account", { id: T.id, token: T.token, ...RA, holder: "고친예금주" })).ok, true);
assert.equal((await adm("/support/ticket?id=" + T.id)).refundAccount.holder, "고친예금주");
assert.equal((await postJ("/support/refund-account", { id: T.id, token: "0".repeat(64), ...RA })).http, 404);
// done: the key is blocked and the account deleted
const done = await adm("/support/refund", { id: T.id, action: "done", amount: PRICE_WON.ultra_monthly });
assert.ok(!done.error, JSON.stringify(done));
assert.equal(kv.get("rfa:" + T.id), undefined, "deleted after the refund");
tv = await adm("/support/ticket?id=" + T.id);
assert.equal(tv.refundAccount, undefined);
assert.equal(tv.ticket.refund.account, false);
assert.ok(tv.ticket.refund.accountDeleted);
assert.equal(meta(B.code).status, "refunded");
assert.equal((await postJ("/support/refund-account", { id: T.id, token: T.token, ...RA })).http, 409, "not after the refund");
// rejected: deleted too
const T2 = await ticket({ order: N.code, refundAccount: RA });
assert.ok(kv.get("rfa:" + T2.id));
await adm("/support/refund", { id: T2.id, action: "reject", reason: "기간이 지났어요" });
assert.equal(kv.get("rfa:" + T2.id), undefined);
// not a bank order: never stored
kv.set("config:pay_urls", JSON.stringify({ yearly: "https://pay.example/yearly" }));
const M = await j("/order?plan=yearly&method=manual", { method: "POST" });
const T3 = await ticket({ order: M.code, refundAccount: RA });
assert.equal(T3.http, 201);
assert.equal(kv.get("rfa:" + T3.id), undefined);
assert.equal((await postJ("/support/refund-account", { id: T3.id, token: T3.token, ...RA })).http, 409);

// 12. invariants under interleavings: confirm (bank tab, 판매·키, late), cancel and the cron at the same time.
// Each order ends with at most one key; a key only for an order that ends approved; a cancelled order has none.
const keysOf = code => [...kv.keys()].filter(k => k.startsWith("lic:") && String(md.get(k)?.note || "").startsWith(code)).length;
let rnd = 7;
const R = () => (rnd = (rnd * 1103515245 + 12345) % 2147483648) / 2147483648;
for (let round = 0; round < 25; round++) {
  const O = await bankOrder(R() < 0.5 ? "monthly" : "yearly");
  if (R() < 0.3) md.set("ord:" + O.code, { ...meta(O.code), due: new Date(Date.now() - 1000).toISOString().replace(/\.\d+Z$/, "Z") });
  const acts = [];
  for (let i = 0; i < 2 + Math.floor(R() * 4); i++) {
    const r = R();
    acts.push(r < 0.35 ? adm("/bank/confirm", { code: O.code, late: R() < 0.5 }) : r < 0.55 ? adm("/orders/approve", { code: O.code, late: true })
            : r < 0.75 ? adm("/bank/cancel", { code: O.code }) : r < 0.85 ? adm("/orders/reject", { code: O.code })
            : worker.scheduled({ scheduledTime: Date.now() }, env, { waitUntil: () => {} }));
  }
  await Promise.all(acts);
  const end = meta(O.code).status, n = keysOf(O.code);
  assert.ok(n <= 1, "round " + round + ": " + n + " keys");
  assert.equal(n === 1, end === "approved", "round " + round + ": " + end + " with " + n + " keys");
}

// 13. no account number, holder, refund account or buyer e-mail in any log line or audit row
const audit = (await adm("/log")).log || [];
const lines = [...logged, ...audit.map(r => JSON.stringify(r)), ...st.rows("SELECT * FROM audit_log").map(r => JSON.stringify(r))];
assert.ok(audit.some(r => r.action === "계좌이체 설정"));
assert.ok(audit.some(r => r.action === "계좌이체 입금 확인"));
for (const l of lines) for (const secret of [ACCT.number, ACCT.number.replace(/-/g, ""), ACCT.holder, RA.number, RA.holder, BUYER])
  assert.ok(!l.includes(secret), "leak in a log line: " + l.slice(0, 120));

console.log = origLog;
console.log("bank transfer tests passed");
