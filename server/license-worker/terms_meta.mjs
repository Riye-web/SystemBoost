// The licence agreement's versions: one source of truth, app/SystemBoost.App/Assets/terms.json, next to the text the
// app ships (eula.txt) and the earlier texts it keeps (Assets/terms/eula-<version>.txt). The app, GET /terms
// (build_terms.mjs) and the site (gh-pages src/build.py) all read these files, so their versions cannot drift; the
// gate below fails when they do.
//
//   node terms_meta.mjs check  [--today YYYY-MM-DD]   the release gate (build/windows/check_terms_gate.ps1 runs it)
//   node terms_meta.mjs stamp  [--today YYYY-MM-DD] [--draft]
//                                                     at release time: notice date = today (KST), effective date
//                                                     computed, header line, hash and version constants rewritten,
//                                                     src/terms_page.js rebuilt. --draft does the same but keeps
//                                                     the version pending (the gate refuses it), for a branch
//   node terms_meta.mjs notice <channel> [--date YYYY-MM-DD] [--note text]
//                                                     after a channel went live: log it (date, channel, text hash)
//   node terms_meta.mjs dates  [--today YYYY-MM-DD]   prints today (KST) and the earliest effective date
//
// Dates are KST calendar days ("YYYY-MM-DD", fixed +09:00, no daylight saving). Article 13 asks for the change to be
// announced 30 days before it is in force; the effective date is notice + noticeDays + marginDays (30 + 7). The 7 days
// cover a release, server deploy and site push that land on different days, users who open the app or the sales page
// only weekly, and the 7-day general notice of the FTC's 전자상거래 표준약관 제3조, so the 30 days are never short
// whichever way the first and last day are counted (민법 제157조: the first day is not counted).
//
// A release that does not change the agreement needs nothing here: the gate passes while eula.txt still has the hash
// of the current version. Changing the text means adding a version with "pending": true (README.md, "사용권 계약의 판과 개정").
import { createHash } from "node:crypto";
import { existsSync, readFileSync, writeFileSync } from "node:fs";
import { resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

export const DAY_MS = 24 * 60 * 60 * 1000;
const KST_MS = 9 * 60 * 60 * 1000;
const YMD = /^(\d{4})-(\d{2})-(\d{2})$/;

/** The text as hashed: UTF-8 without BOM, line ends turned into LF. */
export const normalize = text => String(text).replace(/^﻿/, "").replace(/\r\n?/g, "\n");
export const sha256Text = text => createHash("sha256").update(normalize(text), "utf8").digest("hex");

function parseYmd(s) {
  const m = YMD.exec(String(s));
  if (!m) throw new Error("not a date (YYYY-MM-DD): " + s);
  const t = Date.UTC(+m[1], +m[2] - 1, +m[3]);
  if (new Date(t).toISOString().slice(0, 10) !== s) throw new Error("no such day: " + s);
  return t;
}
export const isYmd = s => { try { parseYmd(s); return true; } catch { return false; } };
/** Today's date in Korea for an instant (default: now). */
export const kstToday = (now = new Date()) => new Date(now.getTime() + KST_MS).toISOString().slice(0, 10);
export const addDays = (ymd, n) => new Date(parseYmd(ymd) + n * DAY_MS).toISOString().slice(0, 10);
export const daysBetween = (from, to) => Math.round((parseYmd(to) - parseYmd(from)) / DAY_MS);
/** The earliest effective date for a notice given on `notice` (KST). */
export const earliestEffective = (notice, meta) => addDays(notice, meta.noticeDays + meta.marginDays);
/** "2027-01-16" -> "2027년 1월 16일" */
export function koDate(ymd) {
  parseYmd(ymd);
  const [y, m, d] = ymd.split("-").map(Number);
  return `${y}년 ${m}월 ${d}일`;
}
/** The agreement's header line for a version. */
export const headerLine = v => `개정 시행일: ${koDate(v.effectiveDate)} (${v.articles})`;
const HEADER = /^개정 시행일: (\d{4})년 (\d{1,2})월 (\d{1,2})일 \((.*)\)$/;

// ---------------------------------------------------------------- the gate (pure)
/**
 * Everything wrong with a set of terms files, as Korean-free English lines (empty = release may go).
 * input: { meta, eula (text of eula.txt), archives: {file: text}, consts: {eulaCs, purchaseNote, termsPage}, today }
 */
export function problems({ meta, eula, archives = {}, consts = {}, today }) {
  const out = [];
  const bad = s => out.push(s);
  if (meta?.schema !== 1) return ["terms.json: unknown schema"];
  if (!(meta.noticeDays >= 30)) bad("terms.json: noticeDays must be at least 30 (Article 13)");
  if (!(meta.marginDays >= 0)) bad("terms.json: marginDays missing");
  const vs = meta.versions || [];
  if (!vs.length) return [...out, "terms.json: no versions"];
  for (let i = 0; i < vs.length; i++) {
    const v = vs[i];
    for (const k of ["version", "noticeDate", "effectiveDate"]) if (!isYmd(v[k])) bad(`${v.version}: ${k} is not a date`);
    if (i > 0 && !(v.version > vs[i - 1].version)) bad(`${v.version}: versions must be unique and in order`);
    if (v.noticeDate !== v.version) bad(`${v.version}: the version is its notice date, got ${v.noticeDate}`);
    if (!isYmd(v.noticeDate) || !isYmd(v.effectiveDate)) continue;
    if (v.noticeDate > today) bad(`${v.version}: notice date ${v.noticeDate} is after today ${today} (KST)`);
    if (!v.initial && daysBetween(v.noticeDate, v.effectiveDate) < meta.noticeDays)
      bad(`${v.version}: effective ${v.effectiveDate} is less than ${meta.noticeDays} days after notice ${v.noticeDate}`);
    for (const n of v.notices || []) {
      if (!isYmd(n.date) || !n.channel || !/^[0-9a-f]{64}$/.test(n.sha256 || "")) bad(`${v.version}: a notice needs date, channel and sha256`);
      else if (n.date < v.noticeDate) bad(`${v.version}: notice ${n.channel} dated before the notice date`);
    }
    if (v.file && v.file !== "eula.txt") {
      if (!(v.file in archives)) bad(`${v.version}: ${v.file} is missing`);
      else if (sha256Text(archives[v.file]) !== v.sha256) bad(`${v.version}: ${v.file} does not match its sha256`);
    }
  }
  const cur = vs[vs.length - 1];
  if (meta.current !== cur.version) bad(`terms.json: current ${meta.current} is not the last version ${cur.version}`);
  if (cur.pending) bad(`${cur.version}: still pending; run "node terms_meta.mjs stamp" in the release, after which the notice date is the release day`);
  if (isYmd(cur.noticeDate) && isYmd(cur.effectiveDate) && !cur.initial &&
      daysBetween(cur.noticeDate, cur.effectiveDate) < meta.noticeDays + meta.marginDays)
    bad(`${cur.version}: effective ${cur.effectiveDate} is before notice + ${meta.noticeDays} + ${meta.marginDays} days (${earliestEffective(cur.noticeDate, meta)})`);
  if (cur.file !== "eula.txt") bad(`${cur.version}: the current version's file must be eula.txt`);
  const hash = sha256Text(eula ?? "");
  if (cur.sha256 !== hash) bad(`eula.txt changed (sha256 ${hash.slice(0, 12)}) but terms.json says ${String(cur.sha256).slice(0, 12)} for ${cur.version}: add a pending version, then stamp`);
  if (!cur.initial && isYmd(cur.effectiveDate) && !normalize(eula ?? "").split("\n").includes(headerLine(cur)))
    bad(`eula.txt has no header line "${headerLine(cur)}"`);
  for (const [name, v] of Object.entries(consts)) if (v !== cur.version) bad(`${name} is ${v}, terms.json is ${cur.version}`);
  return out;
}

/**
 * Who agreed to what may still use the app under it: the day re-consent becomes required for someone whose last
 * agreement is `accepted` (the earliest effective date among the newer versions), or null when nothing newer exists.
 * Mirrors TermsRules.ConsentDeadline in the app.
 */
export function consentDeadline(meta, accepted) {
  const newer = meta.versions.filter(v => !accepted || v.version > accepted);
  if (!newer.length) return null;
  return newer.map(v => v.effectiveDate).sort()[0];
}

// ---------------------------------------------------------------- files
const here = new URL(".", import.meta.url);
export const REPO = new URL("../../", here);
const P = {
  meta: "app/SystemBoost.App/Assets/terms.json",
  assets: "app/SystemBoost.App/Assets/",
  eulaCs: "app/SystemBoost.App/Services/Eula.cs",
  purchaseNote: "server/license-worker/src/purchase_note.js",
  termsPage: "server/license-worker/src/terms_page.js",
};
const at = (root, p) => new URL(p, root);
const readText = (root, p) => readFileSync(at(root, p), "utf8");

export function readRepo(root = REPO) {
  const meta = JSON.parse(readText(root, P.meta));
  const eula = readText(root, P.assets + "eula.txt");
  const archives = {};
  for (const v of meta.versions) if (v.file && v.file !== "eula.txt" && existsSync(at(root, P.assets + v.file))) archives[v.file] = readText(root, P.assets + v.file);
  const grab = (p, re) => { try { return re.exec(readText(root, p))?.[1] ?? "(missing)"; } catch { return "(missing)"; } };
  const consts = {
    "Eula.cs Version": grab(P.eulaCs, /public const string Version = "([^"]+)";/),
    "purchase_note.js EULA_VERSION": grab(P.purchaseNote, /export const EULA_VERSION = "([^"]+)";/),
    "terms_page.js TERMS_VERSION": grab(P.termsPage, /export const TERMS_VERSION = "([^"]+)";/),
  };
  return { meta, eula, archives, consts };
}

const writeMeta = (root, meta) => writeFileSync(at(root, P.meta), JSON.stringify(meta, null, 2) + "\n");

/**
 * Release time: the pending version (or the current one while no notice is logged for it) gets today's date as its
 * version and notice date, the effective date notice + noticeDays + marginDays, its header line in eula.txt, the text
 * hash, and the version constants in Eula.cs and purchase_note.js. Returns what changed. A version that has a
 * logged notice is never moved again.
 */
export function stamp(root, today, { draft = false } = {}) {
  const meta = JSON.parse(readText(root, P.meta));
  const cur = meta.versions[meta.versions.length - 1];
  if (!cur.pending && (cur.notices || []).length) return { changed: false, version: cur.version, reason: "already announced" };
  if (!cur.pending && cur.noticeDate === today) return { changed: false, version: cur.version, reason: "already stamped today" };
  if (!cur.pending && !cur.restamp) return { changed: false, version: cur.version, reason: "not pending" };
  const prev = meta.versions[meta.versions.length - 2];
  if (prev && !(today > prev.version)) throw new Error(`today ${today} is not after the previous version ${prev.version}`);
  const old = cur.version, oldLine = headerLine(cur);
  cur.version = today; cur.noticeDate = today; cur.effectiveDate = earliestEffective(today, meta);
  meta.current = today;
  let eula = readText(root, P.assets + "eula.txt");
  const eol = eula.includes("\r\n") ? "\r\n" : "\n";
  const lines = eula.split(eol);
  const i = lines.findIndex(l => l === oldLine || (HEADER.test(l) && HEADER.exec(l)[4] === cur.articles));
  if (i < 0) throw new Error("eula.txt has no header line for " + old + ": " + oldLine);
  lines[i] = headerLine(cur);
  eula = lines.join(eol);
  writeFileSync(at(root, P.assets + "eula.txt"), eula);
  cur.sha256 = sha256Text(eula);
  if (draft) cur.pending = true;  // a branch keeps its dates current; the release stamps for real
  else { delete cur.pending; cur.restamp = true; }   // may move again until a notice is logged
  writeMeta(root, meta);
  for (const [p, re] of [[P.eulaCs, /(public const string Version = ")[^"]+(";)/], [P.purchaseNote, /(export const EULA_VERSION = ")[^"]+(";)/]]) {
    if (!existsSync(at(root, p))) continue;
    const t = readText(root, p);
    if (!re.test(t)) throw new Error("no version constant in " + p);
    writeFileSync(at(root, p), t.replace(re, `$1${today}$2`));
  }
  return { changed: true, from: old, version: today, effectiveDate: cur.effectiveDate };
}

/** Logs that a channel carried the current text (app, server-terms, site, release-notes, help, mail, discord). */
export function logNotice(root, channel, date, note) {
  if (!/^[a-z][a-z-]{1,30}$/.test(channel || "")) throw new Error("channel: lowercase words, e.g. app, server-terms, site, release-notes");
  if (!isYmd(date)) throw new Error("date: YYYY-MM-DD");
  const meta = JSON.parse(readText(root, P.meta));
  const cur = meta.versions[meta.versions.length - 1];
  if (cur.pending) throw new Error("stamp the version first");
  const sha256 = sha256Text(readText(root, P.assets + "eula.txt"));
  if (sha256 !== cur.sha256) throw new Error("eula.txt does not match the current version");
  cur.notices = cur.notices || [];
  if (cur.notices.some(n => n.channel === channel && n.sha256 === sha256)) return false;
  cur.notices.push(note ? { date, channel, sha256, note } : { date, channel, sha256 });
  delete cur.restamp;
  writeMeta(root, meta);
  return true;
}

// ---------------------------------------------------------------- command line
const self = resolve(fileURLToPath(import.meta.url)).toLowerCase();
if (process.argv[1] && resolve(process.argv[1]).toLowerCase() === self) {
  const [cmd, ...rest] = process.argv.slice(2);
  const opt = name => { const i = rest.indexOf("--" + name); return i >= 0 ? rest[i + 1] : undefined; };
  const today = opt("today") ?? kstToday();
  const root = opt("root") ? pathToFileURL(resolve(opt("root")) + "/") : REPO;
  try {
    if (!isYmd(today)) throw new Error("--today: YYYY-MM-DD");
    if (cmd === "check") {
      const p = problems({ ...readRepo(root), today });
      if (p.length) { console.error("terms gate: release refused\n- " + p.join("\n- ")); process.exit(1); }
      const { meta } = readRepo(root), cur = meta.versions.at(-1);
      console.log(`terms gate: ok (version ${cur.version}, notice ${cur.noticeDate}, effective ${cur.effectiveDate}, today ${today} KST)`);
    } else if (cmd === "stamp") {
      const r = stamp(root, today, { draft: rest.includes("--draft") });
      if (r.changed && root === REPO) {
        const { build } = await import("./build_terms.mjs");
        writeFileSync(new URL("./src/terms_page.js", import.meta.url), build());
      }
      console.log(r.changed ? `stamped ${r.from} -> ${r.version}, effective ${r.effectiveDate}` : `nothing to stamp (${r.version}: ${r.reason})`);
    } else if (cmd === "notice") {
      const ok = logNotice(root, rest[0], opt("date") ?? today, opt("note"));
      console.log(ok ? "notice logged" : "already logged");
    } else if (cmd === "dates") {
      const { meta } = readRepo(root);
      console.log(`today ${today} KST; a notice today is in force from ${earliestEffective(today, meta)} at the earliest`);
    } else {
      console.error("usage: node terms_meta.mjs check|stamp|notice <channel>|dates [--today YYYY-MM-DD] [--date YYYY-MM-DD] [--note text]");
      process.exit(2);
    }
  } catch (e) { console.error("terms: " + e.message); process.exit(1); }
}
