// Signs a remote feature switch file (on the owner's PC) and writes the envelope the server hands out.
//   node tools/flags/sign_flags.mjs flags.json [--key C:\keys\systemboost-flags-private.key.json] [--out flags.signed.json] [--days 180]
// flags.json (see flags.example.json):
//   {"kind":"sb-feature-flags","revision":2,"issued":"2026-12-10T09:00:00Z","expires":"2027-06-08T09:00:00Z","minAppVersion":"0.9.0",
//    "rules":[{"id":"fg-off-0.9.1","feature":"framegen","from":"0.9.1","to":"0.9.1","message":"..."}]}
//   features: framegen, upscaling, capture.dxgi, capture.wgc, measure, protected.consent (the user's consent for a
//   protected game: off, every consent counts as none; app 0.9.2+), app (the whole version: every feature above off,
//   and "rollbackTo" offers going back to that older version). Rules only turn things off. revision must be higher than
//   the one live (the admin page shows it); to lift a switch, sign a higher revision without that rule.
//   expires: after that moment apps ignore the file and go back to what their own build allows, so a switch that has to
//   stay on is signed again (a higher revision) before then. Left out: today + --days (180; at most 400).
// Then upload the file in the admin page (관리자 화면 → 기능 스위치 → 확인 → 올리기). The private key is never printed or copied.
// When a release is made, FlagSet.MinRevision (Services/Update/Pure/RemoteFlags.cs) goes to the newest revision signed so
// far, so a new installation refuses every older file.
import { createPublicKey, sign, verify } from "node:crypto";
import { readFileSync, writeFileSync } from "node:fs";
import { loadPrivateKey, option, workFile } from "../signing/signing_key.mjs";

const args = process.argv.slice(2);
const opt = (name, dflt) => { let v = ""; try { v = option(args, name); } catch (e) { console.error("not signed: " + e.message); process.exit(2); } if (v) args.splice(args.indexOf(name), 2); return v || dflt; };
const keyFile = opt("--key", workFile("flags"));
const out = opt("--out", ""), days = Number(opt("--days", "180"));
const input = args[0];
if (!input) { console.error("usage: node sign_flags.mjs flags.json [--key file] [--out file] [--days 180]"); process.exit(2); }

const FEATURES = ["framegen", "upscaling", "capture.dxgi", "capture.wgc", "measure", "protected.consent", "app"];
const VER = /^v?\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$/;
const text = readFileSync(input, "utf8").replace(/^\uFEFF/, "");
const set = JSON.parse(text);
const fail = m => { console.error("not signed: " + m); process.exit(1); };
if (set.kind !== "sb-feature-flags") fail('kind must be "sb-feature-flags"');
if (!Number.isInteger(set.revision) || set.revision < 1) fail("revision must be a whole number from 1");
if (set.minAppVersion && !VER.test(set.minAppVersion)) fail("minAppVersion");
for (const r of set.rules || []) {
  if (!FEATURES.includes(String(r.feature || "").toLowerCase())) fail("unknown feature: " + r.feature);
  for (const f of ["from", "to", "rollbackTo"]) if (r[f] && !VER.test(r[f])) fail(`${f}: ${r[f]}`);
  if (r.rollbackTo && r.feature !== "app") fail("rollbackTo only goes with feature app");
}
if (!(Number.isInteger(days) && days >= 1 && days <= 400)) fail("--days is a whole number from 1 to 400");
if (set.expires === undefined) set.expires = new Date(Date.now() + days * 864e5).toISOString().replace(/\.\d+Z$/, "Z");
if (!/^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$/.test(String(set.expires)) || Number.isNaN(Date.parse(set.expires))) fail('expires looks like "2027-06-08T09:00:00Z"');
if (Date.parse(set.expires) <= Date.now() || Date.parse(set.expires) > Date.now() + 401 * 864e5) fail("expires is over already, or more than 400 days away: " + set.expires);
const payload = Buffer.from(JSON.stringify(set), "utf8");
let key;
try { key = loadPrivateKey("flags", keyFile); } catch (e) { fail(e.message); }
const sig = sign("sha256", payload, { key, dsaEncoding: "ieee-p1363" });
const spki = createPublicKey(key).export({ type: "spki", format: "der" });
if (!verify("sha256", payload, { key: createPublicKey(key), dsaEncoding: "ieee-p1363" }, sig)) fail("self-check failed");
const envelope = JSON.stringify({
  format: "sb-flags-signed-1", alg: "ES256", keyId: spki.toString("base64").slice(-16),
  payload: payload.toString("base64"), sig: sig.toString("base64url"),
});
if (out) { writeFileSync(out, envelope); console.error(`revision ${set.revision}, ${(set.rules || []).length} rule(s), until ${set.expires} -> ${out}`); }
else console.log(envelope);
