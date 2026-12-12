// The server's price table (KRW, VAT included) for payments made through the payment layer (src/pay/).
// Amounts come from here only: a checkout names a plan, never an amount, and a payment whose amount differs from the
// order's is not honoured. These are the prices on sale (프로 ₩2,900/월·₩19,900/년, 울트라 ₩8,900/월·₩59,900/년,
// 산업 ₩12,900/월·₩89,900/년). Bundles and discount tickets stay with the manual (bank transfer) payment links.
import { addMonthsIso } from "./util.js";

export const PRICE_WON = Object.freeze({
  monthly: 2900, yearly: 19900,
  ultra_monthly: 8900, ultra_yearly: 59900,
  biz_monthly: 12900, biz_yearly: 89900,
});
export const PLAN_NAME = Object.freeze({
  monthly: "프로 월간", yearly: "프로 연간", ultra_monthly: "울트라 월간", ultra_yearly: "울트라 연간",
  biz_monthly: "산업 월간", biz_yearly: "산업 연간",
});
export const isPayPlan = p => typeof p === "string" && Object.hasOwn(PRICE_WON, p);
export const yearly = p => /yearly$/.test(p);
export const tierOf = p => /^ultra_/.test(p) ? "ultra" : /^biz_/.test(p) ? "biz" : "premium";
/** "once": a one-time payment for a yearly key (no renewal); "sub": a subscription (monthly or yearly). */
export const KINDS = ["once", "sub"];
/** The amount of a plan bought as `kind`; null when that is not sold (a monthly plan as a one-time payment). */
export function priceOf(plan, kind) {
  if (!isPayPlan(plan) || !KINDS.includes(kind)) return null;
  if (kind === "once" && !yearly(plan)) return null;
  return PRICE_WON[plan];
}
/** The end of a paid period that starts at `from`. */
export const periodEnd = (plan, from) => addMonthsIso(from, yearly(plan) ? 12 : 1);
export const orderName = (plan, kind) => "SystemBoost " + PLAN_NAME[plan] + (kind === "sub" ? " 구독" : "");
