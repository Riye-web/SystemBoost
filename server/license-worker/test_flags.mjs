// Remote feature switches (src/flags.js): upload through the admin API, hand-out with ETag, refusals.
//   node test_flags.mjs
// Fake KV, made-up keys (one made here, one wrong one), tools/flags/sign_flags.mjs run on a temporary file;
// global fetch refuses everything: nothing leaves this machine.
import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { generateKeyPairSync, sign } from "node:crypto";
import { mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import worker from "./src/index.js";
import { checkEnvelope } from "./src/flags.js";
import { fakeStats } from "./fake_stats.mjs";

globalThis.fetch = async url => assert.fail("no network in this test: " + url);
const kv = new Map();
let puts = 0;
const st = fakeStats();
const pair = () => generateKeyPairSync("ec", { namedCurve: "P-256" });
const good = pair(), wrong = pair();
const spki = k => k.publicKey.export({ type: "spki", format: "der" }).toString("base64");
const TOKEN = "T".repeat(32);
const env = {
  LICENSES: {
    get: async k => kv.get(k) ?? null,
    getWithMetadata: async k => ({ value: kv.get(k) ?? null, metadata: null }),
    put: async (k, v) => { puts++; kv.set(k, v); },
    delete: async k => { kv.delete(k); },
    list: async ({ prefix, limit = 1000 }) => ({ keys: [...kv.keys()].filter(k => k.startsWith(prefix)).sort().slice(0, limit).map(name => ({ name })), list_complete: true }),
  },
  ADMIN_TOKEN: TOKEN,
  STATS: st.binding,
  FLAGS_PUBLIC_KEY: "",
};

const envelope = (set, key = good.privateKey, format = "sb-flags-signed-1") => {
  const payload = Buffer.from(JSON.stringify(set), "utf8");
  return JSON.stringify({ format, alg: "ES256", keyId: "t", payload: payload.toString("base64"),
                          sig: sign("sha256", payload, { key, dsaEncoding: "ieee-p1363" }).toString("base64url") });
};
const until = days => new Date(Date.now() + days * 864e5).toISOString().replace(/\.\d+Z$/, "Z");
const set = (revision, rules = [{ id: "a", feature: "framegen", from: "0.9.1", to: "0.9.1", message: "꺼짐" }]) =>
  ({ kind: "sb-feature-flags", revision, issued: "2026-12-10T00:00:00Z", expires: until(180), minAppVersion: "0.9.0", rules });

let ipN = 0;
const call = (path, init = {}) => worker.fetch(new Request("https://lic.example" + path, { ...init, headers: { "CF-Connecting-IP": "10.7.0." + (++ipN & 255), ...(init.headers || {}) } }), env);
const adm = async (path, body, token = TOKEN) => {
  const r = await call("/admin/api" + path, { method: body ? "POST" : "GET", headers: { Authorization: "Bearer " + token, "Content-Type": "application/json" }, body: body ? JSON.stringify(body) : undefined });
  return { http: r.status, ...(await r.json()) };
};
let n = 0;
const ok = name => { n++; console.log("ok    " + name); };

// nothing uploaded yet
assert.equal((await call("/flags/latest")).status, 404); ok("GET /flags/latest without a file: 404");
let r = await adm("/flags");
assert.equal(r.set, false); assert.equal(r.keyConfigured, false); ok("admin GET shows nothing live and no key");

// without the public key on the server nothing is accepted
r = await adm("/flags", { envelope: envelope(set(1)) });
assert.equal(r.http, 400); assert.match(r.error, /FLAGS_PUBLIC_KEY/); ok("upload refused while FLAGS_PUBLIC_KEY is empty");

env.FLAGS_PUBLIC_KEY = spki(good);
r = await adm("/flags", { envelope: envelope(set(1)) }, "W".repeat(32));
assert.equal(r.http, 401); assert.equal(kv.has("flags:latest"), false); ok("wrong admin token: 401, nothing stored");
r = await adm("/flags", { envelope: envelope(set(1), wrong.privateKey) });
assert.equal(r.http, 400); assert.match(r.error, /서명/); ok("signed with another key: refused");
r = await adm("/flags", { envelope: envelope(set(1), good.privateKey, "sb-compat-signed-1") });
assert.equal(r.http, 400); ok("an envelope of another format: refused");
r = await adm("/flags", { envelope: envelope({ ...set(1), kind: "sb-compat" }) });
assert.equal(r.http, 400); assert.match(r.error, /kind/); ok("signed bytes of another kind: refused");
r = await adm("/flags", { envelope: envelope({ ...set(1), rules: [{ feature: "framegen", from: "zero" }] }) });
assert.equal(r.http, 400); ok("unreadable version in a rule: refused");
const tampered = JSON.parse(envelope(set(1)));
tampered.payload = Buffer.from(JSON.stringify(set(9))).toString("base64");
r = await adm("/flags", { envelope: JSON.stringify(tampered) });
assert.equal(r.http, 400); ok("payload changed after signing: refused");

// a good file
const e1 = envelope(set(1));
r = await adm("/flags", { envelope: e1 });
assert.equal(r.http, 200); assert.equal(r.revision, 1); assert.deepEqual(r.unknown, []); ok("revision 1 accepted");
let res = await call("/flags/latest");
assert.equal(res.status, 200); assert.equal(await res.text(), e1);
const etag = res.headers.get("etag");
assert.match(etag, /^"r1-[0-9a-f]{16}"$/); assert.match(res.headers.get("cache-control"), /max-age=300/); ok("GET hands out the envelope byte for byte with an ETag");
res = await call("/flags/latest", { headers: { "If-None-Match": etag } });
assert.equal(res.status, 304); assert.equal(await res.text(), ""); ok("same ETag: 304, no body");
res = await call("/flags/latest", { headers: { "If-None-Match": '"r0-x"' } });
assert.equal(res.status, 200); ok("other ETag: 200");
r = await adm("/flags");
assert.equal(r.set, true); assert.equal(r.revision, 1); assert.equal(r.rules[0].feature, "framegen"); ok("admin GET shows the live rules");

// a file says until when it counts
for (const [what, e] of [["no end", undefined], ["over", until(-1)], ["not a time", "soon"], ["more than 400 days", until(500)]]) {
  r = await adm("/flags", { envelope: envelope({ ...set(2), expires: e }) });
  assert.equal(r.http, 400, what); assert.equal(JSON.parse(kv.get("flags:latest")).revision, 1, what);
}
ok("expires missing, over, unreadable or too far: refused, the live file stays");

// the dashboard looks at a file before it is stored
const p0 = puts;
r = await adm("/flags/check", { envelope: envelope(set(2, [{ feature: "app", from: "0.9.1", to: "0.9.1", rollbackTo: "0.9.0" }])) });
assert.deepEqual([r.http, r.ok, r.revision, r.rules.length, r.lifted.map(x => x.feature)], [200, true, 2, 1, ["framegen"]]);
r = await adm("/flags/check", { envelope: envelope(set(1)) });
assert.deepEqual([r.ok, /1판/.test(r.error)], [false, true]);
assert.equal((await adm("/flags/check", { envelope: envelope(set(2), wrong.privateKey) })).ok, false);
assert.equal((await adm("/flags/check", { envelope: envelope(set(2)) }, "W".repeat(32))).http, 401);
assert.deepEqual([puts, JSON.parse(kv.get("flags:latest")).revision], [p0, 1]);
ok("check: says what it would switch and lift, stores nothing, needs the password");
assert.ok(Date.parse((await adm("/flags")).expires) > Date.now());

// revisions only go up
r = await adm("/flags", { envelope: envelope(set(1)) });
assert.equal(r.http, 409); ok("same revision again: 409");
r = await adm("/flags", { envelope: envelope(set(2, [])) });
assert.equal(r.http, 200); ok("revision 2 without rules (lifts the switch) accepted");
r = await adm("/flags", { envelope: envelope(set(1)) });
assert.equal(r.http, 409); assert.equal(JSON.parse(kv.get("flags:latest")).revision, 2); ok("older revision after a newer one: 409, live file unchanged");
r = await adm("/flags", { envelope: envelope(set(3, [{ feature: "raytracing" }])) });
assert.equal(r.http, 200); assert.deepEqual(r.unknown, ["raytracing"]); ok("a feature the app does not know is accepted and reported");
r = await adm("/flags/check", { envelope: envelope(set(4, [{ feature: "protected.consent", message: "보호 게임 동의를 잠시 껐어요" }])) });
assert.deepEqual([r.http, r.ok, r.unknown], [200, true, []]); ok("protected.consent (app 0.9.2+: the user's consent for a protected game) is a known feature");

// the signing tool's output passes the server check (and so the app's: same bytes, same algorithm)
const TOOL = fileURLToPath(new URL("../../tools/flags/sign_flags.mjs", import.meta.url));
const dir = mkdtempSync(join(tmpdir(), "sbflags-"));
try {
  const keyFile = join(dir, "k.pem"), inFile = join(dir, "f.json"), outFile = join(dir, "f.signed.json");
  writeFileSync(keyFile, good.privateKey.export({ type: "pkcs8", format: "pem" }));
  writeFileSync(inFile, "﻿" + JSON.stringify(set(4, [{ id: "x", feature: "app", from: "0.9.1", to: "0.9.1", rollbackTo: "0.9.0", message: "되돌려 주세요" }])));
  execFileSync(process.execPath, [TOOL, inFile, "--key", keyFile, "--out", outFile], { stdio: "pipe" });
  const signed = (await import("node:fs")).readFileSync(outFile, "utf8");
  const c = await checkEnvelope(signed, spki(good));
  assert.equal(c.ok, true, c.error); assert.equal(c.set.revision, 4);
  ok("tools/flags/sign_flags.mjs output verifies");
  writeFileSync(inFile, JSON.stringify(set(5, [{ feature: "framegen", rollbackTo: "0.9.0" }])));
  assert.throws(() => execFileSync(process.execPath, [TOOL, inFile, "--key", keyFile, "--out", outFile], { stdio: "pipe" }));
  ok("sign_flags.mjs refuses rollbackTo on a single feature");
} finally { rmSync(dir, { recursive: true, force: true }); }

// the dashboard's screen: a file is checked first, uploaded once and only behind the question
{
  const html = (await import("node:fs")).readFileSync(new URL("./admin/admin.html", import.meta.url), "utf8");
  assert.ok(/data-tab="flags"/.test(html) && /const TABS = .*"flags"/.test(html) && /<button class="p" id="fsUpload" disabled>/.test(html));
  const at = html.indexOf('await api("/flags", {');
  assert.ok(at > 0 && html.indexOf('await api("/flags", {', at + 1) < 0 && html.slice(at - 600, at).includes("await ask("));
  assert.ok(html.includes('$("fsUpload").disabled = !r.ok') && html.includes('await api("/flags/check"'));
  ok("dashboard: check, then upload behind a question");
}

console.log(`${n} passed, 0 failed`);
