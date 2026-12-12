// Rehearses the rollback .cmd (templates/rollback.cmd.template) against a pretend GitHub in a temporary folder: gh and
// choice are stand-ins first in PATH, nothing real is reached. As in rehearse_release.mjs, the key only comes once the
// question can be read. Also tries values new_release_cmd.ps1 must refuse.
//   node build/windows/rehearse_rollback.mjs            (Windows; about a minute)
import assert from "node:assert/strict";
import { execFileSync, spawn, spawnSync } from "node:child_process";
import { copyFileSync, existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url)), top = mkdtempSync(join(tmpdir(), "sb-rollback-"));
const MAIN = "Riye-web/SystemBoost", REL = "Riye-web/SystemBoost-releases", BAD = "v0.9.0", GOOD = "v0.8.22";
const S = join(top, "state.json"), LOG = join(top, "log.txt");
const load = () => JSON.parse(readFileSync(S, "utf8")), log = () => readFileSync(LOG, "utf8").split(/\r?\n/).filter(Boolean);
writeFileSync(join(top, "shim.mjs"), `
import { appendFileSync, existsSync, readFileSync, writeFileSync } from "node:fs";
const ASK = ${JSON.stringify(join(top, "ask"))};
const [name, ...a] = process.argv.slice(2), s = JSON.parse(readFileSync(${JSON.stringify(S)}, "utf8")), c = a[0] + " " + a[1];
const done = (code, out = "", err = "") => { writeFileSync(${JSON.stringify(S)}, JSON.stringify(s)); if (out) console.log(out); if (err) console.error(err); process.exit(code); };
const opt = n => a[a.indexOf(n) + 1], brk = b => s.break.includes(b), say = l => appendFileSync(${JSON.stringify(LOG)}, l + "\\n");
if (name === "choice") {
  const m = a.indexOf("/m"); if (m >= 0) process.stdout.write(a[m + 1]); if (!a.includes("/n")) process.stdout.write(" [" + opt("/c").split("").join() + "]?");
  writeFileSync(ASK, "x"); for (let i = 0; i < 400 && existsSync(ASK); i++) await new Promise(r => setTimeout(r, 25));
  const x = s.answers.shift(), i = opt("/c").indexOf(x); say("choice " + x); done(i + 1); }
if (c === "auth status") done(brk("login") ? 1 : 0);
if (brk("net")) done(1, "", "error connecting to api.github.com");
if (c === "repo view") s.repos[a[2]] ? done(0, "{}") : done(1, "", "GraphQL: Could not resolve to a Repository with the name '" + a[2] + "'.");
const repo = s.repos[opt("--repo")], r = repo?.[a[2]];
if (c === "release view" && opt("--json") === "assets" && brk("assets")) done(1, "", "error connecting to api.github.com");
if (c === "release view") r ? done(0, JSON.stringify(opt("--json") === "assets" ? { assets: [{ name: "releases.win.json" }, ...(r.unsigned ? [] : [{ name: "SystemBoost-" + a[2].slice(1) + "-update.json" }])] } : { isDraft: r.draft, isPrerelease: r.pre })) : done(1, "", "release not found");
if (c === "release edit") {
  say("edit " + opt("--repo").split("/")[1] + " " + a[2] + " " + a.slice(5).join(" "));
  if (!r || brk("edit:" + opt("--repo") + ":" + a[2])) done(1, "", "HTTP 403");
  if (a.includes("--draft=true")) { r.draft = true; r.latest = false; } if (a.includes("--draft=false")) r.draft = false;
  if (a.includes("--latest")) { for (const x of Object.values(repo)) x.latest = false; r.latest = true; } done(0);
}
const m = /^repos\\/(.+)\\/releases\\/latest$/.exec(a[1] || "");
if (a[0] === "api" && m) done(0, brk("latest") ? "v9.9.9" : Object.entries(s.repos[m[1]]).find(([, x]) => x.latest && !x.draft)?.[0] || "");
say("UNKNOWN " + name + " " + a.join(" ")); done(9);
`);
writeFileSync(join(top, "shim.cs"), `using System; using System.Diagnostics; using System.IO; using System.Linq;
class P { static int Main(string[] a) { var i = new ProcessStartInfo("node", "\\"" + ${JSON.stringify(join(top, "shim.mjs"))} + "\\" " + Path.GetFileNameWithoutExtension(Process.GetCurrentProcess().MainModule.FileName) + " " + string.Join(" ", a.Select(x => "\\"" + x.Replace("\\"", "\\\\\\"") + "\\""))); i.UseShellExecute = false; var p = Process.Start(i); p.WaitForExit(); return p.ExitCode; } }`);
const bin = join(top, "bin"); mkdirSync(bin);
execFileSync(join(process.env.WINDIR, "Microsoft.NET/Framework64/v4.0.30319/csc.exe"), ["/nologo", "/out:" + join(bin, "gh.exe"), join(top, "shim.cs")]);
copyFileSync(join(bin, "gh.exe"), join(bin, "choice.exe"));

const gen = (name, extra = []) => {
  const out = join(top, name);
  const r = spawnSync("powershell", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", join(here, "new_release_cmd.ps1"), "-Kind", "rollback", "-BadVersion", "0.9.0", "-GoodVersion", "0.8.22", "-Out", out, ...extra], { encoding: "utf8" });
  return { out, code: r.status, text: r.stdout + r.stderr };
};
const rel = (o = {}) => ({ draft: false, pre: false, latest: false, ...o });
const world = (bad = { latest: true }, good = {}) => ({ [MAIN]: { [BAD]: rel(bad), [GOOD]: rel(good) } });
let n = 0;
/** One double-click on the file. Returns the pretend GitHub's releases and the changes made. */
async function click(what, file, { repos, brk = [], answers, code, says }) {
  writeFileSync(S, JSON.stringify({ repos: repos || load().repos, break: brk, answers })); writeFileSync(LOG, "");
  const env = { ...process.env, PATH: bin + ";" + process.env.PATH };
  for (const k of Object.keys(env)) if (k === "Path") delete env[k];
  const p = spawn("cmd.exe", ["/d", "/c", file], { cwd: top, env, stdio: ["ignore", "pipe", "pipe"], windowsHide: true });
  let text = ""; for (const s of [p.stdout, p.stderr]) { s.setEncoding("utf8"); s.on("data", d => text += d); }
  rmSync(join(top, "ask"), { force: true });
  let hidden = "";
  const key = setInterval(() => {
    if (!existsSync(join(top, "ask")) || key.busy) return;
    key.busy = true;
    setTimeout(() => { if (!/[가-힣][^\n]*\[(Y,N|1,2,3)\]\?\s*$/.test(text)) hidden = text.trim().split("\n").at(-1); rmSync(join(top, "ask"), { force: true }); key.busy = false; }, 400);
  }, 50);
  const got = await new Promise(r => p.on("close", r));
  clearInterval(key);
  assert.equal(hidden, "", `${what}: choice waited for a key, but the question was not on the screen yet`);
  if (got !== code || !text.includes(says) || /is not recognized|내부 또는 외부 명령|CategoryInfo|At line:|UNKNOWN/.test(text + log().join("\n"))) { console.error(text + "\n--- log\n" + log().join("\n")); assert.fail(`${what}: exit ${got} (wanted ${code}), wanted the words: ${says}`); }
  console.log("ok    " + what); n++;
  return { text, repos: load().repos, edits: log().filter(l => l.startsWith("edit ")) };
}
const eq = (a, b, what) => { assert.deepEqual(a, b, what); n++; };
try {
  const ok = gen("rollback.cmd"); assert.equal(ok.code, 0, ok.text);
  const f = ok.out, late = gen("late.cmd", ["-ValidDays", "-1"]).out;
  eq(/VALID_UNTIL|까지만 써요/.test(readFileSync(f, "utf8")), false, "an emergency file has no last day");
  const head = readFileSync(f, "utf8").split("#PSSTART")[0];
  eq([/^[\x00-\x7f]*$/.test(head), /\bgoto\b(?! or call)|^call /m.test(head)], [true, false], "above the marker: ASCII only, no goto or call");

  // nothing is changed
  for (const [what, o] of Object.entries({
    "not logged in": { brk: ["login"], answers: [], says: "로그인이 필요해요" },
    "3 closes": { answers: ["3"], code: 0, says: "닫았어요" },
    "N at the question": { answers: ["1", "N"], says: "바꾸지 않았어요" },
    "no such release": { repos: { [MAIN]: { [GOOD]: rel({ latest: true }) } }, answers: ["1"], says: "찾지 못했어요" },
    "the good version is a draft": { repos: world({ latest: true }, { draft: true }), answers: ["1"], says: "공개된 정식 릴리스가 아니에요" },
    "the good version is missing": { repos: { [MAIN]: { [BAD]: rel({ latest: true }) } }, answers: ["1"], says: "공개된 정식 릴리스가 아니에요" },
    "the good version is a prerelease": { repos: world({ latest: true }, { pre: true }), answers: ["1"], says: "공개된 정식 릴리스가 아니에요" },
    "GitHub does not answer": { brk: ["net"], answers: ["1"], says: "확인하지 못했어요" },
    // CI leaves a draft without the signed list: it is not "hidden by this file", and this file does not publish it
    "2 on a draft that is not signed": { repos: world({ draft: true, unsigned: true }, { latest: true }), answers: ["2"], says: "판매자 서명이 없어요" },
    "2, signed here but not in the release repository": { repos: { ...world({ draft: true }, { latest: true }), [REL]: world({ draft: true, unsigned: true }, { latest: true })[MAIN] }, answers: ["2"], says: "판매자 서명이 없어요" },
    "2, and GitHub does not name the files": { repos: world({ draft: true }, { latest: true }), brk: ["assets"], answers: ["2"], says: "파일을 확인하지 못했어요" },
    "the release repository has the good version only as a draft": { repos: { ...world(), [REL]: world({ latest: true }, { draft: true })[MAIN] }, answers: ["1"], says: "공개된 정식 릴리스가 아니에요" },
  })) {
    const repos = o.repos || world(), r = await click(what + ": nothing changes", o.file || f, { code: 1, ...o, repos });
    eq([r.repos, r.edits], [repos, []], what);
  }

  // hide, hide again, undo, with one repository and with both
  for (const two of [false, true]) {
    const repos = { ...world(), ...(two ? { [REL]: world()[MAIN] } : {}) }, names = Object.keys(repos), w = two ? " (both repositories)" : "";
    let r = await click("1 hides it and the previous version is the latest" + w, f, { repos, answers: ["1", "Y"], code: 0, says: "배포를 멈췄어요" });
    // what comes after the hide is read in an emergency: every line whole, none of it run as a command
    const said = r.text.slice(r.text.indexOf("배포를 멈췄어요")).split(/\r?\n/), lines = readFileSync(f, "utf8").split(/\r?\n/).filter(l => /^  Write-Host ['"]  - .*['"]$/.test(l)).map(l => l.trim().slice(12, -1).replaceAll("$BAD", BAD).replaceAll("$GOOD", GOOD));
    for (const l of lines) assert.ok(said.includes(l), "cut or missing: " + l);
    eq(lines.length >= 3, true, "the advice is there");
    eq(/스위치|공개 키/.test(said.join()), true, "and says whether the remote switch can be used for this version");
    for (const x of names) eq([r.repos[x][BAD], r.repos[x][GOOD]], [rel({ draft: true }), rel({ latest: true })], x);
    r = await click("again: already hidden" + w, f, { answers: ["1", "Y"], code: 0, says: "이미 숨겨져 있어요" });
    eq(r.edits.filter(e => e.includes("--draft")), [], "not hidden twice");
    r = await click("2 publishes it again" + w, f, { answers: ["2", "Y"], code: 0, says: "다시 공개했어요" });
    for (const x of names) eq([r.repos[x][BAD], r.repos[x][GOOD]], [rel({ latest: true }), rel()], x);
  }
  // made long ago: an emergency file still works
  let r = await click("a file made long ago still hides it", late, { repos: world(), answers: ["1", "Y"], code: 0, says: "배포를 멈췄어요" });
  eq([r.repos[MAIN][BAD].draft, r.repos[MAIN][GOOD].latest], [true, true], "hidden by an old file");
  // the release-only repository has the bad version but not the good one: the bad one is hidden there too
  r = await click("the release repository lacks the good version: the bad one is hidden there all the same", f, { repos: { ...world(), [REL]: { [BAD]: rel({ latest: true }) } }, answers: ["1", "Y"], code: 0, says: "배포를 멈췄어요" });
  eq([r.repos[REL][BAD].draft, r.repos[MAIN][BAD].draft, r.repos[MAIN][GOOD].latest], [true, true, true], "hidden in both");
  eq(/릴리스 전용 저장소|SystemBoost-releases/.test(r.text) && r.text.includes(GOOD), true, "and it says the good version is not in the release repository");
  r = await click("and undone again", f, { answers: ["2", "Y"], code: 0, says: "다시 공개했어요" });
  eq(r.repos[REL][BAD].draft, false, "published again there");
  // stopped half way, then started again
  r = await click("hidden, but the previous version cannot be marked", f, { repos: world(), brk: [`edit:${MAIN}:${GOOD}`], answers: ["1", "Y"], code: 1, says: "바꾸지 못했어요" });
  eq(r.repos[MAIN][BAD].draft, true, "hidden");
  await click("started again: the rest is done", f, { answers: ["1", "Y"], code: 0, says: "배포를 멈췄어요" });
  await click("the release repository refuses: said, not swallowed", f, { repos: { ...world(), [REL]: world()[MAIN] }, brk: [`edit:${REL}:${BAD}`], answers: ["1", "Y"], code: 1, says: "바꾸지 못했어요" });
  await click("GitHub names another latest release: said", f, { repos: world(), brk: ["latest"], answers: ["1", "Y"], code: 1, says: "v9.9.9" });
  eq(log().filter(l => /delete/.test(l)), [], "nothing is ever deleted");

  // values that would become code in the file are refused and no file is written
  const repo = join(top, "r");
  execFileSync("git", ["init", "-q", repo]);
  const g = (...a) => execFileSync("git", ["-C", repo, "-c", "user.name=t", "-c", "user.email=t@example.com", ...a], { encoding: "utf8" }).trim();
  mkdirSync(join(repo, "app/SystemBoost.App"), { recursive: true }); writeFileSync(join(repo, "app/SystemBoost.App/SystemBoost.App.csproj"), "<Version>0.9.0</Version>");
  g("add", "-A"); g("commit", "-q", "-m", "x");
  const odd = [["v0.8.22';calc;'", "main", "r"], ["v0.8.22", "main$(calc)", "r"], ["v0.8.22", "main", "r'x"], ["v0.8.22", "main", "r$(calc)"], ["v0.8.22", "main", "r\u2019x"], ["v0.8.22`n", "main", "r"]];
  for (const t of new Set(["v0.8.22", ...odd.map(o => o[0])])) try { g("update-ref", "refs/tags/" + t, "HEAD"); } catch { /* git refuses it too */ }
  for (const [tag, branch, dir] of [["v0.8.22", "main", "r"], ...odd]) {
    const d = join(top, dir), out = join(top, "x.cmd");
    if (!existsSync(d)) execFileSync("git", ["clone", "-q", repo, d]);
    rmSync(out, { force: true });
    const x = spawnSync("powershell", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", join(here, "new_release_cmd.ps1"), "-Kind", "release", "-Version", "0.9.0", "-Commit", "HEAD", "-RepoDir", d, "-ReleaseBranch", branch,
      "-SiteCommit", "HEAD", "-SiteDir", repo, "-SiteBranch", "site", "-PrevTag", tag, "-ServerUrl", "https://x.example", "-Out", out], { encoding: "utf8" });
    const plain = tag === "v0.8.22" && branch === "main" && dir === "r";
    assert.equal(existsSync(out), plain, `${tag} ${branch} ${dir}: ` + x.stdout + x.stderr); n++;
  }
  console.log(`ok    odd tags, branches and folders never reach a .cmd\nrollback rehearsal passed (${n} checks)`);
} finally { rmSync(top, { recursive: true, force: true }); }
