// pricing.html in a real browser against a local pretend /status: every sales state (made by the server's own
// src/sales_state.js, so the format is the real one), the failures, and the page without JavaScript. Headless Edge with
// no GPU, and no address but this PC reachable.
//   node src/test_sale.mjs <app repository> [--shots <folder>]
import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { existsSync, mkdtempSync, readFileSync, writeFileSync } from "node:fs";
import { createServer } from "node:http";
import { setPriority, tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { pathToFileURL } from "node:url";

const repo = resolve(process.argv[2] || assert.fail("the app repository's folder")), shots = process.argv.includes("--shots") ? process.argv[process.argv.indexOf("--shots") + 1] : "";
const { salesState, SALES_LABELS } = await import(pathToFileURL(join(repo, "server/license-worker/src/sales_state.js")));
const NAMES = Object.fromEntries(["monthly", "yearly", "ultra_monthly", "ultra_yearly", "biz_monthly", "biz_yearly", "yearly_x5", "yearly_x10", "ultra_yearly_x5", "ultra_yearly_x10", "biz_yearly_x5", "biz_yearly_x10"].map(p => [p, p]));
// methods: what the server's /order takes (index.js statusRoute): manual links and the old card checkout, never src/pay/
const state = (ov, open = {}) => ({ sales: "live", methods: { card: open.ls || [], manual: open.manual || [] }, state: salesState({ state: "auto", plans: {}, note: "", ...ov }, { manual: [], ls: [], pay: { once: [], sub: [] }, ...open }, NAMES) });
const UNKNOWN = "판매 상태를 확인하지 못했어요", ALL = Object.keys(NAMES), all = { manual: ALL, pay: { once: ["yearly"], sub: ["monthly"] } };

const SELLER = { name: "상호", rep: "대표", address: "주소", email: "a@b.c" };
let answer, asked = 0, seller = SELLER;
const page = readFileSync(new URL("../pricing.html", import.meta.url), "utf8"), API = /const API = "([^"]+)"/.exec(page)[1], WHO = /SELLER = "([^"]+)"/.exec(page)[1];
assert.equal(WHO, "https://systemboost-license.euning97.workers.dev/seller", "and for the seller's details");
assert.equal(API, "https://systemboost-license.euning97.workers.dev/status", "the page asks the licence server");
const web = createServer((q, r) => {
  if (q.url === "/status") { asked++; return answer(r); }
  if (q.url === "/seller") { r.writeHead(seller ? 200 : 503, { "content-type": "application/json" }); return r.end(JSON.stringify(seller || {})); }
  if (!/^\/pricing(-nojs)?\.html/.test(q.url)) { r.writeHead(404); return r.end(); }
  r.writeHead(200, { "content-type": "text/html; charset=utf-8", ...(q.url.includes("nojs") ? { "content-security-policy": "script-src 'none'" } : {}) });
  r.end(page.replace(API, "http://127.0.0.1:" + web.address().port + "/status").replaceAll(WHO, "http://127.0.0.1:" + web.address().port + "/seller"));
});
await new Promise(r => web.listen(0, "127.0.0.1", r));
const base = "http://127.0.0.1:" + web.address().port;
const send = (body, status = 200) => r => { r.writeHead(status, { "content-type": "application/json" }); r.end(typeof body === "string" ? body : JSON.stringify(body)); };

const dir = mkdtempSync(join(tmpdir(), "sb-sale-")), p = spawn("C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe",
  ["--headless=new", "--disable-gpu", "--no-first-run", "--disable-extensions", "--disable-background-networking", "--disable-sync", "--renderer-process-limit=2", "--remote-debugging-port=0",
   "--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1", "--user-data-dir=" + dir, "--window-size=1100,1400", "about:blank"], { stdio: "ignore" });
try { setPriority(p.pid, 10); } catch { /* still runs */ }
const sleep = ms => new Promise(r => setTimeout(r, ms)), portFile = join(dir, "DevToolsActivePort");
for (let i = 0; i < 200 && !existsSync(portFile); i++) await sleep(100);
await sleep(300);
const tab = (await (await fetch(`http://127.0.0.1:${readFileSync(portFile, "utf8").split("\n")[0]}/json`)).json()).find(x => x.type === "page"), ws = new WebSocket(tab.webSocketDebuggerUrl);
await new Promise(r => { ws.onopen = r; });
let id = 0; const wait = new Map(), errors = [];
ws.onmessage = e => { const m = JSON.parse(e.data); if (m.id) { wait.get(m.id)(m); wait.delete(m.id); } else if (m.method === "Runtime.exceptionThrown") errors.push(m.params.exceptionDetails.text); };
const cdp = (method, params = {}) => new Promise(r => { wait.set(++id, r); ws.send(JSON.stringify({ id, method, params })); });
const ev = async x => { const r = (await cdp("Runtime.evaluate", { expression: x, awaitPromise: true, returnByValue: true })).result; assert.ok(!r.exceptionDetails, JSON.stringify(r.exceptionDetails)); return r.result.value; };
const look = () => ev(`(() => { const q = s => [...document.querySelectorAll(s)]; return { title: document.querySelector("#sale-state b").textContent, code: document.getElementById("sale-state").dataset.state,
  open: q("[data-buy]").filter(b => !b.disabled).map(b => b.dataset.buy), buttons: q("[data-buy]").length, note: document.getElementById("sale-note").hidden ? "" : document.getElementById("sale-note").textContent,
  says: Object.fromEntries(q("[data-sale-plan]").map(e => [e.dataset.salePlan, e.textContent])) }; })()`);
let n = 0;
async function see(what, a, want, { path = "/pricing.html", ms = 700 } = {}) {
  answer = a; asked = 0;
  await cdp("Page.navigate", { url: base + path + "?" + ++n });
  await sleep(ms);
  const got = await look();
  for (const k of Object.keys(want)) assert.deepEqual(got[k], want[k], what + ": " + k + " " + JSON.stringify(got));
  assert.equal(got.buttons, 12, "six plans and six bundles");
  if (shots) writeFileSync(join(shots, `sale-${String(n).padStart(2, "0")}.png`), Buffer.from((await cdp("Page.captureScreenshot", {})).result.data, "base64"));
  console.log("ok    " + what);
  return got;
}
const safe = { title: UNKNOWN, code: "unknown", open: [], note: "" };
try {
  await cdp("Runtime.enable"); await cdp("Page.enable");
  for (const s of ["preparing", "paused", "maintenance"]) await see(SALES_LABELS[s] + ": nothing to buy, whatever is set up", send(state({ state: s }, all)), { title: SALES_LABELS[s], code: s, open: [] });
  await see("무료 다운로드 가능", send(state({})), { title: "무료 다운로드 가능", code: "free", open: [] });
  let g = await see("수동 결제 가능: only the plans with a link", send(state({}, { manual: ["yearly", "yearly_x5"] })), { title: "수동 결제 가능", open: ["yearly", "yearly_x5"] });
  assert.equal(g.says.yearly, "직접 결제"); assert.equal(g.says.monthly, "지금은 살 수 없어요");
  await ev(`document.querySelector('[data-buy="monthly"]').click()`); assert.equal(await ev("location.hash"), "", "a disabled button does nothing");
  await ev(`document.querySelector('[data-buy="yearly"]').click()`); assert.equal(await ev("location.hash"), "#buy", "an open one leads to the steps in the app");
  // a payment company alone: the app cannot order it, so the site opens nothing either (as SalesState.cs)
  for (const pay of [{ once: ["yearly", "ultra_yearly"], sub: [] }, { once: [], sub: ["monthly"] }, { once: ALL, sub: ALL }])
    await see("only a payment company sells it: closed here as in the app", send(state({}, { pay })), { title: "지금은 살 수 없어요", code: "closed", open: [] });
  g = await see("a payment company next to a payment link: only the link", send(state({}, { manual: ["yearly"], pay: { once: ["yearly", "ultra_yearly"], sub: [] } })), { title: "수동 결제 가능", open: ["yearly"] });
  assert.equal(g.says.yearly, "직접 결제");
  g = await see("정기구독 가능, one plan paused, the seller's note as text", send(state({ plans: { yearly: "paused" }, note: "<img src=x onerror=alert(1)> 곧 열어요" }, { manual: ["yearly", "monthly"], ls: ["monthly"] })),
                { title: "정기구독 가능", open: ["monthly"], note: "판매자 안내: <img src=x onerror=alert(1)> 곧 열어요" });
  assert.equal(g.says.monthly, "정기구독 · 직접 결제");
  // ---- no seller to show, nothing to buy
  assert.ok(await ev(`[...document.querySelectorAll("[data-seller]")].every(b => !b.hidden && b.textContent.includes("주소")) && document.querySelector("[data-seller-missing]").hidden`), "the seller's details are on the page");
  for (const [what, who] of [["nothing filled in", {}], ["the server does not answer", null], ["no address", { name: "상호", email: "a@b.c" }], ["no way to reach them", { name: "상호", address: "주소" }], ["only spaces", { name: " ", address: "주소", email: "a@b.c" }]]) {
    seller = who;
    await see("seller's details, " + what + ": closed", send(state({}, { manual: ALL })), { title: "지금은 살 수 없어요", code: "closed", open: [] });
    if (!who || !Object.keys(who).length) assert.ok(await ev(`!document.querySelector("[data-seller-missing]").hidden`), "says the details are missing");
  }
  seller = SELLER;
  // ---- 계좌이체: "bank" in products[plan].methods and in /status methods.bank, both (the server counts it as "manual")
  const BANK_TEXT = "앱에서 로그인하고 계좌이체를 고르면 입금할 계좌, 금액, 입금자명 코드를 알려 드려요. 48시간 안에 그대로 입금하면 판매자가 확인하고 키를 보내요. 자동으로 다시 결제되지 않아요.";
  const withBank = (st, plans, ...rest) => {   // no third argument: methods.bank = plans; undefined: none at all
    const orders = rest.length ? rest[0] : plans;
    const c = structuredClone(st);
    for (const p of plans) { const x = c.state.products[p]; if (!x.methods.includes("bank")) x.methods.push("bank"); x.buy = true; }
    if (c.state.code === "free") c.state.code = "manual";
    if (orders !== undefined) c.methods.bank = orders;
    return c;
  };
  const words = () => ev(`document.querySelector("#sale-state p").textContent`);
  g = await see("계좌이체 가능: only where the plan and methods.bank both say so", send(withBank(state({}), ["monthly", "yearly"], ["yearly", "ultra_yearly"])), { title: "계좌이체 가능", code: "bank", open: ["yearly"] });
  assert.equal(g.says.yearly, "계좌이체"); assert.equal(g.says.monthly, "지금은 살 수 없어요"); assert.equal(g.says.ultra_yearly, "지금은 살 수 없어요");
  assert.equal(await words(), BANK_TEXT, "the bank transfer steps");
  await see("an older /status without methods.bank: 계좌이체 stays closed", send(withBank(state({}), ["yearly"], undefined)), { title: "지금은 살 수 없어요", code: "closed", open: [] });
  await see("methods.bank not a list: closed", send(withBank(state({}), ["yearly"], "yearly")), { code: "closed", open: [] });
  await see("methods.bank alone, the plan does not say bank: closed", send({ ...state({}), methods: { card: [], manual: [], bank: ALL } }), { code: "free", open: [] });
  g = await see("계좌이체 next to a payment link: both named, the bank text", send(withBank(state({}, { manual: ["yearly"] }), ["yearly", "monthly"])), { title: "계좌이체 가능", code: "bank", open: ["monthly", "yearly"] });
  assert.equal(g.says.yearly, "직접 결제 · 계좌이체"); assert.equal(g.says.monthly, "계좌이체"); assert.equal(await words(), BANK_TEXT);
  g = await see("a payment link only: the manual text stays", send(state({}, { manual: ["yearly"] })), { title: "수동 결제 가능", code: "manual" });
  assert.match(await words(), /^판매자가 직접 확인하는 결제/);
  g = await see("계좌이체 next to 정기구독: 정기구독 named first", send(withBank(state({}, { ls: ["monthly"] }), ["monthly"])), { title: "정기구독 가능", code: "subscription", open: ["monthly"] });
  assert.equal(g.says.monthly, "정기구독 · 계좌이체");
  await see("계좌이체 while paused: nothing", send((st => { st.state.code = "paused"; return st; })(withBank(state({}), ALL.slice(0, 6)))), { code: "paused", open: [] });
  seller = { name: "상호" };
  await see("계좌이체 without the seller's details: closed", send(withBank(state({}), ["yearly"])), { title: "지금은 살 수 없어요", code: "closed", open: [] });
  seller = SELLER;
  // ---- never assumed
  const good = state({}, { manual: ALL });
  await see("an older server (no state)", send({ sales: "live", methods: { card: [], manual: ["yearly"] } }), safe);
  await see("500", send("{}", 500), safe);
  await see("not JSON", send("<html>"), safe);
  await see("JSON null", send("null"), safe);
  await see("a state this page does not know", send({ state: { ...good.state, code: "flash_sale" } }), safe);
  await see("a state named bank: only shown here, never a server code", send({ state: { ...good.state, code: "bank" }, methods: { ...good.methods, bank: ALL } }), safe);
  await see("a state named like a built-in", send({ state: { ...good.state, code: "constructor" } }), safe);
  await see("no products", send({ state: { code: "manual" } }), safe);
  await see("a closed state with products that still say buy", send({ state: { ...good.state, code: "paused" } }), { code: "paused", open: [] });
  await see("an unknown method only", send({ state: { code: "manual", products: { yearly: { buy: true, methods: ["crypto"] }, monthly: { buy: "yes", methods: ["manual"] }, biz_yearly: { buy: true } } }, methods: { manual: ALL, card: ALL } }), { code: "closed", open: [] });
  await see("methods missing: what the app can order is not known", send({ state: good.state }), { code: "closed", open: [] });
  await see("the connection drops", r => r.destroy(), safe);
  // ---- a page left open: asked again when it is looked at, and closed again when the answer fails
  await see("open", send(good), { code: "manual", open: ALL.filter(x => !x.includes("_x")).concat(ALL.filter(x => x.includes("_x"))) });
  answer = send("{}", 503);
  await ev(`(() => { const t = Date.now; Date.now = () => t() + 120000; document.dispatchEvent(new Event("visibilitychange")); })()`); await sleep(500);
  const after = await look(); assert.deepEqual([after.title, after.open], [UNKNOWN, []], "back to the safe state"); console.log("ok    a later failure closes the buttons again");
  await see("without JavaScript", send(good), safe, { path: "/pricing-nojs.html" });
  assert.equal(asked, 0, "no script, no request");
  // last: the browser holds back a second request for an address while the first one still waits
  await see("still waiting: safe", () => {}, safe);
  await see("no answer: given up after 6 seconds", () => {}, safe, { ms: 6800 });
  assert.deepEqual(errors, [], "no script errors");
  console.log(`sales state page tests passed (${n} pages)`);
} finally {
  cdp("Browser.close"); web.closeAllConnections(); web.close();
  await Promise.race([new Promise(r => p.once("exit", r)), sleep(5000)]);
}
process.exit(0);
