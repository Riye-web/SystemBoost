// A pretend GitHub release for the tests and the release rehearsal: the files CI would build (tiny, with a real .nupkg
// structure) and the few gh commands sign_release.mjs uses, kept in a folder. Nothing here reaches the network.
//   <store>/<owner>__<repo>/<tag>/release.json {draft, prerelease, by: {<file>: <login>}}, files/
import { createHash } from "node:crypto";
import { copyFileSync, existsSync, mkdirSync, readFileSync, readdirSync, statSync, writeFileSync } from "node:fs";
import { basename, join } from "node:path";
import { crc32 } from "node:zlib";

export const BOT = "github-actions[bot]";
const sha = b => createHash("sha256").update(b).digest("hex");

/** An uncompressed zip. */
export function zip(entries) {
  const parts = [], dir = []; let at = 0;
  for (const [name, data] of entries) {
    const n = Buffer.from(name), h = Buffer.alloc(30), c = Buffer.alloc(46), crc = crc32(data);
    h.writeUInt32LE(0x04034b50, 0); h.writeUInt16LE(20, 4); h.writeUInt32LE(crc, 14); h.writeUInt32LE(data.length, 18); h.writeUInt32LE(data.length, 22); h.writeUInt16LE(n.length, 26);
    c.writeUInt32LE(0x02014b50, 0); c.writeUInt16LE(20, 4); c.writeUInt16LE(20, 6); c.writeUInt32LE(crc, 16); c.writeUInt32LE(data.length, 20); c.writeUInt32LE(data.length, 24); c.writeUInt16LE(n.length, 28); c.writeUInt32LE(at, 42);
    parts.push(h, n, data); dir.push(c, n); at += 30 + n.length + data.length;
  }
  const d = Buffer.concat(dir), e = Buffer.alloc(22);
  e.writeUInt32LE(0x06054b50, 0); e.writeUInt16LE(entries.length, 8); e.writeUInt16LE(entries.length, 10); e.writeUInt32LE(d.length, 12); e.writeUInt32LE(at, 16);
  return Buffer.concat([...parts, d, e]);
}

/** What CI puts into a release. publicKeys: the update keys built into the pretend app. */
export function buildFiles({ version, channel = "win", publicKeys, inside = {} }) {
  const infix = channel === "win" ? "" : "-" + channel;
  const spec = `<package><metadata><id>SystemBoost</id><version>${inside.version || version}</version><channel>${inside.channel || channel}</channel></metadata></package>`;
  const exe = Buffer.concat([Buffer.from("MZ pretend app " + version), ...publicKeys.map(k => Buffer.from("\0" + k + "\0", "utf16le"))]);
  const full = [`SystemBoost-${version}${infix}-full.nupkg`, zip([["SystemBoost.nuspec", Buffer.from(spec)], ["lib/app/SystemBoost.exe", exe]])];
  const delta = [`SystemBoost-${version}${infix}-delta.nupkg`, Buffer.from("delta " + version)];
  const entry = (type, [FileName, b]) => ({ PackageId: "SystemBoost", Version: version, Type: type, FileName, SHA1: "", SHA256: sha(b).toUpperCase(), Size: b.length });
  const files = new Map([full, delta, ["SystemBoost-Windows-Setup.exe", Buffer.from("setup " + version)], ["SystemBoost-Windows-Portable.zip", Buffer.from("portable " + version)]]);
  const sums = [...files].map(([n, b]) => `${sha(b)}  ${n}`).join("\n") + "\n";
  files.set(`releases.${channel}.json`, Buffer.from(JSON.stringify({ Assets: [entry("Full", full), entry("Delta", delta)] })));
  files.set("SHA256SUMS.txt", Buffer.from(sums));
  return files;
}

const at = (store, repo, tag) => join(store, repo.replace("/", "__"), tag);
const meta = d => JSON.parse(readFileSync(join(d, "release.json"), "utf8")), save = (d, m) => writeFileSync(join(d, "release.json"), JSON.stringify(m));
export function putRelease(store, repo, tag, files, { draft = true, prerelease = false, by = BOT, reversed = false } = {}) {
  const d = at(store, repo, tag); mkdirSync(join(d, "files"), { recursive: true });
  for (const [n, b] of files) writeFileSync(join(d, "files", n), b);
  save(d, { draft, prerelease, by: Object.fromEntries([...files.keys()].map(n => [n, by])), ...(reversed ? { reversed } : {}) });   // reversed: GitHub lists its files in another order
}
export const released = (store, repo, tag) => { const d = at(store, repo, tag); return existsSync(d) ? { ...meta(d), files: readdirSync(join(d, "files")), dir: join(d, "files") } : null; };

/** One gh call. fails(step): true when that step ("api", "download", "upload", "edit") shall fail now. -> {code, out, err} */
export function gh(store, a, fails = () => false, me = "owner") {
  const opt = n => { const i = a.indexOf(n); return i < 0 ? "" : a[i + 1]; }, no = (err, code = 1) => ({ code, out: "", err });
  if (a[0] === "api") {
    if (fails("api")) return no("error connecting to api.github.com");
    const m = /^repos\/([^/]+\/[^/?]+)(\/releases\?per_page=100)?$/.exec(a[1]), r = m && join(store, m[1].replace("/", "__"));
    if (!m) return no("unknown api " + a[1], 9);
    if (!existsSync(r)) return no("gh: Not Found (HTTP 404)");
    if (!m[2]) return { code: 0, out: "{}", err: "" };
    return { code: 0, err: "", out: JSON.stringify(readdirSync(r).map(t => { const x = released(store, m[1], t); return { tag_name: t, draft: x.draft, prerelease: x.prerelease, assets: (x.reversed ? [...x.files].reverse() : x.files).map(n => ({ name: n, size: statSync(join(x.dir, n)).size, uploader: { login: x.by[n] } })) }; })) };
  }
  const step = a[1], repo = opt("--repo"), d = at(store, repo, a[2]);
  if (a[0] !== "release" || !["download", "upload", "edit"].includes(step)) return null;
  if (!existsSync(d)) return no("release not found");
  if (fails(step)) return no(step + " failed");
  const m = meta(d);
  if (step === "download") { for (const n of readdirSync(join(d, "files"))) if (!opt("--pattern") || n === opt("--pattern")) copyFileSync(join(d, "files", n), join(opt("--dir"), n)); }
  if (step === "upload") { const n = basename(a[3]); if (m.by[n] && !a.includes("--clobber")) return no("asset exists"); copyFileSync(a[3], join(d, "files", n)); m.by[n] = me; save(d, m); }
  if (step === "edit") { if (a.includes("--draft=false")) m.draft = false; if (a.includes("--draft=true")) m.draft = true; if (a.includes("--latest")) m.latest = true; save(d, m); }
  return { code: 0, out: "", err: "" };
}
