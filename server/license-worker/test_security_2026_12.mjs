// Security review 2026-12: the /thanks page headers, nosniff on JSON, and the dashboard's optional 2-step login
// (ADMIN_TOTP_SECRET). Fake KV, the Stats object on node:sqlite, a throwaway signing key, no network.
//   node test_security_2026_12.mjs
import assert from "node:assert/strict";
import { createHmac, generateKeyPairSync } from "node:crypto";
import worker from "./src/index.js";
import { fakeStats } from "./fake_stats.mjs";
import { ADMIN_HTML } from "./src/admin_page.js";

const kv = new Map(), md = new Map();
const LICENSES = {
  get: async k => kv.get(k) ?? null,
  getWithMetadata: async k => ({ value: kv.get(k) ?? null, metadata: md.get(k) ?? null }),
  put: async (k, v, o) => { kv.set(k, String(v)); md.set(k, o?.metadata ?? null); },
  delete: async k => { kv.delete(k); md.delete(k); },
  list: async ({ prefix = "" }) => ({ keys: [...kv.keys()].filter(k => k.startsWith(prefix)).sort().map(name => ({ name, metadata: md.get(name) })), list_complete: true }),
};
const st = fakeStats();
const base = {
  LICENSES, STATS: st.binding, ADMIN_TOKEN: "T".repeat(32), PUBLIC_URL: "https://lic.example", SALES_MODE: "off",
  LICENSE_PRIVATE_KEY: generateKeyPairSync("ec", { namedCurve: "P-256" }).privateKey.export({ type: "pkcs8", format: "pem" }),
};
globalThis.fetch = async url => { throw new TypeError("no network in tests: " + url); };
let checks = 0;
const ok = (v, m) => { assert.ok(v, m); checks++; };
const eq = (a, b, m) => { assert.equal(a, b, m); checks++; };

const call = (env, path, init = {}) => worker.fetch(new Request("https://lic.example" + path, init), env, { waitUntil() {} });
let ipNo = 0;
const adm = async (env, path, body, { token = env.ADMIN_TOKEN, session = "", ip = "198.51.100." + (++ipNo % 250) } = {}) => {
  const r = await call(env, "/admin/api" + path, { method: body ? "POST" : "GET", body: body ? JSON.stringify(body) : undefined,
    headers: { Authorization: "Bearer " + token, "Content-Type": "application/json", "CF-Connecting-IP": ip, ...(session ? { "X-Admin-Session": session } : {}) } });
  let b = {}; try { b = await r.json(); } catch {}
  return { http: r.status, ...b };
};

// ---- RFC 6238 codes for the test secret (node:crypto, independent of src/totp.js)
const B32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
const SECRET = "JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP";
function b32bytes(s) { let bits = 0, v = 0; const out = []; for (const c of s) { v = (v << 5) | B32.indexOf(c); bits += 5; if (bits >= 8) { out.push((v >>> (bits - 8)) & 255); bits -= 8; } } return Buffer.from(out); }
function code(step) {
  const msg = Buffer.alloc(8); msg.writeBigUInt64BE(BigInt(step));
  const mac = createHmac("sha1", b32bytes(SECRET)).update(msg).digest(), o = mac[19] & 15;
  return String((((mac[o] & 0x7f) << 24) | (mac[o + 1] << 16) | (mac[o + 2] << 8) | mac[o + 3]) % 1e6).padStart(6, "0");
}
const stepNow = () => Math.floor(Date.now() / 30000);

// ------------------------------------------------------------ 1. /thanks: no script, CSP, no framing, no referrer
{
  const r = await call(base, "/thanks?session=SB-AAAA-AAAA");
  const page = await r.text();
  ok(page.includes("확인하는 중"), "waiting page");
  ok(!/<script/i.test(page), "no script on the page");
  ok(page.includes('http-equiv="refresh"'), "the wait reloads without script");
  ok(/default-src 'none'/.test(r.headers.get("content-security-policy") || ""), "CSP default-src none");
  ok(/frame-ancestors 'none'/.test(r.headers.get("content-security-policy") || ""), "CSP frame-ancestors none");
  eq(r.headers.get("x-frame-options"), "DENY");
  eq(r.headers.get("referrer-policy"), "no-referrer");
  eq(r.headers.get("x-content-type-options"), "nosniff");
  eq(r.headers.get("cache-control"), "no-store");
  // a key that is ready: no refresh
  kv.set("session:SB-BBBB-BBBB", "aaaa.bbbb"); md.set("session:SB-BBBB-BBBB", { at: new Date().toISOString() });
  const done = await (await call(base, "/thanks?session=SB-BBBB-BBBB")).text();
  ok(done.includes("결제가 완료"), "paid page");
  ok(!done.includes('http-equiv="refresh"'), "no reload once the key is there");
  // markup in the address is never echoed
  const x = await (await call(base, "/thanks?session=" + encodeURIComponent('"><img src=x onerror=alert(1)>'))).text();
  ok(!x.includes("<img src=x"), "session text is not echoed");
}

// ------------------------------------------------------------ 2. JSON answers carry nosniff
{
  const r = await call(base, "/status");
  eq(r.headers.get("x-content-type-options"), "nosniff");
  eq(r.headers.get("access-control-allow-origin"), "*", "public JSON keeps CORS as before");
  const a = await call(base, "/admin/api/summary", { headers: { Authorization: "Bearer " + base.ADMIN_TOKEN, "CF-Connecting-IP": "192.0.2.10" } });
  eq(a.headers.get("access-control-allow-origin"), null, "the admin API stays same-origin");
  eq(a.headers.get("x-content-type-options"), "nosniff");
}

// ------------------------------------------------------------ 3. 2-step off (no ADMIN_TOTP_SECRET): as before
{
  const s = await adm(base, "/summary");
  eq(s.http, 200, "password alone opens the dashboard");
  eq(s.admin?.mfa, false, "summary says 2-step is off");
  eq(s.admin?.shortToken, false, "a 32-character password is not short");
  const l = await adm(base, "/login", { otp: "123456" });
  eq(l.http, 200); eq(l.session, "", "no session without 2-step");
  eq((await adm(base, "/summary", null, { token: "wrong-token-xx" })).http, 401, "wrong password still 401");
  const short = { ...base, ADMIN_TOKEN: "abcdefgh" };
  eq((await adm(short, "/summary")).admin?.shortToken, true, "an 8-character password is reported short");
}

// ------------------------------------------------------------ 4. 2-step on
{
  const env = { ...base, ADMIN_TOTP_SECRET: SECRET.toLowerCase().replace(/(.{4})/g, "$1 ") };   // spaces and lower case as apps show it
  const ip = "203.0.113.77";
  let r = await adm(env, "/summary", null, { ip });
  eq(r.http, 401); eq(r.error, "otp", "password alone is not enough");
  r = await adm(env, "/summary", null, { token: "nope-nope", ip });
  eq(r.error, "unauthorized", "a wrong password does not learn that 2-step is on");
  r = await adm(env, "/login", { otp: "000000" === code(stepNow()) ? "111111" : "000000" }, { ip });
  eq(r.http, 401); eq(r.error, "otp", "wrong code");
  r = await adm(env, "/login", { otp: code(stepNow()) }, { token: "wrong-token-xx", ip });
  eq(r.http, 401); eq(r.error, "unauthorized", "a right code with a wrong password gives nothing");
  r = await adm(env, "/login", { otp: code(stepNow()) }, { ip });
  eq(r.http, 200); ok(/^v1\.\d{13}\.[0-9a-f]{64}$/.test(r.session), "session issued");
  const exp = Date.parse(r.expires);
  ok(exp > Date.now() + 11.9 * 3600e3 && exp <= Date.now() + 12 * 3600e3, "12 hours");
  const session = r.session;
  r = await adm(env, "/summary", null, { session, ip });
  eq(r.http, 200); eq(r.admin?.mfa, true, "summary says 2-step is on");
  r = await adm(env, "/login", { otp: code(stepNow()) }, { ip });
  eq(r.error, "otp", "the same code is not taken twice");
  // forged, altered or overlong sessions
  const [v, e, mac] = session.split(".");
  for (const bad of [v + "." + (Number(e) + 1000) + "." + mac, v + "." + e + "." + "0".repeat(64), v + "." + String(Date.now() + 365 * 864e5) + "." + mac,
                     "v1." + (Date.now() - 1000) + "." + mac, session + "x", ""]) {
    r = await adm(env, "/summary", null, { session: bad, ip });
    eq(r.error, "otp", "refused: " + bad.slice(0, 30));
  }
  // the session needs the password too
  eq((await adm(env, "/summary", null, { session, token: "other-token-x", ip })).error, "unauthorized");
  // a new password or a new secret ends the session
  eq((await adm({ ...env, ADMIN_TOKEN: "U".repeat(32) }, "/summary", null, { session, ip })).error, "otp", "new password: session over");
  eq((await adm({ ...env, ADMIN_TOTP_SECRET: "KRSXG5CTMVRXEZLUKRSXG5CTMVRXEZLU" }, "/summary", null, { session, ip })).error, "otp", "new secret: session over");
  // a secret that is not base32 closes the dashboard
  r = await adm({ ...base, ADMIN_TOTP_SECRET: "not base32 !!!!!!!!" }, "/summary");
  eq(r.http, 503, "bad secret: closed, not open");
  r = await adm({ ...base, ADMIN_TOTP_SECRET: "ABCD" }, "/summary");
  eq(r.http, 503, "too short a secret: closed");
}

// ------------------------------------------------------------ 5. wrong codes count toward the lockout
{
  const env = { ...base, ADMIN_TOTP_SECRET: SECRET };
  const ip = "203.0.113.200";
  const wrong = code(stepNow()) === "999999" ? "888888" : "999999";
  const seen = [];
  for (let i = 0; i < 7; i++) seen.push((await adm(env, "/login", { otp: wrong }, { ip })).http);
  ok(seen.includes(429), "wrong codes lock the address like wrong passwords: " + seen.join(","));
  const r = await adm(env, "/login", { otp: code(stepNow() + 1) }, { ip });
  eq(r.http, 429, "locked: a right code is refused too");
}

// ------------------------------------------------------------ 6. the page knows the 2-step flow
ok(ADMIN_HTML.includes('id="otp"') && ADMIN_HTML.includes("X-Admin-Session"), "dashboard sends the session");
ok(ADMIN_HTML.includes('e.error === "otp"'), "dashboard asks for the code on 401 otp");

console.log(`security 2026-12 tests passed (${checks} checks)`);
