// 0.9.3: the bank transfer (src/bank.js) and the seller's mail alert (src/seller_mail.js) together. A bank order's
// "입금했어요" and the 입금 확인 ticket for the same order are one request: the seller gets one mail, also when the buyer
// presses "입금했어요" again. The key mail of 입금 확인 (mail.js kind bank_key) goes to the buyer only and is not a seller
// mail; a double 입금 확인 sends it once. Fake KV, the Stats object on node:sqlite, stand-ins for Supabase and Resend.
// Made-up values only.
//   node test_bank_seller_mail.mjs
import assert from "node:assert/strict";
import { createHash, generateKeyPairSync } from "node:crypto";
import { SELLER_SET } from "./fake_seller.mjs";
import { fakeStats } from "./fake_stats.mjs";
import worker from "./src/index.js";
import { _forgetSellerMail } from "./src/seller_mail.js";

const OWNER = "owner.alerts@example.org", BUYER = "buyer.made-up@example.test";
const ACCT = { name: "테스트은행", number: "000-1111-222233", holder: "테스트예금주" };
const sha = s => createHash("sha256").update(s).digest("hex");
const GOOD = "a".repeat(64);
const mails = [];
const log0 = console.log;
console.log = () => {};
globalThis.fetch = async (url, init) => {
  if (String(url) === "https://api.resend.com/emails") { mails.push(JSON.parse(init.body)); return Response.json({ id: "m" + mails.length }); }
  const { action, b } = JSON.parse(init.body);
  if (action === "me" && b.token === sha(GOOD)) return Response.json({ id: "mtest0000001", email: BUYER, emailVerified: true });
  if (action === "me") return Response.json({ status: 401, error: "session" });
  return Response.json({});
};

const kv = new Map(), md = new Map();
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
  LICENSE_PRIVATE_KEY: generateKeyPairSync("ec", { namedCurve: "P-256" }).privateKey.export({ type: "pkcs8", format: "pem" }),
  ADMIN_TOKEN: TOKEN, PUBLIC_URL: "https://lic.example", SALES_MODE: "off", STATS: fakeStats().binding,
};
kv.set("config:support", SELLER_SET);
_forgetSellerMail();

const pending = [];
const ctx = { waitUntil: p => { pending.push(Promise.resolve(p).catch(() => {})); } };
const settle = async () => { while (pending.length) await pending.shift(); };
let ipN = 0;
const call = (path, init = {}) => worker.fetch(new Request("https://lic.example" + path, { ...init, headers: { "CF-Connecting-IP": "10.8." + (ipN >> 8 & 255) + "." + (++ipN & 255), ...(init.headers || {}) } }), env, ctx);
const j = async (path, init) => { const r = await call(path, init); return { http: r.status, ...(await r.json()) }; };
const post = (path, b, h = {}) => j(path, { method: "POST", headers: { "Content-Type": "application/json", ...h }, body: JSON.stringify(b) });
const adm = (path, body) => j("/admin/api" + path, { method: body ? "POST" : "GET", headers: { Authorization: "Bearer " + TOKEN, "Content-Type": "application/json" }, body: body ? JSON.stringify(body) : undefined });
const toSeller = () => mails.filter(m => JSON.stringify(m.to) === JSON.stringify([OWNER]));
const toBuyer = () => mails.filter(m => JSON.stringify(m.to).includes(BUYER));
let n = 0;
const ok = (c, what) => { assert.ok(c, what); n++; };

assert.equal((await adm("/seller-mail", { on: true, to: OWNER })).http, 200);
assert.equal((await adm("/bank/config", { ...ACCT, on: true })).http, 200);
const o = await j("/order?plan=yearly&method=bank", { method: "POST", headers: { Authorization: "Bearer " + GOOD } });
ok(o.http === 200 && /^SB-/.test(o.code), "a bank order: " + o.http);

// "입금했어요" twice and the 입금 확인 ticket of the same order: one seller mail
ok((await post("/order/paid", { code: o.code })).status === "paid", "입금했어요");
await settle();
ok(toSeller().length === 1 && toSeller()[0].subject === "[SystemBoost] 입금 확인 요청 " + o.code, "one seller mail for the deposit");
ok((await post("/order/paid", { code: o.code, payer: "다시" })).status === "paid", "입금했어요 again");
const t = await post("/support/ticket", { cat: "deposit", order: o.code, subject: "입금했어요", text: "입금 확인 부탁해요", contact: BUYER, consent: true });
ok(t.http === 201, "the 입금 확인 ticket: " + t.http);
await settle();
ok(toSeller().length === 1, "still one seller mail (one request per order)");
ok(!JSON.stringify(toSeller()).includes(ACCT.number) && !JSON.stringify(toSeller()).includes(BUYER), "no account number or buyer address in the seller mail");

// 입금 확인 (twice): the key mail goes to the buyer once, and is not a seller mail
const buyerBefore = toBuyer().length;
ok((await adm("/bank/confirm", { code: o.code })).ok === true, "입금 확인");
await adm("/bank/confirm", { code: o.code });
await settle();
ok(toBuyer().length === buyerBefore + 1, "one key mail to the buyer");
ok(toSeller().length === 1, "입금 확인 sends no seller mail");
ok(toBuyer().every(m => !JSON.stringify(m.to).includes(OWNER)), "buyer mail never goes to the seller's alert address");

console.log = log0;
console.log(`bank + seller mail: ${n} checks passed`);
