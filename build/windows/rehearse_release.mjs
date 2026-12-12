// Rehearses the release .cmd (templates/release.cmd.template) from start to end and from every point it can stop at,
// against a pretend GitHub and a pretend server in a temporary folder. Nothing real is reached: origin is a bare
// repository in that folder, gh and choice are stand-ins first in PATH, wrangler and npm only write a log line. The signing
// keys are throwaway ones the real owner_keys.mjs makes, and the real sign_release.mjs signs and publishes the pretend draft.
// choice behaves as the real one: its own prompt has no line end, and it waits for a key. The key only comes once the
// question can be read on the screen, so a question that shows too late fails here.
// The stamp, the site build, release_state.ps1, check_release.ps1 and the terms and site checks are the real ones; the
// long checks (app builds, all server tests) are left out.
//   node build/windows/rehearse_release.mjs --site <site folder> [--keep]        (Windows; about 10 minutes)
import assert from "node:assert/strict";
import { execFileSync, spawn } from "node:child_process";
import { copyFileSync, existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from "node:fs";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { PLACES, PUBLIC_FILE } from "../../tools/signing/signing_key.mjs";
import { gh as pretend, released } from "../../tools/signing/pretend_release.mjs";

const src = resolve(dirname(fileURLToPath(import.meta.url)), "../.."), arg = n => { const i = process.argv.indexOf(n); return i > 0 ? process.argv[i + 1] : ""; };
const siteSrc = resolve(arg("--site") || assert.fail("--site <site folder>"));
const top = mkdtempSync(join(tmpdir(), "sb-rehearsal-"));
const git = (dir, ...a) => execFileSync("git", ["-C", dir, ...a], { encoding: "utf8", stdio: ["ignore", "pipe", "pipe"] }).trim();
const write = (p, s) => { mkdirSync(dirname(p), { recursive: true }); writeFileSync(p, s); };
const version = /<Version>([^<]+)</.exec(readFileSync(join(src, "app/SystemBoost.App/SystemBoost.App.csproj"), "utf8"))[1], TAG = "v" + version;
const prev = git(src, "describe", "--tags", "--abbrev=0", "--match", "v*", "main");

// ------------------------------------------------------------ the pretend GitHub, shared by the stand-ins through state.json
const S = join(top, "state.json"), LOG = join(top, "log.txt"), STORE = join(top, "releases");
let keyDir = "", round = 0;   // throwaway signing keys, a set for each fresh start
const load = () => JSON.parse(readFileSync(S, "utf8")), save = f => { const s = load(); f(s); writeFileSync(S, JSON.stringify(s)); };
const logLines = () => readFileSync(LOG, "utf8").split(/\r?\n/).filter(Boolean), count = re => logLines().filter(l => re.test(l)).length;
write(join(top, "shim.mjs"), `
import { appendFileSync, existsSync, readFileSync, writeFileSync } from "node:fs"; import { execFileSync } from "node:child_process";
import { buildFiles, gh as pretend, putRelease, released } from ${JSON.stringify(pathToFileURL(join(src, "tools/signing/pretend_release.mjs")).href)};
const ASK = ${JSON.stringify(join(top, "ask"))};
const [name, ...a] = process.argv.slice(2), S = ${JSON.stringify(S)}, STORE = ${JSON.stringify(STORE)}, log = l => appendFileSync(${JSON.stringify(LOG)}, l + "\\n");
const s = JSON.parse(readFileSync(S, "utf8")), done = (code, out = "") => { writeFileSync(S, JSON.stringify(s)); if (out) console.log(out); process.exit(code); };
const opt = n => a[a.indexOf(n) + 1], brk = b => s.break.includes(b), origin = r => { try { return execFileSync("git", ["-C", ${JSON.stringify(join(top, "origin.git"))}, "rev-parse", "--verify", "--quiet", r + "^{commit}"], { encoding: "utf8" }).trim(); } catch { return ""; } };
if (name === "choice") {
  const m = a.indexOf("/m"); if (m >= 0) process.stdout.write(a[m + 1]); if (!a.includes("/n")) process.stdout.write(" [Y,N]?");
  writeFileSync(ASK, "x"); for (let i = 0; i < 400 && existsSync(ASK); i++) await new Promise(r => setTimeout(r, 25));
  const x = s.answers.length ? s.answers.shift() : "Y"; log("choice " + x); done(x === "Y" ? 1 : 2); }
if (name === "npm") { log("npm " + a[0]); done(0); }
if (name === "wrangler" && a[0] === "whoami") { if (brk("server-login")) { console.log("You are not authenticated. Please run wrangler login."); } done(0); }
if (name === "wrangler" && a.slice(0, 2).join(" ") === "deployments list") done(brk("server-account") ? 1 : 0);
if (name === "wrangler") { const r = /RELEASE:([0-9a-f]{40})/.exec(a.join(" "))?.[1]; if (a[0] !== "deploy" || !r) done(2);
  if (brk("deploy")) { log("deploy failed"); done(1); } s.server = r; log("deploy " + r); done(0); }
if (name === "gh") {
  const c = a[0] + " " + a[1];
  if (c === "auth status") done(0);
  if (a[0] === "api" && a[1] === "repos/Riye-web/SystemBoost") { if (brk("gh-read")) { console.error("HTTP 403: Resource not accessible"); done(1); } done(0, brk("gh-write") ? "false" : "true"); }
  if (c === "release view" && a[2] === "${prev}") done(brk("gh-release") ? 1 : 0, "{}");
  if (c === "run list" && brk("gh-runs")) { console.error("HTTP 403: Resource not accessible"); done(1); }
  if (c === "run list") { const at = opt("--commit"), b = opt("--branch"), ref = b === "main" ? "refs/heads/main" : "refs/tags/" + b;
    if (!origin(ref)) done(0); const id = b === "main" ? "101" : "202"; s.runs[id] ??= { conclusion: "", at }; done(0, id); }
  const run = s.runs[a[2]], kind = a[2] === "101" ? "ci" : "release";
  if (c === "run view") done(0, run.conclusion);
  if (c === "run rerun") { log("rerun " + kind); run.conclusion = ""; done(0); }
  if (c === "run watch") { if (!run.conclusion) { run.conclusion = brk(kind) ? "failure" : "success"; log(kind + " " + run.conclusion); if (kind === "release" && run.conclusion === "success" && !released(STORE, "Riye-web/SystemBoost", "${TAG}")) { const k = JSON.parse(readFileSync(${JSON.stringify(join(top, "repo", PUBLIC_FILE))}, "utf8")); putRelease(STORE, "Riye-web/SystemBoost", "${TAG}", buildFiles({ version: "${version}", publicKeys: [k.update, k.next] })); } } done(run.conclusion === "success" ? 0 : 1); }
  // the release itself: CI leaves a draft, the real sign_release.mjs downloads, signs and publishes it
  const R = released(STORE, "Riye-web/SystemBoost", "${TAG}"), shown = R && R.files.filter(n => n !== "SHA256SUMS.txt" || !brk("files"));
  const p = pretend(STORE, a, brk);
  if (p) { if (a[1] === "upload" || a[1] === "edit") log(a[1] + (p.code ? " failed" : " ok"));
    if (a[0] === "api" && brk("files") && p.out.startsWith("[")) p.out = JSON.stringify(JSON.parse(p.out).map(r => ({ ...r, assets: r.assets.filter(x => x.name !== "SHA256SUMS.txt") })));
    if (p.err) console.error(p.err); done(p.code, p.out); }
  if (c === "release view") { if (!R) done(1); const names = shown;
    done(0, JSON.stringify({ isDraft: R.draft, isPrerelease: false, url: "https://example.invalid/r", assets: names.map(n => ({ name: n, url: s.url + "/feed/" + n })) })); }
  if (c === "release list") done(0, (R ? ["${TAG}"] : []).concat("${prev}").join("\\n"));
}
log("UNKNOWN " + name + " " + a.join(" ")); done(9);
`);
write(join(top, "shim.cs"), `using System; using System.Diagnostics; using System.IO; using System.Linq;
class P { static int Main(string[] a) { var i = new ProcessStartInfo("node", "\\"" + ${JSON.stringify(join(top, "shim.mjs"))} + "\\" " + Path.GetFileNameWithoutExtension(Process.GetCurrentProcess().MainModule.FileName) + " " + string.Join(" ", a.Select(x => "\\"" + x.Replace("\\"", "\\\\\\"") + "\\""))); i.UseShellExecute = false; var p = Process.Start(i); p.WaitForExit(); return p.ExitCode; } }`);
const bin = join(top, "bin"); mkdirSync(bin);
execFileSync(join(process.env.WINDIR, "Microsoft.NET/Framework64/v4.0.30319/csc.exe"), ["/nologo", "/out:" + join(bin, "gh.exe"), join(top, "shim.cs")]);
copyFileSync(join(bin, "gh.exe"), join(bin, "choice.exe"));
write(join(bin, "npm.cmd"), `@node "${join(top, "shim.mjs")}" npm %*\r\n`);
write(join(top, "appdata/npm/wrangler.cmd"), `@node "${join(top, "shim.mjs")}" wrangler %*\r\n`);

const web = createServer((q, r) => {
  const s = load();
  if (q.url === "/version") {
    if (s.break.includes("version")) { r.writeHead(500); return r.end(); }
    if (!s.server) { r.writeHead(404); return r.end("{}"); }
    r.writeHead(200, { "content-type": "application/json" }); return r.end(JSON.stringify({ release: s.server }));
  }
  r.writeHead(200, { "content-type": "application/json" }); r.end(JSON.stringify({ Assets: [{ Version: version, Type: "Full" }] }));
});
await new Promise(r => web.listen(0, "127.0.0.1", r));
const url = "http://127.0.0.1:" + web.address().port;

// ------------------------------------------------------------ a fresh set of repositories
let repo, site, okCommit, okSite, cmd;
const unix = p => p.replace(/\\/g, "/");
function fresh() {
  for (const d of ["origin.git", "repo", "site", "releases"]) rmSync(join(top, d), { recursive: true, force: true });
  writeFileSync(LOG, ""); writeFileSync(S, JSON.stringify({ break: [], answers: [], runs: {}, server: "", url }));
  const o = join(top, "origin.git"); repo = join(top, "repo"); site = join(top, "site");
  execFileSync("git", ["clone", "--quiet", "--bare", "--shared", "--single-branch", "--branch", "main", src, o]);
  git(o, "fetch", "--quiet", "--no-tags", src, "HEAD:refs/heads/candidate");
  git(o, "fetch", "--quiet", "--no-tags", siteSrc, "HEAD:refs/heads/site-candidate", "refs/remotes/origin/gh-pages:refs/heads/gh-pages");
  const tags = git(o, "tag").split(/\r?\n/).filter(t => t && t !== prev);
  if (tags.length) git(o, "tag", "-d", ...tags);
  // the app's folder and the site's are two worktrees of one repository, as on the owner's PC
  execFileSync("git", ["clone", "--quiet", "--shared", "--branch", "candidate", o, repo]);
  git(repo, "worktree", "add", "--quiet", "-b", "site-candidate", site, "origin/site-candidate");
  for (const d of [repo, site]) assert.equal(resolve(git(d, "remote", "get-url", "origin")), resolve(o));
  // every push is logged, and refused while the rehearsal wants that step to fail
  write(join(o, "hooks/update"), `#!/bin/sh\nif grep -q "\\"push:$1\\"" "${unix(S)}"; then echo "push $1 refused" >> "${unix(LOG)}"; exit 1; fi\necho "push $1" >> "${unix(LOG)}"\n`);
  // the long checks left out: prerelease_check.ps1 keeps only its terms and site parts, the server keeps two tests
  const pre = join(repo, "build/windows/prerelease_check.ps1");
  copyFileSync(pre, join(repo, "build/windows/prerelease_check_real.ps1"));
  writeFileSync(pre, `param([string]$Version, [string]$SiteRef, [string]$Terms = "dry", [string]$Base, [string]$Only)
Add-Content "${LOG}" "precheck $Only"
if ((Get-Content "${S}" -Raw) -match '"check"') { exit 1 }
$o = if ($Only) { (($Only -split ",") | Where-Object { $_ -ne "version" }) -join "," } else { "terms" }
if ($SiteRef) { & powershell -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot\\prerelease_check_real.ps1" -Only $o -Terms $Terms -SiteRef $SiteRef } else { & powershell -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot\\prerelease_check_real.ps1" -Only $o -Terms $Terms }
exit $LASTEXITCODE
`);
  const w = join(repo, "server/license-worker");
  for (const f of readdirSync(w)) if (/^test_.*\.mjs$/.test(f) && !["test_terms_meta.mjs", "test_metrics.mjs"].includes(f)) rmSync(join(w, f));
  write(join(w, "test_zz_rehearsal.mjs"), `import { readFileSync } from "node:fs"; process.exit(readFileSync(${JSON.stringify(S)}, "utf8").includes('"servertest"') ? 1 : 0);\n`);
  // release day is a later day than the draft's: drafted again as of yesterday, and the site built from that text
  const day = d => new Date(Date.now() + 9 * 36e5 + d * 864e5).toISOString().slice(0, 10), terms = JSON.parse(readFileSync(join(repo, "app/SystemBoost.App/Assets/terms.json"), "utf8")).versions;
  assert.ok(terms.at(-1).pending, "the rehearsal needs an agreement revision that waits for its release day");
  if (terms.at(-1).noticeDate >= day(0) && terms.at(-2).version < day(-1)) {
    execFileSync("node", [join(repo, "server/license-worker/terms_meta.mjs"), "stamp", "--draft", "--today", day(-1)], { stdio: "pipe" });
    execFileSync("node", [join(repo, "server/license-worker/build_admin.mjs")], { stdio: "pipe" });
  }
  execFileSync("python", ["-X", "utf8", "-I", "src/build.py", join(repo, "app/SystemBoost.App/Assets/eula.txt")], { cwd: site, stdio: "pipe" });
  git(site, "add", "-u"); if (git(site, "status", "--porcelain")) git(site, "commit", "-q", "-m", "Rehearsal: the site of this agreement");
  // throwaway signing keys of this rehearsal, made by the real tool, in place of whatever the repository has
  for (const p of PLACES) { const f = join(repo, p.file); writeFileSync(f, readFileSync(f, "utf8").replace(p.re, () => p.put(""))); }
  writeFileSync(join(repo, PUBLIC_FILE), JSON.stringify({ serial: 0, compat: "", flags: "", update: "", next: "", chain: [] }, null, 2) + "\n");
  keyDir = join(top, "keys" + ++round);
  execFileSync("node", [join(repo, "tools/signing/owner_keys.mjs"), "make", "--dir", keyDir, "--to", join(top, "usb" + round)], { env: { ...process.env, SB_REHEARSAL: "1" }, input: "rehearsal only passphrase\nrehearsal only passphrase\n", stdio: ["pipe", "pipe", "pipe"] });
  git(repo, "add", "-A"); git(repo, "commit", "-q", "-m", "Rehearsal: long checks left out");
  okCommit = git(repo, "rev-parse", "HEAD"); okSite = git(site, "rev-parse", "HEAD");
  cmd = make("release.cmd", 3);
}
function make(name, days) {
  const out = join(top, name);
  execFileSync("powershell", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", join(repo, "build/windows/new_release_cmd.ps1"), "-Kind", "release", "-Version", version, "-Commit", okCommit, "-RepoDir", repo,
    "-ReleaseBranch", "candidate", "-SiteCommit", okSite, "-SiteDir", site, "-SiteBranch", "site-candidate", "-PrevTag", prev, "-ValidDays", String(days), "-ServerUrl", url, "-Out", out], { stdio: "pipe" });
  return out;
}
const ASK = join(top, "ask");
let n = 0;
/** One double-click. brk: what fails this time; answers: to the Y/N questions (then Y). Returns {code, text}. */
async function click(what, { brk = [], answers = [], file = cmd, keys = keyDir, code, says }) {
  save(s => { s.break = brk; s.answers = answers; });
  const env = { ...process.env, PATH: bin + ";" + process.env.PATH, APPDATA: join(top, "appdata"), SB_REHEARSAL: "1", SB_KEY_DIR: keys };
  for (const k of Object.keys(env)) if (k === "Path" && k !== "PATH") delete env[k];
  const t0 = Date.now(), p = spawn("cmd.exe", ["/d", "/c", file], { cwd: top, env, stdio: ["ignore", "pipe", "pipe"], windowsHide: true });
  let text = ""; for (const s of [p.stdout, p.stderr]) { s.setEncoding("utf8"); s.on("data", d => text += d); }
  rmSync(ASK, { force: true });
  let hidden = "";
  const key = setInterval(() => {   // a key is pressed half a second after choice started to wait
    if (!existsSync(ASK) || key.busy) return;
    key.busy = true;
    setTimeout(() => { if (!/[가-힣][^\n]*\[Y,N\]\?\s*$/.test(text)) hidden = text.trim().split("\n").at(-1); rmSync(ASK, { force: true }); key.busy = false; }, 500);
  }, 50);
  const got = await new Promise(r => p.on("close", r));
  clearInterval(key);
  assert.equal(hidden, "", `${what}: choice waited for a key, but the question was not on the screen yet`);
  if (got !== code || !text.includes(says) || /is not recognized|내부 또는 외부 명령|CategoryInfo|At line:/.test(text)) { console.error(text + "\n--- log\n" + logLines().join("\n")); assert.fail(`${what}: exit ${got} (wanted ${code}), wanted the words: ${says}`); }
  console.log(`ok    ${what} (${Math.round((Date.now() - t0) / 1000)} s)`); n++;
  return text;
}
const origin = ref => { try { return git(join(top, "origin.git"), "rev-parse", "--verify", "--quiet", ref + "^{commit}"); } catch { return ""; } };
const eq = (a, b, what) => { assert.deepEqual(a, b, what); n++; };
const pushes = () => [count(/^push refs\/heads\/main$/), count(/^push refs\/tags\/\S+$/), count(/^push refs\/heads\/gh-pages$/), count(/^deploy [0-9a-f]{40}$/)];

try {
  // ------------------------------------------------------------ 1. one file, stopped at every point and started again
  fresh();
  const main0 = origin("refs/heads/main"), pages0 = origin("refs/heads/gh-pages");
  await click("expired before the release: refused", { file: make("expired.cmd", -2), code: 1, says: "까지만 써요" });
  // what this PC may not do is said first, before the checks
  for (const [b, says] of [["gh-read", "읽지 못했어요"], ["gh-write", "읽기만 할 수 있고"], ["gh-release", "이전 릴리스(" + prev + ")를 읽지 못했어요"], ["server-login", "wrangler login"], ["server-account", "판매자 서버를 찾지 못했어요"]])
    await click("no access (" + b + "): said at once, nothing changed", { brk: [b], code: 1, says });
  eq([count(/^precheck/), count(/^choice/), git(repo, "status", "--porcelain"), origin("refs/heads/write-check")], [0, 0, "", ""], "before any check or question, and the write test leaves nothing behind");
  await click("no signing keys on this PC: stopped before anything", { keys: join(top, "no-keys"), code: 1, says: "서명할 수 없어요" });
  await click("a failed check changes nothing", { brk: ["check"], code: 1, says: "출시 전 검사에서 실패한" });
  await click("N at the question changes nothing", { answers: ["N"], code: 1, says: "출시하지 않았어요. 아무것도" });
  eq([origin("refs/heads/main"), origin("refs/heads/gh-pages"), git(repo, "rev-parse", "HEAD"), git(repo, "status", "--porcelain")], [main0, pages0, okCommit, ""], "nothing pushed, nothing changed");
  // the PC went off in the middle of the stamp and of a site build
  execFileSync("node", [join(repo, "server/license-worker/terms_meta.mjs"), "stamp"], { stdio: "pipe" });
  writeFileSync(join(site, "license.html"), "half a page");
  await click("a stamp and a site build cut off half way; then main cannot be pushed", { brk: ["push:refs/heads/main"], code: 1, says: "main에 올리지 못했어요" });
  eq([git(repo, "log", "-1", "--format=%s"), git(site, "log", "-1", "--format=%s"), origin("refs/heads/main")], ["Terms: stamp the agreement on release day", "Site: rebuilt from the agreement stamped on release day", main0], "stamped and rebuilt, nothing pushed");
  eq(git(repo, "stash", "list").split("\n").length, 2, "what was left half way is kept in git stash (one entry per folder)");
  const release = git(repo, "rev-parse", "HEAD"), siteHead = git(site, "rev-parse", "HEAD");
  await click("pushed, CI fails", { brk: ["ci"], code: 1, says: "GitHub 빌드나 테스트가 실패했어요" });
  eq([origin("refs/heads/main"), origin("refs/tags/" + TAG), load().server], [release, "", ""], "main pushed, no tag, the server as it was");
  await click("GitHub refuses to list the runs: said as that, not as 'no build'", { brk: ["gh-runs"], code: 1, says: "물어보지 못했어요" });
  await click("CI failed before, not run again", { answers: ["Y", "N"], code: 1, says: "GitHub 빌드나 테스트가 실패했어요" });
  // the server first: the app and the site ask it for things only the new one answers
  await click("CI run again and passes; a server test fails", { brk: ["servertest"], code: 1, says: "서버 테스트가 실패해서" });
  await click("the deploy fails", { brk: ["deploy"], code: 1, says: "서버를 올리지 못했어요" });
  await click("the server cannot be asked: nothing is deployed over it, nothing is released", { brk: ["version"], code: 1, says: "확인하지 못했어요" });
  eq([count(/^deploy [0-9a-f]{40}$/), origin("refs/tags/" + TAG), load().server], [0, "", ""], "no deploy while the server's state is unknown, and no tag without the server");
  await click("deployed; the tag cannot be pushed", { brk: ["push:refs/tags/" + TAG], code: 1, says: "태그를 올리지 못했어요" });
  eq([load().server, origin("refs/tags/" + TAG), origin("refs/heads/gh-pages")], [release, "", pages0], "server at the release, app and site not out yet");
  await click("the tag goes up, the release build fails", { brk: ["release"], code: 1, says: "출시 빌드가 실패했어요" });
  eq(origin("refs/tags/" + TAG), release, "the tag is on the release commit");
  const checks = count(/^precheck $/);
  await click("tag already there: the failed build run again, but a file is missing", { brk: ["files"], code: 1, says: "SHA256SUMS.txt 파일이 없어요" });
  const draft = () => { const r = released(STORE, "Riye-web/SystemBoost", TAG); return [r.draft, r.files.includes("SystemBoost-" + version + "-update.json")]; };
  eq(draft(), [true, false], "the release is hidden and not signed");
  await click("the release files cannot be downloaded", { brk: ["download"], code: 1, says: "서명하지 못했거나" });
  await click("the signature cannot be uploaded", { brk: ["upload"], code: 1, says: "서명을 올리지 못했어요" });
  eq(draft(), [true, false], "still hidden");
  await click("signed, but not published", { brk: ["edit"], code: 1, says: "릴리스를 공개하지 못했어요" });
  eq(draft(), [true, true], "signed, still hidden");
  await click("signed and hidden: not published without a yes", { answers: ["Y", "N"], code: 1, says: "공개하지 않았어요" });
  eq(draft(), [true, true], "still hidden");
  await click("release complete; the site cannot be pushed", { brk: ["push:refs/heads/gh-pages"], code: 1, says: "사이트를 올리지 못했어요" });
  await click("the site goes up; the notice log cannot be pushed", { brk: ["push:refs/heads/main"], code: 1, says: "계약을 알린 기록을 남기지 못했어요" });
  eq(origin("refs/heads/gh-pages"), siteHead, "site up");
  eq([load().server, git(repo, "log", "-1", "--format=%s")], [release, "Terms: log the notices of " + version], "server at the release, notices logged on this PC");
  await click("only the notice log is left, also after the file's last day", { file: make2(), code: 0, says: "출시가 끝났어요" });
  eq(origin("refs/heads/main"), git(repo, "rev-parse", "HEAD"), "main has the notices");
  const before = logLines().length, p = pushes();
  await click("everything done: nothing is done again", { code: 0, says: "출시가 끝났어요" });
  eq([pushes(), logLines().slice(before).filter(l => !/^choice/.test(l))], [p, []], "no push, no deploy, no check");
  eq([p, count(/^precheck $/), git(repo, "stash", "list").split("\n").length], [[2, 1, 1, 1], checks, 2], "main twice (release, notices), tag, site and server once each; no full check after the tag");
  eq([git(repo, "rev-list", "--count", okCommit + "..HEAD"), git(site, "rev-list", "--count", okSite + "..HEAD")], ["2", "1"], "one stamp, one notice log, one site rebuild");
  const meta = JSON.parse(readFileSync(join(repo, "app/SystemBoost.App/Assets/terms.json"), "utf8")).versions.at(-1);
  const day = new Date(Date.now() + 9 * 36e5).toISOString().slice(0, 10);
  eq([meta.noticeDate, meta.notices.every(x => x.date >= meta.noticeDate), meta.noticeDate <= day], [meta.version, true, true], "one notice date for every channel, the day it was stamped");
  eq([git(repo, "log", "-2", "--format=%ae"), git(site, "log", "-1", "--format=%ae")], [Array(2).fill(git(repo, "log", "-1", "--format=%ae", okCommit)).join("\n"), git(repo, "log", "-1", "--format=%ae", okCommit)], "the commits made here carry the tested commit's address");
  eq([meta.pending, meta.notices.map(x => x.channel)], [undefined, ["app", "server-terms", "site", "release-notes"]], "stamped, four notices");

  // ------------------------------------------------------------ 2. one click, nothing in the way
  fresh();
  await click("one double-click does the whole release", { code: 0, says: "출시가 끝났어요" });
  const l = logLines(), pos = re => l.findIndex(x => re.test(x));
  eq([/^push refs\/heads\/main$/, /^ci success/, /^deploy [0-9a-f]{40}$/, /^push refs\/tags\//, /^release success/, /^upload ok/, /^edit ok/, /^push refs\/heads\/gh-pages$/].map(pos).every((x, i, a) => x >= 0 && (!i || x > a[i - 1])), true, "main, CI, the server, the tag, the draft, its signature, published, the site");
  eq([count(/^push refs\/heads\/main$/), l.findLastIndex(x => /^push refs\/heads\/main$/.test(x)) > pos(/^push refs\/heads\/gh-pages$/), count(/^upload/), count(/^edit/)], [2, true, 1, 1], "the notice log last; signed once, published once");
  const R = released(STORE, "Riye-web/SystemBoost", TAG);
  eq([R.draft, R.latest, R.by["SystemBoost-" + version + "-update.json"], R.by["SHA256SUMS.txt"]], [false, true, "owner", "github-actions[bot]"], "public and the latest, signed here, built by CI");
  // hidden on purpose afterwards (the rollback .cmd): a double-click on this file does not bring it back by itself
  pretend(STORE, ["release", "edit", TAG, "--repo", "Riye-web/SystemBoost", "--draft=true"]);
  await click("a release hidden on purpose stays hidden without a yes", { answers: ["Y", "N"], code: 1, says: "공개하지 않았어요" });
  eq(released(STORE, "Riye-web/SystemBoost", TAG).draft, true, "still hidden");
  await click("and is public again after one", { answers: ["Y", "Y"], code: 0, says: "출시가 끝났어요" });
  eq([released(STORE, "Riye-web/SystemBoost", TAG).draft, count(/^upload/)], [false, 1], "published with the signature it had");
  eq([pushes(), load().server, origin("refs/tags/" + TAG)], [[2, 1, 1, 1], git(repo, "rev-parse", "HEAD~1"), git(repo, "rev-parse", "HEAD~1")], "the same end");

  // ------------------------------------------------------------ 3. what it must not touch
  // a newer release is on the server: the older one is not put over it
  const o = join(top, "origin.git"), later = git(repo, "commit-tree", "-p", "HEAD", "-m", "a later release", "HEAD^{tree}");
  git(repo, "push", "--quiet", "origin", later + ":refs/heads/main"); save(s => { s.server = later; });
  await click("a later release on main and on the server stays", { code: 0, says: "더 새 버전" });
  eq([load().server, origin("refs/heads/main")], [later, later], "still the later one");
  save(s => { s.server = "0".repeat(39) + "1"; });
  await click("a server version this PC does not know is not overwritten", { code: 1, says: "이 PC가 모르는 버전" });
  fresh();
  git(o, "update-ref", "refs/tags/" + TAG, origin("refs/heads/main"));
  await click("the tag on another commit: refused", { code: 1, says: "이 파일의 커밋이 아니에요" });
  git(o, "update-ref", "-d", "refs/tags/" + TAG);
  git(repo, "tag", "-d", TAG);
  const other = git(repo, "commit-tree", "-p", origin("refs/heads/main"), "-m", "someone else's work", okCommit + "^{tree}");
  git(repo, "push", "--quiet", "origin", other + ":refs/heads/main");
  await click("main has other work: not overwritten", { code: 1, says: "덮어쓰지 않고 멈췄어요" });
  eq(origin("refs/heads/main"), other, "main untouched");
  git(o, "update-ref", "refs/heads/main", main0);
  writeFileSync(join(repo, "README.md"), "my unsaved work");
  await click("uncommitted work of someone's: stopped, kept", { code: 1, says: "커밋하지 않은 변경" });
  eq([readFileSync(join(repo, "README.md"), "utf8"), git(repo, "stash", "list")], ["my unsaved work", ""], "left as it was");
  git(repo, "checkout", "--quiet", "--", "README.md");
  git(repo, "commit", "--quiet", "--allow-empty", "-m", "something new");
  await click("the folder moved on from the tested commit: refused", { code: 1, says: "시험한 커밋이 아니에요" });
  eq(count(/^UNKNOWN/), 0, "every call to a stand-in was one it knows");
  console.log(`release rehearsal passed (${n} checks)`);
} finally {
  web.close();
  if (process.argv.includes("--keep")) console.log("kept: " + top); else rmSync(top, { recursive: true, force: true });
}
// The same file as `cmd` with its last day in the past (the generator wants the tested commits checked out, which after
// a stamp they are not).
function make2() {
  const f = join(top, "late.cmd"), t = readFileSync(cmd, "utf8");
  assert.ok(/\$VALID_UNTIL = '\d{8}'/.test(t));
  writeFileSync(f, t.replace(/\$VALID_UNTIL = '\d{8}'/, () => "$VALID_UNTIL = '20200101'"));
  return f;
}
