// The payment layer when things happen at the same time or an answer is lost: a cancellation or refund while a renewal
// is being charged, answers that say nothing about the card, a refund whose answer never came, payments through a test
// channel or in another currency, reloads of the return page, the counter object down, a key blocked by the seller.
// A stand-in Toss and PortOne that keep their own books (so the test can count the money), fake KV, the real Stats
// class. No real company is called.
//   node test_pay_races.mjs [name]
import assert from "node:assert/strict";
import { _forgetIpLimits } from "./src/iplimit.js";
import { _tossSign } from "./src/pay/providers/toss.js";

import { TOKEN, out, world, kid } from "./pay_world.mjs";

let n = 0;
const fails = [];
const only = process.argv[2] || "";
async function t(name, f) {
  if (only && !name.startsWith(only)) return;
  _forgetIpLimits();
  try { await f(); n++; console.log("ok    " + name); } catch (e) { fails.push(name); console.log("FAIL  " + name + "\n      " + String(e.message).split("\n").slice(0, 14).join(" ")); }
}

for (const co of ["toss", "portone"]) {
  // ------------------------------------------------------------ a cancellation or refund while the renewal is charged
  await t("P1 " + co + ": cancelled during the charge: stays cancelled, the charge is given back", async () => {
    const w = world(co), b = await w.buy("monthly", "sub"), before = w.money(), end = w.rec("pay:s:" + b.sub).periodEnd;
    let answer;
    w.ctl.atCharge = async () => { answer = w.post("/pay/cancel", { key: b.key }); await new Promise(r => setTimeout(r, 300)); };
    await w.cron(w.due(b.sub));
    const a = await answer;
    assert.ok(a.ok && a.cancelAt === end, JSON.stringify(a));
    const s = w.rec("pay:s:" + b.sub);
    assert.deepEqual([s.status, s.next, w.money(), w.ctl.refunds], ["cancelled", "", before, 1], "cancelled, and nothing more was paid");
    assert.equal(s.cancelAt, end, "it runs to the end of the period paid before");
    await w.cron(w.due(b.sub) + 40 * 864e5);
    assert.equal(w.money(), before, "no charge later");
    assert.equal((await w.post("/pay/subscription", { key: b.key })).subscription.status, "cancelled");
    assert.equal(w.kv.has("revoked:" + kid(b.key)), false, "the key of the paid period works on");
  });
  await t("P1 " + co + ": the company cannot give it back at once: tried again every hour, said in the log", async () => {
    const w = world(co), b = await w.buy("monthly", "sub"), before = w.money();
    w.ctl.atCharge = async () => { w.ctl.fault = k => k === "refund" ? { before: () => out({}, 500) } : null; w.post("/pay/cancel", { key: b.key }); await new Promise(r => setTimeout(r, 300)); };
    await w.cron(w.due(b.sub));
    await new Promise(r => setTimeout(r, 500));
    assert.equal(w.rec("pay:s:" + b.sub).status, "cancelled");
    assert.ok(w.money() > before && w.audit().some(x => /돌려주지 못함/.test(x.action)));
    w.ctl.fault = null;
    await w.cron(w.due(b.sub) + 3600e3);
    assert.equal(w.money(), before, "given back by the next run");
    assert.equal(w.rec("pay:s:" + b.sub).refundDue, undefined);
  });
  await t("P1 " + co + ": refunded by the seller during the charge: stays refunded, both payments given back", async () => {
    const w = world(co), b = await w.buy("monthly", "sub");
    let answer;
    w.ctl.atCharge = async () => { answer = w.adm("/pay/refund", { payment: b.code, rule: "withdrawal" }); await new Promise(r => setTimeout(r, 300)); };
    await w.cron(w.due(b.sub));
    const a = await answer;
    assert.ok(a.ok, JSON.stringify(a));
    assert.equal(w.rec("pay:s:" + b.sub).status, "refunded");
    assert.ok(w.kv.has("revoked:" + kid(b.key)));
    const newest = w.rec("pay:s:" + b.sub).keyIds.at(-1);
    assert.ok(w.kv.has("revoked:" + newest), "no key of it works");
    await w.cron(w.due(b.sub) + 60 * 864e5);
    assert.equal(w.rec("pay:s:" + b.sub).status, "refunded");
  });

  // ------------------------------------------------------------ answers that say nothing about the card
  const lost = { "no answer": () => { throw new Error("timeout"); }, "401": () => out({ code: "UNAUTHORIZED_KEY", type: "UNAUTHORIZED" }, 401), "500": () => out({ code: "FAILED_INTERNAL_SYSTEM_PROCESSING" }, 500) };
  for (const [what, r] of Object.entries(lost)) {
    await t(`P2 ${co}: charged but the answer is ${what}: paid once, the key is there`, async () => {
      const w = world(co), b = await w.buy("monthly", "sub"), before = w.money(), due = w.due(b.sub);
      w.ctl.fault = k => k === "charge" ? { after: r } : null;
      await w.cron(due);
      w.ctl.fault = null;
      for (const d of [1, 24, 25, 48]) await w.cron(due + d * 3600e3);
      const s = w.rec("pay:s:" + b.sub);
      assert.deepEqual([w.money() - before, s.status, s.cycle, s.fails], [2900, "active", 2, 0]);
      assert.equal(w.keys(), 2);
    });
    await t(`P2 ${co}: ${what} for three days, nothing charged: no failure is counted, then it goes on`, async () => {
      const w = world(co), b = await w.buy("monthly", "sub"), before = w.money();
      w.ctl.fault = () => ({ before: r });
      for (let d = 0; d < 72; d += 6) await w.cron(w.due(b.sub) + d * 3600e3);
      let s = w.rec("pay:s:" + b.sub);
      assert.deepEqual([s.status, s.fails || 0, w.money()], ["active", 0, before]);
      assert.equal(w.audit().filter(x => /확인하지 못함/.test(x.action)).length, 1, "said once");
      w.ctl.fault = null;
      await w.cron(w.due(b.sub) + 73 * 3600e3);
      s = w.rec("pay:s:" + b.sub);
      assert.deepEqual([s.status, s.cycle, w.money() - before], ["active", 2, 2900]);
    });
  }
  await t(`P2 ${co}: the company says "already paid": looked up, not counted, not charged again`, async () => {
    const w = world(co), b = await w.buy("monthly", "sub"), before = w.money();
    w.books.set(`R${b.sub}-2-0`, { id: `R${b.sub}-2-0`, key: "pk_x", total: 2900, cancelled: 0, status: "paid" });
    await w.cron(w.due(b.sub));
    const s = w.rec("pay:s:" + b.sub);
    assert.deepEqual([s.status, s.cycle, s.fails, w.money() - before], ["active", 2, 0, 2900]);
  });
  await t(`P2 ${co}: the card is refused three times: that still ends it`, async () => {
    const w = world(co), b = await w.buy("monthly", "sub");
    w.ctl.decline = true;
    for (const d of [0, 1, 2]) await w.cron(w.due(b.sub) + d * 864e5);
    assert.equal(w.rec("pay:s:" + b.sub).status, "expired");
  });

  // ------------------------------------------------------------ a refund whose answer is lost
  for (const what of ["no answer", "500"]) await t(`P4 ${co}: a partial refund, ${what}, then again: paid back once`, async () => {
    const w = world(co), b = await w.buy("yearly", "once");
    w.ctl.fault = k => k === "refund" ? { after: lost[what] } : k === "look" && w.ctl.refunds ? { before: lost[what] } : null;
    const a = await w.adm("/pay/refund", { payment: b.code, rule: "midterm", amount: 8000 });
    assert.equal(a.http, 502, JSON.stringify(a));
    w.ctl.fault = null;
    const c = await w.adm("/pay/refund", { payment: b.code, rule: "midterm", amount: 8000 });
    assert.ok(c.ok && c.already, JSON.stringify(c));
    assert.deepEqual([w.books.get(b.code).cancelled, c.refunded, w.rec("pay:p:" + b.code).refunded], [8000, 8000, 8000]);
    assert.ok(w.kv.has("revoked:" + kid(b.key)));
    const more = await w.adm("/pay/refund", { payment: b.code, rule: "midterm", amount: 8000 });
    assert.ok(more.ok && w.books.get(b.code).cancelled === 16000, "a second refund on purpose still works: " + JSON.stringify(more));
  });
  await t(`P4 ${co}: only the answer is lost: one press is enough`, async () => {
    const w = world(co), b = await w.buy("yearly", "once");
    w.ctl.fault = k => k === "refund" ? { after: lost["no answer"] } : null;
    const a = await w.adm("/pay/refund", { payment: b.code, rule: "midterm", amount: 8000 });
    assert.ok(a.ok && a.refunded === 8000 && w.books.get(b.code).cancelled === 8000, JSON.stringify(a));
  });
  await t(`P4 ${co}: the company cannot be asked first: nothing is sent`, async () => {
    const w = world(co), b = await w.buy("yearly", "once");
    w.ctl.fault = k => k === "look" ? { before: lost["500"] } : null;
    const a = await w.adm("/pay/refund", { payment: b.code, rule: "withdrawal" });
    assert.deepEqual([a.http, w.ctl.refunds, w.books.get(b.code).cancelled], [502, 0, 0]);
  });
  await t(`P4 ${co}: a refund made in the company's console is recorded, another amount is not added to it`, async () => {
    const w = world(co), b = await w.buy("yearly", "once");
    w.books.get(b.code).cancelled = 5000;
    const a = await w.adm("/pay/refund", { payment: b.code, rule: "midterm", amount: 8000 });
    assert.deepEqual([a.http, w.books.get(b.code).cancelled, w.rec("pay:p:" + b.code).refunded], [409, 5000, 5000]);
  });

  // ------------------------------------------------------------ the counter object cannot be reached
  await t(`M2 ${co}: redirect and webhook at once while the object is down: no key, "try again", then one key`, async () => {
    const w = world(co), c = await w.post("/pay/checkout", { plan: "yearly", kind: "once" });
    if (co === "portone") w.books.set(c.code, { id: c.code, key: "pk_" + c.code, total: c.amount, cancelled: 0, status: "paid" });
    w.st.down = true;
    const r = await Promise.all([w.call(w.back(c, "once")), w.call(w.back(c, "once")), w.call(w.back(c, "once"))]);
    assert.deepEqual([r.map(x => x.status), w.keys()], [[503, 503, 503], 0]);
    assert.ok((await r[0].text()).includes("새로고침"));
    w.st.down = false;
    const again = await Promise.all([w.call(w.back(c, "once")), w.call(w.back(c, "once"))]);
    assert.ok(again.some(x => x.status === 302) && w.keys() === 1, again.map(x => x.status) + " " + w.keys());
  });
  await t(`M2 ${co}: while it is down nothing is charged or refunded, a cancellation still counts`, async () => {
    const w = world(co), b = await w.buy("monthly", "sub"), before = w.money();
    w.st.down = true;
    await w.cron(w.due(b.sub));
    assert.equal(w.money(), before);
    assert.equal((await w.adm("/pay/refund", { payment: b.code, rule: "withdrawal" })).http, 503);
    const x = await w.post("/pay/cancel", { key: b.key });
    assert.ok(x.ok, JSON.stringify(x));
    w.st.down = false;
    await w.cron(w.due(b.sub) + 3600e3);
    assert.deepEqual([w.rec("pay:s:" + b.sub).status, w.money()], ["cancelled", before]);
  });

  // ------------------------------------------------------------ the return page
  await t(`P6 ${co}: a failing return page reloaded 200 times: no more KV writes, a limit, one line in the log`, async () => {
    const w = world(co), c = await w.post("/pay/checkout", { plan: "yearly", kind: "once" });
    if (co === "portone") w.books.set(c.code, { id: c.code, total: c.amount, cancelled: 0, status: "failed" });
    const bad = co === "toss" ? w.back(c, "once").replace("amount=19900", "amount=1") : w.back(c, "once"), p0 = w.ctl.puts, a0 = w.audit().length;
    for (let i = 0; i < 200; i++) await w.call(bad);
    assert.ok(w.ctl.puts - p0 <= 1 && w.audit().length - a0 <= 1, `${w.ctl.puts - p0} writes, ${w.audit().length - a0} log lines`);
    const same = [];
    for (let i = 0; i < 40; i++) same.push((await w.call(bad, {}, "203.0.113.9")).status);
    assert.ok(same.slice(0, 30).every(s => s !== 429) && same.slice(30).every(s => s === 429), same.join());
  });
  await t(`P6 ${co}: card registrations that are never paid take their writes from the public share`, async () => {
    const w = world(co);
    w.env.PUBLIC_KV_DAY = "50";
    w.ctl.decline = true;
    const codes = [];
    for (let i = 0; i < 49; i++) { const c = await w.post("/pay/checkout", { plan: "monthly", kind: "sub" }); if (c.code) codes.push(c); }
    const p0 = w.ctl.puts;
    for (const c of codes) await w.call(w.back(c, "sub"));
    assert.ok(w.ctl.puts - p0 <= 3, `${w.ctl.puts - p0} writes after the share was used up`);
  });

  // ------------------------------------------------------------ a key the seller blocked
  await t(`P5 ${co}: blocking the key stops the subscription: nothing is charged for a key that does not work`, async () => {
    const w = world(co), b = await w.buy("monthly", "sub"), before = w.money();
    const r = await w.adm("/revoke", { id: kid(b.key), reason: "시험" });
    assert.ok(r.ok && r.cancelled?.ok, JSON.stringify(r));
    await w.cron(w.due(b.sub));
    assert.deepEqual([w.rec("pay:s:" + b.sub).status, w.money(), w.ctl.deletes], ["cancelled", before, 1]);
  });
  await t(`P5 ${co}: a blocked key can still stop a subscription that runs`, async () => {
    const w = world(co), b = await w.buy("monthly", "sub");
    w.kv.set("revoked:" + kid(b.key), "x");   // blocked by an older server, its subscription left running
    assert.equal((await w.post("/pay/subscription", { key: b.key })).subscription.canCancel, true);
    assert.ok((await w.post("/pay/cancel", { key: b.key })).ok);
    assert.equal(w.rec("pay:s:" + b.sub).status, "cancelled");
    assert.equal((await w.post("/pay/cancel", { key: b.key })).http, 403, "nothing left to stop");
  });
  await t(`P5 ${co}: '환불 완료' on a refund request needs the money to be back`, async () => {
    const w = world(co), b = await w.buy("yearly", "once");
    const tk = await w.post("/support/ticket", { cat: "refund", subject: "환불", text: "환불해 주세요", order: b.code, key: b.key, refund: { reason: "change_mind" }, consent: true, lang: "ko" });
    assert.equal(tk.http, 201, JSON.stringify(tk));
    let v = await w.adm("/support/ticket?id=" + tk.id);
    assert.equal(v.ticket.refund.method, "pg", "a payment-company order is not called Lemon Squeezy's or a direct payment");
    const d = await w.adm("/support/refund", { id: tk.id, action: "done" });
    assert.equal(d.http, 409, JSON.stringify(d).slice(0, 200));
    assert.ok(d.error.includes("결제") && !/Lemon/.test(d.error) && d.payment === b.code, d.error);
    assert.deepEqual([w.kv.has("revoked:" + kid(b.key)), w.books.get(b.code).cancelled], [false, 0], "nothing was done");
    assert.ok((await w.adm("/pay/refund", { payment: b.code, rule: "withdrawal" })).ok);
    v = await w.adm("/support/ticket?id=" + tk.id);
    assert.equal(v.ticket.refund.status, "done", "the refund closes the request");
    assert.ok(!/Lemon/.test(v.ticket.messages.at(-1).text), v.ticket.messages.at(-1).text);
    assert.equal(w.money(), 0);
  });
}

// ------------------------------------------------------------ PortOne: what was paid, where and how
const bad = { "a test channel": { channel: { type: "TEST", key: "channel-test" } }, "dollars": { currency: "USD" }, "another store": { store: "store-other" },
              "another channel": { channel: { type: "LIVE", key: "channel-other" } }, "no channel type": { channel: {} } };
for (const [what, o] of Object.entries(bad)) {
  await t(`P3 portone: a one-time payment through ${what} gives no key`, async () => {
    const w = world("portone"), c = await w.post("/pay/checkout", { plan: "yearly", kind: "once" });
    w.books.set(c.code, { id: c.code, key: "pk_" + c.code, total: 19900, cancelled: 0, status: "paid", ...o });
    const r = await w.call(w.back(c, "once"));
    assert.deepEqual([r.status, w.keys(), (await w.post("/claim", { session: c.code })).key], [400, 0, undefined]);
    assert.equal(w.books.get(c.code).cancelled, 19900, "cancelled");
  });
  await t(`P3 portone: a renewal paid through ${what} renews nothing`, async () => {
    const w = world("portone"), b = await w.buy("monthly", "sub"), pid = `R${b.sub}-2-0`;
    w.books.set(pid, { id: pid, key: "pk_" + pid, total: 2900, cancelled: 0, status: "paid", ...o });
    await w.cron(w.due(b.sub));
    assert.deepEqual([w.keys(), w.rec("pay:s:" + b.sub).cycle, w.books.get(pid).cancelled], [1, 1, 2900]);
  });
}
await t("P3 portone: the owner's own test channel gives a test key of a day, never a real one", async () => {
  const w = world("portone"), c = await w.post("/pay/checkout", { plan: "yearly", kind: "once" });
  w.books.set(c.code, { id: c.code, key: "k", total: 19900, cancelled: 0, status: "paid", channel: { type: "TEST", key: "channel-live" } });
  assert.equal((await w.call(w.back(c, "once"))).status, 302);
  const p = JSON.parse(Buffer.from((await w.post("/claim", { session: c.code })).key.split(".")[0], "base64url"));
  assert.ok(p.test === true && Date.parse(p.expires) <= Date.now() + 864e5);
});
await t("P3 toss: a payment in another currency gives no key", async () => {
  const w = world("toss"), c = await w.post("/pay/checkout", { plan: "yearly", kind: "once" });
  w.books.set(c.code, { id: c.code, key: "pk_" + c.code, total: 19900, cancelled: 0, status: "paid", currency: "USD" });
  const r = await w.call(w.back(c, "once"));
  assert.deepEqual([r.status, w.keys(), w.books.get(c.code).cancelled], [400, 0, 19900]);
});
await t("P1 toss: a late webhook for a charge after the end gives the money back, it does not revive the subscription", async () => {
  const w = world("toss"), b = await w.buy("monthly", "sub"), before = w.money(), pid = `R${b.sub}-2-0`;
  assert.ok((await w.post("/pay/cancel", { key: b.key })).ok);
  w.books.set(pid, { id: pid, key: "pk_late", total: 2900, cancelled: 0, status: "paid" });
  const raw = JSON.stringify({ eventType: "PAYMENT_STATUS_CHANGED", data: { paymentKey: "pk_late", orderId: pid } }), at = new Date().toISOString();
  const r = await w.call("/pay/webhook/toss", { method: "POST", body: raw, headers: { "tosspayments-webhook-signature": await _tossSign("made-up-hook", raw, at), "tosspayments-webhook-transmission-time": at } });
  assert.deepEqual([r.status, w.rec("pay:s:" + b.sub).status, w.money(), w.keys()], [200, "cancelled", before, 1]);
});

// ------------------------------------------------------------ money that must not stay with the seller, or go back wrongly
const never = () => new Promise(() => {}), pause = ms => new Promise(r => setTimeout(r, ms));
const tossHook = async (w, pid) => {
  const raw = JSON.stringify({ eventType: "PAYMENT_STATUS_CHANGED", data: { paymentKey: "pk_" + pid, orderId: pid } }), at = new Date().toISOString();
  const r = await w.call("/pay/webhook/toss", { method: "POST", body: raw, headers: { "tosspayments-webhook-signature": await _tossSign("made-up-hook", raw, at), "tosspayments-webhook-transmission-time": at } });
  return r.status;
};
const running = w => [...w.kv.keys()].filter(k => /^pay:s:/.test(k) && ["active", "past_due"].includes(w.rec(k).status)).length;
for (const co of ["toss", "portone"]) {
  await t(`R1 ${co}: the return page reloaded while the first charge's answer was lost: the same subscription goes on, charged once`, async () => {
    const w = world(co), c = await w.post("/pay/checkout", { plan: "ultra_yearly", kind: "sub" });
    w.ctl.fault = k => k === "charge" ? { after: never } : null;   // the browser's first request dies with its Worker
    w.call(w.back(c, "sub")); await pause(200); w.ctl.fault = null;
    assert.equal(w.money(), c.amount, "the card was charged");
    const r = await w.call(w.back(c, "sub"));
    assert.equal(r.status, 302, await r.text());
    assert.deepEqual([w.money(), w.keys(), running(w)], [c.amount, 1, 1], "one charge, one key, one subscription");
    assert.equal((await w.post("/claim", { session: c.code })).status, "ready");
  });
  await t(`R1 ${co}: "reload in a minute" after the object was down: the reload finishes it, charged once`, async () => {
    const w = world(co), c = await w.post("/pay/checkout", { plan: "monthly", kind: "sub" });
    w.ctl.atCharge = async () => { w.st.down = true; };
    const a = await w.call(w.back(c, "sub")); assert.equal(a.status, 503, await a.text()); w.st.down = false;
    const r = await w.call(w.back(c, "sub"));
    assert.equal(r.status, 302, await r.text());
    assert.deepEqual([w.money(), w.keys(), running(w)], [c.amount, 1, 1]);
  });
  await t(`R2 ${co}: a card order cannot be rejected by hand`, async () => {
    const w = world(co), c = await w.post("/pay/checkout", { plan: "yearly", kind: "once" });
    const r = await w.adm("/orders/reject", { code: c.code });
    assert.equal(r.http, 409, JSON.stringify(r));
    assert.equal(w.md.get("ord:" + c.code).status, "requested");
  });
  await t(`R2 ${co}: a payment for an order that was closed (rejected before) is given back`, async () => {
    const w = world(co), c = await w.post("/pay/checkout", { plan: "yearly", kind: "once" });
    w.md.set("ord:" + c.code, { ...w.md.get("ord:" + c.code), status: "rejected", reason: "old" });   // as an older server let it
    w.books.set(c.code, { id: c.code, key: "pk_" + c.code, total: c.amount, cancelled: 0, status: "paid" });
    const r = await w.call(w.back(c, "once"));
    assert.ok(r.status >= 400, "no key page");
    if (co === "toss") assert.equal(await tossHook(w, c.code), 200);
    for (const h of [1, 24]) await w.cron(Date.now() + h * 3600e3);
    assert.deepEqual([w.money(), w.keys()], [0, 0], "the money went back, no key");
    const p = w.rec("pay:p:" + c.code);
    assert.ok(p && p.status === "cancelled" && p.refunded === c.amount, "recorded: " + JSON.stringify(p));
    assert.ok(w.audit().some(a => a.detail.includes(c.code) && /돌려줌/.test(a.action)), "said in the log");
  });
  await t(`R2 ${co}: the closed order's refund fails at first: kept and done later`, async () => {
    const w = world(co), c = await w.post("/pay/checkout", { plan: "yearly", kind: "once" });
    w.md.set("ord:" + c.code, { ...w.md.get("ord:" + c.code), status: "rejected", reason: "old" });
    w.books.set(c.code, { id: c.code, key: "pk_" + c.code, total: c.amount, cancelled: 0, status: "paid" });
    w.ctl.fault = k => k === "refund" ? { before: () => out({}, 500) } : null;
    await w.call(w.back(c, "once"));
    assert.equal(w.money(), c.amount);
    w.ctl.fault = null;
    await w.call(w.back(c, "once"));
    if (co === "toss") await tossHook(w, c.code);
    assert.equal(w.money(), 0, "given back on the next try");
  });
}
await t("R3 toss: an owed refund and one failed KV read in the hourly run: it stays owed and is paid back", async () => {
  const w = world("toss"), b = await w.buy("monthly", "sub"), before = w.money();
  w.ctl.atCharge = async () => { w.ctl.fault = k => k === "refund" ? { before: () => out({}, 500) } : null; w.post("/pay/cancel", { key: b.key }); await pause(300); };
  await w.cron(w.due(b.sub)); await pause(500); w.ctl.fault = null;
  const pid = w.rec("pay:s:" + b.sub).refundDue?.[0];
  assert.ok(pid && w.money() > before, "owed");
  const g = w.env.LICENSES.get; w.env.LICENSES.get = async k => { if (/^pay:p:R/.test(k)) throw new Error("KV GET failed: 500"); return g(k); };
  await w.cron(w.due(b.sub) + 3600e3); w.env.LICENSES.get = g;
  assert.deepEqual(w.rec("pay:s:" + b.sub).refundDue, [pid], "still listed");
  await w.cron(w.due(b.sub) + 2 * 3600e3);
  assert.equal(w.money(), before, "paid back");
  assert.equal(w.rec("pay:s:" + b.sub).refundDue, undefined);
});
await t("R4 toss: the first payment's webhook sees an order without its subscription: 'try again', and the hourly run finishes it", async () => {
  const w = world("toss"), c = await w.post("/pay/checkout", { plan: "monthly", kind: "sub" }), old = [w.kv.get("ord:" + c.code), w.md.get("ord:" + c.code)];
  w.ctl.fault = k => k === "charge" ? { after: never } : null; w.call(w.back(c, "sub")); await pause(200); w.ctl.fault = null;
  const now = [w.kv.get("ord:" + c.code), w.md.get("ord:" + c.code)];
  w.kv.set("ord:" + c.code, old[0]); w.md.set("ord:" + c.code, old[1]);   // KV there: the order as it was before
  assert.equal(await tossHook(w, c.code), 503, "the company is asked to send it again");
  w.kv.set("ord:" + c.code, now[0]); w.md.set("ord:" + c.code, now[1]);
  await w.cron(Date.now() + 3600e3);
  assert.deepEqual([w.money(), w.keys(), running(w)], [c.amount, 1, 1], "charged once, the key is there");
  assert.equal((await w.post("/claim", { session: c.code })).status, "ready");
  assert.equal(await tossHook(w, c.code), 200);
  assert.equal(w.keys(), 1);
});
await t("R4 toss: the buyer closed the window during the first charge: the hourly run issues the key", async () => {
  const w = world("toss"), c = await w.post("/pay/checkout", { plan: "monthly", kind: "sub" });
  w.ctl.fault = k => k === "charge" ? { after: never } : null; w.call(w.back(c, "sub")); await pause(200); w.ctl.fault = null;
  await w.cron(Date.now() + 3600e3);
  assert.deepEqual([w.money(), w.keys(), running(w)], [c.amount, 1, 1]);
});
await t("R4 toss: a card registered and never paid: the hourly run stops asking after a few days and deletes the card", async () => {
  const w = world("toss"), c = await w.post("/pay/checkout", { plan: "monthly", kind: "sub" });
  w.ctl.fault = k => k === "charge" ? { before: () => out({ code: "REJECT_CARD_PAYMENT" }, 403) } : null;
  await w.call(w.back(c, "sub")); w.ctl.fault = null;
  const id = [...w.kv.keys()].find(k => /^pay:s:/.test(k));
  assert.equal(w.rec(id).status, "pending");
  let looks = 0; const f = globalThis.fetch; globalThis.fetch = async (u, i = {}) => { if ((i.method || "GET") === "GET" && /tosspayments/.test(u)) looks++; return f(u, i); };
  for (let h = 1; h <= 24 * 5; h++) await w.cron(Date.now() + h * 3600e3);
  globalThis.fetch = f;
  assert.ok(looks <= 12, "a few lookups, not one an hour for ever: " + looks);
  assert.deepEqual([w.money(), w.keys()], [0, 0]);
  assert.equal(w.rec(id).next || "", "", "no more checks");
  assert.ok(w.ctl.deletes >= 1, "the card registration was deleted");
});
await t("R5 toss: the day's public writes used up by strangers: the buyer can still cancel, nothing more is charged", async () => {
  const w = world("toss"), b = await w.buy("monthly", "sub"), before = w.money(); w.env.PUBLIC_KV_DAY = "50";
  let k = 0; for (let i = 0; i < 60; i++) if ((await w.post("/pay/checkout", { plan: "monthly", kind: "sub" })).http === 429) k++;
  assert.ok(k > 0, "the share is full");
  const x = await w.post("/pay/cancel", { key: b.key });
  assert.ok(x.ok, JSON.stringify(x));
  await w.cron(w.due(b.sub));
  assert.equal(w.money(), before);
});
await t("R6 toss: the object restarts just when the buyer cancels during the charge: the charge goes back, it stays cancelled", async () => {
  const w = world("toss"), b = await w.buy("monthly", "sub"), before = w.money(); let a;
  w.ctl.atCharge = async () => { w.st.down = true; a = await w.post("/pay/cancel", { key: b.key }); w.st.down = false; };
  await w.cron(w.due(b.sub));
  assert.ok(a.ok, JSON.stringify(a));
  assert.equal(w.rec("pay:s:" + b.sub).status, "cancelled");
  assert.equal(w.money(), before, "the charge made during the cancellation went back");
  await w.cron(w.due(b.sub) + 40 * 864e5);
  assert.equal(w.money(), before, "nothing a month later");
});
await t("R6 toss: the object goes away during a renewal's charge and the buyer cancels meanwhile: the charge goes back", async () => {
  const w = world("toss"), b = await w.buy("monthly", "sub"), before = w.money();
  w.ctl.atCharge = async () => { w.st.down = true; };
  await w.cron(w.due(b.sub));   // charged; the renewal lost its lock and wrote nothing
  assert.equal(w.money(), before + 2900);
  const a = await w.post("/pay/cancel", { key: b.key });
  assert.ok(a.ok, JSON.stringify(a));
  w.st.down = false; w.later();
  await w.cron(w.due(b.sub) + 3600e3);
  assert.equal(w.money(), before, "given back");
  assert.equal(w.rec("pay:s:" + b.sub).status, "cancelled");
  assert.equal(w.rec("pay:s:" + b.sub).refundDue, undefined);
  await w.cron(w.due(b.sub) + 40 * 864e5);
  assert.equal(w.money(), before);
});
await t("R6 toss: a cancellation with nothing in flight: one lookup, nothing given back, the period paid stays", async () => {
  const w = world("toss"), b = await w.buy("monthly", "sub"), before = w.money();
  assert.ok((await w.post("/pay/cancel", { key: b.key })).ok);
  await w.cron(Date.now() + 3600e3);
  assert.deepEqual([w.money(), w.ctl.refunds, w.rec("pay:s:" + b.sub).refundDue], [before, 0, undefined]);
  assert.equal(w.kv.has("revoked:" + kid(b.key)), false);
});
await t("R7 toss: blocked in one period, renewed after, asked within 30 days: both payments back in full, once, the key ends", async () => {
  const w = world("toss"), b = await w.buy("monthly", "sub"), D = 864e5, day = ms => new Date(ms + 9 * 36e5).toISOString().slice(0, 10);
  await w.cron(w.due(b.sub)); const pid = `R${b.sub}-2-0`;
  for (const [p, d] of [[b.code, 35], [pid, 4]]) { const r = w.rec("pay:p:" + p); r.paidAt = new Date(Date.now() - d * D).toISOString(); w.kv.set("pay:p:" + p, JSON.stringify(r)); }
  const changed = day(Date.now() - 10 * D);
  const r1 = await w.adm("/pay/refund", { payment: b.code, rule: "blocked", changed });
  assert.ok(r1.ok, JSON.stringify(r1));
  const r2 = await w.adm("/pay/refund", { payment: pid, rule: "blocked", changed });
  assert.ok(r2.ok, JSON.stringify(r2));
  assert.equal(w.money(), 0, "all of it back");
  for (const p of [b.code, pid]) assert.equal((await w.adm("/pay/refund", { payment: p, rule: "blocked", changed })).http, 409, "never twice");
  assert.equal(w.money(), 0);
  assert.ok(w.kv.has("revoked:" + w.rec("pay:p:" + pid).keyId), "the key ends");
  assert.notEqual(w.rec("pay:s:" + b.sub).status, "active");
});
await t("R7 toss: a period that ended before the block is not refunded under it", async () => {
  const w = world("toss"), b = await w.buy("monthly", "sub"), D = 864e5, day = ms => new Date(ms + 9 * 36e5).toISOString().slice(0, 10);
  await w.cron(w.due(b.sub)); await w.cron(w.due(b.sub));
  const p2 = `R${b.sub}-2-0`, p3 = `R${b.sub}-3-0`;
  for (const [p, d] of [[b.code, 65], [p2, 35], [p3, 4]]) { const r = w.rec("pay:p:" + p); r.paidAt = new Date(Date.now() - d * D).toISOString(); w.kv.set("pay:p:" + p, JSON.stringify(r)); }
  const old = await w.adm("/pay/refund", { payment: b.code, rule: "blocked", changed: day(Date.now() - 10 * D) });
  assert.equal(old.http, 409, JSON.stringify(old));
  const before = w.money();
  for (const p of [p2, p3]) assert.ok((await w.adm("/pay/refund", { payment: p, rule: "blocked", changed: day(Date.now() - 10 * D) })).ok, p);
  assert.equal(before - w.money(), 5800, "the blocked period and the renewal after it");
});
await t("R8 toss: a renewal's webhook where KV does not show its record yet: the renewal is kept", async () => {
  const w = world("toss"), b = await w.buy("monthly", "sub"), before = w.money(); await w.cron(w.due(b.sub));
  const pid = `R${b.sub}-2-0`; assert.ok(w.rec("pay:p:" + pid).keyId);
  const g = w.env.LICENSES.get; w.env.LICENSES.get = async k => k === "pay:p:" + pid ? null : g(k);
  const st = await tossHook(w, pid); w.env.LICENSES.get = g;
  assert.equal(st, 200);
  assert.equal(w.money() - before, 2900, "the renewal's money stays");
  assert.equal(w.rec("pay:s:" + b.sub).status, "active");
  assert.equal(w.kv.has("revoked:" + w.rec("pay:p:" + pid).keyId), false);
  assert.equal(w.rec("pay:p:" + pid).status, "paid");
});
await t("R9 toss: '환불 완료' looks at the payment the request names, not one the server gave back in another month", async () => {
  const w = world("toss"), b = await w.buy("monthly", "sub");
  w.ctl.atCharge = async () => { w.post("/pay/cancel", { key: b.key }); await pause(300); };
  await w.cron(w.due(b.sub)); await pause(300);
  const tk = await w.post("/support/ticket", { cat: "refund", subject: "환불", text: "첫 달 결제를 환불해 주세요", order: b.code, key: b.key, refund: { reason: "change_mind" }, consent: true, lang: "ko" });
  const v = await w.adm("/support/ticket?id=" + tk.id);
  assert.equal(v.payment?.id, b.code, JSON.stringify(v.payment));
  const d = await w.adm("/support/refund", { id: tk.id, action: "done" });
  assert.equal(d.http, 409, JSON.stringify(d));
  assert.equal(w.kv.has("revoked:" + kid(b.key)), false, "the key was not blocked for money that was not given back");
});

console.log(`${n} passed, ${fails.length} failed`);
if (fails.length) process.exit(1);
