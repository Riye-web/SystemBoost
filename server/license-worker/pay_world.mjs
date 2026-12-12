// The stand-in world of the payment tests (test_pay_races.mjs, test_pay_invariants.mjs): the real Worker with fake KV,
// the real Stats class, and a stand-in Toss or PortOne that keeps its own books, so a test can count the money.
import assert from "node:assert/strict";
import { createHash, generateKeyPairSync } from "node:crypto";
import worker from "./src/index.js";
import { fakeStats } from "./fake_stats.mjs";

export const TOKEN = "made-up-admin-token-0123456789";
export const out = (o, s = 200) => new Response(JSON.stringify(o), { status: s, headers: { "content-type": "application/json" } });

/** A fresh server with one company: {env, books, hold, ...}. books: pid -> {id, key, total, cancelled, status, ...}. */
// one signing key for every world: the Worker keeps the key it imported first for the life of the process
const PRIVATE_KEY = generateKeyPairSync("ec", { namedCurve: "P-256" }).privateKey.export({ type: "pkcs8", format: "pem" });
export function world(company) {
  const kv = new Map(), md = new Map(), st = fakeStats(), books = new Map(), ctl = { fault: null, puts: 0, charges: 0, refunds: 0, deletes: 0, atCharge: null };
  kv.set("config:support", JSON.stringify({ seller: { name: "Test Seller", rep: "Test Rep", address: "Test Address 1", bizNo: "123-45-67891", mailOrderNo: "2026-Test-0000", email: "s@example.com", phone: "02-0000-0000" } }));
  const env = {
    LICENSES: {
      get: async k => kv.get(k) ?? null, getWithMetadata: async k => ({ value: kv.get(k) ?? null, metadata: md.get(k) ?? null }),
      put: async (k, v, o) => { ctl.puts++; kv.set(k, v); md.set(k, o?.metadata ?? null); }, delete: async k => { kv.delete(k); md.delete(k); },
      list: async ({ prefix }) => ({ keys: [...kv.keys()].filter(k => k.startsWith(prefix)).sort().map(name => ({ name, metadata: md.get(name) })), list_complete: true }),
    },
    STATS: st.binding, LICENSE_PRIVATE_KEY: PRIVATE_KEY,
    ADMIN_TOKEN: TOKEN, PUBLIC_URL: "https://lic.example", SALES_MODE: "live",
    ...(company === "toss" ? { TOSS_CLIENT_KEY: "live_ck_madeup", TOSS_SECRET_KEY: "live_sk_madeup", TOSS_WEBHOOK_SECRET: "made-up-hook" }
                           : { PORTONE_STORE_ID: "store-made-up", PORTONE_CHANNEL_KEY: "channel-live", PORTONE_API_SECRET: "api-made-up", PORTONE_WEBHOOK_SECRET: "whsec_" + Buffer.from("made-up-portone-webhook").toString("base64") }),
  };
  const toss = p => ({ paymentKey: p.key, orderId: p.id, status: p.status === "failed" ? "ABORTED" : p.cancelled >= p.total ? "CANCELED" : p.cancelled ? "PARTIAL_CANCELED" : "DONE", currency: p.currency || "KRW",
                       totalAmount: p.total, balanceAmount: p.total - p.cancelled, receipt: { url: "https://receipt.example/" + p.id } });
  const portone = p => ({ id: p.id, status: p.status === "failed" ? "FAILED" : p.cancelled >= p.total ? "CANCELLED" : p.cancelled ? "PARTIAL_CANCELLED" : "PAID", storeId: p.store || "store-made-up", currency: p.currency || "KRW",
                          channel: p.channel || { type: "LIVE", key: "channel-live", pgProvider: "X", pgMerchantId: "m" }, amount: { total: p.total, paid: p.total, cancelled: p.cancelled } });
  const idems = new Map(), authUsed = new Set();   // Toss: the first answer of an Idempotency-Key is the answer
  const pay = (id, total) => { const p = books.get(id) || { id, key: "pk_" + id, total, cancelled: 0, status: "paid" }; books.set(id, p); ctl.charges++; return p; };
  async function company1(url, init) {
    const u = new URL(url), b = init.body ? JSON.parse(init.body) : {}, path = u.pathname, idem = init.headers?.["Idempotency-Key"];
    const view = company === "toss" ? toss : portone;
    const kind = init.method === "DELETE" ? "delete" : /cancel$/.test(path) ? "refund" : init.method === "GET" ? "look" : /\/billing-key$|\/v1\/billing\/bk/.test(path) ? "charge" : "other";
    if (kind === "delete") { ctl.deletes++; return out({}); }
    if (kind === "charge" && idem && idems.has(idem)) return idems.get(idem)();
    if (kind === "charge" && ctl.atCharge) { const f = ctl.atCharge; ctl.atCharge = null; await f(); }
    const f = ctl.fault?.(kind, path);
    if (f?.before) { const r = f.before; if (idem) idems.set(idem, r); return r(); }   // refused or lost before anything happened
    let answer;
    if (kind === "charge") {
      const id = company === "toss" ? b.orderId : decodeURIComponent(path.split("/")[2]);
      if (books.get(id)?.status === "paid") answer = () => company === "toss" ? out({ code: "DUPLICATED_ORDER_ID" }, 400) : out({ type: "ALREADY_PAID" }, 409);
      else if (ctl.decline) { if (company !== "toss") books.set(id, { id, total: b.amount.total, cancelled: 0, status: "failed" }); answer = () => company === "toss" ? out({ code: "REJECT_CARD_PAYMENT" }, 403) : out({ type: "PG_PROVIDER" }, 502); }
      else { const p = pay(id, b.amount?.total ?? b.amount); answer = () => out(view(p)); }
      if (idem) idems.set(idem, answer);
    } else if (kind === "refund") {
      const key = decodeURIComponent(path.split("/").at(-2)), p = [...books.values()].find(x => x.key === key || x.id === key), left = p.total - p.cancelled, take = b.cancelAmount ?? b.amount ?? left;
      if (idem && idems.has(idem)) return idems.get(idem)();
      if (b.currentCancellableAmount !== undefined && b.currentCancellableAmount !== left) return out({ type: "CANCELLABLE_AMOUNT_CONSISTENCY_BROKEN" }, 409);
      if (take > left || !take) return out({ code: "NOT_CANCELABLE_AMOUNT", type: "CANCEL_AMOUNT_EXCEEDS_CANCELLABLE_AMOUNT" }, 403);
      p.cancelled += take; ctl.refunds++; answer = () => out(view(p)); if (idem) idems.set(idem, answer);
    } else if (kind === "look") {
      const key = decodeURIComponent(path.split("/").at(-1)), p = [...books.values()].find(x => x.key === key || x.id === key);
      answer = () => p ? out(view(p)) : out({ code: "NOT_FOUND_PAYMENT", type: "PAYMENT_NOT_FOUND" }, 404);
    } else if (/authorizations\/issue$/.test(path)) {   // Toss: the authKey is a one-time key
      if (authUsed.has(b.authKey)) answer = () => out({ code: "INVALID_AUTH_KEY", message: "used" }, 400);
      else { authUsed.add(b.authKey); answer = () => out({ billingKey: "bk_" + b.authKey }); }
    }
    else if (/confirm$/.test(path)) { const p = pay(b.orderId, b.amount); answer = () => out(view(p)); }
    if (f?.after) return f.after();   // it happened, but the answer is lost
    return answer();
  }
  globalThis.fetch = async (url, init = {}) => { assert.match(String(url), /^https:\/\/api\.(tosspayments\.com|portone\.io)\//); return company1(String(url), { method: "GET", ...init }); };
  let ipN = 0;
  const call = (path, init = {}, ip) => worker.fetch(new Request("https://lic.example" + path, { ...init, headers: { "CF-Connecting-IP": ip || "10.9." + (++ipN >> 8 & 255) + "." + (ipN & 255), ...(init.headers || {}) } }), env, { waitUntil() {} });
  const j = async r => ({ http: r.status, ...(await r.json()) });
  const post = async (path, b) => j(await call(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(b) }));
  const adm = async (path, b) => j(await call("/admin/api" + path, { method: b ? "POST" : "GET", headers: { Authorization: "Bearer " + TOKEN, "Content-Type": "application/json" }, body: b ? JSON.stringify(b) : undefined }));
  const rec = k => JSON.parse(kv.get(k) || "null");
  const back = (c, kind) => company === "toss"
    ? `/pay/return/toss?order=${c.code}` + (kind === "sub" ? `&authKey=${c.code}&customerKey=${md.get("ord:" + c.code).customerKey}` : `&paymentKey=pk_${c.code}&orderId=${c.code}&amount=${c.amount}`)
    : `/pay/return/portone?order=${c.code}` + (kind === "sub" ? `&billingKey=bk_${c.code}` : `&paymentId=${c.code}`);
  const buy = async (plan, kind) => {
    const c = await post("/pay/checkout", { plan, kind });
    assert.equal(c.http, 200, JSON.stringify(c));
    if (company === "portone" && kind === "once") pay(c.code, c.amount);
    const r = await call(back(c, kind));
    assert.equal(r.status, 302, await r.text());
    const key = (await post("/claim", { session: c.code })).key;
    return { code: c.code, key, sub: JSON.parse(Buffer.from(key.split(".")[0], "base64url")).sub };
  };
  const cron = async at => { const w = []; await worker.scheduled({ scheduledTime: at }, env, { waitUntil: p => w.push(p) }); await Promise.allSettled(w); };
  const money = () => [...books.values()].filter(p => p.status === "paid").reduce((x, p) => x + p.total - p.cancelled, 0);
  const keys = () => [...kv.keys()].filter(k => k.startsWith("lic:")).length;
  const due = id => Date.parse(rec("pay:s:" + id).periodEnd) + 60e3;
  const audit = () => st.rows("SELECT action, detail FROM audit_log");
  // ten minutes later for the counter object: locks and "first one wins" marks of up to ten minutes (a holder that
  // died with its Worker) have run out; the long marks (stop, end, tries, handled webhooks) stay
  const later = () => st.db.prepare("DELETE FROM counters WHERE name LIKE 'pay:%' AND exp <= ?").run(Date.now() + 601e3);
  return { env, kv, md, st, books, ctl, call, post, adm, rec, back, buy, cron, money, keys, due, audit, later };
}
export const kid = key => createHash("sha256").update(key.trim()).digest("hex").slice(0, 16);
