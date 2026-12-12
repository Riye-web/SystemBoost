// How long key records stay (src/key_keep.js): the KV expiry the server writes, the daily look through older records,
// and that nothing of a working key ever goes. Fake KV that really drops what has expired, made-up keys.
//   node test_key_keep.mjs
import assert from "node:assert/strict";
import { createHash, generateKeyPairSync } from "node:crypto";
import worker from "./src/index.js";
import { fakeStats } from "./fake_stats.mjs";
import { SELLER_SET } from "./fake_seller.mjs";
import { KEEP_FREE, SWEEP, keepTtl } from "./src/key_keep.js";
import { KEEP_PAID } from "./src/pay/util.js";

globalThis.fetch = async url => assert.fail("no network in this test: " + url);
const DAY = 864e5, kv = new Map();   // name -> {v, m, until}
let clock = Date.now(), puts = 0, dels = 0, lists = 0, n = 0;
const RealDate = Date;
globalThis.Date = class extends RealDate { constructor(...a) { if (a.length) super(...a); else super(clock); } static now() { return clock; } };
const live = k => { const x = kv.get(k); if (x && x.until <= clock) { kv.delete(k); return undefined; } return x; };
const st = fakeStats();
const env = {
  LICENSES: {
    get: async k => live(k)?.v ?? null, getWithMetadata: async k => ({ value: live(k)?.v ?? null, metadata: live(k)?.m ?? null }),
    put: async (k, v, o) => { puts++; assert.ok(o?.expirationTtl === undefined || o.expirationTtl >= 60, "KV wants at least 60 seconds"); kv.set(k, { v, m: o?.metadata ?? null, until: o?.expirationTtl ? clock + o.expirationTtl * 1000 : Infinity }); },
    delete: async k => { dels++; kv.delete(k); },
    list: async ({ prefix, cursor, limit = 1000 }) => { lists++; const all = [...kv.keys()].filter(k => k.startsWith(prefix) && live(k)).sort(), at = Number(cursor || 0);
      return { keys: all.slice(at, at + limit).map(name => ({ name, metadata: kv.get(name).m })), list_complete: at + limit >= all.length, cursor: String(at + limit) }; },
  },
  STATS: st.binding, LICENSE_PRIVATE_KEY: generateKeyPairSync("ec", { namedCurve: "P-256" }).privateKey.export({ type: "pkcs8", format: "pem" }),
  ADMIN_TOKEN: "made-up-admin-token-0123456789", PUBLIC_URL: "https://lic.example", SALES_MODE: "off",
};
kv.set("config:support", { v: SELLER_SET, m: null, until: Infinity });
let ip = 0;
const call = async (path, b, auth) => { const r = await worker.fetch(new Request("https://lic.example" + path, { method: b ? "POST" : "GET", headers: { "Content-Type": "application/json", "CF-Connecting-IP": "10.3.0." + (++ip & 255), ...(auth ? { Authorization: "Bearer " + env.ADMIN_TOKEN } : {}) }, body: b ? JSON.stringify(b) : undefined }), env, { waitUntil() {} }); return { http: r.status, ...(await r.json()) }; };
const adm = (p, b) => call("/admin/api" + p, b, true);
const cron = async at => { const w = []; await worker.scheduled({ scheduledTime: at }, env, { waitUntil: p => w.push(p) }); await Promise.allSettled(w); };
const sweepTime = d => { const t = new Date(clock + d * DAY); t.setUTCHours(SWEEP.hour, 7, 0, 0); return t.getTime(); };
const kid = k => createHash("sha256").update(k).digest("hex").slice(0, 16);
const left = k => (live(k).until - clock) / 1000;
const near = (a, b, what) => { assert.ok(Math.abs(a - b) < 5, `${what}: ${a} is not ${b}`); n++; };
const ok = (c, what) => { assert.ok(c, what); n++; };
const iso = t => new Date(t).toISOString().replace(/\.\d+Z$/, "Z");

// ---- what the server writes
await adm("/pay-links", { yearly: "https://pay.example/y" });
const code = (await call("/order?plan=yearly&method=manual", {})).code, paid = await adm("/orders/approve", { code });
const meta = kv.get("lic:" + paid.id).m, end = Date.parse(meta.expires);
near(left("lic:" + paid.id), (end - clock) / 1000 + KEEP_PAID, "a key of a paid order: 5 years after its last day");
const gift = await adm("/issue", { plan: "days", days: 30, note: "선물" });
near(left("lic:" + gift.id), (Date.parse(kv.get("lic:" + gift.id).m.expires) - clock) / 1000 + KEEP_FREE, "a key made by hand: a year after its last day");
// blocked: from that day; the block mark outlives the key's own end; unblocked: as before
clock += 10 * DAY;
await adm("/revoke", { id: paid.id, reason: "시험" });
near(left("lic:" + paid.id), KEEP_PAID, "blocked: 5 years from that day");
ok(left("revoked:" + paid.id) * 1000 > end - clock, "the block mark stays until the key has run out by itself");
clock += DAY;
await adm("/revoke", { id: paid.id, reason: "다시" });
near(left("lic:" + paid.id), KEEP_PAID - 86400, "blocking it again does not start the time again");
await adm("/unrevoke", { id: paid.id });
near(left("lic:" + paid.id), (end - clock) / 1000 + KEEP_PAID, "unblocked: by its last day again");
ok(kv.get("lic:" + paid.id).m.revokedAt === undefined, "no block day left");
// a key without an end
ok(keepTtl({ src: "payment", expires: "" }) === undefined, "a key without an end that works: no expiry");
ok(keepTtl({ src: "payment", expires: "", revoked: "x", revokedAt: iso(clock) }) === KEEP_PAID, "blocked: 5 years");

// ---- records from before: no expiry on them
const old = (id, m, more = {}) => kv.set("lic:" + id, { v: more.v || "key." + id, m: { plan: "premium", email: "", src: "manual", expires: "", revoked: "", ...m }, until: Infinity });
const id = i => i.toString(16).padStart(16, "0");
const past = (d, o = {}) => ({ expires: iso(clock - d * DAY), ...o });
const YEARS5 = KEEP_PAID / 86400;
old(id(1), past(400));                                             // by hand, over for more than a year
old(id(2), past(300));                                             // by hand, under a year
old(id(3), past(400, { src: "payment" }));                         // paid: 5 years
old(id(4), past(YEARS5 + 2, { src: "subscription", email: "A@Example.com" }), { v: "oldkey.one" });
old(id(5), { expires: "" });                                       // no end, works
old(id(6), { expires: iso(clock + 5 * DAY), src: "payment" });     // works
old(id(7), { expires: "", revoked: "공유", src: "payment" });       // blocked on a day nobody wrote down, no end
old(id(8), past(400, { revoked: "환불" }));
old(id(9), past(400, { test: true, src: "payment" }));             // a test key took no money
kv.set("lic:" + id(10), { v: "key.ten", m: null, until: Infinity });   // says nothing about itself
kv.set("lic:" + kid("k.e"), { v: "k.e", m: { src: "subscription", expires: iso(clock - (YEARS5 + 3) * DAY), email: "b@example.com" }, until: Infinity });
kv.set("email:b@example.com", { v: "k.e", m: null, until: Infinity });
kv.set("email:a@example.com", { v: "another.key", m: null, until: Infinity });
for (const i of [7, 8]) kv.set("revoked:" + id(i), { v: "x", m: null, until: Infinity });
puts = dels = lists = 0;
await cron(sweepTime(1) + 3600e3);
ok(puts === 0 && dels === 0, "only at one hour of the day");
const l0 = lists;
await cron(sweepTime(1));
assert.deepEqual([1, 2, 3, 4, 5, 6, 7, 8, 9, 10].filter(i => live("lic:" + id(i))), [2, 3, 5, 6, 7, 10], "only what is over is gone"); n++;
ok(!live("lic:" + kid("k.e")) && !live("email:b@example.com"), "the e-mail index goes with its key");
ok(live("email:a@example.com"), "an index that points to another key stays");
ok(!live("revoked:" + id(8)) && live("revoked:" + id(7)), "the mark of a key that ran out goes, of one without an end it stays");
ok(puts === 1 && kv.get("lic:" + id(7)).m.revokedAt, "one record written: the blocked one whose day was unknown starts now");
ok(lists - l0 <= 2, "one list call per 1,000 keys");
puts = 0;
await cron(sweepTime(2));
ok(puts === 0, "no record is rewritten again");
// a lot at once: a day's share only
for (let i = 100; i < 300; i++) old(id(i), past(400));
dels = 0;
await cron(sweepTime(3));
ok(dels <= SWEEP.deletes && [...kv.keys()].filter(k => k.startsWith("lic:0000000000000")).length >= 140, "at most " + SWEEP.deletes + " a day");
for (let d = 4; d < 8; d++) await cron(sweepTime(d));
ok(![...Array(200).keys()].some(i => live("lic:" + id(100 + i))), "the rest on the following days");
// the blocked old key without an end: 5 years from the day it was marked
ok(live("lic:" + id(7)), "still there");
clock += (YEARS5 + 2) * DAY;
ok(!live("lic:" + id(7)) && live("revoked:" + id(7)), "its record is over, its block mark never");
ok((await call("/check?id=" + id(7))).revoked === true, "and the app is still told");
ok(live("lic:" + id(5)), "a key without an end that works is never touched");
globalThis.Date = RealDate;
console.log(`key retention tests passed (${n} checks)`);
