// The payment layer: one interface over the payment companies, used by the routes under /pay/ and by the cron.
//
// A provider (src/pay/providers/*.js) has:
//   id, name, configured(env)
//   page(env, order, urls)            the script of the checkout page that opens the company's own payment window
//   returnParams(query)               what the company's redirect carries back
//   confirm(env, {pid, ppid, amount}) a one-time payment after the redirect (Toss: the confirm API; others: fetch)
//   issueBilling(env, {...})          the billing key of a registered card (subscriptions)
//   charge(env, {billingKey, customerKey, pid, amount, orderName})   a billing payment, idempotent per pid
//   fetchPayment(env, {pid, ppid})    the payment as the company knows it
//   declined(answer)                  whether a charge's error says the card is refused (nothing else is a failure)
//   refund(env, {pid, ppid, amount, full, reason, idem, left})        full or partial; left: what can be cancelled before it
//   deleteBilling(env, {billingKey})  stops future charges (cancellation)
//   verifyWebhook(env, headers, raw, now) -> {ok, id} (signature with a constant-time compare, and the send time)
//   mapWebhook(body) -> {type: "payment" | "billing_deleted" | "ignore", pid, ppid, billingKey}
// and returns payments in one shape: {ppid, pid, status: paid|failed|cancelled|partial_cancelled|pending, amount,
// cancelled, receipt (the company's receipt address, or ""), problem (why a paid one is worth no key: another currency,
// store or channel; "" when fine), test (no real money)}.
// Adapters: mock (tests and the local test mode), toss, portone; the manual payment links and Lemon Squeezy keep their
// own routes and are listed through providers/legacy.js.
//
// What the layer never trusts from a buyer: the amount and the plan's price (PRICE_WON, prices.js), the payment's
// state (always fetched from the company, also for a webhook), which order or subscription a key belongs to (only a key
// the server issued, checked by signature and registry). No card number, CVC or password reaches the server.
//
// Storage (KV LICENSES, besides the existing ord:, lic:, sub:, subkeys:, subplan:, session: records):
//   pay:p:<pid>     a payment: {id, provider, ppid, order, sub, plan, kind, amount, status, refunded, refunds[], receipt,
//                   paidAt, keyId, pendingKey, test}. pid = the order code for a first payment, R<sub>-<cycle>-<try> for a renewal.
//                   metadata {st, am, rf, pd, at, te, pv, pl, kd, sb} for the dashboard's list and its metrics (no get per row)
//   pay:s:<sub>     a subscription: {id, provider, plan, amount, status, periodStart, periodEnd, next, cycle, fails,
//                   billingKey, customerKey, keyIds[], payments[], order, member, cancelAt, test}; metadata {st, nx, pv, pl,
//                   pe, am, te, en} for the cron's list and the dashboard. Subscription numbers are 19 digits starting with 9 (Lemon Squeezy's are short)
//   pay:idem:<hash> a checkout's idempotency key -> the order code (1 day)
//   pay:bk:<hash>   billing key -> subscription (for the company's "billing key deleted" webhook)
//   pay:m:<member>  the member's active subscription (one per member)
//   pay:evt:*       a webhook that was handled (only while the Stats object cannot be reached; it keeps them otherwise)
// Atomic steps (one key per payment, one checkout per idempotency key, a webhook once) take a "first one wins" counter
// in the Stats Durable Object (stats.js /take with max 1). While the object cannot be reached no key is issued for a
// payment ("try again": the buyer's reload or the company's next webhook does it), nothing is charged and nothing is
// refunded; only a cancellation goes through.
//
// One lock per subscription (stats.js /lock, "pay:sub:<id>") is held by its renewal, cancellation, refund and price
// change, one after the other, and hands the newest copy of the record on (KV shows it elsewhere up to a minute later).
// A cancellation does not need the lock to count: it is noted first ("pay:stop:<id>"), and a renewal that is being
// charged at that moment sees the note after the charge, at the latest when it gives the lock back.
//   A charge that went through although the buyer had cancelled is cancelled in full at once: the buyer pays nothing
//   for a period they did not want, the key of that period is blocked, and the subscription ends with the period paid
//   before. When the company cannot do it right away the hourly cron tries again until it is done (refundDue), and the
//   dashboard's log says so.
// Only the company's clear "no" counts as a failed renewal. No answer, a 401 or 5xx, "already paid": the payment is
// looked up by its id; while that does not settle it, the same payment id is tried again an hour later (UNCLEAR_DAYS).
import { mock, mockPay } from "./providers/mock.js";
import { toss } from "./providers/toss.js";
import { portone } from "./providers/portone.js";
import { lemonsqueezy, manual } from "./providers/legacy.js";
import { KINDS, PLAN_NAME, PRICE_WON, isPayPlan, orderName, periodEnd, priceOf, tierOf } from "./prices.js";
import { addDaysIso, hex, iso, isPaySub, KEEP_PAID, KEEP_UNPAID, nowIso, randomId, sha256hex } from "./util.js";

export const PROVIDERS = { mock, toss, portone };
export const LEGACY = { manual, lemonsqueezy };
const GRACE_DAYS = 3;                    // a key runs this long past its paid period (as every subscription key)
const RETRY_AFTER_DAYS = [1, 2];         // a failed renewal is tried again 1 and 2 days after the period end; a third failure ends it
const UNCLEAR_DAYS = 14;                 // a renewal whose outcome stays unknown this long ends the subscription, uncharged
const NOTICE_DAYS = { monthly: 7, yearly: 30 };   // pre-renewal notice data: how many days before the charge
const PID_RE = /^(?:SB-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}|R9\d{18}-\d{1,4}-\d)$/;
const CODE_RE = /^SB-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$/;
const IDEM_RE = /^[A-Za-z0-9_-]{16,64}$/;
const TTL = { idem: 86400, evt: 7 * 86400, lock: 120, hold: 600, stop: 400 * 86400, tries: 60 * 86400 };
const LIMIT = { checkout: 20, cancel: 10, read: 60, back: 30 };
const ENDED = ["cancelled", "expired", "refunded"], RUNS = ["active", "past_due"];

export { isPaySub };
export const mockOn = (env, mode) => mode === "test" && env.PAY_MOCK === "1";
// Toss test keys (test_sk_...) take no real money: keys from them are test keys, as in test mode.
const testPayment = (env, provider, pay) => provider === "mock" || (provider === "toss" && /^test_/.test(String(env.TOSS_SECRET_KEY || ""))) || pay?.test === true;

// ---------------------------------------------------------------- records
// A KV error is thrown, never read as "no record": a refund still owed or a running subscription must not look absent.
const readJson = async (env, k) => { const v = await env.LICENSES.get(k); try { return JSON.parse(v || "null"); } catch { return null; } };
export const getPay = (env, pid) => PID_RE.test(pid) ? readJson(env, "pay:p:" + pid) : null;
export const getSub = (env, id) => isPaySub(id) ? readJson(env, "pay:s:" + id) : null;
// paid (also refunded, or paid with a wrong amount and sent back): KEEP_PAID; an attempt that was not paid: KEEP_UNPAID
async function putPay(env, p) { p.updated = nowIso(); await env.LICENSES.put("pay:p:" + p.id, JSON.stringify(p), { expirationTtl: p.status === "failed" ? KEEP_UNPAID : KEEP_PAID, metadata: {
  st: p.status, am: p.amount, rf: p.refunded || 0, pd: p.paidAt || "", at: p.paidAt || p.failedAt || p.updated, te: p.test ? 1 : 0, pv: p.provider, pl: p.plan, kd: p.kind, sb: p.sub || "" } }); }
// running: no end; ended: KEEP_PAID from then; a card registered without a paid first period: KEEP_UNPAID
async function putSub(env, s) {
  s.updated = nowIso();
  s.rev = (s.rev || 0) + 1;   // which copy is newer (withSub): the lock's or KV's; seconds alone can tie
  const keep = ["active", "past_due"].includes(s.status) ? {} : { expirationTtl: s.status === "pending" ? KEEP_UNPAID : KEEP_PAID };
  await env.LICENSES.put("pay:s:" + s.id, JSON.stringify(s), { ...keep, metadata: { st: s.status, nx: s.next || "", pv: s.provider, pl: s.plan, pe: s.periodEnd || "", am: s.amount, te: s.test ? 1 : 0, ...(s.refundDue?.length ? { rd: 1 } : {}),
    en: ["active", "past_due", "pending"].includes(s.status) ? "" : s.endedAt || s.cancelledAt || s.updated } });
}
const bkName = async bk => "pay:bk:" + (await sha256hex("bk|" + bk)).slice(0, 32);

// "first one wins" in the Stats object: "ok" (this call won), "taken", or "down" (the object did not answer)
async function first(env, D, name, ttl) {
  try {
    const r = await D.stats(env, "/take", { items: [{ name: "pay:" + name, ttl, max: 1 }] });
    return r?.ok === true ? "ok" : r?.ok === false ? "taken" : "down";
  } catch { return "down"; }
}

const sleep = ms => new Promise(r => setTimeout(r, ms));
/** Runs fn(lock) as the only holder of `name`. -> fn's result, or {lock: "taken"} after `wait` ms, {lock: "down"}.
 *  lock.value: the last holder's copy of the record; lock.keep(): still the holder; lock.drop({value, flag, done}) */
async function locked(env, D, name, fn, wait = 8000) {
  name = "pay:" + name;
  const token = 1 + Math.floor(Math.random() * 2 ** 48), ask = b => D.stats(env, "/lock", { name, token, ...b });
  const until = Date.now() + wait;
  let r;
  for (;;) {
    try { r = await ask({ op: "take", ttl: TTL.hold }); } catch { return { lock: "down" }; }
    if (r?.ok === true) break;
    if (r?.ok !== false) return { lock: "down" };
    if (Date.now() >= until) return { lock: "taken" };
    await sleep(500);
  }
  let dropped = false, value = null;
  try { value = r.value ? JSON.parse(r.value) : null; } catch { /* KV's copy then */ }
  const lock = { value, keep: async () => { try { return (await ask({ op: "keep", ttl: TTL.hold }))?.ok === true; } catch { return false; } },
                 drop: async (b = {}) => { let x; try { x = await ask({ op: "drop", ...b }); } catch { x = { ok: false }; } dropped = !x.flagged; return x; } };
  try { return await fn(lock); } finally { if (!dropped) await lock.drop(); }
}
/** The same for one subscription; fn gets its record, the newest there is. What fn leaves in sub.s is handed on. */
const withSub = (env, D, id, fn, wait) => locked(env, D, "sub:" + id, async lock => {
  const kv = await getSub(env, id);
  const v = lock.value, newer = !kv || (v?.rev || 0) > (kv.rev || 0) || ((v?.rev || 0) === (kv.rev || 0) && String(v?.updated) >= String(kv.updated));
  const sub = { s: v && v.id === id && newer ? v : kv, lock };
  try { return await fn(sub); }
  finally { if (sub.s && !sub.dropped) { await lock.drop({ value: JSON.stringify(sub.s) }); } }
}, wait);
const stopName = id => "pay:stop:" + id, endName = id => "pay:end:" + id;
const mark = async (env, D, name) => { try { await D.stats(env, "/take", { items: [{ name, ttl: TTL.stop }] }); return true; } catch { return false; } };
/** {stop: somebody asked to end it, end: it was ended}: from the object; from KV's record while that does not answer. */
// KV's record counts as well: a cancellation made while the object could not be reached is only there.
async function marks(env, D, id) {
  let m = null;
  try {
    const r = await D.stats(env, "/peek", { names: [stopName(id), endName(id)] });
    if (r?.n) m = { stop: r.n[stopName(id)] > 0, end: r.n[endName(id)] > 0 };
  } catch { /* KV only */ }
  const s = await getSub(env, id), ended = !!s && ENDED.includes(s.status);
  return { stop: ended || !!m?.stop, end: ended || !!m?.end };
}

// ---------------------------------------------------------------- which providers sell now
export async function offered(env, D, mode) {
  mode = mode ?? (await D.salesMode(env));
  if (D.salesBlocked && (await D.salesBlocked(env))) return [];   // the seller's sales state: preparing, paused, maintenance
  if (mode === "test") return mockOn(env, mode) ? ["mock"] : [];
  if (mode !== "live" || (await D.sellerBlocked(env, mode))) return [];
  const on = ["toss", "portone"].filter(p => PROVIDERS[p].configured(env));
  const pick = String(env.PAY_PROVIDER || "");
  return on.includes(pick) ? [pick] : on;
}
function plansTable() {
  return Object.fromEntries(Object.keys(PRICE_WON).map(p => [p, { name: PLAN_NAME[p], once: priceOf(p, "once"), sub: priceOf(p, "sub") }]));
}

// ---------------------------------------------------------------- public routes
/** For GET /status: the plans the payment layer sells now, per kind (empty when no company is offered). */
export async function payOpen(env, D, mode) {
  const prov = await offered(env, D, mode);
  if (!prov.length) return { once: [], sub: [], prices: {} };
  const plans = Object.keys(PRICE_WON);
  return { once: plans.filter(p => priceOf(p, "once") !== null), sub: plans.filter(p => priceOf(p, "sub") !== null),
           prices: Object.fromEntries(plans.map(p => [p, { once: priceOf(p, "once"), sub: priceOf(p, "sub") }])) };
}
export async function payRoute(req, url, env, ctx, D) {
  const path = url.pathname, json = D.json;
  if (req.method === "GET" && path === "/pay/status") {
    const mode = await D.salesMode(env), prov = await offered(env, D, mode);
    return json({ mode, providers: prov.map(p => ({ id: p, name: PROVIDERS[p].name })), plans: prov.length ? plansTable() : {},
                  manage: (env.PUBLIC_URL || "") + "/pay/manage" });
  }
  if (req.method === "POST" && path === "/pay/checkout") return checkout(req, env, D);
  if (req.method === "GET" && path.startsWith("/pay/page/")) return checkoutPage(env, D, path.slice("/pay/page/".length));
  if (req.method === "POST" && path === "/pay/mock/act") return mockAct(req, env, D);
  if (req.method === "GET" && path.startsWith("/pay/return/")) return payReturn(req, url, env, D, path.slice("/pay/return/".length));
  if (req.method === "POST" && path.startsWith("/pay/webhook/")) return webhook(req, env, D, path.slice("/pay/webhook/".length));
  if (req.method === "POST" && path === "/pay/subscription") return subscriptionView(req, env, D);
  if (req.method === "POST" && path === "/pay/history") return history(req, env, D);
  if (req.method === "POST" && path === "/pay/cancel") return userCancel(req, env, D);
  if (req.method === "GET" && path === "/pay/manage") return managePage();
  return json({ error: "not found" }, 404);
}
const body = async req => { const b = await req.json().catch(() => null); return b && typeof b === "object" ? b : {}; };

// POST /pay/checkout {plan, kind: "once" | "sub", provider?, idem?, key?, token?}
//   -> {code, url, amount, provider, kind}. The amount is the server's; the buyer's app opens url (the checkout page
//   that opens the company's payment window) and polls /claim?session=<code> as for any order.
// Errors: 400 "bad plan", 503 "sales closed" | "seller info", 409 "active" (a subscription of that key or member is
// running), 409 "busy" (the same idempotency key is being handled), 429 "busy".
async function checkout(req, env, D) {
  const json = D.json;
  if (await D.overIp(req, env, "paycheckout", LIMIT.checkout)) return json({ error: "busy" }, 429);
  const b = await body(req);
  const plan = String(b.plan ?? ""), kind = String(b.kind ?? "sub");
  const amount = priceOf(plan, kind);   // the price comes from the table, whatever the request says
  if (amount === null) return json({ error: "bad plan" }, 400);
  if (D.salesBlocked && (await D.salesBlocked(env, plan))) return json({ error: "sales closed" }, 503);   // that plan paused
  const mode = await D.salesMode(env);
  if (mode === "live" && (await D.sellerBlocked(env, mode))) return json({ error: "seller info" }, 503);
  const prov = await offered(env, D, mode);
  const provider = prov.includes(String(b.provider ?? "")) ? String(b.provider) : prov[0];
  if (!provider) return json({ error: "sales closed" }, 503);
  // double click / retry: the same idempotency key gives the same order
  let idemName = "";
  if (b.idem != null) {
    if (!IDEM_RE.test(String(b.idem))) return json({ error: "bad idem" }, 400);
    idemName = "pay:idem:" + (await sha256hex("idem|" + b.idem)).slice(0, 40);
    const was = await env.LICENSES.get(idemName);
    if (was) return json(await checkoutAnswer(env, D, was));
    if ((await first(env, D, "idem:" + idemName.slice(9), 60)) === "taken") return json({ error: "busy" }, 409);
  }
  // one running subscription per key and per member
  let member = "";
  if (kind === "sub") {
    const h = b.key ? await D.ownedKey(env, b.key) : null;
    if (h && !h.revoked && h.meta.sub && (await subRunning(env, String(h.meta.sub)))) return json({ error: "active", sub: String(h.meta.sub) }, 409);
    if (typeof b.token === "string" && b.token) {
      const me = await D.accounts(env, "me", { token: b.token }).catch(() => ({}));
      if (me && !me.error && me.id != null) {
        member = String(me.id).slice(0, 64);
        const s = await env.LICENSES.get("pay:m:" + member);
        if (s && (await subRunning(env, s))) return json({ error: "active", sub: s }, 409);
      }
    }
  }
  if ((await D.takePublic(env, idemName ? 2 : 1)) === "full") return json({ error: "busy" }, 429);
  const c = randomId("ABCDEFGHJKLMNPQRSTUVWXYZ23456789", 8);
  const code = "SB-" + c.slice(0, 4) + "-" + c.slice(4);
  await D.putOrder(env, { code, plan, at: nowIso(), status: "requested", method: "pg", provider, kind, amount,
                          customerKey: "C" + hex(12), ...(member ? { member } : {}) });
  if (idemName) await env.LICENSES.put(idemName, code, { expirationTtl: TTL.idem });
  return json(await checkoutAnswer(env, D, code));
}
async function checkoutAnswer(env, D, code) {
  const o = await D.getOrder(env, code);
  return { code, url: (env.PUBLIC_URL || "") + "/pay/page/" + code, amount: o?.amount, provider: o?.provider, kind: o?.kind, status: o?.status };
}
// A subscription that still charges (Lemon Squeezy's: its sub:<id> record is there while it renews)
async function subRunning(env, id) {
  if (isPaySub(id)) { const s = await getSub(env, id); return !!s && ["active", "past_due"].includes(s.status); }
  return /^\d{1,20}$/.test(id) && (await env.LICENSES.get("sub:" + id)) !== null;
}

// ---------------------------------------------------------------- pages
const PAGE_CSS = `body{background:#0b0b0c;color:#e8e6e3;font-family:system-ui,sans-serif;max-width:640px;margin:48px auto;padding:0 20px;line-height:1.6}
h1{color:#ff7a1a;font-size:24px}button{background:#ff7a1a;color:#111;border:0;border-radius:10px;padding:12px 18px;font-size:16px;cursor:pointer;margin:4px 8px 4px 0}
button.alt{background:#26262a;color:#e8e6e3}.m{color:#8b8a88;font-size:14px}.box{background:#141416;border:1px solid #26262a;border-radius:12px;padding:14px 16px;margin:16px 0}
textarea{width:100%;height:90px;background:#141416;color:#e8e6e3;border:1px solid #333;border-radius:10px;padding:10px;font-family:monospace;box-sizing:border-box}
table{border-collapse:collapse;width:100%}td,th{border-bottom:1px solid #26262a;padding:6px 4px;text-align:left;font-size:14px}a{color:#ff7a1a}`;
const esc = s => String(s).replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const won = n => String(n).replace(/\B(?=(\d{3})+(?!\d))/g, ",");
function page(title, html, { nonce = "", scripts = [], connect = [], frames = [], status = 200 } = {}) {
  const src = [nonce ? `'nonce-${nonce}'` : "", ...scripts].filter(Boolean).join(" ") || "'none'";
  const csp = `default-src 'none'; script-src ${src}; connect-src 'self' ${connect.join(" ")}; frame-src ${frames.join(" ") || "'none'"}; ` +
              `style-src 'unsafe-inline'; img-src data: https:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'`;
  return new Response(`<!DOCTYPE html><html lang="ko"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<meta name="robots" content="noindex"><title>${esc(title)}</title><style>${PAGE_CSS}</style><body>${html}</body></html>`, { status, headers: {
    "content-type": "text/html; charset=utf-8", "cache-control": "no-store", "content-security-policy": csp,
    "x-frame-options": "DENY", "referrer-policy": "no-referrer", "x-content-type-options": "nosniff", "x-robots-tag": "noindex" } });
}
const nonceOf = () => btoa(String.fromCharCode(...crypto.getRandomValues(new Uint8Array(16))));
const errorPage = (msg, status = 400) => page("SystemBoost 결제", `<h1>결제</h1><p>${esc(msg)}</p><p class="m">궁금한 점은 <a href="/help">도움말 페이지</a>의 고객센터로 문의해 주세요.</p>`, { status });

// GET /pay/page/<code>: what is bought, for how much, how it renews and how to cancel; then the company's window.
async function checkoutPage(env, D, code) {
  if (!CODE_RE.test(code)) return errorPage("주문 코드가 맞지 않아요.", 404);
  const o = await D.getOrder(env, code);
  if (!o || o.method !== "pg" || !PROVIDERS[o.provider]) return errorPage("주문을 찾지 못했어요.", 404);
  if (o.status !== "requested") return Response.redirect((env.PUBLIC_URL || "") + "/thanks?session=" + code, 302);
  const mode = await D.salesMode(env);
  if (!(await offered(env, D, mode)).includes(o.provider)) return errorPage("지금은 이 결제 수단으로 결제할 수 없어요.", 503);
  const p = PROVIDERS[o.provider], back = (env.PUBLIC_URL || "") + "/pay/return/" + o.provider + "?order=" + code;
  const s = p.page(env, { ...o, pid: code, orderName: orderName(o.plan, o.kind) }, { success: back, fail: back + "&fail=1" });
  const per = /yearly$/.test(o.plan) ? "1년" : "1개월";
  const terms = o.kind === "sub"
    ? `<p>카드를 등록하면 지금 ${won(o.amount)}원이 결제되고, 해지할 때까지 ${per}마다 같은 금액이 자동으로 결제돼요(사용권 계약 제3조 제3항). 결제 전에 다음 결제일과 금액을 앱과 <a href="/pay/manage">구독 관리</a> 페이지에서 볼 수 있어요. 해지는 <a href="/pay/manage">구독 관리</a>에서 언제든 할 수 있고, 해지해도 이미 결제한 기간이 끝날 때까지 써요.</p>`
    : `<p>${won(o.amount)}원을 한 번 결제하고, 1년 동안 쓰는 키를 받아요. 자동으로 다시 결제되지 않아요.</p>`;
  const nonce = nonceOf();
  const buttons = s.mock
    ? `<p class="m">테스트 모드: 실제 결제가 아니에요. 아래 버튼이 결제 회사의 응답을 흉내 내요.</p><button data-outcome="pay">결제 성공 (모의)</button><button class="alt" data-outcome="fail">결제 실패 (모의)</button><p id="msg"></p>`
    : `<button id="go">결제하기</button><p class="m">카드 정보는 결제 회사의 결제창에만 입력해요. SystemBoost 서버와 앱은 카드 번호를 받지도, 저장하지도 않아요.</p>`;
  return page("SystemBoost 결제", `<h1>${esc(PLAN_NAME[o.plan])} ${o.kind === "sub" ? "구독" : "1년 이용권"}</h1>
<div class="box"><b>${won(o.amount)}원</b> (부가세 포함) · 주문 코드 ${esc(code)} · ${esc(p.name)}</div>${terms}
<p class="m">청약철회와 환불은 사용권 계약 제9조와 제9조의2를 따라요. 영수증은 결제 회사가 발급해요.</p>${buttons}
<script nonce="${nonce}">${s.code}
const g = document.getElementById("go"); if (g) g.addEventListener("click", () => start());</script>`,
              { nonce, scripts: s.scripts, connect: s.connect, frames: s.frames });
}

// POST /pay/mock/act {code, outcome: "pay" | "fail"}: the mock company's side of a click (test mode only)
async function mockAct(req, env, D) {
  const json = D.json;
  if (!mockOn(env, await D.salesMode(env))) return json({ error: "not found" }, 404);
  const b = await body(req), code = String(b.code ?? ""), outcome = b.outcome === "pay" ? "pay" : "fail";
  const o = CODE_RE.test(code) ? await D.getOrder(env, code) : null;
  if (!o || o.method !== "pg" || o.provider !== "mock") return json({ error: "no order" }, 404);
  const back = (env.PUBLIC_URL || "") + "/pay/return/mock?order=" + code;
  if (outcome === "fail") return json({ url: back + "&fail=1" });
  const r = await mockPay(env, { pid: code, amount: o.amount, outcome, kind: o.kind, customerKey: o.customerKey });
  return json({ url: back + (o.kind === "sub" ? "&billingKey=" + encodeURIComponent(r.billingKey) : "&pid=" + code + "&ppid=" + r.ppid) });
}

// GET /pay/return/<provider>?order=...: the company sends the buyer back here. The payment is confirmed (or fetched) with
// the order's own amount, the key is issued, and the buyer lands on /thanks (which shows it, as for every order).
// It can be reloaded by anyone who has the address: limited per address, and a reload writes nothing it wrote before.
async function payReturn(req, url, env, D, prov) {
  const p = PROVIDERS[prov], code = url.searchParams.get("order") || "";
  if (!p || !CODE_RE.test(code)) return errorPage("주문을 찾지 못했어요.", 404);
  const o = await D.getOrder(env, code);
  if (!o || o.method !== "pg" || o.provider !== prov) return errorPage("주문을 찾지 못했어요.", 404);
  if (prov === "mock" ? !mockOn(env, await D.salesMode(env)) : !p.configured(env)) return errorPage("지금은 이 결제 수단을 쓸 수 없어요.", 503);
  const thanks = () => Response.redirect((env.PUBLIC_URL || "") + "/thanks?session=" + code, 302);
  if (o.status === "approved") return thanks();   // the redirect again (reload, back button)
  if (o.status !== "requested" && o.status !== "rejected") return errorPage("이 주문은 결제할 수 없는 상태예요.", 409);
  if (await D.overIp(req, env, "payreturn", LIMIT.back)) return errorPage("너무 많이 새로고침했어요. 한 시간 뒤 다시 열어 주세요. 결제됐다면 앱이 키를 자동으로 받아요.", 429);
  const q = p.returnParams(url.searchParams);
  if (url.searchParams.get("fail") === "1" || q.failed) return errorPage("결제가 완료되지 않았어요. 앱에서 다시 시도할 수 있어요.", 200);
  if (o.status === "rejected") {   // closed: nothing is confirmed or charged; what was paid anyway goes back
    const f = await p.fetchPayment(env, { pid: code, ppid: q.ppid });
    const c = f.ok && f.payment?.status === "paid" ? await returnClosed(env, D, o, f.payment, prov) : null;
    return errorPage(c?.again ? "이 주문은 닫혀 있어서 키를 발급하지 않아요. 결제된 돈을 돌려주는 중이에요. 잠시 뒤 이 페이지를 새로고침해 주세요."
                              : c ? "이 주문은 닫혀 있어서 키를 발급하지 않았어요. 결제는 취소했어요." : "이 주문은 결제할 수 없는 상태예요.", c?.again ? 503 : 409);
  }
  let r;
  if (o.kind === "sub") {
    if (prov === "toss" && q.customerKey !== o.customerKey) return errorPage("결제 정보가 주문과 맞지 않아요.", 400);
    if (o.sub) {
      // the card was registered before (a reload, or the first request ended part way): that subscription goes on with
      // its own billing key. Toss's authKey is a one-time key, and a second registration would be a second subscription.
      r = await startSubscription(env, D, o, null);
    } else {
      const bk = await p.issueBilling(env, { authKey: q.authKey, customerKey: o.customerKey, billingKey: q.billingKey });
      if (!bk.ok) return errorPage("카드를 등록하지 못했어요. 앱에서 다시 시도해 주세요.", 502);
      r = await startSubscription(env, D, o, bk.billingKey);
    }
  } else {
    if (q.pid && q.pid !== code) return errorPage("결제 정보가 주문과 맞지 않아요.", 400);
    // the redirect's amount is only compared: a different one is never confirmed (nothing is charged)
    if (q.amount != null && q.amount !== "" && Number(q.amount) !== o.amount) {
      if ((await first(env, D, "returned:" + code, TTL.idem)) === "ok") await D.audit(env, "카드 결제", "금액이 주문과 달라서 승인하지 않음", code + " · " + won(o.amount) + "원 ≠ " + String(q.amount).slice(0, 12));
      return errorPage("결제 금액이 주문과 달라서 승인하지 않았어요. 결제되지 않았어요.", 400);
    }
    let c = await p.confirm(env, { pid: code, ppid: q.ppid, amount: o.amount });
    if (!c.ok) { const f = await p.fetchPayment(env, { pid: code, ppid: q.ppid }); if (f.ok && f.payment?.status === "paid") c = f; }   // an answer lost before
    if (!c.ok) return errorPage(c.status === 0 ? "결제 회사에 연결하지 못했어요. 잠시 뒤 이 페이지를 새로고침해 주세요." : "결제를 승인하지 못했어요. 결제되지 않았다면 앱에서 다시 시도해 주세요.", 502);
    r = await settle(env, D, o, c.payment, prov);
  }
  if (r.ok || r.already) return thanks();
  return errorPage(r.message || "결제를 확인하지 못했어요. 고객센터로 주문 코드를 알려 주세요.", r.http || 409);
}

// ---------------------------------------------------------------- applying a payment
// settle: a payment the company reports for an order (first payment of a subscription, or a one-time payment).
// One key per payment, however often it is reported (redirect, webhook, both at once). -> {ok} | {already} | {busy} | {ok: false, message}
const TRY_AGAIN = { again: true, http: 503, message: "잠시 처리할 수 없어요. 결제는 그대로 남아 있으니 1분 뒤 이 페이지를 새로고침해 주세요." };
const settle = (env, D, o, pay, prov) => o.kind === "sub" && o.sub && pay?.status === "paid"
  ? withSub(env, D, o.sub, sub => settleNow(env, D, o, pay, prov, sub)).then(r => r.lock ? TRY_AGAIN : r) : settleNow(env, D, o, pay, prov, {});
async function settleNow(env, D, o, pay, prov, sub) {
  if (!pay || pay.status !== "paid") {
    if (pay?.status === "failed" && !(await getPay(env, o.code)) && (await D.takePublic(env, 1)) !== "full") await recordPay(env, { id: o.code, provider: prov, ppid: pay.ppid, order: o.code, plan: o.plan, kind: o.kind, amount: o.amount, status: "failed", ...(o.sub ? { sub: o.sub } : {}) });
    return { ok: false, http: 402, message: "결제가 완료되지 않았어요." };
  }
  if (pay.pid && pay.pid !== o.code) return { ok: false, http: 400, message: "결제 정보가 주문과 맞지 않아요." };
  if (pay.amount !== o.amount || pay.problem) return mismatch(env, D, o, pay, prov);
  const lock = await first(env, D, "apply:" + o.code, TTL.lock);
  if (lock === "down") return TRY_AGAIN;   // a redirect and a webhook at once would each issue a key
  if (lock === "taken") return { busy: true, http: 409, message: "결제를 처리하는 중이에요. 잠시 뒤 새로고침해 주세요." };
  const was = await getPay(env, o.code);
  if (was?.keyId) return { already: true };
  const test = testPayment(env, prov, pay), at = nowIso(), s = sub.s || null;
  if (o.kind === "sub" && !s) return { ok: false, http: 409, message: "구독 정보를 찾지 못했어요." };
  const end = periodEnd(o.plan, at);
  const expires = test ? iso(Math.min(Date.parse(addDaysIso(end, GRACE_DAYS)), Date.now() + 864e5)) : addDaysIso(end, GRACE_DAYS);
  const rec = { ...(was || {}), id: o.code, provider: prov, ppid: pay.ppid, order: o.code, plan: o.plan, kind: o.kind, amount: o.amount,
                status: "paid", refunded: 0, refunds: [], receipt: pay.receipt || "", paidAt: was?.paidAt || at, test, ...(s ? { sub: s.id } : {}) };
  const key = await issueOnce(env, D, rec, { plan: tierOf(o.plan), email: "", expires, test, ...(s ? { sub: s.id } : {}),
                                             src: s ? "subscription" : "payment", note: o.code + " · " + PLAN_NAME[o.plan] + (s ? " 구독" : " 1년") + " · " + prov });
  const id = await D.keyId(key);
  rec.keyId = id;
  delete rec.pendingKey;
  if (s) {
    Object.assign(s, { status: "active", periodStart: at, periodEnd: end, next: end, cycle: 1, fails: 0, test, lastPaid: o.code,
                       keyIds: [...new Set([...(s.keyIds || []), id])].slice(-50), payments: [...new Set([...(s.payments || []), o.code])].slice(-100) });
    await env.LICENSES.put("sub:" + s.id, key);   // /renew hands the newest key to the holder of any key of it
    await D.addSubKey(env, s.id, id);
    await env.LICENSES.put("subplan:" + s.id, o.plan);   // the price-change notice (index.js) finds the plan here
    if (s.member) await env.LICENSES.put("pay:m:" + s.member, s.id);
    await putSub(env, s);
  }
  await env.LICENSES.put("session:" + o.code, key, { expirationTtl: 60 * 60 * 24 * 30, metadata: { at } });
  Object.assign(o, { status: "approved", keyId: id, approvedAt: at, email: "" });
  await D.putOrder(env, o);
  await putPay(env, rec);   // last: "paid with a key" only once everything above is stored
  await D.audit(env, "카드 결제", "자동 승인", o.code + " · " + id + " · " + PLAN_NAME[o.plan] + " · " + won(o.amount) + "원 · " + prov + (test ? " · 테스트" : ""));
  return { ok: true, key, id };
}
// The key of a payment: signed once; a retry after a failure part way delivers the same key (as the Lemon Squeezy webhook).
async function issueOnce(env, D, rec, fields) {
  if (rec.pendingKey) {
    const r = await env.LICENSES.getWithMetadata("lic:" + rec.pendingKey);
    if (r?.value) return r.value;
  }
  const signed = await D.signKey(env, fields);
  rec.pendingKey = await D.keyId(signed.key);
  await putPay(env, rec);
  await D.register(env, signed.key, signed.payload, fields.src, fields.note);
  return signed.key;
}
// A payment that is not the order's: another amount, or pay.problem (a changed request in the buyer's browser). No key;
// the payment is cancelled in full when the company allows it, else the dashboard log asks the seller to.
async function mismatch(env, D, o, pay, prov) {
  const what = pay.problem || "금액 불일치", no = { ok: false, http: 400, message: (pay.problem ? "이 주문의 결제로 확인되지 않아서" : "결제 금액이 주문과 달라서") + " 키를 발급하지 않았어요. 결제는 취소돼요." };
  const was = await getPay(env, o.code);
  if (was?.status === "mismatch") return no;
  if ((await first(env, D, "mismatch:" + o.code, TTL.lock)) !== "ok") return TRY_AGAIN;
  const r = await PROVIDERS[prov].refund(env, { pid: o.code, ppid: pay.ppid, full: true, amount: pay.amount, left: pay.amount - pay.cancelled, reason: pay.problem || "주문 금액과 다른 결제", idem: o.code + "-mismatch" });
  await recordPay(env, { id: o.code, provider: prov, ppid: pay.ppid, order: o.code, plan: o.plan, kind: o.kind, amount: o.amount, paid: pay.amount,
                         status: "mismatch", refunded: r.ok ? pay.amount : 0, receipt: pay.receipt || "" });
  o.status = "rejected"; o.reason = pay.problem || "결제 금액이 주문과 달라요"; o.paidBack = 1;
  await D.putOrder(env, o);
  await D.audit(env, "카드 결제", what + (r.ok ? ": 키 발급 안 함, 결제 취소" : ": 키 발급 안 함, 결제 취소 필요"),
                o.code + " · " + won(o.amount) + "원 ≠ " + won(pay.amount) + "원 · " + prov);
  return no;
}
async function recordPay(env, rec) { const was = await getPay(env, rec.id); if (!was?.keyId) await putPay(env, { ...(was || {}), refunds: [], ...rec }); }
// A payment for an order that is closed (rejected: no key will come for it) goes back in full, whoever notices it (the
// return page, the webhook, the hourly run). -> {ok: true} when the company confirms it, {again: true} while it does not.
async function returnClosed(env, D, o, pay, prov) {
  const r = await locked(env, D, "closed:" + o.code, () => returnClosedHeld(env, D, o, pay, prov), 0);   // one at a time
  return r.lock ? { again: true } : r;
}
async function returnClosedHeld(env, D, o, pay, prov) {
  const P = PROVIDERS[prov], code = o.code;
  const look = async () => { const f = await P.fetchPayment(env, { pid: code, ppid: pay.ppid }); return f.ok && f.payment ? f.payment : null; };
  let now = await look(), ok = !!now && now.cancelled >= now.amount;
  if (now && !ok) {
    // looked up just now, under the lock: the whole of it can only go back once
    const r = await P.refund(env, { pid: code, ppid: pay.ppid, full: true, amount: now.amount, left: now.amount - now.cancelled, reason: "닫힌 주문의 결제", idem: code + "-closed-" + Date.now() + "-" + hex(6) });   // a new key a try: the company answers a repeated one with its first answer, a failure too
    now = r.ok && r.payment ? r.payment : await look();
    ok = !!now && now.cancelled >= now.amount;
  }
  const was = await getPay(env, code), at = nowIso();
  if (!was?.keyId && was?.status !== "mismatch" && (!was || was.status !== (ok ? "cancelled" : "paid"))) {
    await putPay(env, { refunds: [], ...(was || {}), id: code, provider: prov, ppid: pay.ppid, order: code, plan: o.plan, kind: o.kind, amount: pay.amount,
                        status: ok ? "cancelled" : "paid", refunded: ok ? pay.amount : now?.cancelled || 0, paidAt: was?.paidAt || at, receipt: pay.receipt || "",
                        test: testPayment(env, prov, pay), ...(o.sub ? { sub: o.sub } : {}), ...(ok ? { refunds: [{ amount: pay.amount, at, rule: "server", by: "server" }] } : { refundDue: 1 }) });
    await D.audit(env, "카드 결제", ok ? "닫힌 주문의 결제를 자동으로 돌려줌" : "닫힌 주문의 결제를 돌려주지 못함(다시 시도)", code + " · " + won(pay.amount) + "원 · " + prov);
  }
  if (ok && o.sub) {   // its card registration is not used again
    const s = await getSub(env, o.sub);
    if (s?.status === "pending" && s.next) { s.next = ""; await putSub(env, s); await P.deleteBilling(env, { billingKey: s.billingKey }).catch(() => {}); }
  }
  return ok ? { ok: true } : { again: true };
}
// A card registered without its first period applied (the buyer's window closed during the charge, the webhook found an
// old copy of the order): the hourly run asks the company now and then, a few days long, and applies a payment it finds
// (or gives it back when the order is closed). Then the card registration is deleted. One lookup a check.
const PENDING_HOURS = [1, 1, 2, 4, 8, 16, 24, 24];
async function checkPending(env, D, id, at) {
  return withSub(env, D, id, async sub => {
    const s = sub.s;
    if (!s || s.status !== "pending" || !s.next || Date.parse(s.next) > at) return {};
    const P = PROVIDERS[s.provider];
    if (!P || (s.provider === "mock" ? !mockOn(env, await D.salesMode(env)) : !P.configured(env))) return {};
    const o = await D.getOrder(env, s.order);
    const f = o ? await P.fetchPayment(env, { pid: s.order }) : null, pay = f?.ok ? f.payment : null;
    if (pay?.status === "paid" && o.status === "requested") {
      const r = await settleNow(env, D, { ...o, sub: o.sub || s.id }, pay, s.provider, sub);
      if (r.ok || r.already) return {};
    } else if (pay?.status === "paid" && o.status === "rejected") {
      if ((await returnClosed(env, D, o, pay, s.provider)).ok) { s.next = ""; return {}; }
    }
    if (s.status !== "pending") return {};
    s.checks = (s.checks || 0) + 1;
    if (!o || s.checks >= PENDING_HOURS.length) {
      s.next = "";
      await P.deleteBilling(env, { billingKey: s.billingKey }).catch(() => {});
      await D.audit(env, "카드 결제", "첫 결제가 없는 카드 등록을 지움", "구독 " + s.id + " · " + (s.order || "") + " · " + s.provider);
    } else s.next = iso(Date.now() + PENDING_HOURS[s.checks] * 3600e3);
    await putSub(env, s);
    return {};
  }, 0);
}

// A subscription starts with the card's billing key: the first period is charged at once (payment id = order code).
async function startSubscription(env, D, o, billingKey) {
  let s = o.sub ? await getSub(env, o.sub) : null;
  if (o.sub && (!s || s.order !== o.code)) return TRY_AGAIN;   // KV here does not show it yet: never a second registration
  if (s && s.status !== "pending") return { already: true };   // its first period was applied (or it ended): nothing to charge
  if (!s) {
    if (!billingKey) return TRY_AGAIN;
    // one running subscription per member: a second checkout opened before the first was paid is not charged
    if (o.member) { const m = await env.LICENSES.get("pay:m:" + o.member); if (m && (await subRunning(env, m))) {
      await PROVIDERS[o.provider].deleteBilling(env, { billingKey });
      return { ok: false, http: 409, message: "이미 쓰는 구독이 있어서 결제하지 않았어요." }; } }
    if ((await D.takePublic(env, 3)) === "full") return { ok: false, http: 429, message: "지금은 주문이 많아서 카드를 등록하지 못했어요. 결제되지 않았어요. 내일 다시 시도해 주세요." };   // the three writes below
    s = { id: "9" + randomId("0123456789", 18), provider: o.provider, plan: o.plan, amount: o.amount, status: "pending", order: o.code,
          billingKey, customerKey: o.customerKey, created: nowIso(), keyIds: [], payments: [], ...(o.member ? { member: o.member } : {}),
          next: iso(Date.now() + PENDING_HOURS[0] * 3600e3) };   // checkPending, should the first charge not finish here
    await putSub(env, s);
    await env.LICENSES.put(await bkName(billingKey), s.id, { expirationTtl: KEEP_PAID });
    o.sub = s.id;
    await D.putOrder(env, o);
  }
  let c = await PROVIDERS[o.provider].charge(env, { billingKey: s.billingKey, customerKey: s.customerKey, pid: o.code, amount: o.amount, orderName: orderName(o.plan, "sub") });
  if (!c.ok && !c.payment) { const f = await PROVIDERS[o.provider].fetchPayment(env, { pid: o.code }); if (f.ok && f.payment?.status === "paid") c = f; }   // charged, but the answer was lost
  if (!c.ok && !c.payment) return { ok: false, http: 502, message: c.status === 0 ? "결제 회사에 연결하지 못했어요. 잠시 뒤 새로고침해 주세요." : "카드 결제가 되지 않았어요. 앱에서 다시 시도해 주세요." };
  return settle(env, D, o, c.payment, o.provider);
}

// ---------------------------------------------------------------- renewals (the hourly cron)
// Toss and PortOne leave the schedule to the merchant: every subscription whose next charge is due is charged with
// its billing key. Success: a key for the next period (from the old period's end), sub:<id> points to it (the app's
// /renew picks it up). A refusal of the card: tried again RETRY_AFTER_DAYS after the period end; the key keeps working
// through the GRACE_DAYS it carries; a third one ends the subscription (no more charges, the key runs out on its own).
// The same list finds charges that still have to be given back (refundDue). max: the free plan allows one run 50 calls to
// other servers (a renewal is one to three) and 1,000 to KV and the object (about 25 each); what is left is due next hour.
export async function payRenewals(env, D, at = Date.now(), max = 15) {
  let n = 0, cursor;
  // nothing to charge with: no KV list (the free plan's list calls are few)
  if (!toss.configured(env) && !portone.configured(env) && env.PAY_MOCK !== "1") return 0;
  try {
    for (let i = 0; i < 20 && n < max; i++) {
      const l = await env.LICENSES.list({ prefix: "pay:s:", cursor, limit: 1000 });
      for (const k of l.keys) {
        const m = k.metadata || {};
        if (m.rd && n < max) { n++; await returnDue(env, D, k.name.slice(6)).catch(() => {}); }
        if (m.st === "pending" && m.nx && Date.parse(m.nx) <= at && n < max) { n++; await checkPending(env, D, k.name.slice(6), at).catch(() => {}); continue; }
        if (!RUNS.includes(m.st) || !m.nx || Date.parse(m.nx) > at) continue;
        if (n++ >= max) break;
        await renewOne(env, D, k.name.slice(6), at).catch(() => {});
      }
      if (l.list_complete) break;
      cursor = l.cursor;
    }
  } catch { /* the next hour tries again */ }
  return n;
}
export async function renewOne(env, D, id, at = Date.now()) {
  const r = await withSub(env, D, id, sub => renewHeld(env, D, sub, at), 0);
  return r.lock ? { skipped: true, reason: r.lock === "down" ? "store" : "running" } : r;
}
async function renewHeld(env, D, sub, at) {
  const s = sub.s;
  if (!s || !RUNS.includes(s.status) || !s.next || Date.parse(s.next) > at) return { skipped: true };
  const p = PROVIDERS[s.provider];
  if (!p || (s.provider === "mock" ? !mockOn(env, await D.salesMode(env)) : !p.configured(env))) return { skipped: true, reason: "provider off" };
  const m = await marks(env, D, s.id);
  if (m.end) return { skipped: true, reason: "ended" };   // this copy of the record is an old one
  if (m.stop) { await endSub(env, D, sub, { why: "구매자가 해지" }); return { skipped: true, reason: "stopped" }; }
  const cycle = (s.cycle || 1) + 1, pid = `R${s.id}-${cycle}-${s.fails || 0}`;
  const was = await getPay(env, pid);
  if (was?.keyId) return { already: true };
  // a try whose outcome is unknown is repeated with the amount it was made with, whatever the price is now
  const amount = s.unclear?.pid === pid ? s.unclear.amount : s.amount;
  const c = was?.status === "failed" ? { out: "declined" } : await chargeOnce(env, D, p, s, pid, amount);
  if (!(await sub.lock.keep())) return { skipped: true, reason: "lock lost" };   // the next run looks the payment up
  if (c.out === "unclear") return unclearRenewal(env, D, sub, pid, amount, c);
  return finishRenewal(env, D, sub, pid, c.out === "paid" ? c.payment : null, cycle, amount);
}
// One charge, and what became of it: {out: "paid", payment} | {out: "declined"} | {out: "unclear", code}.
async function chargeOnce(env, D, p, s, pid, amount) {
  let n = 1;
  try { n = (await D.stats(env, "/take", { items: [{ name: "pay:try:" + pid, ttl: TTL.tries }] }))?.n?.["pay:try:" + pid] || 1; } catch { /* as a first try */ }
  const look = async () => {
    const f = await p.fetchPayment(env, { pid });
    if (f.ok && f.payment?.status === "paid") return { out: "paid", payment: f.payment };
    if (f.ok && ["failed", "cancelled"].includes(f.payment?.status)) return { out: "declined" };
    return f.status === 404 ? null : { out: "unclear", code: f.code || f.status || f.payment?.status };   // null: no such payment
  };
  if (n > 1) { const was = await look(); if (was) return was; }
  const c = await p.charge(env, { billingKey: s.billingKey, customerKey: s.customerKey, pid, amount, orderName: orderName(s.plan, "sub"), idem: n > 1 ? pid + "-a" + n : pid });
  if (c.ok && c.payment?.status === "paid") return { out: "paid", payment: c.payment };
  return (await look()) || (p.declined(c) ? { out: "declined" } : { out: "unclear", code: c.code || c.status });
}
// Nobody knows yet whether the card was charged: not a failure. Still due, so the next hour asks and tries again.
async function unclearRenewal(env, D, sub, pid, amount, c) {
  const s = sub.s, at = nowIso();
  if (s.unclear?.pid !== pid) {
    s.unclear = { pid, amount, since: at };
    await putSub(env, s);
    await D.audit(env, "카드 결제", "자동 결제 결과를 확인하지 못함", "구독 " + s.id + " · " + PLAN_NAME[s.plan] + " · " + s.provider + " " + (c.code || "연결 안 됨") + " · 한 시간마다 다시 확인해요. 계속되면 결제 회사 열쇠를 확인하세요");
  } else if (Date.now() - Date.parse(s.unclear.since) > UNCLEAR_DAYS * 864e5) {
    await expireSub(env, D, sub, pid, "자동 결제를 확인하지 못해 구독 종료", UNCLEAR_DAYS + "일 동안 확인 안 됨");
    return { ok: false, ended: true };
  }
  return { skipped: true, reason: "unclear" };
}
// A renewal's outcome is applied (or, after a cancellation, given back) and the lock dropped. pay: null = declined.
async function finishRenewal(env, D, sub, pid, pay, cycle, amount) {
  const before = structuredClone(sub.s);
  let r;
  if (pay && (await marks(env, D, sub.s.id)).stop) r = await undoRenewal(env, D, sub, pid, pay, before);
  else r = await applyRenewal(env, D, sub, pid, pay, cycle, amount);
  if (r.busy || r.already || r.again) return r;
  // a cancellation noted until this very step is not lost: the lock is only given back when there is none
  const x = await sub.lock.drop({ value: JSON.stringify(sub.s), flag: stopName(sub.s.id), done: endName(sub.s.id) });
  if (x.flagged) {
    r = r.ok ? await undoRenewal(env, D, sub, pid, pay, before) : (await endSub(env, D, sub, { why: "구매자가 해지" }), { ok: false, ended: true });
    await sub.lock.drop({ value: JSON.stringify(sub.s) });
  }
  sub.dropped = true;
  return r;
}
// The buyer cancelled while this renewal was being charged: the money goes back, the period's key (when there is one
// already) is blocked, and the subscription ends with the period paid before.
async function undoRenewal(env, D, sub, pid, pay, before) {
  const rec = await getPay(env, pid), keyId = rec?.keyId;
  sub.s = { ...before, payments: [...new Set([...(before.payments || []), pid])].slice(-100), keyIds: [...new Set([...(before.keyIds || []), ...(keyId ? [keyId] : [])])].slice(-50) };
  delete sub.s.unclear;
  const done = await giveBack(env, D, sub.s, pid, pay, "해지한 뒤의 자동 결제");
  if (!done) sub.s.refundDue = [...new Set([...(sub.s.refundDue || []), pid])];
  if (keyId) await D.revoke(env, keyId, "해지한 뒤의 자동 결제를 돌려줌", "webhook");
  await endSub(env, D, sub, { why: "구매자가 해지" });
  return { ok: false, returned: done, ended: true };
}
// A whole payment back to the buyer, whoever noticed it. True once the company confirms it.
async function giveBack(env, D, s, pid, pay, why) {
  const P = PROVIDERS[s.provider], look = async () => { const f = await P.fetchPayment(env, { pid, ppid: pay.ppid }); return f.ok && f.payment ? f.payment : null; };
  let now = await look(), ok = !!now && now.cancelled >= now.amount;
  if (!ok && now) {
    const r = await P.refund(env, { pid, ppid: pay.ppid, full: true, amount: now.amount, left: now.amount - now.cancelled, reason: why, idem: pid + "-back-" + Date.now() });   // looked up just now: the whole of it can only go back once
    now = r.ok && r.payment ? r.payment : await look();
    ok = !!now && now.cancelled >= now.amount;
  }
  const was = await getPay(env, pid), at = nowIso();
  if (ok || !was?.refundDue) {
    const rec = { refunds: [], receipt: pay.receipt || "", paidAt: at, test: !!s.test, ...(was || {}), id: pid, provider: s.provider, ppid: pay.ppid, sub: s.id, plan: s.plan, kind: "renewal", amount: pay.amount,
                  status: ok ? "cancelled" : "paid", refunded: ok ? pay.amount : now?.cancelled || 0, refundDue: ok ? undefined : 1 };
    if (ok) rec.refunds = [...rec.refunds, { amount: pay.amount - (was?.refunded || 0), at, rule: "server", by: "server" }].slice(-20);
    delete rec.pendingKey;
    await putPay(env, rec);
    await D.audit(env, "카드 결제", ok ? "결제를 자동으로 돌려줌" : "결제를 돌려주지 못함(한 시간마다 다시 시도)", pid + " · " + won(pay.amount) + "원 · " + why);
  }
  return ok;
}
async function returnDue(env, D, id) {
  return withSub(env, D, id, async sub => {
    const s = sub.s, left = [];
    if (!s?.refundDue?.length) return {};
    for (const pid of s.refundDue) {
      let rec = await getPay(env, pid);   // a KV error throws: the list stays as it is
      if (rec?.keyId && !rec.refundDue && rec.status === "paid") continue;   // a period delivered (it was applied before the end): kept
      if (!rec) {
        if (s.lastPaid === pid) continue;
        // no record of it here: the company decides (a charge whose renewal lost its lock before it was written, or none)
        const f = await PROVIDERS[s.provider].fetchPayment(env, { pid });
        if (f.ok && f.payment?.status === "paid") rec = f.payment;
        else if (f.ok || f.status === 404) continue;   // nothing was charged, or it is back already
        else { left.push(pid); continue; }
      }
      if (!(await giveBack(env, D, s, pid, rec, "해지한 뒤의 자동 결제"))) left.push(pid);
    }
    if (left.length !== s.refundDue.length) { if (left.length) s.refundDue = left; else delete s.refundDue; await putSub(env, s); }
    return {};
  }, 0);
}
async function applyRenewal(env, D, sub, pid, pay, cycle, amount) {
  const s = sub.s, at = nowIso();
  if (pay && pay.amount === amount && !pay.problem && !(pay.test && !s.test)) {
    const lock = await first(env, D, "apply:" + pid, TTL.lock);
    if (lock === "down") return { again: true };
    if (lock === "taken") return { busy: true };
    const was = await getPay(env, pid);
    if (was?.keyId) return { already: true };
    // a renewal that could only be made after the old key had run out starts now, not in days nobody could use
    const start = Date.now() > Date.parse(addDaysIso(s.periodEnd, GRACE_DAYS)) ? at : s.periodEnd, end = periodEnd(s.plan, start), test = !!s.test;
    const expires = test ? iso(Math.min(Date.parse(addDaysIso(end, GRACE_DAYS)), Date.now() + 864e5)) : addDaysIso(end, GRACE_DAYS);
    const rec = { ...(was || {}), id: pid, provider: s.provider, ppid: pay.ppid, sub: s.id, plan: s.plan, kind: "renewal", amount,
                  status: "paid", refunded: 0, refunds: [], receipt: pay.receipt || "", paidAt: at, test };
    const key = await issueOnce(env, D, rec, { plan: tierOf(s.plan), email: "", expires, test, sub: s.id, src: "subscription",
                                               note: PLAN_NAME[s.plan] + " 자동 갱신 · " + s.provider });
    const id = await D.keyId(key);
    rec.keyId = id; delete rec.pendingKey;
    Object.assign(s, { status: "active", periodStart: start, periodEnd: end, next: end, cycle, fails: 0, lastPaid: pid,
                       keyIds: [...new Set([...(s.keyIds || []), id])].slice(-50), payments: [...new Set([...(s.payments || []), pid])].slice(-100) });
    delete s.failedAt; delete s.failure; delete s.unclear;
    await env.LICENSES.put("sub:" + s.id, key);
    await D.addSubKey(env, s.id, id);
    await putSub(env, s);
    await putPay(env, rec);
    await D.audit(env, "카드 결제", "자동 갱신", "구독 " + s.id + " · " + PLAN_NAME[s.plan] + " · " + won(amount) + "원 · " + id);
    return { ok: true, key, id };
  }
  // failed (declined, or a payment that is not the subscription's: that one is given back and counted as a failure)
  delete s.unclear;
  if (pay) { if (!(await giveBack(env, D, s, pid, pay, pay.problem || "구독 금액과 다른 결제"))) s.refundDue = [...new Set([...(s.refundDue || []), pid])]; }
  else await recordPay(env, { id: pid, provider: s.provider, ppid: "", sub: s.id, plan: s.plan, kind: "renewal", amount, status: "failed", failedAt: at });
  s.fails = (s.fails || 0) + 1;
  s.failedAt = at;
  if (s.fails > RETRY_AFTER_DAYS.length) {
    await expireSub(env, D, sub, pid, "자동 결제 실패로 구독 종료", s.fails + "회 실패");
    return { ok: false, ended: true };
  }
  Object.assign(s, { status: "past_due", next: addDaysIso(s.periodEnd, RETRY_AFTER_DAYS[s.fails - 1]),
                     payments: [...new Set([...(s.payments || []), pid])].slice(-100) });
  await putSub(env, s);
  await D.audit(env, "카드 결제", "자동 결제 실패", "구독 " + s.id + " · " + PLAN_NAME[s.plan] + " · " + s.fails + "회째 · 다음 시도 " + s.next);
  return { ok: false, retry: s.next };
}
async function expireSub(env, D, sub, pid, what, how) {
  const s = sub.s;
  Object.assign(s, { status: "expired", next: "", endedAt: nowIso(), payments: [...new Set([...(s.payments || []), pid])].slice(-100) });
  await mark(env, D, endName(s.id));
  await env.LICENSES.delete("sub:" + s.id);
  await env.LICENSES.put("subplan:" + s.id, s.plan, { expirationTtl: KEEP_PAID });   // from now on no longer than the subscription's record
  if (s.member) await env.LICENSES.delete("pay:m:" + s.member);
  await putSub(env, s);
  await PROVIDERS[s.provider].deleteBilling(env, { billingKey: s.billingKey }).catch(() => {});
  await D.audit(env, "카드 결제", what, "구독 " + s.id + " · " + PLAN_NAME[s.plan] + " · " + how);
}

// ---------------------------------------------------------------- webhooks
// POST /pay/webhook/<provider>: signature (constant-time) and send time first, then once per event, then the payment
// is fetched from the company (the body is never trusted for state or amount).
async function webhook(req, env, D, prov) {
  const json = D.json, p = PROVIDERS[prov];
  if (!p || (prov === "mock" ? !mockOn(env, await D.salesMode(env)) : !p.configured(env))) return json({ error: "not found" }, 404);
  const raw = await req.text();
  if (raw.length > 65536) return json({ error: "too large" }, 413);
  const v = await p.verifyWebhook(env, req.headers, raw, Date.now());
  if (!v.ok) return json({ error: v.reason === "time" ? "stale" : "bad signature" }, 401);
  let b;
  try { b = JSON.parse(raw); } catch { return json({ error: "bad json" }, 400); }
  // Replay protection: an event handled before is answered without doing anything. The marker is written only after it
  // was handled, so a delivery that failed (503) is handled when the company sends it again; two copies arriving at
  // the same moment both go through, and the steps below (one key per payment, one refund at a time) keep that harmless.
  const evName = "pay:evt:" + prov + ":" + (await sha256hex(v.id)).slice(0, 32);
  if (await seenEvent(env, D, evName)) return json({ ok: true, ignored: "repeat" });
  const r = await handleEvent(env, D, prov, p.mapWebhook(b));
  if (r.retry) return json({ error: "try again" }, 503);
  if ((await first(env, D, evName.slice(4), TTL.evt)) === "down") await env.LICENSES.put(evName, "1", { expirationTtl: TTL.evt });
  return json({ ok: true, ...(r.ignored ? { ignored: r.ignored } : {}) });
}
async function seenEvent(env, D, name) {
  try {
    const r = await D.stats(env, "/peek", { names: [name] });
    if ((Number(r?.n?.[name]) || 0) > 0) return true;
  } catch { /* KV below */ }
  return (await env.LICENSES.get(name)) !== null;
}
async function handleEvent(env, D, prov, ev) {
  if (ev.type === "billing_deleted") {
    const id = ev.billingKey ? await env.LICENSES.get(await bkName(ev.billingKey)) : null;
    const s = id ? await getSub(env, id) : null;
    if (!s || s.provider !== prov) return { ignored: "unknown billing key" };
    await cancelSub(env, D, s.id, { by: "company", why: "결제 회사에서 카드 등록이 지워짐", skipCompany: true });
    return {};   // a renewal in flight sees the note (cancelSub)
  }
  if (ev.type !== "payment" || !PID_RE.test(ev.pid || "")) return { ignored: ev.what || "event" };
  const f = await PROVIDERS[prov].fetchPayment(env, { pid: ev.pid, ppid: ev.ppid });
  if (!f.ok) return f.status === 0 || f.status >= 500 ? { retry: true } : { ignored: "unknown payment" };
  const pay = f.payment;
  if (CODE_RE.test(ev.pid)) {
    const o = await D.getOrder(env, ev.pid);
    if (!o || o.method !== "pg" || o.provider !== prov) return { ignored: "unknown order" };
    if (pay.status === "paid" && o.status === "requested") {
      // a subscription's first charge is made only after o.sub is stored: an order without it is an old copy (KV here
      // is behind). The company sends it again; the hourly run (checkPending) does not wait for that either.
      if (o.kind === "sub" && !o.sub) return { retry: true };
      const r = await settle(env, D, o, pay, prov);
      return r.busy || r.again ? { retry: true } : {};
    }
    if (pay.status === "paid" && o.status === "rejected") return (await returnClosed(env, D, o, pay, prov)).again ? { retry: true } : {};
  } else if (pay.status === "paid") {   // a renewal the cron charged but could not finish
    const m = /^R(9\d{18})-(\d+)-\d$/.exec(ev.pid), have = m ? await getSub(env, m[1]) : null;
    if (!have || have.provider !== prov) return { ignored: "unknown subscription" };
    const r = await withSub(env, D, m[1], async sub => {
      const s = sub.s, rec = await getPay(env, ev.pid);
      // applied already (the record says so, or the subscription's newest copy, handed on with the lock, while KV here
      // does not show the payment's record yet): nothing to do
      if (rec?.keyId || rec?.status === "cancelled" || s.lastPaid === ev.pid) return {};
      if (RUNS.includes(s.status) && Number(m[2]) === (s.cycle || 1) + 1)
        return finishRenewal(env, D, sub, ev.pid, pay, Number(m[2]), s.unclear?.pid === ev.pid ? s.unclear.amount : s.amount);
      // the subscription ended meanwhile, or another try already paid this period: the buyer gets this one back
      if (!rec?.refundDue && !(await giveBack(env, D, s, ev.pid, pay, "구독에 쓰이지 않은 자동 결제"))) { s.refundDue = [...new Set([...(s.refundDue || []), ev.pid])]; await putSub(env, s); }
      return {};
    });
    if (r.lock || r.busy || r.again) return { retry: true };
  }
  if (pay.status === "cancelled" || pay.status === "partial_cancelled") return refundedAtCompany(env, D, ev.pid, pay);
  return {};
}
// A cancellation the seller made in the company's own console: the server learns it from the webhook and does what a
// refund does here (keys blocked, subscription ended), once.
async function refundedAtCompany(env, D, pid, pay) {
  const r = await withPay(env, D, pid, async (rec, sub) => {
    if (!rec?.keyId || (rec.refunded || 0) >= pay.cancelled) return {};
    const amt = await noteRefund(env, D, rec, pay, { rule: "company", by: "webhook" }, sub);
    await D.audit(env, "카드 결제", "결제 회사에서 환불됨", pid + " · " + won(amt) + "원 · " + rec.keyId);
    return {};
  });
  return r.lock ? { retry: true } : {};
}
/** fn(record, sub) as the only one working on this payment: under its subscription's lock, or its own. */
async function withPay(env, D, pid, fn) {
  const rec = await getPay(env, pid);
  return rec?.sub ? withSub(env, D, rec.sub, async sub => fn(await getPay(env, pid), sub)) : locked(env, D, "one:" + pid, async () => fn(await getPay(env, pid), {}));
}
// What the company says was paid back becomes the record: payment, key, subscription, order. -> the amount new to it.
async function noteRefund(env, D, rec, pay, { rule, by }, sub) {
  const amt = pay.cancelled - (rec.refunded || 0);
  rec.refunds = [...(rec.refunds || []), { amount: amt, at: nowIso(), rule, by }].slice(-20);
  rec.refunded = pay.cancelled;
  rec.status = rec.refunded >= rec.amount ? "cancelled" : "partial_cancelled";
  delete rec.refundDue; delete rec.refundTry;
  if (pay.receipt) rec.receipt = pay.receipt;
  await putPay(env, rec);
  await afterRefund(env, D, rec, by, sub);
  return amt;
}

// ---------------------------------------------------------------- refunds
// Amounts come only from rules the licence agreement or the law already fixes; where they do not fix an amount the
// seller has to type it (the server never makes one up):
//   withdrawal    제9조 제1항: 청약철회 within the refund days (support settings, never under 7) of the key -> the whole
//                 amount, also when the key was registered and used
//   blocked       제9조의2 제4항: a game or feature the buyer could use was blocked or removed afterwards by the seller,
//                 asked within 30 days of that day -> everything paid for the period that day fell in, and each
//                 renewal charged after it (refundHeld), each once
//   defect        제9조 제3항: 표시·광고 또는 계약과 다른 경우, within 3 months of receiving it -> the whole amount
//   midterm       제9조의2 제2항: 기간 중 해지 -> the amount the seller worked out under the law and 소비자분쟁해결기준 (required)
//   seller_fault  제9조의2 제3항: 판매자 귀책 -> the amount the seller worked out (required)
// asked (YYYY-MM-DD, default today): the day the buyer asked; a refund made later than that is still in time.
// Every refund blocks the payment's key (제9조 제4항) and ends its subscription; one at a time per subscription (its
// lock); never more than what is left of the payment. The company is asked first what was already paid back: a refund
// whose answer was lost is found there and recorded, not made again.
export const REFUND_RULES = {
  withdrawal: { article: "제9조 제1항", full: true }, blocked: { article: "제9조의2 제4항", full: true }, defect: { article: "제9조 제3항", full: true },
  midterm: { article: "제9조의2 제2항", full: false }, seller_fault: { article: "제9조의2 제3항", full: false },
};
export const LEGAL_WITHDRAW_DAYS = 7, BLOCKED_DAYS = 30;
const kstDay = ms => new Date(ms + 9 * 36e5).toISOString().slice(0, 10);
const dayPlus = (day, n) => new Date(Date.parse(day + "T00:00:00Z") + n * 864e5).toISOString().slice(0, 10);
const isDay = d => typeof d === "string" && /^\d{4}-\d\d-\d\d$/.test(d) && !Number.isNaN(Date.parse(d + "T00:00:00Z")) && dayPlus(d, 0) === d;
const AGAIN_REFUND = "다시 누르면 먼저 결제 회사에 확인하고, 이미 환불됐으면 또 환불하지 않아요";
export async function refundPayment(env, D, b) {
  const pid = String(b.payment ?? ""), rule = String(b.rule ?? "");
  if (!Object.hasOwn(REFUND_RULES, rule)) return { status: 400, error: "환불 근거(rule)를 고르세요: withdrawal(제9조 제1항), blocked(제9조의2 제4항), defect(제9조 제3항), midterm(제9조의2 제2항), seller_fault(제9조의2 제3항)" };
  if (!(await getPay(env, pid))) return { status: 404, error: "결제를 찾지 못했어요" };
  const r = await withPay(env, D, pid, (rec, sub) => refundHeld(env, D, b, pid, rule, rec, sub));
  if (r.lock === "taken") return { status: 409, error: "이 결제나 구독의 다른 작업(자동 결제, 환불)을 처리하는 중이에요. 잠시 뒤 다시 하세요" };
  if (r.lock === "down") return { status: 503, error: "저장소에 연결하지 못해서 환불하지 않았어요. 잠시 뒤 다시 시도하세요" };
  return r;
}
async function refundHeld(env, D, b, pid, rule, rec, sub) {
  const R = REFUND_RULES[rule], P = PROVIDERS[rec?.provider];
  if (!P) return { status: 404, error: "결제를 찾지 못했어요" };
  if (!["paid", "partial_cancelled"].includes(rec.status)) return { status: 409, error: rec.status === "cancelled" ? "이미 전액 환불한 결제예요" : "환불할 수 있는 결제가 아니에요 (" + rec.status + ")" };
  const left = rec.amount - (rec.refunded || 0);
  if (left <= 0) return { status: 409, error: "이미 전액 환불한 결제예요" };
  const today = kstDay(Date.now()), got = kstDay(Date.parse(rec.paidAt)), asked = b.asked ? String(b.asked) : today;
  if (!isDay(asked) || asked > today || asked < got) return { status: 400, error: "구매자가 요청한 날을 다시 확인하세요(키를 받은 날부터 오늘까지)" };
  if (rule === "withdrawal") {
    const limit = Math.max(LEGAL_WITHDRAW_DAYS, Number((await D.supportConfig(env))?.refundDays) || 0);
    if (asked > dayPlus(got, limit)) return { status: 409, error: `키를 받은 날부터 ${limit}일이 지났어요(제9조 제1항). 다른 근거(제9조 제3항, 제9조의2)를 고르세요` };
  }
  if (rule === "blocked") {
    const changed = String(b.changed ?? "");
    if (!isDay(changed) || changed > today) return { status: 400, error: "게임이나 기능이 막힌 날(YYYY-MM-DD)을 넣어 주세요" };
    if (asked > dayPlus(changed, BLOCKED_DAYS)) return { status: 409, error: `바뀐 날부터 ${BLOCKED_DAYS}일이 지났어요(제9조의2 제4항). 법이 정한 권리는 그대로예요: 제9조 제3항이나 제9조의2 제2항 · 제3항으로 처리하세요` };
    // A subscription: the payment of the period the day fell in, and every renewal charged after it (the next charge
    // should have ended with the block, 제9조의2 제4항), each in full and once. A period that was over before is not.
    const s = sub.s, ids = s?.payments || [], at = ids.indexOf(pid);
    let from = -1;
    if (s && at >= 0) for (let i = 0; i < ids.length; i++) {
      const p = ids[i] === pid ? rec : await getPay(env, ids[i]);
      if (p?.keyId && p.paidAt && kstDay(Date.parse(p.paidAt)) <= changed) from = i;   // a period delivered, started by that day
    }
    if (at < 0 ? changed < got : from < 0) return { status: 409, error: "결제하기 전에 이미 막혀 있던 것이에요(제9조의2 제4항은 구매한 뒤의 변경만). 표시와 달랐다면 제9조 제3항을 고르세요" };
    if (at >= 0 && at < from) return { status: 409, error: "막히기 전에 끝난 기간의 결제예요. 막힌 날이 든 기간의 결제(" + ids[from] + ")와 그 뒤의 자동 결제를 고르세요" };
  }
  if (rule === "defect" && Date.now() > Date.parse(periodEnd("monthly", periodEnd("monthly", periodEnd("monthly", rec.paidAt)))))
    return { status: 409, error: "받은 날부터 3개월이 지났어요(제9조 제3항). 제9조의2 근거로 금액을 정해 주세요" };
  let amount = left;
  // the dashboard sends the amount the seller confirmed: a full refund of anything else is not made
  if (R.full && b.amount != null && Number(b.amount) !== left)
    return { status: 409, error: `남은 금액이 ${won(left)}원으로 바뀌었어요. 결제를 다시 열어 확인하세요` };
  if (!R.full) {
    amount = Number(b.amount);
    if (!Number.isInteger(amount) || amount < 1 || amount > left)
      return { status: 400, error: `${R.article}은 금액을 정해 두지 않았어요. 관계 법령과 소비자분쟁해결기준으로 계산한 금액(1~${won(left)}원)을 넣어 주세요` };
  }
  const reason = String(b.reason ?? "").trim().slice(0, 100) || R.article + " 환불", by = b.by || "admin";
  const look = async () => { const f = await P.fetchPayment(env, { pid, ppid: rec.ppid }); return f.ok && f.payment?.pid === pid ? f.payment : null; };
  const answer = more => ({ ok: true, refunded: rec.refunded, left: rec.amount - rec.refunded, state: rec.status, ...more });
  const before = await look();
  if (!before) return { status: 502, error: "결제 회사에서 이 결제를 확인하지 못해서 환불하지 않았어요. 잠시 뒤 다시 시도하세요" };
  if (before.cancelled > (rec.refunded || 0)) {   // an earlier refund whose answer never came, or one made in the company's console
    const was = await noteRefund(env, D, rec, before, { rule, by }, sub);
    await D.audit(env, "admin", "카드 환불 확인", pid + " · 결제 회사에 이미 " + won(was) + "원이 환불되어 있어서 기록만 맞춤 · " + R.article);
    return was === amount ? answer({ already: true })
         : { status: 409, error: `결제 회사에 이미 ${won(was)}원이 환불되어 있어서 기록만 맞췄어요. 이번에는 환불하지 않았어요. 결제를 다시 열어 확인하세요` };
  }
  // The company answers a repeated idempotency key with its first answer, an error too: the same key only while the
  // try before may still be under way, a new one after that (what was paid back is known from the lookup above).
  const t0 = rec.refundTry, idem = t0 && t0.amount === amount && t0.had === before.cancelled && Date.now() - Date.parse(t0.at) < 600e3 ? t0.idem : pid + "-rf" + ((rec.refunds || []).length + 1) + "-" + hex(6);
  let r = await P.refund(env, { pid, ppid: rec.ppid, amount, full: amount === left && (rec.refunded || 0) === 0, left: before.amount - before.cancelled, reason, idem }), now = r.ok ? r.payment : null;
  if (!now || now.cancelled < before.cancelled + amount) {   // no (clear) answer: what the company has now decides
    now = await look();
    if (!now || now.cancelled <= before.cancelled) {
      const no = now && r.status >= 400 && r.status < 500;
      if (!no) { rec.refundTry = { amount, had: before.cancelled, idem, at: nowIso() }; await putPay(env, rec); }
      await D.audit(env, "카드 결제", no ? "환불 실패" : "환불 결과를 확인하지 못함", pid + " · " + won(amount) + "원 · " + rec.provider + " " + (r.status || "연결 안 됨") + (r.code ? " " + r.code : ""));
      return { status: 502, error: no ? "결제 회사가 환불을 받지 않았어요 (" + (r.code || r.status) + ")" : "결제 회사의 답을 확인하지 못했어요. " + AGAIN_REFUND };
    }
  }
  await noteRefund(env, D, rec, now, { rule, by }, sub);
  await D.audit(env, "admin", "카드 환불", pid + " · " + won(amount) + "원 · " + R.article + " · " + (rec.keyId || "키 없음"));
  return answer();
}
async function afterRefund(env, D, rec, who, sub) {   // sub: the subscription, its lock held
  if (rec.sub) {
    await D.revokeSub(env, rec.sub, "환불", who === "webhook" ? "webhook" : "admin");
    if (sub.s && !["refunded", "expired"].includes(sub.s.status)) await endSub(env, D, sub, { by: who, why: "환불", status: "refunded" });
  }
  if (rec.keyId && (await env.LICENSES.get("revoked:" + rec.keyId)) === null) await D.revoke(env, rec.keyId, "환불", who);
  const code = rec.order || "";
  if (code) {
    const o = await D.getOrder(env, code);
    if (o?.status === "approved") { o.status = "refunded"; o.refundedAt = nowIso(); await D.putOrder(env, o); }
    for (const k of ["session:" + code, "bundle:" + code]) if ((await env.LICENSES.get(k)) !== null) await env.LICENSES.delete(k);
  }
  if (rec.keyId) await D.webhookRefund(env, rec.keyId).catch(() => {});   // closes an open refund request naming the key
}

// ---------------------------------------------------------------- cancellation
// Stops future charges: the billing key is deleted at the company (a failure is logged for the seller, and no charge is
// made anyway: the cron only charges "active" and "past_due"), the subscription runs to the end of its paid period.
// It is noted first, in the object every data centre asks: from then on nothing is charged, and a charge on its way is
// given back (finishRenewal). When that renewal still holds the lock after a few seconds, the answer is ok all the same
// (pending: true): the renewal ends the subscription itself.
export async function cancelSub(env, D, id, opt = {}) {
  const have = await getSub(env, id);
  if (!have) return { ok: false, reason: "no subscription" };
  if (ENDED.includes(have.status)) return { ok: true, already: true, cancelAt: have.cancelAt || have.periodEnd || "" };
  const noted = await mark(env, D, stopName(id));
  const r = await withSub(env, D, id, sub => endSub(env, D, sub, opt));
  if (r.lock === "down" || (r.lock && !noted)) return endSub(env, D, { s: await getSub(env, id) }, opt);   // renewals do not run without the object either
  if (r.lock) return { ok: true, pending: true, cancelAt: have.periodEnd || "" };
  return r;
}
async function endSub(env, D, sub, { by = "user", why = "", status = "cancelled", skipCompany = false } = {}) {
  const s = sub.s;
  if (!s) return { ok: false, reason: "no subscription" };
  if (ENDED.includes(s.status) && status === "cancelled") return { ok: true, already: true, cancelAt: s.cancelAt || s.periodEnd || "" };
  await mark(env, D, stopName(s.id));
  await mark(env, D, endName(s.id));
  let company = { ok: true };
  if (!skipCompany && s.billingKey && PROVIDERS[s.provider]) company = await PROVIDERS[s.provider].deleteBilling(env, { billingKey: s.billingKey }).catch(() => ({ ok: false }));
  delete s.unclear;
  // a renewal of the next period may have charged the card while it lost its lock (the object away): the hourly run
  // asks the company once and gives such a charge back (returnDue); nothing charged, nothing done
  if (RUNS.includes(s.status) && s.cycle) s.refundDue = [...new Set([...(s.refundDue || []), `R${s.id}-${s.cycle + 1}-${s.fails || 0}`])];
  Object.assign(s, { status, next: "", cancelAt: s.periodEnd || nowIso(), cancelledAt: nowIso(), cancelledBy: by });
  await putSub(env, s);
  await env.LICENSES.delete("sub:" + s.id);   // /renew: no newer key; the current key runs to its end
  await env.LICENSES.put("subplan:" + s.id, s.plan, { expirationTtl: KEEP_PAID });   // from now on no longer than the subscription's record
  if (s.member) await env.LICENSES.delete("pay:m:" + s.member);
  await D.audit(env, by === "user" ? "app" : by === "admin" ? "admin" : "webhook", "구독 해지",
                "구독 " + s.id + " · " + PLAN_NAME[s.plan] + (why ? " · " + why : "") + (company.ok ? "" : " · 결제 회사에서 카드 등록을 지우지 못함(자동 결제는 하지 않음)"));
  return { ok: true, cancelAt: s.cancelAt, company: !!company.ok };
}

// ---------------------------------------------------------------- what a key holder sees
function subView(env, s, at = Date.now()) {
  const ended = ["expired", "refunded"].includes(s.status) || (s.status === "cancelled" && Date.parse(s.cancelAt || 0) <= at);
  const next = ["active", "past_due"].includes(s.status) && s.next ? s.next : "";
  const nd = /yearly$/.test(s.plan) ? NOTICE_DAYS.yearly : NOTICE_DAYS.monthly;
  return { id: s.id, provider: s.provider, plan: s.plan, planName: PLAN_NAME[s.plan], amount: s.amount,
           status: ended ? "ended" : s.status, periodEnd: s.periodEnd || "", cancelAt: s.cancelAt || "",
           // pre-renewal notice data for the app, the site and mail: the date and the amount of the next charge
           next: next ? { date: next, amount: s.amount, noticeFrom: addDaysIso(next, -nd) } : null,
           ...(s.status === "past_due" ? { retry: { fails: s.fails, next: s.next } } : {}),
           canCancel: ["active", "past_due"].includes(s.status), test: !!s.test };
}
const links = env => ({ manage: (env.PUBLIC_URL || "") + "/pay/manage", history: (env.PUBLIC_URL || "") + "/pay/manage#history" });

// POST /pay/subscription {key} -> {subscription: {...} | null, key: {plan, expires}, manage, history}
// Any key this server issued (also expired or blocked: the holder may still want to see it), proven by its signed text.
async function subscriptionView(req, env, D) {
  const json = D.json;
  if (await D.overIp(req, env, "payread", LIMIT.read)) return json({ error: "busy" }, 429);
  const h = await D.ownedKey(env, (await body(req)).key);
  if (!h) return json({ error: "key" }, 403);
  const base = { key: { plan: h.payload.plan || "premium", expires: h.payload.expires || "", revoked: h.revoked }, ...links(env) };
  const sub = String(h.meta.sub || "");
  if (isPaySub(sub)) {
    const s = await getSub(env, sub);
    return json({ ...base, subscription: s ? subView(env, s) : null });
  }
  if (/^\d{1,20}$/.test(sub)) {   // a Lemon Squeezy subscription: what this server knows of it
    const plan = await env.LICENSES.get("subplan:" + sub), on = (await env.LICENSES.get("sub:" + sub)) !== null;
    return json({ ...base, subscription: { id: sub, provider: "lemonsqueezy", plan: plan || "", planName: PLAN_NAME[plan] || "",
                                           amount: null, status: on ? "active" : "ended", next: null, canCancel: on } });
  }
  return json({ ...base, subscription: null });
}

// POST /pay/history {key} | {token}: the payments and orders of that key (its subscription, or the order it came from),
// or of every key a member's account holds. Nothing of anyone else: only what a held key or a member session proves.
async function history(req, env, D) {
  const json = D.json;
  if (await D.overIp(req, env, "payread", LIMIT.read)) return json({ error: "busy" }, 429);
  const b = await body(req);
  const owned = [];
  if (b.key) { const h = await D.ownedKey(env, b.key); if (!h) return json({ error: "key" }, 403); owned.push(h.meta); }
  else if (typeof b.token === "string" && b.token) {
    const r = await D.accounts(env, "keys", { token: b.token }, undefined, D.accountDeps).catch(() => ({ error: "unavailable" }));
    if (r.error) return json({ error: r.error === "session" ? "session" : "unavailable" }, r.status || 401);
    for (const k of (r.keys || []).slice(0, 20)) { const m = (await env.LICENSES.getWithMetadata("lic:" + k.id))?.metadata; if (m) owned.push(m); }
  } else return json({ error: "bad request" }, 400);
  const items = [], seen = new Set(), add = x => { if (!seen.has(x.id)) { seen.add(x.id); items.push(x); } };
  for (const m of owned) {
    const sub = String(m.sub || "");
    if (isPaySub(sub)) {
      const s = await getSub(env, sub);
      for (const pid of (s?.payments || []).slice(-50)) { const p = await getPay(env, pid); if (p) add(payRow(p)); }
    }
    const code = (/^SB-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}/.exec(String(m.note || "")) || [])[0];
    if (code && !seen.has(code)) {
      const p = await getPay(env, code);
      if (p) add(payRow(p));
      else { const o = await D.getOrder(env, code); if (o) add({ id: code, at: o.approvedAt || o.at, plan: o.plan, planName: PLAN_NAME[o.plan] || o.plan,
                                                              method: o.method || "manual", status: o.status, amount: o.amount ?? null, receipt: "" }); }
    }
  }
  items.sort((a, b) => String(b.at).localeCompare(String(a.at)));
  return json({ items: items.slice(0, 50) });
}
const payRow = p => ({ id: p.id, at: p.paidAt || p.failedAt || p.updated || "", plan: p.plan, planName: PLAN_NAME[p.plan] || p.plan, method: p.provider,
                       kind: p.kind, status: p.status, amount: p.amount, refunded: p.refunded || 0, receipt: p.receipt || "" });

// POST /pay/cancel {key}: the holder of a key of a subscription stops its renewals (self-service, no reason asked).
// A blocked key may still stop a subscription that runs: its holder must never be charged for a key that does not work.
// Errors: 403 "key" (not a key of this server, or a blocked one with nothing left to stop), 404 "no subscription", 409 "ended" (it ended already: expired,
// refunded, or the key's period is over), 429 "busy". Repeating a cancel answers ok with already: true.
async function userCancel(req, env, D) {
  const json = D.json;
  if (await D.overIp(req, env, "paycancel", LIMIT.cancel)) return json({ error: "busy" }, 429);
  const h = await D.ownedKey(env, (await body(req)).key);
  if (!h) return json({ error: "key" }, 403);
  const sub = String(h.meta.sub || "");
  const s = isPaySub(sub) ? await getSub(env, sub) : null;
  if (h.revoked && !(s && RUNS.includes(s.status))) return json({ error: "key" }, 403);
  if (isPaySub(sub)) {
    if (!s) return json({ error: "no subscription" }, 404);
    if (["expired", "refunded"].includes(s.status)) return json({ error: "ended" }, 409);
    if (s.status === "cancelled") return json({ ok: true, already: true, cancelAt: s.cancelAt || "" });
    await D.takePublic(env, 2, [], false);   // counted, never refused: stopping charges must not wait for tomorrow's share
    const r = await cancelSub(env, D, sub, { by: "user", why: "구매자가 해지" });
    return json({ ok: r.ok, cancelAt: r.cancelAt || "", ...(r.pending ? { pending: true } : {}) });
  }
  if (/^\d{1,20}$/.test(sub)) {   // Lemon Squeezy
    if ((await env.LICENSES.get("sub:" + sub)) === null) return json({ error: "ended" }, 409);
    const r = await LEGACY.lemonsqueezy.cancel(env, D, sub, "구매자가 해지");
    return json({ ok: !!r.ok, ...(r.ok ? {} : { error: "manual", message: "판매자가 직접 해지해요. 고객센터로 알려 주세요." }) }, r.ok ? 200 : 502);
  }
  return json({ error: "no subscription" }, 404);
}

// GET /pay/manage: the self-service page (/help links here): status, next charge, history with receipts, cancel.
// The key goes in a POST body, never in the address.
function managePage() {
  const nonce = nonceOf();
  return page("SystemBoost 구독 관리", `<h1>구독 관리</h1>
<p>라이선스 키를 붙여 넣으면 구독 상태, 다음 결제일과 금액, 결제 내역을 볼 수 있고 구독을 해지할 수 있어요. 키는 확인에만 쓰고 저장하지 않아요.
키는 앱의 '★ 플랜'에서 복사할 수 있어요.</p>
<textarea id="key" placeholder="라이선스 키"></textarea><p><button id="show">상태 보기</button><button class="alt" id="hist">결제 내역</button></p>
<div id="out"></div><div id="history"></div>
<p class="m">계좌이체 · 직접 결제로 산 키는 자동으로 결제되지 않아 해지할 것이 없어요(사용권 계약 제3조 제3항). 해지해도 이미 결제한 기간이 끝날 때까지 써요.
환불은 <a href="/help">도움말 페이지</a>의 고객센터에서 요청해요(제9조, 제9조의2).</p>
<script nonce="${nonce}">
const $ = id => document.getElementById(id), won = n => n == null ? "-" : n.toLocaleString("ko-KR") + "원";
const day = s => s ? new Date(s).toLocaleDateString("ko-KR") : "-";
const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const post = (p, b) => fetch(p, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(b) }).then(r => r.json());
const ST = { active: "이용 중", past_due: "결제 실패 · 다시 시도 중", cancelled: "해지됨(기간 끝까지 이용)", ended: "끝남", pending: "결제 대기" };
async function show() {
  const r = await post("/pay/subscription", { key: $("key").value.trim() });
  if (r.error) { $("out").innerHTML = '<div class="box">키를 확인하지 못했어요.</div>'; return; }
  const s = r.subscription;
  if (!s) { $("out").innerHTML = '<div class="box">이 키는 자동 결제 구독이 아니에요. 만료: ' + day(r.key.expires) + '</div>'; return; }
  $("out").innerHTML = '<div class="box"><b>' + esc(s.planName) + '</b> · ' + esc(ST[s.status] || s.status) +
    (s.next ? '<br>다음 결제: ' + day(s.next.date) + ' · ' + won(s.next.amount) : '') +
    (s.cancelAt ? '<br>이용 끝: ' + day(s.cancelAt) : '') + (s.retry ? '<br>결제가 되지 않아 ' + day(s.retry.next) + '에 다시 시도해요' : '') +
    (s.canCancel ? '<p><button id="cancel">구독 해지</button></p>' : '') + '</div>';
  const c = $("cancel");
  if (c) c.addEventListener("click", async () => {
    if (!confirm("구독을 해지할까요? 다음 자동 결제가 멈추고, 이미 결제한 기간이 끝날 때까지 쓸 수 있어요.")) return;
    const x = await post("/pay/cancel", { key: $("key").value.trim() });
    $("out").innerHTML = '<div class="box">' + (x.ok ? "해지했어요. " + (x.cancelAt ? day(x.cancelAt) + "까지 쓸 수 있어요." : "") : "해지하지 못했어요. " + esc(x.message || "고객센터로 문의해 주세요.")) + '</div>';
  });
}
async function hist() {
  const r = await post("/pay/history", { key: $("key").value.trim() });
  if (r.error) { $("history").innerHTML = '<div class="box">키를 확인하지 못했어요.</div>'; return; }
  $("history").innerHTML = '<h2>결제 내역</h2><table><tr><th>날짜</th><th>플랜</th><th>금액</th><th>상태</th><th>영수증</th></tr>' +
    r.items.map(i => '<tr><td>' + day(i.at) + '</td><td>' + esc(i.planName) + '</td><td>' + won(i.amount) + (i.refunded ? ' (환불 ' + won(i.refunded) + ')' : '') +
      '</td><td>' + esc(i.status) + '</td><td>' + (/^https:\\/\\//.test(i.receipt) ? '<a href="' + esc(i.receipt) + '" rel="noreferrer" target="_blank">보기</a>' : '-') + '</td></tr>').join("") + '</table>';
}
$("show").addEventListener("click", show); $("hist").addEventListener("click", hist);
</script>`, { nonce });
}

// ---------------------------------------------------------------- the dashboard's API (/admin/api/pay/*)
// Routes: GET /pay/config, GET /pay/payments, GET /pay/subs?status=, GET /pay/sub?id=, GET /pay/payment?id=, GET /pay/upcoming?days=,
// POST /pay/cancel {sub, why}, POST /pay/refund {payment, rule, amount?, reason}. Billing keys are never shown, and the buyer only
// as a masked reference. The lists come from KV metadata: at most ADMIN_PAGES list calls a request, no get per row.
const ADMIN_PAGES = 5, ADMIN_ROWS = 300;   // 5,000 records read, 300 rows answered; `complete: false` says there were more
async function adminList(env, prefix) {
  const rows = [];
  let cursor;
  for (let i = 0; i < ADMIN_PAGES; i++) {
    const l = await env.LICENSES.list({ prefix, cursor, limit: 1000 });
    for (const k of l.keys) rows.push({ id: k.name.slice(prefix.length), m: k.metadata || {} });
    if (l.list_complete !== false) return { rows, complete: true };
    cursor = l.cursor;
  }
  return { rows, complete: false };
}
/** Who bought, without saying who: the start of the member id, else the ends of the key's number, else of the order code. */
export const maskBuyer = ({ member = "", keyId = "", order = "" }) =>
  member ? "회원 " + String(member).slice(0, 2) + "***" : keyId ? "키 " + keyId.slice(0, 4) + "…" + keyId.slice(-2) : order ? "주문 " + order.slice(0, 5) + "**…" : "기록 없음";
export async function payAdmin(env, D, route, b, url) {
  const strip = s => { const { billingKey, customerKey, member, ...v } = s; return { ...v, billingKey: billingKey ? "등록됨" : "" }; };
  switch (route) {
    case "GET /pay/config": {
      const mode = await D.salesMode(env);
      return { mode, offered: await offered(env, D, mode), mock: { on: mockOn(env, mode) },
               providers: Object.fromEntries(["toss", "portone"].map(p => [p, { name: PROVIDERS[p].name, configured: PROVIDERS[p].configured(env),
                 webhook: (env.PUBLIC_URL || "") + "/pay/webhook/" + p }])),
               legacy: { manual: await LEGACY.manual.configured(env, D), lemonsqueezy: await LEGACY.lemonsqueezy.configured(env) }, prices: PRICE_WON };
    }
    case "GET /pay/subs": {
      const want = url.searchParams.get("status") || "all", l = await adminList(env, "pay:s:");
      const out = l.rows.filter(r => want === "all" || r.m.st === want)
        .map(({ id, m }) => ({ id, status: m.st, next: m.nx, provider: m.pv, plan: m.pl, planName: PLAN_NAME[m.pl] || m.pl, periodEnd: m.pe, amount: m.am ?? null, test: !!m.te }))
        .sort((a, b) => String(b.periodEnd).localeCompare(String(a.periodEnd)));
      return { subs: out.slice(0, ADMIN_ROWS), total: out.length, complete: l.complete };
    }
    case "GET /pay/payments": {   // newest first
      const l = await adminList(env, "pay:p:");
      const out = l.rows.map(({ id, m }) => ({ id, at: m.at || "", status: m.st, amount: m.am ?? null, refunded: m.rf || 0, provider: m.pv, plan: m.pl, planName: PLAN_NAME[m.pl] || m.pl, kind: m.kd, sub: m.sb || "", test: !!m.te }))
        .sort((a, b) => String(b.at).localeCompare(String(a.at)));
      return { payments: out.slice(0, ADMIN_ROWS), total: out.length, complete: l.complete };
    }
    case "GET /pay/sub": {
      const s = await getSub(env, url.searchParams.get("id") || "");
      return s ? { sub: strip(s), view: subView(env, s), buyer: maskBuyer({ member: s.member, keyId: s.keyIds?.at(-1), order: s.order }) } : { status: 404, error: "구독을 찾지 못했어요" };
    }
    case "GET /pay/payment": {
      const p = await getPay(env, url.searchParams.get("id") || "");
      if (!p) return { status: 404, error: "결제를 찾지 못했어요" };
      const member = p.sub ? (await getSub(env, p.sub))?.member : p.order ? (await D.getOrder(env, p.order))?.member : "";
      return { payment: { ...p, pendingKey: undefined }, planName: PLAN_NAME[p.plan] || p.plan, left: Math.max(0, p.amount - (p.refunded || 0)),
               buyer: maskBuyer({ member, keyId: p.keyId, order: p.order }) };
    }
    case "GET /pay/upcoming": {   // pre-renewal notice data: charges in the next N days (default 30)
      const days = Math.min(Math.max(Number(url.searchParams.get("days")) || 30, 1), 400), until = Date.now() + days * 864e5, l = await adminList(env, "pay:s:");
      // the amount is the subscription's own (it may be an older price than the table's)
      const out = l.rows.filter(({ m }) => m.st === "active" && m.nx && Date.parse(m.nx) <= until)
        .map(({ id, m }) => ({ id, plan: m.pl, planName: PLAN_NAME[m.pl], date: m.nx, amount: m.am ?? null })).sort((a, b) => a.date.localeCompare(b.date));
      return { upcoming: out.slice(0, ADMIN_ROWS), total: out.length, complete: l.complete };
    }
    case "POST /pay/cancel": {
      const id = String(b.sub ?? "");
      if (!isPaySub(id)) return { status: 400, error: "구독 번호가 아니에요" };
      const r = await cancelSub(env, D, id, { by: "admin", why: String(b.why ?? "").slice(0, 80) || "판매자가 해지" });
      return r.ok ? r : { status: 404, error: "구독을 찾지 못했어요" };
    }
    case "POST /pay/refund": return refundPayment(env, D, { ...b, by: "admin" });
    case "POST /pay/renew": {   // run the renewal of one due subscription now (the cron does the same every hour)
      const id = String(b.sub ?? "");
      if (!isPaySub(id)) return { status: 400, error: "구독 번호가 아니에요" };
      return await renewOne(env, D, id);
    }
  }
  return { status: 404, error: "not found" };
}
// Subscription price change (index.js price notice, after the holder agreed): the next charges use the new price.
export async function payMovePrice(env, D, id, newPrice) {
  const r = await withSub(env, D, id, async ({ s }) => {
    if (!s || !RUNS.includes(s.status)) return { ok: false };
    s.amount = newPrice;
    await putSub(env, s);
    return { ok: true };
  });
  return r.lock ? { ok: false } : r;
}
export { KINDS, isPayPlan };
