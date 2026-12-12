// How long the record of a key stays (KV "lic:<id>": the key, its plan and dates, e-mail, note) and what goes with it.
// The licence agreement 제8조 and the privacy policy 제2조 say the same:
//   while the key works                              always; a key without an end date until it is blocked
//   after it ended (its last day, or the day it was blocked, whichever is first)
//       a key from a paid order or a card payment    5 years (with the order and payment records)
//       any other key (gift, referral, by hand, test) 1 year
// The e-mail index ("email:<address>") goes with the key it points to. The block mark ("revoked:<id>") stays while the
// text of the key could still open something: to its end date, for ever for a key without one.
//
// New and changed records carry the date themselves (KV expirationTtl), which costs nothing extra. Records from before
// are left as they are: a KV write each would use up the free plan's 1,000 a day. Instead the hourly cron looks through
// the list once a day (sweepKeys; one KV list call per 1,000 keys, the metadata has everything needed) and deletes what is over,
// at most SWEEP.deletes a day. So old records follow the same rule without being rewritten.
import { KEEP_PAID } from "./pay/util.js";

export const KEEP_FREE = 60 * 60 * 24 * 366;                   // seconds
export const SWEEP = { hour: 18, deletes: 60, marks: 10, pages: 20 };   // 18:00 UTC = 03:00 in Korea
const PAID = ["payment", "subscription", "order"];
const ms = s => { const t = Date.parse(s || ""); return Number.isFinite(t) ? t : null; };

/** When a key stopped working (ms), or null: it works, or a blocked key's day is not known. */
export function endedAt(m, now = Date.now()) {
  const exp = ms(m.expires), off = m.revoked ? ms(m.revokedAt) : null;
  const end = Math.min(exp ?? Infinity, off ?? Infinity);
  return end <= now ? end : null;
}
/** Seconds from now until the record may go; undefined: no end in sight (a key without an end date that works). */
export function keepTtl(m, now = Date.now()) {
  const exp = ms(m.expires), off = m.revoked ? ms(m.revokedAt) : null;
  if (exp === null && off === null) return undefined;
  const until = Math.min(exp ?? Infinity, off ?? Infinity) + (PAID.includes(m.src) && !m.test ? KEEP_PAID : KEEP_FREE) * 1000;
  return Math.max(60, Math.ceil((until - now) / 1000));
}
/** Put options of a record / of its block mark. */
export const keepRecord = (m, now) => { const t = keepTtl(m, now); return { metadata: m, ...(t ? { expirationTtl: t } : {}) }; };
export const keepMark = (m, now = Date.now()) => { const exp = ms(m?.expires); return exp === null ? {} : { expirationTtl: Math.max(60, Math.ceil((exp - now) / 1000) + 86400) }; };

/** Once a day (the cron passes every hour's time): deletes the records whose time is over. -> {deleted, marked} */
export async function sweepKeys(env, { keyId, audit }, now = Date.now()) {
  if (new Date(now).getUTCHours() !== SWEEP.hour) return null;
  let cursor, deleted = 0, marked = 0;
  for (let page = 0; page < SWEEP.pages && deleted < SWEEP.deletes; page++) {
    const l = await env.LICENSES.list({ prefix: "lic:", cursor, limit: 1000 });
    for (const k of l.keys) {
      const m = k.metadata, id = k.name.slice(4);
      if (!m || typeof m !== "object") continue;                   // a record that says nothing about itself is never deleted
      if (m.revoked && ms(m.expires) === null && ms(m.revokedAt) === null) {   // blocked before that day was kept, no end date: its time starts now
        if (marked >= SWEEP.marks) continue;
        const v = await env.LICENSES.get(k.name);
        if (v !== null) { marked++; await env.LICENSES.put(k.name, v, keepRecord({ ...m, revokedAt: new Date(now).toISOString().replace(/\.\d+Z$/, "Z") }, now)); }
        continue;
      }
      const end = endedAt(m, now);
      if (end === null || now < end + (PAID.includes(m.src) && !m.test ? KEEP_PAID : KEEP_FREE) * 1000) continue;
      if (deleted >= SWEEP.deletes) break;
      deleted++;
      if (m.email) { const e = "email:" + String(m.email).toLowerCase(), v = await env.LICENSES.get(e); if (v && (await keyId(v)) === id) await env.LICENSES.delete(e); }
      if (m.revoked && ms(m.expires) !== null && ms(m.expires) < now) await env.LICENSES.delete("revoked:" + id);
      await env.LICENSES.delete(k.name);
    }
    if (l.list_complete !== false) break;
    cursor = l.cursor;
  }
  if (deleted) await audit(env, "webhook", "보관 기간이 지난 키 기록 삭제", deleted + "개");
  return { deleted, marked };
}
