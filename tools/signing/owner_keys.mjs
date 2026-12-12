// The owner's one tool for the three signing keys (game list, feature switches, updates). Run on the owner's PC:
//
//   node tools/signing/owner_keys.mjs                 a menu in Korean
//   node tools/signing/owner_keys.mjs make            all keys at once, the encrypted backup, the public halves into the files
//                                     restore         working copies and public halves from a backup
//                                     check           are the keys here, do they open, do the files agree; opens a backup too
//                                     backup          a new backup when the old one (or its passphrase) is lost
//                                     replace         a new update, compat or flags key in place of a leaked or old one
//   options: --dir <folder> (default C:\keys)  --to <folder for the backup>  --backup <file>  --which update|compat|flags
//   Without --to the owner picks one of the drives that really are on USB, or, with no USB drive, the OneDrive or Google
//   Drive folder (drives.mjs; a longer passphrase there). --to is for experts and tests: never a cloud, network or system
//   drive (a system drive only with SB_REHEARSAL=1 and throwaway keys).
//
// Four key pairs (ECDSA P-256, from Node's generator, which Windows' own random generator seeds): compat, flags, update and
// the spare update key "next". The first three have a working copy for this Windows user (signing_key.mjs). The spare's
// private half is only in the backup, so whoever takes everything on this PC still does not have it.
// Backup: one file, scrypt (N 2^17, r 8, p 1) over the passphrase and AES-256-GCM; its public part is covered by the same
// check. Every change counts "serial" up; an older backup is never put over newer keys.
// Order: questions, then the backup (written and opened again), then the working copies, then the public halves. Cut off
// anywhere, `restore` with that backup finishes it. Among several, the one with the program's own public keys comes first. No key file is overwritten or deleted: a replaced one moves to <dir>\old.
// Nothing secret is printed, and nothing is sent anywhere. Tests: server/license-worker/test_sign_keys.mjs.
import { execFileSync } from "node:child_process";
import { createCipheriv, createDecipheriv, createPrivateKey, generateKeyPairSync, randomBytes, scryptSync } from "node:crypto";
import { closeSync, existsSync, fsyncSync, mkdirSync, openSync, readFileSync, readdirSync, realpathSync, renameSync, rmSync, statSync, writeFileSync, writeSync } from "node:fs";
import { basename, dirname, join, resolve } from "node:path";
import { createInterface } from "node:readline";
import { fileURLToPath } from "node:url";
import { describe, letter, listClouds, listDrives, whyNever, whyNotUsb } from "./drives.mjs";
import { KEY_DIR, KeyError, NAMES, PLACES, PUBLIC_FILE, keyId, loadPrivateKey, option, publicProblems, readPlace, readPublic, refuseFolder, sealWork, spkiOf, workFile } from "./signing_key.mjs";
import { vouch } from "./update_manifest.mjs";

const repo = resolve(dirname(fileURLToPath(import.meta.url)), "..", "..");
const ALL = [...NAMES, "next"], LABEL = { compat: "게임 호환성 목록 열쇠", flags: "기능 스위치 열쇠", update: "업데이트 열쇠", next: "예비 업데이트 열쇠" };
const BACKUP = "sb-key-backup-1", EXT = ".sbkeys", MIN_PASS = 12, CLOUD_PASS = 16, CLOUD_DIR = "SystemBoost 열쇠 백업", REHEARSAL = process.env.SB_REHEARSAL === "1";
const later = dir => join(dir, "USB로 옮길 백업");   // where a backup waits when there is no USB drive
const say = (s = "") => console.log(s);
class Stop extends Error { }
const stop = s => { throw new Stop(s); };
/** What a failed read or write means, in plain words. `what` is the drive or disk it happened on. */
function inWords(e, what) {
  const c = e?.code;
  if (c === "ENOSPC" || c === "EDQUOT") return `${what}에 남은 공간이 없어요(가득 찼어요). 필요 없는 파일을 지우거나 다른 USB를 쓰세요.`;
  if (["EACCES", "EPERM", "EROFS"].includes(c)) return `${what}에 쓸 수 없게 막혀 있어요. USB 옆면의 잠금 스위치, 암호 잠금, 백신 프로그램을 확인하거나 다른 USB를 쓰세요.`;
  if (c === "EBUSY") return `다른 프로그램이 ${what}의 파일을 쓰고 있어요. 열린 창을 닫고 다시 해 주세요.`;
  if (["ENOENT", "EIO", "ENXIO", "ENODEV", "EINVAL", "EBADF", "UNKNOWN"].includes(c)) return `${what}에서 파일을 읽거나 쓰지 못했어요. USB가 빠졌거나 연결이 끊긴 것 같아요. 다시 꽂고 해 보고, 또 그러면 다른 USB를 쓰세요.`;
  return "";
}

// ------------------------------------------------------------ questions (a window, or lines from a pipe in the tests)
const tty = process.stdin.isTTY === true;
let piped = null;
const nextLine = () => { piped ??= readFileSync(0, "utf8").split(/\r?\n/); return piped.length ? piped.shift() : stop("입력이 끝났어요."); };
async function ask(q) {
  if (!tty) { say(q); return nextLine().trim(); }
  const rl = createInterface({ input: process.stdin, output: process.stdout });
  try { return (await new Promise((ok, no) => { rl.question(q + " ", ok); rl.on("SIGINT", () => no(new Stop("닫았어요."))); })).trim(); } finally { rl.close(); }
}
// With the keyboard in Korean, Y and N come out as ㅛ and ㅜ. NFKC makes one form of every way Windows may send them.
const typed = s => s.normalize("NFKC").trim().toLowerCase();
const YES = ["y", "yes", "ㅛ", "네", "예", "응"].map(typed), NO = ["n", "no", "ㅜ", "아니요", "아니오", "아니"].map(typed);
async function yes(q) {
  for (;;) {
    const a = typed(await ask(q + " (Y/N)"));
    if (YES.includes(a)) return true;
    if (NO.includes(a)) return false;
    say("Y(네) 또는 N(아니요)을 입력하고 Enter를 누르세요. 다른 글자가 나오면 키보드의 한/영 키를 한 번 누르세요.");
  }
}
/** A numbered list; gives the value of the chosen line. With `paths`, a file dropped on the window is an answer too. */
async function choose(items, paths = false) {
  items.forEach(([text], i) => say(`  ${i + 1}. ${text}`));
  for (;;) {
    const line = await ask("번호를 입력하고 Enter:"), n = typed(line);
    if (/^\d{1,2}$/.test(n) && items[n - 1]) return items[n - 1][1];
    if (paths && /^"?[A-Za-z]:[\\/]/.test(line)) return { path: line };
    say(`1부터 ${items.length}까지의 번호로 골라 주세요. 드라이브 글자가 아니라 줄 맨 앞의 번호예요.`);
  }
}
/** Reads a line without showing anything of it, not even its length. */
async function askHidden(q) {
  if (!tty) { say(q); return nextLine(); }
  process.stdout.write(q + " ");
  return await new Promise((ok, no) => {
    const chars = [], end = f => { process.stdin.off("data", on); process.stdin.setRawMode(false); process.stdin.pause(); process.stdout.write("\n"); f(); };
    const on = d => {
      if (d.startsWith("\x1b")) return;   // arrow and function keys
      for (const c of d) {
        if (c === "\r" || c === "\n") return end(() => ok(chars.join("")));
        if (c === "\x03") return end(() => no(new Stop("닫았어요.")));
        if (c === "\b" || c === "\x7f") chars.pop(); else if (c >= " ") chars.push(c);
      }
    };
    process.stdin.setEncoding("utf8"); process.stdin.setRawMode(true); process.stdin.resume(); process.stdin.on("data", on);
  });
}
const clean = p => p.normalize("NFC").trim();   // the same passphrase from another keyboard or PC
async function newPassphrase(cloud) {
  const min = cloud ? CLOUD_PASS : MIN_PASS;
  say("암호를 정해 주세요. 백업 파일을 여는 암호예요(이 프로그램 말고는 아무도 몰라요. 잊으면 되찾을 방법이 없어요).");
  if (cloud) say(`  - 백업 파일이 인터넷(${cloud.label})에 올라가서 이 암호가 유일한 잠금장치예요. 그래서 더 길게 정해 주세요.`);
  say(`  - ${min}글자 이상. 서로 상관없는 낱말 네다섯 개를 이어 쓰면 길고 외우기 쉬워요. 다른 곳에서 쓰는 암호는 쓰지 마세요.`);
  say("  - 입력하는 동안 화면에는 아무것도 보이지 않아요. 정상이에요. 한/영 상태를 먼저 확인하세요.");
  for (let i = 0; i < 3; i++) {
    const a = clean(await askHidden("암호:"));
    if ([...a].length < min || new Set(a).size < 5) { say(`너무 짧거나 단순해요. ${min}글자 이상으로 정해 주세요.`); continue; }
    if (clean(await askHidden("한 번 더:")) === a) return a;
    say("두 번 입력한 암호가 달라요. 처음부터 다시 입력해 주세요.");
  }
  return stop("암호를 정하지 못했어요. 아무것도 만들지 않았어요.");
}

// ------------------------------------------------------------ files
/** Writes a new file and reads it back; never over one that is there. */
function writeNew(file, text) {
  const tmp = file + ".writing";
  const fd = openSync(tmp, "w", 0o600);
  try {
    try { writeSync(fd, text); fsyncSync(fd); } finally { closeSync(fd); }
    if (readFileSync(tmp, "utf8") !== text) stop(`${file}: 쓴 내용이 다시 읽히지 않아요. 디스크나 USB를 확인해 주세요.`);
    if (existsSync(file)) stop(`${file}: 이미 있는 파일이라 덮어쓰지 않았어요.`);
    renameSync(tmp, file);
  } catch (e) { try { rmSync(tmp, { force: true }); } catch { /* the drive is gone */ } throw e; }   // no half file on a full stick
}
const stamp = () => new Date(Date.now() + 9 * 36e5).toISOString().replace("T", " ").slice(0, 19).replace(/:/g, "-");
const fresh = () => generateKeyPairSync("ec", { namedCurve: "P-256" }).privateKey;
const publicsOf = set => Object.fromEntries(ALL.map(n => [n, spkiOf(set.keys[n])]));

// ------------------------------------------------------------ the backup
const KDF = { name: "scrypt", N: 131072, r: 8, p: 1 };
const derive = (pass, k) => scryptSync(Buffer.from(pass, "utf8"), Buffer.from(k.salt, "base64"), 32, { N: k.N, r: k.r, p: k.p, maxmem: 512 * 1024 * 1024 });
const head = b => Buffer.from(JSON.stringify([b.format, b.made, b.serial, ALL.map(n => b.public[n]), b.chain, b.kdf]), "utf8");
function sealBackup(set, pass) {
  const b = { format: BACKUP, made: new Date().toISOString(), serial: set.serial, public: publicsOf(set), chain: set.chain, kdf: { ...KDF, salt: randomBytes(16).toString("base64") }, cipher: "aes-256-gcm" };
  const iv = randomBytes(12), c = createCipheriv("aes-256-gcm", derive(pass, b.kdf), iv);
  c.setAAD(head(b));
  const plain = Buffer.from(JSON.stringify(Object.fromEntries(ALL.map(n => [n, set.keys[n].export({ type: "pkcs8", format: "der" }).toString("base64")]))), "utf8");
  return JSON.stringify({ ...b, iv: iv.toString("base64"), data: Buffer.concat([c.update(plain), c.final()]).toString("base64"), tag: c.getAuthTag().toString("base64") }, null, 1) + "\n";
}
function readBackup(file) {
  let b;
  try { b = JSON.parse(readFileSync(file, "utf8")); } catch { stop(`${file}: 열쇠 백업 파일로 읽을 수 없어요.`); }
  const k = b?.kdf;
  if (b?.format !== BACKUP || k?.name !== "scrypt" || !Number.isInteger(k.N) || k.N < 2 ** 15 || k.N > 2 ** 18 || k.r !== 8 || k.p !== 1 || !Number.isInteger(b.serial) || b.serial < 1 || typeof b.made !== "string" || ALL.some(n => typeof b.public?.[n] !== "string") || !Array.isArray(b.chain)) stop(`${file}: 열쇠 백업 파일이 아니거나 손상됐어요.`);
  return b;
}
function openBackup(b, pass) {
  const keys = {};
  try {
    const d = createDecipheriv("aes-256-gcm", derive(pass, b.kdf), Buffer.from(b.iv, "base64"), { authTagLength: 16 });
    d.setAAD(head(b)); d.setAuthTag(Buffer.from(b.tag, "base64"));
    const o = JSON.parse(Buffer.concat([d.update(Buffer.from(b.data, "base64")), d.final()]).toString("utf8"));
    for (const n of ALL) { keys[n] = createPrivateKey({ key: Buffer.from(o[n], "base64"), format: "der", type: "pkcs8" }); if (spkiOf(keys[n]) !== b.public[n]) throw 0; }
  } catch { stop("백업을 열지 못했어요. 암호가 틀렸거나(한/영, 대문자 확인) 파일이 손상됐어요. 아무것도 바꾸지 않았어요."); }   // no detail: it could show decrypted text
  return { serial: b.serial, chain: b.chain, keys };
}

// ------------------------------------------------------------ where the backup goes, and where it is found
/** The USB drives as a numbered list, why the others are not in it, and `extras` as further lines. */
async function usbMenu(title, extras, paths) {
  for (;;) {
    say(); say("USB를 찾는 중이에요...");
    const all = listDrives(), usb = (all || []).filter(d => !whyNotUsb(d)), rest = (all || []).filter(whyNotUsb);
    if (!all) say("드라이브 목록을 읽지 못했어요. '다시 찾기'를 골라 보세요.");
    else if (!usb.length) say("USB로 연결된 저장 장치가 없어요. USB를 꽂고 5초쯤 기다린 뒤 '다시 찾기'를 고르세요.");
    else say(title);
    if (rest.length) { say("목록에 나오지 않는 드라이브와 그 까닭:"); for (const d of rest) say(`  - ${letter(d)} ${whyNotUsb(d)}`); }
    say();
    const more = typeof extras === "function" ? extras() : extras;
    const got = await choose([...usb.map(d => [describe(d), d]), ["다시 찾기(USB를 지금 꽂았을 때)", "again"], ...more], paths);
    if (got !== "again") return got;
  }
}
/** The drive a path really is on (links and SUBST letters followed); undefined when it is on no drive of this PC. */
function driveOf(path) {
  const all = listDrives();
  if (!all) stop("드라이브 목록을 읽지 못해서 그곳이 USB인지 확인할 수 없어요. 아무것도 바꾸지 않았어요. 다시 해 주세요.");
  let at = resolve(path);
  while (!existsSync(at) && dirname(at) !== at) at = dirname(at);
  try { at = realpathSync.native(at); } catch { /* a drive without links, such as a cloud one */ }
  const under = d => (at + "\\").toLowerCase().startsWith(d.root.toLowerCase().replace(/\\*$/, "\\"));
  return all.filter(under).sort((a, b) => b.root.length - a.root.length)[0];
}
/** The cloud folder a path is in, if it is one of the two offered ones. */
function cloudOf(path) {
  let at = resolve(path);
  try { at = realpathSync.native(at); } catch { /* not there (yet) */ }
  const inside = c => (at + "\\").toLowerCase().startsWith(c.folder.toLowerCase().replace(/\\*$/, "\\"));
  return listClouds().find(inside);
}
/** {to, drive, cloud, usb}: a USB drive from the list or a cloud folder (usb: kept off this PC, true for both); or a folder
 *  on this PC for now (usb false); or the folder of --to. */
async function backupPlace(args, dir) {
  let to = option(args, "--to");
  if (to) {
    if (/^[A-Za-z]:?$/.test(to)) to = to[0].toUpperCase() + ":\\";
    const no = why => stop(`백업을 ${to} 에 둘 수 없어요: ${why}. 아무것도 만들지 않았어요.`), why = refuseFolder(to);
    if (why) no(why);
    if (REHEARSAL) return { to, usb: true };
    const drive = driveOf(to), never = whyNever(drive);
    if (never) no(never);
    return { to, drive, usb: !whyNotUsb(drive) };
  }
  for (;;) {
    const d = await usbMenu("백업 파일을 넣을 USB를 고르세요. USB가 없으면 OneDrive나 구글 드라이브에 둘 수도 있어요.",
      () => [...listClouds().map(c => [`USB 없이 ${c.label}에 두기(인터넷에 동기화돼요): ${join(c.folder, CLOUD_DIR)}`, { cloud: c }]), ["USB 백업은 나중에 하기(지금 USB가 없을 때)", "later"]]);
    if (d.cloud) return { to: join(d.cloud.folder, CLOUD_DIR), cloud: d.cloud, usb: true };
    if (d !== "later") {
      const why = refuseFolder(d.root);
      if (!why) return { to: d.root, drive: d, usb: true };
      say(`${letter(d)} 에는 백업을 둘 수 없어요: ${why}. 다른 USB를 골라 주세요.`); continue;
    }
    say("백업을 우선 이 PC 안에 만들어요. USB로 옮기기 전에 이 PC가 고장 나면 열쇠를 되찾을 방법이 없어요.");
    if (await yes("그래도 USB 백업을 나중에 할까요?")) return { to: later(dir), usb: false };
  }
}
const NOTE = (file, cloud) => `SystemBoost 열쇠 백업

이 ${cloud ? "폴더" : "USB"}의 "${file}" 파일에 SystemBoost의 서명 열쇠가 암호로 잠겨 들어 있습니다.
암호는 이 파일을 만들 때 직접 정한 것이고, 어디에도 적혀 있지 않습니다. 암호를 잊으면 아무도 열 수 없습니다.

언제 쓰나요
- PC를 바꾸거나 Windows를 다시 깔았을 때
- C:\\keys 폴더가 지워졌거나 열쇠 파일이 열리지 않을 때
- 업데이트 열쇠가 새어 나간 것 같아서 바꿀 때

되살리는 방법
1. ${cloud ? `새 PC에서도 ${cloud.label}에 로그인해서 이 폴더가 보이게 합니다.` : "이 USB를 꽂습니다."}
2. SystemBoost 작업 폴더에서 이 명령을 실행합니다(모르면 이 메모를 보여 주며 도움을 청하세요):
       node tools\\signing\\owner_keys.mjs restore
3. 화면에 나온 목록에서 ${cloud ? `${cloud.label}의 백업` : "이 USB"}의 번호를 고르고, 암호를 입력합니다.
4. 이 PC에서 쓸 열쇠가 C:\\keys 에 다시 만들어집니다. 백업 파일은 그대로 남습니다.

지켜 주세요
${cloud ? `- 이 폴더는 ${cloud.label}에 동기화됩니다. ${cloud.label} 계정의 비밀번호와 2단계 인증을 잘 지켜 주세요.
- 이 PC와 ${cloud.label} 계정을 둘 다 잃으면, 이미 설치된 앱은 다시는 업데이트를 받을 수 없습니다.
- 이 파일을 메일이나 메신저로 보내거나 다른 사람과 공유하지 마세요.
- 암호는 종이에 적어 두고, 이 폴더나 PC, 클라우드 어디에도 적지 마세요.` : `- 같은 파일을 USB 두 개에 넣어 서로 다른 곳에 두세요. 하나가 고장 나도 괜찮습니다.
- 이 파일을 메일, 메신저로 보내지 마세요.
- 암호를 USB와 같은 곳에 적어 두지 마세요.`}
- 백업 파일이 여러 개여도 지우지 마세요. 지금 프로그램과 맞는 것을 도구가 골라 줍니다.
`;
/** Step 1 of every change: the backup on the stick, opened again with the same passphrase. Gives the file's name. */
function saveBackup(set, pass, place) {
  const { to, drive, cloud } = place, what = cloud ? `${cloud.label} 폴더` : drive ? `${place.usb ? "USB" : "드라이브"}(${letter(drive)})` : to, same = "이 PC의 열쇠와 프로그램은 바꾸지 않았어요.";
  const text = sealBackup(set, pass);
  // Looked at again right before writing: the stick may be out, or its letter may belong to another disk now.
  const there = () => { if (cloud) return listClouds().some(c => c.folder === cloud.folder && existsSync(c.folder)); const d = drive && listDrives()?.find(x => x.root === drive.root); return !drive || (d && d.id === drive.id && d.bus === drive.bus && !whyNever(d) && !(place.usb && whyNotUsb(d))); };
  const gone = cloud ? `${what}를 다시 확인하지 못했어요. ${cloud.label}가 꺼졌거나 로그아웃된 것 같아요. ${same} ${cloud.label}를 켜고 처음부터 다시 해 주세요.`
    : `고른 ${what}를 다시 확인하지 못했어요. 빠졌거나 다른 장치로 바뀐 것 같아요. ${same} USB를 꽂고 처음부터 다시 해 주세요.`;
  if (!there()) stop(gone);
  try {
    if (!existsSync(to)) mkdirSync(to, { recursive: true });
    const at = stamp();
    let name = `SystemBoost 열쇠 백업 ${at}${EXT}`;
    for (let i = 2; existsSync(join(to, name)); i++) name = `SystemBoost 열쇠 백업 ${at} (${i})${EXT}`;   // two changes within one second
    const file = join(to, name);
    writeNew(file, text);
    const back = openBackup(readBackup(file), pass);
    if (ALL.some(n => spkiOf(back.keys[n]) !== spkiOf(set.keys[n]))) stop("백업을 다시 열어 보니 내용이 달라요. USB를 바꿔서 다시 해 주세요.");
    say(`백업을 만들고 다시 열어 확인했어요: ${file}`);
    const note = join(to, `SystemBoost 열쇠 복구 방법 ${stamp()}.txt`);
    try { if (!existsSync(note)) writeNew(note, "\uFEFF" + NOTE(name, cloud).replace(/\n/g, "\r\n")); }
    catch { say("  (복구 방법을 적은 메모 파일은 만들지 못했어요. 백업 파일은 괜찮아요.)"); }
    return file;
  } catch (e) {
    if (!there()) stop(gone);
    const words = inWords(e, what);
    if (words) stop(`백업을 만들지 못했어요. ${words} ${same}`);
    throw e;
  }
}
/** The backups in one folder: the readable ones, newest first, and the names of the others. */
function backupsIn(folder) {
  const good = [], bad = [];
  for (const n of readdirSync(folder)) {
    if (!n.toLowerCase().endsWith(EXT) || n.startsWith("._")) continue;
    try { good.push({ file: join(folder, n), b: readBackup(join(folder, n)) }); } catch { bad.push(n); }
  }
  return { good: good.sort((x, y) => x.b.made < y.b.made ? 1 : -1), bad };
}
const waiting = dir => [dir, later(dir)].filter(d => existsSync(d)).flatMap(d => { const { good, bad } = backupsIn(d); return [...good.map(g => g.file), ...bad.map(n => join(d, n))]; });

/** The backups to try, best first: {list: [{file, b}] of one key set, more: others that would be accepted too, usb: is it on a USB drive or in a cloud folder}. */
async function pickBackup(args, dir, now) {
  const given = option(args, "--backup");
  for (;;) {
    let f = given, usb = REHEARSAL;
    if (!f) {
      const here = existsSync(later(dir)) && backupsIn(later(dir)).good.length ? [[`이 PC에 남아 있는 백업 쓰기(${later(dir)})`, { path: later(dir) }]] : [];
      const clouds = () => listClouds().filter(c => existsSync(join(c.folder, CLOUD_DIR))).map(c => [`${c.label}에 있는 백업 쓰기(${join(c.folder, CLOUD_DIR)})`, { path: join(c.folder, CLOUD_DIR), away: true }]);
      const got = await usbMenu("백업이 있는 곳을 고르세요.", () => [...clouds(), ...here, ["다른 곳에 있는 백업 파일을 직접 고르기", "file"]], true);
      f = got === "file" ? await ask("백업 파일을 이 창에 끌어다 놓고 Enter:") : got.path ?? got.root;
      usb = got.root !== undefined || got.away === true;
    }
    f = f.replace(/^"|"$/g, "");
    if (/^[A-Za-z]:?\\?$/.test(f)) f = f[0] + ":\\";
    if (!given || !REHEARSAL) usb ||= existsSync(f) && (!!cloudOf(f) || !whyNotUsb(driveOf(f)));
    const no = s => given ? stop(s) : say(s);   // from the list: say it and show the list again
    let good, bad = [];
    try {
      if (!existsSync(f)) { no(`${f || "입력한 곳"}: 찾지 못했어요.`); continue; }
      if (statSync(f).isDirectory()) ({ good, bad } = backupsIn(f)); else good = [{ file: f, b: readBackup(f) }];
    } catch (e) { const s = e instanceof Stop ? e.message : inWords(e, f); if (!s) throw e; no(s); continue; }
    if (bad.length) { say("읽을 수 없는 백업 파일은 건너뛰었어요(손상된 것 같아요):"); for (const n of bad) say("  " + n); }
    if (!good.length) { no(bad.length ? `${f} 에 쓸 수 있는 백업 파일이 없어요. 다른 USB에 복사해 둔 백업을 써 주세요.` : `${f} 에 백업 파일(*${EXT})이 없어요. 폴더 안에 넣었다면 파일을 직접 골라 주세요.`); continue; }
    const first = good.find(g => sameSet(asPublic(g.b), now)) ?? good[0], list = good.filter(g => sameSet(asPublic(g.b), asPublic(first.b)));
    say("백업 파일: " + first.file);
    if (first !== good[0]) say("  (가장 새것은 아니지만, 지금 프로그램의 열쇠와 맞는 백업이라 이것을 골랐어요.)");
    const newer = now.serial > 0 && sameSet(asPublic(first.b), now) && good.find(g => g.b.serial > now.serial);
    if (newer) say(`  (열쇠를 바꾸다가 중간에 멈췄다면, '복구'에서 이 파일을 직접 골라 이어서 할 수 있어요: ${newer.file})`);
    return { list, more: now.serial === 0 && list.length < good.length, usb };
  }
}
/** Opens the first copy that opens: a damaged one does not block a good one beside it. */
function openAny({ list, more }, pass) {
  const shut = [];
  for (const { file, b } of list) {
    let set;
    try { set = openBackup(b, pass); } catch (e) { if (!(e instanceof Stop)) throw e; shut.push([file, e.message]); continue; }
    if (shut.length) { say("열리지 않는 백업 파일은 건너뛰었어요(손상된 것 같아요):"); for (const [s] of shut) say("  " + s); say("대신 이 파일을 열었어요: " + file); }
    return set;
  }
  return stop(shut[0][1] + (more ? " 같은 곳에 다른 열쇠의 백업도 있어요. 그것을 쓰려면 그 파일을 직접 골라 주세요." : ""));
}

// ------------------------------------------------------------ working copies and public halves
function workState(name, spki, dir) {
  const file = workFile(name, dir);
  if (!existsSync(file)) return "missing";
  try { return spkiOf(loadPrivateKey(name, file)) === spki ? "same" : "other"; } catch { return "unreadable"; }
}
/** Step 2: the three working copies. A different or unreadable one moves to <dir>\old first. */
function placeWork(set, dir) {
  if (!existsSync(dir)) mkdirSync(dir, { recursive: true });
  for (const n of NAMES) {
    const file = workFile(n, dir), state = workState(n, spkiOf(set.keys[n]), dir);
    if (state === "same") continue;
    const text = sealWork(n, set.keys[n]);
    if (state !== "missing") { mkdirSync(join(dir, "old"), { recursive: true }); renameSync(file, join(dir, "old", `systemboost-${n}-private ${stamp()}.key.json`)); }
    writeNew(file, text);
    if (spkiOf(loadPrivateKey(n, file)) !== spkiOf(set.keys[n])) stop(`${file}: 만든 열쇠가 다시 열리지 않아요. 백업은 있으니 '복구'를 다시 해 주세요.`);
    try { execFileSync("icacls.exe", [file, "/inheritance:r", "/grant:r", "*S-1-5-18:F", "*S-1-5-32-544:F", `${process.env.USERDOMAIN}\\${process.env.USERNAME}:F`], { stdio: "ignore", windowsHide: true }); }
    catch { say(`  (${file}: 다른 계정의 접근을 막지 못했어요. 열쇠는 암호화돼 있어서 쓸 수는 없어요.)`); }
  }
  say(`이 PC에서 쓸 열쇠 3개가 ${dir} 에 있어요(이 Windows 계정에서만 열려요).`);
}
/** Step 3: the public halves, public-keys.json last (until it is written, a repeat starts this step over). */
function fillPublics(set) {
  const now = { serial: set.serial, ...publicsOf(set), chain: set.chain }, changed = new Set();
  for (const p of PLACES) {
    const was = readPlace(repo, p);
    if (was === now[p.key]) continue;
    const f = join(repo, p.file), text = readFileSync(f, "utf8");
    writeFileSync(f, text.replace(p.re, () => p.put(now[p.key]))); changed.add(p.file);
  }
  const json = JSON.stringify(now, null, 2) + "\n";
  if (readFileSync(join(repo, PUBLIC_FILE), "utf8").replace(/\r\n/g, "\n") !== json) { writeFileSync(join(repo, PUBLIC_FILE), json); changed.add(PUBLIC_FILE); }
  const bad = publicProblems(repo);
  if (bad.length) stop("공개 열쇠를 넣었는데 서로 달라요:\n  " + bad.join("\n  "));
  if (changed.size) { say("앱과 서버 설정에 공개 열쇠를 넣었어요(비밀이 아니에요):"); for (const f of changed) say("  " + f); say("이 파일들을 커밋해야 다음 출시에 들어가요."); }
  else say("앱과 서버 설정에는 이미 이 열쇠의 공개 열쇠가 들어 있어요.");
}
const sameSet = (a, b) => a.serial === b.serial && ALL.every(n => a[n] === b[n]);
const asPublic = b => ({ serial: b.serial, ...b.public });
function checkDir(args) {
  const dir = option(args, "--dir") || KEY_DIR, why = refuseFolder(dir);
  if (why) stop(`열쇠를 ${dir} 에 둘 수 없어요: ${why}. 아무것도 만들지 않았어요.`);
  for (const p of PLACES) readPlace(repo, p);   // every line is there, before anything is made
  return dir;
}

/** A backup is here already: these may be the keys somebody wants back, not a place for new ones. */
async function askIfThere(files, where) {
  if (!files.length) return;
  say(); say(`${where} 에 이미 열쇠 백업이 있어요:`); for (const f of files) say("  " + f);
  say("PC를 바꿨거나 만들다가 멈췄다면 새로 만들지 말고 '2. 복구'로 그 열쇠를 되살려야 해요.");
  if (!await yes("그 백업은 그대로 두고, 완전히 새 열쇠를 만들까요?")) stop("아무것도 만들지 않았어요. 이 도구를 다시 실행해서 '2. 복구'를 고르세요.");
}
/** The end of a change whose backup went to a cloud folder: done, and what that means. */
function cloudDone(file, { cloud }) {
  say(`  백업 파일: ${file}`);
  say(`  이 폴더는 ${cloud.label}와 동기화돼서 인터넷에도 저장돼요. 작업 표시줄의 ${cloud.label} 아이콘에서 동기화가 끝났는지 확인하세요.`);
  say("  - 암호는 종이에 적어 PC와 떨어진 곳에 두세요. 파일, 메일, 메신저, 클라우드에는 적지 마세요.");
  say(`  - 이 PC와 ${cloud.label} 계정을 둘 다 잃으면, 이미 설치된 앱은 다시는 업데이트를 받을 수 없어요.`);
  say("  - 이 도구를 다시 실행해서 '3. 점검'을 고르고, 백업이 열리는지 확인하세요. USB가 생기면 이 파일을 USB에도 복사해 두면 더 안전해요.");
}
/** The end of a change whose only backup is not on a USB drive: a warning, never "done". */
function notOnUsb(did, { to }) {
  say(); say(`${did} 하지만 아직 끝나지 않았어요.`);
  say("[주의] 하나뿐인 백업이 USB가 아니라 이 PC 안에 있어요. 이 PC가 고장 나거나 초기화되면 열쇠를 되찾을 방법이 없어요.");
  say(`  1. USB를 꽂고, 이 폴더의 "SystemBoost 열쇠 ..." 파일들을 USB로 복사하세요: ${to}`);
  say("  2. 이 도구를 다시 실행해서 '3. 점검'을 고르고, USB의 백업이 열리는지 확인하세요.");
  say("  3. 확인한 뒤 이 PC에 남은 백업을 지우고, 다른 USB에도 하나 더 복사해 두세요.");
  process.exitCode = 2;
}

// ------------------------------------------------------------ what the tool does
async function make(args) {
  const dir = checkDir(args);
  if (readPublic(repo).serial !== 0 || PLACES.some(p => readPlace(repo, p))) stop("이 프로그램에는 이미 열쇠가 있어요. 새로 만들면 이미 설치된 앱이 업데이트를 받지 못해요. PC를 바꿨다면 '복구', 열쇠를 바꾸려면 '열쇠 바꾸기'를 고르세요.");
  const there = NAMES.filter(n => existsSync(workFile(n, dir)));
  if (there.length) stop(`${dir} 에 이미 열쇠가 있어요(${there.join(", ")}). 덮어쓰지 않아요. 만들다가 멈췄다면 '복구'로 이어서 하세요.`);
  await askIfThere(waiting(dir), dir);
  const place = await backupPlace(args, dir);
  if (existsSync(place.to)) {
    let old;
    try { old = backupsIn(place.to); } catch (e) { const s = inWords(e, place.to); if (s) stop(s + " 아무것도 만들지 않았어요."); throw e; }
    await askIfThere([...old.good.map(g => g.file), ...old.bad.map(n => join(place.to, n))], place.to);
  }
  const pass = await newPassphrase(place.cloud);
  say("열쇠를 만드는 중이에요...");
  const set = { serial: 1, chain: [], keys: Object.fromEntries(ALL.map(n => [n, fresh()])) };
  set.chain = [vouch(spkiOf(set.keys.next), set.keys.update)];
  const file = saveBackup(set, pass, place); placeWork(set, dir); fillPublics(set);
  if (!place.usb) return notOnUsb("열쇠는 만들었어요.", place);
  say(); say("끝났어요.");
  if (place.cloud) return cloudDone(file, place);
  say("이제 세 가지만 더 해 주세요.");
  say(`  1. USB의 "${basename(file)}" 파일을 다른 USB에도 복사하고, 두 USB를 서로 다른 곳에 두세요.`);
  say("  2. USB를 안전하게 제거한 뒤 다시 꽂으세요.");
  say("  3. 이 도구를 다시 실행해서 '3. 점검'을 고르고, USB의 백업이 열리는지 확인하세요.");
}
async function restore(args) {
  const dir = checkDir(args), now = readPublic(repo), found = await pickBackup(args, dir, now), b = found.list[0].b;
  if (b.serial < now.serial || (b.serial === now.serial && !sameSet(asPublic(b), now))) stop("이 백업은 지금 프로그램이 쓰는 열쇠의 것이 아니에요(더 오래된 백업일 수 있어요). 날짜가 가장 늦은 백업을 써 주세요. 아무것도 바꾸지 않았어요.");
  const set = openAny(found, clean(await askHidden("백업 암호:")));
  const odd = NAMES.filter(n => ["other", "unreadable"].includes(workState(n, b.public[n], dir)));
  if (odd.length) {
    say(`${dir} 에 있는 열쇠가 백업과 다르거나 이 PC에서 열리지 않아요: ${odd.map(n => LABEL[n]).join(", ")}`);
    if (!await yes("지우지 않고 old 폴더로 옮긴 뒤 백업의 열쇠를 쓸까요?")) stop("아무것도 바꾸지 않았어요.");
  }
  placeWork(set, dir); fillPublics(set);
  say(); say("복구가 끝났어요.");
  if (!found.usb) say("[주의] 방금 쓴 백업은 USB나 클라우드가 아닌 곳에 있어요. USB에도 복사하고 '3. 점검'으로 확인하세요.");
}
async function check(args) {
  const dir = option(args, "--dir") || KEY_DIR, now = readPublic(repo), bad = publicProblems(repo);
  if (now.serial === 0) stop("아직 열쇠를 만들지 않았어요.");
  for (const n of NAMES) {
    const s = workState(n, now[n], dir);
    say(`  ${LABEL[n]}: ${{ same: "정상", missing: "이 PC에 없어요", other: "지금 프로그램의 열쇠와 달라요", unreadable: "열리지 않아요" }[s]}`);
    if (s !== "same") bad.push(LABEL[n]);
  }
  const left = waiting(dir);
  if (left.length) { say(`  [주의] 백업 파일이 이 PC 안에 있어요(${left.length}개). 이 PC가 고장 나면 열쇠와 함께 없어져요:`); for (const f of left) say("    " + f); }
  let state = "";   // of the backup: "", "old", "pc" or "usb"
  if (option(args, "--backup") || await yes("USB나 클라우드에 있는 백업도 열어 볼까요?")) {
    const found = await pickBackup(args, dir, now);
    openAny(found, clean(await askHidden("백업 암호:")));
    state = !sameSet(asPublic(found.list[0].b), now) ? "old" : found.usb && !left.includes(found.list[0].file) ? "usb" : "pc";
    say({ old: "  백업: 열리지만 지금 열쇠의 백업이 아니에요(오래된 백업)", pc: "  백업: 암호로 열리고 지금 열쇠와 같지만, 이 PC 안에 있어요", usb: "  백업: 정상(USB나 클라우드에 있고, 암호로 열리고, 지금 열쇠와 같아요)" }[state]);
  }
  say();
  if (bad.length) stop("확인이 필요한 것이 있어요: " + bad.join(", ") + ". '복구'로 되살릴 수 있어요.");
  if (state === "old") stop("확인이 필요해요: 이 PC의 열쇠는 정상이지만 이 백업으로는 되살릴 수 없어요. 다른 USB에 지금 열쇠의 백업이 있는지 찾아보고, 없으면 '새 백업 만들기'를 하세요.");
  if (state !== "usb" && (left.length || state === "pc")) stop("확인이 필요해요: 이 PC의 열쇠는 정상이지만, USB나 클라우드에 백업이 있는지 확인되지 않았어요. 백업 파일을 USB(또는 OneDrive 폴더)로 복사한 뒤 '3. 점검'에서 그곳을 골라 확인하세요.");
  if (!state) { say("이 PC의 열쇠는 정상이에요. 백업은 이번에 확인하지 않았어요. 가끔 백업까지 점검해 주세요."); return; }
  say("모두 정상이에요.");
  if (left.length) say("USB나 클라우드의 백업을 확인했으니, 위에 나온 이 PC 안의 백업 파일은 지워 주세요.");
}
/** The old backup or its passphrase is gone: a new spare key in a new backup. The working keys stay. */
async function backup(args) {
  const dir = checkDir(args), now = readPublic(repo);
  if (now.serial === 0) stop("아직 열쇠를 만들지 않았어요.");
  const keys = {};
  for (const n of NAMES) { if (workState(n, now[n], dir) !== "same") stop(`${LABEL[n]}가 이 PC에 없거나 지금 프로그램의 것과 달라요. 백업이 있으면 '복구'를 먼저 하세요.`); keys[n] = loadPrivateKey(n, workFile(n, dir)); }
  say("예전 백업(USB)이나 그 암호를 잃어버렸을 때만 하세요. 백업을 하나 더 두려면 백업 파일을 다른 USB에 복사하면 돼요.");
  say("예비 업데이트 열쇠를 새로 만들기 때문에, 바뀐 공개 열쇠를 넣은 새 버전을 곧 출시해야 해요.");
  if (!await yes("새 백업을 만들까요?")) stop("아무것도 바꾸지 않았어요.");
  const place = await backupPlace(args, dir), pass = await newPassphrase(place.cloud);
  keys.next = fresh();
  const set = { serial: now.serial + 1, chain: [...now.chain, vouch(spkiOf(keys.next), keys.update)], keys };
  const file = saveBackup(set, pass, place); fillPublics(set);
  if (!place.usb) return notOnUsb("새 백업을 만들었어요.", place);
  say(); say("새 백업이 끝났어요. 예전 백업 파일을 찾으면 지우지 말고 따로 두세요(더는 쓰지 않아요).");
  if (place.cloud) cloudDone(file, place);
}
async function replace(args) {
  const dir = checkDir(args), now = readPublic(repo);
  if (now.serial === 0) stop("아직 열쇠를 만들지 않았어요.");
  let which = option(args, "--which");
  if (!which) { say("어떤 열쇠를 바꿀까요?  1 업데이트 열쇠   2 게임 호환성 목록 열쇠   3 기능 스위치 열쇠"); which = { 1: "update", 2: "compat", 3: "flags" }[await ask("번호:")]; }
  if (!NAMES.includes(which)) stop("고른 열쇠가 없어요. 아무것도 바꾸지 않았어요.");
  const found = await pickBackup(args, dir, now), b = found.list[0].b;
  if (!sameSet(asPublic(b), now)) stop("이 백업은 지금 쓰는 열쇠의 백업이 아니에요. 날짜가 가장 늦은 백업을 써 주세요. 바꾸다가 멈췄다면 그 백업으로 '복구'를 하세요. 아무것도 바꾸지 않았어요.");
  let pass = clean(await askHidden("백업 암호:"));
  const old = openAny(found, pass);
  say("바꾼 열쇠의 새 백업을 둘 곳이 필요해요. 같은 곳을 골라도 돼요(예전 백업은 그대로 남아요).");
  const place = await backupPlace(args, dir);
  if (place.cloud && [...pass].length < CLOUD_PASS) { say(`지금 암호는 ${place.cloud.label}에 두기에는 짧아요. 새 백업에 쓸 암호를 새로 정해 주세요.`); pass = await newPassphrase(place.cloud); }
  say(`${LABEL[which]}를 바꿔요. 바꾼 뒤에는 새 버전을 출시해야 앱이 새 열쇠를 알게 돼요.`);
  if (!await yes("바꿀까요?")) stop("아무것도 바꾸지 않았어요.");
  const keys = { ...old.keys }, set = { serial: old.serial + 1, chain: old.chain, keys };
  if (which === "update") {   // the spare, which every installed app knows, takes over; a new spare follows it
    keys.update = old.keys.next; keys.next = fresh();
    set.chain = [...old.chain, vouch(spkiOf(keys.next), keys.update)];
  } else keys[which] = fresh();
  const file = saveBackup(set, pass, place); placeWork(set, dir); fillPublics(set);
  say(); say(`${LABEL[which]}를 바꿨어요. 예전 열쇠는 ${join(dir, "old")} 로 옮겼어요. 예전 백업 파일은 새 버전을 출시할 때까지 지우지 마세요.`);
  if (!place.usb) notOnUsb("열쇠는 바꿨어요.", place); else if (place.cloud) cloudDone(file, place);
}

const ACTIONS = { make, restore, check, backup, replace };
async function main() {
  const args = process.argv.slice(2), known = ["--dir", "--to", "--backup", "--which"];
  let action = args[0] && !args[0].startsWith("--") ? args.shift() : "";
  for (let i = 0; i < args.length; i += 2) if (!known.includes(args[i])) stop(`모르는 말이에요: ${args[i]} (${known.join(", ")})`);
  if (action && !ACTIONS[action]) stop(`모르는 말이에요: ${action} (${Object.keys(ACTIONS).join(", ")})`);
  if (process.platform !== "win32") stop("Windows에서만 쓸 수 있어요.");
  if (!action) {
    say("SystemBoost 서명 열쇠"); say();
    say("  1. 열쇠 만들기 (처음 한 번)"); say("  2. 복구 (PC를 바꿨거나 열쇠가 없어졌을 때)"); say("  3. 점검"); say("  4. 새 백업 만들기 (백업이나 암호를 잃어버렸을 때)"); say("  5. 열쇠 바꾸기 (새어 나갔을 때)"); say("  6. 닫기"); say();
    const n = await ask("번호를 입력하세요:");
    action = Object.keys(ACTIONS)[Number(typed(n)) - 1];
    if (!action) { say("닫았어요. 아무것도 바꾸지 않았어요."); return; }
  }
  await ACTIONS[action](args);
}
// One line for every failure: never a stack or a value, which could hold part of a key.
main().catch(e => { console.error("\n" + (e instanceof Stop || e instanceof KeyError ? e.message : inWords(e, "디스크") || `멈췄어요(${e?.code || e?.name || "오류"}). 다시 해 보고 또 멈추면 이 화면을 보여 주세요.`)); process.exitCode = 1; });
