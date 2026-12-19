// Builds the site's game compatibility page from the same list the app uses, so the site can never say more than
// the app does. Writes one self-contained HTML file (the site's colours, no scripts, no external requests).
//
//   node tools/compat/build_site_page.mjs [--in app/SystemBoost.App/Assets/game-compat.json] --out <site>/compat.html
//
// The decisions mirror app/SystemBoost.App/Services/GameCompat/Pure/CompatPolicy.cs for a listed game with nothing
// else running: an emergency block or a feature's own restricted / notRecommended rule blocks it; the features that
// touch the game (RISKY) are blocked in a protected, restricted or not-recommended game unless the list holds an
// official allowance for that feature that has not run out; the others stay on. "공식 허용 확인" appears only where
// the list has an allowance backed by an official source (the list's own rules require one).
import { readFileSync, writeFileSync } from "node:fs";
import { FEATURES, RISKY, validate } from "../../server/license-worker/src/compat_schema.js";

const args = process.argv.slice(2);
const one = n => { const i = args.indexOf(n); return i >= 0 ? args[i + 1] : undefined; };
const inFile = one("--in") || new URL("../../app/SystemBoost.App/Assets/game-compat.json", import.meta.url);
const outFile = one("--out");
if (!outFile) { console.error("usage: node tools/compat/build_site_page.mjs [--in list.json] --out compat.html"); process.exit(2); }
const db = JSON.parse(readFileSync(inFile, "utf8").replace(/^﻿/, ""));
const problems = validate(db);
if (problems.length) { console.error("The list has problems:\n - " + problems.join("\n - ")); process.exit(1); }
const today = one("--today") || new Date(Date.now() + 9 * 36e5).toISOString().slice(0, 10);

const KO = { frameGeneration: "프레임 생성", upscaling: "업스케일", screenCapture: "화면 캡처", overlay: "FPS 표시 창", fpsMeasurement: "FPS 측정",
  temperatureMonitoring: "온도 모니터링", cpuMonitoring: "CPU 모니터링", gpuMonitoring: "GPU 모니터링", windowsOptimization: "Windows 최적화",
  perGameSettings: "게임별 설정", settingsRecommendation: "게임 설정 추천", overclock: "오버클럭·언더볼트" };
const STATUS = { allowed: "공식 허용 확인", restricted: "공식 제한 확인", reviewing: "호환성 검증 중", unknown: "정책 미확인", notRecommended: "사용 비권장" };
// the same words as CompatFeatures.How / Why, shortened
const HOW = {
  frameGeneration: "게임 창을 화면 캡처로 받아 중간 프레임을 만들고, 게임 위에 클릭이 통과하는 SystemBoost 창을 띄워 보여 줘요.",
  upscaling: "게임 창을 캡처해 늘린 화면을 게임 위의 창에 보여 주고, 켜진 동안 Windows 커서를 바꾸고 게임 화면 안에 묶어 둬요.",
  screenCapture: "Windows 화면 캡처(WGC 또는 DXGI)로 게임 창의 그림을 받아요. '실제 게임 측정'이 이 방법을 써요.",
  overlay: "게임 화면 구석에 클릭이 통과하는 작은 FPS 창을 항상 위에 띄워요.",
  fpsMeasurement: "Windows 이벤트 추적(ETW)으로 게임이 화면을 그린 기록을 받아 FPS를 세요. 게임을 열지는 않지만 게임의 동작을 관찰해요.",
  temperatureMonitoring: "Windows가 알려 주는 센서 값만 읽어요.",
  cpuMonitoring: "Windows 성능 카운터에서 CPU 값만 읽어요.",
  gpuMonitoring: "그래픽 드라이버(NVML, Windows 그래픽 API)가 알려 주는 카드의 값만 읽어요.",
  windowsOptimization: "Windows 설정과 배경 프로그램만 바꾸고, 게임과 안티치트 프로그램은 건드리지 않아요. 고성능 GPU 지정은 Windows 설정 앱의 그래픽 항목과 같은 값을 적어요.",
  perGameSettings: "게임 실행 파일에 붙는 Windows 우선순위(IFEO), NVIDIA 드라이버 프로필과 프레임 제한, 게임 중 AMD 3D 설정을 바꿔요.",
  settingsRecommendation: "PC 사양으로 추천 설정을 글로 보여 줄 뿐, 게임 파일은 바꾸지 않아요.",
  overclock: "그래픽카드의 전력 제한, 클럭, 전압 값을 바꿔요. 동의하지 않은 안티치트 게임이 실행 중인 동안에는 바꾸지 않아요.",
};
const statusOf = v => typeof v === "string" ? v : v?.status;

function decide(g, f) {
  const em = (db.emergency || []).find(m => (m.game === "*" || m.game === g.id) && (m.feature === f || (m.feature === "*" && RISKY.includes(f))));
  if (em) return { on: false, why: "긴급 차단: " + em.reason };
  const own = g.features && g.features[f] !== undefined ? statusOf(g.features[f]) : undefined;
  if (own === "restricted") return { on: false, why: "게임사 공식 제한" };
  if (own === "notRecommended") return { on: false, why: "사용 비권장" };
  if (!RISKY.includes(f)) return { on: true, why: "" };
  const expired = g.validUntil && g.validUntil < today;
  const s = own ?? g.status;
  if (s === "allowed" && !expired) return { on: true, why: "공식 허용 확인", official: true };
  if (g.status === "restricted" || s === "restricted") return { on: false, why: "게임사 공식 제한" };
  if (g.status === "notRecommended" || s === "notRecommended") return { on: false, why: "사용 비권장" };
  if (g.protected) return { on: false, why: expired ? "확인 기간 지남 · 안티치트" : "안티치트 · 공식 허용 없음" };
  return { on: true, why: "알려진 안티치트 없음" };
}

const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const acName = id => (db.antiCheats.find(a => a.id === id) || {}).name || id;
const shown = ["frameGeneration", "upscaling", "screenCapture", "overlay", "fpsMeasurement", "perGameSettings", "overclock", "cpuMonitoring", "gpuMonitoring", "temperatureMonitoring", "windowsOptimization", "settingsRecommendation"];
if (shown.length !== FEATURES.length) throw new Error("feature list out of step with compat_schema.js");

const games = [...db.games].sort((a, b) => a.name.localeCompare(b.name, "ko"));
const fgOn = games.filter(g => decide(g, "frameGeneration").on);
const cell = d => d.on ? `<td class="ok" title="${esc(d.why)}">${d.official ? "공식 허용" : "가능"}</td>` : `<td class="no" title="${esc(d.why)}">막힘</td>`;
// on a phone the result columns are off the screen: the two that matter most are repeated under the game's name
const phone = g => `<div class="ph">${["frameGeneration", "upscaling"].map(f => { const d = decide(g, f); return `${esc(KO[f])}: <b class="${d.on ? "pon" : "poff"}">${d.on ? d.official ? "공식 허용" : "가능" : "막힘"}</b>`; }).join(" · ")}</div>`;
const rows = games.map(g => {
  const acs = g.antiCheat.map(acName).join(", ") || "목록에 없음";
  const src = g.sources.map(s => `<a href="${esc(s.url)}" rel="noopener nofollow">${s.official ? "공식" : "참고"} 출처</a>`).join(" · ");
  return `<tr><td><b>${esc(g.name)}</b><div class="m">${esc(acs)} · ${esc(STATUS[g.status])} · ${esc(g.checked)} 확인${g.validUntil ? ` · 다음 확인 예정 ${esc(g.validUntil)}` : ""}${src ? "<br>" + src : ""}</div>${phone(g)}</td>` +
         shown.map(f => cell(decide(g, f))).join("") + "</tr>";
}).join("\n");

const html = `<!DOCTYPE html>
<html lang="ko">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>SystemBoost 게임 호환성</title>
<meta name="description" content="SystemBoost의 기능을 게임별로 켤 수 있는지, 막아 둔 이유와 함께 보여 줘요. 호환성 목록 ${db.revision}판 기준.">
<link rel="icon" type="image/png" href="favicon.png">
<style>:root{--bg:#0b0b0c;--card:#141416;--line:#26262a;--txt:#ecebe8;--mut:#8f8e8b;--or:#ff7a1a;--ok:#4cc38a}
*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--txt);font:16px/1.65 system-ui,-apple-system,"Segoe UI","Malgun Gothic","Apple SD Gothic Neo",sans-serif}
a{color:var(--or)}.wrap{max-width:1100px;margin:0 auto;padding:0 16px 40px}
header{padding:20px 0;display:flex;align-items:center;gap:10px}header .back{margin-left:auto;color:var(--or);font-size:14px}header a{text-decoration:none;color:var(--txt)}header img{width:30px;height:30px}header b span{color:var(--or)}
h1{font-size:clamp(26px,4vw,36px);margin:10px 0 12px}h2{font-size:20px;margin:28px 0 10px}
.note{background:var(--card);border:1px solid var(--line);border-radius:14px;padding:16px 18px;margin:0 0 14px;font-size:15px}.note p{margin:6px 0;color:var(--mut)}.note b{color:var(--txt)}
.tw{overflow-x:auto;border:1px solid var(--line);border-radius:14px}
table{border-collapse:collapse;font-size:13px;min-width:980px;width:100%}th,td{padding:9px 6px;border-bottom:1px solid var(--line);text-align:center;vertical-align:top}
th{color:var(--mut);font-weight:500}th:first-child,td:first-child{text-align:left;min-width:220px}
td.ok,.pon{color:var(--ok)}td.no,.poff{color:var(--or)}.ph,.swipe{display:none}.ph{font-size:14px;margin-top:4px}.swipe{color:var(--mut);font-size:14px;margin:0 0 8px}
@media(max-width:720px){.ph,.swipe{display:block}th:first-child,td:first-child{min-width:min(78vw,300px)}.m,.ph{max-width:min(78vw,300px)}}
.m{color:var(--mut);font-size:12px;margin-top:3px}
dl{margin:0}dt{font-weight:700;margin-top:12px}dd{margin:2px 0 0;color:var(--mut);font-size:14px}
footer{color:var(--mut);font-size:13px;padding:24px 0;border-top:1px solid var(--line);margin-top:30px}</style>
</head>
<body><div class="wrap">
<header><a href="./"><img src="icon.png" alt=""></a><a href="./"><b>System<span>Boost</span></b></a><a class="back" href="safety.html#compat">안전성 · 게임 호환성 안내로</a></header>
<h1>게임 호환성</h1>
<div class="note">
<p><b>이 표는 SystemBoost가 각 게임에서 기능을 막는지 켜 두는지를 보여 줘요.</b> 앱의 보호 모드가 쓰는 목록(${db.revision}판, ${esc(db.updated)} 기준)에서 그대로 만들었어요.</p>
<p>'가능'은 SystemBoost가 막지 않는다는 뜻이에요. 게임사가 허용한다는 뜻도, 계정 조치가 없다는 뜻도 아니에요. 게임사가 공식적으로 허용한다고 확인한 경우에만 '공식 허용'으로 적어요. 지금 목록에는 공식 허용이 ${games.some(g => shown.some(f => decide(g, f).official)) ? "있어요" : "하나도 없어요"}.</p>
<p>목록의 게임 ${games.length}개 중 프레임 생성을 쓸 수 있는 게임은 ${fgOn.length}개예요. 안티치트가 있는 게임에서는 게임사가 공식적으로 허용하지 않는 한 프레임 생성, 업스케일, 화면 캡처, FPS 표시 창, FPS 측정, 게임별 설정을 막고, 오버클럭은 그 게임이 실행 중인 동안 막아요.</p>
<p><b>'막힘'은 유료 플랜을 사도 풀리지 않아요.</b> 다만 앱의 프레임 생성 화면에서 그 게임에 직접 동의하면 사용자의 책임으로 켤 수 있어요. 게임사 공식 제한 게임은 약관 위반과 계정 조치 가능성을 알리는 별도 동의가 필요하고, 긴급 차단은 동의로도 풀리지 않아요. '다음 확인 예정'은 판매자가 정책을 다시 확인할 날이에요. 그날 막힘이 풀린다는 뜻이 아니에요.</p>
<p>목록에 없는 게임은 실행할 때 안티치트를 찾아 판단해요. 알려진 안티치트가 없으면 프레임 생성을 쓸 수 있지만(처음에 한 번 안내), 안티치트가 없다는 보장은 아니에요. 게임 약관은 직접 확인해 주세요.</p>
<p>구매하지 않아도 앱의 '호환성 검사'에서 내 PC에 설치된 게임으로 같은 결과를 볼 수 있어요. 목록에 없는 게임은 켠 뒤 앱의 '프레임 생성' 화면에서 게임 창을 고르면 확인해 줘요.</p>
</div>
<h2>게임별 결과</h2>
<p class="swipe">표를 옆으로 밀면 다른 기능의 결과도 보여요.</p>
<div class="tw"><table>
<thead><tr><th>게임 · 안티치트 · 상태</th>${shown.map(f => `<th>${esc(KO[f])}</th>`).join("")}</tr></thead>
<tbody>
${rows}
</tbody></table></div>
<h2>기능별 기준</h2>
<div class="note"><dl>
${shown.map(f => `<dt>${esc(KO[f])} · ${RISKY.includes(f) ? "안티치트 게임에서 기본 차단" : "켜 둠"}</dt><dd>${esc(HOW[f])}</dd>`).join("\n")}
</dl></div>
<footer>호환성 목록 ${db.revision}판 · ${esc(db.updated)} 기준 · 게임사 약관과 정책은 바뀔 수 있어요. 이 페이지는 법률 자문이 아니에요.</footer>
</div></body></html>
`;
writeFileSync(outFile, html);
console.log(`${outFile}: ${games.length} games, frame generation possible in ${fgOn.length}`);
