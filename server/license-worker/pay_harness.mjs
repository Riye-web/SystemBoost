// Local payment test bench: runs one whole cycle against the Worker in this process, with the mock payment company
// (SALES_MODE "test" + PAY_MOCK "1", the only way the mock answers), fake KV and the Stats object on node:sqlite:
//   purchase -> webhook -> key -> renewal -> failed renewal -> retry -> cancel -> refund
// and prints each step. Nothing leaves this machine (global fetch refuses); production keeps SALES_MODE "off".
//   node pay_harness.mjs            (exit code 1 when a step does not do what it should)
import { generateKeyPairSync } from "node:crypto";
import worker from "./src/index.js";
import { fakeStats } from "./fake_stats.mjs";
import { mockFailNext, mockWebhook } from "./src/pay/providers/mock.js";

globalThis.fetch = async url => { throw new Error("no network in the bench: " + url); };
const kv = new Map(), md = new Map();
const env = {
  LICENSES: {
    get: async k => kv.get(k) ?? null, getWithMetadata: async k => ({ value: kv.get(k) ?? null, metadata: md.get(k) ?? null }),
    put: async (k, v, o) => { kv.set(k, v); md.set(k, o?.metadata ?? null); }, delete: async k => { kv.delete(k); md.delete(k); },
    list: async ({ prefix }) => ({ keys: [...kv.keys()].filter(k => k.startsWith(prefix)).sort().map(name => ({ name, metadata: md.get(name) })), list_complete: true }),
  },
  STATS: fakeStats().binding,
  LICENSE_PRIVATE_KEY: generateKeyPairSync("ec", { namedCurve: "P-256" }).privateKey.export({ type: "pkcs8", format: "pem" }),
  ADMIN_TOKEN: "bench-admin-token-0123456789",
  PUBLIC_URL: "https://bench.local",
  SALES_MODE: "test",
  PAY_MOCK: "1",
};
let ip = 0, bad = 0;
const call = (path, init = {}) => worker.fetch(new Request("https://bench.local" + path, { ...init, headers: { "CF-Connecting-IP": "10.5.0." + (++ip & 255), ...(init.headers || {}) } }), env, { waitUntil() {} });
const post = async (path, b, h = {}) => { const r = await call(path, { method: "POST", headers: { "Content-Type": "application/json", ...h }, body: JSON.stringify(b) }); return { http: r.status, ...(await r.json()) }; };
const adm = (path, b) => post("/admin/api" + path, b, { Authorization: "Bearer " + env.ADMIN_TOKEN });
const cron = async at => { const w = []; await worker.scheduled({ scheduledTime: at }, env, { waitUntil: p => w.push(p) }); await Promise.allSettled(w); };
const sub = id => JSON.parse(kv.get("pay:s:" + id));
const step = (name, good, detail = "") => { if (!good) bad++; console.log((good ? "ok   " : "FAIL ") + name + (detail ? "  — " + detail : "")); };
const payloadOf = key => JSON.parse(Buffer.from(key.split(".")[0], "base64url"));

// 1. purchase: the app asks for a checkout (a plan, never an amount), the buyer pays on the company's page
const c = await post("/pay/checkout", { plan: "ultra_monthly", kind: "sub", idem: "bench-click-000000000001" });
step("checkout", c.http === 200 && c.amount === 8900, `${c.code} · ${c.amount}원 · ${c.url}`);
const act = await post("/pay/mock/act", { code: c.code, outcome: "pay" });
const u = new URL(act.url);
// 2. webhook: the company's signed "paid" message (here before the buyer's redirect lands)
const h = await mockWebhook(env, { type: "Transaction.Paid", data: { paymentId: c.code, storeId: "mock" } });
const w0 = await call("/pay/webhook/mock", { method: "POST", headers: h.headers, body: h.raw });
step("webhook before the card was charged", w0.status === 200, "nothing to apply yet: the first charge follows the card registration");
const back = await call(u.pathname + u.search);
step("redirect back -> card registered, first period charged", back.status === 302, back.headers.get("location"));
// 3. key: the app polling /claim gets it
const cl = await post("/claim", { session: c.code });
const key1 = cl.key, id = payloadOf(key1).sub;
step("key issued", cl.status === "ready" && /^9\d{18}$/.test(id), `subscription ${id}, tier ${payloadOf(key1).plan}`);
const w1 = await call("/pay/webhook/mock", { method: "POST", headers: h.headers, body: h.raw });
step("the same webhook again", (await w1.json()).ignored === "repeat", "replay ignored");
let v = await post("/pay/subscription", { key: key1 });
step("status for the app", v.subscription?.status === "active", `next ${v.subscription.next.date} · ${v.subscription.next.amount}원 · notice from ${v.subscription.next.noticeFrom}`);
// 4. renewal: the hourly cron at the charge date
await cron(Date.parse(v.subscription.next.date) + 60e3);
const key2 = kv.get("sub:" + id);
step("renewal", key2 && key2 !== key1 && sub(id).cycle === 2, `cycle 2, period to ${sub(id).periodEnd}`);
step("the app's /renew gets the new key", (await post("/renew", { sub: id, key: key1 })).key === key2);
// 5. failure, retry and grace
await mockFailNext(env, 1);
const due = Date.parse(sub(id).next);
await cron(due + 60e3);
step("renewal declined", sub(id).status === "past_due", `retry at ${sub(id).next}, the key keeps working through its grace days`);
await cron(Date.parse(sub(id).next) + 60e3);
step("retry paid", sub(id).status === "active" && sub(id).cycle === 3);
// 6. cancel (the buyer, self-service)
const x = await post("/pay/cancel", { key: kv.get("sub:" + id) });
step("cancel", x.ok, `runs to ${x.cancelAt}`);
await cron(Date.parse(x.cancelAt) + 60e3);
step("no charge after the cancel", sub(id).cycle === 3 && sub(id).status === "cancelled");
// 7. refund of the last payment: 제9조의2 has no fixed amount, so the seller types it
const pay = sub(id).payments.at(-1);
const r1 = await adm("/pay/refund", { payment: pay, rule: "midterm" });
step("refund without an amount (제9조의2)", r1.http === 400, r1.error);
const r2 = await adm("/pay/refund", { payment: pay, rule: "midterm", amount: 4000, reason: "bench" });
step("partial refund", r2.ok && r2.left === 4900, `refunded ${r2.refunded}원`);
step("refund twice", (await adm("/pay/refund", { payment: pay, rule: "midterm", amount: 4900 })).ok === true &&
     (await adm("/pay/refund", { payment: pay, rule: "midterm", amount: 1 })).http === 409, "the rest once, then nothing left");
step("keys blocked", (await post("/renew", { sub: id, key: key1 })).status === "inactive");
const hist = await post("/pay/history", { key: key1 });
for (const i of hist.items) console.log(`      ${i.at}  ${i.id}  ${i.planName}  ${i.amount}원  ${i.status}${i.refunded ? " (환불 " + i.refunded + "원)" : ""}`);
console.log(bad ? `\n${bad} step(s) failed` : "\nwhole cycle ok");
process.exit(bad ? 1 : 0);
