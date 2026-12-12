// The dashboard's 운영 지표 tab: GET /admin/api/metrics (src/metrics.js) and the Stats object's rollups (src/stats.js).
// Fake KV that counts every call, the Stats object on node:sqlite, a fake clock, no network (Supabase is a stub).
//   node test_metrics.mjs
import assert from "node:assert/strict";
import { createHmac, generateKeyPairSync } from "node:crypto";
import { readFileSync } from "node:fs";
import worker from "./src/index.js";
import { fakeStats } from "./fake_stats.mjs";
import { ROLLUP, cleanPing } from "./src/stats.js";
import { FREE_LIMITS, METRICS, conversion, releaseChannels, termsView, wonOf } from "./src/metrics.js";
import { termsAdminModule } from "./build_admin.mjs";

let checks = 0;
const eq = (a, b, m) => { assert.deepEqual(a, b, m); checks++; };
const ok = (v, m) => { assert.ok(v, m); checks++; };

const realNow = Date.now;
let clock = Date.parse("2026-12-10T03:00:00Z");   // 12:00 in Korea
Date.now = () => clock;
const DAY = 864e5, HOUR = 36e5;
const iso = ms => new Date(ms).toISOString().replace(/\.\d+Z$/, "Z");

// ---- KV that counts its calls
const kv = new Map(), md = new Map(), ops = { get: 0, list: 0, put: 0 };
const LICENSES = {
  get: async k => { ops.get++; return kv.get(k) ?? null; },
  getWithMetadata: async k => { ops.get++; return { value: kv.get(k) ?? null, metadata: md.get(k) ?? null }; },
  put: async (k, v, o) => { ops.put++; kv.set(k, String(v)); md.set(k, o?.metadata ?? null); },
  delete: async k => { kv.delete(k); md.delete(k); },
  list: async ({ prefix = "", cursor, limit = 1000 }) => {
    ops.list++;
    const all = [...kv.keys()].filter(k => k.startsWith(prefix)).sort(), from = Number(cursor || 0);
    const page = all.slice(from, from + limit);
    return { keys: page.map(name => ({ name, metadata: md.get(name) })), list_complete: from + limit >= all.length, cursor: String(from + limit) };
  },
};
const resetOps = () => { ops.get = 0; ops.list = 0; ops.put = 0; };

// ---- Supabase stub: counts calls; answers admin/list with members (personal data) and a summary
let supaCalls = 0, supaDown = false;
globalThis.fetch = async (url, init) => {
  if (String(url).endsWith("/rest/v1/rpc/account_call")) {
    supaCalls++;
    if (supaDown) return new Response("{}", { status: 500 });
    const b = JSON.parse(init.body);
    assert.equal(b.action, "admin/list");
    return new Response(JSON.stringify({
      members: [{ id: "alice01", email: "alice@example.com", created: 1, code: "INVITE01" }],
      summary: { total: 3, week: 1, active: 2, blocked: 0, invited: 1, email: 2, twofa: 1 },
    }), { status: 200, headers: { "content-type": "application/json" } });
  }
  throw new TypeError("no network in tests: " + url);
};

const st = fakeStats();
const env = {
  LICENSES, STATS: st.binding, ADMIN_TOKEN: "T".repeat(32), PUBLIC_URL: "https://lic.example", SALES_MODE: "off",
  LICENSE_PRIVATE_KEY: generateKeyPairSync("ec", { namedCurve: "P-256" }).privateKey.export({ type: "pkcs8", format: "pem" }),
};
const call = (e, path, init = {}) => worker.fetch(new Request("https://lic.example" + path, init), e, { waitUntil() {} });
let ipNo = 0;
const adm = async (e, path, { token = e.ADMIN_TOKEN, session = "" } = {}) => {
  const r = await call(e, "/admin/api" + path, { headers: { Authorization: "Bearer " + token, "CF-Connecting-IP": "198.51.100." + (++ipNo % 250),
                                                              ...(session ? { "X-Admin-Session": session } : {}) } });
  let b = {}; try { b = await r.json(); } catch {}
  return { http: r.status, ...b };
};
const metrics = (q = "", o) => adm(env, "/metrics" + q, o);

// ------------------------------------------------------------ 1. auth: the password, and the 2-step session when set
{
  const r = await call(env, "/admin/api/metrics", { headers: { "CF-Connecting-IP": "203.0.113.1" } });
  eq(r.status, 401, "no password");
  eq((await adm(env, "/metrics", { token: "wrong-password-0000" })).http, 401, "wrong password");
  eq((await call({ ...env, ADMIN_TOKEN: "" }, "/admin/api/metrics")).status, 404, "dashboard off without ADMIN_TOKEN");
  // 2-step on: the password alone is refused with "otp", a session from POST /login opens it
  const SECRET = "JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP", B32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
  const bytes = s => { let bits = 0, v = 0; const out = []; for (const c of s) { v = (v << 5) | B32.indexOf(c); bits += 5; if (bits >= 8) { out.push((v >>> (bits - 8)) & 255); bits -= 8; } } return Buffer.from(out); };
  const code = step => { const m = Buffer.alloc(8); m.writeBigUInt64BE(BigInt(step)); const h = createHmac("sha1", bytes(SECRET)).update(m).digest(), o = h[19] & 15;
    return String((((h[o] & 0x7f) << 24) | (h[o + 1] << 16) | (h[o + 2] << 8) | h[o + 3]) % 1e6).padStart(6, "0"); };
  const e2 = { ...env, ADMIN_TOTP_SECRET: SECRET };
  const no = await adm(e2, "/metrics");
  eq([no.http, no.error], [401, "otp"], "2-step on: password alone is not enough");
  eq((await adm(e2, "/metrics", { session: "v1.123.abc" })).error, "otp", "a made-up session is refused");
  const l = await worker.fetch(new Request("https://lic.example/admin/api/login", { method: "POST", body: JSON.stringify({ otp: code(Math.floor(clock / 30000)) }),
    headers: { Authorization: "Bearer " + env.ADMIN_TOKEN, "Content-Type": "application/json", "CF-Connecting-IP": "198.51.100.200" } }), e2, { waitUntil() {} });
  const session = (await l.json()).session;
  ok(/^v1\./.test(session || ""), "login gave a session");
  eq((await adm(e2, "/metrics", { session })).http, 200, "with the session");
}

// ------------------------------------------------------------ 2. empty: nothing made up
st.db.exec("DELETE FROM meta WHERE k LIKE 'mx:%'");   // the auth calls above filled the cache
{
  resetOps();
  const r = await metrics();
  eq(r.http, 200);
  eq(r.members, { error: "not set" }, "Supabase not configured: said so, no number");
  eq([r.usage.dau, r.usage.wau, r.usage.mau, r.usage.installs], [0, 0, 0, 0]);
  eq(r.keys.total, 0); eq(r.keys.paid, 0); eq(r.subscriptions, { total: 0, active: 0, atStart: 0, kept: 0, churned: 0, started30: 0 });
  eq([r.revenue.gross, r.revenue.refunded, r.revenue.mrr, r.revenue.mrrUnpriced, r.revenue.paidOrders], [0, 0, 0, 0, 0], "₩0 when there are no paid orders");
  eq(r.conversion.paidKeys.pct, null, "no keys: no percentage");
  eq(r.conversion.orders.pct, null);
  eq(r.conversion.paidInstalls, { paid: 0, total: 0, pct: null });
  eq(r.tickets.total, 0);
  eq(r.errors, { collected: false }, "crash reports are not collected");
  eq(r.compat, { collected: false });
  eq(r.releases.channels, [], "no release list yet");
  eq(ops.list, 5, "one list per prefix (lic:, ord:, tk:, pay:p:, pay:s:)");
  eq(ops.get, 0, "no KV get: metadata only");
  eq(ops.put, 0, "nothing written to KV");
}

// ------------------------------------------------------------ 3. fixtures: numbers computed from them
const ago = d => iso(clock - d * DAY), ahead = d => iso(clock + d * DAY);
const lic = (id, m) => { kv.set("lic:" + id, "key-text-" + id); md.set("lic:" + id, { email: "", note: "", order: "", sub: "", revoked: "", test: false, ...m }); };
lic("a000000000000001", { src: "payment", plan: "premium", issued: ago(10), expires: ahead(20), email: "buyer1@example.com", order: "SB-AAAA-AAAA" });
lic("a000000000000002", { src: "payment", plan: "ultra", issued: ago(100), expires: ago(60) });                  // paid, expired, old
lic("a000000000000003", { src: "subscription", plan: "premium", sub: "111", issued: ago(50), expires: ago(19) }); // sub 111: renewed
lic("a000000000000004", { src: "subscription", plan: "premium", sub: "111", issued: ago(19), expires: ahead(12) });
lic("a000000000000005", { src: "subscription", plan: "ultra", sub: "222", issued: ago(45), expires: ago(14) });   // sub 222: ran out (churn)
lic("a000000000000006", { src: "subscription", plan: "premium", sub: "333", issued: ago(5), expires: ahead(26) }); // sub 333: new
lic("a000000000000007", { src: "referral", plan: "premium", issued: ago(2), expires: ahead(1), note: "추천 코드 FREE" });
lic("a000000000000008", { src: "manual", plan: "biz", issued: ago(40), expires: ahead(300), note: "홍길동 리뷰용" });
lic("a000000000000009", { src: "manual", plan: "premium", issued: ago(3), expires: ahead(30), revoked: "공유" });
lic("a00000000000000a", { src: "subscription", plan: "premium", sub: "444", issued: ago(1), expires: ahead(1), test: true });  // test: left out
const ord = (code, m) => { kv.set("ord:" + code, ""); md.set("ord:" + code, { plan: "yearly", method: "manual", payer: "김결제", msg: "메모", ...m }); };
ord("SB-AAAA-AAAA", { status: "approved", at: ago(11), approvedAt: ago(10), keyId: "a000000000000001" });
ord("SB-BBBB-BBBB", { status: "requested", at: ago(1) });
ord("SB-CCCC-CCCC", { status: "paid", at: ago(2) });
ord("SB-DDDD-DDDD", { status: "rejected", at: ago(40) });
ord("SB-EEEE-EEEE", { status: "refunded", at: ago(20), approvedAt: ago(20), method: "card" });
const tk = (id, m, body) => { kv.set("tk:" + id, JSON.stringify(body || {})); md.set("tk:" + id, { cat: "other", status: "open", subj: "제목 " + id, created: ago(1), rs: "", order: "", acct: "", key: "", ...m }); };
tk("T-AAAA-AAAA", { cat: "bug", status: "open" });
tk("T-BBBB-BBBB", { cat: "refund", status: "closed", rs: "done", created: ago(19), order: "SB-EEEE-EEEE" }, { refund: { amount: 29000 } });
tk("T-CCCC-CCCC", { cat: "refund", status: "answered", rs: "requested", created: ago(45) });
tk("T-DDDD-DDDD", { cat: "refund", status: "closed", rs: "done", created: ago(3) }, { refund: {} });   // done, no amount entered
// the payment layer as src/pay/core.js writes it (test_pay_admin.mjs checks the same numbers on records it really made)
const pay = (id, v, meta = true) => { kv.set("pay:p:" + id, JSON.stringify({ id, ...v })); if (meta) md.set("pay:p:" + id, { st: v.status, am: v.amount, rf: v.refunded || 0, pd: v.paidAt || "", at: v.paidAt || "", te: v.test ? 1 : 0, pv: "toss", pl: v.plan, kd: v.kind, sb: "" }); };
pay("SB-PPPP-PPPP", { plan: "ultra_monthly", kind: "sub", amount: 8900, status: "cancelled", refunded: 8900, paidAt: ago(3), order: "SB-PPPP-PPPP", keyId: "a000000000000001" });
pay("SB-QQQQ-QQQQ", { plan: "ultra_yearly", kind: "once", amount: 59900, status: "paid", refunded: 0, paidAt: ago(60) }, false);   // no metadata: read once
pay("SB-TTTT-TTTT", { plan: "premium_monthly", amount: 2900, status: "paid", paidAt: ago(1), test: true });
pay("SB-FFFF-FFFF", { plan: "monthly", amount: 2900, status: "failed" });
pay("SB-MMMM-MMMM", { plan: "monthly", amount: 2900, paid: 100, refunded: 100, status: "mismatch" });
ord("SB-QQQQ-QQQQ", { status: "approved", at: ago(60), approvedAt: ago(60), method: "pg", amount: 59900 });   // its order: not summed again
const psub = (id, st, am, en = "") => { kv.set("pay:s:" + id, JSON.stringify({ id, plan: "ultra_monthly", amount: am, status: st, member: "m123" })); md.set("pay:s:" + id, { st, nx: "", pv: "toss", pl: "ultra_monthly", pe: "", am, te: 0, en }); };
psub("9000000000000000001", "active", 8900);
psub("9000000000000000002", "pending", 8900);
psub("9000000000000000003", "cancelled", 8900, ago(5));
lic("a00000000000000c", { src: "subscription", plan: "ultra", sub: "9000000000000000001", issued: ago(3), expires: ahead(30) });
// opt-in pings: three installs this month, two of them this week, one today
const id = n => n.toString(16).padStart(32, "0");
const ping = (n, extra) => st.obj.ping(cleanPing({ id: id(n), ver: "0.8.22", os: "win", plan: "free", fg: 0, boost: 0, ...extra }, "KR"));
const real = clock;
clock = real - 20 * DAY; ping(1, { ver: "0.8.21" });
clock = real - 3 * DAY; ping(2, { plan: "premium", fg: 2, boost: 1 });
clock = real; ping(3, { plan: "ultra", fg: 4 });
st.obj.flush(clock, true);

{
  clock += 2 * HOUR;   // the empty rollup above is old now
  resetOps();
  const r = await metrics();
  eq(r.http, 200);
  eq(r.keys.total, 11, "all lic: rows");
  eq(r.keys.test, 1);
  eq([r.keys.paid, r.keys.free, r.keys.manual, r.keys.referral], [7, 3, 2, 1], "paid = payment + card subscription; free = gifts and hand-issued");
  eq([r.keys.active, r.keys.expired, r.keys.revoked], [6, 3, 1]);
  eq([r.keys.activePaid, r.keys.activeFree], [4, 2]);
  eq(r.keys.tiers, { premium: 3, ultra: 1 }, "active paid keys by plan");
  eq(r.subscriptions, { total: 4, active: 3, atStart: 2, kept: 1, churned: 1, started30: 2 }, "111 kept, 222 churned, 333 and the payment-layer one new; test 444 left out");
  eq(r.orders.status, { approved: 2, requested: 1, paid: 1, rejected: 1, refunded: 1 });
  eq(r.orders.method, { manual: 4, card: 2 });
  eq([r.orders.created30, r.orders.approved30], [4, 1]);
  eq([r.revenue.unpriced], [2], "orders outside the payment layer carry no amount: counted as 금액 기록 없음, never priced by guess");
  eq(r.payments, { payments: 5, paid: 2, paidWon: 8900 + 59900, paid30Won: 8900, refunds: 1, refundedWon: 8900, test: 1, skipped: 0,
                   subs: 2, subsActive: 1, subsEnded30: 1, mrr: 8900 }, "payment layer: amounts from its records; test, failed and mismatched payments and a pending subscription left out");
  eq([r.revenue.paidOrders, r.revenue.refundedOrders, r.revenue.priced, r.revenue.gross, r.revenue.refunded, r.revenue.mrr],
     [4, 2, 2, 68800, 8900, 8900], "revenue: priced payments summed, unpriced orders only counted");
  eq(r.revenue.mrrUnpriced, 2, "two active Lemon Squeezy subscriptions without an amount");
  eq(r.conversion.paidKeys, { paid: 7, total: 10, pct: 70 });
  eq(r.conversion.orders, { approved: 3, created: 6, pct: 50 });
  eq(r.conversion.paidInstalls, { paid: 2, total: 3, pct: 66.7 }, "opt-in installs on a paid plan / installs seen in 30 days");
  eq(r.tickets.status, { open: 1, closed: 2, answered: 1 });
  eq(r.tickets.refunds, { requested: 1, approved: 0, done: 2, rejected: 0 });
  eq([r.tickets.refundWon, r.tickets.refundWonMissing], [29000, 1], "refund amounts from finished refunds; one without an amount");
  eq(r.tickets.created30, 3);
  eq([r.usage.dau, r.usage.wau, r.usage.mau, r.usage.installs], [1, 2, 3, 3]);
  eq(r.versions.map(v => [v.k, v.n]).sort(), [["0.8.21", 1], ["0.8.22", 2]]);
  eq(r.features.installs, 3); eq(r.features.frameGen, 2); eq(r.features.boost, 1); eq(r.features.multipliers, { 2: 1, 4: 1 });
  eq(r.members, { error: "not set" }, "members: Supabase not configured yet (section 5 sets it up)");
  eq(supaCalls, 0, "not configured: Supabase is not called");
  eq([ops.list, ops.get, ops.put], [5, 3, 0], "5 lists, a get per finished refund and for the one payment without metadata, no KV write");
  // ---- 4. no personal data in the answer
  const text = JSON.stringify(r);
  for (const bad of ["@", "m123", "SB-PPPP", "SB-QQQQ", "buyer1", "SB-AAAA", "T-AAAA", "a000000000000001", "김결제", "홍길동", "key-text", "alice", "INVITE01", "제목", "추천 코드"])
    ok(!text.includes(bad), "no personal data or identifiers in the answer: " + bad);
}
// (the members block above needs Supabase: set it up and look again)
env.SUPABASE_URL = "https://supa.example"; env.SUPABASE_SECRET_KEY = "sb_secret_test";
st.db.exec("DELETE FROM meta WHERE k = 'mx:members'");

// ------------------------------------------------------------ 5. caching: what one dashboard load costs
{
  let r = await metrics();
  eq(supaCalls, 1, "members counted from Supabase once");
  eq(r.members, { total: 3, week: 1, active: 2, blocked: 0, email: 2, twofa: 1, invited: 1 }, "members: the summary only");
  ok(!JSON.stringify(r).includes("alice") && !JSON.stringify(r).includes("INVITE01"), "member rows from admin/list are dropped");
  resetOps();
  const calls0 = st.calls;
  r = await metrics();
  eq([ops.list, ops.get, ops.put], [0, 0, 0], "a cached load reads no KV at all");
  eq(supaCalls, 1, "and does not ask Supabase again");
  eq(st.calls - calls0, 3, "three Stats object calls: the login gate (as every admin call), the read and the write-budget peek");
  eq(r.keys.total, 11, "same numbers from the cache");
  // a new key does not show until the rollup is an hour old ...
  lic("a00000000000000b", { src: "payment", plan: "premium", issued: iso(clock), expires: ahead(30) });
  eq((await metrics()).keys.total, 11, "cached for an hour");
  // ... or the owner asks for it after 5 minutes
  r = await metrics("?fresh=1");
  ok(r.freshRefused > 0, "fresh refused while the rollup is younger than 5 minutes");
  eq(r.keys.total, 11);
  clock += METRICS.freshMinMs + 1000;
  resetOps();
  r = await metrics("?fresh=1");
  eq([r.keys.total, r.freshRefused], [12, undefined], "fresh=1 recomputes after 5 minutes");
  eq(ops.list, 5);
  clock += METRICS.kvTtlMs + 1000;
  resetOps();
  await metrics();
  eq(ops.list, 5, "recomputed after an hour by itself");
  eq(supaCalls, 2, "members again after an hour");
  // Supabase down: said so, and retried only after METRICS.retryMs
  supaDown = true;
  clock += METRICS.membersTtlMs + 1000;
  r = await metrics();
  eq(r.members, { error: "unavailable" });
  const n = supaCalls;
  await metrics();
  eq(supaCalls, n, "no retry at once");
  supaDown = false;
  clock += METRICS.retryMs + 1000;
  eq((await metrics()).members.total, 3, "retried after 10 minutes");
  // bounded: 2,500 keys take 3 list pages, never a get each
  for (let i = 0; i < 2500; i++) lic("b" + String(i).padStart(15, "0"), { src: "referral", plan: "premium", issued: ago(1), expires: ahead(1) });
  clock += METRICS.kvTtlMs + 1000;
  resetOps();
  r = await metrics();
  eq(r.keys.total, 2512);
  eq([ops.list, ops.get], [7, 3], "lic: 3 pages + ord: + tk: + pay:p: + pay:s:, and 2 refund amounts + 1 payment without metadata");
  for (let i = 0; i < 2500; i++) { kv.delete("lic:b" + String(i).padStart(15, "0")); md.delete("lic:b" + String(i).padStart(15, "0")); }
}

// ------------------------------------------------------------ 6. the Stats object down: a clear 503, no KV listing
{
  st.down = true;
  resetOps();
  const r = await metrics();
  st.down = false;
  ok(r.http === 503 || r.http === 429, "503 when the Stats object cannot be reached (" + r.http + ")");
  eq(ops.list, 0, "nothing listed when the cache cannot be read");
}

// ------------------------------------------------------------ 7. the rollups: one row per day and kind, written at most once a minute
{
  st.db.exec("DELETE FROM rollup");
  st.obj.pending.clear();
  st.obj.flushed = clock;
  const rowsWritten = () => st.rows("SELECT day, kind, n FROM rollup ORDER BY kind");
  for (let i = 0; i < 50; i++) { clock += 100; await st.binding.get().fetch("https://stats/ping", { method: "POST", body: JSON.stringify(cleanPing({ id: id(9), ver: "0.8.22", os: "win", plan: "free", fg: 0, boost: 0 }, "KR")) }); }
  eq(rowsWritten().length, 0, "50 pings in 5 seconds: nothing written yet");
  clock += ROLLUP.flushMs;
  await st.binding.get().fetch("https://stats/ping", { method: "POST", body: JSON.stringify(cleanPing({ id: id(9), ver: "0.8.22", os: "win", plan: "free", fg: 0, boost: 0 }, "KR")) });
  const w = rowsWritten();
  eq(w.map(r => r.kind), ["do", "ping", "ping_saved"], "one row per kind");
  eq(w.find(r => r.kind === "ping").n, 51);
  eq(w.find(r => r.kind === "ping_saved").n, 1, "only the first ping of the burst was stored (QUIET_MS)");
  const r = await metrics();
  ok(r.limits.find(l => l.id === "doReq").used >= 52, "DO requests counted");
  const k = r.rollup.kinds;
  eq(r.limits.find(l => l.id === "workers").used, k.ping.today + (k.admin?.today || 0), "Workers: pings + admin calls (a lower bound)");
  eq(r.limits.find(l => l.id === "doStorage").used, null, "no databaseSize in the test double: unknown, not 0");
  eq(r.limits.find(l => l.id === "kvRead").used, null, "KV reads: not counted here, never guessed");
  eq(r.limits.length, FREE_LIMITS.length);
  // the tick prunes rows older than ROLLUP.keepDays
  st.db.prepare("INSERT INTO rollup (day, kind, n) VALUES ('2025-01-01', 'do', 5)").run();
  globalThis.fetch = async () => new Response("[]", { status: 200 });
  await st.obj.tick();
  eq(st.rows("SELECT COUNT(*) AS n FROM rollup WHERE day = '2025-01-01'")[0].n, 0, "old rollup rows pruned");
}

// ------------------------------------------------------------ 8. releases per update channel, from the kept release list
{
  const list = [
    { tag_name: "v0.8.22", published_at: "2026-12-05T00:00:00Z", prerelease: false, draft: false, assets: [{ name: "releases.win.json", download_count: 1 }] },
    { tag_name: "v0.9.0-beta.1", published_at: "2026-12-09T00:00:00Z", prerelease: true, draft: false, assets: [{ name: "releases.win-beta.json", download_count: 1 }] },
    { tag_name: "v0.8.21", published_at: "2026-12-01T00:00:00Z", prerelease: false, draft: false, assets: [{ name: "releases.win.json", download_count: 1 }, { name: "releases.osx.json", download_count: 1 }] },
    { tag_name: "v0.9.1-draft", published_at: "2026-12-10T00:00:00Z", draft: true, assets: [{ name: "releases.win.json", download_count: 1 }] },
  ];
  st.obj.saveDownloads(list);
  const r = await metrics();
  eq(r.releases.channels, [
    { channel: "osx", tag: "v0.8.21", published: "2026-12-01T00:00:00Z", pre: false },
    { channel: "prerelease", tag: "v0.9.0-beta.1", published: "2026-12-09T00:00:00Z", pre: true },
    { channel: "stable", tag: "v0.8.22", published: "2026-12-05T00:00:00Z", pre: false },
    { channel: "win", tag: "v0.8.22", published: "2026-12-05T00:00:00Z", pre: false },
    { channel: "win-beta", tag: "v0.9.0-beta.1", published: "2026-12-09T00:00:00Z", pre: true },
  ], "drafts left out; newest release of each channel");
  eq(releaseChannels(null), { at: null, channels: [], releases: 0 });
}

// ------------------------------------------------------------ 9. terms: read-only view, generated module up to date
{
  eq(readFileSync(new URL("./src/terms_admin.js", import.meta.url), "utf8").replace(/\r\n/g, "\n"), termsAdminModule(),
     "src/terms_admin.js is stale: run node build_admin.mjs");
  const meta = { current: "2026-12-10", noticeDays: 30, marginDays: 7, versions: [
    { version: "2026-11-06", noticeDate: "2026-11-06", effectiveDate: "2026-11-06", notices: [] },
    { version: "2026-12-05", noticeDate: "2026-12-05", effectiveDate: "2027-01-08", notices: [{ date: "2026-12-05", channel: "app", note: "" }] },
    { version: "2026-12-10", noticeDate: "2026-12-10", effectiveDate: "2027-01-16", pending: true, notices: [] } ] };
  const v = termsView(meta, Date.parse("2026-12-10T03:00:00Z"));
  eq([v.today, v.inForce], ["2026-12-10", "2026-11-06"]);
  eq(v.versions.map(x => [x.version, x.state, x.daysToEffective]), [["2026-12-10", "pending", 37], ["2026-12-05", "announced", 29], ["2026-11-06", "inForce", 0]]);
  eq(termsView(meta, Date.parse("2027-01-08T00:00:00Z")).inForce, "2026-12-05", "in force from its effective day (KST)");
  const r = await metrics();
  ok(r.terms.versions.length >= 1 && r.terms.current, "the real terms.json is shown");
}

// ------------------------------------------------------------ 10. small helpers
eq([wonOf(29000), wonOf("29,000원"), wonOf(-1), wonOf("abc"), wonOf(1.5), wonOf(undefined)], [29000, 29000, null, null, null, null]);
eq(conversion({}, {}).paidKeys, null, "no KV rollup: no key conversion");

// ------------------------------------------------------------ 11. the dashboard page: both new tabs, the compat card links to its tab
{
  const { ADMIN_HTML } = await import("./src/admin_page.js");
  const html = readFileSync(new URL("./admin/admin.html", import.meta.url), "utf8").replace(/\r\n?/g, "\n");
  eq(ADMIN_HTML, html, "src/admin_page.js is stale: run node build_admin.mjs");
  const tabs = JSON.parse(html.match(/const TABS = (\[[^\]]*\]);/)[1]);
  ok(tabs.includes("ops") && tabs.includes("compat"), "운영 지표 and 호환성 목록 tabs");
  for (const t of tabs) {
    ok(html.includes(`<button data-tab="${t}"`), "menu button for " + t);
    ok(new RegExp(`<section class="tab( hide)?" data-tab="${t}"`).test(html), "section for " + t);
  }
  ok(/\$\("oGoCompat"\)\.onclick = \(\) => showTab\("compat"\)/.test(html), "the game-compat card opens the compat tab");
  ok(!html.includes("게임 호환성 작업이 합쳐진 뒤"), "no wording from before the merge");
}

Date.now = realNow;
console.log("ok", checks, "checks");
