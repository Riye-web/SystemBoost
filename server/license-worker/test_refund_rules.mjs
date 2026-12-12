// What a buyer gets back (사용권 계약 제9조 제1항, 제9조의2 제4항) with the mock payment company: the whole amount within 7 days
// also after the key was used, the whole amount of the current period when a game or feature was blocked after the
// purchase; that the agreement, /help, the dashboard and the purchase note say the same; and that /renew gives nothing
// for a blocked key.
//   node test_refund_rules.mjs
import assert from "node:assert/strict";
import { generateKeyPairSync } from "node:crypto";
import { readFileSync } from "node:fs";
import worker from "./src/index.js";
import { fakeStats } from "./fake_stats.mjs";
import { SELLER_SET } from "./fake_seller.mjs";
import { _forgetIpLimits } from "./src/iplimit.js";
import { LEGAL_WITHDRAW_DAYS, REFUND_RULES } from "./src/pay/core.js";
import { ARTICLE_9, REFUND_REASONS } from "./src/support.js";

globalThis.fetch = async url => assert.fail("no network in this test: " + url);
const kv = new Map(), md = new Map();
const env = {
  LICENSES: {
    get: async k => kv.get(k) ?? null, getWithMetadata: async k => ({ value: kv.get(k) ?? null, metadata: md.get(k) ?? null }),
    put: async (k, v, o) => { kv.set(k, v); md.set(k, o?.metadata ?? null); }, delete: async k => { kv.delete(k); md.delete(k); },
    list: async ({ prefix }) => ({ keys: [...kv.keys()].filter(k => k.startsWith(prefix)).sort().map(name => ({ name, metadata: md.get(name) })), list_complete: true }),
  },
  STATS: fakeStats().binding, LICENSE_PRIVATE_KEY: generateKeyPairSync("ec", { namedCurve: "P-256" }).privateKey.export({ type: "pkcs8", format: "pem" }),
  ADMIN_TOKEN: "made-up-admin-token-0123456789", PUBLIC_URL: "https://lic.example", SALES_MODE: "test", PAY_MOCK: "1",
};
kv.set("config:support", SELLER_SET);
let ip = 0, n = 0;
const ok = (c, what) => { assert.ok(c, what); n++; }, eq = (a, b, what) => { assert.deepEqual(a, b, what); n++; };
const call = (path, b, auth) => { if (!(++ip % 20)) _forgetIpLimits(); return worker.fetch(new Request("https://lic.example" + path, { method: b ? "POST" : "GET", headers: { "Content-Type": "application/json", "CF-Connecting-IP": "10.2.0." + (ip & 255), ...(auth ? { Authorization: "Bearer " + env.ADMIN_TOKEN } : {}) }, body: b ? JSON.stringify(b) : undefined }), env, { waitUntil() {} }); };
const j = async (...a) => { const r = await call(...a); return { http: r.status, ...(await r.json()) }; };
const adm = (p, b) => j("/admin/api" + p, b, true);
const rec = k => JSON.parse(kv.get(k) || "null"), edit = (k, f) => { const r = rec(k); f(r); kv.set(k, JSON.stringify(r)); };
const cron = async at => { const w = []; await worker.scheduled({ scheduledTime: at }, env, { waitUntil: p => w.push(p) }); await Promise.allSettled(w); };
const day = d => new Date(Date.now() + d * 864e5 + 9 * 36e5).toISOString().slice(0, 10);   // the date in Korea, d days from now
async function buy(plan, kind, ago = 0) {
  const c = await j("/pay/checkout", { plan, kind }), u = new URL((await j("/pay/mock/act", { code: c.code, outcome: "pay" })).url);
  await call(u.pathname + u.search);
  const key = (await j("/claim", { session: c.code })).key;
  if (ago) edit("pay:p:" + c.code, r => { r.paidAt = new Date(Date.now() - ago * 864e5).toISOString(); });
  return { code: c.code, amount: c.amount, key, sub: JSON.parse(Buffer.from(key.split(".")[0], "base64url")).sub };
}
const paidBack = code => rec("pay:mock:" + code).cancelled;

// ------------------------------------------------------------ 제9조 제1항: 7 days, also after use
let b = await buy("yearly", "once");
ok((await j("/check?id=" + rec("pay:p:" + b.code).keyId)).revoked === false && (await j("/pay/subscription", { key: b.key })).http === 200, "the key is registered and in use");
let r = await adm("/pay/refund", { payment: b.code, rule: "withdrawal" });
ok(r.ok && r.refunded === b.amount && paidBack(b.code) === b.amount, "the server works out the whole amount; nothing about use is asked");
b = await buy("yearly", "once", 7);
ok((await adm("/pay/refund", { payment: b.code, rule: "withdrawal" })).ok, "on the 7th day");
b = await buy("yearly", "once", 8);
eq((await adm("/pay/refund", { payment: b.code, rule: "withdrawal" })).http, 409, "asked on the 8th day");
ok((await adm("/pay/refund", { payment: b.code, rule: "withdrawal", asked: day(-2) })).ok, "asked in time, handled a day late: still the whole amount");
b = await buy("yearly", "once", 3);
for (const asked of [day(1), day(-4), "soon"]) eq((await adm("/pay/refund", { payment: b.code, rule: "withdrawal", asked })).http, 400, "a day that cannot be: " + asked);
kv.set("config:support", JSON.stringify({ ...JSON.parse(SELLER_SET), refundDays: 0 }));
ok((await adm("/pay/refund", { payment: b.code, rule: "withdrawal" })).ok, "a shorter period in the settings never goes below " + LEGAL_WITHDRAW_DAYS);
kv.set("config:support", SELLER_SET);

// ------------------------------------------------------------ 제9조의2 제4항: blocked or removed after the purchase
b = await buy("ultra_yearly", "once", 100);
eq((await adm("/pay/refund", { payment: b.code, rule: "blocked" })).http, 400, "the day of the change is needed");
eq((await adm("/pay/refund", { payment: b.code, rule: "blocked", changed: day(1) })).http, 400, "not a day to come");
eq((await adm("/pay/refund", { payment: b.code, rule: "blocked", changed: day(-101) })).http, 409, "blocked before it was bought");
r = await adm("/pay/refund", { payment: b.code, rule: "blocked", changed: day(-31) });
ok(r.http === 409 && r.error.includes("법이 정한 권리"), "31 days: not by this rule, and the seller is told the rest still applies");
eq((await adm("/pay/refund", { payment: b.code, rule: "blocked", changed: day(-30), amount: 100 })).http, 409, "never a smaller amount");
eq(paidBack(b.code), 0, "nothing was paid back yet");
r = await adm("/pay/refund", { payment: b.code, rule: "blocked", changed: day(-30) });
ok(r.ok && r.refunded === b.amount && paidBack(b.code) === b.amount, "within 30 days: everything paid for the period");
b = await buy("yearly", "once", 200);
ok((await adm("/pay/refund", { payment: b.code, rule: "blocked", changed: day(-40), asked: day(-15) })).ok, "asked in time, handled later");
// a subscription: the period running now, and no charge after it
b = await buy("monthly", "sub");
await cron(Date.parse(rec("pay:s:" + b.sub).periodEnd) + 60e3);
const s = rec("pay:s:" + b.sub), now = s.payments.at(-1);
eq(s.cycle, 2, "renewed once");
r = await adm("/pay/refund", { payment: b.code, rule: "blocked", changed: day(0) });
ok(r.http === 409 && r.error.includes(now), "a period that is over is not the current one; the right payment is named");
r = await adm("/pay/refund", { payment: now, rule: "blocked", changed: day(0) });
ok(r.ok && paidBack(now) === 2900 && paidBack(b.code) === 0, "the current period in full");
eq([rec("pay:s:" + b.sub).status, rec("pay:s:" + b.sub).next], ["refunded", ""], "and the renewals end");
await cron(Date.parse(s.periodEnd) + 60e3);
eq(rec("pay:s:" + b.sub).cycle, 2, "nothing is charged any more");

// ------------------------------------------------------------ every text says the same
const read = p => readFileSync(new URL(p, import.meta.url), "utf8").replace(/\r\n/g, "\n"), eula = read("../../app/SystemBoost.App/Assets/eula.txt");
const art = t => eula.slice(eula.indexOf("\n## " + t), eula.indexOf("\n## ", eula.indexOf("\n## " + t) + 5));
ok(/^1\. .*7일 이내.*쓴 뒤에도 같습니다.*모두 돌려줍니다/m.test(art("제9조 ")), "the agreement, Article 9(1)");
ok(/^4\. .*막거나 없앤 경우.*30일 안에.*모두.*3영업일/m.test(art("제9조의2")), "the agreement, Article 9-2(4)");
eq([REFUND_RULES.withdrawal, REFUND_RULES.blocked], [{ article: "제9조 제1항", full: true }, { article: "제9조의2 제4항", full: true }], "the rules name their articles");
ok(ARTICLE_9.ko.items[0].includes("쓴 뒤에도"), "/help quotes it");
ok(REFUND_REASONS.some(x => x.id === "blocked"), "the buyer can give the reason");
const admin = read("admin/admin.html");
for (const w of ['blocked: ["제9조의2 제4항', '["withdrawal", "blocked", "defect"].includes', 'id="rfChanged"', 'id="rfAsked"']) ok(admin.includes(w), "the dashboard: " + w);
// (the kept earlier text eula-2026-12-05.txt and the release notes are history and stay as they were)
for (const f of ["../../app/SystemBoost.App/Assets/eula.txt", "src/support.js", "src/help_page.js", "src/purchase_note.js", "admin/admin.html", "privacy/privacy.ko.md"])
  ok(!/청약철회가 제한|쓰기 시작하면[^.]*제한/.test(read(f)), f + " still says that using the key limits a withdrawal");
ok(art("제6조의2").includes("단, 판매자의 고의나 과실로 생긴 손해와 법이 보장하는 사용자의 권리는 예외로 합니다."), "Article 6-2(3), the sentence the app quotes");
ok(!/중대한 과실/.test(eula), "no exception for gross negligence only");

// ------------------------------------------------------------ /renew: nothing for a blocked key
const { pathname } = new URL("https://x/renew");
b = await buy("monthly", "sub");
eq((await j(pathname, { sub: b.sub, key: b.key })).key, b.key, "the holder gets the subscription's newest key");
const id = rec("pay:p:" + b.code).keyId;
kv.set("revoked:" + id, "x");                       // blocked: only the mark (an older server, another data centre)
eq([(await j(pathname, { sub: b.sub, key: b.key })).status, (await j(pathname, { sub: b.sub, key: b.key })).key], ["inactive", undefined], "the block mark alone is enough");
kv.delete("revoked:" + id); md.get("lic:" + id).revoked = "x";   // only the record says so
eq((await j(pathname, { sub: b.sub, key: b.key })).key, undefined, "the record alone is enough");
md.get("lic:" + id).revoked = "";
eq((await j(pathname, { sub: b.sub, key: b.key })).key, b.key, "unblocked: again");
console.log(`refund rule tests passed (${n} checks)`);
