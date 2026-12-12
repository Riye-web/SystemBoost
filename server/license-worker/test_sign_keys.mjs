// The owner's signing keys (tools/signing): the app and the Worker hold the same public keys, a release tag has keys at
// all, and the key tool makes, backs up, restores and replaces them without showing or overwriting one.
// Every key here is a throwaway one in a temporary folder with a copy of the files the tool changes; nothing reads or
// writes C:\keys. The tool needs Windows (DPAPI); elsewhere only the first part runs.
//   node test_sign_keys.mjs
import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { createPublicKey, generateKeyPairSync } from "node:crypto";
import { cpSync, existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, realpathSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { KEY_DIR, NAMES, PLACES, PUBLIC_FILE, loadPrivateKey, publicProblems, readPlace, readPublic, refuseFolder, spkiOf, workFile } from "../../tools/signing/signing_key.mjs";
import { openManifest, sealManifest } from "../../tools/signing/update_manifest.mjs";

const root = fileURLToPath(new URL("../../", import.meta.url)), read = p => readFileSync(p, "utf8");
let n = 0;
const ok = name => { n++; console.log("ok    " + name); };

// ---- the repository itself
assert.deepEqual(publicProblems(root), [], "the public keys in the app and the server differ. Run: node tools/signing/owner_keys.mjs restore");
for (const p of PLACES) { const k = readPlace(root, p); if (k) assert.equal(createPublicKey({ key: Buffer.from(k, "base64"), format: "der", type: "spki" }).asymmetricKeyDetails.namedCurve, "prime256v1", p.file); }
ok("the app, wrangler.toml and public-keys.json have the same public keys");
if (/^refs\/tags\/v/.test(process.env.GITHUB_REF || "")) {
  assert.ok(readPublic(root).serial > 0, "a release needs the signing keys: an app without them could never be updated. Run: node tools/signing/owner_keys.mjs make");
  ok("this release tag has its keys");
}
assert.equal(KEY_DIR, "C:" + "\\" + "keys"); ok("the key folder is C:\\keys");

if (process.platform !== "win32") console.log("skip  the key tool needs Windows");
else {
  const tmp = realpathSync.native(mkdtempSync(join(tmpdir(), "sb-signkeys-"))),   // the long name: the tool compares real paths (a CI temp folder is RUNNER~1)
    PASS = "열쇠 시험 correct horse 42", secrets = new Set([PASS, Buffer.from(PASS).toString("base64")]);
  try {
    const copy = name => {   // the tool and the files it changes, as before the first key
      const repo = join(tmp, name);
      for (const f of ["tools/signing", "tools/flags", "tools/compat", "server/license-worker/src/compat_schema.js", ...new Set(PLACES.map(p => p.file))]) { mkdirSync(dirname(join(repo, f)), { recursive: true }); cpSync(join(root, f), join(repo, f), { recursive: true }); }
      for (const p of PLACES) writeFileSync(join(repo, p.file), read(join(repo, p.file)).replace(p.re, () => p.put("")));
      writeFileSync(join(repo, PUBLIC_FILE), JSON.stringify({ serial: 0, compat: "", flags: "", update: "", next: "", chain: [] }, null, 2) + "\n");
      return repo;
    };
    let shown = "";
    // Loaded before the tool: the drive question gets the lists of SB_TEST_DRIVES (one after the other, the last one again
    // and again; null: Windows does not answer), the cloud question those of SB_TEST_CLOUDS, a write to a path with SB_TEST_FAIL[0] in it fails, C:\keys is out of reach.
    const hook = join(tmp, "hook.mjs");
    writeFileSync(hook, `import cp from "node:child_process"; import fs from "node:fs"; import { syncBuiltinESMExports } from "node:module";
const lists = JSON.parse(process.env.SB_TEST_DRIVES || "[null]"), clouds = JSON.parse(process.env.SB_TEST_CLOUDS || "[[]]"), [part, code] = JSON.parse(process.env.SB_TEST_FAIL || "[]"), exec = cp.execFileSync, write = fs.writeSync, bad = new Set();
cp.execFileSync = (f, a, o) => { if (a.some(x => String(x).includes("OneDrive\\\\Accounts"))) return Buffer.from(JSON.stringify(clouds.length > 1 ? clouds.shift() : clouds[0])).toString("base64"); if (!a.some(x => String(x).includes("Get-Partition"))) return exec(f, a, o); const l = lists.length > 1 ? lists.shift() : lists[0]; if (!l) throw new Error("no answer"); return Buffer.from(JSON.stringify(l)).toString("base64"); };
for (const k of ["existsSync", "openSync", "mkdirSync", "readdirSync", "readFileSync", "renameSync", "statSync"]) { const was = fs[k]; fs[k] = (p, ...a) => { if (/^c:[\\\\/]+keys([\\\\/]|$)/i.test(String(p))) { console.error("REAL KEY FOLDER"); process.exit(99); } const r = was(p, ...a); if (k === "openSync") { if (part && String(p).includes(part)) bad.add(r); else bad.delete(r); } return r; }; }
fs.writeSync = (fd, ...a) => { if (bad.has(fd)) throw Object.assign(new Error(code), { code }); return write(fd, ...a); };
syncBuiltinESMExports();`);
    const run = (repo, args, lines = [], code = 0, says = "", env = {}) => {
      const r = spawnSync(process.execPath, ["--import", pathToFileURL(hook).href, join(repo, "tools/signing/owner_keys.mjs"), ...args], { cwd: tmp, encoding: "utf8", input: lines.join("\n") + "\n", env: { ...process.env, SB_KEY_DIR: "", SB_REHEARSAL: "1", ...env } }), text = r.stdout + r.stderr;
      shown += text;
      assert.equal(r.status, code, args.join(" ") + "\n" + text); assert.ok(text.includes(says), `wanted "${says}" in:\n${text}`); assert.ok(!/\n\s+at /.test(text), "a stack was shown");
      return text;
    };
    const snap = repo => PLACES.map(p => readPlace(repo, p)).concat(read(join(repo, PUBLIC_FILE)));
    const backups = d => readdirSync(d).filter(f => f.endsWith(".sbkeys")).sort();
    const pems = dir => NAMES.map(k => loadPrivateKey(k, workFile(k, dir)));
    const remember = dir => { for (const k of pems(dir)) { const d = k.export({ format: "jwk" }).d; secrets.add(d); secrets.add(Buffer.from(d, "base64url").toString("hex")); secrets.add(k.export({ type: "pkcs8", format: "der" }).toString("base64")); } };

    const repo = copy("repo"), keys = join(tmp, "keys"), usb = join(tmp, "usb"), none = snap(repo);
    mkdirSync(usb);
    // ---- refused: nothing is made
    mkdirSync(join(repo, ".git")); mkdirSync(join(tmp, "OneDrive - Test"));
    for (const d of ["keys", "C:keys", "\\\\server\\share", join(repo, "sub"), join(tmp, "OneDrive - Test", "keys")]) run(repo, ["make", "--dir", d, "--to", usb], [PASS, PASS], 1);
    run(repo, ["make", "--dir", keys, "--to", join(tmp, "OneDrive - Test")], [PASS, PASS], 1, "둘 수 없어요");
    run(repo, ["make", "--dir"], [], 1); run(repo, ["make", "extra"], [], 1); run(repo, ["nothing"], [], 1);
    run(repo, ["make", "--dir", keys, "--to", usb], ["short", "short", "aaaaaaaaaaaaaaaa", PASS, PASS + "x"], 1, "암호를 정하지 못했어요");
    assert.deepEqual([snap(repo), existsSync(keys), readdirSync(usb)], [none, false, []]); assert.match(refuseFolder(join(root, "keys")), /git/);
    ok("a relative, network, repository or cloud folder, a short or mistyped passphrase: nothing is made");

    // ---- all keys at once
    run(repo, ["make", "--dir", keys, "--to", usb], [PASS, PASS], 0, "끝났어요");
    remember(keys);
    const pub = readPublic(repo), one = join(usb, backups(usb)[0]);
    assert.deepEqual([publicProblems(repo), pub.serial, new Set([pub.compat, pub.flags, pub.update, pub.next]).size], [[], 1, 4]);
    assert.deepEqual(pems(keys).map(spkiOf), NAMES.map(k => pub[k]));
    assert.deepEqual(readdirSync(keys).sort(), NAMES.map(k => `systemboost-${k}-private.key.json`).sort(), "three working copies; the spare is not among them");
    const b = JSON.parse(read(one));
    assert.ok(readdirSync(usb).some(f => /복구 방법.*\.txt$/.test(f)) && !read(one).includes("PRIVATE") && b.kdf.N === 131072 && b.public.next === pub.next);
    for (const f of readdirSync(keys)) for (const s of secrets) assert.ok(!read(join(keys, f)).includes(s), "a plain key on the disk");
    const acl = spawnSync("icacls.exe", [workFile("update", keys)], { encoding: "latin1" }).stdout;
    assert.ok(!/Everyone|S-1-1-0|Authenticated Users|BUILTIN\\Users/i.test(acl), acl);
    ok("make: three working copies, one encrypted backup with the spare, a note, and the public halves on both sides");
    const was = snap(repo), files = NAMES.map(k => read(workFile(k, keys)));
    run(repo, ["make", "--dir", keys, "--to", usb], [PASS, PASS], 1, "이미 열쇠가 있어요");
    run(copy("repo-empty"), ["make", "--dir", keys, "--to", usb], [PASS, PASS], 1, "이미 열쇠가 있어요");
    assert.deepEqual([snap(repo), NAMES.map(k => read(workFile(k, keys))), backups(usb).length], [was, files, 1]);
    ok("make again: refused by the files in the repository and by the keys in the folder, nothing overwritten");
    run(repo, ["check", "--dir", keys, "--backup", usb], [PASS], 0, "모두 정상이에요");

    // ---- one side only: the first check of this file, and restore repairs it
    for (const p of PLACES) {
      const f = join(repo, p.file), t = read(f);
      writeFileSync(f, t.replace(p.re, () => p.put("")));
      assert.equal(publicProblems(repo).length, 1, p.file + " " + p.key + " alone is noticed");
      run(repo, ["restore", "--dir", keys, "--backup", one], [PASS], 0, "복구가 끝났어요"); assert.deepEqual(snap(repo), was);
    }
    ok("a public key missing on one side is noticed, whichever side, and put back from the backup");

    // ---- another PC, a wrong passphrase, a damaged backup
    const pc2 = join(tmp, "pc2");
    run(repo, ["restore", "--dir", pc2, "--backup", usb], ["열쇠 시험 correct horse 43"], 1, "암호가 틀렸거나"); assert.equal(existsSync(pc2), false);
    for (const [k, v] of [["serial", 9], ["chain", []], ["data", b.data.slice(0, -8) + "AAAAAAA="], ["public", { ...b.public, update: b.public.next }]]) {
      const bad = join(tmp, "bad.sbkeys"); writeFileSync(bad, JSON.stringify({ ...b, [k]: v }));
      run(repo, ["restore", "--dir", pc2, "--backup", bad], [PASS], 1); assert.equal(existsSync(pc2), false, k);
    }
    writeFileSync(join(tmp, "junk.sbkeys"), "{"); run(repo, ["restore", "--dir", pc2, "--backup", join(tmp, "junk.sbkeys")], [PASS], 1, "읽을 수 없어요");
    run(repo, ["restore", "--dir", pc2, "--backup", usb], [" " + PASS.normalize("NFD") + " "], 0);
    assert.deepEqual(pems(pc2).map(spkiOf), NAMES.map(k => pub[k]), "the same keys on the other PC");
    ok("restore on an empty PC gives the same keys; a wrong passphrase or a changed backup gives nothing");
    // a working copy from another PC or user, or the file of another key under this name
    const f = workFile("update", pc2), o = JSON.parse(read(f)), blob = Buffer.from(o.data, "base64");
    blob[blob.length >> 1] ^= 1; writeFileSync(f, JSON.stringify({ ...o, data: blob.toString("base64") }));
    assert.throws(() => loadPrivateKey("update", f), /another Windows user or on another PC/);
    writeFileSync(f, read(workFile("flags", pc2))); assert.throws(() => loadPrivateKey("update", f), /holds the flags key/);
    writeFileSync(f, JSON.stringify({ ...JSON.parse(read(workFile("flags", pc2))), name: "update" })); assert.throws(() => loadPrivateKey("update", f));
    run(repo, ["check", "--dir", pc2], ["N"], 1, "열리지 않아요");
    run(repo, ["restore", "--dir", pc2, "--backup", usb], [PASS, "N"], 1, "바꾸지 않았어요");
    run(repo, ["restore", "--dir", pc2, "--backup", usb], [PASS, "Y"], 0); assert.equal(spkiOf(loadPrivateKey("update", f)), pub.update); assert.equal(readdirSync(join(pc2, "old")).length, 1);
    ok("a key file that does not open here is named, kept in old, and replaced from the backup");

    // ---- cut off half way: after the backup, and after the first working copy
    const half = copy("repo-half"), kh = join(tmp, "keys-half"), uh = join(tmp, "usb-half"); mkdirSync(uh);
    run(half, ["make", "--dir", kh, "--to", uh], [PASS, PASS]); remember(kh);
    const done = snap(half); rmSync(workFile("flags", kh)); rmSync(workFile("update", kh));
    for (const p of PLACES) writeFileSync(join(half, p.file), read(join(half, p.file)).replace(p.re, () => p.put("")));
    writeFileSync(join(half, PUBLIC_FILE), none.at(-1));
    run(half, ["make", "--dir", kh, "--to", uh], [PASS, PASS], 1, "복구");
    run(half, ["restore", "--dir", kh, "--backup", uh], [PASS]); assert.deepEqual([snap(half), pems(kh).map(spkiOf)], [done, NAMES.map(k => readPublic(half)[k])]);
    run(repo, ["restore", "--dir", keys, "--backup", uh], [PASS], 1, "지금 프로그램이 쓰는 열쇠의 것이 아니에요"); assert.deepEqual(snap(repo), was);
    ok("a run that was cut off is finished by restore; the backup of other keys is refused");

    // ---- the update key leaked: the spare takes over
    const first = { ...pub, old: loadPrivateKey("update", workFile("update", keys)) };
    run(repo, ["replace", "--which", "update", "--dir", keys, "--backup", one, "--to", usb], [PASS, "N"], 1, "바꾸지 않았어요"); assert.deepEqual(snap(repo), was);
    run(repo, ["replace", "--which", "update", "--dir", keys, "--backup", one, "--to", usb], [PASS, "Y"]); remember(keys);
    const second = readPublic(repo);
    assert.deepEqual([second.serial, second.update, second.compat, second.flags, publicProblems(repo)], [2, first.next, first.compat, first.flags, []]);
    assert.ok(second.next !== first.next && second.next !== first.update && backups(usb).length === 2 && readdirSync(join(keys, "old")).length === 1);
    run(repo, ["restore", "--dir", keys, "--backup", one], [PASS], 1, "더 오래된 백업");
    run(repo, ["replace", "--which", "flags", "--dir", keys, "--backup", one], [PASS], 1, "지금 쓰는 열쇠의 백업이 아니에요");
    ok("replace update: the spare becomes the key, a new spare and a new backup; the old backup cannot undo it");
    run(repo, ["replace", "--which", "update", "--dir", keys, "--backup", usb, "--to", usb], [PASS, "Y"]); remember(keys);
    run(repo, ["backup", "--dir", keys, "--to", usb], ["Y", PASS + " new", PASS + " new"]);
    run(repo, ["replace", "--which", "update", "--dir", keys, "--backup", usb, "--to", usb], [PASS + " new", "Y"]); remember(keys);
    const last = readPublic(repo), key = loadPrivateKey("update", workFile("update", keys));
    const text = sealManifest({ version: "0.9.9", channel: "win", minVersion: "0.8.14", files: [] }, key, last.chain);
    assert.ok(openManifest(text, [first.update, first.next]), "an app from before all of that still follows the chain");
    assert.ok(openManifest(text, ["", first.next]), "also when the first key is retired there");
    assert.equal(openManifest(sealManifest({ version: "0.9.9", channel: "win", minVersion: "0.8.14", files: [] }, first.old, last.chain), [last.update, last.next]), null, "the leaked key signs nothing for the new app");
    const other = generateKeyPairSync("ec", { namedCurve: "P-256" }).privateKey;
    assert.equal(openManifest(sealManifest({ version: "0.9.9", channel: "win", minVersion: "0.8.14", files: [] }, other, last.chain), [first.update, first.next]), null);
    ok("three changes later the first app still accepts the newest key; the old key and a stranger's do not work");
    // every name of the next two minutes is taken already (two changes within one second once stopped here)
    const taken = join(tmp, "usb-taken"), older = read(one); mkdirSync(taken);
    for (let i = 0; i < 120; i++) writeFileSync(join(taken, `SystemBoost 열쇠 백업 ${new Date(Date.now() + 9 * 36e5 + i * 1000).toISOString().replace("T", " ").slice(0, 19).replace(/:/g, "-")}.sbkeys`), older);
    run(repo, ["replace", "--which", "flags", "--dir", keys, "--backup", usb, "--to", taken], [PASS + " new", "Y"]);
    assert.ok(backups(taken).filter(f => read(join(taken, f)) === older).length === 120 && backups(taken).filter(f => / \(2\)\.sbkeys$/.test(f)).length === 1, "a name of its own, nothing overwritten");
    assert.ok(readPublic(repo).flags !== last.flags && readPublic(repo).update === last.update && !publicProblems(repo).length);
    run(repo, ["check", "--dir", keys, "--backup", taken], [PASS + " new"], 0, "모두 정상이에요");
    ok("replace flags: only that key changes; a backup never takes the name of another one");

    // ---- the owner at the window: the USB drives as a list. Made-up drives whose roots are throwaway folders
    {
      const pc = join(tmp, "internal"), s1 = join(tmp, "stick1"), s2 = join(tmp, "stick2"), g = join(tmp, "cloud"), win = { root: tmp, bus: "NVMe", system: true, fs: "NTFS", id: "0" };
      for (const d of [pc, s1, s2, g]) mkdirSync(d);
      const drive = (root, bus, name, more = {}) => ({ root, bus, system: false, name, device: "Maker", size: 2 ** 40, free: 5 * 2 ** 30, fs: "exFAT", id: root + bus, ...more });
      const E = drive(pc, "NVMe", "안쪽"), G = { root: g, bus: "", type: "Fixed" }, A = drive(s1, "USB", "내 USB"), B = drive(s2, "USB", ""), LOCKED = drive(join(tmp, "locked"), "USB", "", { fs: "" });
      const on = (...lists) => ({ SB_REHEARSAL: "", SB_TEST_DRIVES: JSON.stringify(lists) }), all = [win, E, G, LOCKED, A, B];
      const r1 = copy("repo-ui"), k1 = join(tmp, "keys-ui"), mine = d => [existsSync(k1), backups(d).length];
      const before = snap(r1);
      // which drives are offered, and why the others are not
      let t = run(r1, ["make", "--dir", k1], ["E", "ㄷ", "9", "0", "1", PASS, PASS], 0, "끝났어요", on(all)); remember(k1);
      assert.ok(t.includes(`  1. ${s1}  내 USB [Maker]  전체 1.0TB, 남은 공간 5.0GB\n  2. ${s2}  (이름 없음)`) && t.includes("  3. 다시 찾기"), t);
      for (const [d, why] of [[win, "Windows가 들어"], [E, "PC 안에 들어 있는 디스크"], [G, "클라우드이거나"], [LOCKED, "잠겨 있거나"]]) assert.ok(t.includes(`  - ${d.root} `) && t.split("\n").some(l => l.startsWith(`  - ${d.root} `) && l.includes(why)), why);
      assert.equal(t.split("까지의 번호로 골라 주세요").length, 5); assert.deepEqual(mine(s1), [true, 1]);
      for (const step of ['.sbkeys" 파일을 다른 USB에도 복사하고', "다시 꽂으세요", "'3. 점검'을 고르고"]) assert.ok(t.indexOf(step) > t.indexOf("끝났어요"), step);
      assert.ok(!/예: ?E/.test(t + read(join(s1, readdirSync(s1).find(f => f.endsWith(".txt"))))), "no example letter");
      ok("make lists the USB drives with name and size, says why the others are missing, and ends with three steps");

      // asks before new keys on a stick that has a backup; ㅛ and ㅜ are Y and N
      const r2 = copy("repo-ui2"), k2 = join(tmp, "keys-ui2");
      for (const no of ["N", "ㅜ", "\u116e", "아니요"]) { run(r2, ["make", "--dir", k2], ["1", "?", no], 1, "'2. 복구'를 고르세요", on(all)); assert.deepEqual([existsSync(k2), backups(s1).length], [false, 1]); }
      assert.match(run(r2, ["make", "--dir", k2], ["1", "?", "N"], 1, "이미 열쇠 백업이 있어요", on(all)), /한\/영/);
      run(r2, ["make", "--dir", k2], ["1", "ㅛ", PASS, PASS], 0, "끝났어요", on(all)); remember(k2); assert.equal(backups(s1).length, 2);
      ok("make asks before it adds new keys beside a backup; Y and N work with the keyboard in Korean");

      // restore takes the backup of this program's keys, not the newest; damaged files beside it do not matter
      const p1 = readPublic(r1), [first1] = backups(s1).filter(f => JSON.parse(read(join(s1, f))).public.update === p1.update), good = read(join(s1, first1));
      writeFileSync(join(s1, "SystemBoost 열쇠 백업 깨짐.sbkeys"), "{"); mkdirSync(join(s1, "폴더.sbkeys"));
      const half = JSON.parse(good); half.made = "2099-01-01T00:00:00.000Z"; half.data = half.data.slice(0, -8) + "AAAAAAA="; writeFileSync(join(s1, "SystemBoost 열쇠 백업 반쪽.sbkeys"), JSON.stringify(half));
      const k3 = join(tmp, "keys-ui3");
      t = run(r1, ["restore", "--dir", k3], ["1", PASS], 0, "복구가 끝났어요", on(all));
      assert.ok(t.includes("읽을 수 없는 백업 파일은 건너뛰었어요") && t.includes("깨짐") && t.includes("폴더.sbkeys") && /열리지 않는 백업 파일은 건너뛰었어요[^]*반쪽[^]*대신 이 파일을 열었어요/.test(t), t);
      assert.deepEqual(pems(k3).map(spkiOf), NAMES.map(k => p1[k]));
      run(r1, ["restore", "--dir", join(tmp, "keys-x"), "--backup", s1], [PASS + "x"], 1, "암호가 틀렸거나"); assert.equal(existsSync(join(tmp, "keys-x")), false);
      rmSync(join(s1, "SystemBoost 열쇠 백업 반쪽.sbkeys"));
      t = run(r1, ["restore", "--dir", join(tmp, "keys-ui4")], ["1", PASS], 0, "맞는 백업이라 이것을 골랐어요", on(all)); assert.ok(t.includes(first1));
      writeFileSync(join(s2, "x.sbkeys"), "junk");   // a stick with nothing usable: told, and the list again; then a file dropped on the window
      t = run(r1, ["restore", "--dir", join(tmp, "keys-ui5")], ["2", "1", PASS], 0, "쓸 수 있는 백업 파일이 없어요", on(all));
      run(r1, ["restore", "--dir", join(tmp, "keys-ui5")], [`"${join(s1, first1)}"`, PASS], 0, "복구가 끝났어요", on(all)); rmSync(join(s2, "x.sbkeys"));
      ok("restore skips damaged backups and says so, and takes the one that fits the program rather than the newest");

      // a change that was cut off after its backup: the fitting backup is still the one, the newer one is named
      const cut = JSON.parse(read(join(s1, backups(s1)[0]))), r3 = copy("repo-ui3"), k6 = join(tmp, "keys-ui6"), s3 = join(tmp, "stick3"); mkdirSync(s3); assert.ok(cut);
      const C = drive(s3, "USB", "셋째");
      run(r3, ["make", "--dir", k6], ["1", PASS, PASS], 0, "끝났어요", on([C])); remember(k6);
      const p3 = readPublic(r3), s3was = snap(r3);
      run(r3, ["replace", "--which", "update", "--dir", k6], ["1", PASS, "1", "Y"], 0, "바꿨어요", on([C])); remember(k6);
      for (const [i, p] of PLACES.entries()) writeFileSync(join(r3, p.file), read(join(r3, p.file)).replace(p.re, () => p.put(s3was[i])));
      writeFileSync(join(r3, PUBLIC_FILE), s3was.at(-1));   // as if it had stopped before the public halves
      t = run(r3, ["restore", "--dir", k6], ["1", PASS, "Y"], 0, "이어서 할 수 있어요", on([C])); assert.deepEqual([snap(r3), pems(k6).map(spkiOf)], [s3was, NAMES.map(k => p3[k])]);
      const newest = backups(s3).map(f => join(s3, f)).find(f => JSON.parse(read(f)).serial === 2);
      run(r3, ["restore", "--dir", k6], ["3", `"${newest}"`, PASS, "Y"], 0, "복구가 끝났어요", on([C])); assert.equal(readPublic(r3).serial, 2); assert.deepEqual(publicProblems(r3), []);
      ok("a replacement cut off after its backup: restore keeps the program's keys, or finishes with the newer file");

      // no USB: look again, or later with a warning and never "done"
      const r4 = copy("repo-ui4"), k7 = join(tmp, "keys-ui7"), wait = join(k7, "USB로 옮길 백업"), s4 = join(tmp, "stick4"); mkdirSync(s4);
      const D = drive(s4, "USB", "넷째");
      run(r4, ["make", "--dir", k7], ["1", "1", "1", "short", "short", "short"], 1, "USB로 연결된 저장 장치가 없어요", on([win, E, G], null, [win, E, G, D])); assert.equal(existsSync(k7), false);
      t = run(r4, ["make", "--dir", k7], ["2", "N", "2", "Y", PASS, PASS], 2, "아직 끝나지 않았어요", on([win, E, G])); remember(k7);
      assert.ok(t.includes("[주의] 하나뿐인 백업이") && !t.includes("끝났어요. 이제") && backups(wait).length === 1, t);
      ok("without a USB drive: look again, or a backup on this PC that ends with a warning and an exit code");

      // check: warns while the backup is only on this PC; reads the stick from the list
      for (const [lines, e] of [[["N"], on([win])], [["Y", "2", PASS], on([win])], [["Y", `"${wait}"`, PASS], on([win, D])]]) { t = run(r4, ["check", "--dir", k7], lines, 1, "USB나 클라우드에 백업이 있는지 확인되지 않았어요", e); assert.ok(!t.includes("모두 정상") && t.includes("[주의] 백업 파일이 이 PC 안에")); }
      const b4 = backups(wait)[0]; cpSync(join(wait, b4), join(pc, b4));
      run(r4, ["check", "--dir", k7, "--backup", pc], [PASS], 1, "이 PC 안에 있어요", on([win, E, D]));
      cpSync(join(wait, b4), join(s4, b4));
      run(r4, ["check", "--dir", k7], ["Y", "1", PASS], 0, "이 PC 안의 백업 파일은 지워 주세요", on([win, E, G, D]));
      rmSync(wait, { recursive: true });
      run(r4, ["check", "--dir", k7], ["ㅛ", "1", PASS], 0, "모두 정상이에요", on([win, E, G, D]));
      t = run(r4, ["check", "--dir", k7], ["ㅜ"], 0, "백업은 이번에 확인하지 않았어요", on([win])); assert.ok(!t.includes("모두 정상"));
      run(r4, ["check", "--dir", k7], ["Y", "1", PASS], 1, "오래된 백업", on([C]));   // a stick with the backup of other keys
      ok("check warns while the only backup is on this PC, and opens the one on a chosen USB drive");

      // --to: never the system disk, a cloud or an unknown drive; an internal disk ends with the warning
      const r5 = copy("repo-ui5"), k8 = join(tmp, "keys-ui8"), to = (d, code, says, e) => run(r5, ["make", "--dir", k8, "--to", d], [PASS, PASS], code, says, e);
      to(join(tmp, "other"), 1, "Windows가 들어 있는", on(all)); to(g, 1, "클라우드이거나", on(all)); to(pc, 1, "연결된 디스크가 아니에요", on([A])); to(pc, 1, "확인할 수 없어요", on(null));
      // gone, or another disk behind the letter, right before writing
      const ui = (says, e, code = 1) => { run(r5, ["make", "--dir", k8], ["1", PASS, PASS], code, says, e); };
      const N = join(tmp, "stick5"), F = drive(N, "USB", "새"); mkdirSync(N);
      for (const now of [[win], [win, { ...F, bus: "NVMe" }], [win, { ...F, id: "another" }], [win, { ...F, system: true }], null]) ui("빠졌거나 다른 장치로", on([win, F], now));
      // full, locked, pulled out while writing: plain words, no half file, nothing changed
      for (const [code, says] of [["ENOSPC", "가득 찼어요"], ["EPERM", "쓸 수 없게 막혀"], ["EROFS", "쓸 수 없게 막혀"], ["EIO", "연결이 끊긴"]]) {
        const e = { ...on([win, F]), SB_TEST_FAIL: JSON.stringify([".sbkeys.writing", code]) };
        assert.ok(!run(r5, ["make", "--dir", k8], ["1", PASS, PASS], 1, says, e).includes(code));
      }
      assert.ok(run(r5, ["make", "--dir", k8], ["1", PASS, PASS], 1, "빠졌거나", { ...on([win, F], [win, F], [win]), SB_TEST_FAIL: JSON.stringify([".sbkeys.writing", "ENOENT"]) }));
      assert.deepEqual([snap(r5), existsSync(k8), readdirSync(N)], [before, false, []]);
      run(r5, ["make", "--dir", k8], ["1", PASS, PASS], 0, "메모 파일은 만들지 못했어요", { ...on([win, F]), SB_TEST_FAIL: JSON.stringify([".txt.writing", "ENOSPC"]) }); remember(k8); assert.equal(readdirSync(N).length, 1);
      const k9 = join(tmp, "keys-ui9"); t = run(copy("repo-ui6"), ["make", "--dir", k9, "--to", pc], ["Y", PASS, PASS], 2, "아직 끝나지 않았어요", on(all)); remember(k9);
      ok("--to refuses system and cloud drives; a drive that is gone, swapped, full or locked is explained and nothing changes");
    }

    // ---- no USB at all: the OneDrive or Google Drive folder, with a longer passphrase, and done
    {
      const od = join(tmp, "OneDrive"), gd = join(tmp, "gdrive", "내 드라이브"), win = { root: tmp, bus: "NVMe", system: true, fs: "NTFS", id: "0" }, G = { root: join(tmp, "gdrive"), bus: "", type: "Fixed" };
      mkdirSync(od); mkdirSync(gd, { recursive: true });
      const C = [{ kind: "onedrive", folder: od, business: false }, { kind: "gdrive", folder: gd }];
      const on = (clouds, ...lists) => ({ SB_REHEARSAL: "", SB_TEST_DRIVES: JSON.stringify(lists.length ? lists : [[win, G]]), SB_TEST_CLOUDS: JSON.stringify(clouds) });
      const LONG = PASS + " 구름 위 열쇠", SHORT = "twelve chars";   // 16 or more; 12
      const r6 = copy("repo-cloud"), k10 = join(tmp, "keys-cloud"), box = join(od, "SystemBoost 열쇠 백업");
      let t = run(r6, ["make", "--dir", k10], ["2", SHORT, LONG, LONG], 0, "끝났어요", on([C]));
      remember(k10); secrets.add(LONG); secrets.add(SHORT);
      assert.ok(t.includes(`  2. USB 없이 OneDrive에 두기(인터넷에 동기화돼요): ${box}`) && t.includes(`  3. USB 없이 구글 드라이브에 두기(인터넷에 동기화돼요): ${join(gd, "SystemBoost 열쇠 백업")}`), t);
      assert.ok(t.includes("이 암호가 유일한 잠금장치") && t.includes("16글자 이상으로 정해 주세요") && t.includes("종이에 적어") && t.includes("다시는 업데이트를 받을 수 없어요") && t.includes(`백업 파일: ${box}`), t);
      assert.ok(!t.includes("아직 끝나지 않았어요") && !t.includes("[주의]") && backups(box).length === 1 && readdirSync(box).some(f => f.endsWith(".txt")));
      assert.ok(!read(join(box, readdirSync(box).find(f => f.endsWith(".txt")))).includes("클라우드(OneDrive"), "the note does not forbid where it is");
      for (const f of readdirSync(box)) for (const s of secrets) assert.ok(!read(join(box, f)).includes(s), "a secret in the cloud folder");
      ok("make without USB: the OneDrive folder, a 16-character passphrase, the backup checked, done with what it means");
      // check and restore find it there; the USB stays a choice
      run(r6, ["check", "--dir", k10], ["Y", "2", LONG], 0, "모두 정상이에요", on([C]));
      run(r6, ["check", "--dir", k10], ["Y", `"${backups(box).map(f => join(box, f))[0]}"`, LONG], 0, "모두 정상이에요", on([C]));
      const k11 = join(tmp, "keys-cloud2");
      t = run(r6, ["restore", "--dir", k11], ["2", LONG], 0, "복구가 끝났어요", on([C])); assert.ok(!t.includes("[주의]"));
      assert.deepEqual(pems(k11).map(spkiOf), NAMES.map(k => readPublic(r6)[k]));
      const s6 = join(tmp, "stick6"); mkdirSync(s6); const U = { root: s6, bus: "USB", system: false, name: "U", size: 1, free: 1, fs: "exFAT", id: "u6" };
      t = run(r6, ["replace", "--which", "flags", "--dir", k10], ["3", LONG, "1", "Y"], 0, "바꿨어요", on([C], [win, U, G])); remember(k10);
      assert.ok(t.includes("1. " + s6) && t.includes("OneDrive에 있는 백업 쓰기") && backups(s6).length === 1);
      ok("check and restore open the cloud backup; a USB drive is still offered beside it");
      // Google Drive; gone before writing; a short passphrase carried into the cloud is renewed
      const r7 = copy("repo-cloud2"), k12 = join(tmp, "keys-cloud3");
      run(r7, ["make", "--dir", k12], ["3", LONG, LONG], 1, "로그아웃된 것 같아요", on([C, []]));
      assert.deepEqual([existsSync(k12), existsSync(join(gd, "SystemBoost 열쇠 백업"))], [false, false]);
      run(r7, ["make", "--dir", k12], ["3", LONG, LONG], 0, "구글 드라이브와 동기화돼서", on([C])); remember(k12);
      const s7 = join(tmp, "stick7"); mkdirSync(s7); const V = { ...U, root: s7, id: "u7" };
      run(r7, ["backup", "--dir", k12], ["Y", "1", SHORT, SHORT], 0, "새 백업이 끝났어요", on([[]], [win, V, G]));
      t = run(r7, ["replace", "--which", "compat", "--dir", k12], ["1", SHORT, "3", LONG, LONG, "Y"], 0, "바꿨어요", on([C], [win, V, G])); remember(k12);
      assert.ok(t.includes("짧아요. 새 백업에 쓸 암호를 새로 정해 주세요"), t);
      run(r7, ["check", "--dir", k12], ["Y", "2", LONG], 0, "모두 정상이에요", on([C], [win, G]));
      ok("Google Drive works the same; a cloud folder gone before writing changes nothing; a short passphrase is renewed for it");
      // --to still refuses a cloud folder
      run(copy("repo-cloud3"), ["make", "--dir", join(tmp, "keys-cloud4"), "--to", box], [LONG, LONG], 1, "클라우드", on([C]));
    }

    // ---- the two other signing tools read the working copies, and only the right one
    const list = join(tmp, "list.json"), sign = (tool, ...a) => spawnSync(process.execPath, [join(repo, tool), ...a], { cwd: tmp, encoding: "utf8" });
    cpSync(join(root, "app/SystemBoost.App/Assets/game-compat.json"), list);
    const before = read(list), ex = join(repo, "tools/flags/flags.example.json");
    let r = sign("tools/compat/sign_compat.mjs", "--in", list, "--out", join(tmp, "o.json"), "--key", workFile("compat", keys)); assert.equal(r.status, 0, r.stderr); shown += r.stdout;
    r = sign("tools/compat/sign_compat.mjs", "--in", list, "--out", join(tmp, "o.json"), "--bump", "--key", workFile("flags", keys)); assert.equal(r.status, 1); assert.match(r.stderr, /holds the flags key/);
    r = sign("tools/compat/sign_compat.mjs", "--in", list, "--out", join(tmp, "o.json"), "--bump", "--key", join(tmp, "none.json")); assert.equal(r.status, 1); assert.equal(read(list), before, "not bumped when nothing was signed");
    const set = { ...JSON.parse(read(ex)) }; delete set.expires; writeFileSync(join(tmp, "flags.json"), JSON.stringify(set));
    r = sign("tools/flags/sign_flags.mjs", join(tmp, "flags.json"), "--key", workFile("flags", keys)); assert.equal(r.status, 0, r.stderr); shown += r.stdout;
    r = sign("tools/flags/sign_flags.mjs", join(tmp, "flags.json"), "--key", workFile("update", keys)); assert.equal(r.status, 1);
    ok("sign_compat and sign_flags open their own key and no other");
    for (const s of secrets) assert.ok(!shown.includes(s), "a secret was printed");
    ok("nothing secret was printed in any run");
  } finally { rmSync(tmp, { recursive: true, force: true }); }
}
console.log(`${n} passed, 0 failed`);
