// The sales state of GET /status ("state", src/sales_state.js) and its dashboard control (/admin/api/sales-state):
// state transitions, which plan's buy button is on for which method, fail-closed (card and subscription only when a
// payment company is really set up, never by hand), the override closing every way to buy, and the old fields that
// 0.8.x apps read. Fake KV, the Stats object on node:sqlite; global fetch refuses.
//   node test_sales_state.mjs
import assert from "node:assert/strict";
import { generateKeyPairSync } from "node:crypto";
import worker from "./src/index.js";
import { fakeStats } from "./fake_stats.mjs";
import { SALES_LABELS, salesState } from "./src/sales_state.js";

globalThis.fetch = async url => assert.fail("no network in this test: " + url);
const kv = new Map(), md = new Map();
const SELLER = JSON.stringify({ seller: { name: "Test Seller", rep: "Test Rep", address: "Test Address 1", bizNo: "123-45-67891", mailOrderNo: "2026-Test-0000", email: "s@example.com", phone: "02-0000-0000" } });
kv.set("config:support", SELLER);
const TOKEN = "made-up-admin-token-0123456789";
const env = {
  LICENSES: {
    get: async k => kv.get(k) ?? null, getWithMetadata: async k => ({ value: kv.get(k) ?? null, metadata: md.get(k) ?? null }),
    put: async (k, v, o) => { kv.set(k, v); md.set(k, o?.metadata ?? null); }, delete: async k => { kv.delete(k); md.delete(k); },
    list: async ({ prefix }) => ({ keys: [...kv.keys()].filter(k => k.startsWith(prefix)).map(name => ({ name, metadata: md.get(name) })), list_complete: true }),
  },
  STATS: fakeStats().binding,
  LICENSE_PRIVATE_KEY: generateKeyPairSync("ec", { namedCurve: "P-256" }).privateKey.export({ type: "pkcs8", format: "pem" }),
  ADMIN_TOKEN: TOKEN, PUBLIC_URL: "https://lic.example", SALES_MODE: "off", BUNDLE_FROM: "2000-01-01T00:00:00Z", CARD_LIVE_FROM: "2000-01-01T00:00:00Z",
};
let n = 0, ip = 0;
const ok = (c, what) => { assert.ok(c, what); n++; };
const call = (path, init = {}) => worker.fetch(new Request("https://lic.example" + path, { ...init, headers: { "CF-Connecting-IP": "10.4.0." + (++ip & 255), ...(init.headers || {}) } }), env, { waitUntil() {} });
const status = async () => { const r = await call("/status", { headers: { Origin: "https://riye-web.github.io" } }); return { r, ...(await r.json()) }; };
const adm = async (path, b) => { const r = await call("/admin/api" + path, { method: b ? "POST" : "GET", headers: { Authorization: "Bearer " + TOKEN, "Content-Type": "application/json" }, body: b ? JSON.stringify(b) : undefined }); return { http: r.status, ...(await r.json()) }; };
const post = async (path, b) => { const r = await call(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(b) }); return { http: r.status, ...(await r.json()) }; };

// ------------------------------------------------------------ pure function
const NAMES = { monthly: "프로 월간", yearly: "프로 연간" };
const AUTO = { state: "auto", plans: {}, note: "" };
let s = salesState(AUTO, { manual: [], ls: [], pay: { once: [], sub: [] } }, NAMES);
ok(s.code === "free" && s.label === "무료 다운로드 가능" && s.free === true, "nothing open: free download");
ok(Object.values(s.products).every(p => p.code === "preparing" && !p.buy && p.methods.length === 0), "every plan: preparing, no buy button");
s = salesState(AUTO, { manual: ["yearly"], ls: [], pay: { once: [], sub: [] } }, NAMES);
ok(s.code === "manual" && s.products.yearly.buy && s.products.yearly.methods.join() === "manual" && !s.products.monthly.buy, "manual for one plan");
s = salesState(AUTO, { manual: ["yearly"], ls: [], pay: { once: ["yearly"], sub: ["monthly", "yearly"] } }, NAMES);
ok(s.code === "subscription" && s.products.yearly.methods.join() === "subscription,card,manual" && s.products.monthly.code === "subscription", "best method first");
s = salesState({ state: "auto", plans: { yearly: "paused" }, note: "" }, { manual: ["yearly", "monthly"], ls: [], pay: { once: [], sub: [] } }, NAMES);
ok(s.products.yearly.code === "paused" && !s.products.yearly.buy && s.products.monthly.buy && s.code === "manual", "one plan paused");
for (const st of ["preparing", "paused", "maintenance"]) {
  s = salesState({ state: st, plans: {}, note: "" }, { manual: ["yearly"], ls: ["monthly"], pay: { once: ["yearly"], sub: ["yearly"] } }, NAMES);
  ok(s.code === st && s.label === SALES_LABELS[st] && Object.values(s.products).every(p => !p.buy && p.code === st), st + ": every buy button off");
}
ok(Object.keys(SALES_LABELS).join() === "preparing,free,manual,card,subscription,paused,maintenance", "the seven states");

// ------------------------------------------------------------ /status: old fields, new state, headers
let r = await status();
ok(r.r.headers.get("access-control-allow-origin") === "*" && r.r.headers.get("cache-control") === "public, max-age=60", "CORS for the site, cached a minute");
ok(r.sales === "off" && r.methods.card.length === 0 && r.methods.manual.length === 0 && r.state.code === "free", "off, no links: free download");
await adm("/pay-links", { monthly: "https://pay.example/m", yearly: "https://pay.example/y", yearly_x5: "https://pay.example/y5" });
r = await status();
ok(r.methods.manual.join() === "monthly,yearly,yearly_x5" && r.state.code === "manual", "payment links: manual (old field and new state agree)");
ok(r.state.products.yearly_x5.buy && r.state.products.yearly_x5.methods.join() === "manual" && !r.state.products.ultra_yearly.buy, "per product: bundle by manual, ultra closed");
ok(!r.state.products.monthly.methods.includes("card") && !r.state.products.monthly.methods.includes("subscription"), "fail closed: no card without a company");

// live mode without any company: still no card or subscription
env.SALES_MODE = "live";
r = await status();
ok(r.state.code === "manual" && Object.values(r.state.products).every(p => !p.methods.some(m => m === "card" || m === "subscription")), "live without a company: no card or subscription");
// a company with only some of its values: still closed
env.TOSS_CLIENT_KEY = "test_ck_x"; env.TOSS_SECRET_KEY = "test_sk_x";
ok((await status()).state.code === "manual", "Toss half set up (no webhook secret): closed");
env.TOSS_WEBHOOK_SECRET = "made-up";
r = await status();
ok(r.state.code === "subscription" && r.state.products.ultra_monthly.methods.join() === "subscription" && r.state.products.yearly.methods.join() === "subscription,card,manual", "Toss set up: subscription and card");
ok(r.state.products.biz_yearly.price.sub === 89900 && r.state.products.yearly.price.once === 19900, "prices from the server's table");
ok(r.methods.card.length === 0, "the old 'card' field stays Lemon Squeezy's (0.8.x apps cannot pay through the new layer)");
// the seller's details missing: nothing sold and 판매 준비 중, whatever is set up and whatever the sales mode
kv.delete("config:support");
for (const mode of ["live", "off", "test"]) {
  env.SALES_MODE = mode;
  r = await status();
  ok(r.state.code === "preparing" && r.state.label === "판매 준비 중" && Object.values(r.state.products).every(p => !p.buy && !p.methods.length) && !r.methods.manual.length && !r.methods.card.length, mode + " without seller details: preparing, nothing to buy");
}
env.SALES_MODE = "live";
kv.set("config:support", SELLER);

// ------------------------------------------------------------ the dashboard control
ok((await call("/admin/api/sales-state", { method: "POST", body: "{}" })).status === 401, "the control needs the password");
ok((await adm("/sales-state", { state: "subscription" })).http === 400 && (await adm("/sales-state", { state: "card" })).http === 400, "card and subscription cannot be set by hand");
ok((await adm("/sales-state", { state: "auto", plans: { nope: "paused" } })).http === 400, "an unknown plan");
ok((await adm("/sales-state", { state: "auto", plans: { yearly: "maybe" } })).http === 400, "a plan state other than paused/on");
ok((await adm("/sales-state", { state: "paused", note: "재고 점검" })).override.state === "paused", "paused");
r = await status();
ok(r.state.code === "paused" && r.state.label === "신규 판매 일시 중단" && r.state.note === "재고 점검" && r.methods.manual.length === 0 && r.methods.card.length === 0, "paused: old fields empty too (0.8.x apps lock the buttons)");
ok((await post("/order?plan=yearly&method=manual", {})).http === 503, "paused: no new manual order");
ok((await post("/pay/checkout", { plan: "yearly", kind: "once" })).http === 503, "paused: no new card checkout");
ok((await (await call("/pay/status")).json()).providers.length === 0, "paused: /pay/status offers nothing");
await adm("/sales-state", { state: "maintenance" });
ok((await status()).state.code === "maintenance" && (await post("/pay/checkout", { plan: "monthly", kind: "sub" })).http === 503, "maintenance");
await adm("/sales-state", { state: "preparing" });
ok((await status()).state.code === "preparing", "preparing");
await adm("/sales-state", { state: "auto", plans: { yearly: "paused" } });
r = await status();
ok(r.state.code === "subscription" && r.state.products.yearly.code === "paused" && !r.state.products.yearly.buy && !r.methods.manual.includes("yearly") && r.methods.manual.includes("monthly"), "one plan paused, the rest open");
ok((await post("/pay/checkout", { plan: "yearly", kind: "once" })).http === 503 && (await post("/pay/checkout", { plan: "monthly", kind: "sub" })).http === 200, "the paused plan's checkout closes, the others work");
await adm("/sales-state", { state: "auto", plans: { yearly: "on" } });
ok((await status()).state.products.yearly.buy, "back on");
const g = await adm("/sales-state");
ok(g.override.state === "auto" && g.overrides.join() === "auto,preparing,paused,maintenance" && g.state.code === "subscription", "the dashboard reads the override and the result");
// ------------------------------------------------------------ GET /version: which commit is deployed (the release .cmd asks)
for (const [given, says] of [["a".repeat(40), "a".repeat(40)], [undefined, ""], ["not a commit", ""]]) {
  if (given === undefined) delete env.RELEASE; else env.RELEASE = given;
  const v = await call("/version");
  ok(v.status === 200 && (await v.json()).release === says && v.headers.get("cache-control") === "no-store", "/version: " + (says ? "the commit" : "empty for " + given));
}
delete env.RELEASE;
console.log(`sales state tests passed (${n} checks)`);
