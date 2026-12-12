// The payment layer under random interleavings: renewals, cancellations, refunds, webhooks and reloads of the return
// page, run one after the other and at the same time, while KV shows old copies, the counter object is away and
// answers of the payment company are lost. Each seed is one buyer story; at the end (everything reachable again, the
// hourly run and the company's webhooks given time) the money is counted against what was delivered:
//   1. the money the seller keeps is the money of the periods delivered (paid records with a key, less what went back)
//   2. one charge per period at most (per subscription cycle, and one subscription per checkout)
//   3. nothing is refunded twice (the server's record and the company's books agree, never more than was paid)
//   4. no buyer paid without a key or the money back
//   5. after "cancelled" nothing is charged: no charge starts after the answer, and one already on its way goes back
// The stand-in companies of pay_world.mjs keep the books. Nothing leaves this machine.
//   node test_pay_invariants.mjs [seeds=60] [first seed=1]
import assert from "node:assert/strict";
import { world, out } from "./pay_world.mjs";
import { _forgetIpLimits } from "./src/iplimit.js";
import { _tossSign } from "./src/pay/providers/toss.js";
import { swSign } from "./src/pay/providers/standard_webhooks.js";

const SEEDS = Number(process.argv[2] || 60), FIRST = Number(process.argv[3] || 1);
const mulberry = a => () => { a |= 0; a = a + 0x6D2B79F5 | 0; let t = Math.imul(a ^ a >>> 15, 1 | a); t = t + Math.imul(t ^ t >>> 7, 61 | t) ^ t; return ((t ^ t >>> 14) >>> 0) / 4294967296; };
const pause = ms => new Promise(r => setTimeout(r, ms));

async function story(seed) {
  const R = mulberry(seed), pick = a => a[Math.floor(R() * a.length)], chance = p => R() < p;
  const co = chance(0.7) ? "toss" : "portone";
  const w = world(co);
  _forgetIpLimits();
  // the company's side, logged: every charge (with the moment it started) and every refund
  let seq = 0;
  const charges = [], f0 = globalThis.fetch;
  globalThis.fetch = async (u, i = {}) => {
    const url = String(u), m = i.method || "GET";
    if (m === "POST" && /\/v1\/billing\/bk|\/billing-key$/.test(url)) {
      const b = JSON.parse(i.body || "{}"), pid = co === "toss" ? b.orderId : decodeURIComponent(new URL(url).pathname.split("/")[2]);
      charges.push({ pid, at: ++seq, objectUp: !w.st.down });
    }
    return f0(u, i);
  };
  const log = [], note = s => log.push(s);
  const buyers = [];
  // one or two buyers, each a monthly or yearly subscription
  for (let i = 0; i < (chance(0.5) ? 2 : 1); i++) {
    const b = await w.buy(pick(["monthly", "ultra_monthly", "yearly"]), "sub");
    buyers.push({ ...b, cancelledAt: 0, cancelStrict: false });
  }
  // what can go wrong, switched on and off between steps
  let stale = null;   // KV here shows an old copy of payment records, subscriptions and orders
  const g0 = w.env.LICENSES.get, gm0 = w.env.LICENSES.getWithMetadata;
  w.env.LICENSES.get = async k => stale && /^(pay:[sp]:|ord:)/.test(k) && chance(0.6) ? stale.kv.get(k) ?? null : g0(k);
  w.env.LICENSES.getWithMetadata = async k => stale && /^ord:/.test(k) && chance(0.6) ? { value: stale.kv.get(k) ?? null, metadata: stale.md.get(k) ?? null } : gm0(k);
  const lost = () => { throw new Error("no answer"); };
  let hookN = 0;
  const hook = async pid => {
    if (co !== "toss") {   // PortOne: a signed Standard Webhooks message
      const raw = JSON.stringify({ type: "Transaction.Paid", data: { paymentId: pid, storeId: "store-made-up" } }), id = "msg_" + seed + "_" + ++hookN, ts = String(Math.floor(Date.now() / 1000));
      await w.call("/pay/webhook/portone", { method: "POST", body: raw, headers: { "webhook-id": id, "webhook-timestamp": ts, "webhook-signature": await swSign(w.env.PORTONE_WEBHOOK_SECRET, id, ts, raw) } });
      return;
    }
    const raw = JSON.stringify({ eventType: "PAYMENT_STATUS_CHANGED", data: { paymentKey: "pk_" + pid, orderId: pid } }), at = new Date().toISOString();
    await w.call("/pay/webhook/toss", { method: "POST", body: raw, headers: { "tosspayments-webhook-signature": await _tossSign("made-up-hook", raw, at), "tosspayments-webhook-transmission-time": at } });
  };
  const subOf = b => w.rec("pay:s:" + b.sub);
  let clock = Date.now();   // the hourly run's time, moving on
  const ops = {
    renew: async () => { const s = subOf(pick(buyers)); clock = Math.max(clock + 3600e3, Date.parse(s.next || s.periodEnd || 0) + 60e3 || clock); note("cron"); await w.cron(clock); },
    hour: async () => { clock += 3600e3 * (1 + Math.floor(R() * 30)); note("hour"); await w.cron(clock); },
    cancel: async () => {
      const b = pick(buyers), strict = !w.st.down && !stale;
      note("cancel " + b.sub);
      const r = await w.post("/pay/cancel", { key: b.key });
      if (r.ok && !b.cancelledAt) { b.cancelledAt = ++seq; b.cancelStrict = strict; }
    },
    refund: async () => {
      const b = pick(buyers), ids = subOf(b)?.payments || [];
      if (!ids.length) return;
      const pid = pick(ids), rule = pick(["withdrawal", "blocked", "midterm", "seller_fault"]);
      const body = { payment: pid, rule, ...(rule === "blocked" ? { changed: new Date(Date.now() + 9 * 36e5).toISOString().slice(0, 10) } : {}),
                     ...(rule === "midterm" || rule === "seller_fault" ? { amount: 1 + Math.floor(R() * 1500) } : {}) };
      note("refund " + pid + " " + rule);
      await w.adm("/pay/refund", body);
    },
    webhook: async () => { const b = pick(buyers), ids = [...(subOf(b)?.payments || []), b.code, `R${b.sub}-${(subOf(b)?.cycle || 1) + 1}-0`]; const pid = pick(ids); note("hook " + pid); await hook(pid); },
    reload: async () => { const b = pick(buyers); note("reload " + b.code); await w.call(w.back({ code: b.code, amount: 0 }, "sub")); },
  };
  const names = Object.keys(ops);
  const steps = 6 + Math.floor(R() * 10);
  for (let i = 0; i < steps; i++) {
    if (chance(0.5)) w.later();   // ten minutes pass between these steps: what died with its Worker has run out
    // the trouble of this step
    stale = chance(0.25) ? { kv: new Map(w.kv), md: new Map(w.md) } : null;
    const lose = chance(0.3) ? pick(["charge", "refund", "look"]) : null;
    w.ctl.fault = lose ? k => k === lose && chance(0.5) ? (chance(0.5) ? { after: lost } : { before: () => out({}, 500) }) : null : null;
    const outage = chance(0.2);
    if (outage && chance(0.5)) w.st.down = true;
    else if (outage) w.ctl.atCharge = async () => { w.st.down = true; await pause(20); };
    // one to three things at once
    const now = Array.from({ length: 1 + Math.floor(R() * 3) }, () => pick(names));
    await Promise.all(now.map(async (n, k) => { await pause(Math.floor(R() * 30) * k); try { await ops[n](); } catch (e) { note("threw " + n + ": " + e.message); } }));
    w.st.down = false; w.ctl.atCharge = null;
    if (outage && chance(0.5)) { await pause(5); w.st.down = false; }
  }
  // everything reachable again: the company sends its webhooks, the hourly run does what is left
  stale = null; w.ctl.fault = null; w.ctl.atCharge = null; w.st.down = false;
  for (let i = 0; i < 4; i++) {
    w.later();
    for (const p of w.books.values()) await hook(p.id);
    for (const b of buyers) if (subOf(b)?.status === "pending" || !w.kv.has("session:" + b.code)) await w.call(w.back({ code: b.code, amount: 0 }, "sub"));
    for (let h = 0; h < 6; h++) { clock += 3600e3; await w.cron(clock); }
  }
  // stop the renewals so nothing is in flight while counting (the cancelled ones stay as they are)
  for (const b of buyers) if (["active", "past_due"].includes(subOf(b)?.status)) await w.adm("/pay/cancel", { sub: b.sub, why: "end of the test" });
  for (let h = 0; h < 3; h++) { w.later(); clock += 3600e3; await w.cron(clock); }
  globalThis.fetch = f0;

  // ---------------------------------------------------------------- the books against the records
  const ctx = () => `seed ${seed} (${co}): ${log.join(" | ")}` + (process.env.PAY_DEBUG ? "\n" + JSON.stringify(w.audit().map(a => a.action + ": " + a.detail), null, 1) + "\n" + buyers.map(b => JSON.stringify(subOf(b))).join("\n") : "");
  const recs = [...w.kv.keys()].filter(k => k.startsWith("pay:p:")).map(k => w.rec(k));
  const recOf = id => recs.find(r => r.id === id);
  let kept = 0, delivered = 0;
  for (const p of w.books.values()) {
    const net = p.total - p.cancelled, r = recOf(p.id);
    kept += p.status === "paid" ? net : 0;
    assert.ok(p.cancelled <= p.total, "3. never more back than paid: " + p.id + " " + ctx());
    if (p.status !== "paid") continue;
    // 3. the record says what the company says was given back
    if (r) assert.equal(r.refunded || 0, p.cancelled, "3. record and books agree on " + p.id + ": " + JSON.stringify(r) + " " + ctx());
    // 4. paid and not fully given back: a key for it
    if (net > 0) assert.ok(r?.keyId, "4. paid without a key or the money back: " + p.id + " net " + net + " " + JSON.stringify(r) + " " + ctx());
  }
  for (const r of recs) if (r.keyId && ["paid", "partial_cancelled"].includes(r.status)) delivered += r.amount - (r.refunded || 0);
  assert.equal(kept, delivered, "1. money kept = periods delivered " + ctx());
  // 2. one charge per period: per subscription and cycle at most one payment with money kept, and per checkout one subscription
  for (const b of buyers) {
    const per = new Map();
    for (const p of w.books.values()) {
      const m = /^R(9\d{18})-(\d+)-\d$/.exec(p.id);
      if (!m || m[1] !== b.sub || p.status !== "paid" || p.total - p.cancelled <= 0) continue;
      per.set(m[2], (per.get(m[2]) || 0) + 1);
    }
    for (const [cycle, n] of per) assert.equal(n, 1, `2. cycle ${cycle} of ${b.sub} charged ${n} times ` + ctx());
    const subs = [...w.kv.keys()].filter(k => k.startsWith("pay:s:") && w.rec(k).order === b.code);
    assert.equal(subs.length, 1, "2. one subscription per checkout " + ctx());
  }
  // 5. cancelled: no charge started after the answer (the object up), and any that did is given back
  for (const b of buyers) if (b.cancelledAt) for (const c of charges) {
    if (!c.pid.startsWith("R" + b.sub + "-") || c.at < b.cancelledAt) continue;
    const p = w.books.get(c.pid);
    if (b.cancelStrict) assert.fail("5. charged after the buyer was told it is cancelled: " + c.pid + " " + ctx());
    if (p && p.status === "paid") assert.equal(p.total - p.cancelled, 0, "5. a charge after the cancellation was kept: " + c.pid + " " + ctx());
  }
  return { co, ops: log.length, charges: charges.length, refunds: w.ctl.refunds };
}

let ok = 0, fails = 0;
const t0 = Date.now(), seen = { toss: 0, portone: 0, ops: 0, charges: 0, refunds: 0 };
for (let seed = FIRST; seed < FIRST + SEEDS; seed++) {
  try { const r = await story(seed); ok++; seen[r.co]++; seen.ops += r.ops; seen.charges += r.charges; seen.refunds += r.refunds; }
  catch (e) { fails++; console.log("FAIL  seed " + seed + "\n      " + (process.env.PAY_DEBUG ? e.message : String(e.message).split("\n").slice(0, 8).join(" ").slice(0, 3000))); }
}
console.log(`${ok} seeds passed, ${fails} failed (seeds ${FIRST}..${FIRST + SEEDS - 1}; toss ${seen.toss}, portone ${seen.portone}; ${seen.ops} operations, ${seen.charges} charges, ${seen.refunds} refunds; ${Math.round((Date.now() - t0) / 1000)} s)`);
if (fails) process.exit(1);
