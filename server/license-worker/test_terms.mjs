// GET /terms (the licence agreement as the app shows it) and the change notice on /help (EULA Article 13: a change is
// announced on the sales page and in the app 30 days before it is in force).
//   node test_terms.mjs
import assert from "node:assert/strict";
import { existsSync, readFileSync } from "node:fs";
import { generateKeyPairSync } from "node:crypto";
import worker from "./src/index.js";
import { fakeStats } from "./fake_stats.mjs";
import { build, textToHtml, version } from "./build_terms.mjs";

const kv = new Map();
const { privateKey } = generateKeyPairSync("ec", { namedCurve: "P-256" });
const env = {
  LICENSES: { get: async k => kv.get(k) ?? null, getWithMetadata: async k => ({ value: kv.get(k) ?? null, metadata: null }),
              put: async (k, v) => { kv.set(k, v); }, delete: async k => { kv.delete(k); },
              list: async () => ({ keys: [], list_complete: true }) },
  LICENSE_PRIVATE_KEY: privateKey.export({ type: "pkcs8", format: "pem" }),
  ADMIN_TOKEN: "T".repeat(32),
  STATS: fakeStats().binding,
};
const get = path => worker.fetch(new Request("https://lic.example" + path, { headers: { "CF-Connecting-IP": "10.1.2.3" } }), env);
const eula = name => readFileSync(new URL("../../app/SystemBoost.App/Assets/" + name, import.meta.url), "utf8");

// 1. the module is made from the app's own files
assert.equal(build(), readFileSync(new URL("./src/terms_page.js", import.meta.url), "utf8").replace(/\r\n/g, "\n"),
             "src/terms_page.js is up to date with the app's eula.txt and Eula.Version (run node build_terms.mjs)");
assert.match(version(), /^\d{4}-\d{2}-\d{2}$/);
const purchaseNote = readFileSync(new URL("./src/purchase_note.js", import.meta.url), "utf8");
assert.ok(purchaseNote.includes('"' + version() + '"'), "the /thanks page quotes the same agreement version");

// 2. the page: every line of the Korean agreement, escaped, no script. Korean only: ?lang=en shows the same page.
assert.ok(!existsSync(new URL("../../app/SystemBoost.App/Assets/eula.en.txt", import.meta.url)), "no English agreement in the app");
for (const [path, file, lang, art13] of [["/terms", "eula.txt", "ko", "제13조 (계약의 변경)"], ["/terms?lang=en", "eula.txt", "ko", "제13조 (계약의 변경)"]]) {
  const r = await get(path), html = await r.text();
  assert.equal(r.status, 200, path);
  assert.equal(r.headers.get("content-type"), "text/html; charset=utf-8");
  const csp = r.headers.get("content-security-policy");
  const nonce = /style-src 'nonce-([^']+)'/.exec(csp)?.[1];
  assert.ok(nonce && html.includes('<style nonce="' + nonce + '">') && !html.includes("__NONCE__"), "this load's nonce on the one style");
  assert.ok(csp.startsWith("default-src 'none';") && !/script-src/.test(csp), "no script allowed");
  assert.ok(!/<script/i.test(html), "no script on the page");
  assert.equal(r.headers.get("x-frame-options"), "DENY");
  assert.ok(html.includes('<html lang="' + lang + '">'));
  assert.ok(html.includes(art13), path + ": " + art13);
  const esc = s => s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;").replace(/'/g, "&#39;");
  for (const line of eula(file).replace(/\r\n?/g, "\n").split("\n").map(l => l.trimEnd()).filter(Boolean)) {
    const text = line.startsWith("## ") ? line.slice(3) : line.startsWith("! ") ? line.slice(2) : line;
    assert.ok(html.includes(esc(text)), path + " shows every line of " + file + ": " + text.slice(0, 40));
  }
  assert.equal((html.match(/<h2 id="a\d+">/g) || []).length, (eula(file).match(/^## /gm) || []).length, "one heading per article");
  assert.ok(!/hreflang|lang=en|English|Article \d/.test(html), path + ": no English version, no link to one");
}
assert.ok((await (await get("/terms")).text()).includes("2027년 1월 1일"), "the date of the coming change is on the page");

// 2b. the revision box (terms.json summaries) and the earlier version still binding until the new one is in force
{
  const meta = JSON.parse(eula("terms.json"));
  const html = await (await get("/terms")).text();
  for (const v of meta.versions.filter(v => v.summary))
    for (const s of v.summary) assert.ok(html.includes(s.replace(/&/g, "&amp;").replace(/'/g, "&#39;")), "summary on /terms: " + s.slice(0, 30));
  const old = meta.versions.filter(v => v.file && v.file !== "eula.txt");
  assert.ok(old.length >= 1, "an earlier text is kept");
  for (const v of old) {
    const r = await get("/terms?v=" + v.version), page = await r.text();
    const csp = r.headers.get("content-security-policy"), nonce = /style-src 'nonce-([^']+)'/.exec(csp)?.[1];
    assert.equal(r.status, 200);
    assert.ok(page.includes("이전 판 " + v.version) && page.includes('<a href="/terms">지금 판 보기</a>'), "/terms?v=" + v.version);
    assert.ok(nonce && page.includes('<style nonce="' + nonce + '">') && !/<script/i.test(page), "the same headers and no script");
    for (const line of eula(v.file).replace(/\r\n?/g, "\n").split("\n").filter(Boolean)) {
      const t = line.startsWith("## ") ? line.slice(3) : line.startsWith("! ") ? line.slice(2) : line;
      assert.ok(page.includes(t.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;").replace(/'/g, "&#39;")), v.file + ": " + t.slice(0, 30));
    }
  }
  for (const q of ["?v=", "?v=2099-01-01", "?v=__proto__", "?v=constructor"]) {
    const page = await (await get("/terms" + q)).text();
    assert.ok(!page.includes("이전 판 ") && page.includes("사용권 계약 개정 안내"), "/terms" + q + " is the current page");
  }
}

// 3. the builder escapes and stops on what it does not know
const doc = textToHtml("시행일: <b>\n" + Array.from({ length: 10 }, (_, i) => "## 제" + (i + 1) + "조 (x)\n! 1. \"강조\" & <i>\n2. 보통").join("\n"));
assert.ok(doc.head.includes("&lt;b&gt;") && doc.body.includes('<p class="em">1. &quot;강조&quot; &amp; &lt;i&gt;</p>') && !doc.body.includes("<i>"));
for (const bad of ["### 소제목", " 들여쓴 줄", "# 제목"]) assert.throws(() => textToHtml(Array.from({ length: 10 }, (_, i) => "## 제" + i + "조").join("\n") + "\n" + bad), Error, bad);
assert.throws(() => textToHtml("## 제1조\n본문"), /fewer than 10/);

// 4. /help announces the change and links the full text; Korean only (?lang=en is the same page)
for (const [path, n] of [["/help", 11], ["/help?lang=en", 11]]) {
  const html = await (await get(path)).text();
  assert.ok(html.includes('<div id="terms" class="box terms" hidden>') && html.includes('id="termsNav" href="/terms"') && html.includes('id="termsLink" href="/terms"'), path + ": the notice box and the links");
  assert.ok(!/lang=en|termsNav"\)\.href/.test(html), path + ": the links stay on the Korean /terms");
  assert.ok(html.includes("Date.now() < Date.UTC(2027, 0, 31, 15)"), "shown until the end of January 2027 (KST)");
  const lists = [...html.matchAll(/termsItems: \[([\s\S]*?)\]/g)].map(m => (m[1].match(/^\s*"/gm) || []).length);
  assert.deepEqual(lists, [n], path + ": eleven changed articles, in Korean only");
}
// every article the agreement names for 2027-01-01 is in the Korean notice
const help = await (await get("/help")).text();
const ko = /termsItems: \[([\s\S]*?)\]/.exec(help)[1];
const line2027 = eula("eula.txt").split("\n").find(l => l.startsWith("개정 시행일: 2027년 1월 1일"));
assert.ok(line2027, "the agreement names what changes on 2027-01-01");
for (const art of ["제1조", "제3조 제2항", "제3조 제3항", "제3조 제10항", "제3조 제11항", "제6조의2", "제8조", "제9조 제2항", "제9조 제5항", "제10조 제3항", "제12조의2"]) {
  assert.ok(ko.includes(art + ":") || ko.includes(art + "("), "the notice names " + art);
}
for (const [a, ps] of [["제1조", []], ["제3조", ["제2항", "제3항", "제10항", "제11항"]], ["제6조의2", []], ["제8조", []], ["제9조", ["제2항", "제5항"]], ["제10조", ["제3항"]], ["제12조의2", []]]) {
  assert.ok(line2027.includes(a), "the agreement's 2027-01-01 line names " + a);
  for (const p of ps) assert.ok(line2027.includes(p.replace("제", "")) || line2027.includes(p), a + " " + p);
}

// 5. /help carries the current revision too (terms.json summary, computed dates), above the older box, until
// 30 days after it is in force
{
  const meta = JSON.parse(eula("terms.json")), cur = meta.versions.find(v => v.version === meta.current);
  const { TERMS_HELP_NOTICE } = await import("./src/terms_page.js");
  const html = await (await get("/help")).text();
  const ko = d => { const [y, m, dd] = d.split("-").map(Number); return `${y}년 ${m}월 ${dd}일`; };
  assert.ok(html.includes('<div id="termsNext" class="box terms"><b>사용권 계약 개정 안내 · ' + ko(cur.effectiveDate) + " 시행</b>"), "/help names the effective date");
  assert.ok(html.indexOf('id="termsNext"') < html.indexOf('<div id="terms" class="box terms" hidden>'), "above the older box");
  for (const s of cur.summary) assert.ok(html.includes(s.replace(/&/g, "&amp;").replace(/'/g, "&#39;")), "/help summary: " + s.slice(0, 30));
  const [y, m, d] = cur.effectiveDate.split("-").map(Number);
  assert.equal(TERMS_HELP_NOTICE.until, Date.UTC(y, m - 1, d + 30) - 9 * 3600 * 1000, "shown until 30 days after the effective date (KST)");
  const realNow = Date.now;
  try {
    Date.now = () => TERMS_HELP_NOTICE.until;
    assert.ok(!(await (await get("/help")).text()).includes('id="termsNext"'), "then gone");
  } finally { Date.now = realNow; }
}

console.log("terms tests passed");
