// Signs a release on the owner's PC and publishes it. CI builds the files and leaves the release as a draft, which no app
// and no visitor can see; this puts the signed list of the files next to them and only then makes the release public, so
// there is no moment at which apps see a release without its signature. The release .cmd runs it (build/windows/templates).
//
//   node tools/signing/sign_release.mjs --version 0.9.1 [--repo Riye-web/SystemBoost] [--mirror Riye-web/SystemBoost-releases]
//   node tools/signing/sign_release.mjs --ready              only: are the keys here, do they open, are they the build's?
//   node tools/signing/sign_release.mjs --version 0.9.1 --folder <dir>     a local feed (SB_UPDATE_FEED); no GitHub
//   options: --key <file> (default: the working copy in C:\keys)   --publish-signed (see exit 12)
//
// What is checked before anything is signed:
//   - this PC's update key is the one built into the app (UpdateKeys.Current) at the commit checked out here
//   - exactly one release has the tag, and CI uploaded its files (github-actions[bot], not a person)
//   - every package and download is in SHA256SUMS.txt with its hash, and no package is there that is not
//   - the feed (releases.<channel>.json) offers this version, newest, with the same hashes and sizes
//   - the full package says it is this version and channel, and its app carries the same two public update keys; an app
//     without them could never be updated again
// It signs what CI built. It cannot tell whether CI built it from the right source; the release .cmd checks the tag's commit
// and the run. Can be started again at any point: a finished release is recognised and left alone.
// Exit 0 done, 1 not done, 12 a signed release that is not public: either this stopped just before publishing, or the
// release was hidden on purpose (the 배포 멈추기 file). Only a person can tell; --publish-signed publishes it.
import { execFileSync } from "node:child_process";
import { createHash } from "node:crypto";
import { existsSync, mkdtempSync, readFileSync, readdirSync, rmSync, statSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { inflateRawSync } from "node:zlib";
import { KeyError, NAMES, loadPrivateKey, option, publicProblems, readPublic, spkiOf, workFile } from "./signing_key.mjs";
import { manifestName, openManifest, sealManifest } from "./update_manifest.mjs";

const repo = resolve(dirname(fileURLToPath(import.meta.url)), "..", "..");
const BOT = "github-actions[bot]";
class Stop extends Error { }
const stop = s => { throw new Stop(s); };
const say = s => console.log("      " + s);
const sha256 = file => createHash("sha256").update(readFileSync(file)).digest("hex");
const channelOf = v => /-(beta|rc)\b/.test(v) ? "win-beta" : /-dev\b/.test(v) ? "win-dev" : "win";
const isPackage = n => /\.(nupkg|exe|zip|msi)$/i.test(n);

function gh(what, args) {
  try { return execFileSync("gh", args, { encoding: "utf8", stdio: ["ignore", "pipe", "pipe"], maxBuffer: 64 * 1024 * 1024, windowsHide: true }); }
  catch (e) { const why = String(e.stderr || e.message).trim().split("\n")[0].slice(0, 200), err = new Stop(`${what} (${why})`); err.missing = /HTTP 404|Not Found/i.test(why); throw err; }
}
/** The release with this tag, drafts included; null when there is none. */
function release(where, tag) {
  const hits = JSON.parse(gh("GitHub의 릴리스를 읽지 못했어요", ["api", `repos/${where}/releases?per_page=100`])).filter(r => r.tag_name === tag);
  if (hits.length > 1) stop(`${tag} 릴리스가 ${hits.length}개예요(초안 포함). 어느 것이 맞는지 알 수 없어서 서명하지 않았어요.`);
  return hits[0] || null;
}

/** One file out of a zip (a .nupkg), without a zip tool. */
function unzip(buf, name) {
  let end = buf.length - 22;
  while (end >= 0 && buf.readUInt32LE(end) !== 0x06054b50) end--;
  if (end < 0) return null;
  for (let n = buf.readUInt16LE(end + 10), p = buf.readUInt32LE(end + 16); n > 0; n--) {
    if (buf.readUInt32LE(p) !== 0x02014b50) return null;
    const len = buf.readUInt16LE(p + 28), next = p + 46 + len + buf.readUInt16LE(p + 30) + buf.readUInt16LE(p + 32);
    if (buf.toString("utf8", p + 46, p + 46 + len).replace(/\\/g, "/") === name) {
      const at = buf.readUInt32LE(p + 42), from = at + 30 + buf.readUInt16LE(at + 26) + buf.readUInt16LE(at + 28), data = buf.subarray(from, from + buf.readUInt32LE(p + 20));
      return buf.readUInt16LE(p + 10) === 0 ? data : inflateRawSync(data);
    }
    p = next;
  }
  return null;
}

/** Checks the files in `dir` and returns the manifest's file list. */
function inspect(dir, version, channel, names, keys, localFeed) {
  const sumsFile = join(dir, "SHA256SUMS.txt"), feedName = `releases.${channel}.json`, files = [];
  if (!names.includes("SHA256SUMS.txt") || !names.includes(feedName)) stop(`릴리스에 ${names.includes(feedName) ? "SHA256SUMS.txt" : feedName} 파일이 없어요. 빌드가 끝까지 되지 않은 것 같아요.`);
  const sums = new Map();
  for (const l of readFileSync(sumsFile, "utf8").split(/\r?\n/).filter(l => l.trim() && !l.startsWith("#"))) {
    const m = /^([0-9a-f]{64}) [ *](?:\.\/)?([^\\/]+)$/i.exec(l.trim());
    if (!m || (sums.has(m[2]) && sums.get(m[2]) !== m[1].toLowerCase())) stop("SHA256SUMS.txt를 읽을 수 없어요: " + l.slice(0, 120));
    sums.set(m[2], m[1].toLowerCase());
  }
  for (const n of names.filter(isPackage).sort()) {   // by name: GitHub may list the same files in another order
    if (localFeed && !n.includes(`-${version}-`) && n.endsWith(".nupkg")) continue;   // a local feed keeps older packages too
    const h = sha256(join(dir, n));
    if (sums.get(n) !== h) stop(`${n}: ${sums.has(n) ? "SHA256SUMS.txt의 값과 달라요" : "SHA256SUMS.txt에 없는 파일이에요"}. 서명하지 않았어요.`);
    files.push({ name: n, type: n.endsWith("-full.nupkg") ? "full" : n.endsWith("-delta.nupkg") ? "delta" : "download", size: statSync(join(dir, n)).size, sha256: h });
  }
  const feed = JSON.parse(readFileSync(join(dir, feedName), "utf8").replace(/^\uFEFF/, "")).Assets || [], mine = feed.filter(a => a.Version === version);
  if (!localFeed && feed.some(a => a.Version !== version && !olderVersion(a.Version, version))) stop(`${feedName}이 ${version}보다 새 버전을 적고 있어요. 서명하지 않았어요.`);
  if (mine.filter(a => a.Type === "Full").length !== 1) stop(`${feedName}에 ${version}의 전체 패키지가 하나가 아니에요.`);
  for (const a of mine) {
    const f = files.find(x => x.name === a.FileName);
    if (!f || f.type !== String(a.Type).toLowerCase() || f.size !== a.Size || f.sha256 !== String(a.SHA256).toLowerCase()) stop(`${feedName}의 ${a.FileName} 값이 실제 파일과 달라요. 서명하지 않았어요.`);
  }
  const full = files.find(f => f.type === "full" && f.name === mine.find(a => a.Type === "Full").FileName), pkg = readFileSync(join(dir, full.name));
  const spec = unzip(pkg, "SystemBoost.nuspec")?.toString("utf8") || "", tag = n => new RegExp(`<${n}>([^<]*)</${n}>`).exec(spec)?.[1];
  if (tag("id") !== "SystemBoost" || tag("version") !== version || tag("channel") !== channel) stop(`${full.name} 안에 적힌 버전이 ${tag("version") || "?"} (${tag("channel") || "?"})이에요. ${version} (${channel})이 아니라서 서명하지 않았어요.`);
  const exe = unzip(pkg, "lib/app/SystemBoost.exe");
  for (const k of [keys.update, keys.next]) if (!exe || !exe.includes(Buffer.from(k, "utf16le"))) stop("새 버전의 앱 안에 지금 쓰는 업데이트 공개 열쇠가 없어요. 이대로 내보내면 그 앱은 다음 업데이트를 받지 못해요. 서명하지 않았어요.");
  return files;
}
const parts = v => { const [core, pre = ""] = v.split("+")[0].split(/-(.*)/s); return [core.split(".").map(Number), pre]; };
/** Release order, enough for this: only a plainly lower version counts as older. */
function olderVersion(a, b) {
  const [x, p] = parts(String(a)), [y, q] = parts(b);
  for (let i = 0; i < 3; i++) if (x[i] !== y[i]) return x[i] < y[i];
  if (!p || !q) return !!p && !q;
  const [m, n] = [p.split("."), q.split(".")];
  for (let i = 0; i < Math.min(m.length, n.length); i++) if (m[i] !== n[i]) return /^\d+$/.test(m[i]) && /^\d+$/.test(n[i]) ? Number(m[i]) < Number(n[i]) : m[i] < n[i];
  return m.length < n.length;
}

/** True when `text` is a signed manifest for exactly these files. */
function covers(text, version, channel, files, keys) {
  const m = openManifest(text, [keys.update, keys.next]);
  const key = l => JSON.stringify(l.map(f => [f.name, f.type, f.size, f.sha256]).sort());
  return !!m && m.version === version && m.channel === channel && key(m.files) === key(files);
}

/** Downloads, checks, signs and publishes one repository's release. `twin`: the files of the first repository. */
function publish(where, version, channel, ctx, twin) {
  const tag = "v" + version, name = manifestName(version), stable = channel === "win";
  const r = release(where, tag);
  if (!r) stop(`${where}에 ${tag} 릴리스가 없어요. 출시 빌드가 끝났는지 확인해 주세요.`);
  if (r.prerelease === stable) stop(`${tag} 릴리스의 '시험판' 표시가 버전과 맞지 않아요. 서명하지 않았어요.`);
  const names = r.assets.map(a => a.name);
  if (!twin) for (const a of r.assets) if (a.name !== name && a.uploader?.login !== BOT) stop(`${a.name}을(를) GitHub 빌드가 아니라 ${a.uploader?.login || "알 수 없는 계정"}이(가) 올렸어요. 서명하지 않았어요. 직접 한 일이 아니라면 GitHub 비밀번호를 바꾸세요.`);
  const dir = mkdtempSync(join(tmpdir(), "sb-sign-"));
  try {
    say(`${where} ${tag}${r.draft ? "(아직 비공개)" : "(공개됨)"}의 파일 ${names.length}개를 받아 확인해요...`);
    gh("릴리스의 파일을 받지 못했어요", ["release", "download", tag, "--repo", where, "--dir", dir]);
    for (const a of r.assets) if (!existsSync(join(dir, a.name)) || statSync(join(dir, a.name)).size !== a.size) stop(`${a.name}: 다 받지 못했어요. 다시 해 주세요.`);
    const files = inspect(dir, version, channel, names, ctx.keys);
    if (twin && JSON.stringify(files) !== JSON.stringify(twin)) stop(`${where}의 파일이 첫 저장소의 파일과 달라요. 서명하지 않았어요.`);
    if (names.includes(name) && covers(readFileSync(join(dir, name), "utf8"), version, channel, files, ctx.keys)) {
      say("이미 서명돼 있어요.");
      if (r.draft && !ctx.publishSigned) { const e = new Stop(`${tag}은(는) 서명돼 있지만 비공개예요. 공개하지 않았어요.`); e.exit = 12; throw e; }
    } else {
      const text = sealManifest({ version, channel, minVersion: ctx.minVersion, files }, ctx.key, ctx.keys.chain);
      if (!covers(text, version, channel, files, ctx.keys)) stop("만든 서명이 스스로 확인되지 않아요. 올리지 않았어요.");
      writeFileSync(join(dir, name), text);
      gh("서명을 올리지 못했어요. 릴리스는 아직 공개되지 않았어요", ["release", "upload", tag, join(dir, name), "--clobber", "--repo", where]);
      rmSync(join(dir, name));
      gh("올린 서명을 다시 받지 못했어요", ["release", "download", tag, "--repo", where, "--dir", dir, "--pattern", name]);
      if (readFileSync(join(dir, name), "utf8") !== text) stop("올린 서명이 만든 것과 달라요. 릴리스를 공개하지 않았어요. 다시 해 주세요.");
      say(`파일 ${files.length}개를 확인하고 서명했어요.`);
    }
    if (r.draft) {
      gh("릴리스를 공개하지 못했어요. 서명은 올라가 있어요", ["release", "edit", tag, "--repo", where, "--draft=false", ...(stable ? ["--latest"] : [])]);
      const now = release(where, tag);
      if (!now || now.draft || !now.assets.some(a => a.name === name)) stop("릴리스가 공개됐는지 확인하지 못했어요. 다시 해 주세요.");
      say(`${tag} 릴리스를 공개했어요. 이제 앱이 새 버전을 찾을 수 있어요.`);
    }
    return files;
  } finally { rmSync(dir, { recursive: true, force: true }); }
}

function context(args) {
  const keys = readPublic(repo), bad = publicProblems(repo);
  if (!keys.serial) stop("서명 열쇠를 아직 만들지 않았어요. 먼저 열쇠 만들기(tools\\signing\\owner_keys.mjs)를 해 주세요.");
  if (bad.length) stop("앱과 서버의 공개 열쇠가 서로 달라요:\n" + bad.join("\n"));
  const key = loadPrivateKey("update", option(args, "--key") || workFile("update"));
  if (spkiOf(key) !== keys.update) stop("이 PC의 업데이트 열쇠가 앱에 들어 있는 것과 달라요. 열쇠 도구의 '점검'을 해 주세요.");
  const cs = readFileSync(join(repo, "app/SystemBoost.App/Services/Update/Pure/UpdateKeys.cs"), "utf8");
  return { keys, key, publishSigned: args.includes("--publish-signed"), minVersion: /public const string MinVersion = "([^"]+)";/.exec(cs)?.[1] || stop("UpdateKeys.cs에서 MinVersion을 찾지 못했어요.") };
}

try {
  const args = process.argv.slice(2), ctx = context(args);
  if (args.includes("--ready")) {
    if (!option(args, "--key")) for (const n of NAMES) if (spkiOf(loadPrivateKey(n)) !== ctx.keys[n]) stop(`이 PC의 ${n} 열쇠가 앱에 들어 있는 것과 달라요. 열쇠 도구의 '점검'을 해 주세요.`);
    say("서명 열쇠가 준비돼 있어요.");
  } else {
    const version = option(args, "--version"), channel = channelOf(version), where = option(args, "--repo") || "Riye-web/SystemBoost", mirror = option(args, "--mirror"), folder = option(args, "--folder");
    if (!/^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$/.test(version)) stop("--version 0.9.1 처럼 버전을 적어 주세요.");
    if (olderVersion(version, ctx.minVersion)) stop(`UpdateKeys.MinVersion(${ctx.minVersion})이 이 버전보다 높아요.`);
    if (folder) {
      const files = inspect(folder, version, channel, readdirSync(folder), ctx.keys, true);
      writeFileSync(join(folder, manifestName(version)), sealManifest({ version, channel, minVersion: ctx.minVersion, files }, ctx.key, ctx.keys.chain));
      say(`signed ${files.length} files in ${folder}`);
    } else {
      const files = publish(where, version, channel, ctx);
      if (mirror) {
        let there = true;
        try { gh("", ["api", `repos/${mirror}`]); } catch (e) { if (!e.missing) stop(`${mirror}: GitHub에서 확인하지 못했어요. 다시 해 주세요.`); there = false; }
        if (there && release(mirror, "v" + version)) publish(mirror, version, channel, ctx, files);
      }
    }
  }
} catch (e) {
  console.error("      " + (e instanceof Stop || e instanceof KeyError ? e.message : `멈췄어요: ${e.message}`));
  process.exitCode = e.exit || 1;
}
