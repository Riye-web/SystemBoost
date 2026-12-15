// The sales state the site and the app read live from GET /status (field "state"), instead of fixed wording.
//
// The seller sets only an override in the dashboard (POST /admin/api/sales-state, KV config:sales_state):
//   auto         the state follows what is really open (default)
//   preparing    판매 준비 중 — nothing sold
//   paused       신규 판매 일시 중단 — nothing new sold (orders already made, renewals, refunds go on)
//   maintenance  점검 중 — nothing new sold
// and may pause single plans (plans: {"ultra_monthly": "paused"}). Everything else is computed, so it fails closed:
// "card" or "subscription" appear only for plans a configured payment company (or the old Lemon Squeezy setup) can
// really take now, "manual" only for plans with a payment link. Nothing here can open a method that is not set up.
//
// Codes: preparing | free | manual | card | subscription | paused | maintenance
//   free = 무료 다운로드 가능: the free plan can be downloaded and nothing is on sale right now.
// Per plan the code is the best method open for it (subscription > card > manual), "paused" when paused, else
// "preparing". The overall code is the override, else the best code of any plan, else "free".
export const SALES_LABELS = Object.freeze({
  preparing: "판매 준비 중", free: "무료 다운로드 가능", manual: "수동 결제 가능", card: "카드 결제 가능",
  subscription: "정기구독 가능", paused: "신규 판매 일시 중단", maintenance: "점검 중",
});
export const OVERRIDES = ["auto", "preparing", "paused", "maintenance"];
const RANK = { subscription: 3, card: 2, manual: 1, bank: 0 };
// bank transfer has no code of its own: apps up to 0.9.2 know only the codes above, so it shows as "manual"
const codeOf = m => m === "bank" ? "manual" : m;

export async function salesOverride(env) {
  let o = {};
  try { o = JSON.parse((await env.LICENSES.get("config:sales_state")) || "{}") || {}; } catch { o = {}; }
  const state = OVERRIDES.includes(o.state) ? o.state : "auto";
  const plans = {};
  if (o.plans && typeof o.plans === "object") for (const [p, v] of Object.entries(o.plans)) if (v === "paused" && /^[a-z0-9_]{1,40}$/.test(p)) plans[p] = "paused";
  return { state, plans, note: typeof o.note === "string" ? o.note.slice(0, 200) : "", updated: typeof o.updated === "string" ? o.updated : "" };
}
/** Whether new sales of `plan` (or of anything, without a plan) are stopped by the seller's override. */
export const overrideBlocks = (ov, plan) => ov.state !== "auto" || (!!plan && ov.plans[plan] === "paused");

/**
 * The state as /status shows it. open: what is really open, per method:
 *   manual: [plans with a payment link], bank: [plans open for bank transfer (src/bank.js)], ls: [plans with a Lemon Squeezy card subscription],
 *   pay: {once: [plans], sub: [plans]} of the payment layer (configured companies only).
 * names: plan -> Korean name; prices: plan -> {once, sub} (KRW, the server's table) for the payment layer's plans.
 */
export function salesState(ov, open, names, prices = {}) {
  const products = {};
  for (const plan of Object.keys(names)) {
    const methods = [];
    if (open.manual.includes(plan)) methods.push("manual");
    if ((open.bank || []).includes(plan)) methods.push("bank");   // the seller's own account (src/bank.js); counts as manual below
    if (open.pay.once.includes(plan)) methods.push("card");
    if (open.pay.sub.includes(plan) || open.ls.includes(plan)) methods.push("subscription");
    const blocked = overrideBlocks(ov, plan);
    const best = codeOf(methods.sort((a, b) => RANK[b] - RANK[a])[0]);
    const code = ov.state !== "auto" ? ov.state : ov.plans[plan] === "paused" ? "paused" : best || "preparing";
    products[plan] = { name: names[plan], code, label: SALES_LABELS[code], methods: blocked ? [] : methods, buy: !blocked && methods.length > 0,
                       ...(prices[plan] ? { price: prices[plan] } : {}) };
  }
  let code = ov.state;
  if (code === "auto") {
    const best = codeOf(Object.values(products).flatMap(p => p.methods).sort((a, b) => RANK[b] - RANK[a])[0]);
    code = best || "free";
  }
  return { code, label: SALES_LABELS[code], free: true, products, labels: SALES_LABELS, ...(ov.note ? { note: ov.note } : {}), ...(ov.updated ? { updated: ov.updated } : {}) };
}
