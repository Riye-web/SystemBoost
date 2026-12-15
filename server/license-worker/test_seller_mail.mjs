// 0.9.3: the seller's mail alert (src/seller_mail.js). Off by default; on, each kind (새 문의, 입금 확인 요청, 환불 요청,
// 계정 복구 요청) sends one mail with no buyer data; a kind can be turned off; at most SELLER_MAIL.hour mails an hour,
// then one summary; a failing Resend never fails the buyer's request; the address never reaches a log or the audit log;
// the settings and the test button are for the dashboard only. Global fetch is a fake: nothing leaves this machine.
//   node test_seller_mail.mjs
import assert from "node:assert/strict";
import { generateKeyPairSync } from "node:crypto";
import { SELLER_SET } from "./fake_seller.mjs";
import { fakeStats } from "./fake_stats.mjs";
import worker from "./src/index.js";
import { accounts } from "./src/accounts.js";
import { mailOn } from "./src/mail.js";
import { SELLER_MAIL, _forgetSellerMail, renderSellerMail } from "./src/seller_mail.js";
import { _forgetMemory } from "./src/support.js";
import { _forgetIpLimits } from "./src/iplimit.js";

const kv = new Map(), md = new Map();
kv.set("config:support", SELLER_SET);
kv.set("config:pay_urls", JSON.stringify({ yearly: "https://pay.example/yearly", ultra_monthly: "https://pay.example/um" }));
const OWNER = "owner.alerts@example.org";                 // the seller's own address (made up)
const RESEND_KEY = "re_" + "test_only_not_a_key";
const HOOK = "https://discord.com/api/webhooks/" + "4242" + "/test-only-not-a-real-token";
const env = {
  LICENSES: {
    get: async k => kv.get(k) ?? null,
    getWithMetadata: async k => ({ value: kv.get(k) ?? null, metadata: md.get(k) ?? null }),
    put: async (k, v, o) => { kv.set(k, v); md.set(k, o?.metadata ?? null); },
    delete: async k => { kv.delete(k); md.delete(k); },
    list: async ({ prefix, limit = 1000 }) => ({ keys: [...kv.keys()].filter(k => k.startsWith(prefix)).sort().slice(0, limit).map(name => ({ name, metadata: md.get(name) })), list_complete: true }),
  },
  LICENSE_PRIVATE_KEY: generateKeyPairSync("ec", { namedCurve: "P-256" }).privateKey.export({ type: "pkcs8", format: "pem" }),
  ADMIN_TOKEN: "T".repeat(32),
  SALES_MODE: "test",
  ACCOUNTS_V2_FROM: "2026-01-01T00:00:00+09:00",
  SUPABASE_URL: "https://project.supabase.example", SUPABASE_SECRET_KEY: "sb_secret_test",
  RESEND_API_KEY: RESEND_KEY,
  SELLER_MAIL_FROM: "SystemBoost <onboarding@resend.dev>",   // no MAIL_FROM: buyer mail stays off
};
let st = fakeStats();
env.STATS = st.binding;
const fresh = () => { st = fakeStats(); env.STATS = st.binding; _forgetSellerMail(); _forgetMemory(); _forgetIpLimits(); };

// ---- fake network: Resend, Discord, Supabase
const mails = [], discord = [];
let resendAnswer = () => Response.json({ id: "m1" });
let recoveryAnswer = { sent: true, mail: null, due: Date.now() + 72 * 36e5 };
globalThis.fetch = async (url, init = {}) => {
  url = String(url);
  if (url === "https://api.resend.com/emails") { mails.push({ init, body: JSON.parse(init.body) }); return resendAnswer(); }
  if (url === HOOK) { discord.push(JSON.parse(init.body)); return new Response(null, { status: 204 }); }
  if (url.startsWith(env.SUPABASE_URL)) {
    const b = JSON.parse(init.body);
    if (b.action === "recovery_request") return Response.json(recoveryAnswer);
    return Response.json({});
  }
  throw new Error("unexpected fetch " + url);
};
// every log line, to check the address and the key never show up
const logs = [];
const log0 = console.log;
console.log = (...a) => { logs.push(a.map(String).join(" ")); };

const pending = [];
const ctx = { waitUntil: p => { pending.push(Promise.resolve(p).catch(() => {})); } };
const settle = async () => { while (pending.length) await pending.shift(); };
let ipN = 0;
const call = (path, init = {}, c = ctx) => worker.fetch(new Request("https://lic.example" + path, { ...init, headers: { "CF-Connecting-IP": "10.9." + (++ipN % 250) + "." + (ipN >> 8), ...(init.headers || {}) } }), env, c);
const j = async (path, init, c) => { const r = await call(path, init, c); return { http: r.status, ...(await r.json()) }; };
const post = (path, body, c) => j(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) }, c);
const adm = (path, body, token = env.ADMIN_TOKEN) => j("/admin/api" + path, { method: body ? "POST" : "GET", headers: { Authorization: "Bearer " + token, "Content-Type": "application/json" }, body: body ? JSON.stringify(body) : undefined });
const order = async plan => (await j(`/order?plan=${plan}&method=manual`, { method: "POST" })).code;
const PAYER = "김입금", MEMO = "국민은행 49,900원", BUYER = "buyer.person@example.com", TEXT = "프레임 생성이 켜지지 않아요 010-1111-2222", SUBJ = "프레임 질문";
const paid = (code, c) => post("/order/paid", { code, payer: PAYER, msg: MEMO, email: BUYER }, c);
const ticket = (over = {}, c) => post("/support/ticket", { cat: "howto", subject: SUBJ, text: TEXT, contact: BUYER, consent: true, ...over }, c);
const recovery = () => accounts(env, "recovery_request", { login: BUYER, ip: "10.1.2.3", contact: "010-0000-0000", order: "sb-abcd-efgh", paidOn: "2026-11-01", amount: "9,900원", card4: "1234", depositor: PAYER, message: "폰을 잃어버렸어요" }, ctx);
const noBuyerData = m => {
  const all = m.body.subject + "\n" + m.body.text + "\n" + m.body.html;
  for (const s of [PAYER, MEMO, BUYER, TEXT, SUBJ, "010-", "10.9.", "buyer", "김"]) assert.ok(!all.includes(s), "no " + s + " in " + m.body.subject);
  assert.deepEqual(m.body.to, [OWNER]);
  assert.equal(m.body.from, env.SELLER_MAIL_FROM);
  assert.equal(m.init.headers.Authorization, "Bearer " + RESEND_KEY);
};
const save = b => adm("/seller-mail", b);

// 1. off by default: nothing is sent for any kind, and the requests work as before
assert.equal(mailOn(env), false, "SELLER_MAIL_FROM alone leaves buyer mail off");
let g = await adm("/seller-mail");
assert.equal(g.http, 200);
assert.deepEqual(g.config, { on: false, to: "", kinds: { ticket: true, deposit: true, refund: true, recovery: true } });
assert.equal(g.ready, true);
const A = await order("yearly");
assert.equal((await paid(A)).status, "paid");
assert.equal((await ticket()).http, 201);
assert.equal((await ticket({ cat: "refund", order: A, refund: { reason: "change_mind" } })).http, 201);
assert.deepEqual(await recovery(), { sent: true });
await settle();
assert.equal(mails.length, 0, "off by default: no mail");

// 2. admin only: no token, a wrong token -> 401 for read, save and test
for (const [path, body] of [["/seller-mail"], ["/seller-mail", { on: true, to: OWNER }], ["/seller-mail/test", {}]]) {
  const r = await call("/admin/api" + path, { method: body ? "POST" : "GET", headers: { "Content-Type": "application/json" }, body: body ? JSON.stringify(body) : undefined });
  assert.equal(r.status, 401, path);
  assert.equal((await adm(path, body, "W".repeat(32))).http, 401, path);
}
assert.equal(kv.get(SELLER_MAIL.key), undefined, "nothing saved by a stranger");
// validation
assert.equal((await save({ on: true, to: "" })).http, 400);
assert.equal((await save({ on: true, to: "not-an-address" })).http, 400);
assert.equal((await adm("/seller-mail/test", {})).http, 400, "test before an address is saved");

// 3. on: each kind sends exactly one mail, with no buyer data
fresh();
g = await save({ on: true, to: OWNER });
assert.equal(g.http, 200);
assert.equal(g.config.on, true);
assert.equal(JSON.parse(kv.get(SELLER_MAIL.key)).panel, "https://lic.example", "the dashboard's origin, for the link");
const audits = st.rows("SELECT * FROM audit_log");
assert.ok(audits.some(r => r.action === "판매자 메일 알림"), "saving is in the audit log");
assert.ok(!JSON.stringify(audits).includes(OWNER) && !JSON.stringify(audits).includes("owner.alerts"), "never the address in the audit log");

const t1 = await ticket();
await settle();
assert.equal(mails.length, 1);
assert.equal(mails[0].body.subject, "[SystemBoost] 새 문의 " + t1.id);
assert.ok(mails[0].body.text.includes(t1.id) && mails[0].body.text.includes("(한국 시간)") && mails[0].body.text.includes("https://lic.example/admin"));
assert.ok(mails[0].body.html.includes("#FF7A1A"));
noBuyerData(mails[0]);

const B = await order("yearly");
assert.equal((await paid(B)).status, "paid");
await settle();
assert.equal(mails.length, 2);
assert.equal(mails[1].body.subject, "[SystemBoost] 입금 확인 요청 " + B);
noBuyerData(mails[1]);
// the 입금 확인 ticket for the same order is the same request: no second mail; a repeated "I paid" neither
assert.equal((await ticket({ cat: "deposit", order: B })).http, 201);
assert.equal((await post("/order/paid", { code: B, payer: PAYER + "2", msg: MEMO })).status, "paid");
await settle();
assert.equal(mails.length, 2, "one mail per deposit");

const t3 = await ticket({ cat: "refund", order: B, refund: { reason: "change_mind" } });
await settle();
assert.equal(mails.length, 3);
assert.equal(mails[2].body.subject, "[SystemBoost] 환불 요청 " + t3.id);
noBuyerData(mails[2]);

assert.deepEqual(await recovery(), { sent: true });
await settle();
assert.equal(mails.length, 4);
assert.match(mails[3].body.subject, /^\[SystemBoost\] 계정 복구 요청 [0-9a-f]{12}$/);
noBuyerData(mails[3]);
// a request for an unknown name (no "due" back): no mail, so the mail tells nothing the reply does not
recoveryAnswer = { sent: true };
assert.deepEqual(await recovery(), { sent: true });
await settle();
assert.equal(mails.length, 4);
recoveryAnswer = { sent: true, mail: null, due: Date.now() + 72 * 36e5 };

// a deposit ticket on its own (no "I paid" before) mails once, with the ticket number
const C = await order("yearly");
const t4 = await ticket({ cat: "deposit", order: C });
await settle();
assert.equal(mails.length, 5);
assert.equal(mails[4].body.subject, "[SystemBoost] 입금 확인 요청 " + C);
assert.ok(mails[4].body.text.includes(t4.id));
noBuyerData(mails[4]);

// 4. per-kind off
fresh();
mails.length = 0;
assert.equal((await save({ on: true, to: OWNER, kinds: { ticket: false, deposit: true, refund: true, recovery: false } })).http, 200);
await ticket();
await recovery();
await settle();
assert.equal(mails.length, 0, "새 문의 and 계정 복구 off");
await ticket({ cat: "refund", order: B, refund: { reason: "change_mind" } });
await settle();
assert.equal(mails.length, 1, "환불 요청 still on");
// turned off as a whole: nothing
assert.equal((await save({ on: false, to: OWNER })).http, 200);
await ticket({ cat: "refund", order: B, refund: { reason: "change_mind" } });
await paid(await order("yearly"));
await settle();
assert.equal(mails.length, 1);

// 5. at most SELLER_MAIL.hour an hour, then one summary, then nothing (no KV write for the counting)
fresh();
mails.length = 0;
await save({ on: true, to: OWNER });
const kvBefore = kv.size;
const ids = [];
for (let i = 0; i < SELLER_MAIL.hour + 3; i++) ids.push((await ticket()).id);
await settle();
assert.equal(mails.length, SELLER_MAIL.hour + 1, "5 mails and one summary");
assert.ok(mails.slice(0, SELLER_MAIL.hour).every((m, i) => m.body.subject.endsWith(ids[i])));
assert.match(mails[SELLER_MAIL.hour].body.subject, /그만 보내요/);
noBuyerData(mails[SELLER_MAIL.hour]);
assert.equal(kv.size - kvBefore, ids.length, "only the tickets themselves were written");
// the same while the Stats object is down (this isolate's memory counts)
fresh();
mails.length = 0;
st.down = true;
for (let i = 0; i < SELLER_MAIL.hour + 2; i++) assert.equal((await ticket()).http, 201);
await settle();
assert.equal(mails.length, SELLER_MAIL.hour + 1);
st.down = false;

// 6. Resend failing, refusing or slow to fail: the buyer's request still succeeds
for (const answer of [() => { throw new Error("network down"); }, () => new Response("no", { status: 500 }), () => new Response("{}", { status: 403 })]) {
  fresh();
  resendAnswer = answer;
  const r = await ticket();
  const o = await order("yearly"), p = await paid(o);
  await settle();
  assert.equal(r.http, 201);
  assert.deepEqual([p.http, p.status], [200, "paid"]);
  // and without ctx (the mail is awaited, still nothing thrown)
  assert.equal((await ticket({}, null)).http, 201);
}
resendAnswer = () => Response.json({ id: "m1" });

// 7. next to the Discord alert: both go out for one "I paid"
fresh();
mails.length = 0;
env.ADMIN_ALERT_WEBHOOK = HOOK;
const D = await order("yearly");
await paid(D);
await settle();
assert.equal(mails.length, 1);
assert.equal(discord.length, 1);
assert.ok(discord[0].content.includes(D));
delete env.ADMIN_ALERT_WEBHOOK;

// 8. the test button: one mail, at most SELLER_MAIL.testHour an hour; plain words when sending is not set up
fresh();
mails.length = 0;
assert.deepEqual(await adm("/seller-mail/test", {}), { http: 200, ok: true });
assert.equal(mails.length, 1);
assert.equal(mails[0].body.subject, "[SystemBoost] 시험 메일이에요");
assert.deepEqual(mails[0].body.to, [OWNER]);
for (let i = 1; i < SELLER_MAIL.testHour; i++) assert.equal((await adm("/seller-mail/test", {})).http, 200);
assert.equal((await adm("/seller-mail/test", {})).http, 429);
fresh();
resendAnswer = () => new Response("{}", { status: 403 });
const bad = await adm("/seller-mail/test", {});
assert.equal(bad.http, 502);
assert.match(bad.error, /상태 403/);
resendAnswer = () => Response.json({ id: "m1" });
const key = env.RESEND_API_KEY;
delete env.RESEND_API_KEY;
const off = await adm("/seller-mail/test", {});
assert.equal(off.http, 503);
assert.match(off.error, /RESEND_API_KEY/);
assert.equal((await adm("/seller-mail")).ready, false, "the card says it cannot send yet");
// on but not ready: nothing sent, nothing fails
mails.length = 0;
assert.equal((await ticket()).http, 201);
await settle();
assert.equal(mails.length, 0);
env.RESEND_API_KEY = key;
// MAIL_FROM alone is a sender too
delete env.SELLER_MAIL_FROM;
env.MAIL_FROM = "SystemBoost <no-reply@mail.example.org>";
assert.equal((await adm("/seller-mail")).ready, true);

// 9. what the mails look like (no ref data beyond the number; ids that are not ours are dropped)
const m = renderSellerMail("ticket", { ticket: "T-ABCD-EFGH" }, Date.UTC(2026, 11, 15, 5, 5), "https://lic.example");
assert.equal(m.subject, "[SystemBoost] 새 문의 T-ABCD-EFGH");
assert.ok(m.text.includes("2026년 12월 15일 14:05 (한국 시간)"));

// 10. never the address or the key in a log line
console.log = log0;
const joined = logs.join("\n");
assert.ok(logs.some(l => /^seller mail (ticket|deposit|refund|recovery|summary|test) (sent|failed)$/.test(l)), "it logs sent / failed");
for (const s of [OWNER, "owner.alerts", RESEND_KEY, BUYER]) assert.ok(!joined.includes(s), "never " + s + " in a log line");
for (const l of logs.filter(l => l.startsWith("seller mail"))) assert.match(l, /^seller mail \w+ (sent|failed)$/);
console.log("test_seller_mail: all passed");
