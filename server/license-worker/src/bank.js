// Bank transfer (계좌이체, 무통장 입금) with the seller's own account.
//
// The account (bank name, account number, holder) is typed in by the seller in the dashboard and kept in KV
// "config:bank" {on, name, number, holder, updated}; nothing of it is in the code. Bank transfer is OFF until the
// seller has filled in all three and switched it on there; until then it is not in GET /status, /order refuses it and
// no page shows it. The account number never goes into a log line or an audit row.
//
// Buyer (the app, logged in to a member account):
//   POST /order?plan=<single plan>&method=bank   Authorization: Bearer <session>   (body {key} for 기간 연장, as manual)
//        -> {code, method: "bank", amount, depositor, due, hours, bank: {name, number, holder}, extends?}
//        401 {error: "login"} without a session. The order (ord:<code>, method "bank") keeps the exact amount (the
//        server's price, PRICE_WON), the deposit code to use as 입금자명 ("SB" + 4 digits, unique among open bank
//        orders) and the deadline (BANK_HOURS). The member's verified e-mail, if any, rides on the order for delivery.
//   POST /order/bank {code}   the same instructions again while the order is open (no "bank" field when the seller has
//        switched bank transfer off since); 409 {status, reason?} once it is closed, 404 {error: "no order"}.
//   POST /order/paid {code}   "입금했어요" (index.js orderPaid, unchanged); POST /claim {session: code} gets the key.
// Seller (dashboard, /admin/api/bank*):
//   GET  /bank                 the settings and the open bank orders (oldest first, with time left)
//   POST /bank/config          {on, name, number, holder}
//   POST /bank/confirm         {code, late?}   입금 확인: issues the key with the dashboard's own issue path (index.js
//        adminIssue: the Worker signs it with LICENSE_PRIVATE_KEY, nothing offline), puts it where /claim, the member's
//        account page (KV "email:" index) and, when mail is set up, a mail find it. Once only: a "first one wins" mark
//        in the Stats object (CONFIRM_GUARD_S) stops a double click or a second tab, and an approved order answers
//        {ok, already} instead of issuing again. late: true confirms an order whose deadline has passed.
//   POST /bank/cancel          {code, reason?}  취소: the order is closed (rejected, with the reason the app shows).
// The hourly cron closes bank orders still "requested" (no "입금했어요") past their deadline (expireBankOrders);
// one the buyer said was paid stays open for the seller, marked late.
//
// Refunds of a bank transfer need the buyer's refund account. It is asked only with a refund request (support.js),
// kept sealed (AES-GCM, a key derived from the signing key) under "rfa:<ticket>" for at most REFUND_ACCOUNT_DAYS,
// shown only in the dashboard's ticket view, and deleted when the refund is done or rejected.
import { sendMail, mailOn } from "./mail.js";

export const BANK_HOURS = 48;
export const BANK_PLANS = ["monthly", "yearly", "ultra_monthly", "ultra_yearly", "biz_monthly", "biz_yearly"];
export const REFUND_ACCOUNT_DAYS = 180;
const CONFIRM_GUARD_S = 120, CLOSE_GUARD_S = 15;
const CODE_RE = /^SB-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$/;
const DEP_RE = /^SB\d{4}$/;
const OPEN = ["requested", "paid"];
export const EXPIRED_REASON = "입금 기한(" + BANK_HOURS + "시간)이 지나 주문이 끝났어요. 이미 입금했다면 고객센터로 알려 주세요.";
const CANCEL_REASON = "판매자가 주문을 취소했어요.";

// ---------------------------------------------------------------- the seller's account
const text = (v, n) => [...String(v ?? "").normalize("NFC").replace(/[\u0000-\u001f\u007f-\u009f​-‏‪-‮⁦-⁩]/g, "").trim()].slice(0, n + 1).join("");
/** {bank, number, holder} as typed, or {error: field}. Shared by the seller's account and a buyer's refund account. */
export function cleanAccount(b, names = ["name", "number", "holder"]) {
  const [n, num, h] = names;
  const name = text(b?.[n], 20), holder = text(b?.[h], 20), number = String(b?.[num] ?? "").replace(/\s+/g, "");
  if (!name || [...name].length > 20) return { error: n };
  if (!/^[0-9][0-9-]{4,28}[0-9]$/.test(number) || number.replace(/-/g, "").length < 6) return { error: num };
  if (!holder || [...holder].length > 20) return { error: h };
  return { name, number, holder };
}
export async function bankConfig(env) {
  let o = {};
  try { o = JSON.parse((await env.LICENSES.get("config:bank")) || "{}") || {}; } catch { o = {}; }
  const a = cleanAccount(o);
  return { on: o.on === true && !a.error, name: a.error ? text(o.name, 20) : a.name, number: a.error ? String(o.number || "").slice(0, 30) : a.number,
           holder: a.error ? text(o.holder, 20) : a.holder, complete: !a.error, updated: typeof o.updated === "string" ? o.updated : "" };
}

// ---------------------------------------------------------------- deposit codes
// "SB" + 4 digits: short enough for every bank's 입금자명, digits only after the prefix. Unique among open bank orders:
// the Stats object's "first one wins" counter decides; while it cannot be reached, the KV index does (bank:dc:).
async function newDepositor(env, D, ttl) {
  for (let i = 0; i < 12; i++) {
    const r = crypto.getRandomValues(new Uint16Array(1))[0] % 10000;
    const dep = "SB" + String(r).padStart(4, "0");
    let won = "down";
    try { const t = await D.stats(env, "/take", { items: [{ name: "bank:dc:" + dep, ttl, max: 1 }] }); won = t?.ok === true ? "ok" : t?.ok === false ? "taken" : "down"; }
    catch { won = "down"; }
    if (won === "taken") continue;
    if ((await env.LICENSES.get("bank:dc:" + dep)) !== null) continue;
    return dep;
  }
  return "";
}
const releaseDepositor = async (env, o) => { if (DEP_RE.test(o?.depositor || "")) { try { await env.LICENSES.delete("bank:dc:" + o.depositor); } catch {} } };

// ---------------------------------------------------------------- buyer
const pastDue = (o, t = Date.now()) => Date.parse(o?.due || "") <= t;
/** The plans bank transfer is open for now: the seller switched it on with a whole account, and nothing else stops sales. */
export async function bankPlans(env, keep) {
  const c = await bankConfig(env);
  return c.on ? BANK_PLANS.filter(keep) : [];
}
function instructions(o, c) {
  return { code: o.code, method: "bank", amount: o.amount, depositor: o.depositor, due: o.due, hours: BANK_HOURS,
           ...(c?.on ? { bank: { name: c.name, number: c.number, holder: c.holder } } : {}) };
}

/** POST /order with method=bank, after index.js order() checked the plan, the seller's details and that bank is open. */
export async function bankOrder(req, env, D, plan, body) {
  const token = (req.headers.get("Authorization") || "").replace(/^Bearer /, "");
  if (!/^[0-9a-f]{64}$/.test(token)) return D.json({ error: "login" }, 401);
  const me = await D.accounts(env, "me", { token });
  if (me?.error) return D.json({ error: me.status === 401 || me.error === "session" ? "login" : "unavailable" }, me.status === 401 || me.error === "session" ? 401 : 503);
  const c = await bankConfig(env);
  if (!c.on) return D.json({ error: "sales closed" }, 503);
  const amount = D.PRICE_WON[plan];
  if (!(amount > 0)) return D.json({ error: "sales closed" }, 503);
  const extendFrom = await D.extendable(env, body?.key, plan);
  const pub = await D.takePublic(env, 2);   // the order and its deposit code index
  if (pub === "full") return D.json({ error: "busy" }, 429);
  const at = Date.now(), due = D.iso(at + BANK_HOURS * 36e5), ttl = (BANK_HOURS + 24) * 3600;
  const depositor = await newDepositor(env, D, ttl);
  if (!depositor) return D.json({ error: "busy" }, 429);
  const code = D.newCode();
  const email = typeof me.email === "string" && me.email.includes("@") ? me.email.trim().toLowerCase().slice(0, 80) : "";
  const o = { code, plan, at: D.iso(at), status: "requested", method: "bank", amount, depositor, due, ...(email ? { email } : {}),
              ...(extendFrom ? { extendFrom } : {}) };
  await D.putOrder(env, o);
  await env.LICENSES.put("bank:dc:" + depositor, code, { expirationTtl: ttl });
  return D.json({ ...instructions(o, c), ...(extendFrom ? { extends: extendFrom.expires } : {}) });
}

/** POST /order/bank {code}: the instructions again, for an open bank order. */
export async function bankOrderView(req, env, D) {
  const b = await D.readJson(req);
  const code = String(b.code || "").toUpperCase();
  if (!CODE_RE.test(code)) return D.json({ error: "bad code" }, 400);
  if (await D.overIp(req, env, "paid", 60)) return D.json({ error: "busy" }, 429);
  const o = await D.getOrder(env, code);
  if (!o || o.method !== "bank") return D.json({ error: "no order" }, 404);
  if (o.status === "requested" && pastDue(o)) return D.json({ status: "rejected", reason: EXPIRED_REASON }, 409);
  if (!OPEN.includes(o.status)) return D.json({ status: o.status, ...(o.status === "rejected" ? { reason: o.reason || "" } : {}) }, 409);
  return D.json({ ...instructions(o, await bankConfig(env)), status: o.status });
}

/** /claim: a bank order still "requested" past its deadline counts as closed, also before the cron wrote it. */
export function claimClosed(o) {
  return o?.method === "bank" && o.status === "requested" && pastDue(o) ? { status: "rejected", reason: EXPIRED_REASON } : null;
}

// ---------------------------------------------------------------- seller
export async function bankConfirm(env, D, b) {
  const code = String(b.code || "").toUpperCase();
  let o = CODE_RE.test(code) ? await D.getOrder(env, code) : null;
  if (!o) return { status: 404, error: "주문을 찾지 못했어요" };
  if (o.method !== "bank") return { status: 400, error: "계좌이체 주문이 아니에요" };
  if (o.status === "approved") return { ok: true, already: true, id: o.keyId || "" };
  if (o.status === "refunded") return { status: 409, error: "환불한 주문이에요" };
  if (o.status === "rejected" && !o.expired) return { status: 409, error: "취소한 주문이에요. 입금을 받았다면 돌려주거나, 새 주문 코드로 키를 발급하세요" };
  const late = o.expired === 1 || pastDue(o);
  if (late && b.late !== true)
    return { status: 409, late: true, error: "입금 기한이 지난 주문이에요. 통장에서 이 금액과 입금자명을 확인했다면 '기한 지난 입금 확인'을 누르세요" };
  // once only: the first call in CONFIRM_GUARD_S seconds wins; a double click or another tab waits for its answer
  const guard = await guardOf(env, D, code);
  if (guard === "taken") return { status: 409, busy: true, error: "이 주문은 방금 확인 중이에요. 잠시 뒤 목록을 새로고침해 주세요" };
  if (guard === "down") return { status: 503, error: "중복 발급을 막는 저장소에 연결하지 못했어요. 잠시 뒤 다시 눌러 주세요" };
  o = await D.getOrder(env, code);   // the newest copy, after the mark
  if (o?.status === "approved") return { ok: true, already: true, id: o.keyId || "" };
  const r = await D.adminIssue(env, { code, plan: o.plan, email: o.email || "", note: "계좌이체" });
  if (r.error) return { status: r.status || 400, error: r.error };
  if (o.email) await env.LICENSES.put("email:" + o.email, r.key, D.emailKeep(r.key));   // the member's account page finds it
  let mailed = false;
  if (o.email && mailOn(env)) {
    let exp = "";
    try { exp = JSON.parse(new TextDecoder().decode(D.unb64url(r.key.split(".")[0])))?.expires || ""; } catch {}
    mailed = (await sendMail(env, null, { to: o.email, kind: "bank_key", data: { key: r.key, plan: tierName(o.plan), expires: exp, order: code } }))?.ok === true;
  }
  await releaseDepositor(env, o);
  await D.audit(env, "admin", "계좌이체 입금 확인", code + " · " + r.id + (late ? " · 기한 뒤 입금" : "") + (mailed ? " · 메일 보냄" : ""));
  return { ok: true, id: r.id, mailed, ...(r.extendedFrom ? { extendedFrom: r.extendedFrom } : {}) };
}
// One mark per order for every step that closes it (confirm, cancel, expiry): whichever comes first in CONFIRM_GUARD_S
// seconds goes on, the others wait, so a cancel or the cron can never overwrite an order a key was just issued for.
// A cancel or the cron holds it only CLOSE_GUARD_S (its own write is quick), so the seller can confirm a late payment soon after.
async function guardOf(env, D, code, ttl = CONFIRM_GUARD_S) {
  try { const r = await D.stats(env, "/take", { items: [{ name: "bank:ok:" + code, ttl, max: 1 }] }); return r?.ok === true ? "ok" : r?.ok === false ? "taken" : "down"; }
  catch { return "down"; }
}
const tierName = plan => /^ultra_/.test(plan) ? "ultra" : /^biz_/.test(plan) ? "biz" : "premium";

export async function bankCancel(env, D, b) {
  const code = String(b.code || "").toUpperCase();
  const o = CODE_RE.test(code) ? await D.getOrder(env, code) : null;
  if (!o) return { status: 404, error: "주문을 찾지 못했어요" };
  if (o.method !== "bank") return { status: 400, error: "계좌이체 주문이 아니에요" };
  if (o.status === "approved") return { status: 409, error: "키를 보낸 주문은 취소할 수 없어요. 환불은 고객센터의 환불 요청에서 해요" };
  if (o.status === "refunded") return { status: 409, error: "환불한 주문이에요" };
  if (o.status === "rejected") return { ok: true, already: true };
  const guard = await guardOf(env, D, code, CLOSE_GUARD_S);
  if (guard === "taken") return { status: 409, busy: true, error: "이 주문은 방금 처리 중이에요. 잠시 뒤 목록을 새로고침해 주세요" };
  if (guard === "down") return { status: 503, error: "저장소에 연결하지 못했어요. 잠시 뒤 다시 눌러 주세요" };
  const fresh = await D.getOrder(env, code);
  if (fresh?.status === "approved") return { status: 409, error: "키를 보낸 주문은 취소할 수 없어요. 환불은 고객센터의 환불 요청에서 해요" };
  o.status = "rejected";
  o.reason = text(b.reason, 100).slice(0, 100) || CANCEL_REASON;
  await D.putOrder(env, o);
  await releaseDepositor(env, o);
  await D.audit(env, "admin", "계좌이체 취소", code);
  return { ok: true };
}

/** The hourly cron: bank orders nobody said were paid, past their deadline, are closed. Never throws. */
export async function expireBankOrders(env, D, t = Date.now()) {
  try {
    if ((await env.LICENSES.get("config:bank")) === null) return 0;   // never set up: no list call
    let n = 0, cursor;
    for (let i = 0; i < 10; i++) {
      const l = await env.LICENSES.list({ prefix: "ord:", cursor, limit: 1000 });
      for (const k of l.keys) {
        const m = k.metadata;
        if (m?.method !== "bank" || m.status !== "requested" || !pastDue(m, t)) continue;
        if ((await guardOf(env, D, k.name.slice(4), CLOSE_GUARD_S)) !== "ok") continue;   // being confirmed or cancelled now, or the object is away
        const o = await D.getOrder(env, k.name.slice(4));
        if (o?.status !== "requested") continue;
        Object.assign(o, { status: "rejected", reason: EXPIRED_REASON, expired: 1 });
        await D.putOrder(env, o);
        await releaseDepositor(env, o);
        n++;
      }
      if (l.list_complete) break;
      cursor = l.cursor;
    }
    if (n) await D.audit(env, "app", "계좌이체 기한 지남", n + "건");
    return n;
  } catch { return 0; }
}

async function bankList(env, t = Date.now()) {
  const out = [];
  let cursor, truncated = true;
  for (let i = 0; i < 10; i++) {
    const l = await env.LICENSES.list({ prefix: "ord:", cursor, limit: 1000 });
    for (const k of l.keys) {
      const m = k.metadata;
      if (m?.method !== "bank" || !(OPEN.includes(m.status) || (m.status === "rejected" && m.expired === 1 && Date.parse(m.due) > t - 7 * 864e5))) continue;
      const left = (Date.parse(m.due) - t) / 36e5;
      out.push({ code: k.name.slice(4), plan: m.plan, amount: m.amount, depositor: m.depositor, at: m.at, due: m.due, status: m.status,
                 paidAt: m.paidAt || "", hoursLeft: Math.round(left * 10) / 10, late: left <= 0, expired: m.expired === 1, email: !!m.email });
    }
    if (l.list_complete) { truncated = false; break; }
    cursor = l.cursor;
  }
  out.sort((a, b) => String(a.at).localeCompare(String(b.at)));
  return { orders: out.slice(0, 300), ...(truncated ? { truncated: true } : {}) };
}

/** /admin/api/bank*. Plain object; status = HTTP status. */
export async function bankAdmin(env, D, route, body) {
  switch (route) {
    case "GET /bank": {
      const c = await bankConfig(env);
      return { config: { on: c.on, name: c.name, number: c.number, holder: c.holder, complete: c.complete, updated: c.updated },
               hours: BANK_HOURS, plans: BANK_PLANS, prices: Object.fromEntries(BANK_PLANS.map(p => [p, D.PRICE_WON[p]])), mail: mailOn(env), ...(await bankList(env)) };
    }
    case "POST /bank/config": {
      const empty = ["name", "number", "holder"].every(k => !String(body[k] ?? "").trim());
      if (empty) {
        await env.LICENSES.put("config:bank", JSON.stringify({ on: false, updated: D.iso(Date.now()) }));
        await D.audit(env, "admin", "계좌이체 설정", "계좌 정보 지움 · 끔");
        return { config: await bankConfig(env) };
      }
      const a = cleanAccount(body);
      if (a.error) return { status: 400, error: { name: "은행 이름을 1~20자로 적어 주세요", number: "계좌번호는 숫자와 - 로 6~30자예요", holder: "예금주를 1~20자로 적어 주세요" }[a.error] };
      const before = await bankConfig(env);
      const on = body.on === true;
      await env.LICENSES.put("config:bank", JSON.stringify({ on, ...a, updated: D.iso(Date.now()) }));
      const changed = before.name !== a.name || before.number !== a.number || before.holder !== a.holder;
      // never the account itself in the log
      await D.audit(env, "admin", "계좌이체 설정", (on ? "켬" : "끔") + (changed ? " · 계좌 정보 바뀜" : ""));
      return { config: await bankConfig(env) };
    }
    case "POST /bank/confirm": return bankConfirm(env, D, body);
    case "POST /bank/cancel": return bankCancel(env, D, body);
  }
  return { status: 404, error: "not found" };
}

// ---------------------------------------------------------------- refund accounts (sealed)
let sealKey = null, sealOf = null;
async function refundKey(env) {
  const k = String(env?.LICENSE_PRIVATE_KEY || "");
  if (!k) throw new Error("no key");
  if (sealOf !== k) {
    const h = await crypto.subtle.digest("SHA-256", new TextEncoder().encode("systemboost-refund-account|" + k));
    sealKey = await crypto.subtle.importKey("raw", h, { name: "AES-GCM" }, false, ["encrypt", "decrypt"]);
    sealOf = k;
  }
  return sealKey;
}
const b64 = u => btoa(String.fromCharCode(...u));
const unb64 = s => Uint8Array.from(atob(s), c => c.charCodeAt(0));
/** Keeps a buyer's refund account for ticket `id`, sealed, for at most REFUND_ACCOUNT_DAYS. */
export async function putRefundAccount(env, id, a) {
  const iv = crypto.getRandomValues(new Uint8Array(12));
  const data = new TextEncoder().encode(JSON.stringify({ bank: a.name, number: a.number, holder: a.holder }));
  const ct = new Uint8Array(await crypto.subtle.encrypt({ name: "AES-GCM", iv, additionalData: new TextEncoder().encode(id) }, await refundKey(env), data));
  await env.LICENSES.put("rfa:" + id, b64(iv) + "." + b64(ct), { expirationTtl: REFUND_ACCOUNT_DAYS * 86400 });
}
export async function getRefundAccount(env, id) {
  const v = await env.LICENSES.get("rfa:" + id);
  if (!v) return null;
  try {
    const [iv, ct] = v.split(".").map(unb64);
    const p = await crypto.subtle.decrypt({ name: "AES-GCM", iv, additionalData: new TextEncoder().encode(id) }, await refundKey(env), ct);
    return JSON.parse(new TextDecoder().decode(p));
  } catch { return null; }
}
export async function dropRefundAccount(env, id) {
  if ((await env.LICENSES.get("rfa:" + id)) !== null) await env.LICENSES.delete("rfa:" + id);
}
