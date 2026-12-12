# Facts the site takes from the app's own source, never from copies here. Everything is read from the app repository
# that holds the eula.txt given to build.py (<app>/app/SystemBoost.App/Assets/eula.txt):
#   Pages/PremiumPage.cs        prices (PriceMonthly ...), yearly bundles (Bundles)
#   Services/Plans/PlanMatrix.cs the plan comparison rows (AllRows): the rows the app shows on its plan page, checked
#                               by the app's tests against the plan gates (PlanRules)
#   Services/GameNotice.cs      the game-use notice (Title, Game, Fact), shown word for word
#   Assets/game-compat.json     the game compatibility list (which listed games frame generation is blocked for)
#   RELEASE_NOTES.md            the update history
#   SystemBoost.App.csproj      the version
import json, os, re

def _read(p): return open(p, encoding="utf-8").read()

class App:
    def __init__(self, eula_path):
        self.assets = os.path.dirname(os.path.abspath(eula_path))
        self.app = os.path.dirname(self.assets)                                  # app/SystemBoost.App
        self.repo = os.path.normpath(os.path.join(self.app, "..", ".."))
        self.premium_src = os.path.join(self.app, "Pages", "PremiumPage.cs")
        self.matrix_src = os.path.join(self.app, "Services", "Plans", "PlanMatrix.cs")
        self._premium()
        self._notice()
        self.compat = json.loads(_read(os.path.join(self.assets, "game-compat.json")))
        self.notes = _read(os.path.join(self.repo, "RELEASE_NOTES.md")).replace("\r\n", "\n")
        m = re.search(r"<Version>([^<]+)</Version>", _read(os.path.join(self.app, "SystemBoost.App.csproj")))
        if not m: raise SystemExit("app_facts: <Version> not found in SystemBoost.App.csproj")
        self.version = m.group(1)

    # ------------------------------------------------------------ prices and plans (PremiumPage.cs)
    def _premium(self):
        cs = _read(self.premium_src)
        consts = dict(re.findall(r'public const string (Price\w+) = "([^"]*)";', cs))
        need = ["PriceMonthly", "PriceYearly", "PriceUltraMonthly", "PriceUltraYearly", "PriceBizMonthly", "PriceBizYearly"]
        missing = [n for n in need if n not in consts]
        if missing: raise SystemExit(f"app_facts: PremiumPage.cs has no {missing}")
        def won(s):
            m = re.fullmatch(r"₩([\d,]+) / (월|년)", s)
            if not m: raise SystemExit(f"app_facts: unexpected price format {s!r}")
            return int(m.group(1).replace(",", ""))
        self.prices = {   # tier -> (monthly, yearly) in won
            "premium": (won(consts["PriceMonthly"]), won(consts["PriceYearly"])),
            "ultra": (won(consts["PriceUltraMonthly"]), won(consts["PriceUltraYearly"])),
            "biz": (won(consts["PriceBizMonthly"]), won(consts["PriceBizYearly"])),
        }
        self.unsold_prices = {won_any(v) for k, v in consts.items() if k not in need}   # e.g. the Steam DLC price: never on the site
        bundles = re.findall(r'\[\("(\w+)", (\d+)\)\] = \(([\d_]+), ([\d_]+)\)', cs)
        if len(bundles) != 6: raise SystemExit(f"app_facts: expected 6 bundle prices in PremiumPage.cs, found {len(bundles)}")
        self.bundles = {}   # tier -> {seats: (total, each)}
        for tier, seats, total, each in bundles:
            self.bundles.setdefault(tier, {})[int(seats)] = (int(total.replace("_", "")), int(each.replace("_", "")))
        block = re.search(r"AllRows\s*=\s*(?:new PlanRow\[\]\s*)?\{(.*?)\n\s*\};", _read(self.matrix_src), re.S)
        if not block: raise SystemExit("app_facts: AllRows not found in Services/Plans/PlanMatrix.cs")
        rows = []
        for line in block.group(1).splitlines():
            line = line.strip()
            if not line.startswith("new("): continue
            # the AMD build's wording is the first branch; released builds are made without ADLX (build.yml), so the second
            line = re.sub(r'new\(AmdBuild\.DriverFeatures \? "[^"]*" : ("[^"]*")', r"new(\1", line)
            m = re.fullmatch(r'new\("([^"]*)", "([^"]*)", "([^"]*)", "([^"]*)", "([^"]*)", (true|false)(?:, "[\w.]*")?(?:, PremiumFeature\.\w+)?\),?', line)
            if not m: raise SystemExit(f"app_facts: cannot read plan row {line!r}")
            rows.append(m.groups()[:5])
        if len(rows) < 10: raise SystemExit(f"app_facts: only {len(rows)} plan rows read")
        self.plan_rows = rows   # (feature, free, pro, ultra, biz)

    def allowed_won(self):
        """Every won amount the site may show: the app's prices, its bundle totals and per-PC prices, the monthly
        equivalent of each yearly price (rounded down), and 0 (the free plan)."""
        s = {0}
        for m, y in self.prices.values(): s |= {m, y, y // 12}
        for b in self.bundles.values():
            for total, each in b.values(): s |= {total, each}
        return s   # prices the site does not sell (unsold_prices, e.g. the Steam DLC) are not in it, so they fail the check

    # ------------------------------------------------------------ the game-use notice (GameNotice.cs)
    def _notice(self):
        cs = _read(os.path.join(self.app, "Services", "GameNotice.cs"))
        def const(name):
            m = re.search(r"public const string " + name + r" =\s*((?:\"[^\"]*\"\s*\+?\s*)+);", cs)
            if not m: raise SystemExit(f"GameNotice.{name} not found")
            return "".join(re.findall(r"\"([^\"]*)\"", m.group(1)))
        self.notice = {"title": const("Title"), "game": const("Game"), "fact": const("Fact")}

    # ------------------------------------------------------------ the compatibility list (game-compat.json)
    def compat_games(self, today=None):
        """Each listed game with whether frame generation is blocked for it, following CompatPolicy (and
        tools/compat/build_site_page.mjs, which makes compat.html) for a listed game with nothing else running:
        an emergency block or the feature's own restricted / notRecommended rule blocks; a restricted or
        not-recommended game, or a protected one (anti-cheat), blocks unless the list holds an official allowance for
        frame generation that has not run out (validUntil)."""
        import datetime
        today = today or (datetime.datetime.now(datetime.timezone.utc) + datetime.timedelta(hours=9)).strftime("%Y-%m-%d")
        st = self.compat["statusCodes"]
        def status_of(v): return v if isinstance(v, str) else (v or {}).get("status")
        out = []
        for g in self.compat["games"]:
            status = g["status"]
            em = any((m.get("game") in ("*", g["id"])) and m.get("feature") in ("*", "frameGeneration") for m in self.compat.get("emergency", []))
            own = status_of((g.get("features") or {}).get("frameGeneration"))
            expired = bool(g.get("validUntil")) and g["validUntil"] < today
            s = own or status
            if em or own in ("restricted", "notRecommended"): blocked = True
            elif s == "allowed" and not expired: blocked = False
            elif status in ("restricted", "notRecommended") or s in ("restricted", "notRecommended"): blocked = True
            else: blocked = bool(g.get("protected"))
            ac = [a["name"] for a in self.compat["antiCheats"] if a["id"] in g.get("antiCheat", [])]
            out.append({"name": g["name"], "status": st.get(status, status), "blocked": blocked, "anticheat": ac,
                        "checked": g.get("checked", "")})
        return out

def won_any(s):
    m = re.search(r"₩([\d,]+)", s)
    return int(m.group(1).replace(",", "")) if m else -1
