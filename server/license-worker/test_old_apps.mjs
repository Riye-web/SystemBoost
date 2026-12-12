// What 0.8.x apps (and the download site) ask this server for still answers the way 0.8.22's server did: the same
// status, the same JSON fields, CORS "*" on the public JSON routes, no-store. The expectations were taken from the
// 0.8.22 server (main 9cfe537) with this harness; headers added since (x-content-type-options, page CSP) are allowed.
// Fake KV, a throwaway signing key, no network (global fetch refuses).
//   node test_old_apps.mjs
import assert from "node:assert/strict";
import { generateKeyPairSync } from "node:crypto";
import worker from "./src/index.js";

globalThis.fetch = async url => { throw new Error("no network in this test: " + url); };
const { privateKey } = generateKeyPairSync("ec", { namedCurve: "P-256" });
const kv = new Map(), md = new Map();
kv.set("config:support", JSON.stringify({ seller: { name: "Test Seller", rep: "Test Rep", address: "Test Address 1", bizNo: "123-45-67891", mailOrderNo: "2026-Test-0000", email: "s@example.com", phone: "02-0000-0000" } }));
const env = {
  LICENSES: {
    get: async k => kv.get(k) ?? null, getWithMetadata: async k => ({ value: kv.get(k) ?? null, metadata: md.get(k) ?? null }),
    put: async (k, v, o) => { kv.set(k, v); md.set(k, o?.metadata ?? null); }, delete: async k => { kv.delete(k); md.delete(k); },
    list: async ({ prefix, limit = 1000 }) => ({ keys: [...kv.keys()].filter(k => k.startsWith(prefix)).slice(0, limit).map(name => ({ name })), list_complete: true }),
  },
  LICENSE_PRIVATE_KEY: privateKey.export({ type: "pkcs8", format: "pem" }), ADMIN_TOKEN: "made-up-token-0123456789abc",
  PUBLIC_URL: "https://lic.example", SALES_MODE: "off",
};

// [method, path, body, status, JSON fields (sorted) or "body" for a page, CORS "*"]
const CASES = [
  // 2026-12: "state" added (the sales state); 0.8.x apps read "methods" only, by name. Cached 60 s in browsers.
  ["GET", "/status", null, 200, "methods,sales,state", true, "public, max-age=60"],
  ["GET", "/check?id=0123456789abcdef", null, 200, "revoked", true],
  ["GET", "/support/info", null, 200, "categories,faq,faqDefault,notice,open,policy,refundDays,refundReasons,refunds,seller", true],
  ["GET", "/help", null, 200, "body", false],
  ["GET", "/privacy", null, 200, "body", false],
  ["GET", "/terms", null, 200, "body", false],
  ["GET", "/thanks?order=x", null, 200, "body", false],
  ["GET", "/claim?session=x", null, 400, "error", true],
  ["GET", "/order/paid?code=x", null, 404, "error", true],
  ["GET", "/order?plan=monthly", null, 404, "error", true],
  ["POST", "/referral", {}, 400, "error", true],
  ["POST", "/renew", {}, 400, "error", true],
  ["POST", "/support/ticket", {}, 400, "error", true],
  ["POST", "/subscription/change", {}, 400, "error", true],
  ["POST", "/sub/price/choose", {}, 400, "error", true],
  ["POST", "/account/login", {}, 503, "error", true],
];

let n = 0;
for (const [method, path, body, status, fields, cors, cache = "no-store"] of CASES) {
  const r = await worker.fetch(new Request("https://lic.example" + path, {
    method, body: body ? JSON.stringify(body) : undefined,
    headers: { "CF-Connecting-IP": "10.0.0.9", Origin: "https://riye-web.github.io", ...(body ? { "Content-Type": "application/json" } : {}) },
  }), env, { waitUntil() {} });
  const what = `${method} ${path}`;
  assert.equal(r.status, status, what + " status");
  const ct = r.headers.get("content-type") || "";
  const text = await r.text();
  if (fields === "body") assert.ok(ct.startsWith("text/html") && text.length > 0, what + " page");
  else {
    assert.equal(ct, "application/json", what + " content-type");
    assert.equal(Object.keys(JSON.parse(text)).sort().join(","), fields, what + " fields");
  }
  assert.equal(r.headers.get("access-control-allow-origin"), cors ? "*" : null, what + " CORS");
  assert.equal(r.headers.get("cache-control"), cache, what + " cache-control");
  n++;
}
console.log(`old apps tests passed (${n} routes)`);
