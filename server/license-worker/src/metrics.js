// The dashboard's 운영 지표 tab (GET /admin/api/metrics): members, opt-in usage, keys, conversion, subscriptions,
// revenue, support, versions, releases per update channel, the licence agreement's versions and the free-plan limits.
//
// Cost. A load is one call to the Stats Durable Object (/metrics/read), which answers from SQLite and from rollups it
// keeps. KV is listed only when the cached KV rollup is older than METRICS.kvTtlMs (an hour), and then once per 1,000
// keys, orders and tickets, plus one get per finished refund ticket (at most METRICS.refundGets) for its amount;
// Supabase is asked at most once an hour (members). GitHub is not asked here at all: the releases come from the list
// the Stats object already keeps for the download counts (the hourly cron fetches it).
//
// Privacy. Only counts and sums leave this file: never a key id, order code, ticket number, mail address, payer name or
// member id. Usage numbers come from the app's opt-in statistics ("사용 통계 보내기", off by default) and count only
// installs that turned them on. Nothing new is collected for this tab.
import { TERMS_ADMIN } from "./terms_admin.js";
import { isPaySub } from "./pay/util.js";

export const METRICS = {
  kvTtlMs: 60 * 60e3,          // KV rollup reused this long
  membersTtlMs: 60 * 60e3,     // Supabase member counts reused this long
  retryMs: 10 * 60e3,          // after a failure (Supabase down or not set up): try again after this
  freshMinMs: 5 * 60e3,        // '지금 다시 계산' is refused while the rollup is younger than this
  listPages: 20,               // at most 20,000 rows per prefix (as allRecords)
  refundGets: 50,              // amounts of finished refunds read per rollup
  payGets: 200,                // payment-layer records (pay:p:, pay:s:) without metadata read per rollup
};

// The free plans' daily and total limits as their documentation gives them (checked by the owner on the provider's
// dashboard; they can change). `ours` says what of it this server counts itself.
export const FREE_LIMITS = [
  { id: "workers", name: "Workers 요청", limit: 100000, per: "day", ours: "ping+admin" },
  { id: "kvRead", name: "KV 읽기", limit: 100000, per: "day", ours: null },
  { id: "kvWrite", name: "KV 쓰기", limit: 1000, per: "day", ours: "budget" },
  { id: "kvList", name: "KV 목록 조회", limit: 1000, per: "day", ours: "metrics" },
  { id: "doReq", name: "Durable Object 요청", limit: 100000, per: "day", ours: "do" },
  { id: "doRowsWritten", name: "Durable Object SQLite 행 쓰기", limit: 100000, per: "day", ours: null },
  { id: "doStorage", name: "Durable Object 저장 공간", limit: 5 * 1024 ** 3, per: "total", ours: "storage" },
  { id: "kvStorage", name: "KV 저장 공간", limit: 1024 ** 3, per: "total", ours: null },
  { id: "supaDb", name: "Supabase DB 크기", limit: 500 * 1024 ** 2, per: "total", ours: null },
  { id: "supaMau", name: "Supabase 월간 활성 사용자", limit: 50000, per: "month", ours: null },
];

const PAID_SRC = ["payment", "subscription"];
const isNum = v => typeof v === "number" && Number.isFinite(v);
const kstDay = ms => new Date(ms + 9 * 36e5).toISOString().slice(0, 10);
const pct = (a, b) => (b > 0 ? Math.round(a / b * 1000) / 10 : null);   // one decimal; null when there is nothing to divide by
/** An amount in won, or null: what a record carries in `amount` (src/pay/) or `price`, as a whole number. */
export function wonOf(v) {
  const n = typeof v === "string" ? Number(v.replace(/[,\s원]/g, "")) : v;
  return Number.isSafeInteger(n) && n >= 0 && n <= 1e9 ? n : null;
}
const monthsOf = plan => (/yearly/.test(String(plan)) ? 12 : /monthly/.test(String(plan)) ? 1 : 0);

/** Every row of a KV prefix (metadata only), with the number of list calls it took. */
async function listAll(env, prefix, ops) {
  const rows = [];
  let cursor, complete = false;
  for (let i = 0; i < METRICS.listPages; i++) {
    const r = await env.LICENSES.list({ prefix, cursor, limit: 1000 });
    ops.list++;
    for (const k of r.keys) rows.push({ name: k.name, m: k.metadata || {} });
    if (r.list_complete !== false) { complete = true; break; }
    cursor = r.cursor;
  }
  return { rows, complete };
}

/** Keys, card subscriptions, orders, revenue and tickets as counts, from KV metadata. -> { data, ops } */
export async function kvRollup(env, t = Date.now()) {
  const ops = { list: 0, get: 0 };
  const month = t - 30 * 864e5;
  // ---- keys (lic:)
  const lic = await listAll(env, "lic:", ops);
  const keys = { total: 0, test: 0, paid: 0, free: 0, manual: 0, referral: 0, other: 0, active: 0, activePaid: 0, activeFree: 0,
                 expired: 0, revoked: 0, issued30: 0, paid30: 0, tiers: {}, complete: lic.complete };
  const subs = new Map();
  for (const { m } of lic.rows) {
    keys.total++;
    if (m.test) { keys.test++; continue; }
    const src = String(m.src || ""), paid = PAID_SRC.includes(src);
    const state = m.revoked ? "revoked" : m.expires && Date.parse(m.expires) < t ? "expired" : "active";
    keys[state]++;
    if (paid) keys.paid++;
    else { keys.free++; if (src === "manual") keys.manual++; else if (src === "referral") keys.referral++; else keys.other++; }
    if (state === "active") { if (paid) keys.activePaid++; else keys.activeFree++; }
    const issued = Date.parse(m.issued || "");
    if (issued > month) { keys.issued30++; if (paid) keys.paid30++; }
    const tier = ["premium", "ultra", "biz"].includes(m.plan) ? m.plan : "premium";
    if (paid && state === "active") keys.tiers[tier] = (keys.tiers[tier] || 0) + 1;
    // card subscriptions: every key of one subscription id, from its first issue to its last expiry
    if (src === "subscription" && /^\d{1,20}$/.test(String(m.sub || ""))) {
      const s = subs.get(m.sub) || { start: Infinity, end: 0, live: false };
      if (Number.isFinite(issued)) s.start = Math.min(s.start, issued);
      const exp = Date.parse(m.expires || "");
      if (Number.isFinite(exp)) s.end = Math.max(s.end, m.revoked ? Math.min(exp, issued || exp) : exp);
      if (state === "active") s.live = true;
      subs.set(m.sub, s);
    }
  }
  const t0 = month, sub = { total: subs.size, active: 0, atStart: 0, kept: 0, churned: 0, started30: 0 };
  for (const s of subs.values()) {
    if (s.live) sub.active++;
    if (s.start <= t0 && s.end > t0) { sub.atStart++; if (s.live) sub.kept++; else sub.churned++; }
    if (s.start > t0) sub.started30++;
  }
  // ---- orders (ord:, unpaid ones kept 90 days, paid ones 5 years: the conversion compares the last 90 days only)
  const ord = await listAll(env, "ord:", ops);
  const orders = { total: 0, created90: 0, approved90: 0, status: {}, method: {}, created30: 0, approved30: 0, complete: ord.complete };
  const rev = { gross: 0, refunded: 0, priced: 0, unpriced: 0, gross30: 0, mrr: 0, mrrUnpriced: 0, refundedOrders: 0, paidOrders: 0 };
  for (const { m } of ord.rows) {
    orders.total++;
    const st = String(m.status || "requested"), method = m.method === "card" || m.method === "pg" ? "card" : "manual";
    orders.status[st] = (orders.status[st] || 0) + 1;
    orders.method[method] = (orders.method[method] || 0) + 1;
    if (Date.parse(m.at || "") > month) orders.created30++;
    if (Date.parse(m.at || "") > t - 90 * 864e5) { orders.created90++; if (st === "approved" || st === "refunded") orders.approved90++; }
    if (st === "approved" && Date.parse(m.approvedAt || "") > month) orders.approved30++;
    // an order paid through the payment layer ("pg") is counted from its pay:p: record below, not here as well
    if (m.method !== "pg" && (st === "approved" || st === "refunded")) {
      rev.paidOrders++;
      if (st === "refunded") rev.refundedOrders++;
      const won = wonOf(m.amount ?? m.price);
      if (won === null) { rev.unpriced++; continue; }
      rev.priced++;
      rev.gross += won;
      if (Date.parse(m.approvedAt || m.at || "") > month) rev.gross30 += won;
      if (st === "refunded") rev.refunded += wonOf(m.refundAmount) ?? won;
    }
  }
  // ---- tickets (tk:): counts, and the amounts of finished refunds (in the ticket body, one get each)
  const tk = await listAll(env, "tk:", ops);
  const tickets = { total: 0, status: {}, cat: {}, created30: 0, refunds: { requested: 0, approved: 0, done: 0, rejected: 0 }, refundWon: 0,
                    refundWonMissing: 0, complete: tk.complete };
  const done = [];
  for (const { name, m } of tk.rows) {
    tickets.total++;
    tickets.status[m.status || "open"] = (tickets.status[m.status || "open"] || 0) + 1;
    if (m.cat) tickets.cat[m.cat] = (tickets.cat[m.cat] || 0) + 1;
    if (Date.parse(m.created || "") > month) tickets.created30++;
    if (m.rs in tickets.refunds) tickets.refunds[m.rs]++;
    if (m.rs === "done") done.push(name);
  }
  for (const name of done.slice(0, METRICS.refundGets)) {
    ops.get++;
    let won = null;
    try { won = wonOf(JSON.parse((await env.LICENSES.get(name)) || "null")?.refund?.amount); } catch { /* counted as missing */ }
    if (won === null) tickets.refundWonMissing++; else tickets.refundWon += won;
  }
  tickets.refundWonMissing += Math.max(0, done.length - METRICS.refundGets);
  // ---- the payment layer (src/pay/core.js putPay, putSub): pay:p:<pid> payments and pay:s:<sub> subscriptions. Their
  // metadata carries what is summed here (st status, am amount, rf refunded, pd paid at, te test; subscriptions: pl plan,
  // en when it was cancelled or ended), so a row costs no get. Payment states: paid, partial_cancelled, cancelled
  // (refunded in full), failed, mismatch (a wrong amount: no key, sent back; it has no paid time and is left out).
  // Subscription states: pending (a card registered, nothing paid yet), active, past_due, cancelled, expired, refunded.
  const pay = { payments: 0, paid: 0, paidWon: 0, paid30Won: 0, refunds: 0, refundedWon: 0, test: 0, skipped: 0,
                subs: 0, subsActive: 0, subsEnded30: 0, mrr: 0 };
  const val = async (name, m) => {
    if (wonOf(m.am) !== null && typeof m.st === "string") return { status: m.st, amount: m.am, refunded: m.rf || 0, paidAt: m.pd || "", plan: m.pl, test: !!m.te, endedAt: m.en || "" };
    if (payGets >= METRICS.payGets) { pay.skipped++; return null; }
    ops.get++; payGets++;
    try { return JSON.parse((await env.LICENSES.get(name)) || "null"); } catch { return null; }
  };
  let payGets = 0;
  const pp = await listAll(env, "pay:p:", ops);
  for (const { name, m } of pp.rows) {
    pay.payments++;
    const v = await val(name, m);
    if (!v) continue;
    if (v.test) { pay.test++; continue; }
    if (!["paid", "partial_cancelled", "cancelled"].includes(v.status) || !v.paidAt) continue;
    const won = wonOf(v.amount) ?? 0, back = wonOf(v.refunded) ?? (v.status === "cancelled" ? won : 0);
    pay.paid++; pay.paidWon += won;
    if (Date.parse(v.paidAt) > month) pay.paid30Won += won;
    if (back > 0) { pay.refunds++; pay.refundedWon += back; }
  }
  const ps = await listAll(env, "pay:s:", ops);
  for (const { name, m } of ps.rows) {
    const v = await val(name, m);
    if (!v || v.test) { if (v?.test) pay.test++; continue; }
    if (v.status === "pending") continue;   // never paid: not a subscription yet
    pay.subs++;
    if (["active", "past_due"].includes(v.status)) {
      pay.subsActive++;
      const won = wonOf(v.amount);
      if (won !== null) pay.mrr += /yearly/.test(String(v.plan || m.pl)) ? Math.round(won / 12) : won;
    } else if (Date.parse(v.endedAt || v.cancelledAt || "") > month) pay.subsEnded30++;
  }
  rev.gross += pay.paidWon; rev.gross30 += pay.paid30Won; rev.refunded += pay.refundedWon; rev.mrr += pay.mrr;
  rev.paidOrders += pay.paid; rev.refundedOrders += pay.refunds; rev.priced += pay.paid;
  // MRR: what the active card subscriptions bring in a month. The amount of a Lemon Squeezy subscription is not recorded:
  // each one is "금액 기록 없음". A payment-layer subscription (its keys carry a 19-digit number starting with 9) is priced above.
  rev.mrrUnpriced = [...subs].filter(([id, s]) => s.live && !isPaySub(id)).length;
  return { data: { keys, sub, orders, rev, tickets, pay, ops: { ...ops } }, ops };
}

/** Member counts from Supabase (the dashboard's own admin/list; only its summary is kept). */
export async function memberRollup(env, accounts) {
  if (!env.SUPABASE_URL || !env.SUPABASE_SECRET_KEY) return { error: "not set" };
  const r = await accounts(env, "admin/list", { q: "" });
  if (r?.error || !r?.summary) return { error: "unavailable" };
  const s = r.summary, n = k => (Number.isSafeInteger(s[k]) ? s[k] : 0);
  return { total: n("total"), week: n("week"), active: n("active"), blocked: n("blocked"), email: n("email"), twofa: n("twofa"), invited: n("invited") };
}

/** The newest release of each update channel, from the release list the Stats object keeps (no extra GitHub call). */
export function releaseChannels(downloads) {
  const list = Array.isArray(downloads?.releases) ? downloads.releases : [];
  const by = {};
  const newer = (a, b) => !b || String(a.published) > String(b.published);
  const pick = (ch, r) => { if (newer(r, by[ch])) by[ch] = r; };
  for (const r of list) {
    for (const ch of Array.isArray(r.channels) ? r.channels : []) pick(ch, r);
    pick(r.pre ? "prerelease" : "stable", r);
  }
  const out = Object.entries(by).map(([channel, r]) => ({ channel, tag: r.tag, published: r.published, pre: !!r.pre }))
    .sort((a, b) => a.channel.localeCompare(b.channel));
  return { at: downloads?.at || null, channels: out, releases: list.length };
}

/** The licence agreement's versions as of today (KST): which is in force, which is announced, which is pending. */
export function termsView(meta = TERMS_ADMIN, t = Date.now()) {
  const today = kstDay(t);
  const versions = (meta.versions || []).map(v => ({ ...v, notices: (v.notices || []).map(n => ({ ...n })) }));
  const live = versions.filter(v => !v.pending && v.effectiveDate <= today);
  const inForce = live.length ? live.at(-1).version : null;
  for (const v of versions) {
    v.state = v.pending ? "pending" : v.version === inForce ? "inForce" : v.effectiveDate > today ? "announced" : "past";
    v.daysToEffective = v.effectiveDate > today ? Math.round((Date.parse(v.effectiveDate) - Date.parse(today)) / 864e5) : 0;
  }
  return { today, current: meta.current || null, inForce, noticeDays: meta.noticeDays, marginDays: meta.marginDays, versions: versions.reverse() };
}

/** The free-plan rows with what this server counted today, labelled. */
export function limitsView(read, budget, kvOps) {
  const k = read?.rollup?.kinds || {}, today = x => k[x]?.today ?? null, peak = x => k[x]?.peak ?? null;
  const val = {
    "ping+admin": today("ping") === null && today("admin") === null ? null : (today("ping") || 0) + (today("admin") || 0),
    do: today("do"),
    storage: read?.storage?.bytes ?? null,
    budget: budget ? (budget.pub?.[0] || 0) + (budget.support?.[0] || 0) : null,
    metrics: kvOps ? kvOps.list : null,
  };
  const pk = { "ping+admin": peak("ping") === null ? null : (peak("ping") || 0) + (peak("admin") || 0), do: peak("do") };
  return FREE_LIMITS.map(l => ({ ...l, used: l.ours ? val[l.ours] ?? null : null, peak: l.ours ? pk[l.ours] ?? null : null }));
}

/**
 * GET /admin/api/metrics[?fresh=1]. deps: { stats, accounts, kvBudget }. Answers { status, ...body }.
 * fresh=1 recomputes the KV rollup now, unless it is younger than METRICS.freshMinMs.
 */
export async function metricsAdmin(env, url, deps) {
  const t = Date.now();
  let read;
  try { read = await deps.stats(env, "/metrics/read"); }
  catch { return { status: 503, error: "통계 저장소에 연결하지 못했어요. 잠시 뒤 다시 시도하세요" }; }
  const fresh = url.searchParams.get("fresh") === "1";
  const age = c => (c && isNum(c.at) ? t - c.at : Infinity);
  const save = {};
  let kv = read.kv, members = read.members, refused = false;
  const kvDue = age(kv) > METRICS.kvTtlMs || (kv?.data?.error && age(kv) > METRICS.retryMs);
  if (fresh && age(kv) < METRICS.freshMinMs) refused = true;
  if (kvDue || (fresh && !refused)) {
    try { save.kv = (await kvRollup(env, t)).data; }
    catch { save.kv = { error: "kv" }; }
    kv = { at: t, data: save.kv };
  }
  const memDue = members?.data?.error ? age(members) > METRICS.retryMs : age(members) > METRICS.membersTtlMs;
  if (memDue) {
    try { save.members = await memberRollup(env, deps.accounts); } catch { save.members = { error: "unavailable" }; }
    members = { at: t, data: save.members };
  }
  if (Object.keys(save).length) { try { await deps.stats(env, "/metrics/save", save); } catch { /* shown, saved next time */ } }
  const budget = await deps.kvBudget(env).catch(() => null);
  const d = kv?.data || {};
  return {
    status: 200,
    now: t, kvAt: kv?.at || null, membersAt: members?.at || null, ...(refused ? { freshRefused: Math.ceil((METRICS.freshMinMs - age(read.kv)) / 1000) } : {}),
    members: members?.data || null,
    usage: read.usage, plans: read.plans, versions: read.versions, systems: read.systems, features: read.features,
    keys: d.keys || null, subscriptions: d.sub || null, payments: d.pay || null, orders: d.orders || null, revenue: d.rev || null, tickets: d.tickets || null,
    kvError: d.error || null,
    conversion: conversion(d, read),
    releases: releaseChannels(read.downloads),
    terms: termsView(),
    limits: limitsView(read, budget, d.ops),
    rollup: read.rollup || null, storage: read.storage || null,
    errors: { collected: false },
    compat: { collected: false },
  };
}

/** The three conversion figures, each with its own definition (the dashboard says which is which). */
export function conversion(d, read) {
  const k = d?.keys, o = d?.orders, plans = Array.isArray(read?.plans) ? read.plans : [];
  const mau = plans.reduce((a, p) => a + p.n, 0), paidMau = plans.filter(p => ["premium", "ultra", "biz"].includes(p.k)).reduce((a, p) => a + p.n, 0);
  const created = o ? o.created90 : 0, approved = o ? o.approved90 : 0;
  return {
    paidKeys: k ? { paid: k.paid, total: k.paid + k.free, pct: pct(k.paid, k.paid + k.free) } : null,
    orders: o ? { approved, created, pct: pct(approved, created) } : null,
    paidInstalls: { paid: paidMau, total: mau, pct: pct(paidMau, mau) },
  };
}
