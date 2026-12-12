// The purchase confirmation on /thanks: the part of the contract a buyer keeps (전자상거래법 제13조 제2항: plan, order code,
// price paid, dates, how it is paid, withdrawal and when the money is back, late payment, how a dispute is settled, the
// minors notice, the licence agreement's version, the seller). The app's key window shows the same
// (app/SystemBoost.App/Services/PurchaseTerms.cs). The seller's details are the dashboard's 고객센터 settings
// (config:support), as on /help and in the app; an empty field gets no line, so nothing hints at a registration
// number that does not exist. Only relative links: the page is the server's own.
//   thanks() in index.js:  ${await purchaseNote(env, key, code)}  after the key
// The amount comes from what is stored: the payment-company payment, the order's amount, else (orders from before the
// amount was kept) the server's price of that plan. With a discount ticket or a bundle the server does not know it.
import { getPay } from "./pay/core.js";
import { PRICE_WON } from "./pay/prices.js";
import { DEPOSIT_GUIDE, sellerGaps, supportConfig } from "./support.js";

// The licence agreement the app asks for (app/SystemBoost.App/Services/Eula.cs Version; test_purchase_note.mjs
// compares the two). Its text is in the app only: '설정' → '사용권 계약 보기'.
export const EULA_VERSION = "2026-12-13";
// 사용권 계약 제9조 제1항: the dashboard's 청약철회 기간 may be longer, never shorter (PurchaseInfo.LegalDays)
export const LEGAL_DAYS = 7;

const TIER_KO = { premium: "프로", ultra: "울트라", biz: "산업" };
const SELLER_ROWS = [["name", "상호"], ["rep", "대표자"], ["address", "주소"], ["bizNo", "사업자등록번호"],
                     ["mailOrderNo", "통신판매업 신고번호"], ["email", "메일"], ["phone", "전화"], ["hours", "문의 받는 시간"]];

const esc = s => String(s).replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const kstDay = ms => new Date(ms + 9 * 3600e3).toISOString().slice(0, 10);   // the date in Korea

// The key's signed part, as the server wrote it (the key on /thanks comes from the server's own store).
function payloadOf(key) {
  const p = String(key || "").trim().split(".")[0] || "";
  try {
    const bin = atob(p.replace(/-/g, "+").replace(/_/g, "/") + "===".slice((p.length + 3) % 4));
    const o = JSON.parse(new TextDecoder().decode(Uint8Array.from(bin, c => c.charCodeAt(0))));
    return o && typeof o === "object" && !Array.isArray(o) ? o : null;
  } catch { return null; }
}

const won = n => String(n).replace(/\B(?=(\d{3})+(?!\d))/g, ",") + "원";
// {code, amount (won, 0: unknown), ticket} of the order a key came from
async function orderOf(env, code) {
  if (!/^SB-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$/.test(code || "")) return null;
  let o = null, p = null;
  try { o = (await env.LICENSES.getWithMetadata("ord:" + code))?.metadata || null; p = await getPay(env, code); } catch { /* the lines without it */ }
  if (!o && !p) return null;
  const listed = o && !o.ticket && Object.hasOwn(PRICE_WON, o.plan) ? PRICE_WON[o.plan] : 0;
  return { code, amount: Number(p?.amount) || Number(o?.amount) || listed, ticket: Number(o?.ticket) || 0 };
}

/// The confirmation's lines (plain text) and the seller's filled-in rows. code: the order the key came from.
export async function purchaseLines(env, key, code = "") {
  const c = await supportConfig(env), known = sellerGaps(c).length === 0, order = await orderOf(env, code);
  // 전자상거래법 제17조 제1항: the days count from the day the buyer can know the seller's address. Without it there is no last day.
  const open = days => `청약철회: 판매자 정보가 아직 다 적혀 있지 않아서 마지막 날이 정해지지 않았어요. 판매자의 주소를 알 수 있게 된 날부터 ${days}일이에요. 지금도 할 수 있어요`;
  const days = Math.max(LEGAL_DAYS, Number(c.refundDays) || 0);
  const p = payloadOf(key);
  const lines = [];
  if (p) {
    let plan = TIER_KO[p.plan] || "프로";
    if (p.sub) {
      let id = null;
      try { id = await env.LICENSES.get("subplan:" + String(p.sub)); } catch {}
      if (/yearly/.test(id || "")) plan += " 연간";
      else if (/monthly/.test(id || "")) plan += " 월간";
    }
    lines.push("플랜: " + plan);
    if (order) {
      lines.push("주문 코드: " + order.code);
      lines.push("결제한 금액: " + (order.amount ? won(order.amount) + " (부가세 포함)" : "결제 페이지에 표시된 금액" + (order.ticket ? ` (할인 티켓 ${order.ticket}% 적용)` : "") + ". 이체 내역이나 영수증을 함께 보관해 주세요"));
    }
    const issued = Date.parse(p.issued || "");
    if (Number.isFinite(issued)) {
      lines.push("키를 받은 날: " + kstDay(issued));
      lines.push(known ? `청약철회: ${kstDay(issued + days * 864e5)}까지 (키를 받은 날부터 ${days}일)` : open(days));
    } else lines.push(known ? `청약철회: 키를 받은 날부터 ${days}일 안에` : open(days));
    const end = Date.parse(p.expires || "");
    lines.push(Number.isFinite(end) ? "사용 기간: " + kstDay(end) + "까지" : "사용 기간: 기간 제한 없음");
    lines.push(p.sub
      ? "결제 방식: 카드 구독 · 해지할 때까지 같은 기간마다 자동으로 결제돼요. 해지는 구독 관리 페이지(/pay/manage)에서 언제든 할 수 있고, " +
        "해지하면 다음 결제가 멈추고 이미 결제한 기간은 끝까지 쓸 수 있어요(사용권 계약 제3조 제3항)."
      : "결제 방식: 직접 결제 · 자동으로 결제되지 않아요");
    if (!p.sub) lines.push("계좌이체 안내: " + DEPOSIT_GUIDE.ko);   // the same words as the FAQ, /help and the app
    if (p.test) lines.push("시험 결제의 키예요. 실제로 결제되지 않았고 하루 뒤 끝나요.");
  } else lines.push(known ? `청약철회: 키를 받은 날부터 ${days}일 안에` : open(days));
  lines.push("키를 등록하고 유료 기능을 쓴 뒤에도 그 기간 안이면 낸 돈을 모두 돌려드려요. 어떤 구매인지 확인하는 것 말고는 조건이 없어요(사용권 계약 제9조 제1항).");
  lines.push("산 뒤에 판매자가 게임이나 기능을 막거나 없애면, 바뀐 날부터 30일 안에 요청할 때 그 기간에 낸 돈을 모두 돌려드려요(제9조의2 제4항). 30일이 지나도 법이 정한 권리는 그대로예요.");
  lines.push("환불 시기: 청약철회나 요청을 한 날부터 3영업일 안에 돌려드려요. 늦어지면 늦은 날만큼 법이 정한 지연배상금(연 15%)을 더해 드려요(제9조의2 제1항, 전자상거래법 제18조).");
  lines.push("표시·광고와 다르거나 계약과 다르게 제공되면 받은 날부터 3개월, 그 사실을 안 날부터 30일 안에 철회할 수 있어요(제9조 제3항).");
  lines.push("환불은 앱의 고객센터 → '환불 요청'이나 판매자 서버의 도움말 페이지(/help)에서 요청해요.");
  lines.push("불만과 분쟁: 먼저 고객센터로 알려 주세요. 해결되지 않으면 1372 소비자상담센터에서 상담하거나 한국소비자원에 피해구제를 신청할 수 있고, 콘텐츠분쟁조정위원회나 전자문서 · 전자거래분쟁조정위원회에 조정을 신청할 수 있어요.");
  lines.push("미성년자가 법정대리인의 동의 없이 결제하면 미성년자 본인이나 법정대리인이 그 계약을 취소할 수 있어요(사용권 계약 제3조 제11항).");
  lines.push(`사용권 계약: ${EULA_VERSION} 판 (앱의 '설정' → '사용권 계약 보기')`);
  const seller = SELLER_ROWS.map(([f, label]) => [label, String(c.seller?.[f] || "").trim()]).filter(([, v]) => v);
  return { lines, seller };
}

/// The confirmation as an HTML fragment for /thanks (everything escaped).
export async function purchaseNote(env, key, code = "") {
  const { lines, seller } = await purchaseLines(env, key, code);
  const li = lines.map(l => "<li>" + esc(l).replace("(/help)", '(<a href="/help">/help</a>)').replace("(/pay/manage)", '(<a href="/pay/manage">/pay/manage</a>)') + "</li>").join("");
  const who = seller.length
    ? "<dl>" + seller.map(([k, v]) => `<dt>${esc(k)}</dt><dd>${esc(v)}</dd>`).join("") + "</dl>"
    : "<p>판매자가 아직 입력하지 않았어요</p>";
  return `<style>.pn{border:1px solid #333;border-radius:10px;padding:4px 18px 12px;margin-top:28px}.pn h2{font-size:18px}.pn li{margin:4px 0}
.pn dt{color:#8b8a88;font-size:14px}.pn dd{margin:0 0 6px}.pn a{color:#ff9a4d}</style>
<section class="pn"><h2>구매 확인서 (보관용)</h2><p class="m">계약 내용이에요. 이 페이지를 저장하거나 인쇄해 두세요. 앱의 키 창에서도 복사하거나 파일로 저장할 수 있어요.</p>
<ul>${li}</ul><h3>판매자</h3>${who}<p class="m"><a href="/privacy">개인정보 처리방침</a> · <a href="/help">고객센터</a></p></section>`;
}
