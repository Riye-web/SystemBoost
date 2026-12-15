// When accounts v2 start: ACCOUNTS_V2_FROM in wrangler.toml [vars], an instant with its offset, "2027-01-01T00:00:00+09:00".
// The privacy policy in force promises 30 days' notice before new items are processed, and the licence agreement's
// Article 8 (accounts v2) is in force from 2027-01-01. So until that instant the Worker does for accounts what the server
// of 2026-11-13 (commit 776dd71) did (src/accounts.js legacy(), src/account_web.js legacyWeb(); POST /keys/resend in
// index.js). Which privacy policy /privacy shows is PRIVACY_FROM's business (below, src/support.js privacyPage()).
// Missing, empty or not exactly such an instant: not yet (it fails closed). Tests set ACCOUNTS_V2_FROM.
const FROM_RE = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})(?:Z|([+-])(\d{2}):(\d{2}))$/;

/** The start in ms since 1970, or NaN when ACCOUNTS_V2_FROM is not a valid instant (then accounts v2 never start). */
export function accountsV2From(env) {
  return instant(env?.ACCOUNTS_V2_FROM);
}

// An instant as wrangler.toml writes it, in ms since 1970; NaN when it is not exactly one (missing, empty, a day that
// does not exist, no offset).
function instant(v) {
  const m = typeof v === "string" ? FROM_RE.exec(v) : null;
  if (!m) return NaN;
  const [y, mo, d, h, mi, s] = m.slice(1, 7).map(Number);
  const oh = Number(m[8] || 0), om = Number(m[9] || 0);
  if (h > 23 || mi > 59 || s > 59 || oh > 23 || om > 59) return NaN;
  const local = Date.UTC(y, mo - 1, d, h, mi, s);
  const t = new Date(local);   // a day that does not exist (2027-02-30) or a two-digit year comes back different
  if (t.getUTCFullYear() !== y || t.getUTCMonth() !== mo - 1 || t.getUTCDate() !== d) return NaN;
  return local - (m[7] === "-" ? -1 : 1) * (oh * 60 + om) * 60000;
}
const kstDay = t => Number.isFinite(t) ? new Date(t + 9 * 3600e3).toISOString().slice(0, 10) : "";

export const accountsV2Open = (env, now = Date.now()) => now >= accountsV2From(env);

/** The start's day in Korea (UTC+9) as "YYYY-MM-DD", or "" when ACCOUNTS_V2_FROM is not a valid instant. */
export function accountsV2Day(env) {
  return kstDay(accountsV2From(env));
}

// When the new privacy policy (privacy/privacy.ko.md) is in force: PRIVACY_FROM in wrangler.toml [vars], an instant like
// ACCOUNTS_V2_FROM. It may be before accounts v2 start: until then /privacy shows the new policy with a box that says
// which member features start only with accounts v2 and what the server does for members before (support.js
// privacyPage()). It is never after them: a later PRIVACY_FROM counts as ACCOUNTS_V2_FROM, since accounts v2 must not
// run under the policy of 2026-11-13. Missing, empty or not a valid instant: ACCOUNTS_V2_FROM, as before PRIVACY_FROM
// existed (it fails closed). Tests set PRIVACY_FROM.
/** The policy's start in ms since 1970, or NaN when neither PRIVACY_FROM nor ACCOUNTS_V2_FROM is a valid instant. */
export function privacyFrom(env) {
  const p = instant(env?.PRIVACY_FROM), a = accountsV2From(env);
  return Number.isFinite(p) && !(p > a) ? p : a;
}

export const privacyOpen = (env, now = Date.now()) => now >= privacyFrom(env);

/** The policy's first day in Korea as "YYYY-MM-DD", or "" when there is no valid start. */
export function privacyDay(env) {
  return kstDay(privacyFrom(env));
}
