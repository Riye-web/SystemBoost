// The backup tool (tools/backup): a server with orders, payments, keys, a subscription and tickets in a fake KV is saved
// through a stand-in for Wrangler, put into an empty fake KV, and the Worker goes on with it. Also: what the screen shows,
// where the file may go, and a file that is not whole. Nothing is read from a real server.
//   node test_backup.mjs
import assert from "node:assert/strict";
import { generateKeyPairSync } from "node:crypto";
import { existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import worker from "./src/index.js";
import { fakeStats } from "./fake_stats.mjs";
import { SELLER_SET } from "./fake_seller.mjs";
import { main } from "../../tools/backup/export_kv.mjs";
import { LEFT_OUT, readBackup, restoreInto } from "../../tools/backup/backup_format.mjs";

globalThis.fetch = async url => assert.fail("no network in this test: " + url);
let n = 0;
const ok = (c, what) => { assert.ok(c, what); n++; }, eq = (a, b, what) => { assert.deepEqual(a, b, what); n++; };
const PEM = generateKeyPairSync("ec", { namedCurve: "P-256" }).privateKey.export({ type: "pkcs8", format: "pem" });
function server() {
  const kv = new Map();   // name -> {v, m, exp (seconds)}
  const live = k => { const x = kv.get(k); return x && !(x.exp * 1000 < Date.now()) ? x : undefined; };
  const env = {
    LICENSES: {
      get: async k => live(k)?.v ?? null, getWithMetadata: async k => ({ value: live(k)?.v ?? null, metadata: live(k)?.m ?? null }),
      put: async (k, v, o = {}) => { kv.set(k, { v, m: o.metadata ?? null, exp: o.expiration ?? (o.expirationTtl ? Math.floor(Date.now() / 1000) + o.expirationTtl : Infinity) }); },
      delete: async k => { kv.delete(k); },
      list: async ({ prefix }) => ({ keys: [...kv.keys()].filter(k => k.startsWith(prefix) && live(k)).sort().map(name => ({ name, metadata: kv.get(name).m })), list_complete: true }),
    },
    STATS: fakeStats().binding, LICENSE_PRIVATE_KEY: PEM, ADMIN_TOKEN: "made-up-admin-token-0123456789", PUBLIC_URL: "https://lic.example", SALES_MODE: "test", PAY_MOCK: "1",
  };
  let ip = 0;
  const call = async (path, b, auth) => { const r = await worker.fetch(new Request("https://lic.example" + path, { method: b ? "POST" : "GET", redirect: "manual", headers: { "Content-Type": "application/json", "CF-Connecting-IP": "10.1.0." + (++ip & 255), ...(auth ? { Authorization: "Bearer " + env.ADMIN_TOKEN } : {}) }, body: b ? JSON.stringify(b) : undefined }), env, { waitUntil() {} }); const t = await r.text(); try { return { http: r.status, ...JSON.parse(t) }; } catch { return { http: r.status }; } };
  return { kv, env, call, adm: (p, b) => call("/admin/api" + p, b, true) };
}
const a = server();
a.kv.set("config:support", { v: SELLER_SET, m: null, exp: Infinity });
await a.adm("/pay-links", { yearly: "https://pay.example/y" });
const code = (await a.call("/order?plan=yearly&method=manual", {})).code;
await a.call("/order/paid", { code, payer: "홍길동", msg: "메모" });
const paid = await a.adm("/orders/approve", { code, email: "buyer@example.com" });
const c = await a.call("/pay/checkout", { plan: "monthly", kind: "sub" }), u = new URL((await a.call("/pay/mock/act", { code: c.code, outcome: "pay" })).url);
await a.call(u.pathname + u.search);
const subKey = (await a.call("/claim", { session: c.code })).key, sub = JSON.parse(Buffer.from(subKey.split(".")[0], "base64url")).sub;
const gift = await a.adm("/issue", { plan: "days", days: 30, note: "선물 김비밀", email: "gift@example.com" });
await a.adm("/revoke", { id: gift.id, reason: "공유" });
const tk = await a.call("/support/ticket", { cat: "pay", subject: "비밀 제목", text: "아주 비밀스러운 내용", contact: "me@example.com", consent: true, lang: "ko" });
a.kv.set("config:discord_hooks", { v: "https://discord.example/api/webhooks/secret", m: null, exp: Infinity });
for (let i = 0; i < 230; i++) a.kv.set("revoked:" + i.toString(16).padStart(16, "0"), { v: "x", m: null, exp: Infinity });   // more than one batch

// Wrangler: lists with metadata and expiration, bulk get in both shapes its answers have had; anything else is refused
const asked = [];
const run = shape => async args => {
  asked.push(args.slice(0, 3).join(" "));
  if (args.slice(0, 3).join(" ") === "kv key list") return "\n" + JSON.stringify([...a.kv].filter(([k]) => k.startsWith(args[4])).map(([name, x]) => ({ name, ...(x.m ? { metadata: x.m } : {}), ...(Number.isFinite(x.exp) ? { expiration: x.exp } : {}) })));
  if (args.slice(0, 3).join(" ") === "kv bulk get") { const want = JSON.parse(readFileSync(args[3], "utf8")); assert.ok(want.length <= 100); return JSON.stringify(Object.fromEntries(want.map(k => [k, shape(a.kv.has(k) ? a.kv.get(k).v || null : null)]))); }
  assert.fail("only reading: " + args.join(" "));
};
const dir = mkdtempSync(join(tmpdir(), "sb-backup-test-"));
try {
  for (const [what, shape] of [["text", v => v], ["object", v => ({ value: v })]]) {
    const screen = [], out = join(dir, what), before = JSON.stringify([...a.kv].map(([k, x]) => [k, x.v, x.m]));
    const file = await main(["--out", out], { run: run(shape), log: l => screen.push(l) });
    eq(JSON.stringify([...a.kv].map(([k, x]) => [k, x.v, x.m])), before, "the server is as it was");
    eq([...new Set(asked)].sort(), ["kv bulk get", "kv key list"], "reading commands only");
    eq(readdirSync(out), [file.slice(out.length + 1)], "one file, no half one");
    const text = screen.join("\n");
    for (const secret of ["buyer@example.com", "gift@example.com", "me@example.com", "홍길동", "김비밀", "비밀", paid.key, subKey, code, c.code, sub, tk.id]) assert.ok(!text.includes(secret), "on the screen: " + secret);
    ok(/주문: 2개/.test(text) && /키: 3개/.test(text) && /문의: 1개/.test(text) && text.includes("라이선스 키") && text.includes("보내지 마세요"), text);
    const b = readBackup(readFileSync(file, "utf8")), keys = b.entries.map(e => e.key);
    ok(!keys.some(k => LEFT_OUT.includes(k)) && !readFileSync(file, "utf8").includes("webhooks/secret"), "webhook addresses are not in it");
    ok(!keys.some(k => /^(session|bundle|count|pay:mock|pay:idem)/.test(k)), "nor what lives for minutes");

    // ---- into an empty store: the Worker goes on as before
    const z = server();
    const r = await restoreInto(z.env.LICENSES, b);
    eq([r.restored, r.over, r.kept], [b.entries.length, 0, 0], "every record is back");
    for (const e of b.entries) { const x = a.kv.get(e.key), y = z.kv.get(e.key); assert.deepEqual([y.v, y.m, y.exp], [x.v, x.m, x.exp], e.key); }
    n++;
    for (const p of ["/orders?status=all", "/keys?status=all", "/pay/payments", "/pay/subs", "/support?status=all", "/support/config"]) eq(await z.adm(p), await a.adm(p), "the dashboard shows the same: " + p);
    eq([(await z.call("/check?id=" + paid.id)).revoked, (await z.call("/check?id=" + gift.id)).revoked], [false, true], "a working key works, a blocked one stays blocked");
    eq((await z.call("/renew", { sub, key: subKey })).key, subKey, "the subscription's key is handed out");
    eq((await z.call("/pay/history", { key: subKey })).items.map(i => i.id), [c.code], "the buyer's history");
    eq((await z.call("/order?plan=yearly&method=manual", {})).http, 200, "the seller's details are back: sales go on");
    ok((await z.call("/pay/cancel", { key: subKey })).ok, "a subscription can be cancelled");
    eq((await z.adm("/orders/delete", { code })).http, 409, "a paid order is still kept");
    // ---- over a store that has newer records
    z.kv.set("revoked:" + paid.id, { v: "newer", m: null, exp: Infinity });
    const again = await restoreInto(z.env.LICENSES, { ...b, entries: [...b.entries, { key: "revoked:" + paid.id, value: "old" }] });
    eq([z.kv.get("revoked:" + paid.id).v, JSON.parse(z.kv.get("pay:s:" + sub).v).status, again.kept > 200], ["newer", "cancelled", true], "what is there is never overwritten");
    // ---- a record whose time is over stays away
    const late = await restoreInto(server().env.LICENSES, b, Date.now() + 100 * 366 * 864e5);
    ok(late.over > 0 && late.restored === b.entries.filter(e => !e.expiration).length, "records past their end are not brought back");

    // ---- a file that is not whole
    for (const bad of [readFileSync(file, "utf8").slice(0, -20), readFileSync(file, "utf8").replace("홍길동", "김길동"), "{}", "hello"]) assert.throws(() => readBackup(bad), /백업/);
    const seen = [];
    await main(["--check", file], { run: () => assert.fail("--check asks nothing"), log: l => seen.push(l) });
    ok(seen[0].includes("온전한") && !seen.join().includes("홍길동"), "--check");
  }
  // ---- where it may not go, and a server that does not answer
  mkdirSync(join(dir, "OneDrive")); mkdirSync(join(dir, "repo", ".git"), { recursive: true });
  for (const out of [join(dir, "OneDrive", "b"), join(dir, "repo", "b"), "backup", new URL("../../dist/b", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1")])
    await assert.rejects(main(["--out", out], { run: () => assert.fail("asked before the folder was checked"), log() {} }), /저장하지 않아요/, out);
  await assert.rejects(main(["--out", join(dir, "down")], { run: async () => { throw new Error("서버에서 읽지 못했어요"); }, log() {} }), /읽지 못했어요/);
  ok(!existsSync(join(dir, "down")) && !existsSync(join(dir, "OneDrive", "b")), "nothing written");
} finally { rmSync(dir, { recursive: true, force: true }); }
console.log(`backup tests passed (${n} checks)`);
