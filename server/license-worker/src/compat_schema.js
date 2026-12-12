// The game compatibility list's rules, shared by the Worker (an upload is checked before it is accepted) and by the
// owner's signing tool (tools/compat/sign_compat.mjs checks before it signs). The app checks the same rules again in
// app/SystemBoost.App/Services/GameCompat/Pure/CompatDb.cs; that reader is the one that counts, this one keeps a broken
// list from being signed or stored. Plain JavaScript, no imports: runs in Workers and in Node.
export const STATUSES = ["allowed", "restricted", "reviewing", "unknown", "notRecommended"];
export const FEATURES = ["frameGeneration", "upscaling", "screenCapture", "overlay", "fpsMeasurement", "temperatureMonitoring",
  "cpuMonitoring", "gpuMonitoring", "windowsOptimization", "perGameSettings", "settingsRecommendation", "overclock"];
const OLD_FEATURES = ["dxgiCapture", "fpsOverlay", "gameBoost", "monitoring"];
// what the app blocks in a protected game unless officially allowed (CompatFeatures.Risky)
export const RISKY = ["frameGeneration", "upscaling", "screenCapture", "overlay", "fpsMeasurement", "perGameSettings", "overclock"];
export const ENVELOPE_FORMAT = "sb-compat-signed-1";

const isDate = s => typeof s === "string" && /^\d{4}-\d{2}-\d{2}$/.test(s) && !isNaN(Date.parse(s + "T00:00:00Z")) &&
  new Date(s + "T00:00:00Z").toISOString().slice(0, 10) === s;
const isStrList = v => Array.isArray(v) && v.every(x => typeof x === "string" && x.trim().length > 0);
const plainExe = x => /\.exe$/i.test(x) && !/[\\/]/.test(x);
const statusOf = v => typeof v === "string" ? v : v && typeof v === "object" ? v.status : undefined;

/** Every problem of a parsed list (empty = good). */
export function validate(db) {
  const e = [];
  if (!db || typeof db !== "object" || Array.isArray(db)) return ["root is not an object"];
  if (db.format !== 1 && db.format !== 2) return [`format ${db.format} is not 1..2`];
  const v2 = db.format === 2;
  if (!Number.isInteger(db.revision) || db.revision <= 0) e.push("revision must be a whole number above 0");
  if (!isDate(db.updated)) e.push("updated is not yyyy-MM-dd");
  if (typeof db.minAppVersion !== "string" || !/^\d+\.\d+(\.\d+)*/.test(db.minAppVersion)) e.push("minAppVersion is not a version");
  const sources = (list, id) => {
    if (!Array.isArray(list)) { e.push(`${id}: sources missing or not a list`); return []; }
    for (const s of list) {
      if (!s || typeof s.url !== "string" || !/^https:\/\//.test(s.url)) e.push(`${id}: source ${s?.url} is not an https address`);
      if (!isDate(s?.checked)) e.push(`${id}: source checked date is not yyyy-MM-dd`);
      else if (isDate(db.updated) && s.checked > db.updated) e.push(`${id}: source checked after updated`);
      if (typeof s?.official !== "boolean") e.push(`${id}: source official missing`);
    }
    return list;
  };
  const acs = Array.isArray(db.antiCheats) ? db.antiCheats : (e.push("antiCheats missing or not a list"), []);
  const acIds = new Set();
  for (const a of acs) {
    const id = a?.id;
    if (typeof id !== "string" || !id) { e.push("an anti-cheat without id"); continue; }
    if (acIds.has(id)) e.push(`anti-cheat id ${id} twice`);
    acIds.add(id);
    if (typeof a.name !== "string" || !a.name.trim()) e.push(`${id}: no name`);
    if (typeof a.resident !== "boolean") e.push(`${id}: resident missing`);
    for (const k of ["processes", "services", "files"]) if (!isStrList(a[k])) e.push(`${id}: ${k} is not a list of names`);
    if ((a.files || []).some(f => /[\\/]|\.\./.test(f))) e.push(`${id}: file markers must be plain names`);
    if (!STATUSES.includes(a.status)) e.push(`${id}: status '${a.status}' is not a known status`);
    sources(a.sources, id);
    if (v2 && a.scope !== undefined) {
      if (!["perGame", "resident", "unknown"].includes(a.scope)) e.push(`${id}: scope '${a.scope}' is not perGame, resident or unknown`);
      if ((a.scope === "resident") !== a.resident) e.push(`${id}: scope and resident disagree`);
      if (a.scope === "perGame" && String(a.scopeNote || "").trim().length < 20) e.push(`${id}: a perGame scope needs a scopeNote saying what it rests on`);
      if (a.scopeSources !== undefined) sources(a.scopeSources, id);
    }
  }
  const games = Array.isArray(db.games) ? db.games : (e.push("games missing or not a list"), []);
  const gameIds = new Set(), exes = new Map(), folders = new Map();
  for (const g of games) {
    const id = g?.id;
    if (typeof id !== "string" || !id) { e.push("a game without id"); continue; }
    if (gameIds.has(id)) e.push(`game id ${id} twice`);
    gameIds.add(id);
    if (typeof g.name !== "string" || !g.name.trim()) e.push(`${id}: no name`);
    if (!isStrList(g.exe) || g.exe.length === 0) e.push(`${id}: no exe`);
    for (const x of g.exe || []) {
      if (!plainExe(x)) e.push(`${id}: exe ${x} must be a file name ending in .exe`);
      const k = String(x).toLowerCase();
      if (exes.has(k) && exes.get(k) !== id) e.push(`exe ${k} in more than one game`);
      exes.set(k, id);
    }
    for (const f of g.folders || []) {
      if (/[\\/]|\.\./.test(f)) e.push(`${id}: folder ${f} must be a plain name`);
      const k = String(f).toLowerCase();
      if (folders.has(k) && folders.get(k) !== id) e.push(`folder ${k} in more than one game`);
      folders.set(k, id);
    }
    if (!isStrList(g.antiCheat)) e.push(`${id}: antiCheat is not a list`);
    for (const ac of g.antiCheat || []) if (!acIds.has(ac)) e.push(`${id}: unknown anti-cheat ${ac}`);
    if (typeof g.protected !== "boolean") e.push(`${id}: protected missing`);
    if ((g.antiCheat || []).length > 0 && g.protected !== true) e.push(`${id}: has an anti-cheat but is not protected`);
    if (!STATUSES.includes(g.status)) e.push(`${id}: status '${g.status}' is not a known status`);
    if (!isDate(g.checked)) e.push(`${id}: checked is not yyyy-MM-dd`);
    else if (isDate(db.updated) && g.checked > db.updated) e.push(`${id}: checked after updated`);
    if (v2) {
      if (!isDate(g.validUntil)) e.push(`format 2: ${id}: validUntil missing or not yyyy-MM-dd`);
      else if (isDate(g.checked) && g.validUntil < g.checked) e.push(`${id}: validUntil before checked`);
    }
    const src = sources(g.sources, id);
    const feats = g.features ?? {};
    if (typeof feats !== "object" || Array.isArray(feats)) e.push(`${id}: features is not an object`);
    const fStatuses = [];
    for (const [k, v] of Object.entries(feats || {})) {
      if (!FEATURES.includes(k) && !OLD_FEATURES.includes(k)) e.push(`${id}: unknown feature ${k}`);
      if (!STATUSES.includes(statusOf(v))) e.push(`${id}: feature ${k} has an unknown status`);
      fStatuses.push(statusOf(v));
    }
    const strong = [g.status, ...fStatuses].some(s => s === "allowed" || s === "restricted");
    if (strong && !src.some(s => s.official === true)) e.push(`${id}: an official allowance or restriction needs an official source`);
  }
  for (const l of db.launchers || []) {
    if (!l?.id || !l?.name || !isStrList(l.exe)) e.push("a launcher without id, name or exe");
    for (const x of l?.exe || []) {
      if (!plainExe(x)) e.push(`launcher ${l?.id}: exe ${x} must be a file name ending in .exe`);
      if (exes.has(String(x).toLowerCase())) e.push(`launcher ${l?.id}: exe ${x} is also a game's`);
    }
  }
  const emIds = new Set();
  if (db.emergency !== undefined && !Array.isArray(db.emergency)) e.push("emergency is not a list");
  for (const m of db.emergency || []) {
    const id = m?.id;
    if (typeof id !== "string" || !id) { e.push("an emergency block without id"); continue; }
    if (emIds.has(id)) e.push(`emergency id ${id} twice`);
    emIds.add(id);
    if (m.game !== "*" && !gameIds.has(m.game)) e.push(`emergency ${id}: unknown game ${m.game}`);
    if (m.feature !== "*" && !FEATURES.includes(m.feature) && !OLD_FEATURES.includes(m.feature)) e.push(`emergency ${id}: unknown feature ${m.feature}`);
    if (typeof m.reason !== "string" || !m.reason.trim()) e.push(`emergency ${id}: no reason`);
    if (!isDate(m.from)) e.push(`emergency ${id}: from is not yyyy-MM-dd`);
  }
  return e;
}

/** What a reviewer needs to see about a list, and how it differs from the one in use (null: none yet). */
export function summarise(db, current, today) {
  const allowed = [];
  for (const g of db.games || []) {
    if (g.status === "allowed") allowed.push({ game: g.id, feature: "*" });
    for (const [k, v] of Object.entries(g.features || {})) if (statusOf(v) === "allowed") allowed.push({ game: g.id, feature: k });
  }
  const s = {
    revision: db.revision, updated: db.updated, minAppVersion: db.minAppVersion, format: db.format,
    games: (db.games || []).length, protectedGames: (db.games || []).filter(g => g.protected).length,
    antiCheats: (db.antiCheats || []).length, emergency: db.emergency || [], allowed,
    expired: (db.games || []).filter(g => g.validUntil && today && g.validUntil < today).map(g => g.id),
    statuses: (db.games || []).map(g => ({ id: g.id, name: g.name, status: g.status, checked: g.checked, validUntil: g.validUntil || "" })),
  };
  if (!current) return { ...s, diff: null };
  const before = new Map((current.games || []).map(g => [g.id, g]));
  const after = new Map((db.games || []).map(g => [g.id, g]));
  const key = m => `${m.id}|${m.game}|${m.feature}`;
  const emBefore = new Set((current.emergency || []).map(key)), emAfter = new Set((db.emergency || []).map(key));
  const allowedBefore = new Set();
  for (const g of current.games || []) {
    if (g.status === "allowed") allowedBefore.add(g.id + "|*");
    for (const [k, v] of Object.entries(g.features || {})) if (statusOf(v) === "allowed") allowedBefore.add(g.id + "|" + k);
  }
  return {
    ...s,
    diff: {
      added: [...after.keys()].filter(k => !before.has(k)),
      removed: [...before.keys()].filter(k => !after.has(k)),
      statusChanged: [...after.values()].filter(g => before.has(g.id) && before.get(g.id).status !== g.status)
        .map(g => ({ id: g.id, from: before.get(g.id).status, to: g.status })),
      emergencyAdded: (db.emergency || []).filter(m => !emBefore.has(key(m))),
      emergencyRemoved: (current.emergency || []).filter(m => !emAfter.has(key(m))),
      // a new official allowance opens a feature in a protected game: the page asks to look at its source twice
      allowedAdded: allowed.filter(a => !allowedBefore.has(a.game + "|" + a.feature)),
    },
  };
}
