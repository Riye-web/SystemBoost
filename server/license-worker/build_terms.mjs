// Regenerates src/terms_page.js (GET /terms) from the app's licence agreement: app/SystemBoost.App/Assets/eula.txt
// (the agreement, Korean only: SystemBoost is sold in Korea only) and Eula.Version from Services/Eula.cs. Run after
// changing either:  node build_terms.mjs   (test_terms.mjs fails while the module is stale)
//
// The page is what the app shows on its agreement screen, so the sales page (/help, EULA Article 1) can carry a
// change for the 30 days Article 13 asks for. The text files use only: lines before the first "## " (dates and the
// seller), "## " article headings, "! " for a line the app shows in bold, and plain lines. Every character is
// HTML-escaped here; anything else stops the build.
import { readFileSync, writeFileSync } from "node:fs";
import { resolve } from "node:path";
import { fileURLToPath } from "node:url";

const esc = s => s.replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const ASSETS = "../../app/SystemBoost.App/Assets/";

export function version() {
  const cs = readFileSync(new URL("../../app/SystemBoost.App/Services/Eula.cs", import.meta.url), "utf8");
  const m = /public const string Version = "(\d{4}-\d{2}-\d{2})";/.exec(cs);
  if (!m) throw new Error("Eula.Version not found in Eula.cs");
  return m[1];
}

export function textToHtml(text) {
  const lines = text.replace(/^﻿/, "").replace(/\r\n?/g, "\n").split("\n").map(l => l.trimEnd());
  const head = [], body = [], toc = [];
  for (const line of lines) {
    if (!line) continue;
    if (line.startsWith("## ")) {
      const t = line.slice(3).trim();
      if (!t) throw new Error("an empty heading");
      const id = "a" + (toc.length + 1);
      toc.push({ id, text: t });
      body.push('<h2 id="' + id + '">' + esc(t) + "</h2>");
      continue;
    }
    if (/^#|^\s/.test(line)) throw new Error("not understood here: " + line);
    const strong = line.startsWith("! ");
    const p = (strong ? '<p class="em">' : "<p>") + esc(strong ? line.slice(2) : line) + "</p>";
    (toc.length ? body : head).push(p);
  }
  if (toc.length < 10) throw new Error("fewer than 10 articles: is this the agreement?");
  return { head: head.join("\n"), body: body.join("\n"), toc };
}

const TEXT = {
  title: "SystemBoost 사용권 계약", help: "고객센터", helpHref: "/help", privacy: "개인정보 처리방침", privacyHref: "/privacy", toc: "목차",
  lead: v => "SystemBoost는 Windows용 프로그램이에요. 앱의 동의 화면에 나오는 사용권 계약 그대로예요(판 " + v + ", 앱 0.8.18부터). 2027년 1월 1일에 바뀌는 조항의 요약은 고객센터의 '사용권 계약 변경 안내'에 있어요.",
  notice: "/help#terms",
};

const koDate = ymd => { const [y, m, d] = ymd.split("-").map(Number); return `${y}년 ${m}월 ${d}일`; };   // as terms_meta.mjs koDate

// The revisions announced in terms.json with a summary (Article 13: what changes, from when), newest first.
export function revisionBox(meta) {
  const vs = (meta?.versions || []).filter(v => Array.isArray(v.summary) && v.summary.length).reverse();
  if (!vs.length) return "";
  return '<div class="meta rev"><b>사용권 계약 개정 안내</b>' + vs.map(v =>
    "<p>" + esc(koDate(v.effectiveDate) + " 시행 (" + koDate(v.noticeDate) + "에 알림, 판 " + v.version + "). 시행일 전에는 바뀌기 전 계약이 적용돼요.") + "</p><ul>" +
    v.summary.map(s => "<li>" + esc(s) + "</li>").join("") + "</ul>").join("") + "</div>";
}

// The whole page; __NONCE__ is this request's CSP nonce (support.js termsPage()). No script.
// opts.meta: terms.json (the revision box); opts.archived: an earlier version, kept at /terms?v=<version>.
export function page(text, v, opts = {}) {
  const doc = textToHtml(text), t = TEXT;
  const toc = '<nav class="toc" aria-label="' + esc(t.toc) + '"><b>' + esc(t.toc) + "</b><ol>" +
              doc.toc.map(s => '<li><a href="#' + s.id + '">' + esc(s.text) + "</a></li>").join("") + "</ol></nav>";
  return `<!DOCTYPE html>
<html lang="ko">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>${esc(t.title)}</title>
<style nonce="__NONCE__">
:root{--bg:#0b0b0c;--card:#141416;--line:#2a2a2e;--text:#e8e6e3;--muted:#8b8a88;--accent:#ff7a1a}
*{box-sizing:border-box}
body{background:var(--bg);color:var(--text);font-family:system-ui,-apple-system,"Segoe UI","Malgun Gothic",sans-serif;max-width:900px;margin:0 auto;padding:24px 16px 64px;line-height:1.65;overflow-wrap:anywhere}
header{display:flex;align-items:baseline;justify-content:space-between;gap:12px;flex-wrap:wrap;font-size:14px}
header .brand{color:var(--accent);font-weight:700}header nav{display:flex;gap:16px;flex-wrap:wrap}
a{color:var(--accent)}
h1{color:var(--accent);font-size:26px;margin:20px 0 12px}h2{font-size:19px;margin:32px 0 10px;padding-top:12px;border-top:1px solid var(--line)}
p{margin:6px 0}.lead{color:var(--muted);font-size:14px}.em{font-weight:700}
.meta{background:var(--card);border:1px solid var(--line);border-radius:12px;padding:10px 16px;margin:16px 0;font-size:14px}
.rev ul{margin:4px 0 8px;padding-left:20px}
.toc{background:var(--card);border:1px solid var(--line);border-radius:12px;padding:12px 16px;margin:18px 0;font-size:14px}.toc ol{margin:6px 0 0;padding-left:22px}
</style>
</head>
<body>
<header><span class="brand">SystemBoost</span><nav><a href="${t.helpHref}">${esc(t.help)}</a><a href="${t.privacyHref}">${esc(t.privacy)}</a></nav></header>
<main>
<h1>${esc(t.title)}</h1>
${opts.archived ? '<p class="lead">' + esc("이전 판 " + v + "의 사용권 계약이에요. 새 판에 아직 동의하지 않은 사용자에게는 새 판의 시행일 전까지 이 판이 적용돼요.") + ' <a href="/terms">지금 판 보기</a></p>'
                : '<p class="lead">' + esc(t.lead(v)) + ' <a href="' + t.notice + '">요약 보기</a></p>\n' + revisionBox(opts.meta)}
<div class="meta">
${doc.head}
</div>
${toc}
${doc.body}
</main>
</body>
</html>
`;
}

// The same revision on /help (the sales page, EULA Article 1): a box support.js helpPage() puts above the older
// change box until 30 days after the effective date. Static HTML, every value escaped, no script.
export function helpNotice(meta) {
  const v = (meta?.versions || []).find(x => x.version === meta.current);
  if (!v || !Array.isArray(v.summary) || !v.summary.length) return { html: "", until: 0 };
  const [y, m, d] = v.effectiveDate.split("-").map(Number);
  const until = Date.UTC(y, m - 1, d + 30) - 9 * 3600 * 1000;   // 00:00 KST, 30 days after the effective date
  const html = '<div id="termsNext" class="box terms"><b>' + esc("사용권 계약 개정 안내 · " + koDate(v.effectiveDate) + " 시행") + "</b><p>" +
    esc(koDate(v.noticeDate) + "에 알렸어요. 시행일 전에는 바뀌기 전 계약이 적용돼요. 앱은 바뀐 계약을 보여 주고 다시 동의를 받아요. 동의하지 않아도 시행일 전까지는 그대로 쓸 수 있고, 시행일부터 쓰지 않기로 하면 이미 결제한 대금은 관계 법령과 사용권 계약에 따라 돌려받기를 요청할 수 있어요.") +
    "</p><ul>" + v.summary.map(s => "<li>" + esc(s) + "</li>").join("") + '</ul><a href="/terms">' + esc("바뀐 사용권 계약 전문 보기") + "</a></div>";
  return { html, until };
}

export function build() {
  const read = name => readFileSync(new URL(ASSETS + name, import.meta.url), "utf8");
  const v = version(), meta = JSON.parse(read("terms.json"));
  const archive = {};
  for (const a of meta.versions) if (a.file && a.file !== "eula.txt") archive[a.version] = page(read(a.file), a.version, { archived: true });
  return "// Generated by build_terms.mjs from app/SystemBoost.App/Assets/eula.txt, terms.json and Eula.Version - edit those instead.\n" +
         "export const TERMS_VERSION = " + JSON.stringify(v) + ";\n" +
         "export const TERMS_HTML = " + JSON.stringify(page(read("eula.txt"), v, { meta })) + ";\n" +
         "// Earlier versions, binding for users who have not agreed to the current one before its effective date (GET /terms?v=<version>).\n" +
         "export const TERMS_ARCHIVE = " + JSON.stringify(archive) + ";\n" +
         "// The current revision's box on /help and the moment (ms) it stops being shown.\n" +
         "export const TERMS_HELP_NOTICE = " + JSON.stringify(helpNotice(meta)) + ";\n";
}

const self = resolve(fileURLToPath(import.meta.url)).toLowerCase();
if (process.argv[1] && resolve(process.argv[1]).toLowerCase() === self) {
  writeFileSync(new URL("./src/terms_page.js", import.meta.url), build());
  console.log("src/terms_page.js written");
}
