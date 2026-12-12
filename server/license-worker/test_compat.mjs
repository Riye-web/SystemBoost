// Local test of the game compatibility list routes: fake KV, a throwaway key made here (never saved outside a temp
// folder that is deleted at the end), the real signing tool and the worker's real routes.
//   node test_compat.mjs
import assert from "node:assert/strict";
import { generateKeyPairSync } from "node:crypto";
import { execFileSync } from "node:child_process";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import worker from "./src/index.js";
import { validate } from "./src/compat_schema.js";

globalThis.fetch = async url => { throw new Error("no network in this test: " + url); };

const here = fileURLToPath(new URL(".", import.meta.url));
const signTool = join(here, "..", "..", "tools", "compat", "sign_compat.mjs");
const shipped = readFileSync(join(here, "..", "..", "app", "SystemBoost.App", "Assets", "game-compat.json"), "utf8");
const tmp = mkdtempSync(join(tmpdir(), "sb-compat-"));
const keyOf = () => generateKeyPairSync("ec", { namedCurve: "P-256" });
const { privateKey, publicKey } = keyOf();
const other = keyOf();
const keyFile = join(tmp, "test-private.pem"), otherFile = join(tmp, "other-private.pem");
writeFileSync(keyFile, privateKey.export({ type: "pkcs8", format: "pem" }));
writeFileSync(otherFile, other.privateKey.export({ type: "pkcs8", format: "pem" }));
const spki = publicKey.export({ type: "spki", format: "der" }).toString("base64");

let reads = 0;
const kv = new Map();
const env = {
  LICENSES: {
    get: async k => { reads++; return kv.get(k) ?? null; },
    getWithMetadata: async k => ({ value: kv.get(k) ?? null, metadata: null }),
    put: async (k, v) => { kv.set(k, v); },
    delete: async k => { kv.delete(k); },
    list: async ({ prefix, limit = 1000 }) => ({ keys: [...kv.keys()].filter(k => k.startsWith(prefix)).sort().slice(0, limit).map(name => ({ name })), list_complete: true }),
  },
  ADMIN_TOKEN: "T".repeat(32),
  COMPAT_PUBLIC_KEY: spki,
};
const call = (path, init) => worker.fetch(new Request("https://lic.example" + path, init), env);
const adm = async (path, body) => {
  const r = await call("/admin/api" + path, { method: body ? "POST" : "GET", headers: { Authorization: "Bearer " + env.ADMIN_TOKEN, "Content-Type": "application/json" }, body: body ? JSON.stringify(body) : undefined });
  return { http: r.status, ...(await r.json()) };
};
let n = 0;
const sign = (list, extra = [], key = keyFile) => {
  const inF = join(tmp, `list${++n}.json`), outF = join(tmp, `signed${n}.json`);
  writeFileSync(inF, typeof list === "string" ? list : JSON.stringify(list, null, 2));
  execFileSync(process.execPath, [signTool, "--in", inF, "--out", outF, "--key", key, ...extra], { stdio: "pipe" });
  return { envelope: readFileSync(outF, "utf8"), list: JSON.parse(readFileSync(inF, "utf8")) };
};
const base = JSON.parse(shipped);
const rev = r => ({ ...base, revision: r });
let passed = 0;
const t = async (name, f) => { await f(); passed++; console.log("ok    " + name); };

try {
  await t("the shipped list passes the Worker's rules too", () => assert.deepEqual(validate(base), []));

  await t("latest: 404 before any upload", async () => {
    const r = await call("/compat/latest");
    assert.equal(r.status, 404);
  });

  await t("admin compat routes need the password", async () => {
    let ip = 0;
    for (const [m, p] of [["GET", "/compat"], ["POST", "/compat/check"], ["POST", "/compat/upload"]])
      assert.equal((await call("/admin/api" + p, { method: m, body: m === "POST" ? "{}" : undefined, headers: { "CF-Connecting-IP": "10.55.0." + ++ip } })).status, 401, p);
    for (const k of [...kv.keys()]) if (k.startsWith("fail:")) kv.delete(k);
  });

  await t("empty state", async () => {
    const s = await adm("/compat");
    assert.equal(s.current, null);
    assert.equal(s.publicKey, true);
    assert.deepEqual(s.history, []);
  });

  const first = sign(rev(5));
  await t("check: a good envelope is verified, summarised, and nothing is stored", async () => {
    const c = await adm("/compat/check", { envelope: first.envelope });
    assert.equal(c.ok, true, JSON.stringify(c.problems));
    assert.equal(c.summary.revision, 5);
    assert.equal(c.summary.games, base.games.length);
    assert.deepEqual(c.summary.allowed, [], "the shipped list allows nothing");
    assert.ok(!kv.has("compat:current"));
  });

  await t("refused: another key, a tampered payload, no envelope, no key on the server", async () => {
    const wrong = sign(rev(5), [], otherFile);
    let r = await adm("/compat/upload", { envelope: wrong.envelope });
    assert.equal(r.http, 400); assert.match(r.error, /서명/);
    const e = JSON.parse(first.envelope);
    const tampered = JSON.parse(Buffer.from(e.payload, "base64").toString());
    tampered.games[0].protected = false; tampered.games[0].antiCheat = [];
    r = await adm("/compat/upload", { envelope: JSON.stringify({ ...e, payload: Buffer.from(JSON.stringify(tampered)).toString("base64") }) });
    assert.equal(r.http, 400); assert.match(r.error, /서명/);
    r = await adm("/compat/upload", { envelope: "" });
    assert.equal(r.http, 400);
    r = await adm("/compat/upload", { envelope: "{nope" });
    assert.equal(r.http, 400);
    const key = env.COMPAT_PUBLIC_KEY; env.COMPAT_PUBLIC_KEY = "";
    r = await adm("/compat/upload", { envelope: first.envelope });
    env.COMPAT_PUBLIC_KEY = key;
    assert.equal(r.http, 400); assert.match(r.error, /COMPAT_PUBLIC_KEY/);
    assert.ok(!kv.has("compat:current"));
  });

  await t("refused: a signed list that breaks the rules (allowed without an official source)", async () => {
    const bad = JSON.parse(JSON.stringify(rev(5)));
    bad.games[0].features = { frameGeneration: "allowed" };
    bad.games[0].sources = [];
    // the signing tool refuses it too
    assert.throws(() => sign(bad));
    // signed by hand anyway: the Worker refuses it
    const { sign: s } = await import("node:crypto");
    const payload = Buffer.from(JSON.stringify(bad));
    const sig = s("sha256", payload, { key: privateKey, dsaEncoding: "ieee-p1363" }).toString("base64url");
    const r = await adm("/compat/upload", { envelope: JSON.stringify({ format: "sb-compat-signed-1", alg: "ES256", keyId: "t", payload: payload.toString("base64"), sig }) });
    assert.equal(r.http, 400);
    assert.ok(r.problems.some(p => /official source/.test(p)), JSON.stringify(r.problems));
  });

  let etag1;
  await t("upload: stored, history and audit written, latest serves it with an ETag and cache headers", async () => {
    const r = await adm("/compat/upload", { envelope: first.envelope, note: "first" });
    assert.equal(r.ok, true, JSON.stringify(r));
    etag1 = r.etag;
    assert.match(etag1, /^"r5-[0-9a-f]{12}"$/);
    assert.equal(r.history.length, 1);
    const l = await call("/compat/latest");
    assert.equal(l.status, 200);
    assert.equal(l.headers.get("etag"), etag1);
    assert.match(l.headers.get("cache-control"), /max-age=\d+/);
    assert.equal(await l.text(), first.envelope, "the envelope is served byte for byte");
    assert.ok((await adm("/log")).log.some(x => x.action === "호환성 목록 업로드"));
  });

  await t("latest: If-None-Match -> 304 (also weak and in a list), another ETag -> 200", async () => {
    for (const inm of [etag1, "W/" + etag1, `"x", ${etag1}`]) {
      const r = await call("/compat/latest", { headers: { "If-None-Match": inm } });
      assert.equal(r.status, 304, inm);
      assert.equal(await r.text(), "");
    }
    assert.equal((await call("/compat/latest", { headers: { "If-None-Match": '"r4-000000000000"' } })).status, 200);
  });

  await t("refused: the same revision and an older one (no rollback)", async () => {
    for (const r of [5, 4]) {
      const res = await adm("/compat/upload", { envelope: sign(rev(r)).envelope });
      assert.equal(res.http, 400); assert.match(res.error, /커야 해요/);
    }
    assert.equal(JSON.parse(kv.get("compat:current")).revision, 5);
  });

  await t("emergency block: signed with --emergency, checked shows what changes, upload replaces the list", async () => {
    const em = sign(rev(5), ["--emergency", "*|frameGeneration|엔진 점검 중"]);
    assert.equal(em.list.revision, 6, "the tool bumps the revision");
    const c = await adm("/compat/check", { envelope: em.envelope });
    assert.equal(c.ok, true, JSON.stringify(c.problems));
    assert.equal(c.summary.diff.emergencyAdded.length, 1);
    assert.equal(c.summary.diff.emergencyAdded[0].feature, "frameGeneration");
    const u = await adm("/compat/upload", { envelope: em.envelope });
    assert.equal(u.ok, true);
    const l = await call("/compat/latest", { headers: { "If-None-Match": etag1 } });
    assert.equal(l.status, 200, "the old ETag no longer matches");
    assert.notEqual(l.headers.get("etag"), etag1);
    const s = await adm("/compat");
    assert.equal(s.current.revision, 6);
    assert.equal(s.current.emergency.length, 1);
    assert.deepEqual(s.history.map(h => h.revision), [6, 5]);
    // lifting it is a new revision too
    const lifted = sign(em.list, ["--lift", em.list.emergency[0].id]);
    assert.equal(lifted.list.revision, 7);
    assert.equal((await adm("/compat/check", { envelope: lifted.envelope })).summary.diff.emergencyRemoved.length, 1);
  });

  await t("review: a new official allowance is listed separately", async () => {
    const cur = JSON.parse(JSON.stringify(rev(10)));
    cur.games[0].features = { frameGeneration: { status: "allowed", note: "test" } };
    cur.games[0].sources = [{ url: "https://example.com/statement", checked: cur.updated, official: true, note: "test" }];
    const c = await adm("/compat/check", { envelope: sign(cur).envelope });
    assert.equal(c.ok, true, JSON.stringify(c.problems));
    assert.deepEqual(c.summary.diff.allowedAdded, [{ game: cur.games[0].id, feature: "frameGeneration" }]);
  });

  await t("the edge copy: with the Cache API a repeat request reads no KV", async () => {
    const store = new Map();
    globalThis.caches = { default: {
      match: async u => store.has(u) ? new Response(store.get(u).body, { headers: store.get(u).headers }) : undefined,
      put: async (u, r) => { store.set(u, { body: await r.text(), headers: Object.fromEntries(r.headers) }); },
      delete: async u => store.delete(u),
    } };
    try {
      await call("/compat/latest");
      const before = reads;
      for (let i = 0; i < 5; i++) assert.equal((await call("/compat/latest")).status, 200);
      assert.equal(reads, before, "served from the edge copy");
      // an upload drops the copy
      const next = sign(rev(20));
      assert.equal((await adm("/compat/upload", { envelope: next.envelope })).ok, true);
      assert.equal(store.size, 0);
      const l = await call("/compat/latest");
      assert.match(l.headers.get("etag"), /^"r20-/);
    } finally { delete globalThis.caches; }
  });

  await t("history keeps 50", async () => {
    let r = 20;
    const fake = JSON.parse(kv.get("compat:history"));
    kv.set("compat:history", JSON.stringify(Array.from({ length: 60 }, (_, i) => ({ ...fake[0], revision: 100 - i }))));
    const res = await adm("/compat/upload", { envelope: sign(rev(++r)).envelope });
    assert.equal(res.history.length, 50);
  });

  await t("site page: built from the same list, never shows an unsupported game as supported", () => {
    const out = join(tmp, "compat.html");
    execFileSync(process.execPath, [join(here, "..", "..", "tools", "compat", "build_site_page.mjs"), "--today", "2026-12-10", "--out", out], { stdio: "pipe" });
    const html = readFileSync(out, "utf8");
    for (const g of base.games) assert.ok(html.includes(g.name.replace(/&/g, "&amp;")), g.name);
    assert.ok(!/class="ok"[^>]*>공식 허용/.test(html), "no official allowance in the shipped list");
    const blocked = (html.match(/class="no"/g) || []).length, open = (html.match(/class="ok"/g) || []).length;
    assert.equal(blocked, base.games.length * 7, "seven game-touching features blocked in every listed game");
    assert.equal(open, base.games.length * 5);
    assert.ok(!/<script/i.test(html), "no scripts");
    assert.match(html, /프레임 생성을 쓸 수 있는 게임은 0개/);
  });

  console.log(`${passed} passed`);
} finally {
  rmSync(tmp, { recursive: true, force: true });
}
