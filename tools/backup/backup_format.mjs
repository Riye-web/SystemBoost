// The backup file of tools/backup/export_kv.mjs: what goes into it, how it is checked, how it goes back into a KV store.
//   {format: "sb-kv-backup-1", made: <time>, counts: {<kind>: n}, sha256: <of entries>, entries: [{key, value, metadata?, expiration?}]}
// expiration: seconds since 1970, as KV keeps it, so a restored record still ends on its own day.
import { createHash } from "node:crypto";

export const FORMAT = "sb-kv-backup-1";
// What has to survive: sales records (5 years by law), keys, support, settings. [prefix, name on the screen]
export const KINDS = [
  ["ord:", "주문"], ["pay:p:", "결제"], ["pay:s:", "구독"], ["pay:bk:", "카드 등록과 구독의 연결"], ["pay:m:", "회원과 구독의 연결"], ["lic:", "키"], ["revoked:", "막은 키"],
  ["sub:", "구독의 지금 키"], ["subkeys:", "구독의 키 목록"], ["subplan:", "구독의 플랜"], ["order:", "Lemon Squeezy 주문"], ["email:", "메일과 키의 연결"],
  ["pricechoice:", "가격 변경 동의"], ["tk:", "고객센터 문의"], ["tkkey:", "환불 요청과 키의 연결"], ["ref:", "추천 코드"], ["flags:", "기능 스위치"], ["compat:", "호환성 목록"], ["config:", "설정"],
];
// Webhook addresses are passwords of a kind: they are set again in the dashboard instead.
export const LEFT_OUT = ["config:discord_hooks", "config:preorder_hook"];
// Everything else is short-lived (waiting keys, counters, marks of handled webhooks) and is not backed up.

const digest = entries => createHash("sha256").update(JSON.stringify(entries)).digest("hex");
const kindOf = key => KINDS.filter(([p]) => key.startsWith(p)).sort((a, b) => b[0].length - a[0].length)[0]?.[0] || "";
export const countBy = entries => Object.fromEntries(KINDS.map(([p]) => [p, entries.filter(e => kindOf(e.key) === p).length]).filter(([, n]) => n));

export function makeBackup(entries, made = new Date().toISOString()) {
  entries = [...entries].sort((a, b) => (a.key < b.key ? -1 : 1));
  return JSON.stringify({ format: FORMAT, made, counts: countBy(entries), sha256: digest(entries), entries });
}
/** Reads a backup file's text; throws with a plain reason when it is not whole. */
export function readBackup(text) {
  let b;
  try { b = JSON.parse(text); } catch { throw new Error("백업 파일이 끝까지 저장되지 않았거나 백업 파일이 아니에요"); }
  if (b?.format !== FORMAT || !Array.isArray(b.entries)) throw new Error("이 도구가 만든 백업 파일이 아니에요");
  if (digest(b.entries) !== b.sha256) throw new Error("백업 파일의 내용이 만들 때와 달라요(손상됐거나 바뀌었어요)");
  if (b.entries.some(e => typeof e.key !== "string" || typeof e.value !== "string")) throw new Error("백업 파일에 읽을 수 없는 기록이 있어요");
  return b;
}
/** Puts every record back into a KV store (the Worker's KV interface), except those whose time is over. A record that is
 *  there already is newer than the backup and stays. -> {restored, over, kept} */
export async function restoreInto(kv, backup, now = Date.now()) {
  const r = { restored: 0, over: 0, kept: 0 };
  for (const e of backup.entries) {
    if (e.expiration && e.expiration * 1000 < now + 60e3) { r.over++; continue; }   // KV takes no end less than a minute away
    if ((await kv.get(e.key)) !== null) { r.kept++; continue; }
    await kv.put(e.key, e.value, { ...(e.metadata ? { metadata: e.metadata } : {}), ...(e.expiration ? { expiration: e.expiration } : {}) });
    r.restored++;
  }
  return r;
}
