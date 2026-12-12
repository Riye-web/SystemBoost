// Signing and publishing a release (tools/signing/sign_release.mjs) against a pretend GitHub: the files CI would build, a
// stand-in for gh first in PATH, throwaway keys in a temporary folder. No network, nothing of C:\keys.
//   node test_sign_release.mjs
import assert from "node:assert/strict";
import { execFileSync, spawnSync } from "node:child_process";
import { createHash, generateKeyPairSync } from "node:crypto";
import { chmodSync, cpSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { delimiter, dirname, join } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { PLACES, PUBLIC_FILE, spkiOf } from "../../tools/signing/signing_key.mjs";
import { openManifest, sealManifest, vouch } from "../../tools/signing/update_manifest.mjs";
import { buildFiles, putRelease, released } from "../../tools/signing/pretend_release.mjs";

const root = fileURLToPath(new URL("../../", import.meta.url)), tmp = mkdtempSync(join(tmpdir(), "sb-signrel-"));
const MAIN = "Riye-web/SystemBoost", MIRROR = "Riye-web/SystemBoost-releases";
let n = 0;
const ok = name => { n++; console.log("ok    " + name); };
const fresh = () => generateKeyPairSync("ec", { namedCurve: "P-256" }).privateKey;
try {
  // ---- a repository with throwaway keys
  const repo = join(tmp, "repo"), keys = Object.fromEntries(["compat", "flags", "update", "next"].map(k => [k, fresh()])), pub = Object.fromEntries(Object.entries(keys).map(([k, v]) => [k, spkiOf(v)]));
  for (const f of ["tools/signing", ...new Set(PLACES.map(p => p.file))]) { mkdirSync(dirname(join(repo, f)), { recursive: true }); cpSync(join(root, f), join(repo, f), { recursive: true }); }
  for (const p of PLACES) writeFileSync(join(repo, p.file), readFileSync(join(repo, p.file), "utf8").replace(p.re, () => p.put(pub[p.key])));
  const list = { serial: 1, ...pub, chain: [vouch(pub.next, keys.update)] }, pem = (name, k) => { const f = join(tmp, name + ".pem"); writeFileSync(f, k.export({ type: "pkcs8", format: "pem" })); return f; };
  writeFileSync(join(repo, PUBLIC_FILE), JSON.stringify(list));
  const keyFile = pem("update", keys.update), store = join(tmp, "store");

  // ---- gh: a program on Windows, a script elsewhere; both run pretend_release.mjs
  const bin = join(tmp, "bin"), shim = join(tmp, "gh.mjs"); mkdirSync(bin);
  writeFileSync(shim, `import { gh } from ${JSON.stringify(pathToFileURL(join(root, "tools/signing/pretend_release.mjs")).href)};
const r = gh(${JSON.stringify(store)}, process.argv.slice(2), s => (process.env.PRETEND_FAILS || "").split(",").includes(s)) || { code: 9, out: "", err: "unknown" };
process.stdout.write(r.out); process.stderr.write(r.err); process.exitCode = r.code;`);
  if (process.platform === "win32") {
    writeFileSync(join(tmp, "gh.cs"), `using System.Diagnostics; using System.Linq;
class P { static int Main(string[] a) { var i = new ProcessStartInfo("node", "\\"" + @"${shim}" + "\\" " + string.Join(" ", a.Select(x => "\\"" + x + "\\""))); i.UseShellExecute = false; var p = Process.Start(i); p.WaitForExit(); return p.ExitCode; } }`);
    execFileSync(join(process.env.WINDIR, "Microsoft.NET/Framework64/v4.0.30319/csc.exe"), ["/nologo", "/out:" + join(bin, "gh.exe"), join(tmp, "gh.cs")], { stdio: "ignore" });
  } else { writeFileSync(join(bin, "gh"), `#!/bin/sh\nexec node "${shim}" "$@"\n`); chmodSync(join(bin, "gh"), 0o755); }
  const PATH = bin + delimiter + (process.env.PATH || process.env.Path), env = { ...process.env }; for (const k of Object.keys(env)) if (/^path$/i.test(k)) delete env[k];
  const sign = (args, code, says, { fails = "", key = keyFile } = {}) => {
    const r = spawnSync(process.execPath, [join(repo, "tools/signing/sign_release.mjs"), ...args, "--key", key], { encoding: "utf8", env: { ...env, PATH, PRETEND_FAILS: fails } }), text = r.stdout + r.stderr;
    assert.equal(r.status, code, text); assert.ok(text.includes(says), `wanted "${says}" in:\n${text}`); return text;
  };
  const build = (version, more = {}) => buildFiles({ version, publicKeys: [pub.update, pub.next], ...more });
  const put = (version, files = build(version), o) => { rmSync(join(store, MAIN.replace("/", "__")), { recursive: true, force: true }); rmSync(join(store, MIRROR.replace("/", "__")), { recursive: true, force: true }); putRelease(store, MAIN, "v" + version, files, o); };
  const state = (version, where = MAIN) => { const r = released(store, where, "v" + version), f = `SystemBoost-${version}-update.json`; return { draft: r.draft, text: r.files.includes(f) ? readFileSync(join(r.dir, f), "utf8") : null }; };
  const trusted = [pub.update, pub.next];

  // ---- the whole way
  sign(["--ready"], 0, "준비돼");
  put("0.9.1");
  sign(["--version", "0.9.1", "--mirror", MIRROR], 0, "공개했어요");
  let s = state("0.9.1"), m = openManifest(s.text, trusted);
  assert.deepEqual([s.draft, m.version, m.channel, m.minVersion, m.files.map(f => f.type).sort()], [false, "0.9.1", "win", "0.8.14", ["delta", "download", "download", "full"]]);
  for (const f of m.files) assert.equal(f.sha256, createHash("sha256").update(readFileSync(join(released(store, MAIN, "v0.9.1").dir, f.name))).digest("hex"));
  assert.deepEqual(JSON.parse(s.text).keys, list.chain); ok("a draft is checked, signed, then published");
  sign(["--version", "0.9.1"], 0, "이미 서명돼"); assert.equal(state("0.9.1").text, s.text); ok("run again: recognised, nothing uploaded");

  // ---- cut off at each point: never public without its signature, and finished by the next run
  for (const [fails, text] of [["api", null], ["download", null], ["upload", null]]) { put("0.9.1"); sign(["--version", "0.9.1"], 1, "", { fails }); assert.deepEqual(state("0.9.1"), { draft: true, text }); sign(["--version", "0.9.1"], 0, "공개했어요"); }
  put("0.9.1"); sign(["--version", "0.9.1"], 1, "공개하지 못했어요", { fails: "edit" });
  assert.ok(state("0.9.1").draft && openManifest(state("0.9.1").text, trusted));
  sign(["--version", "0.9.1"], 12, "서명돼 있지만 비공개"); assert.equal(state("0.9.1").draft, true); sign(["--version", "0.9.1", "--publish-signed"], 0, "공개했어요"); assert.equal(state("0.9.1").draft, false);
  ok("stopped while reading, uploading or publishing: still hidden, and the next run goes on");
  put("0.9.1"); writeFileSync(join(released(store, MAIN, "v0.9.1").dir, "SystemBoost-0.9.1-update.json"), "{half");
  { const f = join(store, MAIN.replace("/", "__"), "v0.9.1", "release.json"), x = JSON.parse(readFileSync(f)); x.by["SystemBoost-0.9.1-update.json"] = "owner"; writeFileSync(f, JSON.stringify(x)); }
  sign(["--version", "0.9.1"], 0, "공개했어요"); assert.ok(openManifest(state("0.9.1").text, trusted)); ok("a half uploaded signature is replaced");

  // ---- what must not be signed
  const refuse = (what, says, files, o) => { put("0.9.1", files, o); sign(["--version", "0.9.1"], 1, says); const x = state("0.9.1"); assert.deepEqual([x.draft, x.text], [o?.draft ?? true, null], what); };
  const changed = (name, f) => { const x = build("0.9.1"); x.set(name, f(x.get(name))); return x; }, without = name => { const x = build("0.9.1"); x.delete(name); return x; };
  const sumsFor = x => { x.set("SHA256SUMS.txt", Buffer.from([...x].filter(([k]) => /\.(nupkg|exe|zip)$/.test(k)).map(([k, b]) => `${createHash("sha256").update(b).digest("hex")}  ${k}`).join("\n"))); return x; };
  const flip = b => { const c = Buffer.from(b); c[c.length >> 1] ^= 1; return c; };
  refuse("package", "SHA256SUMS.txt의 값과 달라요", changed("SystemBoost-0.9.1-full.nupkg", flip));
  refuse("installer", "SHA256SUMS.txt의 값과 달라요", changed("SystemBoost-Windows-Setup.exe", flip));
  refuse("package and sums, not the feed", "값이 실제 파일과 달라요", sumsFor(changed("SystemBoost-0.9.1-delta.nupkg", flip)));
  refuse("extra program", "SHA256SUMS.txt에 없는 파일", new Map([...build("0.9.1"), ["tool.exe", Buffer.from("x")]]));
  refuse("no sums", "SHA256SUMS.txt 파일이 없어요", without("SHA256SUMS.txt")); refuse("no feed", "releases.win.json 파일이 없어요", without("releases.win.json"));
  refuse("another version inside", "안에 적힌 버전이 0.9.0", build("0.9.1", { inside: { version: "0.9.0" } })); refuse("another channel inside", "win-beta", build("0.9.1", { inside: { channel: "win-beta" } }));
  refuse("an app without the keys", "공개 열쇠가 없어요", build("0.9.1", { publicKeys: [] })); refuse("an app with other keys", "공개 열쇠가 없어요", build("0.9.1", { publicKeys: [pub.update, pub.flags] }));
  refuse("a person's upload", "GitHub 빌드가 아니라 someone", build("0.9.1"), { by: "someone" }); refuse("prerelease flag", "시험판", build("0.9.1"), { prerelease: true });
  const newer = JSON.parse(build("0.9.1").get("releases.win.json")); newer.Assets.push({ ...newer.Assets[0], Version: "9.0.0" }); refuse("a feed that names a newer version", "보다 새 버전을 적고", changed("releases.win.json", () => Buffer.from(JSON.stringify(newer))));
  ok("a changed or extra file, a wrong feed, another version or channel, missing keys, a person's upload: not signed, stays hidden");
  put("0.9.1"); sign(["--version", "0.9.2"], 1, "릴리스가 없어요"); sign(["--version", "0.8.13"], 1, "MinVersion"); sign(["--version", "latest"], 1, "버전을 적어");
  put("0.9.1"); sign(["--version", "0.9.1"], 1, "앱에 들어 있는 것과 달라요", { key: pem("other", fresh()) }); sign(["--version", "0.9.1"], 1, "cannot be read", { key: join(tmp, "none") }); assert.equal(state("0.9.1").text, null);
  ok("no such release, a version below the minimum, another key or none: nothing is signed");
  // a signature of another version does not count
  put("0.9.1", new Map([...build("0.9.1"), ["SystemBoost-0.9.1-update.json", Buffer.from(sealManifest({ version: "0.9.0", channel: "win", minVersion: "0.8.14", files: [] }, keys.update))]]));
  sign(["--version", "0.9.1"], 0, "공개했어요"); assert.equal(openManifest(state("0.9.1").text, trusted).version, "0.9.1"); ok("another version's signature is replaced by the right one");

  // ---- beta, the second repository
  put("0.9.2-beta.1", build("0.9.2-beta.1", { channel: "win-beta" }), { prerelease: true }); sign(["--version", "0.9.2-beta.1"], 0, "공개했어요"); m = openManifest(state("0.9.2-beta.1").text, trusted); assert.equal(m.channel, "win-beta"); ok("a beta release");
  put("0.9.1"); putRelease(store, MIRROR, "v0.9.1", build("0.9.1"), { by: "owner" }); sign(["--version", "0.9.1", "--mirror", MIRROR], 0, MIRROR); assert.ok(!state("0.9.1", MIRROR).draft && openManifest(state("0.9.1", MIRROR).text, trusted));
  put("0.9.1"); putRelease(store, MIRROR, "v0.9.1", sumsFor(changed("SystemBoost-Windows-Setup.exe", flip)), { by: "owner" }); sign(["--version", "0.9.1", "--mirror", MIRROR], 1, "첫 저장소의 파일과 달라요"); assert.deepEqual(state("0.9.1", MIRROR), { draft: true, text: null });
  ok("the release-only repository gets the same files signed, different ones never");
  put("0.9.1"); putRelease(store, MIRROR, "v0.9.1", build("0.9.1"), { by: "owner", reversed: true }); sign(["--version", "0.9.1", "--mirror", MIRROR], 0, MIRROR);
  assert.ok(!state("0.9.1", MIRROR).draft && openManifest(state("0.9.1", MIRROR).text, trusted)); ok("the same files listed by GitHub in another order are the same files");

  // ---- no keys yet, or only one side
  writeFileSync(join(repo, PUBLIC_FILE), JSON.stringify({ ...list, flags: spkiOf(fresh()) })); sign(["--ready"], 1, "서로 달라요");
  writeFileSync(join(repo, PUBLIC_FILE), JSON.stringify({ serial: 0, compat: "", flags: "", update: "", next: "", chain: [] })); sign(["--ready"], 1, "만들지 않았어요"); ok("--ready fails without keys or when the two sides differ");
} finally { rmSync(tmp, { recursive: true, force: true }); }
console.log(`${n} passed, 0 failed`);
