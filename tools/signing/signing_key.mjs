// What the owner's signing tools share: where a private key may live, how it is kept there, and where the public halves
// go. Keys are made, restored and replaced by owner_keys.mjs only; sign_release.mjs, tools/compat/sign_compat.mjs and
// tools/flags/sign_flags.mjs read them through loadPrivateKey.
//
// A working copy is C:\keys\systemboost-<name>-private.key.json: the private key (ECDSA P-256, PKCS#8) encrypted by Windows
// for this Windows user (DPAPI), so the file is of no use to another user or on another PC. The plain key goes between
// Node and PowerShell through pipes only, never through an argument, a variable of the environment or a file.
import { execFileSync } from "node:child_process";
import { createPrivateKey, createPublicKey } from "node:crypto";
import { existsSync, readFileSync, realpathSync } from "node:fs";
import { dirname, join, win32 } from "node:path";

/** An error whose message is safe to show: it names files, never their contents. */
export class KeyError extends Error { }
const isWindows = process.platform === "win32";
/** Another folder only in a rehearsal (build/windows/rehearse_release.mjs) with throwaway keys. */
export const KEY_DIR = (process.env.SB_REHEARSAL === "1" && process.env.SB_KEY_DIR) || String.raw`C:\keys`;
export const NAMES = ["compat", "flags", "update"];   // the keys with a working copy; the spare update key is in the backup only
const FORMAT = "sb-key-dpapi-1";

export const workFile = (name, dir = KEY_DIR) => (isWindows ? win32 : { join }).join(dir, `systemboost-${name}-private.key.json`);
/** The public half, SubjectPublicKeyInfo in base64: what the app and the server hold. */
export const spkiOf = key => createPublicKey(key).export({ type: "spki", format: "der" }).toString("base64");
export const keyId = spki => spki.slice(-16);

/** The value after `--name`, or "" when the option is not there. An option without a value stops the tool. */
export function option(args, name) {
  const i = args.indexOf(name);
  if (i < 0) return "";
  const v = args[i + 1];
  if (!v || v.startsWith("--")) throw new KeyError(`${name} needs a value`);
  return v;
}

/** Why a private key or its backup must not be written to `dir`, or "" when it may. */
export function refuseFolder(dir) {
  if (isWindows ? !/^[A-Za-z]:[\\/]/.test(dir) : !dir.startsWith("/")) return "C:\\keys 같은 전체 경로여야 해요";
  let at = dir;   // the nearest folder that is there, with links followed
  while (!existsSync(at) && dirname(at) !== at) at = dirname(at);
  if (!existsSync(at)) return at + " 드라이브가 없어요";
  for (const start of new Set([dir, realpathSync.native(at)])) {
    if (/(^|[\\/])(onedrive|dropbox|google drive|googledrive|my drive|icloud ?drive|naver mybox)([^\\/]*)([\\/]|$)/i.test(start)) return "클라우드와 동기화되는 폴더 안이에요";
    for (let d = start; ; d = dirname(d)) {
      if (existsSync(join(d, ".git"))) return "git 저장소 안이에요(" + d + ")";
      if (dirname(d) === d) break;
    }
  }
  return "";
}

// ------------------------------------------------------------ DPAPI (Windows PowerShell 5.1, in every Windows)
function dpapi(verb, name, base64) {
  if (!isWindows) throw new KeyError("the working copies of the keys need Windows");
  const script = `$ErrorActionPreference='Stop'; Add-Type -AssemblyName System.Security; $e=[Text.Encoding]::UTF8.GetBytes('SystemBoost/${name}');
$d=[Convert]::FromBase64String([Console]::In.ReadToEnd().Trim()); $o=[Security.Cryptography.ProtectedData]::${verb}($d,$e,'CurrentUser'); [Console]::Out.Write([Convert]::ToBase64String($o))`;
  try {
    return execFileSync(win32.join(process.env.SystemRoot || String.raw`C:\Windows`, "System32", "WindowsPowerShell", "v1.0", "powershell.exe"),
      ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script], { input: base64, encoding: "ascii", stdio: ["pipe", "pipe", "ignore"], windowsHide: true }).trim();
  } catch { throw new KeyError(verb === "Protect" ? "Windows could not encrypt the key" : "Windows could not open this key file: it was made by another Windows user or on another PC, or it is damaged"); }
}

/** The text of a working copy. */
export function sealWork(name, key) {
  const data = dpapi("Protect", name, key.export({ type: "pkcs8", format: "der" }).toString("base64"));
  return JSON.stringify({ format: FORMAT, name, public: spkiOf(key), data }, null, 1) + "\n";
}

/** The private key of a working copy, or of a PEM file (throwaway keys in tests). It must be the key called `name`. */
export function loadPrivateKey(name, file = workFile(name)) {
  let text;
  try { text = readFileSync(file, "utf8"); } catch (e) { throw new KeyError(`the private key ${file} cannot be read (${e.code || "not a file"})`); }
  if (text.startsWith("-----BEGIN")) { try { return createPrivateKey(text); } catch { throw new KeyError(`${file} is not a key`); } }
  let o;
  try { o = JSON.parse(text); } catch { throw new KeyError(`${file} is not a key file`); }
  if (o?.format !== FORMAT) throw new KeyError(`${file} is not a key file`);
  if (o.name !== name) throw new KeyError(`${file} holds the ${o.name} key, not the ${name} key`);
  const der = dpapi("Unprotect", name, String(o.data));
  let key;
  try { key = createPrivateKey({ key: Buffer.from(der, "base64"), format: "der", type: "pkcs8" }); } catch { throw new KeyError(`${file} is damaged`); }
  if (spkiOf(key) !== o.public) throw new KeyError(`${file} is damaged: its two halves do not belong together`);
  return key;
}

// ------------------------------------------------------------ the public halves in the repository
export const PUBLIC_FILE = "tools/signing/public-keys.json";
const cs = name => new RegExp(`public const string ${name} = "([^"]*)";`);
const toml = name => new RegExp(`(?<![^\\r\\n])${name} = "([^"]*)"`);
/** Every place a public key is built in from. public-keys.json is the list they are all compared with (test_sign_keys.mjs). */
export const PLACES = [
  { key: "compat", file: "app/SystemBoost.App/Services/GameCompat/CompatKey.cs", re: cs("PublicKeySpki"), put: k => `public const string PublicKeySpki = "${k}";` },
  { key: "compat", file: "server/license-worker/wrangler.toml", re: toml("COMPAT_PUBLIC_KEY"), put: k => `COMPAT_PUBLIC_KEY = "${k}"` },
  { key: "flags", file: "app/SystemBoost.App/Services/Update/RemoteSwitches.cs", re: cs("PublicKeySpki"), put: k => `public const string PublicKeySpki = "${k}";` },
  { key: "flags", file: "server/license-worker/wrangler.toml", re: toml("FLAGS_PUBLIC_KEY"), put: k => `FLAGS_PUBLIC_KEY = "${k}"` },
  { key: "update", file: "app/SystemBoost.App/Services/Update/Pure/UpdateKeys.cs", re: cs("Current"), put: k => `public const string Current = "${k}";` },
  { key: "next", file: "app/SystemBoost.App/Services/Update/Pure/UpdateKeys.cs", re: cs("Next"), put: k => `public const string Next = "${k}";` },
];

/** The value now at one place; the line must be there exactly once. */
export function readPlace(repo, p) {
  const hits = [...readFileSync(join(repo, p.file), "utf8").matchAll(new RegExp(p.re.source, "g"))];
  if (hits.length !== 1) throw new KeyError(`${p.file}: the line for the public key was found ${hits.length} times, not once`);
  return hits[0][1];
}

/** public-keys.json: {serial, compat, flags, update, next, chain}. serial counts the key sets; 0 is "no keys yet". */
export const readPublic = repo => JSON.parse(readFileSync(join(repo, PUBLIC_FILE), "utf8"));

/** Where the repository's public keys disagree with public-keys.json: a list of sentences, empty when all is well. */
export function publicProblems(repo) {
  const all = readPublic(repo), bad = [];
  for (const p of PLACES) { const now = readPlace(repo, p); if (now !== all[p.key]) bad.push(`${p.file}: the ${p.key} key is ${now ? keyId(now) : "empty"}, public-keys.json has ${all[p.key] ? keyId(all[p.key]) : "none"}`); }
  const keys = ["compat", "flags", "update", "next"].map(k => all[k]);
  if (all.serial === 0 ? keys.some(Boolean) || all.chain.length : keys.some(k => !k)) bad.push("public-keys.json has some keys but not all four");
  if (all.serial > 0 && new Set(keys).size !== 4) bad.push("the four public keys must be different ones");
  return bad;
}
