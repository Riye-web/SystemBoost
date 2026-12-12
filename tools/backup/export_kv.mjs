// Saves the server's records (orders, payments, keys, support, settings) into one file on this PC. Reads only.
//   node tools/backup/export_kv.mjs                       -> C:\SystemBoost-backup\systemboost-backup-<time>.json
//   node tools/backup/export_kv.mjs --out D:\backup       another folder (a full path, outside repositories and cloud folders)
//   node tools/backup/export_kv.mjs --check <file>        is a backup file whole? (asks the server nothing)
// How to use it, for the owner: tools/backup/README.md. It goes through Wrangler with the owner's own login, with two
// commands only: `kv key list` and `kv bulk get`. Nothing on the server is written, deleted or changed.
// The file holds personal data and licence keys; the screen shows counts only.
import { spawnSync } from "node:child_process";
import { existsSync, mkdirSync, mkdtempSync, readFileSync, renameSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { option, refuseFolder } from "../signing/signing_key.mjs";
import { KINDS, LEFT_OUT, makeBackup, readBackup } from "./backup_format.mjs";

const repo = resolve(dirname(fileURLToPath(import.meta.url)), "..", "..");
export const OUT = String.raw`C:\SystemBoost-backup`;
const BATCH = 100;   // keys of one bulk get

/** Wrangler as installed on this PC, else the pinned one of build\windows\wrangler. -> stdout; throws on an error */
export function wrangler(args) {
  const own = join(process.env.APPDATA || "", "npm", "node_modules", "wrangler", "bin", "wrangler.js"), pinned = join(repo, "build", "windows", "wrangler", "node_modules", "wrangler", "bin", "wrangler.js");
  const bin = [own, pinned].find(existsSync);
  if (!bin) throw new Error("wrangler가 없어요. 먼저 build\\windows\\install_pinned.ps1 -What wrangler 를 실행하세요");
  const r = spawnSync(process.execPath, [bin, ...args, "--binding", "LICENSES", "--remote"], { cwd: join(repo, "server", "license-worker"), encoding: "utf8", maxBuffer: 1 << 30, env: { ...process.env, WRANGLER_SEND_METRICS: "false", NO_COLOR: "1" } });
  // its own words only: a record is never in stderr
  if (r.status !== 0) throw new Error("서버에서 읽지 못했어요(인터넷 연결, wrangler login): " + String(r.stderr || "").split("\n").filter(l => /ERROR|error|authenticated/.test(l)).slice(0, 2).join(" ").slice(0, 300));
  return r.stdout;
}
const json = text => { const at = text.search(/[[{]/); return JSON.parse(at > 0 ? text.slice(at) : text); };

/** Every record of KINDS. run: how Wrangler is called (the tests hand in their own). */
export async function collect(run, say = () => {}) {
  const found = new Map();
  for (const [prefix] of KINDS)
    for (const k of json(await run(["kv", "key", "list", "--prefix", prefix]))) if (!LEFT_OUT.includes(k.name)) found.set(k.name, k);
  const names = [...found.keys()], entries = [], gone = [];
  const dir = mkdtempSync(join(tmpdir(), "sb-backup-"));   // key names only, removed at the end
  try {
    for (let i = 0; i < names.length; i += BATCH) {
      const part = names.slice(i, i + BATCH), file = join(dir, "names.json");
      writeFileSync(file, JSON.stringify(part));
      const got = json(await run(["kv", "bulk", "get", file]));
      for (const name of part) {
        const x = got[name], value = x !== null && typeof x === "object" ? x.value : x, k = found.get(name);
        if (typeof value === "string") entries.push({ key: name, value, ...(k.metadata ? { metadata: k.metadata } : {}), ...(k.expiration ? { expiration: k.expiration } : {}) });
        else if (k.metadata && (value === null || value === undefined)) entries.push({ key: name, value: "", metadata: k.metadata, ...(k.expiration ? { expiration: k.expiration } : {}) });   // orders keep everything in the metadata, with an empty value
        else gone.push(name);
      }
      say(`  ${Math.min(i + BATCH, names.length)} / ${names.length}`);
    }
  } finally { rmSync(dir, { recursive: true, force: true }); }
  return { entries, gone: gone.length };
}

export async function main(args, { run = async a => wrangler(a), log = console.log } = {}) {
  const check = option(args, "--check");
  if (check) {
    const b = readBackup(readFileSync(check, "utf8"));
    log(`온전한 백업 파일이에요. 만든 때: ${b.made}`);
    for (const [p, n] of Object.entries(b.counts)) log(`  ${KINDS.find(k => k[0] === p)[1]}: ${n}개`);
    return check;
  }
  const dir = option(args, "--out") || OUT, why = refuseFolder(dir);
  if (why) throw new Error(`이 폴더에는 저장하지 않아요: ${dir}. 개인정보가 든 파일이라 OneDrive 같은 클라우드 폴더, 코드 저장소 안, 다른 PC의 폴더에는 두면 안 돼요. C: 나 USB처럼 이 PC의 폴더를 전체 경로로 적어 주세요`);
  log("서버의 기록을 읽어요. 읽기만 하고 서버는 바꾸지 않아요.");
  const { entries, gone } = await collect(run, log);
  const text = makeBackup(entries), b = readBackup(text);
  const file = join(dir, "systemboost-backup-" + b.made.slice(0, 19).replace(/[-:]/g, "").replace("T", "-") + ".json");
  mkdirSync(dir, { recursive: true });
  writeFileSync(file + ".part", text, { mode: 0o600, flag: "wx" });   // a run that is cut off leaves no file that looks whole
  if (existsSync(file)) { rmSync(file + ".part"); throw new Error(file + " 이 이미 있어요. 덮어쓰지 않았어요"); }
  readBackup(readFileSync(file + ".part", "utf8"));
  renameSync(file + ".part", file);
  log("저장했어요: " + file);
  for (const [p, n] of Object.entries(b.counts)) log(`  ${KINDS.find(k => k[0] === p)[1]}: ${n}개`);
  if (gone) log(`  읽는 사이에 지워진 기록: ${gone}개`);
  log("");
  log("주의: 이 파일에는 구매자의 메일 주소, 입금자명, 문의 내용, 라이선스 키, 카드 등록 번호(카드 번호는 아니에요)가 들어 있어요.");
  log("메일, 메신저, 클라우드로 보내지 마세요. USB에 옮겨 서랍에 두고, 새 백업을 만들면 3개월이 지난 것은 지우세요.");
  return file;
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href)
  main(process.argv.slice(2)).catch(e => { console.error("백업하지 못했어요: " + e.message); process.exit(1); });
