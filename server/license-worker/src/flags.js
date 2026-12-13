// Remote feature switches (app 0.9.0+, app/SystemBoost.App/Services/Update/RemoteSwitches.cs).
//
// The switch file is signed on the owner's PC (tools/flags/sign_flags.mjs, private key never here). This server only
// keeps the newest envelope and hands it out; the app checks the signature with the public key built into it, so a
// changed server or KV can at worst withhold a file, never forge one. The server checks the signature too (with
// FLAGS_PUBLIC_KEY in wrangler.toml, the same public key) so a wrong or old file is refused at upload, not later.
//
//   GET  /flags/latest          the envelope; ETag "r<revision>-<hash>", If-None-Match -> 304; none uploaded -> 404
//   GET  /admin/api/flags       what is live: revision, issued, expires, rules (decoded), when uploaded
//   POST /admin/api/flags/check {envelope}: the same checks as an upload, what it would switch; stores nothing
//   POST /admin/api/flags       {envelope}: signature, kind, revision higher than the live one -> stored, audited
//
// Same envelope as the game compatibility list (format sb-compat-signed-1 there, sb-flags-signed-1 here; the payload's
// "kind" is inside the signed bytes, so one key could sign both without one being read as the other).
// A file says until when it counts ("expires", at most MAX_DAYS away): apps go back to their own build after it, so a
// switch that has to stay is signed again before then (the dashboard shows the date).
// KV: one key, flags:latest. Reads from apps are at most one per PC per day and cached at the edge for 5 minutes.

const KEY = "flags:latest";
const FORMAT = "sb-flags-signed-1", KIND = "sb-feature-flags";
const MAX = 256_000, MAX_DAYS = 401, DAY = 864e5;
const FEATURES = ["framegen", "upscaling", "capture.dxgi", "capture.wgc", "measure", "protected.consent", "app"];
const VER = /^v?\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$/;

const b64 = s => Uint8Array.from(atob(s), c => c.charCodeAt(0));
const b64url = s => { s = s.replace(/-/g, "+").replace(/_/g, "/"); return b64(s + "===".slice((s.length + 3) % 4)); };
const hex = buf => [...new Uint8Array(buf)].map(b => b.toString(16).padStart(2, "0")).join("");

/// Reads and checks an envelope. {ok, set, error}. publicKey: SPKI base64; empty -> refused (nothing can be checked).
export async function checkEnvelope(text, publicKey) {
  if (typeof text !== "string" || text.length === 0 || text.length > MAX) return { ok: false, error: "봉투가 비었거나 너무 커요" };
  let env;
  try { env = JSON.parse(text); } catch { return { ok: false, error: "JSON이 아니에요" }; }
  if (!env || env.format !== FORMAT || env.alg !== "ES256") return { ok: false, error: `format은 ${FORMAT}, alg는 ES256이어야 해요` };
  if (!publicKey) return { ok: false, error: "FLAGS_PUBLIC_KEY가 서버에 없어요. 서명을 확인할 수 없어서 받지 않아요" };
  let payload, sig, key;
  try { payload = b64(String(env.payload || "")); sig = b64url(String(env.sig || "")); }
  catch { return { ok: false, error: "payload나 sig가 base64가 아니에요" }; }
  if (!payload.length || sig.length !== 64) return { ok: false, error: "payload나 서명이 없어요" };
  try { key = await crypto.subtle.importKey("spki", b64(publicKey), { name: "ECDSA", namedCurve: "P-256" }, false, ["verify"]); }
  catch { return { ok: false, error: "FLAGS_PUBLIC_KEY를 읽지 못했어요" }; }
  if (!(await crypto.subtle.verify({ name: "ECDSA", hash: "SHA-256" }, key, sig, payload))) return { ok: false, error: "서명이 맞지 않아요" };
  let set;
  try { set = JSON.parse(new TextDecoder("utf-8", { fatal: true }).decode(payload)); } catch { return { ok: false, error: "payload가 UTF-8 JSON이 아니에요" }; }
  if (!set || set.kind !== KIND) return { ok: false, error: `kind가 ${KIND}가 아니에요` };
  if (!Number.isInteger(set.revision) || set.revision < 1) return { ok: false, error: "revision이 없어요" };
  if (set.minAppVersion !== undefined && !VER.test(String(set.minAppVersion))) return { ok: false, error: "minAppVersion을 읽지 못했어요" };
  if (typeof set.expires !== "string" || !/^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$/.test(set.expires) || Number.isNaN(Date.parse(set.expires)))
    return { ok: false, error: "끝나는 때(expires)가 없어요. 앱이 받지 않는 파일이에요. 새 서명 도구로 다시 서명해 주세요" };
  if (Date.parse(set.expires) <= Date.now()) return { ok: false, error: `기한(${set.expires.slice(0, 10)})이 지난 파일이에요. 다시 서명해 주세요` };
  if (Date.parse(set.expires) > Date.now() + MAX_DAYS * DAY) return { ok: false, error: "기한이 너무 멀어요(400일까지)" };
  const rules = set.rules ?? [];
  if (!Array.isArray(rules) || rules.length > 200) return { ok: false, error: "rules는 200개까지의 목록이에요" };
  for (const r of rules) {
    if (!r || typeof r.feature !== "string" || !r.feature) return { ok: false, error: "feature가 없는 규칙이 있어요" };
    for (const f of ["from", "to", "rollbackTo"]) if (r[f] !== undefined && r[f] !== "" && !VER.test(String(r[f]))) return { ok: false, error: `${f} 버전을 읽지 못했어요: ${r[f]}` };
  }
  const unknown = rules.map(r => String(r.feature).toLowerCase()).filter(f => !FEATURES.includes(f));
  return { ok: true, set, unknown, hash: hex(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text))).slice(0, 16) };
}

async function live(env) {
  try { return JSON.parse((await env.LICENSES.get(KEY, { cacheTtl: 300 })) || "null"); } catch { return null; }
}

export async function flagsPublic(req, env) {
  const cur = await live(env);
  if (!cur?.envelope) return new Response(JSON.stringify({ error: "none" }), { status: 404, headers: { "content-type": "application/json", "cache-control": "public, max-age=300" } });
  const headers = { "content-type": "application/json", "cache-control": "public, max-age=300", etag: cur.etag, "x-content-type-options": "nosniff" };
  const inm = req.headers.get("If-None-Match") || "";
  if (inm.split(",").map(s => s.trim()).includes(cur.etag)) return new Response(null, { status: 304, headers });
  return new Response(cur.envelope, { status: 200, headers });
}

/// route: "GET /flags", "POST /flags/check" or "POST /flags". Returns {status?, ...body}.
export async function flagsAdmin(env, route, body, audit) {
  const cur = await live(env);
  if (route === "POST /flags/check") {
    const r = await checkEnvelope(typeof body.envelope === "string" ? body.envelope : JSON.stringify(body.envelope ?? ""), env.FLAGS_PUBLIC_KEY || "");
    if (!r.ok) return { ok: false, error: r.error };
    const error = cur && r.set.revision <= cur.revision ? `지금 올라간 것은 ${cur.revision}판이에요. 더 높은 revision으로 서명해 주세요` : "";
    const key = x => JSON.stringify([x.feature, x.from || "", x.to || "", x.rollbackTo || ""]), now = new Set((r.set.rules ?? []).map(key));
    return { ok: !error, ...(error ? { error } : {}), revision: r.set.revision, issued: String(r.set.issued || ""), expires: r.set.expires, minAppVersion: r.set.minAppVersion || "",
             rules: r.set.rules ?? [], unknown: r.unknown, lifted: (cur?.rules || []).filter(x => !now.has(key(x))) };
  }
  if (route === "GET /flags") {
    if (!cur) return { set: false, keyConfigured: !!env.FLAGS_PUBLIC_KEY };
    return { set: true, keyConfigured: !!env.FLAGS_PUBLIC_KEY, revision: cur.revision, issued: cur.issued, expires: cur.expires || "", rules: cur.rules, uploadedAt: cur.uploadedAt, etag: cur.etag };
  }
  if (route === "POST /flags") {
    const text = typeof body.envelope === "string" ? body.envelope : JSON.stringify(body.envelope ?? "");
    const r = await checkEnvelope(text, env.FLAGS_PUBLIC_KEY || "");
    if (!r.ok) return { status: 400, error: r.error };
    if (cur && r.set.revision <= cur.revision) return { status: 409, error: `지금 올라간 것은 ${cur.revision}판이에요. 더 높은 revision으로 서명해 주세요` };
    const rec = { envelope: text, etag: `"r${r.set.revision}-${r.hash}"`, revision: r.set.revision, issued: String(r.set.issued || ""), expires: r.set.expires,
                  rules: r.set.rules ?? [], uploadedAt: new Date().toISOString().replace(/\.\d+Z$/, "Z") };
    await env.LICENSES.put(KEY, JSON.stringify(rec));
    await audit("원격 기능 스위치 올림", `${r.set.revision}판 · 규칙 ${rec.rules.length}개 · ${rec.expires.slice(0, 10)}까지` + (r.unknown.length ? ` · 앱이 모르는 기능 ${r.unknown.join(",")}` : ""));
    return { ok: true, revision: rec.revision, etag: rec.etag, unknown: r.unknown };
  }
  return { status: 404, error: "not found" };
}
