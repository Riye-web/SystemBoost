// Signs the game compatibility list on the owner's PC. The Worker only checks the signature; it never has the key.
//
//   node tools/compat/sign_compat.mjs --in app/SystemBoost.App/Assets/game-compat.json --out compat-signed.json
//        [--key C:\keys\systemboost-compat-private.key.json]   (the default; tools/signing/owner_keys.mjs makes it)
//        [--bump]                                         revision + 1 and "updated" = today (Korea)
//        [--emergency "<game id or *>|<feature or *>|<reason>"]   add an emergency block (implies --bump); repeatable
//        [--lift <emergency id>]                          remove an emergency block (implies --bump); repeatable
//
// Steps: read the list, apply --bump / --emergency / --lift, check it with the same rules the Worker uses
// (server/license-worker/src/compat_schema.js), sign it (ECDSA P-256 / SHA-256, IEEE P1363 r||s, what the app and the
// Worker verify), verify the result with the key's own public half, and write the envelope to --out. A changed list
// is written back to --in as well, so the repository keeps the source of what was signed.
// Then: 관리자 화면 → 호환성 목록 → the file → 확인 → 올리기. The private key is never printed or copied.
import { createPublicKey, sign, verify } from "node:crypto";
import { readFileSync, writeFileSync } from "node:fs";
import { loadPrivateKey, option, workFile } from "../signing/signing_key.mjs";
import { validate, ENVELOPE_FORMAT } from "../../server/license-worker/src/compat_schema.js";

const args = process.argv.slice(2);
const one = name => { try { return option(args, name) || undefined; } catch (e) { console.error("nothing signed: " + e.message); process.exit(2); } };
const many = name => args.flatMap((a, i) => a === name ? [args[i + 1]] : []);
const inFile = one("--in"), outFile = one("--out"), keyFile = one("--key") || workFile("compat");
if (!inFile || !outFile) { console.error("usage: node tools/compat/sign_compat.mjs --in <list.json> --out <signed.json> [--key <pem>] [--bump] [--emergency g|f|reason] [--lift id]"); process.exit(2); }

const text = readFileSync(inFile, "utf8").replace(/^\uFEFF/, "");
const db = JSON.parse(text);
const emergencies = many("--emergency"), lifts = many("--lift");
const today = new Date(Date.now() + 9 * 36e5).toISOString().slice(0, 10);
let changed = false;
if (args.includes("--bump") || emergencies.length || lifts.length) {
  db.revision += 1;
  db.updated = today > db.updated ? today : db.updated;
  changed = true;
}
db.emergency = db.emergency || [];
for (const e of emergencies) {
  const [game, feature, ...reason] = e.split("|");
  const id = `em-${db.revision}-${db.emergency.length + 1}`;
  db.emergency.push({ id, game: game.trim(), feature: feature.trim(), reason: reason.join("|").trim(), from: today });
}
for (const id of lifts) {
  const n = db.emergency.length;
  db.emergency = db.emergency.filter(e => e.id !== id);
  if (db.emergency.length === n) { console.error("no emergency block " + id); process.exit(1); }
}

const problems = validate(db);
if (problems.length) { console.error("The list has problems, nothing signed:\n - " + problems.join("\n - ")); process.exit(1); }

let key;   // read before the list is written back, so a missing key changes nothing
try { key = loadPrivateKey("compat", keyFile); } catch (e) { console.error("nothing signed: " + e.message); process.exit(1); }
const payloadText = changed ? JSON.stringify(db, null, 2) + "\n" : text;
if (changed) writeFileSync(inFile, payloadText);
const payload = Buffer.from(payloadText, "utf8");
const sig = sign("sha256", payload, { key, dsaEncoding: "ieee-p1363" });
const pub = createPublicKey(key);
if (!verify("sha256", payload, { key: pub, dsaEncoding: "ieee-p1363" }, sig)) { console.error("self-check failed"); process.exit(1); }
const spki = pub.export({ type: "spki", format: "der" }).toString("base64");
const envelope = { format: ENVELOPE_FORMAT, alg: "ES256", keyId: spki.slice(-16), payload: payload.toString("base64"),
                   sig: sig.toString("base64").replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "") };
writeFileSync(outFile, JSON.stringify(envelope));
console.log(`Signed revision ${db.revision} (${db.games.length} games, ${db.emergency.length} emergency blocks) -> ${outFile}`);
if (changed) console.log(`The list itself changed and was written back to ${inFile}; commit it.`);
