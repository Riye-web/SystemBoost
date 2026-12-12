// The game compatibility list (protection mode in the app). The owner signs the list on their own PC
// (tools/compat/sign_compat.mjs, ECDSA P-256); this Worker never holds the private key. It only checks an upload
// against the public key (COMPAT_PUBLIC_KEY, a var in wrangler.toml), keeps the signed envelope in KV and hands it out.
//
//   GET /compat/latest        the signed envelope as uploaded, with ETag; If-None-Match -> 304. Cache-Control lets the
//                             edge keep it (s-maxage) and the Cache API holds a copy per colo, so most requests read no
//                             KV at all; the app asks at most once a day (and at start after an hour) with its ETag.
//                             404 until the first upload (the app keeps the list it ships with).
//   admin (behind the dashboard's password and, when set, its 2-step session; src/index.js admin()):
//   GET  /admin/api/compat          the list in use (summary) and the upload history
//   POST /admin/api/compat/check    {envelope}: signature and rules checked, summary and what would change; stores nothing
//   POST /admin/api/compat/upload   {envelope, note}: the same checks, a revision above the one in use, then stored
//
// KV keys: compat:current {envelope, etag, revision, updated, uploadedAt, sha256} (one read serves a request),
//          compat:history [{revision, updated, uploadedAt, sha256, games, emergency, note}] (newest first, 50 kept).
// An upload is 2 KV writes. Emergency blocks are part of the signed list: a block is a new revision signed with
// `sign_compat.mjs --emergency ...` and uploaded here; the app applies it the moment it has it.
import { ENVELOPE_FORMAT, summarise, validate } from "./compat_schema.js";

export const COMPAT_MAX_BYTES = 1_000_000;
const HISTORY_KEEP = 50;
const CACHE_URL = "https://compat.cache.internal/latest";
const LATEST_HEADERS = {
  "content-type": "application/json; charset=utf-8",
  // the app checks at most daily; the edge may keep a copy 10 minutes, so an emergency block is out within that
  "cache-control": "public, max-age=3600, s-maxage=600",
  "access-control-allow-origin": "*", "x-content-type-options": "nosniff",
};

const hex = buf => [...new Uint8Array(buf)].map(b => b.toString(16).padStart(2, "0")).join("");
const fromB64 = s => Uint8Array.from(atob(s), c => c.charCodeAt(0));
const fromB64url = s => fromB64(s.replace(/-/g, "+").replace(/_/g, "/").padEnd(Math.ceil(s.length / 4) * 4, "="));

function edgeCache() { try { return typeof caches !== "undefined" && caches.default ? caches.default : null; } catch { return null; } }

/** GET /compat/latest */
export async function compatLatest(req, env) {
  const cache = edgeCache();
  let cur = null, cached = null;
  if (cache) { try { cached = await cache.match(CACHE_URL); } catch { cached = null; } }
  let body, etag;
  if (cached) { etag = cached.headers.get("etag"); body = await cached.text(); }
  else {
    try { cur = JSON.parse((await env.LICENSES.get("compat:current")) || "null"); } catch { cur = null; }
    if (!cur) return new Response(JSON.stringify({ error: "no list yet" }), { status: 404, headers: { ...LATEST_HEADERS, "cache-control": "public, max-age=600" } });
    body = cur.envelope; etag = cur.etag;
    if (cache) { try { await cache.put(CACHE_URL, new Response(body, { headers: { ...LATEST_HEADERS, etag } })); } catch { /* no copy this time */ } }
  }
  const inm = req.headers.get("if-none-match") || "";
  if (inm.split(",").map(s => s.trim().replace(/^W\//, "")).includes(etag)) return new Response(null, { status: 304, headers: { ...LATEST_HEADERS, etag } });
  return new Response(body, { status: 200, headers: { ...LATEST_HEADERS, etag } });
}

/** Checks an envelope: shape, signature with COMPAT_PUBLIC_KEY, the list's rules. -> {ok, db, envelope, problems} */
export async function verifyEnvelope(env, envelope) {
  const problems = [];
  if (typeof envelope !== "string" || !envelope.length) return { ok: false, problems: ["서명된 목록 파일(JSON)을 넣어 주세요"] };
  if (envelope.length > COMPAT_MAX_BYTES) return { ok: false, problems: ["파일이 너무 커요 (1MB까지)"] };
  let env1;
  try { env1 = JSON.parse(envelope); } catch { return { ok: false, problems: ["JSON이 아니에요"] }; }
  if (env1?.format !== ENVELOPE_FORMAT || env1?.alg !== "ES256" || typeof env1.payload !== "string" || typeof env1.sig !== "string")
    return { ok: false, problems: [`서명 봉투 형식(${ENVELOPE_FORMAT}, ES256)이 아니에요`] };
  const spki = String(env.COMPAT_PUBLIC_KEY || "").trim();
  if (!spki) return { ok: false, problems: ["서버에 공개 키(COMPAT_PUBLIC_KEY)가 설정되지 않아 서명을 확인할 수 없어요"] };
  let payload, sig, valid = false;
  try {
    payload = fromB64(env1.payload); sig = fromB64url(env1.sig);
    const key = await crypto.subtle.importKey("spki", fromB64(spki), { name: "ECDSA", namedCurve: "P-256" }, false, ["verify"]);
    valid = sig.length === 64 && await crypto.subtle.verify({ name: "ECDSA", hash: "SHA-256" }, key, sig, payload);
  } catch { valid = false; }
  if (!valid) return { ok: false, problems: ["서명이 맞지 않아요. 사장님 PC의 서명 도구로 서명한 파일만 받아요"] };
  let db;
  try { db = JSON.parse(new TextDecoder("utf-8", { fatal: true }).decode(payload)); } catch { return { ok: false, problems: ["서명된 내용이 JSON이 아니에요"] }; }
  problems.push(...validate(db));
  return { ok: problems.length === 0, db, envelope, sha256: hex(await crypto.subtle.digest("SHA-256", payload)), problems };
}

async function current(env) {
  try { return JSON.parse((await env.LICENSES.get("compat:current")) || "null"); } catch { return null; }
}
async function history(env) {
  try { const h = JSON.parse((await env.LICENSES.get("compat:history")) || "[]"); return Array.isArray(h) ? h : []; } catch { return []; }
}
function dbOf(cur) {
  try { const e = JSON.parse(cur.envelope); return JSON.parse(new TextDecoder().decode(fromB64(e.payload))); } catch { return null; }
}
const today = () => new Date(Date.now() + 9 * 36e5).toISOString().slice(0, 10);   // Korea

/** The dashboard's routes. -> {status?, ...reply} */
export async function compatAdmin(env, route, body, audit) {
  const cur = await current(env);
  if (route === "GET /compat") {
    const db = cur ? dbOf(cur) : null;
    return { publicKey: !!String(env.COMPAT_PUBLIC_KEY || "").trim(),
             current: cur && db ? { ...summarise(db, null, today()), etag: cur.etag, uploadedAt: cur.uploadedAt, sha256: cur.sha256 } : null,
             history: await history(env) };
  }
  if (route !== "POST /compat/check" && route !== "POST /compat/upload") return { status: 404, error: "not found" };
  const v = await verifyEnvelope(env, body.envelope);
  const before = cur ? dbOf(cur) : null;
  if (v.ok && before && !(v.db.revision > before.revision))
    v.problems.push(`판 번호 ${v.db.revision}은(는) 지금 쓰는 ${before.revision}판보다 커야 해요 (예전 목록으로 되돌릴 수 없어요)`);
  const ok = v.problems.length === 0;
  const summary = v.db ? summarise(v.db, before, today()) : null;
  if (route === "POST /compat/check") return { ok, problems: v.problems, summary };
  if (!ok) return { status: 400, ok, problems: v.problems, summary, error: v.problems[0] };
  const etag = `"r${v.db.revision}-${v.sha256.slice(0, 12)}"`;
  const uploadedAt = new Date().toISOString().replace(/\.\d+Z$/, "Z");
  await env.LICENSES.put("compat:current", JSON.stringify({ envelope: v.envelope, etag, revision: v.db.revision, updated: v.db.updated, uploadedAt, sha256: v.sha256 }));
  const note = String(body.note || "").slice(0, 200);
  const row = { revision: v.db.revision, updated: v.db.updated, uploadedAt, sha256: v.sha256, games: (v.db.games || []).length,
                emergency: (v.db.emergency || []).length, note };
  await env.LICENSES.put("compat:history", JSON.stringify([row, ...(await history(env))].slice(0, HISTORY_KEEP)));
  const cache = edgeCache();
  if (cache) { try { await cache.delete(CACHE_URL); } catch { /* the copy runs out within s-maxage */ } }
  await audit("호환성 목록 업로드", `${v.db.revision}판 · 게임 ${row.games}개 · 긴급 차단 ${row.emergency}건`);
  return { ok: true, etag, summary, history: await history(env) };
}
