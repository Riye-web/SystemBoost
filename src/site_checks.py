# Checks every generated page must pass before anything is written. A failure stops the build (SystemExit).
#   forbidden   wording the site must never use (safety, ban or performance promises)
#   notice      the game-use notice is the app's GameNotice text, word for word, wherever the page shows it
#   perf        a performance figure (fps, ms, "% 향상", "배 빨라" ...) only inside an element whose data-src names a
#               measurement file that exists under data/measurements/ in the site root
#   sale        pricing.html as written is in the safe state: buy buttons disabled, the sales state not known
#   buyer       what a buyer must be told: the blocked games above the prices, the seller's section, no wording that takes
#               the withdrawal right away or says something is sent to nobody
#   prices      every won amount on every page is one of the app's prices (PremiumPage.cs)
import html, os, re

def visible_text(markup):
    markup = re.sub(r"<(script|style)\b.*?</\1>", " ", markup, flags=re.S)
    return html.unescape(re.sub(r"<[^>]+>", " ", markup))

# Compared without spaces, so "100 % 안전" or "정지 되지 않" are caught too.
FORBIDDEN = ["100%안전", "완벽하게안전", "완전히안전", "절대안전", "계정정지위험없", "정지위험없", "정지위험이없", "밴위험없", "밴걱정",
             "정지되지않", "정지당하지않", "모든게임지원", "모든게임을지원", "모든게임에서작동", "모든게임에서동작", "모든게임호환",
             "무조건fps", "fps무조건", "무조건프레임", "무조건성능", "무조건빨라", "안티치트에안전", "안티치트에서안전", "안티치트안전",
             "안티치트에걸리지않", "탐지되지않", "측정결과준비중", "성능보장", "fps보장", "프레임보장"]

def check_forbidden(name, markup):
    text = re.sub(r"\s+", "", visible_text(markup)).lower()
    hits = [w for w in FORBIDDEN if w in text]
    if hits: raise SystemExit(f"{name}: forbidden wording {hits}")

def check_notice(name, markup, notice):
    """Every notice box (class="gw") holds the title, the Game text and the Fact text exactly as the app has them."""
    boxes = re.findall(r'<div class="gw"[^>]*>(.*?)</div>', markup, re.S)
    for box in boxes:
        text = visible_text(box)
        for key in ("title", "game", "fact"):
            if notice[key] not in text: raise SystemExit(f"{name}: the game notice box differs from the app's GameNotice.{key.title()}")
    return len(boxes)

# A number, at most one space, then a unit or a claim word (cells of a table are further apart: visible_text puts a
# space for every tag, so "11.0</td><td>FPS" is not one figure).
PERF = re.compile(r"\d[\d,.]*[ \u00a0]?(?:fps|FPS|ms|밀리초|프레임/초)(?![A-Za-z])"
                  r"|\d[\d,.]*[ \u00a0]?%[ \u00a0]?(?:향상|증가|개선|빨라|더 빠|감소|줄어|높아|올라)"
                  r"|\d[\d,.]*[ \u00a0]?배[ \u00a0]?(?:빨라|더 빠|향상|증가|더 부드|높아|올라)")
SOURCED = re.compile(r'<(\w+)\b[^>]*\bdata-src="([^"]+)"[^>]*>.*?</\1>', re.S)

def check_perf(name, markup, root):
    def cut(m):
        src = m.group(2)
        path = os.path.normpath(os.path.join(root, src))
        if not src.startswith("data/measurements/") or not os.path.isfile(path):
            raise SystemExit(f"{name}: data-src {src!r} is not a measurement file under data/measurements/")
        return " "
    rest = SOURCED.sub(cut, markup)
    found = PERF.findall(visible_text(rest))
    if found: raise SystemExit(f"{name}: performance figures without a measurement source: {found[:5]}")

WON = re.compile(r"₩\s?([\d,]+)|(?<![\d만억])(\d{1,3}(?:,\d{3})+)\s?원")

def check_prices(name, markup, allowed):
    bad = []
    for a, b in WON.findall(visible_text(markup)):
        v = int((a or b).replace(",", ""))
        if v not in allowed: bad.append(v)
    if bad: raise SystemExit(f"{name}: amounts not in the app's prices (PremiumPage.cs): {sorted(set(bad))}")

SALE_STATES = ["판매 준비 중", "무료 다운로드 가능", "수동 결제 가능", "카드 결제 가능", "정기구독 가능", "신규 판매 일시 중단", "점검 중"]

def check_sale(name, markup, unknown):
    """As written (no JavaScript, no answer yet) the page offers nothing: every buy button is disabled, the state box
    says it is not known, and no state is claimed in the text. The script knows every state and a way back."""
    buttons = re.findall(r"<button\b[^>]*\bdata-buy=[^>]*>", markup)
    if not buttons: raise SystemExit(f"{name}: no buy buttons")
    if any(not re.search(r"\sdisabled(?=[\s>])", b) for b in buttons): raise SystemExit(f"{name}: a buy button is not disabled in the page as written")
    box = re.search(r'<div class="state" id="sale-state" data-state="unknown"[^>]*><b>(.*?)</b>', markup)
    if not box or html.unescape(box.group(1)) != unknown: raise SystemExit(f"{name}: the sales state box must say: {unknown}")
    claimed = [w for w in SALE_STATES if w in visible_text(markup)]
    if claimed: raise SystemExit(f"{name}: a sales state written into the page: {claimed}")
    script = "".join(re.findall(r"<script\b[^>]*>(.*?)</script>", markup, re.S))
    missing = [w for w in SALE_STATES if w not in script]
    if missing or "AbortController" not in script: raise SystemExit(f"{name}: sale.js is missing or lacks {missing}")

# Compared without spaces. Each was on the site once and was not true, or was narrower than what is promised.
STALE = ["철회가제한될수", "그날부터팔아요", "일부터열려요", "일부터팔아요", "12월9일부터)", "계약이우선이고", "판매자서버로보내는정보는없어요", "보내는정보는아래가전부", "게임프로세스를열거나dll", "번갈아보여", "지연이조금늘", "고의또는중대한과실", "더부드럽게"]

def check_buyer(pages):
    for name, markup in pages.items():
        own = re.sub(r'<details class="orig">.*?</details>', " ", markup, flags=re.S)   # the agreement's own words
        if name in ("license.html", "changelog.html"): own = "".join(re.findall(r'<div class="(?:revbox|sum)">.*?</div>', own, re.S))
        text = re.sub(r"\s+", "", visible_text(own)).lower()
        hits = [w for w in STALE if w in text]
        if hits: raise SystemExit(f"{name}: wording that is not true any more {hits}")
    price = pages["pricing.html"]
    note, first = price.find('data-note="blocked"'), price.find('class="tp"')
    if note < 0 or first < 0 or note > first: raise SystemExit("pricing.html: the blocked games must stand above the prices")
    if 'href="safety.html#compat"' not in price[note:first]: raise SystemExit("pricing.html: the note has no link to the blocked games")
    for name in ("pricing.html", "support.html"):
        if 'id="seller-info"' not in pages[name]: raise SystemExit(f"{name}: no section with the seller's details")

def check_links(pages, root):
    """Every link to another page of the site, and every #anchor on it, exists. A page this build does not make
    (compat.html) has to be in the site root already."""
    for name, markup in pages.items():
        for target, anchor in re.findall(r'href="(?!https?:|mailto:)([\w.-]*\.html|\./)?(?:#([\w-]+))?"', markup):
            page = name if not target else ("index.html" if target == "./" else target)
            if page not in pages:
                if not os.path.isfile(os.path.join(root, page)): raise SystemExit(f"{name}: link to a missing page {page}")
                continue
            if anchor and f'id="{anchor}"' not in pages[page]: raise SystemExit(f"{name}: link to a missing anchor {page}#{anchor}")
