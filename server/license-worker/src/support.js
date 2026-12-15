// Customer support and refund requests (KV binding LICENSES, like the rest of the worker).
//
//   GET  /support/info                    seller info, notice, FAQ, categories, refund reasons (Korean only)
//   POST /support/ticket                  new ticket -> {id, token} (the token is shown once, only its hash is kept).
//                                         "key": the full licence key, checked by its signature like /support/subscription
//                                         and never stored: the ticket keeps keyId + keyVerified true. "keyId" alone is
//                                         taken too (keyVerified false). A bad key is 400 "bad key", key + another keyId 400.
//   GET  /support/ticket?id=              the ticket, public view; the token in the header X-Ticket-Token
//   POST /support/ticket/reply            {id, token, text}: the buyer writes again (a closed ticket reopens within 30 days)
//   POST /support/ticket/close            {id, token}
//   POST /support/tickets/status          {tickets:[{id, token}]} (1..20) -> {tickets:{<id>: {status, updated, n, unread} | null}}
//                                         for the app's polling: read only, never clears unread
//   POST /support/subscription            {key} -> {portal}: Lemon Squeezy customer portal of a signed card key
//   A ticket token never travels in a URL: "token" in the query of any /support route is 400 "token in url".
//   A wrong or missing token is the same 404 as an unknown ticket.
//   Every POST needs Content-Type: application/json (415 otherwise), so other sites cannot post through browsers.
//   A body over LIMITS.body bytes is 413 "too large", read no further; over-long strings are refused before cleaning.
//   429 "busy" says why in "scope": "ip" (this address, this hour; or a counter write to retry) or "day" (the day's
//   budget, until 00:00 UTC), with Retry-After in seconds.
//   GET  /help                            the same for people without the app (help_page.js)
//   GET  /privacy                         the privacy policy (Korean only): privacy_page.js, made by
//                                         build_privacy.mjs from privacy/privacy.ko.md; its four blanks come from config:support.
//                                         Before it is in force (PRIVACY_FROM): the policy of then (privacy_prev_page.js)
//                                         with a notice of the change, and ?next=1 the new one dated from that start
//   /admin/api/support*                   dashboard: list, read, reply, status, refund decisions, delete, config,
//                                         feed (GET /admin/api/support/feed?after=<seq> -> {events, last, more}: the
//                                         "새 소식" rows after that seq, at most 100; no after = the newest 20)
//
// The feed: every buyer action that changes a ticket (new ticket, refund request, reply, reopen, close) and a card
// refund the webhook finished add one row in the Stats Durable Object (stats.js: SQLite, not KV, so no KV write and
// no KV list), with the time, the kind, the ticket number and its category, never the buyer's text. A failing
// Durable Object never fails the buyer's request. Deleting a ticket deletes its rows.
//
// Money never moves here. A payment of a payment company (method "pg") is refunded in the dashboard's 결제 tab
// (src/pay/core.js refundPayment), which blocks the key and closes the matching refund ticket (webhookRefund() below);
// "환불 완료" is refused for it while the company has paid nothing back. A Lemon Squeezy payment is refunded there (its
// webhook does the same), and a manual payment is paid back by hand, then "환불 완료" blocks the key(s) and marks the
// order refunded.
// Texts quote the licence agreement (Article 9) and decide nothing about eligibility.
//
// KV (free plan: 1,000 writes a day for the whole worker, so few writes):
//   tk:<id>                 ticket JSON, metadata = the dashboard's list row (< 1024 bytes)
//   tkkey:<keyId>           id of the newest refund ticket that names that key (the refund webhook reads only this);
//                           only for a key the buyer showed they hold (a signed key, or the key of a found order)
//   config:support          seller info, the privacy policy's blanks, notice, refund days, FAQ, open (the dashboard edits it)
// The day's write budget is counted in the Stats Durable Object (stats.js counters, SQLite: no KV write), in two lanes:
//   sup:<date>:w / c / r    anonymous tickets: KV writes, new tickets, buyer replies
//   sup:<date>:vw / vc / vr tickets of a shown purchase (owner: a paid key the server issued and still honours, or
//                           the code of an approved or refunded order), and sup:<date>:by:<owner> = actions per
//                           purchase, so a flood of anonymous tickets cannot shut out paying buyers and one purchase
//                           cannot fill its lane.
// Every public support action that writes takes its writes from its lane first (one atomic step, all counters or none),
// so support never makes more than LIMITS.writesPerDay + LIMITS.vWritesPerDay KV writes a day (plus clearing unread
// marks, which only a seller reply sets). While the object cannot be reached the same lanes are counted in one KV
// counter, count:support:<date> (its own write included; see spend()). Orders, keys, webhooks and the dashboard never
// look at it.
// Per-IP limits are counted in the same object (rl:<what>:<tag>:<hour>, an hour). When it cannot be reached they fall
// back to the Cache API (per data center) and the isolate's memory, both approximate (Cloudflare promises working Cache
// API calls only on custom domains, so on *.workers.dev the memory copy is what holds). The portal link cache and the
// "unread mark seen" notes live there too.
// An IP address is used only as the first 16 hex of SHA-256(salt + "|" + address + "sb-support"), in the name of an
// hour's counter (an hour in the object or the Cache API; memory: swept within a minute of its hour). IPv6 counts per /64,
// and anonymous writes also per /48 (LIMITS.anonPer48). The salt is SHA-256 of a fixed label and the server's
// LICENSE_PRIVATE_KEY secret, so without that secret nobody can hash every IPv4 address back to the counter names.
// Without the secret (local tests only) the salt is empty.
import { accountsV2Day, accountsV2From, accountsV2Open, privacyDay, privacyFrom, privacyOpen } from "./accounts_gate.js";
import { isPaySub } from "./pay/util.js";
import { cleanAccount, dropRefundAccount, getRefundAccount, putRefundAccount } from "./bank.js";
import { HELP_HTML } from "./help_page.js";
import { PRIVACY_HTML } from "./privacy_page.js";
import { PRIVACY_PREV_HTML } from "./privacy_prev_page.js";
import { PRE, preShown, preUntil } from "./preorder.js";
import { sellerMail, ticketKind } from "./seller_mail.js";
import { TERMS_ARCHIVE, TERMS_HELP_NOTICE, TERMS_HTML } from "./terms_page.js";

const DAY = 86400;
export const LIMITS = {
  subject: 80, text: 2000, contact: 120, diag: 80, messages: 30, reason: 300,
  createPerIp: 5, repliesPerIp: 20, statusPerIp: 120, subscriptionPerIp: 20,   // per IP an hour (Stats object; Cache API / memory)
  anonPer48: 40,                                                                // anonymous writes per IPv6 /48 an hour
  writesPerDay: 150, createsPerDay: 80, repliesPerDay: 80,                      // anonymous lane, KV writes a day (UTC)
  vWritesPerDay: 100, vCreatesPerDay: 40, vRepliesPerDay: 60, perOwnerPerDay: 20,   // lane of shown purchases; one purchase's actions
  body: 64 * 1024, key: 4000,                                                   // request body bytes, licence key characters
  statusBatch: 20, statusMisses: 3, portalCache: 30 * 60, portalPerKey: 10,     // tickets per status call, KV misses read per call,
                                                                                // portal link seconds, portal links per key a day
  reopenDays: 30,                                         // a closed ticket takes a reply this long
  keepLong: 1095 * DAY, keepShort: 365 * DAY,             // "pay" / "refund" 3 years, the rest 1 year; renewed by every write
  faq: 30, faqQ: 120, faqA: 1500, seller: 120, notice: 500,
  amount: 100000000,                                      // KRW, a sanity bound for the refunded amount
};
const ALPHABET = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";   // like order codes: no 0/O/1/I
const ID_RE = /^T-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$/;
const ORDER_RE = /^SB-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$/;
const NOTE_ORDER_RE = /^(SB-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4})(?![A-Z0-9-])/;
const KEY_RE = /^[0-9a-f]{16}$/;
const TOKEN_RE = /^[0-9a-f]{64}$/;
const SELLER_FIELDS = ["name", "rep", "address", "bizNo", "mailOrderNo", "email", "phone", "hours"];
// The seller's details a buyer must see before buying (전자상거래법 seller disclosure); the hours are optional. Nothing
// new is sold while one of them is missing (index.js sellerBlocked).
// 통신판매업 신고번호: the number, or for a seller the law exempts from reporting the words "신고 면제: <why>", entered as
// such and shown to buyers exactly as entered. "없음", "면제" or a line without a reason is neither and counts as missing.
export const MAIL_ORDER_EXEMPT = /^신고 면제: *\S.{4,}$/;
// Words that hold a place instead of a detail ("준비 중", "없음", "-", ...): never a seller detail, in any field.
const PLACEHOLDER = /준비\s*중|없음|미정|추후|예정|입력\s*(?:전|중|필요)|미등록|미신고|미발급|해당\s*(?:없|사항|무)|비공개|^(?:n\/?a|tbd|todo|none|null|test|x+|[-–—_.?·*]+|0+)$/i;
const MAIL_ORDER_NO = /^(?:제\s*)?\d{4}\s*-\s*[가-힣A-Za-z][가-힣A-Za-z0-9]+\s*-\s*\d{3,6}(?:\s*호)?$/;   // 제2026-서울강남-01234호
export function mailOrderOk(v) {
  v = String(v ?? "").trim();
  return MAIL_ORDER_EXEMPT.test(v) || (MAIL_ORDER_NO.test(v) && !PLACEHOLDER.test(v));
}
/** 사업자등록번호: 10 digits (123-45-67890) whose last one is the check digit of the other nine. */
export function bizNoOk(v) {
  const t = String(v ?? "").trim();
  if (!/^\d{3}-?\d{2}-?\d{5}$/.test(t)) return false;
  const d = [...t.replace(/-/g, "")].map(Number), w = [1, 3, 7, 1, 3, 7, 1, 3, 5];
  if (d.every(x => x === d[0])) return false;   // 000-00-00000 and the like
  const sum = w.reduce((a, x, i) => a + x * d[i], 0) + Math.floor(d[8] * 5 / 10);
  return (10 - sum % 10) % 10 === d[9];
}
const SELLER_FORMAT = {
  name: v => [...v].length >= 2,
  rep: v => [...v].length >= 2,
  address: v => [...v].length >= 10 && /\d/.test(v),   // a street or lot number
  bizNo: bizNoOk,
  mailOrderNo: mailOrderOk,
  email: v => /^[^\s@]{1,64}@[^\s@.]+(?:\.[^\s@.]+)*\.[A-Za-z]{2,}$/.test(v),
  phone: v => /^(?:0[1-9]\d{0,2}-?\d{3,4}-?\d{4}|1[5-9]\d{2}-?\d{4})$/.test(v),   // 02-123-4567, 010-1234-5678, 1588-1234
};
/** A seller detail a buyer can rely on: the field's format, and no placeholder word (the exemption line keeps its own words). */
export function sellerFieldOk(f, v) {
  v = String(v ?? "").trim();
  if (!v) return false;
  if (f === "mailOrderNo" && MAIL_ORDER_EXEMPT.test(v)) return true;
  if (PLACEHOLDER.test(v)) return false;
  return SELLER_FORMAT[f] ? SELLER_FORMAT[f](v) : true;
}
export const SELLER_REQUIRED = SELLER_FIELDS.filter(f => f !== "hours");
export const sellerGaps = c => SELLER_REQUIRED.filter(f => !sellerFieldOk(f, c?.seller?.[f]));
const SELLER_HOW = {
  name: "판매자 이름이나 상호(2자 이상)", rep: "대표자 이름(2자 이상)", address: "사업장 주소(도로명이나 지번의 번호까지)",
  bizNo: "사업자등록번호 10자리(예: 123-45-67890, 마지막 자리 검증 숫자까지 맞아야 해요)",
  mailOrderNo: "통신판매업 신고번호(예: 제2026-서울강남-01234호), 신고 의무가 없으면 '신고 면제: 이유'(예: 신고 면제: 직전 연도 거래 50회 미만)",
  email: "연락받을 메일 주소", phone: "전화번호(예: 02-123-4567, 010-1234-5678, 1588-1234)",
};
// GET /seller: the filled-in fields of the seller's details, for the official site and the app (nothing that is not
// already on /help). CORS for the site's origin only, GET only; cached 300 s.
const SELLER_PUBLIC = ["name", "rep", "address", "phone", "email", "bizNo", "mailOrderNo", "hours"];
export const SELLER_ORIGINS = ["https://riye-web.github.io"];
export async function sellerPublic(req, env) {
  const origin = req.headers.get("Origin") || "";
  const allowed = SELLER_ORIGINS.includes(origin);
  const cors = allowed ? { "access-control-allow-origin": origin, vary: "Origin" } : { vary: "Origin" };
  if (req.method === "OPTIONS")
    return new Response(null, { status: allowed ? 204 : 403, headers: allowed ? { ...cors, "access-control-allow-methods": "GET", "access-control-max-age": "86400" } : cors });
  if (req.method !== "GET" && req.method !== "HEAD")
    return new Response(JSON.stringify({ error: "method" }), { status: 405, headers: { "content-type": "application/json", allow: "GET", ...cors } });
  const c = await supportConfig(env), out = {};
  for (const f of SELLER_PUBLIC) { const v = String(c?.seller?.[f] ?? "").trim(); if (v) out[f] = v; }
  return new Response(JSON.stringify(out), { headers: { "content-type": "application/json", "cache-control": "public, max-age=300", ...cors } });
}

export const CATEGORIES = [
  { id: "pay", ko: "결제" },
  { id: "deposit", ko: "입금 확인" },   // 0.8.14: "I transferred the money" for an order code (required)
  { id: "refund", ko: "환불" },
  { id: "bug", ko: "오류 신고" },
  { id: "howto", ko: "사용 방법" },
  { id: "idea", ko: "제안" },
  { id: "other", ko: "기타" },
];
export const REFUND_REASONS = [
  { id: "change_mind", ko: "단순 변심" },
  { id: "blocked", ko: "산 뒤에 게임이나 기능이 막히거나 없어짐" },
  { id: "not_working", ko: "작동하지 않음 · 표시나 광고와 다름" },
  { id: "double", ko: "중복 결제" },
  { id: "other", ko: "기타" },
];

// Bank transfer, in one sentence: the same words in the FAQ below, on /help (help_page.js TX depositGuide), in the
// purchase confirmation (purchase_note.js) and in the app (PremiumPage). The 24 hours count from the order's paidAt:
// the first "I paid" note (index.js orderPaid). DEPOSIT_WARN_HOURS: the dashboard's to-do turns amber, and the seller's
// Discord gets its second alert (index.js depositReminders).
export const DEPOSIT_GUIDE = {
  ko: "주문 코드(SB-XXXX-XXXX)를 받고 → 판매자 계좌로 입금하고 → 앱에서 '고객센터에 입금 알리기'를 누르면 → 판매자가 확인한 뒤 24시간 안에 키를 보내요. 24시간은 입금을 알린 때부터예요.",
};
export const DEPOSIT_HOURS = 24, DEPOSIT_WARN_HOURS = 20;

// Article 9 of the licence agreement, word for word (app/SystemBoost.App/Assets/eula.txt; an item that runs over two
// lines there is one string here, joined with a space). When the agreement changes, change this too: test_support.mjs
// compares the Korean text with eula.txt. The agreement is Korean only.
export const ARTICLE_9 = {
  ko: { title: "제9조 (구매와 청약철회)", items: [
    "1. 사용자는 키를 받은 날부터 7일 이내에 청약을 철회할 수 있습니다. 키를 등록하거나 유료 기능을 쓴 뒤에도 같습니다. 판매자는 어떤 구매인지 확인하는 것 말고는 조건을 붙이지 않고, 받은 대금을 모두 돌려줍니다.",
    "2. 판매자는 구매 전에 쓸 수 있는 무료 플랜을 제공합니다. 유료 플랜에만 있는 기능은 구매 전에 써 볼 수 없습니다.",
    "3. 프로그램이 표시나 광고의 내용과 다르거나 계약과 다르게 제공된 경우, 사용자는 받은 날부터 3개월 이내, 그 사실을 안 날 또는 알 수 있었던 날부터 30일 이내에 청약을 철회할 수 있습니다.",
    "4. 환불이 끝나면 판매자는 해당 키를 막습니다.",
    "5. 청약철회와 환불 문의는 앱이나 도움말 페이지의 고객센터, 또는 판매 페이지에 표시한 연락처로 보냅니다.",
  ] },
};

// Shown when the dashboard has no FAQ of its own. Every answer comes from README.md, the licence agreement
// (eula.txt) or the app's own strings (menu names as the app writes them).
export const DEFAULT_FAQ = {
  ko: [
    { q: "라이선스 키는 어디에 넣나요?",
      a: "앱 왼쪽의 '★ 플랜' 화면에서 '라이선스 키' 칸에 키를 붙여 넣고 '등록'을 누르세요. 결제한 뒤에는 앱이 키를 기다리다가(앱을 껐다 켜도 90일까지) 키가 나오면 팝업으로 보여 줘요." },
    { q: "계좌이체 · 직접 결제는 어떻게 하나요?",
      a: "'★ 플랜'에서 '계좌이체 · 직접 결제'를 고르고 '결제하기'를 누르면 주문 코드(SB-XXXX-XXXX)와 판매자 결제 페이지가 열려요. " + DEPOSIT_GUIDE.ko + " 입금할 때 받는 분 통장 표시(메모)에 주문 코드를 적어 주세요. 웹(/help)에서는 문의 종류 '입금 확인'에 주문 코드를 적어 알려도 돼요. 직접 결제로 산 키는 자동으로 결제되지 않아요(사용권 계약 제3조 제3항). 기간이 끝나기 전에 앱에서 다시 결제하면 새 키의 기간은 이 PC에 등록된 같거나 낮은 플랜의 키가 끝나는 날부터 이어서 세요(앱을 최신 버전으로 업데이트한 경우). 카드 구독은 결제한 날부터 시작해요." },
    { q: "카드 결제와 구독 해지는 어떻게 되나요?",
      a: "지금은 카드 결제를 받지 않아요. 열리면 ★ 플랜 화면에 나와요. 카드 정보는 결제 회사의 결제창에서만 입력하고, SystemBoost 앱과 서버에는 오지도 저장되지도 않아요. 카드 구독으로 산 키는 해지할 때까지 같은 기간마다 자동으로 결제되고, 결제될 때마다 그 기간만큼 연장돼요. 해지는 결제할 때 안내하는 구독 관리 페이지에서 언제든 할 수 있고, 해지하면 이미 결제한 기간이 끝날 때 무료 플랜으로 돌아가요(제3조 제3항, 2026년 12월 8일 시행)." },
    { q: "환불(청약철회)은 어떻게 요청하나요?",
      a: "키를 받은 날부터 7일 안이면 키를 등록하고 쓴 뒤에도 전액 돌려드려요(제9조 제1항). 산 뒤에 판매자가 게임이나 기능을 막거나 없앴다면, 바뀐 날부터 30일 안에 요청할 때 그 기간에 낸 돈을 모두 돌려드려요(제9조의2 제4항). 둘 다 3영업일 안에 돌려드려요. 앱은 고객센터의 '환불 요청' 탭, 웹(/help)은 문의 종류 '환불'로 주문 코드나 키를 보내 주세요. 판매자가 확인하고 답해요. 카드 결제의 환불은 결제 회사를 거쳐 결제가 취소되고, 계좌이체 · 직접 결제는 판매자가 직접 돌려 드려요. 환불이 끝나면 판매자는 해당 키를 막아요(제9조 제4항)." },
    { q: "키가 무료 플랜으로 돌아갔어요.",
      a: "월간 키와 연간 키는 표시된 기간이 끝나면 무료 플랜으로 돌아가요(제3조 제3항). 판매자가 키 사용을 중지한 경우에는 앱이 인터넷에 연결된 상태로 켜질 때 무료 플랜으로 돌아가요(제3조 제6항, 제9조 제4항). 설정은 그대로 남아요. 궁금한 점은 공식 디스코드나 문의 종류 '결제'로 문의해 주세요." },
    { q: "게임 부스트로 바꾼 설정을 되돌리려면?",
      a: "프로그램은 바꾸기 전 값을 백업하고 되돌리는 기능을 제공해요(제6조 제1항). 왼쪽 '↺ 백업 · 되돌리기'에서 '전체 되돌리기'를 누르세요. 게임 부스트를 썼다면 프로그램을 지우기 전에도 전체 되돌리기를 실행하세요(제11조 제1항)." },
    { q: "프레임 생성을 켜면 게임이 더 빨라지나요?",
      a: "프레임 생성은 게임이 실제로 그리는 프레임을 늘리지 않아요. 프레임 사이의 화면을 만들어 넣어요. 켜면 입력 지연이 늘어나고, 경쟁 게임에는 권장하지 않아요(제7조 제1항·제2항). 실제 결과는 PC, 게임, 설정에 따라 달라요(제7조 제4항)." },
    { q: "안티치트를 쓰는 게임은요?",
      a: "프로그램은 게임 화면을 캡처해 별도의 오버레이에 표시해요. 게임 프로세스에 코드를 주입하지 않고 게임 메모리와 게임 파일을 바꾸지 않아요(제5조 제1항). 판매자는 안티치트를 쓰는 게임에서 프로그램을 시험하지 않았고, 모든 게임의 이용약관이나 안티치트 정책에 맞는다고 보장하지 않아요. 게임의 정책은 쓰기 전에 직접 확인해 주세요(제5조 제2항·제3항). 판매자는 모든 게임, 안티치트와 완전히 호환된다고 보장하지 않아요. 판매자의 잘못 없이 게임사의 정책이나 정책 위반으로 생긴 계정 정지, 이용 제한, 접속 차단 같은 조치는 법이 허용하는 범위에서 판매자의 책임이 제한될 수 있어요. 판매자의 고의나 과실에 따른 책임과 청약철회 · 환불 · 손해배상 같은 소비자의 법정 권리는 그대로예요(제5조 제4항. 2027년 1월 8일부터 시행되는 문구는 새 문구보다 불리하게 적용하지 않고, 새 문구의 시행일은 사용권 계약 머리말과 /terms에 있어요). 안티치트를 쓰는 게임과 경쟁 게임에서는 쓰지 않는 것을 권해요." },
    { q: "사용 통계는 무엇을 보내고, 어떻게 끄나요?",
      a: "앱이 켜져 있는 동안 무작위로 만든 설치 번호, 앱 버전, 운영체제, 플랜, 프레임 생성 배수, 원클릭 게임 부스트 사용 여부를 보내요. 키, 메일, 게임 이름, 하드웨어 정보는 보내지 않아요(제8조 제2항). 앱의 '설정'에서 '사용 통계 보내기'를 끄면 돼요." },
    { q: "회원 비밀번호를 잊었어요.",
      a: "2027년 1월 1일부터 메일 주소를 확인한 회원은 앱의 '◈ 계정' 화면에서 '비밀번호 찾기'를 누르고 메일 주소를 적으면 재설정 링크를 메일로 받아요(30분 동안 쓸 수 있어요). 아이디로 가입한 회원은 가입할 때 받은 복구 코드로 비밀번호를 바꿀 수 있어요. 둘 다 없다면 2027년 1월 1일부터 앱에서 계정 복구를 요청하세요(그 전에는 문의 종류 '기타'로 문의해 주세요). 72시간 뒤 판매자가 결제 기록 등으로 확인해요." },
    { q: "문의 내용은 얼마나 보관하나요?",
      a: "문의 종류, 제목, 내용과 답변, 적은 연락처, 주문 코드와 키 식별 번호, '앱 정보 함께 보내기'를 고른 경우 그 앱 정보를 답변과 기록을 위해 보관해요. 회원으로 로그인한 앱에서 보내면 아이디도 함께 남아요. 환불 요청이면 서버가 가진 주문·키 정보(플랜, 받은 날, 입금자명 등)도 붙어요. 키 전체를 보내도 키는 주인 확인에만 쓰고 저장하지 않아요. 결제·환불 문의는 마지막으로 바뀐 날부터 3년, 그 밖의 문의는 1년이 지나면 지워져요. IP 주소는 문의에 남기지 않아요. 너무 많은 요청을 막으려고 IP 주소로 만든 해시값을 판매자 서버에 1시간까지 둬요." },
  ],
};

// Admin messages posted into the thread when the seller gives none.
const SAY = {
  approved: { ko: "환불 요청을 승인했어요. 환불을 마치면 여기로 알려 드릴게요." },
  rejected: { ko: r => "환불 요청을 받아들이지 못했어요. 사유: " + r + "\n궁금한 점은 이 문의에 답장해 주세요." },
  done:     { ko: "환불을 마쳤어요." },
  doneKeys: { ko: "환불을 마쳤어요. 환불한 키는 막았어요(사용권 계약 제9조 제4항)." },
  card:     { ko: "Lemon Squeezy에서 카드 환불이 처리됐어요. 환불한 키는 막았어요(사용권 계약 제9조 제4항)." },
  pg:       { ko: "카드 환불이 처리됐어요. 카드사에 따라 명세서에는 며칠 뒤에 보일 수 있어요. 환불한 키는 막았어요(사용권 계약 제9조 제4항)." },
  // a 입금 확인 (deposit) ticket, approved or rejected from the dashboard (POST /admin/api/support/deposit)
  depositOk: { ko: code => "입금을 확인했어요. 키를 보냈어요. 앱의 '★ 플랜' 화면에서 바로 확인할 수 있어요. 키가 보이지 않으면 '★ 플랜'의 '주문 코드로 키 받기' 칸에 주문 코드 " + code + "를 넣어 주세요." },
  depositNo: { ko: r => "입금을 확인하지 못해 이 주문을 거절했어요. 사유: " + r + "\n궁금한 점은 이 문의에 답장해 주세요." },
};

// ---------------------------------------------------------------- helpers
const enc = new TextEncoder();
const hex = bytes => [...new Uint8Array(bytes)].map(x => x.toString(16).padStart(2, "0")).join("");
const sha = async text => hex(await crypto.subtle.digest("SHA-256", enc.encode(text)));
const now = () => new Date().toISOString().replace(/\.\d+Z$/, "Z");
const chars = s => [...s].length;
const cut = (s, n) => [...s].slice(0, n).join("");
const keepFor = cat => (cat === "pay" || cat === "deposit" || cat === "refund" ? LIMITS.keepLong : LIMITS.keepShort);
function json(o, status = 200) {   // public endpoints: CORS like the rest
  return new Response(JSON.stringify(o), { status, headers: { "content-type": "application/json", "cache-control": "no-store", "access-control-allow-origin": "*" } });
}
const bad = field => json({ error: field }, 400);
const notFound = () => json({ error: "not found" }, 404);
const tooLarge = () => json({ error: "too large" }, 413);
// 429 with why: "ip" = this address's hourly count (its bucket ends on the hour), "day" = the day's budget (00:00 UTC).
const untilHour = () => 3600 - (Math.floor(Date.now() / 1000) % 3600);
const untilDay = () => DAY - (Math.floor(Date.now() / 1000) % DAY);
function busy(scope, seconds) {
  const r = json({ error: "busy", scope }, 429);
  r.headers.set("Retry-After", String(seconds ?? (scope === "day" ? untilDay() : untilHour())));
  return r;
}
// What spend() said no with: the day's lane is used up, or the counter could not be written (try again in a moment).
// One row in the dashboard's feed. Best effort: the buyer's request has already been saved, and must not fail here.
function feedNote(env, h, ctx, kind, t) {
  let p;
  try { p = Promise.resolve(h?.events?.(env, "/event", { kind, ticket: t.id, cat: t.cat })).catch(() => {}); } catch { return; }
  if (ctx?.waitUntil) { try { ctx.waitUntil(p); return; } catch { /* awaited below */ } }
  return p;
}
const refused = why => why === "day" ? busy("day") : why === "ip" ? busy("ip") : busy("ip", 2);

// The body as JSON, read no further than LIMITS.body bytes, so a huge body costs nothing past that.
// BIG = too large, null = not JSON.
const BIG = Symbol("too large");
async function readBody(req) {
  if (Number(req.headers.get("Content-Length")) > LIMITS.body) return BIG;
  if (!req.body) return null;
  const reader = req.body.getReader(), parts = [];
  let size = 0;
  for (;;) {
    const { done, value } = await reader.read();
    if (done) break;
    size += value.byteLength;
    if (size > LIMITS.body) { reader.cancel().catch(() => {}); return BIG; }
    parts.push(value);
  }
  const all = new Uint8Array(size);
  let at = 0;
  for (const p of parts) { all.set(p, at); at += p.byteLength; }
  try { return JSON.parse(new TextDecoder().decode(all)); } catch { return null; }
}
// A raw string far longer than its limit can allow is refused before clean() and chars() walk it. Cleaning only
// takes characters out, and a character is at most 2 UTF-16 units, so 4x the limit leaves room for any real text.
const tooLong = (v, max) => typeof v === "string" && v.length > max * 4 + 16;

// Text from people is data: strings only, control and bidi-override characters out (messages keep newlines and tabs).
function clean(v, multiline = false) {
  if (typeof v !== "string") return "";
  let s = v.replace(/\r\n?/g, "\n").replace(/[‪-‮⁦-⁩]/g, "");
  s = multiline ? s.replace(/[\u0000-\u0008\u000B-\u001F\u007F]/g, "") : s.replace(/[\u0000-\u001F\u007F]/g, " ");
  return s.trim();
}
function sameHex(a, b) {   // constant time for strings of the same length
  if (typeof a !== "string" || typeof b !== "string" || a.length !== b.length) return false;
  let d = 0;
  for (let i = 0; i < a.length; i++) d |= a.charCodeAt(i) ^ b.charCodeAt(i);
  return d === 0;
}
// IPv4 as it is (an IPv4-mapped IPv6 address too), IPv6 by its /64: one home or phone network gets one bucket.
export function ipBucket(ip) {
  ip = String(ip || "unknown").trim().toLowerCase().replace(/%.*$/, "");
  const v4 = /^(?:::ffff:)?(\d{1,3}(?:\.\d{1,3}){3})$/.exec(ip);
  if (v4) return v4[1];
  if (!ip.includes(":")) return ip;
  let groups;
  if (ip.includes("::")) {
    const [head, tail] = ip.split("::", 2), h = head ? head.split(":") : [], t = tail ? tail.split(":") : [];
    groups = [...h, ...Array(Math.max(0, 8 - h.length - t.length)).fill("0"), ...t];
  } else groups = ip.split(":");
  return groups.slice(0, 4).map(g => g.replace(/^0+(?=.)/, "") || "0").join(":") + "::/64";
}
// The /48 around an IPv6 /64 bucket (a site's whole allocation); "" for IPv4.
export const bucket48 = b => /::\/64$/.test(b) ? b.split(":").slice(0, 3).join(":") + "::/48" : "";
// Mixed with a value made from the signing key, like the member accounts' IP values, so a list of every IPv4 address
// hashed by anyone else does not map a tag back to an address. Without the key (tests) the plain form is used.
let ipSalt = null, ipSaltOf = null;
async function ipSaltFor(env) {
  const k = env?.LICENSE_PRIVATE_KEY || "";
  if (ipSaltOf !== k) { ipSalt = k ? await sha("systemboost-support-ip|" + k) : ""; ipSaltOf = k; }
  return ipSalt;
}
const tagOf = async (env, bucket) => (await sha((await ipSaltFor(env)) + "|" + bucket + "sb-support")).slice(0, 16);
const ipTag = async (req, env) => tagOf(env, ipBucket(req.headers.get("CF-Connecting-IP")));
async function ipTag48(req, env) {
  const b = bucket48(ipBucket(req.headers.get("CF-Connecting-IP")));
  return b ? tagOf(env, b) : "";
}

// ---------------------------------------------------------------- limits and cache without KV writes
const mem = new Map();   // name -> { v, exp }: this isolate's copy
export function _forgetMemory() { mem.clear(); }   // tests: as if a new isolate answered
function edge() { try { return globalThis.caches?.default || null; } catch { return null; } }
const cacheUrl = (origin, name) => origin + "/__support-cache/" + encodeURIComponent(name);
async function recall(origin, name) {
  const m = mem.get(name);
  if (m && m.exp > Date.now()) return m.v;
  const c = edge();
  if (!c) return null;
  try { const r = await c.match(cacheUrl(origin, name)); return r ? await r.text() : null; } catch { return null; }
}
let swept = 0;
async function keep(origin, name, v, seconds) {
  if (Date.now() - swept > 60000) {   // expired entries (an hour's IP counter among them) go within a minute
    swept = Date.now();
    for (const [k, m] of mem) if (m.exp <= swept) mem.delete(k);
  }
  if (mem.size > 5000) for (const k of [...mem.keys()].slice(0, Math.max(0, mem.size - 4000))) mem.delete(k);
  mem.set(name, { v, exp: Date.now() + seconds * 1000 });
  const c = edge();
  if (c) try { await c.put(cacheUrl(origin, name), new Response(v, { headers: { "Cache-Control": "max-age=" + seconds } })); } catch {}
}
// One more call from this IP this hour; true when it is over the limit. The Stats object counts it atomically; while
// it cannot be reached, memory and the Cache API do (approximate).
async function overIp(req, env, h, origin, what, max) {
  const name = "rl:" + what + ":" + (await ipTag(req, env)) + ":" + now().slice(0, 13);
  try {
    const r = await h.stats(env, "/take", { items: [{ name, ttl: 3600, max }] });
    if (typeof r?.ok === "boolean") return !r.ok;
  } catch { /* the fallback below */ }
  const m = mem.get(name), mine = m && m.exp > Date.now() ? Number(m.v) || 0 : 0;
  let there = 0;
  const c = edge();
  if (c) try { const r = await c.match(cacheUrl(origin, name)); if (r) there = Number(await r.text()) || 0; } catch {}
  const n = Math.max(mine, there);
  if (n >= max) return true;
  await keep(origin, name, String(n + 1), 3600);
  return false;
}

// The day's support write budget, in the Stats object (see the top of this file): checked and counted in one step
// together with the action's own KV writes. Two lanes: the anonymous one (w, c, r) and the one of tickets whose buyer
// showed a purchase (vw, vc, vr; who = "k:<keyId>", "s:<subscription>" or "o:<order code>", with
// LIMITS.perOwnerPerDay actions each), so a flood of anonymous tickets cannot shut out paying buyers. An anonymous
// write from IPv6 also counts against its /48 for the hour (LIMITS.anonPer48).
// Returns "" = go ahead, "day" = that lane (or that purchase) is used up today (UTC), "ip" = this /48 is over its hour,
// "retry" = the count could not be written (nothing else is written then: the budget fails closed).
// While the object cannot be reached, the budget falls back to one KV counter, count:support:<date> (as before the
// object held it): the same lanes and caps, the counter's own write counted in them, so even a day split between the
// two stays under 2 x (writesPerDay + vWritesPerDay) writes. A buyer is not turned away because the object is down.
export const budgetNames = (day = now().slice(0, 10)) => ({ w: `sup:${day}:w`, c: `sup:${day}:c`, r: `sup:${day}:r`,
  vw: `sup:${day}:vw`, vc: `sup:${day}:vc`, vr: `sup:${day}:vr`, by: who => `sup:${day}:by:${who}` });
const LANE = { "": { w: "w", c: "c", r: "r", max: { w: LIMITS.writesPerDay, c: LIMITS.createsPerDay, r: LIMITS.repliesPerDay } },
               v:  { w: "vw", c: "vc", r: "vr", max: { w: LIMITS.vWritesPerDay, c: LIMITS.vCreatesPerDay, r: LIMITS.vRepliesPerDay } } };
// true when the lane has no write left today
async function laneFull(env, h, who) {
  const L = LANE[who ? "v" : ""], name = budgetNames()[L.w];
  try {
    const r = await h.stats(env, "/peek", { names: [name] });
    if (r?.n) return (Number(r.n[name]) || 0) >= L.max.w;
  } catch { /* KV below */ }
  return (await kvToday(env))[L.w] >= L.max.w;
}
async function spend(env, h, req, writes, kind = "", who = "") {
  const L = LANE[who ? "v" : ""], n = budgetNames(), ttl = 2 * DAY;
  const items = [{ name: n[L.w], ttl, max: L.max.w, by: writes }];
  if (kind) items.push({ name: n[L[kind]], ttl, max: L.max[kind] });
  if (who) items.push({ name: n.by(who), ttl, max: LIMITS.perOwnerPerDay });
  const t48 = !who && req ? await ipTag48(req, env) : "";
  if (t48) items.push({ name: "rl:w48:" + t48 + ":" + now().slice(0, 13), ttl: 3600, max: LIMITS.anonPer48, by: writes });
  let r;
  try { r = await h.stats(env, "/take", { items }); } catch { return kvSpend(env, writes, kind, who); }
  if (r?.ok === true) return "";
  return r?.ok === false ? (String(r.over || "").startsWith("rl:") ? "ip" : "day") : kvSpend(env, writes, kind, who);
}
const kvBudgetKey = () => "count:support:" + now().slice(0, 10);
async function kvToday(env) {
  let d = {};
  try { d = JSON.parse((await env.LICENSES.get(kvBudgetKey())) || "{}") || {}; } catch {}
  const o = {};
  for (const k of ["w", "c", "r", "vw", "vc", "vr"]) o[k] = Number(d[k]) || 0;
  o.by = d.by && typeof d.by === "object" && !Array.isArray(d.by) ? d.by : {};
  return o;
}
async function kvSpend(env, writes, kind, who) {
  const d = await kvToday(env), L = LANE[who ? "v" : ""];
  if (d[L.w] + writes + 1 > L.max.w) return "day";
  if (kind && d[L[kind]] >= L.max[kind]) return "day";
  if (who && (Number(d.by[who]) || 0) >= LIMITS.perOwnerPerDay) return "day";
  d[L.w] += writes + 1;
  if (kind) d[L[kind]]++;
  if (who) d.by[who] = (Number(d.by[who]) || 0) + 1;
  const next = { w: d.w, c: d.c, r: d.r, ...(d.vw || d.vc || d.vr ? { vw: d.vw, vc: d.vc, vr: d.vr, by: d.by } : {}) };
  try { await env.LICENSES.put(kvBudgetKey(), JSON.stringify(next), { expirationTtl: 2 * DAY }); } catch { return "retry"; }   // KV takes one write a second per key
  return "";
}

// ---------------------------------------------------------------- config
export function checkConfig(b) {
  b = b && typeof b === "object" ? b : {};
  const seller = {};
  for (const f of SELLER_FIELDS) {
    const v = clean(b.seller?.[f]);
    if (chars(v) > LIMITS.seller) return { error: "판매자 정보는 항목마다 " + LIMITS.seller + "자까지예요" };
    seller[f] = v;
  }
  // the privacy policy's blanks (/privacy): where the member database is, and the day the policy takes effect
  const dbRegion = clean(b.privacy?.dbRegion), effectiveDate = clean(b.privacy?.effectiveDate);
  if (chars(dbRegion) > LIMITS.seller) return { error: "회원 DB 위치는 " + LIMITS.seller + "자까지예요" };
  if (effectiveDate && !isDay(effectiveDate)) return { error: "개인정보 처리방침 시행일은 날짜(예: 2026-12-14)로 적어 주세요" };
  const notice = clean(b.notice, true);
  if (chars(notice) > LIMITS.notice) return { error: "공지는 " + LIMITS.notice + "자까지예요" };
  const rd = b.refundDays == null || b.refundDays === "" ? 7
           : typeof b.refundDays === "number" || /^\d{1,2}$/.test(String(b.refundDays)) ? Number(b.refundDays) : NaN;
  if (!Number.isInteger(rd) || rd < 0 || rd > 30) return { error: "청약철회 기간은 0~30일이에요" };
  if (b.faq != null && !Array.isArray(b.faq)) return { error: "자주 묻는 질문 형식이 아니에요" };
  const faq = [];
  for (const it of b.faq || []) {
    const q = clean(it?.q), a = clean(it?.a, true);
    if (!q && !a) continue;
    if (!q || !a) return { error: "질문과 답을 모두 적어 주세요" };
    if (chars(q) > LIMITS.faqQ || chars(a) > LIMITS.faqA) return { error: "질문은 " + LIMITS.faqQ + "자, 답은 " + LIMITS.faqA + "자까지예요" };
    faq.push({ q, a });
  }
  if (faq.length > LIMITS.faq) return { error: "자주 묻는 질문은 " + LIMITS.faq + "개까지예요" };
  return { config: { seller, privacy: { dbRegion, effectiveDate }, notice, refundDays: rd, faq, open: b.open !== false } };
}
const isDay = s => /^\d{4}-\d{2}-\d{2}$/.test(s) && !Number.isNaN(Date.parse(s + "T00:00:00Z")) && new Date(s + "T00:00:00Z").toISOString().startsWith(s);
export async function supportConfig(env) {
  let o = {};
  try { o = JSON.parse((await env.LICENSES.get("config:support")) || "{}"); } catch {}
  return (checkConfig(o).config) || checkConfig({}).config;
}

// ---------------------------------------------------------------- tickets
async function load(env, id) {
  id = String(id || "").trim().toUpperCase();
  if (!ID_RE.test(id)) return null;
  try { return JSON.parse((await env.LICENSES.get("tk:" + id)) || "null"); } catch { return null; }
}
// The dashboard's list row. Short on purpose: KV metadata must stay under 1024 bytes.
export function listRow(t) {
  const r = { cat: t.cat, status: t.status, subj: cut(t.subject, 40), created: t.created, updated: t.updated,
              last: t.messages.at(-1)?.from || "user", n: t.messages.length, rs: t.refund?.status || "",
              order: t.order || t.refund?.facts?.order || "", acct: t.account || "", key: t.keyId || t.refund?.facts?.keyId || "" };
  while (r.subj && enc.encode(JSON.stringify(r)).length >= 1000) r.subj = cut(r.subj, chars(r.subj) - 4);
  return r;
}
async function save(env, t) {
  await env.LICENSES.put("tk:" + t.id, JSON.stringify(t), { expirationTtl: keepFor(t.cat), metadata: listRow(t) });
}
// An admin message, when the thread has room (30 messages). The buyer's app shows a badge until it reads it.
function say(t, text) {
  t.updated = now();
  t.unreadUser = true;
  if (t.messages.length >= LIMITS.messages) return false;
  t.messages.push({ from: "admin", at: t.updated, text });
  return true;
}
function publicView(t) {
  const v = { id: t.id, cat: t.cat, subject: t.subject, status: t.status, created: t.created, updated: t.updated,
              lang: t.lang, messages: t.messages, unreadUser: !!t.unreadUser };
  for (const k of ["contact", "order", "keyId", "closedAt"]) if (t[k]) v[k] = t[k];
  if (t.keyId) v.keyVerified = !!t.keyVerified;
  if (t.refund) {
    const r = t.refund, f = r.facts || {};
    v.refund = { status: r.status, reason: r.reason, asked: r.asked, facts: {} };
    for (const k of ["decidedAt", "rejectReason", "amount", "method", "account", "accountDeleted"]) if (r[k] !== undefined && r[k] !== "") v.refund[k] = r[k];
    // the server's facts only to a buyer who showed the purchase: a signed key, or an order code the server found.
    // A key id typed alone is no proof, and its plan and dates are not the filer's business.
    if (t.keyVerified || t.orderMatched) for (const k of ["issued", "plan", "daysSinceKey"]) if (f[k] !== undefined) v.refund.facts[k] = f[k];
  }
  return v;
}
function adminView(t) { const { tokenHash, ...rest } = t; return rest; }
// The purchase a ticket's buyer showed, which decides its budget lane (set when the ticket is made): a paid key the
// server issued and still honours (its subscription "s:<id>", its order "o:<code>", else "k:<keyId>"), or an order the
// seller approved (or refunded) "o:<code>"; "" for none. A referral or hand-made key is free to get, so it is not a
// purchase here; nor is a requested or "paid" order (anybody can make an order and say it is paid), nor a blocked or
// expired key, nor a key written any other way than the one the server issued (each spelling would be a new owner).
const ownerOf = t => typeof t.owner === "string" ? t.owner : "";
const PAID_SRC = ["payment", "subscription", "order"];
function paidOwner(held) {
  if (!held || !PAID_SRC.includes(held.meta?.src)) return "";
  const sub = String(held.meta.sub || held.payload?.sub || ""), code = (NOTE_ORDER_RE.exec(held.meta.note || "") || [])[1] || "";
  return /^\d{1,20}$/.test(sub) ? "s:" + sub : code ? "o:" + code : "k:" + held.id;
}

// What the server knows about the key and the order a refund names. The buyer's words are not checked against it;
// the seller reads both and decides.
// Keys made for an order start their note with its code (dashboard issue and card checkout alike), so a key alone
// still finds its order, also after the order record expired (90 days).
const noteCode = k => (NOTE_ORDER_RE.exec(k?.note || "") || [])[1] || "";
async function keyMeta(env, id) {
  if (!KEY_RE.test(id || "")) return null;
  const r = await env.LICENSES.getWithMetadata("lic:" + id);
  return r?.value ? r.metadata || {} : null;
}
async function refundFacts(env, h, order, keyId, typed) {   // typed: the record of `order`, when already read
  const given = keyId ? await keyMeta(env, keyId) : null;
  let o = order ? (typed !== undefined ? typed : await h.getOrder(env, order)) : null, code = order, kid = "", k = null, other = null;
  if (order && keyId && (given || o) && noteCode(given) !== order && o?.keyId !== keyId) {
    // the key is of another purchase: the order stays the subject, the key is kept aside for the seller
    other = { keyId, order: noteCode(given) };
    kid = o?.keyId || "";
  } else if (order && !keyId) kid = o?.keyId || "";
  else kid = keyId;
  if (kid) k = kid === keyId ? given : await keyMeta(env, kid);
  if (!order) { code = noteCode(k); if (code) o = await h.getOrder(env, code); }
  const facts = {};
  const set = (name, v) => { if (v !== undefined && v !== null && v !== "") facts[name] = v; };
  set("plan", o?.plan || k?.plan); set("issued", k?.issued); set("expires", k?.expires); set("src", k?.src); set("sub", k?.sub);
  set("order", code); set("payer", o?.payer); set("orderStatus", o?.status);
  if (k?.issued && !Number.isNaN(Date.parse(k.issued))) facts.daysSinceKey = Math.max(0, Math.floor((Date.now() - Date.parse(k.issued)) / 864e5));
  if (k) facts.keyId = kid;
  if (other) { facts.mismatch = true; facts.otherKeyId = other.keyId; set("otherOrder", other.order); }
  // no order record (expired): a key issued for a code without a subscription was a direct payment
  // "pg": a payment company of the payment layer (Toss, PortOne); "card": Lemon Squeezy
  const method = o?.method === "pg" || isPaySub(k?.sub) ? "pg" : o?.method === "card" || o?.method === "manual" || o?.method === "bank" ? o.method : k?.sub ? "card"
               : k?.src === "payment" && code ? ((await h.payOf?.(env, code)) ? "pg" : "manual") : "unknown";
  return { facts, method, key: k ? kid : "" };
}

async function member(env, req, h) {   // best effort: a paused Supabase must not stop a support request
  const token = (req.headers.get("Authorization") || "").replace(/^Bearer /, "");
  if (!TOKEN_RE.test(token)) return "";
  try {
    const r = await h.accounts(env, "me", { token });
    return typeof r?.id === "string" ? r.id.slice(0, 20) : "";
  } catch { return ""; }
}

async function newId(env) {
  for (let i = 0; i < 5; i++) {
    const c = [...crypto.getRandomValues(new Uint8Array(8))].map(b => ALPHABET[b % ALPHABET.length]).join("");
    const id = "T-" + c.slice(0, 4) + "-" + c.slice(4);
    if ((await env.LICENSES.get("tk:" + id)) === null) return id;
  }
  throw new Error("no ticket id");
}

function cleanDiag(d) {   // filled in by the app, so cut rather than refused
  if (!d || typeof d !== "object") return null;
  const o = {};
  for (const k of ["app", "os", "gpu"]) { const v = cut(clean(typeof d[k] === "string" ? d[k].slice(0, LIMITS.diag * 4) : d[k]), LIMITS.diag); if (v) o[k] = v; }
  return Object.keys(o).length ? o : null;
}

async function create(req, url, env, h, ctx) {
  const c = await supportConfig(env);
  const b = await readBody(req);
  if (b === BIG) return tooLarge();
  // Closing support stops questions, never a withdrawal (refund) request: the law lets the buyer withdraw whatever
  // the seller's desk says (info() tells the app and /help that refunds stay open).
  if (!c.open && b?.cat !== "refund") return json({ error: "closed" }, 503);
  if (!b || typeof b !== "object" || Array.isArray(b)) return bad("body");
  if (!CATEGORIES.some(x => x.id === b.cat)) return bad("cat");
  const cat = b.cat;
  if (tooLong(b.subject, LIMITS.subject)) return bad("subject");
  const subject = clean(b.subject);
  if (!subject || chars(subject) > LIMITS.subject) return bad("subject");
  if (tooLong(b.text, LIMITS.text)) return bad("text");
  const text = clean(b.text, true);
  if (!text || chars(text) > LIMITS.text) return bad("text");
  if (tooLong(b.contact, LIMITS.contact)) return bad("contact");
  const contact = clean(b.contact);
  if (chars(contact) > LIMITS.contact) return bad("contact");
  const order = b.order == null || b.order === "" ? "" : typeof b.order === "string" && b.order.length <= 64 ? b.order.trim().toUpperCase() : "?";
  if (order && !ORDER_RE.test(order)) return bad("order");
  if (cat === "deposit" && !order) return bad("order");   // "I transferred the money": for which order
  let keyId = b.keyId == null || b.keyId === "" ? "" : typeof b.keyId === "string" && b.keyId.length <= 64 ? b.keyId.trim().toLowerCase() : "?";
  if (keyId && !KEY_RE.test(keyId)) return bad("keyId");
  // The full key (License.KeyText() in the app): only its shape here, the signature after the per-IP limit because
  // it costs CPU. It is never stored, logged or sent back; the ticket keeps its keyId and keyVerified.
  const key = b.key == null || b.key === "" ? "" : typeof b.key === "string" && b.key.length <= LIMITS.key ? b.key.trim() : "?";
  if (key && !/^[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+$/.test(key)) return bad("bad key");
  // "en" is still taken from apps before 0.8.21 (they sent their screen language); the ticket is Korean either way
  if (b.lang != null && b.lang !== "ko" && b.lang !== "en") return bad("lang");
  if (b.consent !== true) return bad("consent");
  let reason = "";
  if (cat === "refund") {
    if (!order && !keyId && !key) return bad("order");
    reason = REFUND_REASONS.some(x => x.id === b.refund?.reason) ? b.refund.reason : "";
    if (!reason) return bad("reason");
  }
  // the buyer's refund account, for a bank-transfer purchase only (src/bank.js): taken with a refund request, nothing else
  let refundAccount = null;
  if (cat === "refund" && b.refundAccount != null && b.refundAccount !== "") {
    refundAccount = cleanAccount(b.refundAccount, ["bank", "number", "holder"]);
    if (refundAccount.error) return bad("refundAccount");
  }

  if (await overIp(req, env, h, url.origin, "new", LIMITS.createPerIp)) return busy("ip");
  let keyVerified = false, held = null;
  if (key) {
    const [p, s] = key.split(".");
    if (!(await h.verifySig(env, p, s))) return bad("bad key");
    const id = await h.keyId(key);
    if (keyId && keyId !== id) return bad("keyId");
    keyId = id;
    keyVerified = true;
    held = await h.heldKey(env, key);   // the purchase lane needs the key as issued, still honoured
    if (held && held.id !== keyId) held = null;
  }
  const o = order ? await h.getOrder(env, order) : null;   // reads only, up to spend()
  const f = cat === "refund" ? await refundFacts(env, h, order, keyId, o) : null;
  const owner = paidOwner(held) || (o?.status === "approved" || o?.status === "refunded" ? "o:" + order : "");
  // The refund webhook's index, only for a key the buyer showed they hold: the signed key itself, or a key the found
  // order points to (refundFacts takes the order's own key whenever an order was found). A key id typed alone could be
  // anybody's: it gets no entry, so a stranger's request cannot catch that key's card refund.
  const index = f?.key && ((keyVerified && f.key === keyId) || o) ? f.key : "";
  // the ticket and the index, in the lane of the purchase shown (if any)
  const why = await spend(env, h, req, index ? 2 : 1, "c", owner);
  if (why) return refused(why);

  const t = now(), token = hex(crypto.getRandomValues(new Uint8Array(32)));
  const ticket = { id: await newId(env), tokenHash: await sha(token), cat, subject, status: "open", created: t, updated: t, consentAt: t,
                   messages: [{ from: "user", at: t, text }], lang: "ko", unreadUser: false };
  if (contact) ticket.contact = contact;
  if (order) ticket.order = order;
  if (o) ticket.orderMatched = true;
  if (keyId) { ticket.keyId = keyId; ticket.keyVerified = keyVerified; }
  if (owner) ticket.owner = owner;
  const account = await member(env, req, h);
  if (account) ticket.account = account;
  const diag = cleanDiag(b.diag);
  if (diag) ticket.diag = diag;
  if (f) ticket.refund = { status: "requested", reason, asked: t, method: f.method, facts: f.facts };
  // kept only when the order is a bank transfer; otherwise it is dropped here, never stored
  if (f && refundAccount && o?.method === "bank") { await putRefundAccount(env, ticket.id, refundAccount); ticket.refund.account = true; }
  await save(env, ticket);
  // the refund webhook finds the ticket with one read
  if (index) await env.LICENSES.put("tkkey:" + index, ticket.id, { expirationTtl: LIMITS.keepLong });
  await feedNote(env, h, ctx, f ? "refund" : "ticket", ticket);
  await sellerMail(env, ctx, ticketKind(cat), { ticket: ticket.id, order });   // the seller's mail alert, if on (seller_mail.js)
  return json({ id: ticket.id, token }, 201);
}

// The same 404 for an unknown ticket and a wrong token; the token is hashed either way. The token comes from the
// X-Ticket-Token header (GET) or the JSON body (POST), never from a URL, where it would land in logs and history.
async function opened(env, id, token) {
  if (typeof token !== "string" || !TOKEN_RE.test(token)) return null;   // no KV read for what cannot be a token
  const t = await load(env, id);
  const given = await sha(token);
  return t && sameHex(given, t.tokenHash || "") ? t : null;
}
// The buyer saw this unread mark while the lane's budget kept it from being cleared in KV: remembered without a write
// (memory / Cache API, approximate), so the same mark is not reported as new again. Cleared for real tomorrow.
const seenKey = t => "seen:" + t.id;
async function stillUnread(origin, t) {
  return !!t.unreadUser && (await recall(origin, seenKey(t))) !== t.updated;
}

async function read(req, url, env, h) {
  const t = await opened(env, url.searchParams.get("id"), req.headers.get("X-Ticket-Token"));
  if (!t) return notFound();
  const view = publicView(t);   // still says unread, so the app can show what is new
  if (t.unreadUser) {
    // Not counted in the budget: only a seller reply sets the flag. With the ticket's lane used up (or not known) it
    // stays set in KV.
    if (!(await laneFull(env, h, ownerOf(t)))) { t.unreadUser = false; await save(env, t); }
    else if (!(await stillUnread(url.origin, t))) view.unreadUser = false;
    else await keep(url.origin, seenKey(t), t.updated, DAY);
  }
  return json({ ticket: view });
}

// The app's polling: many tickets in one call, nothing written, unread left as it is. A ticket that is not found (or
// whose token is wrong) costs a KV read like a found one, so after LIMITS.statusMisses of them the call reads no
// further: the tickets after that are left out of the answer (the app then keeps what it showed; null means gone).
async function statusBatch(req, url, env, h) {
  const b = await readBody(req);
  if (b === BIG) return tooLarge();
  const list = b && typeof b === "object" && !Array.isArray(b) ? b.tickets : null;
  if (!Array.isArray(list) || list.length < 1 || list.length > LIMITS.statusBatch ||
      !list.every(x => x && typeof x === "object" && typeof x.id === "string" && typeof x.token === "string" && x.id.length <= 64 && x.token.length <= 128))
    return bad("tickets");
  if (await overIp(req, env, h, url.origin, "status", LIMITS.statusPerIp)) return busy("ip");
  const out = Object.create(null);   // any id, "__proto__" too, is just a key
  let misses = 0;
  for (const x of list) {
    if (x.id in out) continue;
    if (misses >= LIMITS.statusMisses) break;
    const reads = TOKEN_RE.test(x.token) && ID_RE.test(String(x.id).trim().toUpperCase());   // what opened() reads KV for
    const t = await opened(env, x.id, x.token);
    if (!t && reads) misses++;
    out[x.id] = t ? { status: t.status, updated: t.updated, n: t.messages.length, unread: await stillUnread(url.origin, t) } : null;
  }
  return json({ tickets: out });
}

async function reply(req, url, env, h, ctx) {
  const b = await readBody(req);
  if (b === BIG) return tooLarge();
  const t = await opened(env, b?.id, b?.token);
  if (!t) return notFound();
  if (tooLong(b.text, LIMITS.text)) return bad("text");
  const text = clean(b.text, true);
  if (!text || chars(text) > LIMITS.text) return bad("text");
  if (t.status === "closed" && Date.now() - Date.parse(t.closedAt || t.updated) > LIMITS.reopenDays * 864e5) return json({ error: "closed" }, 409);
  if (t.messages.length >= LIMITS.messages) return json({ error: "full" }, 409);
  if (await overIp(req, env, h, url.origin, "reply", LIMITS.repliesPerIp)) return busy("ip");
  const why = await spend(env, h, req, 1, "r", ownerOf(t));
  if (why) return refused(why);
  const reopened = t.status === "closed";
  t.updated = now();
  t.messages.push({ from: "user", at: t.updated, text });
  t.status = "open";
  t.unreadUser = false;
  delete t.closedAt;
  await save(env, t);
  await feedNote(env, h, ctx, reopened ? "reopen" : "reply", t);
  return json({ ticket: publicView(t) });
}

async function close(req, url, env, h, ctx) {
  const b = await readBody(req);
  if (b === BIG) return tooLarge();
  const t = await opened(env, b?.id, b?.token);
  if (!t) return notFound();
  if (t.status !== "closed") {
    const why = await spend(env, h, req, 1, "", ownerOf(t));
    if (why) return refused(why);
    t.status = "closed"; t.closedAt = t.updated = now(); await save(env, t);
    await feedNote(env, h, ctx, "close", t);
  }
  return json({ ticket: publicView(t) });
}

// POST /support/refund-account {id, token, bank, number, holder}: the buyer gives (or corrects) the account a bank
// transfer is paid back to, on their own refund request while it is not finished. Sealed, deleted with the refund.
async function refundAccountRoute(req, url, env, h, ctx) {
  if (await overIp(req, env, h, url.origin, "rfa", LIMITS.createPerIp)) return busy("ip");
  const b = await readBody(req);
  if (b === BIG) return tooLarge();
  const t = await opened(env, b?.id, b?.token);
  if (!t) return notFound();
  const r = t.refund;
  if (!r || r.status === "done" || r.status === "rejected") return json({ error: "not refund" }, 409);
  const code = t.order || r.facts?.order || "";
  const o = code ? await h.getOrder(env, code) : null;
  if (o?.method !== "bank") return json({ error: "not bank" }, 409);
  const a = cleanAccount(b, ["bank", "number", "holder"]);
  if (a.error) return bad("refundAccount");
  const why = await spend(env, h, req, r.account ? 1 : 2, "", ownerOf(t));
  if (why) return refused(why);
  await putRefundAccount(env, t.id, a);
  if (!r.account) { r.account = true; t.updated = now(); await save(env, t); }
  await feedNote(env, h, ctx, "ticket", t);
  return json({ ok: true });
}

// The customer portal of a card subscription: a pre-signed Lemon Squeezy link where the buyer can cancel or change
// the card. Only for a key the server issued and still honours, checked like /renew checks one (h.heldKey: the text
// as issued, after the same clean-up as the app's; not revoked under either signature; not expired) and naming the
// subscription in its record too. A key that is anything else, and a subscription that is no longer active (no
// sub:<id>), get the same 404. Each key gets LIMITS.portalPerKey links a day (UTC; counted in the Stats object, so
// none while it cannot be reached), and every link handed out leaves a line in the dashboard's 기록.
// The link is kept 30 minutes per subscription, so pressing the button again does not call Lemon Squeezy again.
async function subscription(req, url, env, h) {
  if (await overIp(req, env, h, url.origin, "sub", LIMITS.subscriptionPerIp)) return busy("ip");
  const b = await readBody(req);
  if (b === BIG) return tooLarge();
  const held = typeof b?.key === "string" && b.key.length <= LIMITS.key ? await h.heldKey(env, b.key) : null;
  const sub = String(held?.payload?.sub || "");
  if (!held || !/^\d{1,20}$/.test(sub) || String(held.meta?.sub || "") !== sub) return notFound();
  if ((await env.LICENSES.get("sub:" + sub)) === null) return notFound();
  if (!env.LS_API_KEY) return json({ error: "unavailable" }, 503);
  let cap;
  try { cap = await h.stats(env, "/take", { items: [{ name: "portal:" + now().slice(0, 10) + ":" + held.id, ttl: 2 * DAY, max: LIMITS.portalPerKey }] }); }
  catch { return json({ error: "unavailable" }, 503); }
  if (cap?.ok !== true) return busy("day");
  const handed = async portal => {
    try { await h.audit(env, "app", "구독 관리 링크", "구독 " + sub + " · " + held.id); } catch {}
    return json({ portal });
  };
  const cached = await recall(url.origin, "portal:" + sub);
  if (cached) return handed(cached);
  let res;
  try {
    res = await fetch("https://api.lemonsqueezy.com/v1/subscriptions/" + sub, {
      headers: { Authorization: "Bearer " + env.LS_API_KEY, Accept: "application/vnd.api+json" },
      signal: AbortSignal.timeout(10000),
    });
  } catch { return json({ error: "unavailable" }, 503); }
  if (res.status === 404) return notFound();
  if (!res.ok) return json({ error: "unavailable" }, 503);
  const portal = (await res.json().catch(() => null))?.data?.attributes?.urls?.customer_portal;
  if (typeof portal !== "string" || !/^https:\/\/\S+$/.test(portal)) return json({ error: "unavailable" }, 503);
  await keep(url.origin, "portal:" + sub, portal, LIMITS.portalCache);
  return handed(portal);
}

// refunds: true always: refund (withdrawal) requests are taken even while the seller has closed support ("open").
async function info(url, env) {
  const c = await supportConfig(env);   // Korean only: ?lang= is ignored
  return json({ open: c.open, refunds: true, seller: c.seller, notice: c.notice, refundDays: c.refundDays,
                faq: c.faq.length ? c.faq : DEFAULT_FAQ.ko, faqDefault: !c.faq.length,
                categories: CATEGORIES, refundReasons: REFUND_REASONS, policy: ARTICLE_9.ko });
}

// A browser on another site can send text/plain or a form without asking; application/json needs a CORS preflight,
// and nothing here answers OPTIONS (404), so such a page cannot post at all. The app and /help send JSON.
const JSON_TYPE = /^\s*application\/json\s*(;|$)/i;

// /support/* (h: helpers from index.js: getOrder, putOrder, revoke, revokeSub, audit, accounts, verifySig, unb64url,
// allRecords, state, keyId, canonicalKey, heldKey, events, stats, cancelSubscription;
// ctx: the request's context, for ctx.waitUntil)
export async function support(req, url, env, h, ctx) {
  // a ticket token in a URL is refused outright, so a client that still puts it there shows up at once
  if (url.searchParams.has("token")) return json({ error: "token in url" }, 400);
  if (req.method === "POST" && !JSON_TYPE.test(req.headers.get("Content-Type") || "")) return json({ error: "content-type" }, 415);
  const route = req.method + " " + url.pathname;
  switch (route) {
    case "GET /support/info": return info(url, env);
    case "POST /support/ticket": return create(req, url, env, h, ctx);
    case "GET /support/ticket": return read(req, url, env, h);
    case "POST /support/ticket/reply": return reply(req, url, env, h, ctx);
    case "POST /support/ticket/close": return close(req, url, env, h, ctx);
    case "POST /support/refund-account": return refundAccountRoute(req, url, env, h, ctx);
    case "POST /support/tickets/status": return statusBatch(req, url, env, h);
    case "POST /support/subscription": return subscription(req, url, env, h);
  }
  return notFound();
}

// GET /help. Static page: every value it shows comes from the API and is put in with textContent. Korean only:
// ?lang=en shows the same Korean page.
export function helpPage(url) {
  const nonce = btoa(String.fromCharCode(...crypto.getRandomValues(new Uint8Array(16))));
  let html = HELP_HTML.replaceAll("__NONCE__", nonce);
  // The coming revision of the licence agreement (terms.json via build_terms.mjs), until 30 days after it is in force.
  if (TERMS_HELP_NOTICE.html && Date.now() < TERMS_HELP_NOTICE.until)
    html = html.replace('<div id="terms" class="box terms" hidden>', () => TERMS_HELP_NOTICE.html + '\n<div id="terms" class="box terms" hidden>');
  return new Response(html, { headers: {
    "content-type": "text/html; charset=utf-8", "cache-control": "no-store",
    "content-security-policy": `default-src 'none'; script-src 'nonce-${nonce}'; style-src 'nonce-${nonce}'; connect-src 'self'; img-src data:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'`,
    "x-frame-options": "DENY", "referrer-policy": "no-referrer", "x-content-type-options": "nosniff" } });
}

// GET /privacy. The policy is static HTML made from privacy/*.md by build_privacy.mjs (no Markdown at run time); only
// its four blanks change, filled here from the dashboard's settings, every value escaped, in one pass so a value can
// never fill in another blank. A blank the seller has not filled in says so. No script; a nonce for the one style.
export const PRIVACY_EMPTY = { ko: "판매자가 아직 입력하지 않았어요" };
const escHtml = s => String(s).replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
// What fills each blank. The privacy officer is a person: the representative's name, never the business name in its
// place; while it is empty the page shows the "not entered" mark and the dashboard warns in red.
export function privacyBlanks(c) {
  const s = c.seller || {}, p = c.privacy || {}, d = /^(\d{4})-(\d{2})-(\d{2})$/.exec(p.effectiveDate || "");
  const day = !d ? "" : d[1] + "년 " + Number(d[2]) + "월 " + Number(d[3]) + "일";
  return { OWNER_NAME: s.rep || "", OWNER_EMAIL: s.email || "", SUPABASE_REGION: p.dbRegion || "", EFFECTIVE_DATE: day };
}
// The new policy is in force from PRIVACY_FROM (src/accounts_gate.js privacyFrom(): never after accounts v2 start,
// ACCOUNTS_V2_FROM, and that start when PRIVACY_FROM is missing or not valid). Its notice has been on this page since the
// server of 2026-11-18 (ac65874). Before the start: the policy of 2026-11-13 (privacy_prev_page.js, its blanks filled as
// always) with a box at the top that links the new one, and ?next=1 the new one dated from the start (the seller's 시행일
// does not count yet), saying the policy of now applies until then. From the start: the new one, dated with the seller's
// 시행일 if it is on or after the start's day, else with that day. Without a valid start there is no date to announce: no
// box. While the new one is in force before accounts v2 start, it carries the member box below (withMembersNote).
const dayText = d => privacyBlanks({ privacy: { effectiveDate: d } }).EFFECTIVE_DATE;
const PRIVACY_NEXT = {
  ko: { box: d => "개인정보 처리방침이 " + d + "에 바뀌어요.", link: "바뀌는 처리방침 미리 보기", now: "지금의 처리방침 보기",
        until: d => d ? "이 처리방침은 " + d + "부터 시행해요. 그때까지는 지금의 개인정보 처리방침이 적용돼요."
                      : "이 처리방침은 아직 시행하지 않아요. 지금은 지금의 개인정보 처리방침이 적용돼요." },
};
const privacyHref = next => "/privacy" + (next ? "?next=1" : "");
const withNotice = (page, inner) =>
  page.replace("</style>", ".notice{background:var(--card);border:1px solid var(--accent);border-radius:12px;padding:12px 16px;margin:18px 0}\n</style>")
      .replace("<main>\n", '<main>\n<div class="notice"><p>' + inner + "</p></div>\n");
// Pre-registration on the official site (src/preorder.js) began on PRE_FROM, under the policy in force then, which stays
// word for word (privacy_prev_page.js): its own notice goes on that page, as a box under the date and a section at the
// end, #preorder (the site's consent text links it). It shows while that page does, so until the new policy is in force
// (PRIVACY_FROM, src/accounts_gate.js privacyFrom()), or without a start until the rows go (preShown). It changes nothing else the policy
// says, so it is not a change under the policy's 제12조. The new policy (privacy/*.md) lists it in its articles.
const PRE_FROM = "2026-11-20";
const PRE_UNSUB_URL = "https://systemboost-license.euning97.workers.dev/preorder/unsubscribe";   // preorder.js preorderUnsubscribe
const kst = ms => new Date(ms + 9 * 36e5).toISOString();
export const PRIVACY_PRE_CSS = ".prenote{background:var(--card);border:1px solid var(--accent);border-radius:12px;padding:12px 16px;margin:18px 0}\n";
const PRIVACY_PRE = {
  ko: { box: '공식 사이트의 사전예약에 신청한 분의 개인정보 처리는 <a href="#preorder">별도 안내: 공식 사이트 사전예약</a>에 적었어요.',
        title: "별도 안내: 공식 사이트 사전예약", head: ["구분", "내용"],
        lead: from => "이 안내는 공식 사이트(riye-web.github.io/SystemBoost)의 사전예약 창에서 신청한 분에게만 해당해요. " + from +
                      "부터 적용해요. 앱과 판매자 서버의 다른 개인정보 처리는 이 안내로 바뀌지 않아요.",
        rows: (until, del) => [
          ["처리하는 항목", "메일 주소, 관심 플랜, 사이트 언어, 신청 시각, 광고성 정보 수신 동의 시각"],
          ["목적", "정식 출시 알림 메일을 한 번 보내기. 그 밖의 메일은 보내지 않고, 다른 사람에게 제공하지 않아요"],
          ["받는 방법과 기간", "사전예약 창에서 동의 칸에 체크한 경우만, " + until + "(한국 시간)까지 받아요. 만 14세 이상만 신청할 수 있어요"],
          ["보유 기간과 파기", del + "에 서버에서 모두 지워요. 그 전에 지워 달라고 하면 바로 지워요. 판매자가 알림 메일을 보내려고 내려받은 메일 목록 파일과 네이버 메일의 보낸 메일도 그날 지워요. " +
                               "지운 기록은 Cloudflare 데이터베이스의 복구 기능에 최대 30일 남았다가 저절로 사라지고, 복구가 필요한 장애 때만 써요"],
          ["처리 위탁과 국외 이전", "판매자 서버를 운영하는 Cloudflare(제4조)가 처리하고 보관해요. 어느 나라의 데이터센터인지는 Cloudflare가 정해요. " +
                                   "출시 알림 메일은 판매자의 네이버 메일로 받는 분끼리 주소가 보이지 않게 숨은 참조로 보내요. 이때 받는 메일 주소와 메일 내용은 네이버 주식회사(대한민국)가 메일을 보내는 데 처리해요(처리 위탁, 국외 이전이 아니에요). 그 밖의 메일 발송 서비스는 쓰지 않아요. " +
                                   "판매자가 켠 경우 판매자만 보는 디스코드 채널로 새 신청 수(관심 플랜과 언어별 수)를 알려요. 메일 주소는 보내지 않아요"],
          ["너무 많은 신청 막기", "같은 곳에서 온 신청 수를 IP 주소와 그 주소가 속한 네트워크(같은 회사나 학교 등)로 만든 해시값(서버만 아는 값을 섞어 만들어요)으로 세고, 마지막 신청 뒤 1시간까지만 둬요. IP 주소와 브라우저 정보는 저장하지 않아요"],
          ["동의를 거부할 권리", "동의하지 않아도 돼요. 그러면 사전예약을 할 수 없을 뿐, 앱을 받거나 쓰는 데는 영향이 없어요"],
          ["열람 · 삭제 · 동의 철회", "제5조의 방법(웹 /help, 제10조의 메일)으로 언제든 요구할 수 있어요. 신청한 메일 주소로 본인을 확인해요. 수신 거부는 " + PRE_UNSUB_URL + " 에 신청한 메일 주소만 넣으면 바로 돼요(2027년 2월 28일까지). 그 주소의 사전예약 정보를 지우고, 그 뒤로 출시 알림 등 광고성 메일을 보내지 않아요"],
        ] },
};
function withPreorder(page, env) {
  if (!preShown()) return page;
  const T = PRIVACY_PRE.ko, end = kst(Date.parse(preUntil(env)));
  const until = dayText(end.slice(0, 10)) + " " + end.slice(11, 16);
  const rows = T.rows(until, dayText(kst(Date.parse(PRE.deleteAt)).slice(0, 10)))
    .map(([k, v]) => "<tr><td>" + escHtml(k) + "</td><td>" + escHtml(v) + "</td></tr>").join("");
  const section = '<section id="preorder">\n<h2>' + escHtml(T.title) + "</h2>\n<p>" + escHtml(T.lead(dayText(PRE_FROM))) + "</p>\n" +
    '<div class="tbl"><table><thead><tr><th>' + T.head.join("</th><th>") + "</th></tr></thead><tbody>" + rows + "</tbody></table></div>\n</section>\n";
  return page.replace("</style>", () => PRIVACY_PRE_CSS + "</style>")
    .replace('<nav class="toc"', () => '<div class="prenote" id="preorder-note"><p>' + T.box + '</p></div>\n<nav class="toc"')
    .replace("</main>", () => section + "</main>");
}
// How long paid orders are kept changed (5 years, pay/util.js KEEP_PAID) while the policy above still says 90 days for
// every order, word for word: a box under the date says what is different. The new policy has it in its table.
export const PRIVACY_KEEP = "주문 보관 기간 안내: 결제가 확인된 주문과 환불한 주문은 전자상거래 등에서의 소비자보호에 관한 법률에 따라 마지막으로 바뀐 날부터 5년 동안 보관해요(제2조의 '주문' 90일 대신 적용해요). 결제가 확인되지 않은 주문은 그대로 90일이에요. 보관하는 항목은 바뀌지 않아요.";
// The same for what else is different from the policy above until the new one is in force: each also in privacy.ko.md.
export const PRIVACY_NOW = [
  "키 기록 보관 기간: 키 기록(키 전체, 메일 주소, 메모)과 메일 주소로 키를 찾는 색인은 '정하지 않음' 대신, 키를 쓸 수 있는 동안과 키의 기간이 끝나거나 막힌 날부터 결제한 키 5년, 그 밖의 키 1년이에요. 막은 키의 식별 번호는 그 키에 적힌 기간이 끝날 때까지(기간이 없는 키는 계속) 남겨요.",
  "앱의 연결: 앱 0.9.0부터 키나 회원이 없어도 앱을 켤 때와 켜 둔 동안 하루에 한 번까지 판매자 서버에서 게임 호환성 목록과 기능 스위치를 받고, ★ 플랜 화면을 열면 판매 상태를 물어봐요. 이때 앱 버전과 IP 주소가 Cloudflare에 전달되고, 판매자는 이 요청을 저장하지 않아요.",
  "카드 결제: 지금은 카드 결제를 받지 않아요. 아래의 Lemon Squeezy에 관한 내용은 해당하는 사람이 없어요. 카드 결제를 열기 전에 결제 회사와 처리하는 정보를 이 방침에 적고 알려요.",
  "광고 메일: 공식 사이트에서 사전예약하며 광고성 정보 수신에 동의한 분께 보내는 정식 출시 알림 메일 1회만 보내요. 그 밖의 광고 메일은 보내지 않아요.",
];
// The new policy in force before accounts v2 start (PRIVACY_FROM <= now < ACCOUNTS_V2_FROM): its member articles describe
// accounts v2, which begin only then (licence agreement Article 8). This box, under the date, says what starts then and
// what the server does for members before: src/accounts.js legacy() and legacyWeb(), the server of 2026-11-13, which
// sends no device, country, raw address or "log" to the database and no mail; account_session() keeps the session's
// number and time made (its "last used" is that time, never updated without "log"). It is also on ?next=1 before the
// start, since it will be part of the page from then. d: accounts v2's first day as dayText gives it ("" when none).
export const PRIVACY_MEMBERS = d => [
  "회원 기능 안내: 이 처리방침에 적은 회원 기능 가운데 메일 주소로 가입하기와 계정에 메일 주소 더하기, 로그인한 기기, 2단계 인증, 회원 보안 기록, 메일 확인과 링크, " +
  "계정 복구 요청, 메일로 키 다시 받기(/keys/resend), 로그인한 앱에서 회원 계정에 남기는 오버클럭 책임 안내의 동의 기록, 비밀번호 찾기 · 계정 복구 요청 · 키 다시 받기 같은 메일 요청의 IP 해시값, " +
  "메일 주소의 해시값별 보낸 메일 수, 없는 아이디나 메일 주소로 로그인을 틀린 기록은 " + (d ? d + "부터 시작해요" : "아직 시작하지 않았어요") +
  ". 그 전에는 이 정보를 처리하지 않고, Resend로 메일을 보내지 않아요.",
  "그 전의 회원 가입과 로그인은 아이디로만 해요. 회원 정보로는 아이디, 비밀번호와 복구 코드(해시값으로만 저장), 가입과 마지막 로그인 시각, 동의한 안내문의 판과 동의 시각, " +
  "초대 코드, 초대한 회원, 초대 수와 보상 일수, 할인 티켓, 로그인 실패 횟수와 잠금 시각, 차단 여부, 로그인 세션(해시값, 세션 번호, 만든 시각, 만료 시각)만 Supabase에 저장해요. " +
  "메일 주소, 기기 이름, 기기 번호, 접속한 국가는 받지 않고, 회원 기능의 IP 주소는 너무 많은 요청을 막는 해시값으로만 써요. 제9조의 회원 보안 기록도 그때부터라서, 그 전에는 판매자 서버가 IP 주소를 그대로 남기는 곳이 없어요.",
  "그 전에 새로 정하는 비밀번호는 8자에서 72자이고 아이디와 같으면 안 돼요(10자 이상과 흔한 비밀번호 확인은 " + (d ? d + "부터" : "회원 기능이 시작할 때부터") + "예요). " +
  "비밀번호를 잊으면 아이디와 복구 코드로 다시 정해요. 앱의 '◈ 계정'에서는 비밀번호 변경, 로그아웃, 회원 탈퇴를 할 수 있어요.",
];
export const PRIVACY_MEMBERS_CSS = ".membernote{background:var(--card);border:1px solid var(--accent);border-radius:12px;padding:12px 16px;margin:18px 0}\n";
const withMembersNote = (page, d) => page
  .replace("</style>", () => PRIVACY_MEMBERS_CSS + "</style>")
  .replace('<nav class="toc"', () => '<div class="membernote" id="members-note">' + PRIVACY_MEMBERS(d).map(t => "<p>" + escHtml(t) + "</p>").join("") + '</div>\n<nav class="toc"');
// Only while the new policy is in force before accounts v2 start, or would be from PRIVACY_FROM (?next=1).
const membersNoteDue = env => Number.isFinite(privacyFrom(env)) && !accountsV2Open(env) && !(privacyFrom(env) >= accountsV2From(env));
export const PRIVACY_KEEP_CSS = ".keepnote{background:var(--card);border:1px solid var(--accent);border-radius:12px;padding:12px 16px;margin:18px 0}\n";
const withOrderKeep = page => page
  .replace("</style>", () => PRIVACY_KEEP_CSS + "</style>")
  .replace('<nav class="toc"', () => '<div class="keepnote" id="order-keep"><p>' + escHtml(PRIVACY_KEEP) + '</p>' + PRIVACY_NOW.map(t => '<p>' + escHtml(t) + '</p>').join("") + '</div>\n<nav class="toc"');
// Korean only: ?lang=en shows the same Korean page.
export async function privacyPage(url, env) {
  const c = await supportConfig(env), v = privacyBlanks(c), T = PRIVACY_NEXT.ko;
  const start = privacyDay(env), next = url.searchParams.get("next") === "1";
  const members = page => membersNoteDue(env) ? withMembersNote(page, accountsV2Day(env) && dayText(accountsV2Day(env))) : page;
  let page;
  if (privacyOpen(env)) {
    const own = /^\d{4}-\d{2}-\d{2}$/.test(c.privacy?.effectiveDate || "") ? c.privacy.effectiveDate : "";
    v.EFFECTIVE_DATE = dayText(own >= start ? own : start);
    page = members(PRIVACY_HTML.ko);
  } else if (next) {
    const day = start && dayText(start);
    v.EFFECTIVE_DATE = day;
    page = withNotice(members(PRIVACY_HTML.ko), escHtml(T.until(day)) + ' <a href="' + privacyHref(false) + '">' + escHtml(T.now) + "</a>");
  } else {
    page = !start ? PRIVACY_PREV_HTML.ko
         : withNotice(PRIVACY_PREV_HTML.ko, escHtml(T.box(dayText(start))) + ' <a href="' + privacyHref(true) + '">' + escHtml(T.link) + "</a>");
    page = withPreorder(withOrderKeep(page), env);
  }
  const nonce = btoa(String.fromCharCode(...crypto.getRandomValues(new Uint8Array(16))));
  const html = page.replaceAll("__NONCE__", nonce)
    .replace(/\{\{(OWNER_NAME|OWNER_EMAIL|SUPABASE_REGION|EFFECTIVE_DATE)\}\}/g,
             (_, k) => v[k] ? escHtml(v[k]) : '<span class="blank">' + PRIVACY_EMPTY.ko + "</span>");
  return new Response(html, { headers: {
    "content-type": "text/html; charset=utf-8", "cache-control": "no-store",
    "content-security-policy": `default-src 'none'; style-src 'nonce-${nonce}'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'`,
    "x-frame-options": "DENY", "referrer-policy": "no-referrer", "x-content-type-options": "nosniff" } });
}

// GET /terms. The licence agreement as the app shows it, made from the app's eula.txt by build_terms.mjs
// (static, no script, nothing filled in). Korean only: ?lang=en shows the same Korean page. It is on the sales page (/help links to it) so a change can be announced
// there 30 days ahead (EULA Article 13).
// Below the agreement (outside its text) the seller's identity from 고객센터 설정, as /help shows it: only the fields
// filled in, each escaped; "not entered yet" when none is.
export const SELLER_LABELS = {
  ko: { title: "판매자 정보", empty: "판매자가 아직 입력하지 않았어요",
        name: "상호", rep: "대표자", address: "주소", bizNo: "사업자등록번호", mailOrderNo: "통신판매업 신고번호", email: "메일", phone: "전화", hours: "문의 받는 시간" },
};
const TERMS_SELLER_CSS = ".seller{background:var(--card);border:1px solid var(--line);border-radius:12px;padding:12px 16px;margin:32px 0 0;font-size:14px}" +
  ".seller dl{display:grid;grid-template-columns:max-content 1fr;gap:4px 14px;margin:8px 0 0}.seller dt{color:var(--muted)}.seller dd{margin:0}\n";
/** The filled-in seller fields, trimmed, in SELLER_FIELDS order. */
export const sellerFilled = c => Object.fromEntries(SELLER_FIELDS.map(f => [f, String(c?.seller?.[f] ?? "").trim()]).filter(([, v]) => v));
export function sellerBlock(c) {
  const L = SELLER_LABELS.ko, s = sellerFilled(c);
  const rows = Object.entries(s).map(([f, v]) => "<dt>" + escHtml(L[f]) + "</dt><dd>" + escHtml(v) + "</dd>").join("");
  return '<footer class="seller" id="seller" aria-label="' + escHtml(L.title) + '"><b>' + escHtml(L.title) + "</b>" +
         (rows ? "<dl>" + rows + "</dl>" : '<p class="lead">' + escHtml(L.empty) + "</p>") + "</footer>\n";
}
export async function termsPage(url, env) {
  const nonce = btoa(String.fromCharCode(...crypto.getRandomValues(new Uint8Array(16))));
  let c = null;
  try { c = await supportConfig(env); } catch { /* the agreement still shows */ }
  // ?v=<version>: an earlier version kept in terms_page.js (the one binding until the current one is in force).
  const v = url?.searchParams?.get("v");
  const base = v && Object.hasOwn(TERMS_ARCHIVE, v) ? TERMS_ARCHIVE[v] : TERMS_HTML;
  const page = base.replace("</style>", () => TERMS_SELLER_CSS + "</style>").replace("</main>", () => "</main>\n" + sellerBlock(c));
  return new Response(page.replaceAll("__NONCE__", nonce), { headers: {
    "content-type": "text/html; charset=utf-8", "cache-control": "no-store",
    "content-security-policy": `default-src 'none'; style-src 'nonce-${nonce}'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'`,
    "x-frame-options": "DENY", "referrer-policy": "no-referrer", "x-content-type-options": "nosniff" } });
}

// ---------------------------------------------------------------- dashboard
const refundOpen =m => m?.rs === "requested" || m?.rs === "approved";
// Up to 10 list pages (10,000 tickets); out.truncated says there were more, and the dashboard says so.
async function rows(env) {
  const out = [];
  out.truncated = true;
  let cursor;
  for (let i = 0; i < 10; i++) {
    const r = await env.LICENSES.list({ prefix: "tk:", cursor, limit: 1000 });
    for (const k of r.keys) if (k.metadata) out.push({ id: k.name.slice(3), ...k.metadata });
    if (r.list_complete) { out.truncated = false; break; }
    cursor = r.cursor;
  }
  return out;
}
export async function supportCounts(env) {   // for the dashboard summary: one list call (ticketsMore: counted from the first 1,000)
  const r = await env.LICENSES.list({ prefix: "tk:", limit: 1000 });
  // depositTickets: order code -> the newest 입금 확인 ticket that is not closed, for the summary's deposit to-do
  const newest = {};
  for (const k of r.keys) {
    const m = k.metadata;
    if (m?.cat !== "deposit" || m.status === "closed" || !ORDER_RE.test(m.order || "")) continue;
    if (!newest[m.order] || String(m.updated) > newest[m.order].updated) newest[m.order] = { id: k.name.slice(3), updated: String(m.updated) };
  }
  const depositTickets = Object.fromEntries(Object.entries(newest).map(([code, x]) => [code, x.id]));
  return { ticketsOpen: r.keys.filter(k => k.metadata?.status === "open").length, refundsOpen: r.keys.filter(k => refundOpen(k.metadata)).length,
           ...(r.list_complete === false ? { ticketsMore: true } : {}), depositTickets };
}
// The order a 입금 확인 ticket names, for the dashboard's ticket view: what the seller checks against the bank record,
// and when the 24 hours (DEPOSIT_HOURS, from the first "I paid") run out. null: no such order (any more).
async function depositOrder(env, h, code) {
  const o = code && ORDER_RE.test(code) ? await h.getOrder(env, code) : null;
  if (!o) return null;
  const paid = Date.parse(o.paidAt || "");
  return { code: o.code, plan: o.plan || "", status: o.status || "", method: o.method || "manual", at: o.at || "", paidAt: o.paidAt || "",
           due: Number.isFinite(paid) ? new Date(paid + DEPOSIT_HOURS * 36e5).toISOString().replace(/\.\d+Z$/, "Z") : "",
           payer: o.payer || "", msg: o.msg || "", keyId: o.keyId || "", reason: o.reason || "" };
}
// names: ticket numbers the dashboard's feed shows but its list does not (another tab, older): their row comes back
// in `named` from the same list call, so the feed costs no KV list of its own.
async function list(env, status, q, names = "") {
  if (!["open", "answered", "closed", "refund", "all"].includes(status)) status = "open";
  const all = await rows(env);
  const count = { open: 0, answered: 0, closed: 0, refund: 0 };
  for (const r of all) { if (r.status in count) count[r.status]++; if (refundOpen(r)) count.refund++; }
  q = q.trim().toLowerCase();
  const pick = all.filter(r => (status === "all" || (status === "refund" ? refundOpen(r) : r.status === status)) &&
                               (!q || [r.id, r.subj, r.order, r.acct, r.key].some(v => String(v || "").toLowerCase().includes(q))));
  pick.sort((a, b) => (b.status === "open") - (a.status === "open") || String(b.updated).localeCompare(String(a.updated)));
  const want = new Set(String(names).split(",").filter(id => ID_RE.test(id)).slice(0, 100)), named = {};
  for (const r of all) if (want.has(r.id)) named[r.id] = { subj: r.subj, cat: r.cat, status: r.status, ...(r.rs ? { rs: r.rs } : {}) };
  // more: the filter matched more than the 300 shown; truncated: there are more than 10,000 tickets, some not looked at
  return { tickets: pick.slice(0, 300), count, ...(pick.length > 300 ? { more: true } : {}), ...(all.truncated ? { truncated: true } : {}),
           ...(want.size ? { named } : {}) };
}

// The keys a refund would block: every key of a manual order (a bundle has several, each note starts with the
// order code); for a card subscription every key it was given (a plan change or a renewal gives a new one);
// otherwise the one key of the request: the order's own key, or the key the buyer named when it belongs to that
// order. A key of another purchase (facts.mismatch) is never blocked by this request.
const keyRow = (m, h) => ({ id: m.id, plan: m.plan || "", issued: m.issued || "", expires: m.expires || "", state: h.state(m), note: m.note || "",
                            ...(m.sub ? { sub: String(m.sub) } : {}) });
// owned: the buyer showed they hold that key. It is the key they pasted (signature checked), or a key of the order
// they named and the server found, or of the order a pasted key belongs to, or another key of the same card
// subscription. A key id typed alone shows nothing: anybody who once saw it could type it. o = the record of the
// request's order code, if any.
function owns(t, k, o) {
  const f = t.refund?.facts || {}, codes = [];
  if (t.keyVerified && k.id === t.keyId) return true;
  if (f.sub && !f.mismatch && (t.keyVerified || t.orderMatched) && String(k.sub || "") === String(f.sub)) return true;
  if (t.orderMatched && t.order) codes.push(t.order);
  if (t.keyVerified && !f.mismatch && f.order) codes.push(f.order);
  return codes.some(c => String(k.note || "").startsWith(c) || (o?.code === c && o.keyId === k.id));
}
async function subKeyIds(env, sub) {
  const ids = new Set();
  if (!/^\d{1,20}$/.test(sub)) return ids;
  try { for (const id of JSON.parse((await env.LICENSES.get("subkeys:" + sub)) || "[]")) if (KEY_RE.test(id)) ids.add(id); } catch {}
  return ids;
}
// shown: the buyer pasted this key in the request. That is all the server can say about a key's use: it does not
// record which PC registered a key or when the app last checked it.
async function keysFor(env, t, h) {
  const f = t.refund?.facts || {}, code = t.order || f.order || "";
  const o = code ? await h.getOrder(env, code) : null;
  let recs = [];
  if ((t.refund?.method === "manual" || t.refund?.method === "bank") && code) {
    recs = (await h.allRecords(env)).filter(m => String(m.note || "").startsWith(code));
  } else {
    const id = f.keyId || (!f.mismatch && t.keyId) || o?.keyId || "";
    const m = await keyMeta(env, id);
    if (m) recs = [{ id, ...m }];
    if (m?.sub) for (const sid of await subKeyIds(env, String(m.sub))) {
      if (sid === id) continue;
      const s = await keyMeta(env, sid);
      if (s && String(s.sub || "") === String(m.sub)) recs.push({ id: sid, ...s });
    }
  }
  return recs.map(m => ({ ...keyRow(m, h), owned: owns(t, m, o), ...(t.keyVerified && m.id === t.keyId ? { shown: true } : {}) }));
}
// For the dashboard's warning: the purchase the other key belongs to (all of its order's keys when they are known).
async function otherKeys(env, t, h) {
  const f = t.refund?.facts || {};
  if (!f.mismatch) return null;
  const recs = f.otherOrder ? (await h.allRecords(env)).filter(m => String(m.note || "").startsWith(f.otherOrder)) : [];
  if (!recs.some(m => m.id === f.otherKeyId)) { const m = await keyMeta(env, f.otherKeyId); if (m) recs.push({ id: f.otherKeyId, ...m }); }
  return recs.map(m => keyRow(m, h));
}

// The payment-company payment a refund request is about: {id, refunded, left}, or null when it is not one (also for
// requests stored before the method "pg" was known). The payment of the key the request names, else of its order code.
async function pgPayment(env, t, h) {
  const f = t.refund?.facts || {};
  return typeof h.payOf === "function" ? await h.payOf(env, t.order || f.order || "", String(f.sub || ""), f.mismatch ? "" : String(f.keyId || "")) : null;
}
// Only a paid (approved) order becomes "refunded"; a request, a rejected or an unknown order stays as it is.
async function markRefunded(env, h, o) {
  if (o?.status !== "approved") return false;
  o.status = "refunded"; o.refundedAt = now();
  await h.putOrder(env, o);
  return true;
}
// /claim keeps handing out an order's key (and a bundle's keys) for 30 days; after a refund it must not.
async function dropClaims(env, code) {
  for (const k of ["session:" + code, "bundle:" + code]) if ((await env.LICENSES.get(k)) !== null) await env.LICENSES.delete(k);
}

// Returns a plain object; `status` (if any) is the HTTP status. Admin errors are Korean sentences like the rest.
export async function supportAdmin(env, route, body, url, h) {
  const nf = { status: 404, error: "문의를 찾지 못했어요" };
  switch (route) {
    // a search goes in a POST body (the words may be a buyer's order code or member id: not for addresses and logs)
    case "GET /support": return list(env, url.searchParams.get("status") || "open", "", url.searchParams.get("names") || "");
    case "POST /support": return list(env, String(body.status || "open"), String(body.q || ""), String(body.names || ""));
    case "GET /support/feed": {   // the Durable Object only, no KV
      const a = url.searchParams.get("after");
      if (a !== null && !/^\d{1,15}$/.test(a)) return { status: 400, error: "after는 숫자예요" };
      try { return await h.events(env, "/feed", a === null ? {} : { after: Number(a) }); }
      catch { return { status: 503, error: "새 소식을 불러오지 못했어요" }; }
    }
    case "GET /support/config": return { config: await supportConfig(env) };
    case "POST /support/config": {
      const r = checkConfig(body);
      if (r.error) return { status: 400, error: r.error };
      // an empty field may wait (sales stay closed until it is filled); a filled one must be the real thing
      const bad = SELLER_REQUIRED.find(f => r.config.seller[f] && !sellerFieldOk(f, r.config.seller[f]));
      if (bad) return { status: 400, field: bad, error: SELLER_HOW[bad] + "를 적어 주세요. '준비 중', '없음', '-' 같은 말은 받지 않아요. 모르면 비워 두세요(판매가 열리지 않아요). 구매자에게 적은 그대로 보여요" };
      await env.LICENSES.put("config:support", JSON.stringify(r.config));
      await h.audit(env, "admin", "고객센터 설정", (r.config.open ? "문의 받기" : "문의 닫음") + " · 청약철회 " + r.config.refundDays + "일 · FAQ " + r.config.faq.length + "개");
      return { config: r.config };
    }
    case "POST /support/delete": {
      const id = String(body.id || "").trim().toUpperCase();
      if (!ID_RE.test(id)) return { status: 400, error: "문의 번호 형식이 아니에요 (T-XXXX-XXXX)" };
      await env.LICENSES.delete("tk:" + id);
      try { await h.events(env, "/forget", { ticket: id }); } catch { /* the feed keeps at most 30 days anyway */ }
      await h.audit(env, "admin", "문의 삭제", id);
      return { ok: true };
    }
  }
  const t = await load(env, route.startsWith("GET ") ? url.searchParams.get("id") : body.id);
  switch (route) {
    case "GET /support/ticket": {
      if (!t) return nf;
      const other = await otherKeys(env, t, h), pg = t.refund && t.refund.status !== "done" ? await pgPayment(env, t, h) : null;
      if (pg) t.refund.method = "pg";
      const o = t.refund && !pg && (t.order || t.refund.facts?.order) ? await h.getOrder(env, t.order || t.refund.facts.order) : null;
      return { ticket: adminView(t), ...(pg ? { payment: pg } : {}), ...(o?.amount > 0 ? { paid: o.amount } : {}), keys: await keysFor(env, t, h), ...(other ? { otherKeys: other } : {}),
               ...(t.cat === "deposit" ? { depositOrder: await depositOrder(env, h, t.order) } : {}),
               ...(t.refund?.account ? { refundAccount: await getRefundAccount(env, t.id) } : {}) };
    }
    // A 입금 확인 ticket: approve (issue the key exactly as 판매·키's '승인' does, index.js approveOrder) or reject (the
    // seller's reason, index.js rejectOrder) the order it names, and tell the buyer in the thread (SAY.depositOk / No).
    case "POST /support/deposit": {
      if (!t) return nf;
      if (t.cat !== "deposit" || !ORDER_RE.test(t.order || "")) return { status: 400, error: "입금 확인 문의가 아니에요" };
      let r, text;
      if (body.action === "approve") {
        r = await h.approveOrder(env, { code: t.order, email: body.email, note: body.note });
        text = SAY.depositOk.ko(t.order);
      } else if (body.action === "reject") {
        const reason = clean(body.reason);
        if (!reason || chars(reason) > 100) return { status: 400, error: "거절 사유를 1~100자로 적어 주세요. 구매자에게 그대로 보여요" };
        r = await h.rejectOrder(env, { code: t.order, reason });
        text = SAY.depositNo.ko(reason);
      } else return { status: 400, error: "action은 approve 또는 reject예요" };
      if (r.http !== 200) return { ...r.body, status: r.http };
      const replied = say(t, text);   // false: the thread is full (30 messages); the order is decided anyway
      t.status = "answered";
      delete t.closedAt;
      await save(env, t);
      const { key, id, keys, ids } = r.body;
      return { ticket: adminView(t), depositOrder: await depositOrder(env, h, t.order), replied,
               ...(body.action === "approve" ? { key, id, keys, ids } : {}) };
    }
    case "POST /support/reply": {
      if (!t) return nf;
      const text = clean(body.text, true);
      if (!text || chars(text) > LIMITS.text) return { status: 400, error: "답장은 1~" + LIMITS.text + "자예요" };
      if (t.messages.length >= LIMITS.messages) return { status: 409, error: "메시지가 " + LIMITS.messages + "개라 더 쓸 수 없어요" };
      say(t, text);
      t.status = body.close ? "closed" : "answered";
      if (body.close) t.closedAt = t.updated; else delete t.closedAt;
      await save(env, t);
      return { ticket: adminView(t) };
    }
    case "POST /support/status": {
      if (!t) return nf;
      if (body.status !== "open" && body.status !== "closed") return { status: 400, error: "상태는 open 또는 closed예요" };
      if (t.status !== body.status) {
        t.status = body.status;
        t.updated = now();
        if (body.status === "closed") t.closedAt = t.updated; else delete t.closedAt;
        await save(env, t);
      }
      return { ticket: adminView(t) };
    }
    case "POST /support/refund": return refundAction(env, t, body, h);
  }
  return { status: 404, error: "not found" };
}

function amountOf(v) {   // undefined = not given, null = wrong
  if (v === undefined || v === null || v === "") return undefined;
  const n = typeof v === "number" ? v : /^\d{1,9}$/.test(String(v).replace(/,/g, "").trim()) ? Number(String(v).replace(/,/g, "").trim()) : NaN;
  return Number.isInteger(n) && n >= 0 && n <= LIMITS.amount ? n : null;
}

async function refundAction(env, t, body, h) {
  if (!t) return { status: 404, error: "문의를 찾지 못했어요" };
  const r = t.refund;
  if (!r) return { status: 400, error: "환불 요청이 아니에요" };
  if (!["approve", "reject", "done"].includes(body.action)) return { status: 400, error: "action은 approve, reject, done 중 하나예요" };
  if (r.status === "done") return { status: 409, error: "이미 환불을 마친 요청이에요" };
  const amount = amountOf(body.amount);
  if (amount === null) return { status: 400, error: "금액은 0 이상의 정수(원)예요" };
  const message = clean(body.message, true);
  if (chars(message) > LIMITS.text) return { status: 400, error: "메시지는 " + LIMITS.text + "자까지예요" };
  const code = t.order || r.facts?.order || "", at = now();
  const what = [t.id, code, amount !== undefined ? amount.toLocaleString("en-US") + "원" : ""].filter(Boolean);

  if (body.action === "approve") {
    Object.assign(r, { status: "approved", decidedAt: at });
    delete r.rejectReason;
    if (amount !== undefined) r.amount = amount;
    say(t, message || SAY.approved.ko);
    t.status = "answered";
    await save(env, t);
    await h.audit(env, "admin", "환불 승인", what.join(" · "));
    return { ticket: adminView(t) };
  }
  if (body.action === "reject") {
    const reason = clean(body.reason, true);
    if (!reason || chars(reason) > LIMITS.reason) return { status: 400, error: "거절 사유를 적어 주세요 (" + LIMITS.reason + "자까지, 구매자에게 보여요)" };
    Object.assign(r, { status: "rejected", rejectReason: reason, decidedAt: at });
    if (r.account) { await dropRefundAccount(env, t.id); r.account = false; r.accountDeleted = at; }   // no refund: not needed any more
    say(t, message || SAY.rejected.ko(reason));
    t.status = "answered";
    await save(env, t);
    await h.audit(env, "admin", "환불 거절", [t.id, code, reason].filter(Boolean).join(" · "));
    return { ticket: adminView(t) };
  }
  // done: the seller has paid the money back (by hand, or in Lemon Squeezy). A payment company's payment says itself
  // whether it was paid back: not before that (refunding it in the 결제 tab closes this request on its own).
  const pg = await pgPayment(env, t, h);
  if (pg && !(pg.refunded > 0))
    return { status: 409, payment: pg.id, error: "결제 회사(카드)로 받은 결제(" + pg.id + ")예요. 아직 돌려준 돈이 없어서 '환불 완료'로 바꾸지 않았어요. '결제' 탭에서 이 결제를 열어 환불하세요. 환불되면 이 요청도 '환불 완료'로 바뀌어요." };
  if (pg) r.method = "pg";
  const all = await keysFor(env, t, h), o = code ? await h.getOrder(env, code) : null;
  if (!all.length && o?.status !== "approved")
    return { status: 409, error: "이 요청에는 막을 키가 없고, 승인된(결제가 확인된) 주문도 아니에요. 주문 코드와 키를 확인해 주세요" +
                                 (r.facts?.mismatch ? ". 구매자가 적은 키는 다른 구매의 키예요" : "") + "." };
  // keys: the ones to block when only part of a bundle is refunded (the seller ticks them); all of them when not given
  let keys = all;
  if (body.keys != null) {
    if (!Array.isArray(body.keys) || !body.keys.length || body.keys.length > 100 || !body.keys.every(id => typeof id === "string" && all.some(k => k.id === id)))
      return { status: 400, error: "막을 키를 이 요청의 키 중에서 하나 이상 골라 주세요" };
    keys = all.filter(k => body.keys.includes(k.id));
  }
  // A key the buyer did not show they hold is blocked only on a second, explicit yes from the seller: a stranger may
  // have typed somebody else's key id to get that key blocked.
  const doubt = body.revoke !== false ? keys.filter(k => k.state !== "revoked" && !k.owned).map(k => k.id) : [];
  if (doubt.length && body.confirmUnverified !== true)
    return { status: 409, unverified: doubt,
             error: "키 소유 확인 안 됨: 구매자가 키 식별 번호만 적어서 이 키(" + doubt.join(", ") + ")가 구매자의 것인지 확인되지 않았어요. " +
                    "다른 사람의 키를 적었을 수도 있어요. 구매자의 키가 맞는지 확인한 뒤 한 번 더 확인하고 누르세요." };
  const ids = [], subs = [...new Set(keys.filter(k => k.sub).map(k => k.sub))], cancelled = [], cancelFailed = [];
  if (body.revoke !== false) {
    // a card subscription: every key it was given goes off (h.revokeSub), and its renewals stop. Cancelling it in
    // Lemon Squeezy (h.cancelSubscription) is the order code's part; called only where it exists.
    const bySub = new Set();
    for (const sub of subs) for (const id of (typeof h.revokeSub === "function" ? await h.revokeSub(env, sub, "환불", "admin") : [])) bySub.add(id);
    for (const k of keys) {
      if (k.state !== "revoked" && !bySub.has(k.id)) await h.revoke(env, k.id, "환불", "admin");
      ids.push(k.id);
    }
    for (const id of bySub) if (!ids.includes(id)) ids.push(id);
    if (typeof h.cancelSubscription === "function")
      for (const sub of subs) {
        try { const r = await h.cancelSubscription(env, sub, "환불");   // {ok: false, reason} when it could not (or no API key)
              (r === false || r?.ok === false) ? cancelFailed.push(sub) : cancelled.push(sub); }
        catch { cancelFailed.push(sub); }
      }
  }
  // part of a bundle: the order stays approved and its keys claimable (the kept keys are still the buyer's)
  const kept = body.revoke !== false ? all.filter(k => k.state !== "revoked" && !ids.includes(k.id)).map(k => k.id) : [];
  if (!kept.length) {
    await markRefunded(env, h, o);
    if (code) await dropClaims(env, code);
  }
  Object.assign(r, { status: "done", decidedAt: at });
  delete r.rejectReason;
  if (r.account) { await dropRefundAccount(env, t.id); r.account = false; r.accountDeleted = at; }   // paid back: the account goes
  if (amount !== undefined) r.amount = amount;
  if (ids.length) r.revoked = ids;
  if (kept.length) r.kept = kept; else delete r.kept;
  say(t, message || (ids.length ? SAY.doneKeys.ko : SAY.done.ko));
  t.status = "answered";
  await save(env, t);
  await h.audit(env, "admin", "환불 완료", [...what, ids.length ? "키 " + ids.join(", ") : "키 그대로", kept.length ? "남긴 키 " + kept.length + "개" : "",
                                            cancelled.length ? "구독 해지 " + cancelled.join(", ") : "", cancelFailed.length ? "구독 해지 실패 " + cancelFailed.join(", ") : "",
                                            doubt.length ? "소유 확인 안 된 키를 판매자가 확인함" : ""].filter(Boolean).join(" · "));
  return { ticket: adminView(t), revoked: ids, ...(kept.length ? { kept } : {}), ...(subs.length ? { subs, cancelled, cancelFailed, cancelAvailable: typeof h.cancelSubscription === "function" } : {}) };
}

// Called by the Lemon Squeezy refund webhooks after they blocked keyId: the newest refund ticket naming that key
// is marked done. A key the buyer named from another purchase does not count. When no ticket names that key and it
// belongs to a card subscription, the subscription's other keys are tried too (a request may name the key before a
// plan change or a renewal): two KV reads when the key has no subscription and there is no ticket.
export async function webhookRefund(env, keyId, h, expand = true) {
  if (await closeRefund(env, keyId, h, [keyId])) return true;
  if (!expand || !KEY_RE.test(keyId || "")) return false;
  const sub = String((await keyMeta(env, keyId))?.sub || "");
  return sub ? (await webhookRefundSub(env, sub, h, [keyId])) > 0 : false;
}
// Called by revokeSub (index.js) after a refund webhook blocked a subscription's keys, also when the subscription was
// cancelled first (then sub:<id> is gone and the refund webhook alone would not find the request): every refund ticket
// naming one of its keys (ids and subkeys:<sub>) is marked done. -> how many were.
export async function webhookRefundSub(env, sub, h, ids = []) {
  const all = await subKeyIds(env, String(sub));
  for (const id of ids) if (KEY_RE.test(id)) all.add(id);
  let n = 0;
  for (const id of all) if (await closeRefund(env, id, h, [...all])) n++;
  return n;
}
async function closeRefund(env, keyId, h, revoked) {
  const id = await env.LICENSES.get("tkkey:" + keyId);
  const t = id ? await load(env, id) : null;
  const r = t?.refund, f = r?.facts || {};
  if (!r || r.status === "done" || (f.keyId !== keyId && (f.mismatch || t.keyId !== keyId))) return false;
  Object.assign(r, { status: "done", decidedAt: now(), revoked: revoked.slice(0, 50) });
  delete r.rejectReason;
  if (await pgPayment(env, t, h)) r.method = "pg";
  else if (r.method === "unknown") r.method = "card";
  const code = t.order || f.order || "";
  if (code) { await markRefunded(env, h, await h.getOrder(env, code)); await dropClaims(env, code); }
  say(t, (r.method === "pg" ? SAY.pg : SAY.card).ko);
  t.status = "answered";
  await save(env, t);
  await feedNote(env, h, null, "card", t);
  await h.audit(env, "webhook", "환불 완료", t.id + " · " + keyId);
  return true;
}
