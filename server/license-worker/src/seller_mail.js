// The seller's own mail alert (0.9.3): a new inquiry, a bank-transfer "I paid" (입금 확인 요청), a refund request or an
// account recovery request sends one short mail to the address the owner typed in the dashboard (고객센터 tab,
// '판매자 메일 알림'). Off until the owner turns it on; each kind can be turned off on its own. Works next to the
// Discord alert (seller_alert.js): both can be on.
//
// Stored in KV config:seller_mail = {on, to, kinds: {ticket, deposit, refund, recovery}, panel}; written only when the
// owner saves (panel: the dashboard's origin then, for the link in the mail). The address is never in code, a log line
// or the audit log: logs say "seller mail <kind> sent|failed" and nothing else.
//
// A mail carries only the kind, the ticket / order / request number, the time (KST) and a link to the dashboard: never
// the buyer's e-mail address, name, payer name, memo, message text or IP address.
//
// Sending: Resend (the same API and key as src/mail.js). The sender is SELLER_MAIL_FROM when set, else MAIL_FROM. Without
// a verified domain at Resend, SELLER_MAIL_FROM = "SystemBoost <onboarding@resend.dev>" sends only to the address the
// Resend account was made with: enough for this alert, and it leaves buyer mail (MAIL_FROM) off.
//
// Limits (Stats Durable Object counters, no KV write; this isolate's memory while it cannot be reached):
//   LIMIT.hour mails an hour; the next event that hour sends one summary mail instead, then nothing until the hour ends.
//   Every mail also counts against src/mail.js's day budget (mail:day:<date>, MAIL_DAY), so buyer mail keeps its share.
//   A deposit is mailed once per order code (the "I paid" note and its 입금 확인 ticket are one request).
// Never throws; the caller runs it in ctx.waitUntil, so a slow or failing Resend cannot fail the buyer's request.
import { mailDay } from "./mail.js";

const RESEND = "https://api.resend.com/emails";
export const SELLER_MAIL = { hour: 5, testHour: 5, timeoutMs: 10000, key: "config:seller_mail" };
export const SELLER_MAIL_KINDS = [
  { id: "ticket", ko: "새 문의" },
  { id: "deposit", ko: "입금 확인 요청" },
  { id: "refund", ko: "환불 요청" },
  { id: "recovery", ko: "계정 복구 요청" },
];
const KIND_IDS = SELLER_MAIL_KINDS.map(k => k.id);
const EMAIL_RE = /^[^\s@]{1,64}@[^\s@.]+(?:\.[^\s@.]+)*\.[A-Za-z]{2,}$/;
const REF_RE = /^(?:T|SB)-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$|^[0-9a-f]{8,32}$/;

const fromOf = env => String(env?.SELLER_MAIL_FROM || "").trim() || String(env?.MAIL_FROM || "").trim();
/** Whether this server can send the seller's mail at all: the Resend key and a sender. */
export const sellerMailReady = env => !!(String(env?.RESEND_API_KEY || "").trim() && fromOf(env));

export function checkSellerMail(b) {
  if (!b || typeof b !== "object" || Array.isArray(b)) return { error: "설정이 잘못됐어요" };
  const to = String(b.to ?? "").trim();
  if (to && (to.length > 254 || !EMAIL_RE.test(to))) return { error: "받을 메일 주소를 확인해 주세요" };
  const on = b.on === true;
  if (on && !to) return { error: "알림을 켜려면 받을 메일 주소를 넣어 주세요" };
  const kinds = {};
  for (const k of KIND_IDS) kinds[k] = b.kinds?.[k] !== false;   // a kind not mentioned is on
  const panel = /^https:\/\/[a-z0-9.-]{1,200}(?::\d{1,5})?$/i.test(String(b.panel || "")) ? String(b.panel) : "";
  return { config: { on, to, kinds, panel } };
}
export async function sellerMailConfig(env) {
  let o = null;
  try { o = JSON.parse((await env.LICENSES.get(SELLER_MAIL.key)) || "null"); } catch { /* off */ }
  return (o && checkSellerMail(o).config) || checkSellerMail({}).config;
}

// ---- counters (the Stats object's /take: all or none)
const mem = new Map();
export function _forgetSellerMail() { mem.clear(); }   // tests
async function take(env, items) {
  try {
    const o = env.STATS.get(env.STATS.idFromName("all"));
    const r = await o.fetch("https://stats/take", { method: "POST", body: JSON.stringify({ items }) });
    if (r.ok) { const j = await r.json(); if (j?.ok === true) return true; if (j?.ok === false) return false; }
  } catch { /* memory below */ }
  const now = Date.now(), n = it => { const m = mem.get(it.name); return m && m.exp > now ? m.n : 0; };
  if (items.some(it => n(it) + 1 > it.max)) return false;
  for (const it of items) mem.set(it.name, { n: n(it) + 1, exp: now + it.ttl * 1000 });
  if (mem.size > 2000) for (const [k, v] of mem) if (v.exp <= now) mem.delete(k);
  return true;
}
const dayItem = env => ({ name: "mail:day:" + new Date().toISOString().slice(0, 10), ttl: 2 * 86400, max: mailDay(env) });

// ---- the mails
const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
export const kstLong = ms => { const d = new Date(Number(ms) + 9 * 36e5); return `${d.getUTCFullYear()}년 ${d.getUTCMonth() + 1}월 ${d.getUTCDate()}일 ${String(d.getUTCHours()).padStart(2, "0")}:${String(d.getUTCMinutes()).padStart(2, "0")} (한국 시간)`; };
const LINES = {
  ticket: r => ["새 문의가 들어왔어요.", `문의 번호: ${r.ticket}`],
  deposit: r => ["입금 확인 요청이 들어왔어요. 입금을 찾으면 관리자 패널에서 승인해 주세요. 구매자가 입금을 알린 때부터 24시간 안에 키를 보내야 해요.",
                 `주문 코드: ${r.order}` + (r.ticket ? ` · 문의 번호: ${r.ticket}` : "")],
  refund: r => ["환불 요청이 들어왔어요. 관리자 패널의 고객센터 탭에서 확인해 주세요.", `문의 번호: ${r.ticket}`],
  recovery: r => ["계정 복구 요청이 들어왔어요. 요청 뒤 72시간이 지나야 승인할 수 있어요.", `요청 번호: ${r.id}`],
};
const refOf = (kind, r) => kind === "deposit" ? r.order : kind === "recovery" ? r.id : r.ticket;

/** {subject, text, html} of one seller mail (exported for the tests). kind: a SELLER_MAIL_KINDS id, "summary" or "test". */
export function renderSellerMail(kind, ref, at, panel) {
  const name = SELLER_MAIL_KINDS.find(k => k.id === kind)?.ko;
  const m = kind === "summary" ? { subject: "[SystemBoost] 알림이 많아 이번 한 시간은 그만 보내요",
                                   body: [`한 시간에 ${SELLER_MAIL.hour}건이 넘게 들어와서, 이번 시간에 오는 알림은 더 보내지 않아요. 관리자 패널에서 확인해 주세요.`] }
          : kind === "test" ? { subject: "[SystemBoost] 시험 메일이에요", body: ["판매자 메일 알림이 이 주소로 잘 와요."] }
          : { subject: `[SystemBoost] ${name} ${refOf(kind, ref)}`, body: LINES[kind](ref) };
  const body = [...m.body, `시각: ${kstLong(at)}`];
  const link = panel ? panel + "/admin" : "";
  const foot = "이 메일에는 구매자 정보를 넣지 않아요. 관리자 패널의 고객센터 탭 '판매자 메일 알림'에서 끌 수 있어요.";
  const text = [...body, ...(link ? ["관리자 패널: " + link] : []), "", foot].join("\n\n").replace(/\n{3,}/g, "\n\n");
  const html = `<!DOCTYPE html><html lang="ko"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>${esc(m.subject)}</title></head>
<body style="margin:0;background:#0b0b0c;color:#e8e6e3;font-family:system-ui,-apple-system,'Segoe UI','Malgun Gothic',sans-serif;line-height:1.6">
<div style="max-width:560px;margin:0 auto;padding:28px 20px">
<div style="color:#FF7A1A;font-weight:700;font-size:18px;margin-bottom:16px">SystemBoost</div>
${body.map(p => `<p style="margin:0 0 12px">${esc(p)}</p>`).join("")}
${link ? `<p style="margin:20px 0"><a href="${esc(link)}" style="display:inline-block;background:#FF7A1A;color:#0b0b0c;text-decoration:none;font-weight:700;padding:12px 20px;border-radius:10px">관리자 패널 열기</a></p>` : ""}
<p style="margin:24px 0 0;color:#8b8a88;font-size:13px">${esc(foot)}</p>
</div></body></html>`;
  return { subject: m.subject, text, html };
}

async function post(env, to, kind, m) {
  try {
    const res = await fetch(RESEND, {
      method: "POST",
      headers: { Authorization: "Bearer " + String(env.RESEND_API_KEY).trim(), "Content-Type": "application/json" },
      body: JSON.stringify({ from: fromOf(env), to: [to], subject: m.subject, text: m.text, html: m.html }),
      signal: AbortSignal.timeout(SELLER_MAIL.timeoutMs),
    });
    console.log("seller mail", kind, res.ok ? "sent" : "failed");
    return res.ok ? { ok: true } : { ok: false, why: "status", status: res.status };
  } catch {
    console.log("seller mail", kind, "failed");
    return { ok: false, why: "network" };
  }
}

// Whether this event is mailed at all: {c, ref} or {why}. One KV read (the settings), nothing else.
async function wanted(env, kind, ref) {
  if (!KIND_IDS.includes(kind)) return { why: "kind" };
  ref = Object.fromEntries(Object.entries(ref || {}).filter(([, v]) => REF_RE.test(String(v || ""))));
  if (!refOf(kind, ref)) return { why: "ref" };
  const c = await sellerMailConfig(env);
  if (!c.on || !c.to || !c.kinds[kind]) return { why: "off" };
  if (!sellerMailReady(env)) return { why: "mail_off" };
  return { c, ref };
}
async function notify(env, kind, c, ref) {
  if (kind === "deposit" && !(await take(env, [{ name: "smail:dep:" + ref.order, ttl: 7 * 86400, max: 1 }]))) return { ok: false, why: "dup" };
  const hour = new Date().toISOString().slice(0, 13), at = Date.now();
  if (await take(env, [{ name: "smail:h:" + hour, ttl: 3600, max: SELLER_MAIL.hour }, dayItem(env)]))
    return post(env, c.to, kind, renderSellerMail(kind, ref, at, c.panel));
  if (await take(env, [{ name: "smail:sum:" + hour, ttl: 3600, max: 1 }, dayItem(env)]))
    return { ...(await post(env, c.to, "summary", renderSellerMail("summary", ref, at, c.panel))), summary: true };
  return { ok: false, why: "limit" };
}

/** Tell the seller by mail. kind: ticket | deposit | refund | recovery; ref: {ticket, order, id}. Never throws: resolves to
 *  {ok, why}. The settings are read here; the sending is handed to ctx.waitUntil (awaited only without ctx, in tests). */
export async function sellerMail(env, ctx, kind, ref) {
  let w;
  try { w = await wanted(env, kind, ref); } catch { return { ok: false, why: "error" }; }
  if (w.why) return { ok: false, why: w.why };   // off: no work handed to ctx.waitUntil
  const p = notify(env, kind, w.c, w.ref).catch(() => ({ ok: false, why: "error" }));
  if (ctx?.waitUntil) { try { ctx.waitUntil(p); return { ok: true, why: "later" }; } catch { /* awaited below */ } }
  return p;
}
/** The kind of mail a new ticket makes, by its category. */
export const ticketKind = cat => cat === "refund" ? "refund" : cat === "deposit" ? "deposit" : "ticket";

// ---- the dashboard: GET /admin/api/seller-mail, POST /admin/api/seller-mail {on, to, kinds}, POST .../seller-mail/test
export async function sellerMailAdmin(env, route, body, url, audit) {
  const ready = sellerMailReady(env), from = fromOf(env);
  const state = c => ({ config: { on: c.on, to: c.to, kinds: c.kinds }, ready, key: !!String(env?.RESEND_API_KEY || "").trim(), from: from.slice(0, 200),
                        sellerFrom: !!String(env?.SELLER_MAIL_FROM || "").trim(), kinds: SELLER_MAIL_KINDS, hour: SELLER_MAIL.hour });
  if (route === "GET /seller-mail") return state(await sellerMailConfig(env));
  if (route === "POST /seller-mail") {
    const r = checkSellerMail({ ...body, panel: url.origin });
    if (r.error) return { status: 400, error: r.error };
    await env.LICENSES.put(SELLER_MAIL.key, JSON.stringify(r.config));
    const on = SELLER_MAIL_KINDS.filter(k => r.config.kinds[k.id]).map(k => k.ko);
    await audit("판매자 메일 알림", r.config.on ? "켬 · " + (on.join(", ") || "종류 없음") : "끔");   // never the address
    return state(r.config);
  }
  if (route === "POST /seller-mail/test") {
    const c = await sellerMailConfig(env);
    if (!c.to) return { status: 400, error: "받을 메일 주소를 먼저 저장해 주세요" };
    if (!ready) return { status: 503, error: "메일을 보낼 준비가 안 됐어요. 서버에 RESEND_API_KEY와 보내는 주소(SELLER_MAIL_FROM 또는 MAIL_FROM)가 있어야 해요" };
    if (!(await take(env, [{ name: "smail:test:" + new Date().toISOString().slice(0, 13), ttl: 3600, max: SELLER_MAIL.testHour }, dayItem(env)])))
      return { status: 429, error: "시험 메일은 한 시간에 " + SELLER_MAIL.testHour + "번까지예요. 잠시 뒤 다시 해 주세요" };
    const r = await post(env, c.to, "test", renderSellerMail("test", {}, Date.now(), c.panel || url.origin));
    await audit("판매자 메일 알림", "시험 메일 " + (r.ok ? "보냄" : "실패"));
    if (r.ok) return { ok: true };
    return { status: 502, error: r.status ? `Resend가 받지 않았어요 (상태 ${r.status}). 보내는 주소의 도메인을 Resend에서 확인했는지, 받는 주소가 맞는지 보세요` : "Resend에 연결하지 못했어요. 잠시 뒤 다시 해 주세요" };
  }
  return { status: 404, error: "not found" };
}
