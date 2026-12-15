// The sales state on pricing.html, read from the licence server's GET /status ("state", server/license-worker README).
// The page itself is written in the safe state (nothing for sale, "not checked"), and this only ever opens a button the
// server names: products[plan].buy with a method this page knows, while the overall state allows sales. No answer in
// time, an error, an older server without "state", or a code this page does not know: back to the safe state.
// Buying happens in the app, which orders through /order: a plan opens here only when /status also names it under
// "methods" (what /order takes), the rule of the app's Services/SalesState.cs. Something only a payment company sells
// stays closed on both. 계좌이체 ("bank") opens a plan only when products[plan].methods and /status "methods".bank both
// name it; it is never a server state code of its own (the server counts it as "manual"), only the wording shown here
// when it is what the app can sell now. Nothing opens either while the seller's details (GET /seller) are missing: name, address and
// a way to reach the seller, as the app's SellerInfo.EnoughToSell.
(function () {
  const API = "__STATUS_API__", SELLER = "__SELLER_API__", WAIT_MS = 6000, AGAIN_MS = 60000;
  const METHODS = { manual: "직접 결제", card: "카드 결제", subscription: "정기구독", bank: "계좌이체" };
  const STATES = {
    preparing: ["판매 준비 중", "아직 유료 플랜을 팔지 않아요. 무료 플랜은 받아서 쓸 수 있어요."],
    free: ["무료 다운로드 가능", "지금 열린 결제 방법이 없어요. 무료 플랜은 받아서 쓸 수 있어요."],
    manual: ["수동 결제 가능", "판매자가 직접 확인하는 결제(계좌이체 등)를 받아요. 입금을 알린 때부터 24시간 안에 확인하고 키를 보내요. 자동으로 다시 결제되지 않아요."],
    card: ["카드 결제 가능", "카드로 한 번 결제하는 이용권을 살 수 있어요. 자동으로 다시 결제되지 않아요."],
    subscription: ["정기구독 가능", "카드 정기구독을 시작할 수 있어요. 해지할 때까지 기간마다 자동으로 결제돼요."],
    paused: ["신규 판매 일시 중단", "새로 사는 것을 잠시 멈췄어요. 이미 산 키와 구독, 환불, 고객센터는 그대로예요."],
    maintenance: ["점검 중", "점검하는 동안 새로 살 수 없어요. 이미 산 키와 구독은 그대로예요."],
  };
  // shown, never taken from the server: has(STATES, s.code) below decides which server codes are known
  const SHOWN = Object.assign({}, STATES, {
    bank: ["계좌이체 가능", "앱에서 로그인하고 계좌이체를 고르면 입금할 계좌, 금액, 입금자명 코드를 알려 드려요. 48시간 안에 그대로 입금하면 판매자가 확인하고 키를 보내요. 자동으로 다시 결제되지 않아요."],
  });
  const OPEN = ["manual", "card", "subscription"], has = (o, k) => Object.prototype.hasOwnProperty.call(o, k);
  const box = document.getElementById("sale-state"), title = box && box.querySelector("b"), text = box && box.querySelector("p"), note = document.getElementById("sale-note");
  if (!box) return;
  const safe = { title: title.textContent, text: text.textContent };
  let last = 0, run = 0;
  function plans(open) {   // open: {plan: [method names]}
    document.querySelectorAll("[data-buy]").forEach(b => { b.disabled = !has(open, b.dataset.buy); });
    document.querySelectorAll("[data-sale-plan]").forEach(e => { const p = e.dataset.salePlan; e.textContent = has(open, p) ? open[p].join(" · ") : box.dataset.state === "unknown" ? "확인하지 못함" : "지금은 살 수 없어요"; });
  }
  function unknown() { box.dataset.state = "unknown"; title.textContent = safe.title; text.textContent = safe.text; note.hidden = true; note.textContent = ""; plans({}); }
  const APP_ORDERS = { manual: "manual", subscription: "card", bank: "bank" };   // method here -> its name in /status "methods"
  function show(s, orders, seller) {
    const open = {};
    if (OPEN.includes(s.code) && seller) for (const p of Object.keys(s.products)) {
      const x = s.products[p];
      if (!x || x.buy !== true || !Array.isArray(x.methods)) continue;
      const m = x.methods.filter(k => has(METHODS, k) && has(APP_ORDERS, k) && orders && Array.isArray(orders[APP_ORDERS[k]]) && orders[APP_ORDERS[k]].includes(p)).map(k => METHODS[k]);
      if (m.length) open[p] = m;
    }
    const closed = OPEN.includes(s.code) && !Object.keys(open).length;   // selling, but nothing the app can sell now
    // named after what can be bought in the app now, not after the best method the server has for anyone
    const any = name => Object.values(open).some(m => m.includes(name));
    const code = closed || !OPEN.includes(s.code) ? s.code : any(METHODS.subscription) ? "subscription" : any(METHODS.bank) ? "bank" : "manual";
    box.dataset.state = closed ? "closed" : code;
    title.textContent = closed ? "지금은 살 수 없어요" : SHOWN[code][0];
    text.textContent = !closed ? SHOWN[code][1] : seller ? "앱에서 살 수 있는 결제 방법이 아직 열려 있지 않아요. 무료 플랜은 받아서 쓸 수 있어요."
      : "판매자 정보를 확인하지 못해서 결제를 열지 않았어요. 무료 플랜은 받아서 쓸 수 있어요.";
    const n = typeof s.note === "string" ? s.note.trim().slice(0, 200) : "";
    note.textContent = n ? "판매자 안내: " + n : ""; note.hidden = !n;
    plans(open);
  }
  async function check() {
    const me = ++run, stop = new AbortController(), timer = setTimeout(() => stop.abort(), WAIT_MS);
    const get = async url => { try { const r = await fetch(url, { signal: stop.signal, credentials: "omit" }); return r.ok ? await r.json() : null; } catch (e) { return null; } };
    const [status, who] = await Promise.all([get(API), get(SELLER)]), s = status && status.state;
    const said = k => who && typeof who === "object" && typeof who[k] === "string" && who[k].trim() !== "";
    const seller = said("name") && said("address") && (said("email") || said("phone"));
    clearTimeout(timer);
    if (me !== run) return;   // a later check has started
    last = Date.now();
    if (s && typeof s === "object" && typeof s.code === "string" && has(STATES, s.code) && s.products && typeof s.products === "object") show(s, status.methods, seller); else unknown();
  }
  // enabled: the steps to buy in the app (there is no checkout on this site)
  document.addEventListener("click", e => { const b = e.target.closest && e.target.closest("[data-buy]"); if (b && !b.disabled) location.hash = "buy"; });
  document.addEventListener("visibilitychange", () => { if (!document.hidden && Date.now() - last > AGAIN_MS) check(); });
  unknown();
  check();
})();
