// The signed list of a release's files, as the app reads it (app/SystemBoost.App/Services/Update/Pure/UpdateManifest.cs,
// where the format is described). Used by sign_release.mjs (to write and check it) and owner_keys.mjs (the key chain).
import { createPublicKey, sign, verify } from "node:crypto";
import { keyId, spkiOf } from "./signing_key.mjs";

export const FORMAT = "sb-update-signed-1", KIND = "sb-update-manifest", KEY_PREFIX = "sb-update-key-1\n";
export const manifestName = version => `SystemBoost-${version}-update.json`;
const P1363 = "ieee-p1363";
const pub = spki => createPublicKey({ key: Buffer.from(spki, "base64"), format: "der", type: "spki" });
const es256 = (key, bytes) => sign("sha256", bytes, { key, dsaEncoding: P1363 }).toString("base64url");
const good = (spki, bytes, sig) => { try { return verify("sha256", bytes, { key: pub(spki), dsaEncoding: P1363 }, Buffer.from(String(sig), "base64url")); } catch { return false; } };

/** "`by` says this later key may sign updates too": one entry of the chain. */
export const vouch = (spki, by) => ({ key: spki, sig: es256(by, Buffer.from(KEY_PREFIX + spki)) });

export function sealManifest({ version, channel, minVersion, files, date = new Date().toISOString().replace(/\.\d+Z$/, "Z") }, key, chain = []) {
  const payload = Buffer.from(JSON.stringify({ kind: KIND, version, channel, date, minVersion, files }), "utf8");
  return JSON.stringify({ format: FORMAT, alg: "ES256", keyId: keyId(spkiOf(key)), payload: payload.toString("base64"), sig: es256(key, payload), keys: chain });
}

/** The manifest inside an envelope when one of `trusted` (or a key they vouch for) signed it, else null. */
export function openManifest(text, trusted) {
  let env, keys = trusted.filter(Boolean);
  try { env = JSON.parse(text); } catch { return null; }
  if (env?.format !== FORMAT || env.alg !== "ES256") return null;
  for (const c of env.keys || []) if (keys.some(k => good(k, Buffer.from(KEY_PREFIX + c.key), c.sig))) keys = [...keys, c.key];
  const payload = Buffer.from(String(env.payload), "base64");
  if (!keys.some(k => good(k, payload, env.sig))) return null;
  const m = JSON.parse(payload.toString("utf8"));
  return m.kind === KIND ? m : null;
}
