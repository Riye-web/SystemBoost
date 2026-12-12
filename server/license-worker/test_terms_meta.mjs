// The licence agreement's versions (terms_meta.mjs): KST days, the effective date, the release gate, the stamp at
// release time and the notice log; and that the app, /terms, /thanks and terms.json name the same version.
//   node test_terms_meta.mjs
import assert from "node:assert/strict";
import { cpSync, mkdtempSync, readFileSync, rmSync, writeFileSync, mkdirSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { pathToFileURL } from "node:url";
import { execFileSync } from "node:child_process";
import { addDays, consentDeadline, daysBetween, earliestEffective, headerLine, isYmd, koDate, kstToday, logNotice,
         normalize, problems, readRepo, sha256Text, stamp } from "./terms_meta.mjs";
import { TERMS_ARCHIVE, TERMS_HTML, TERMS_VERSION } from "./src/terms_page.js";
import { EULA_VERSION } from "./src/purchase_note.js";

// 1. KST days: fixed +09:00, no daylight saving
assert.equal(kstToday(new Date("2026-12-10T14:59:59Z")), "2026-12-10");
assert.equal(kstToday(new Date("2026-12-10T15:00:00Z")), "2026-12-11");
assert.equal(kstToday(new Date("2026-12-31T15:00:00Z")), "2027-01-01");
assert.equal(kstToday(new Date("2026-03-08T16:00:00-07:00")), "2026-03-09", "US DST day");
assert.equal(kstToday(new Date("2026-10-25T00:59:00+01:00")), "2026-10-25", "EU DST day");
assert.equal(addDays("2026-12-10", 37), "2027-01-16");
assert.equal(addDays("2028-01-31", 37), "2028-03-08", "leap year");
assert.equal(addDays("2027-01-31", 37), "2027-03-09", "common year");
assert.equal(daysBetween("2026-12-05", "2027-01-08"), 34);
assert.equal(koDate("2027-01-16"), "2027년 1월 16일");
assert.ok(isYmd("2028-02-29") && !isYmd("2027-02-29") && !isYmd("2027-1-6") && !isYmd("2027-01-32"));
assert.throws(() => addDays("2027-02-30", 1));
const meta0 = { noticeDays: 30, marginDays: 7 };
assert.equal(earliestEffective("2026-12-10", meta0), "2027-01-16");
assert.equal(earliestEffective("2026-12-31", meta0), "2027-02-06");

// 2. hash: the app's TermsRules.Sha256 is the same function (SystemBoost.Terms.Tests checks "abc" too)
assert.equal(sha256Text("abc"), "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
assert.equal(sha256Text("가\r\n나\r\n"), sha256Text("﻿가\n나\n"));
assert.equal(normalize("a\rb"), "a\nb");

// 3. the repository: one version everywhere, the gate passes except for the pending stamp (a branch) or not at all
const repo = readRepo();
const cur = repo.meta.versions.at(-1);
assert.equal(repo.meta.current, cur.version);
for (const [name, v] of Object.entries(repo.consts)) assert.equal(v, cur.version, name + " is terms.json's current version");
assert.equal(TERMS_VERSION, cur.version, "/terms");
assert.equal(EULA_VERSION, cur.version, "/thanks");
assert.equal(cur.sha256, sha256Text(repo.eula), "eula.txt is the current version's text");
assert.ok(normalize(repo.eula).split("\n").includes(headerLine(cur)), "eula.txt names the computed effective date");
assert.ok(daysBetween(cur.noticeDate, cur.effectiveDate) >= 37, "30 days' notice + 7");
const today = cur.noticeDate > kstToday() ? cur.noticeDate : kstToday();
const p = problems({ ...repo, today });
assert.deepEqual(p.filter(s => !/still pending/.test(s)), [], "the repository passes the gate (a pending version aside)");
for (const v of repo.meta.versions) if (v.file && v.file !== "eula.txt") {
  assert.equal(sha256Text(repo.archives[v.file]), v.sha256, v.file);
  assert.ok(TERMS_ARCHIVE[v.version]?.includes("이전 판 " + v.version), "/terms?v=" + v.version + " is built");
}
assert.ok(TERMS_HTML.includes("사용권 계약 개정 안내") && TERMS_HTML.includes(koDate(cur.effectiveDate) + " 시행"), "/terms announces the revision");
// the 0.8.22 notice is logged with what it did and did not reach
const v1205 = repo.meta.versions.find(v => v.version === "2026-12-05");
assert.deepEqual(v1205.notices.map(n => n.channel), ["app", "server-terms", "site", "release-notes"]);
assert.ok(v1205.notices.every(n => n.sha256 === v1205.sha256 && n.date === "2026-12-05"));
assert.ok(/e-mail/.test(v1205.noticeGaps), "the missing channels are written down");
// who must agree by when
assert.equal(consentDeadline(repo.meta, "2026-12-05"), cur.effectiveDate);
assert.equal(consentDeadline(repo.meta, "2026-11-20"), "2027-01-08");
assert.equal(consentDeadline(repo.meta, cur.version), null);

// 4. the gate on made-up files
const text = "시행일: 2026년 11월 6일\n개정 시행일: 2027년 1월 16일 (제5조 제4항)\n## 제1조 (x)\n본문\n";
const good = () => ({
  meta: { schema: 1, noticeDays: 30, marginDays: 7, current: "2026-12-10", versions: [
    { version: "2026-11-06", initial: true, noticeDate: "2026-11-06", effectiveDate: "2026-11-06", sha256: "0".repeat(64), notices: [] },
    { version: "2026-12-05", noticeDate: "2026-12-05", effectiveDate: "2027-01-08", sha256: sha256Text("old"), file: "terms/eula-2026-12-05.txt", notices: [] },
    { version: "2026-12-10", noticeDate: "2026-12-10", effectiveDate: "2027-01-16", file: "eula.txt", articles: "제5조 제4항", sha256: sha256Text(text), notices: [] }] },
  eula: text, archives: { "terms/eula-2026-12-05.txt": "old" },
  consts: { a: "2026-12-10", b: "2026-12-10" }, today: "2026-12-10" });
assert.deepEqual(problems(good()), [], "a consistent set passes");
const refuse = (mut, re, what) => { const x = good(); mut(x); const out = problems(x); assert.ok(out.some(s => re.test(s)), what + ": " + JSON.stringify(out)); };
refuse(x => { x.today = "2026-12-09"; }, /after today/, "notice date in the future (KST)");
refuse(x => { x.meta.versions[2].effectiveDate = "2027-01-08"; x.eula = x.eula.replace("1월 16일", "1월 8일"); x.meta.versions[2].sha256 = sha256Text(x.eula); }, /less than 30 days/, "under 30 days");
refuse(x => { x.meta.versions[2].effectiveDate = "2027-01-12"; x.eula = x.eula.replace("1월 16일", "1월 12일"); x.meta.versions[2].sha256 = sha256Text(x.eula); }, /before notice \+ 30 \+ 7/, "under the margin");
refuse(x => { x.eula += "한 줄 더\n"; }, /eula\.txt changed/, "text changed without a version");
refuse(x => { x.archives["terms/eula-2026-12-05.txt"] = "edited"; }, /does not match/, "an earlier text edited");
refuse(x => { delete x.archives["terms/eula-2026-12-05.txt"]; }, /missing/, "an earlier text missing");
refuse(x => { x.consts.b = "2026-12-05"; }, /b is 2026-12-05/, "versions disagree");
refuse(x => { x.meta.current = "2026-12-05"; }, /not the last version/, "current is not the last");
refuse(x => { x.meta.versions[2].pending = true; }, /still pending/, "not stamped");
refuse(x => { x.eula = x.eula.replace("개정 시행일: 2027년 1월 16일 (제5조 제4항)\n", ""); x.meta.versions[2].sha256 = sha256Text(x.eula); }, /no header line/, "no header line");
refuse(x => { x.meta.versions[2].version = "2026-12-04"; }, /unique and in order/, "order");
refuse(x => { x.meta.versions[2].notices.push({ date: "2026-12-09", channel: "app", sha256: "a".repeat(64) }); }, /before the notice date/, "a notice before the notice date");
refuse(x => { x.meta.noticeDays = 14; }, /at least 30/, "fewer than 30 days");
// a bug-fix release long after: nothing changed, nothing to do
assert.deepEqual(problems({ ...good(), today: "2027-06-01" }), [], "later releases pass untouched");

// 5. stamp and notice on a copy of the files
const dir = mkdtempSync(join(tmpdir(), "terms-"));
try {
  const root = pathToFileURL(dir + "/");
  const A = "app/SystemBoost.App/";
  mkdirSync(join(dir, A, "Assets/terms"), { recursive: true });
  mkdirSync(join(dir, A, "Services"), { recursive: true });
  mkdirSync(join(dir, "server/license-worker/src"), { recursive: true });
  const meta = JSON.parse(readFileSync(new URL("../../app/SystemBoost.App/Assets/terms.json", import.meta.url), "utf8"));
  const last = meta.versions.at(-1);
  last.pending = true; delete last.restamp; last.notices = [];
  writeFileSync(join(dir, A, "Assets/terms.json"), JSON.stringify(meta, null, 2));
  cpSync(new URL("../../app/SystemBoost.App/Assets/terms", import.meta.url), join(dir, A, "Assets/terms"), { recursive: true });
  writeFileSync(join(dir, A, "Assets/eula.txt"), readFileSync(new URL("../../app/SystemBoost.App/Assets/eula.txt", import.meta.url), "utf8").replace(/\r?\n/g, "\r\n"));
  writeFileSync(join(dir, A, "Services/Eula.cs"), `    public const string Version = "${last.version}";\n`);
  writeFileSync(join(dir, "server/license-worker/src/purchase_note.js"), `export const EULA_VERSION = "${last.version}";\n`);
  const day = addDays(last.version, 5);
  writeFileSync(join(dir, "server/license-worker/src/terms_page.js"), `export const TERMS_VERSION = "${day}";\n`);   // as rebuilt by the real stamp

  assert.ok(problems({ ...readRepo(root), today: day }).some(s => /still pending/.test(s)), "pending: refused");
  assert.throws(() => logNotice(root, "app", day), /stamp the version first/);
  const r = stamp(root, day);
  assert.deepEqual(r, { changed: true, from: last.version, version: day, effectiveDate: addDays(day, 37) });
  const after = readRepo(root);
  assert.deepEqual(problems({ ...after, today: day }), [], "stamped: the gate passes");
  assert.ok(problems({ ...after, today: addDays(day, -1) }).some(s => /after today/.test(s)), "and not a day earlier");
  assert.ok(after.eula.includes("\r\n") && after.eula.includes(headerLine(after.meta.versions.at(-1))), "line ends kept, header rewritten");
  assert.equal(after.consts["Eula.cs Version"], day);
  assert.equal(after.consts["purchase_note.js EULA_VERSION"], day);
  // the release was put off: stamping again the next day moves the dates while nothing was announced
  const next = addDays(day, 1);
  writeFileSync(join(dir, "server/license-worker/src/terms_page.js"), `export const TERMS_VERSION = "${next}";\n`);
  assert.equal(stamp(root, next).version, next);
  assert.deepEqual(problems({ ...readRepo(root), today: next }), []);
  // once a channel carried it, the version never moves again
  assert.equal(logNotice(root, "app", next, "0.8.23 consent screen"), true);
  assert.equal(logNotice(root, "app", next), false, "logged once");
  assert.equal(logNotice(root, "server-terms", next), true);
  assert.deepEqual(stamp(root, addDays(next, 1)), { changed: false, version: next, reason: "already announced" });
  const logged = readRepo(root).meta.versions.at(-1).notices;
  assert.deepEqual(logged.map(n => [n.date, n.channel]), [[next, "app"], [next, "server-terms"]]);
  assert.ok(logged.every(n => n.sha256 === sha256Text(readRepo(root).eula)), "each notice carries the text hash");
  assert.throws(() => logNotice(root, "App Store", next), /channel/);
  // the command line refuses with exit code 1
  writeFileSync(join(dir, A, "Assets/eula.txt"), readRepo(root).eula + "바뀐 줄\r\n");
  let code = 0;
  try { execFileSync(process.execPath, ["terms_meta.mjs", "check", "--root", dir, "--today", next], { cwd: new URL(".", import.meta.url), stdio: "pipe" }); }
  catch (e) { code = e.status; assert.match(String(e.stderr), /release refused[\s\S]*eula\.txt changed/); }
  assert.equal(code, 1, "check exits 1 when refused");
} finally { rmSync(dir, { recursive: true, force: true }); }

console.log("terms meta tests passed");
