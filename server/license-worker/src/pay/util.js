// Small helpers of the payment layer (src/pay/): bytes, HMAC, a constant-time compare, dates.
export const enc = new TextEncoder();

export function b64(bytes) {
  let s = "";
  for (const b of bytes) s += String.fromCharCode(b);
  return btoa(s);
}
export function unb64(s) {
  s = String(s).replace(/-/g, "+").replace(/_/g, "/");
  return Uint8Array.from(atob(s + "===".slice((s.length + 3) % 4)), c => c.charCodeAt(0));
}
export async function hmacSha256(keyBytes, message) {
  const k = await crypto.subtle.importKey("raw", keyBytes, { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
  return new Uint8Array(await crypto.subtle.sign("HMAC", k, typeof message === "string" ? enc.encode(message) : message));
}
/** Constant-time compare of two byte arrays: the time does not depend on where they differ (a length mismatch is false). */
export function safeEqual(a, b) {
  if (!(a instanceof Uint8Array) || !(b instanceof Uint8Array)) return false;
  const n = Math.max(a.length, b.length);
  let d = a.length ^ b.length;
  for (let i = 0; i < n; i++) d |= (a[i] ?? 0) ^ (b[i] ?? 0);
  return d === 0 && a.length > 0;
}
export async function sha256hex(s) {
  const h = new Uint8Array(await crypto.subtle.digest("SHA-256", enc.encode(s)));
  return [...h].map(x => x.toString(16).padStart(2, "0")).join("");
}
export const iso = ms => new Date(ms).toISOString().replace(/\.\d+Z$/, "Z");
export const nowIso = () => iso(Date.now());
export const addDaysIso = (at, d) => iso(Date.parse(at) + d * 864e5);
/** Calendar months: 01-31 + 1 month = 02-28/29 (the last day when the month is shorter), as card renewals count. */
export function addMonthsIso(at, months) {
  const d = new Date(Date.parse(at));
  const day = d.getUTCDate();
  d.setUTCDate(1);
  d.setUTCMonth(d.getUTCMonth() + months);
  const last = new Date(Date.UTC(d.getUTCFullYear(), d.getUTCMonth() + 1, 0)).getUTCDate();
  d.setUTCDate(Math.min(day, last));
  return iso(d.getTime());
}
export function randomId(alphabet, n) {
  const r = crypto.getRandomValues(new Uint8Array(n));
  return [...r].map(b => alphabet[b % alphabet.length]).join("");
}
// How long sales records stay in KV, from their last change (every write starts the period again):
//   KEEP_PAID    contracts, payments and refunds: 5 years (전자상거래법 시행령 제6조), with a day for each leap year in it
//   KEEP_UNPAID  an order or a payment attempt that was never paid
export const KEEP_PAID = 60 * 60 * 24 * (365 * 5 + 2), KEEP_UNPAID = 60 * 60 * 24 * 90;
/** An order whose payment was confirmed: approved, refunded, or paid with a wrong amount and sent back (paidBack). */
export const orderPaidFor = o => o.status === "approved" || o.status === "refunded" || o.paidBack === 1;
/** A subscription number of the payment layer: 19 digits starting with 9 (Lemon Squeezy's are short). */
export const isPaySub = sub => /^9\d{18}$/.test(String(sub ?? ""));
export const hex = n => [...crypto.getRandomValues(new Uint8Array(n))].map(b => b.toString(16).padStart(2, "0")).join("");
