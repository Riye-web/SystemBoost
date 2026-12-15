// Nothing new is sold while the seller's details are incomplete (전자상거래법 seller disclosure), whatever the sales mode.
// /status offers no plan and says preparing, /order, /checkout and a card plan change answer 503 {"error":"seller info"};
// key checks, renewals, webhooks, an "I paid" note on an existing order, support and the seller's own approval
// never look at it. The dashboard's GET /summary names the empty fields.
// Fake KV, fake Stats object, fake Lemon Squeezy, signed webhooks: nothing leaves this machine.
//   node test_seller_gate.mjs
import assert from "node:assert/strict";
import { createHash, createHmac, generateKeyPairSync } from "node:crypto";
import worker from "./src/index.js";
import { fakeStats } from "./fake_stats.mjs";

const kv = new Map(), md = new Map();
const st = fakeStats();
const { privateKey } = generateKeyPairSync("ec", { namedCurve: "P-256" });
const SECRET = "made-up-signing-secret";
const TOKEN = "T".repeat(32);
const env = {
  LICENSES: {
    get: async k => kv.get(k) ?? null,
    getWithMetadata: async k => ({ value: kv.get(k) ?? null, metadata: md.get(k) ?? null }),
    put: async (k, v, o) => { kv.set(k, v); md.set(k, o?.metadata ?? null); },
    delete: async k => { kv.delete(k); md.delete(k); },
    list: async ({ prefix, limit = 1000 }) => ({ keys: [...kv.keys()].filter(k => k.startsWith(prefix)).sort().slice(0, limit).map(name => ({ name, metadata: md.get(name) })), list_complete: true }),
  },
  LICENSE_PRIVATE_KEY: privateKey.export({ type: "pkcs8", format: "pem" }),
  ADMIN_TOKEN: TOKEN,
  PUBLIC_URL: "https://lic.example",
  SALES_MODE: "off",
  CARD_LIVE_FROM: "2000-01-01T00:00:00Z",
  LS_API_KEY: "lsk_made_up",
  LS_SIGNING_SECRET: SECRET,
  STATS: st.binding,
};

// fake Lemon Squeezy: a checkout and a subscription PATCH (plan change)
const lsCalls = [];
globalThis.fetch = async (url, init = {}) => {
  url = String(url);
  lsCalls.push((init.method || "GET") + " " + url);
  if (url === "https://api.lemonsqueezy.com/v1/checkouts") return new Response(JSON.stringify({ data: { attributes: { url: "https://shop.example/checkout/x" } } }), { status: 201 });
  if (/^https:\/\/api\.lemonsqueezy\.com\/v1\/subscriptions\/\d+$/.test(url)) return new Response(JSON.stringify({ data: { id: "1" } }), { status: 200 });
  assert.fail("only the fake Lemon Squeezy is called: " + url);
};

let ipN = 0;   // a new address per call: the per-address limits are not what this file tests
const call = (path, init = {}) => worker.fetch(new Request("https://lic.example" + path, { ...init, headers: { "CF-Connecting-IP": "10.7." + (ipN >> 8 & 255) + "." + (++ipN & 255), ...(init.headers || {}) } }), env);
const j = async (path, init) => { const r = await call(path, init); return { http: r.status, ...(await r.json()) }; };
const postJ = (path, b) => j(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(b) });
const adm = (path, body) => j("/admin/api" + path, { method: body ? "POST" : "GET", headers: { Authorization: "Bearer " + TOKEN, "Content-Type": "application/json" }, body: body ? JSON.stringify(body) : undefined });
const kid = key => createHash("sha256").update(key.trim()).digest("hex").slice(0, 16);
const V = { monthly: "101", yearly: "102", ultra_monthly: "201", ultra_yearly: "202", biz_monthly: "301", biz_yearly: "302" };
const sub = (id, variant) => ({ type: "subscriptions", id: String(id), attributes: { status: "active", variant_id: Number(variant), order_id: 9000 + id, user_email: `p${id}@example.com`, renews_at: "2026-12-30T10:00:00.000000Z" } });
const hook = async (event, data) => {
  const raw = JSON.stringify({ meta: { event_name: event, test_mode: false, custom_data: {} }, data });
  const r = await call("/webhook/lemonsqueezy", { method: "POST", body: raw, headers: { "X-Signature": createHmac("sha256", SECRET).update(raw).digest("hex") } });
  return { http: r.status, ...(await r.json()) };
};
const FULL = { name: "Test Seller", rep: "Test Rep", address: "Test Address 1", bizNo: "123-45-67891", mailOrderNo: "2026-Test-0000", email: "seller@example.com", phone: "02-0000-0000", hours: "" };
const setSeller = seller => adm("/support/config", { seller, refundDays: 7, faq: [] });
const manual = plan => j(`/order?plan=${plan}&method=manual`, { method: "POST" });
const card = plan => j(`/order?plan=${plan}&method=card`, { method: "POST" });
const status = () => j("/status");
const summary = () => adm("/summary");

await adm("/card", { store: "42", variants: V });
await adm("/pay-links", { monthly: "https://pay.example/m", yearly: "https://pay.example/y" });

// ------------------------------------------------------------ 1. live, complete: sells as before
assert.equal((await setSeller(FULL)).http, 200);
await adm("/sales-mode", { mode: "live" });
let s = await status();
assert.equal(s.sales, "live");
assert.ok(s.methods.manual.includes("yearly") && s.methods.card.includes("monthly"), JSON.stringify(s));
const before = await manual("yearly");
assert.equal(before.http, 200, JSON.stringify(before));
const created = await hook("subscription_created", sub(1, V.monthly));
assert.equal(created.http, 200, JSON.stringify(created));
const subKey = kv.get("sub:1");
assert.ok(subKey, "the card subscription has a key");
let sm = await summary();
assert.deepEqual([sm.sellerMissing, sm.sellerBlocked], [[], false]);

// ------------------------------------------------------------ 2. live, one required field empty: nothing new is sold
assert.equal((await setSeller({ ...FULL, mailOrderNo: "   " })).http, 200, "blank is empty");
s = await status();
assert.equal(s.sales, "live");
assert.deepEqual(s.methods, { card: [], manual: [], bank: [] }, "no plan offered");
for (const r of [await manual("yearly"), await card("monthly")]) assert.deepEqual([r.http, r.error], [503, "seller info"]);
const nOrders = [...kv.keys()].filter(k => k.startsWith("ord:")).length;
const co = await j("/checkout?plan=monthly&session=abcdefgh-12345678", { method: "POST" });
assert.deepEqual([co.http, co.error], [503, "seller info"]);
const ch = await postJ("/subscription/change", { key: subKey, plan: "yearly" });
assert.deepEqual([ch.http, ch.error], [503, "seller info"], "a plan change is a new payment");
assert.equal([...kv.keys()].filter(k => k.startsWith("ord:")).length, nOrders, "no order stored");
assert.equal(lsCalls.filter(c => c.startsWith("PATCH") || c.includes("/checkouts")).length, 0, "Lemon Squeezy was not asked");
sm = await summary();
assert.deepEqual([sm.sellerMissing, sm.sellerBlocked], [["mailOrderNo"], true], "the dashboard names the empty field");

// ...while everything that is not a new sale goes on
assert.equal((await j("/check?id=" + kid(subKey))).revoked, false, "key check");
const rn = await postJ("/renew", { sub: "1", key: subKey });
assert.equal(rn.http, 200, "renewal: " + JSON.stringify(rn));
const pay = await hook("subscription_payment_success", { type: "subscription-invoices", id: "7001", attributes: { subscription_id: 1, billing_reason: "renewal", status: "paid", user_email: "p1@example.com" } });
assert.equal(pay.http, 200, "Lemon Squeezy webhook: " + JSON.stringify(pay));
const created2 = await hook("subscription_created", sub(2, V.yearly));
assert.equal(created2.http, 200, "a payment Lemon Squeezy already took is still honoured");
assert.ok(kv.get("sub:2"));
const paid = await postJ("/order/paid", { code: before.code, payer: "홍길동", msg: "" });
assert.equal(paid.status, "paid", "an \"I paid\" note on an existing order: " + JSON.stringify(paid));
const ap = await adm("/orders/approve", { code: before.code, email: "buyer@example.com" });
assert.equal(ap.http, 200, "the seller's approval: " + JSON.stringify(ap));
assert.ok(ap.key);
const tk = await postJ("/support/ticket", { cat: "pay", subject: "결제 문의", text: "결제가 안 돼요", contact: "buyer@example.com", consent: true, lang: "ko" });
assert.equal(tk.http, 201, "support: " + JSON.stringify(tk));

// several empty fields, in SELLER_FIELDS order; the hours are optional
await setSeller({ ...FULL, name: "", phone: "", hours: "" });
assert.deepEqual((await summary()).sellerMissing, ["name", "phone"]);
assert.equal((await manual("monthly")).http, 503);
// a config never saved at all: every required field is missing
kv.delete("config:support");
assert.deepEqual((await summary()).sellerMissing, ["name", "rep", "address", "bizNo", "mailOrderNo", "email", "phone"]);
assert.deepEqual((await status()).methods, { card: [], manual: [], bank: [] });

// ------------------------------------------------------------ 3. the other modes: a bank-transfer link takes real money in each
for (const mode of ["test", "off"]) {
  await adm("/sales-mode", { mode });
  s = await status();
  assert.deepEqual([s.sales, s.methods, s.state.code], [mode, { card: [], manual: [], bank: [] }, "preparing"], JSON.stringify(s));
  const n0 = [...kv.keys()].filter(k => k.startsWith("ord:")).length;
  for (const r of [await manual("yearly"), await card("monthly"), await postJ("/subscription/change", { key: subKey, plan: "yearly" })]) assert.deepEqual([r.http, r.error], [503, "seller info"], mode);
  assert.equal((await postJ("/pay/checkout", { plan: "yearly", kind: "once" })).http, 503, mode + ": payment companies");
  assert.equal([...kv.keys()].filter(k => k.startsWith("ord:")).length, n0, mode + ": no order stored");
  sm = await summary();
  assert.deepEqual([sm.sellerBlocked, sm.sellerMissing.length], [true, 7], mode + ": the dashboard says so");
}
await setSeller(FULL);
for (const mode of ["test", "off"]) { await adm("/sales-mode", { mode }); assert.equal((await manual("yearly")).http, 200, mode + ": complete details, sells"); }

// ------------------------------------------------------------ 3b. 통신판매업: a number, or an exemption with its reason
for (const [v, good] of [["2026-서울강남-01234", true], ["제2026-서울강남-01234호", true], ["신고 면제: 직전 연도 거래 50회 미만", true], ["신고 면제: 간이과세자", true],
                         ["", false], ["  ", false], ["없음", false], ["면제", false], ["신고 면제", false], ["신고 면제:", false], ["신고 면제: 없", false], ["해당 없음", false], ["-", false]]) {
  kv.set("config:support", JSON.stringify({ seller: { ...FULL, mailOrderNo: v } }));
  assert.equal((await manual("yearly")).http, good ? 200 : 503, v || "(empty)");
  assert.deepEqual((await summary()).sellerMissing, good ? [] : ["mailOrderNo"], v || "(empty)");
  const saved = await setSeller({ ...FULL, mailOrderNo: v });
  assert.equal(saved.http, good || !v.trim() ? 200 : 400, "saving " + v + ": " + JSON.stringify(saved).slice(0, 200));
}
const exempt = "신고 면제: 직전 연도 거래 50회 미만";
await setSeller({ ...FULL, mailOrderNo: exempt });
assert.equal((await j("/seller")).mailOrderNo, exempt, "buyers see it as entered: /seller");
for (const p of ["/terms", "/help"]) if (p === "/terms") assert.ok((await (await call(p)).text()).includes(exempt), "buyers see it as entered: " + p);
assert.equal((await j("/support/info")).seller.mailOrderNo, exempt, "and in the app");

// ------------------------------------------------------------ 3c. every field: its format, never a placeholder
// (all fields of the details that once opened sales: "준비 중", "-", "추후 입력", "없음")
kv.set("config:support", JSON.stringify({ seller: { name: "준비 중", rep: "-", address: "추후 입력", bizNo: "없음", mailOrderNo: "준비 중", email: "a@b.kr", phone: "-" } }));
assert.equal((await manual("yearly")).http, 503, "placeholders do not open sales");
assert.deepEqual((await summary()).sellerMissing.sort(), ["address", "bizNo", "mailOrderNo", "name", "phone", "rep"]);
for (const [f, v, good] of [
  ["bizNo", "220-81-62517", true], ["bizNo", "2208162517", true], ["bizNo", "220-81-62518", false], ["bizNo", "000-00-00000", false], ["bizNo", "없음", false],
  ["bizNo", "준비 중", false], ["bizNo", "123-45-678", false],
  ["name", "준비 중", false], ["name", "미정", false], ["name", "라예", true], ["rep", "-", false], ["rep", "N/A", false], ["rep", "홍길동", true],
  ["address", "추후 입력", false], ["address", "서울", false], ["address", "서울특별시 중구 세종대로 110", true], ["address", "주소 입력 예정입니다 1", false],
  ["phone", "-", false], ["phone", "없음", false], ["phone", "000", false], ["phone", "02-123-4567", true], ["phone", "010-1234-5678", true], ["phone", "1588-1234", true],
  ["email", "없음", false], ["email", "seller@", false], ["email", "a@b.kr", true],
  ["mailOrderNo", "준비 중", false], ["mailOrderNo", "x", false], ["mailOrderNo", "2026-준비중-0000", false],
]) {
  kv.set("config:support", JSON.stringify({ seller: { ...FULL, [f]: v } }));
  assert.equal((await manual("yearly")).http, good ? 200 : 503, f + " " + v);
  assert.deepEqual((await summary()).sellerMissing, good ? [] : [f], f + " " + v);
  const saved = await setSeller({ ...FULL, [f]: v });
  assert.equal(saved.http, good ? 200 : 400, "saving " + f + " " + v + ": " + JSON.stringify(saved).slice(0, 200));
}
await setSeller(FULL);

// ------------------------------------------------------------ 4. live again with every field: sales are open again
await setSeller(FULL);
await adm("/sales-mode", { mode: "live" });
assert.ok((await status()).methods.manual.length > 0);
assert.equal((await manual("monthly")).http, 200);
assert.equal((await j("/checkout?plan=monthly&session=abcdefgh-12345678", { method: "POST" })).http, 200);

console.log("test_seller_gate: all passed");
