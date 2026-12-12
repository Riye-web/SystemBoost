# Builds index.html and license.html in the site root, the folder above this one. The site is Korean only
# (SystemBoost is sold only in the Republic of Korea). The agreement text comes from the app's own eula.txt, never
# from a copy here; a second argument (eula.en.txt, passed by older build commands) is accepted and ignored:
#   python -X utf8 -I src/build.py <app>/Assets/eula.txt [<app>/Assets/eula.en.txt]
# e.g. python -X utf8 -I src/build.py C:/dev/SystemBoost-preview/app/SystemBoost.App/Assets/eula.txt
# It also copies <app repository>/THIRD_PARTY_NOTICES.txt (three folders above eula.txt) to third_party_notices.txt.
#
# Pages (all Korean): index.html (제품 소개, 다운로드, 약관 변경 안내), features.html, performance.html, tech.html,
# safety.html (안전성, 게임 호환성), compat.html (게임별 · 기능별 판단, made by the app's tools/compat/build_site_page.mjs),
# pricing.html (가격, 환불 정책), changelog.html, support.html (고객지원, FAQ, 서비스 상태),
# license.html. Prices, plan rows, the game notice, the compatibility list and the update history are read from the
# app's source (app_facts.py). Before writing anything every page passes site_checks.py: forbidden wording, the game
# notice word for word, no performance figure without a measurement file, every won amount one of the app's prices,
# every internal link and anchor present.
import html, json, os, re, sys
HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
sys.path.insert(0, HERE)
from i18n import S
from i18n_plans import apply as apply_plans
apply_plans(S)
from i18n_pre import PRE, PLAN_IDS
from app_facts import App
import pages as P
import site_checks as C
K = S["ko"]

def read(path): return open(path, encoding="utf-8").read()

DC = P.DC
# The GitHub repository whose releases the download buttons, the "official downloads" line and the release-notes
# link point at. It becomes "Riye-web/SystemBoost-releases" when the release-only repository goes live:
# change this one line (pages.py RELEASES_REPO) and rebuild.
RELEASES_REPO = P.RELEASES_REPO
REL = P.REL
# Seller identity in the footer of every page (상호, 대표자, 주소, ...). The page reads it from the licence server when
# it loads, so no value is written here; fields the server leaves out are not shown, and a failed request shows nothing.
# pricing.html and support.html also have a 판매자 정보 section (pages.py seller_section), filled in the same way.
SELLER_API = "https://systemboost-license.euning97.workers.dev/seller"

def f(s): return (s.replace("{dc}", DC).replace("{rel_latest}", f"{REL}/latest")
                   .replace("{rel}", f'<a href="{REL}">github.com/{RELEASES_REPO}/releases</a>'))
def lis(items): return "".join(f"<li>{f(x)}</li>" for x in items)

# Front-page notice of the agreement revision effective 2027-01-01: the license.html anchor of each line of S[..]["ai"],
# in the order of the agreement's "개정 시행일: 2027년 1월 1일 (...)" header line: Art. 1, 3(2), 3(3), 3(10), 3(11),
# 6-2 (#oc), 8, 9(2)(5), 10(3), 12-2.
AGR_ANCHORS = ["a1", "a3", "a3", "a3", "a3", "oc", "a8", "a9", "a10", "a12-2"]

CSS = read(os.path.join(HERE, "style.css"))
# Rules only the front page uses (the agreement change notice) come from style.index.css and go right after the news
# box rules, so license.html keeps the shared stylesheet as it is.
_NEWS_CSS_END = ".nf{color:var(--mut);font-size:13px;margin:14px 0 0}\n"
if CSS.count(_NEWS_CSS_END) != 1: raise SystemExit("style.css: the .nf rule (end of the news box rules) must appear once")
CSS_INDEX = CSS.replace(_NEWS_CSS_END, _NEWS_CSS_END + read(os.path.join(HERE, "style.index.css")))

# The agreement change notice on the front page (Article 13: posted on the sales page before a change takes effect):
# the 2027-01-01 revision, one line per changed article (ai) linking to its anchor in license.html, and the revision
# after 0.8.22 from terms.json (its summary lines and computed dates).
def agreement_html():
    s = K
    if len(s["ai"]) != len(AGR_ANCHORS): raise SystemExit(f"the agreement notice needs {len(AGR_ANCHORS)} lines")
    agr = "".join(f'<li><a href="license.html#{a}">{lab}</a>{f(txt)}</li>' for a, (lab, txt) in zip(AGR_ANCHORS, s["ai"]))
    rn = "".join(f"<li>{html.escape(x)}</li>" for x in TERMS["summary"])
    return f'''<section id="agreement" class="sec agr">
  <div class="nh"><span class="badge">{s["ab"]}</span><h2>{s["ah"]}</h2></div>
  <p>{f(s["ap1"])}</p>
  <ul>{agr}</ul>
  <div class="nh"><span class="badge">2027년 1월 8일 시행</span><h2>게임과 함께 쓰는 책임</h2></div>
  <p><a href="license.html#a5">제5조 제4항 · 제5항</a>이 새로 생겨요: 게임과 함께 쓰는 책임과 게임사 · 안티치트의 계정 조치에 관한 조항이에요. 아래 ‘다음 개정’에서 구매자에게 유리하게 고치고, 그날까지도 판매자는 고친 문구보다 불리하게 적용하지 않아요.</p>
  <div class="nh"><span class="badge">{ko_date(RN)} 시행</span><h2>다음 개정</h2></div>
  <p>사용권 계약의 아래 조항이 <b>{ko_date(RN)}</b>부터 바뀌어요({ko_date(TERMS["noticeDate"])}에 알림). 그 전에는 바뀌기 전 계약이 적용되고, 동의하지 않아도 그날 전까지는 그대로 쓸 수 있어요.</p>
  <ul>{rn}</ul>
  <p>{f(s["ap2"])}</p>
</section>'''

# ---------------------------------------------------------------- trademarks
# The footer line ft4 names exactly the brands in TM_NAMES. The build stops if the visible text of the pages
# mentions a brand the line leaves out, or the line names a brand the page no longer mentions; then fix TM_NAMES and
# ft4 together. Full Korean wording with every brand we have used:
#   NVIDIA, GeForce, DLSS는 NVIDIA Corporation의, AMD, Radeon은 Advanced Micro Devices, Inc.의,
#   Intel은 Intel Corporation의, Windows는 Microsoft Corporation의 상표예요. SystemBoost는 이 회사들과 제휴하거나 승인받지 않았어요.
TM_NAMES = ["NVIDIA", "AMD", "Radeon", "Intel", "Windows"]
TM_WORDS = {"NVIDIA": ["NVIDIA"], "GeForce": ["GeForce"], "DLSS": ["DLSS"], "AMD": ["AMD"], "Radeon": ["Radeon", "라데온"],
            "Intel": ["Intel", "인텔"], "Windows": ["Windows", "윈도우"]}

def visible_text(markup):
    markup = re.sub(r"<(script|style)\b.*?</\1>", " ", markup, flags=re.S)
    return html.unescape(re.sub(r"<[^>]+>", " ", markup))

def check_trademarks(body):
    """body: every page but license.html (which has its own trademark line), joined."""
    text = visible_text(body.replace(K["ft4"], ""))
    used = [b for b, words in TM_WORDS.items() if any(w in text for w in words)]
    named = [b for b in TM_WORDS if b in TM_NAMES]
    if used != named:
        raise SystemExit(f"trademark line names {named} but the page mentions {used}: update TM_NAMES and ft4")
    missing = [b for b in TM_NAMES if b not in K["ft4"]]
    if missing: raise SystemExit(f"trademark line is missing {missing}")

# ---------------------------------------------------------------- EULA
def parse_eula(path):
    lines = read(path).splitlines()
    head, secs, cur, i = [], [], None, 0
    while not lines[i].startswith("## "):
        if lines[i].strip(): head.append(lines[i])
        i += 1
    for ln in lines[i:]:
        if ln.startswith("## "): cur = {"t": ln[3:].strip(), "l": []}; secs.append(cur)
        elif cur and ln.strip(): cur["l"].append(ln)
    return head, secs

# Which revision changed what, as listed in the agreement's own header lines (개정 시행일 ...). Only these marks are
# added; the agreement text itself is rendered line by line from eula.txt as it is.
R8, R9, R27, R108 = "2026-12-08", "2026-12-09", "2027-01-01", "2027-01-08"
# The revision after 0.8.22: its dates are computed at release (app Assets/terms.json, written by the app repository's
# server/license-worker/terms_meta.mjs stamp), so they are read from terms.json next to eula.txt, never typed here.
RN = None   # set from terms.json in main(); its effective date "YYYY-MM-DD"
# (article number, paragraph) -> revisions. The article number is "2" for 제2조 and "6-2" for 제6조의2, so an inserted article never moves the others' marks or anchors.
REVS = {("2", "1"): (R9,),                                                    # Art. 2(1)
        ("3", "2"): (R9, R27), ("3", "3"): (R8, R27), ("3", "5"): (R9,), ("3", "8"): (R9,), ("3", "9"): (R9,),
        ("3", "10"): (R27,), ("3", "11"): (R27,),                             # Art. 3
        ("6", "1"): (R9,),                                                    # Art. 6(1)
        ("9", "2"): (R27,), ("9", "5"): (R27,),                               # Art. 9(2), 9(5)
        ("10", "3"): (R27,),                                                  # Art. 10(3)
        ("11", "2"): (R9,),                                                   # Art. 11(2)
        ("5", "4"): (R108,), ("5", "5"): (R108,)}                                     # Art. 5(4), 5(5)
# whole articles: Art. 1 (sales page, Windows program), Art. 6-2 (overclocking, new), Art. 8 (personal information),
# Art. 12-2 (AMD components, new)
REV_ARTICLES = {"1": (R27,), "6-2": (R27,), "8": (R27,), "12-2": (R27,)}

# terms.json (app Assets): the current version's dates and summary. The revision after 0.8.22 changes Art. 3(3), 5(4), 8(1),
# 9-2 (new), 10, 11(2) and 13; its marks are added here with its computed effective date.
def load_terms(eula_path):
    global RN
    meta = json.loads(read(os.path.join(os.path.dirname(os.path.abspath(eula_path)), "terms.json")))
    cur = [v for v in meta["versions"] if v["version"] == meta["current"]][0]
    if not cur.get("summary"): raise SystemExit("terms.json: the current version has no summary")
    RN = cur["effectiveDate"]
    for k in (("3", "3"), ("5", "4"), ("8", "1"), ("11", "2")): REVS[k] = REVS.get(k, ()) + (RN,)
    for a in ("6-2", "9", "9-2", "10", "13"): REV_ARTICLES[a] = REV_ARTICLES.get(a, ()) + (RN,)
    return cur

def ko_date(ymd):
    y, m, d = (int(x) for x in ymd.split("-"))
    return f"{y}년 {m}월 {d}일"

# The game notice under the download button is the app's GameNotice.Game, word for word (app Services/GameNotice.cs).
def check_game_notice(eula_path):
    cs = read(os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(eula_path)), "..", "Services", "GameNotice.cs")))
    m = re.search(r"public const string Game =\s*((?:\"[^\"]*\"\s*\+?\s*)+);", cs)
    if not m: raise SystemExit("GameNotice.Game not found")
    text = "".join(re.findall(r"\"([^\"]*)\"", m.group(1)))
    if text != K["gw_game"]: raise SystemExit("i18n.py gw_game differs from the app's GameNotice.Game")

def art_no(title):
    # "제6조의2 (...)" -> "6-2"; "제7조 (...)" -> "7"
    m = re.match(r"제(\d+)조(?:의(\d+))?\s", title + " ")
    if not m: raise SystemExit(f"not an article heading: {title}")
    return m.group(1) + ("-" + m.group(2) if m.group(2) else "")

# Article 6-2 is linked from the plan table and the app as #oc; every other article is #a<number>.
def art_id(no):
    return "oc" if no == "6-2" else "a" + no

def eula_html(secs, rev_label):
    out, toc, seen = [], [], set()
    nos = [art_no(s["t"]) for s in secs]
    if len(set(nos)) != len(nos): raise SystemExit(f"article numbers repeat: {nos}")
    if set(REV_ARTICLES) - set(nos): raise SystemExit(f"revision marks point at missing articles: {sorted(set(REV_ARTICLES) - set(nos))}")
    for no, s in zip(nos, secs):
        toc.append(f'<li><a href="#{art_id(no)}">{html.escape(s["t"])}</a></li>')
        body = []
        for ln in s["l"]:
            imp = ln.startswith("! "); t = html.escape((ln[2:] if imp else ln).strip())
            m = re.match(r"(\d+)\.\s+(.*)", t)
            changed = REVS.get((no, m.group(1))) if m else None
            if changed: seen.add((no, m.group(1)))
            if m: t = f'<span class="no">{m.group(1)}.</span> {m.group(2)}'
            if changed: t += "".join(f' <span class="rev">{rev_label[r]}</span>' for r in changed)
            cls = "chg" if changed else ("imp" if imp else ("cont" if not m and body else ""))
            body.append(f'<p class="{cls}">{t}</p>' if cls else f"<p>{t}</p>")
        marks = "".join(f' <span class="rev">{rev_label[r]}</span>' for r in REV_ARTICLES.get(no, ()))
        out.append(f'<h2 id="{art_id(no)}">{html.escape(s["t"])}{marks}</h2>\n' + "\n".join(body))
    if seen != set(REVS): raise SystemExit(f"revision marks point at missing paragraphs: {sorted(set(REVS) - seen)}")
    return toc, "\n".join(out)

LT = dict(h1="사용권 계약 · 개인정보", sub='앱을 처음 실행할 때 보여 주는 사용권 계약과 같은 내용이에요. 앱의 설정 → "사용권 계약 보기"에서도 볼 수 있어요.',
   revh="계약 개정 안내", revp='계약이 네 번 바뀌어요. 바뀐 조항에는 개정 날짜가 붙어 있어요.<br>• <b>2026년 12월 8일</b>: 카드 구독 결제를 위해 <a href="#a3">제3조 제3항</a>이 바뀌어요. 그 전까지 산 키와 계좌이체 등 직접 결제로 산 키는 자동으로 결제되지 않아요.<br>• <b>2026년 12월 9일</b>: 산업 플랜, 5대 · 10대 묶음 키, 플랜 이름에 맞춰 <a href="#a2">제2조 제1항</a>, <a href="#a3">제3조 제2항 · 제5항 · 제8항 · 제9항</a>, <a href="#a6">제6조 제1항</a>, <a href="#a11">제11조 제2항</a>이 바뀌어요. 프리미엄 플랜은 이름만 프로로 바뀌고 기능과 가격은 그대로예요.<br>• <b>2027년 1월 1일</b>: <a href="#a1">제1조</a>의 판매 페이지와 Windows용 프로그램, <a href="#a3">제3조 제2항 · 제3항의 해지와 환급 · 제10항 · 제11항</a>, <a href="#a8">제8조</a> 개인정보, <a href="#a9">제9조 제2항 · 제5항</a>, <a href="#a10">제10조 제3항</a>이 바뀌고, <a href="#oc">제6조의2</a>(오버클럭 및 하드웨어 조정)와 <a href="#a12-2">제12조의2</a>(AMD 구성 요소)가 새로 생겨요. 처음에는 꺼져 있는 사용 통계(제8조 제3항)도 여기에 들어 있어요.<br>• <b>2027년 1월 8일</b>: <a href="#a5">제5조 제4항 · 제5항</a>이 새로 생겨요. 게임과 함께 쓰는 책임은 사용자에게 있고, 게임사나 안티치트의 계정 정지 · 이용 제한 같은 조치는 판매자가 책임지지 않아요(판매자의 고의나 중대한 과실은 예외).<br>앱을 업데이트하면 바뀐 계약에 한 번 다시 동의해요.',
   rev="2026년 12월 8일 개정", rev9="2026년 12월 9일 개정", rev27="2027년 1월 1일 개정", rev108="2027년 1월 8일 개정", toc="목차", imp="표시가 있는 조항(주황 테두리)은 꼭 읽어 주세요.",
   priv="개인정보 처리 안내", oss="오픈소스 라이선스", contact="판매자 정보와 문의",
   privsum="사용권 계약 제8조를 표로 정리하고, 앱과 이 사이트가 서버에 연결하는 때를 더했어요. 마지막 줄의 사전예약은 앱이 아니라 이 사이트에서 받고, 사용권 계약이 아니라 개인정보 처리방침(/privacy)을 따라요.",
   cols=["언제", "어디로", "보내는 것", "보관"],
   rows=[["앱을 켤 때와 하루에 한 번쯤 (무료 사용자도)", "판매자 서버(Cloudflare)", "게임 호환성 목록과 기능 스위치(문제가 생긴 기능을 끄는 파일)를 받아요. 따로 보내는 내용은 없지만, 연결할 때 IP 주소와 앱 버전이 서버에 보여요.", "판매자는 이 접속을 기록하지 않아요"],
         ["★ 플랜 화면이나 플랜 비교 창을 열 때, 이 사이트를 열 때", "판매자 서버(Cloudflare)", "판매 상태와 판매자 정보를 받아요. 연결할 때 IP 주소와 앱 버전(사이트는 브라우저 정보)이 서버에 보여요.", "판매자는 이 접속을 기록하지 않아요"],
         ["키 확인 (앱을 켤 때)", "판매자 라이선스 서버", "키의 식별 번호 (키 원문 아님)", "키 관리 동안"],
         ["사용 통계 (선택, 처음에는 꺼져 있음. 켠 동안에만 보내고, 설정에서 바꿀 수 있음)", "판매자 서버", "무작위 설치 번호, 앱 버전, 운영체제, 플랜, 프레임 생성 배수, 원클릭 게임 부스트 사용 여부. 서버가 접속 국가를 기록해요. 키·메일·게임 이름·하드웨어 정보는 보내지 않고, IP 주소는 저장하지 않아요.", "마지막 연결 뒤 90일"],
         ["결제 주문", "판매자 라이선스 서버", "플랜, 주문 코드, 사용자가 직접 적은 입금자명과 메모", "결제가 확인된 주문과 환불한 주문은 마지막으로 바뀐 날부터 5년(법정 보관 기간), 결제가 확인되지 않은 주문은 90일. 키 기록은 판매자가 지울 때까지"],
         ["카드 구독 결제 (지금은 열려 있지 않아요)", "Lemon Squeezy 결제창 → 판매자 서버", "카드 정보는 Lemon Squeezy 결제창에만 입력하고, 판매자는 받지도 저장하지도 않아요. 판매자 서버는 결제 메일, 주문·구독 번호, 결제·해지 상태를 받아 키 발급과 연장에 써요.", "결제한 주문과 환불한 주문은 마지막으로 바뀐 날부터 5년(법정 보관 기간), 결제하지 않은 주문은 90일. 키 기록은 판매자가 지울 때까지"],
         ["추천 코드 입력", "판매자 서버", "코드, 무작위 기기 번호", "90일"],
         ["회원 가입 (선택, 만 14세 이상, 아이디나 메일 주소로)", "Supabase 데이터베이스", "아이디, 메일 주소(메일로 가입하거나 계정에 더한 경우), 해시값으로 바꾼 비밀번호와 복구 코드, 가입·마지막 로그인·동의 시각, 초대 코드와 초대 관계, 로그인한 기기(기기 이름, 접속 국가), 계정에 연결한 키, 2단계 인증(켠 경우, 비밀 값은 암호화), 오버클럭 안내의 동의 기록", "탈퇴하면 바로 삭제 (백업에 최대 7일)"],
         ["회원 보안 기록", "Supabase 데이터베이스", "로그인, 비밀번호 변경, 2단계 인증 변경 같은 일의 시각과 그때의 IP 주소, 접속 국가, 기기 이름", "30일"],
         ["계정 복구 요청 (비밀번호와 복구 코드를 모두 잃었을 때)", "Supabase 데이터베이스", "요청과 직접 적은 확인 정보(주문 코드, 결제한 날, 금액 등)", "90일"],
         ["메일 (가입 확인, 비밀번호 재설정, 로그인 알림, 키 다시 받기)", "Resend(미국 회사)를 거쳐 받는 사람에게", "받는 메일 주소와 메일 내용. 키 다시 받기에 적은 메일 주소는 저장하지 않아요. 이 메일들에는 광고가 없어요(사전예약 출시 알림 메일은 마지막 줄을 따라요).", "Resend가 정한 기간"],
         ["가입·로그인·메일 요청 남용 방지", "판매자 서버", "접속 IP를 되돌릴 수 없게 바꾼 값", "1시간"],
         ["업데이트 확인", "GitHub", "최신 버전 목록만 받아요. 연결할 때 IP 주소가 GitHub에 보여요.", "GitHub가 정한 기간"]],
   privfoot=f'정보를 지우거나 확인하고 싶으면 <a href="{DC}">공식 디스코드</a> #help로 요청해 주세요. 회원 정보는 앱의 계정 메뉴에서 탈퇴하면 바로 지워져요.',
   ossp="SystemBoost가 쓰는 다른 사람의 소프트웨어와 그 라이선스예요. 앱 설정 화면의 \"라이선스 전문 보기\"와 <a href=\"third_party_notices.txt\">THIRD_PARTY_NOTICES.txt</a>(설치 폴더에 있는 것과 같은 파일)에서 전문을 볼 수 있어요.",
   tm="NVIDIA, AMD, Radeon, Intel, Windows, Discord 등 이 페이지에 나오는 회사명과 제품명은 각 소유자의 상표이고, 호환 대상이나 판매자가 쓰는 서비스를 가리키려고만 써요. SystemBoost는 이 회사들과 제휴하거나 승인받지 않았어요.",
   osscols=["구성 요소", "라이선스", "쓰는 곳"],
   ossuse=["앱 화면", "앱 화면 그리기", "앱 화면 그리기", "Avalonia 안의 글꼴(앱 화면은 Windows 글꼴을 써요)", "Avalonia가 함께 씀",
             "앱 실행(설치 파일에 함께 들어 있음)", "설치와 자동 업데이트", "Windows NVIDIA 드라이버 설정", "프레임 생성 엔진과 도우미", "2단계 인증 QR 코드"],
   own="만든 방법: 코드, 셰이더, 문서는 Anthropic Claude(claude.ai, Claude Code)를 써서 만들었고, 로고는 Anthropic Claude(claude.ai)로 만들었어요. AI 도구로 만든 부분에 저작권이 생기는지, 생긴다면 누구에게 있는지는 확인하지 않았어요. 이 고지로 저작권을 주장하지 않아요.",
   contactp=f'판매자: Riye<br>라이선스, 키, 결제, 청약철회·환불, 개인정보 문의는 <a href="{DC}">공식 디스코드</a>의 #help에 글을 남겨 주세요. 키 전체를 공개 채널에 올리지 마세요. 운영진은 DM으로 먼저 연락하지 않아요.')

# The same components as the app's Settings card and THIRD_PARTY_NOTICES.txt (one row each, ossuse in the same order).
OSS = [('<a href="https://github.com/AvaloniaUI/Avalonia">Avalonia</a>', "MIT"),
       ("ANGLE, xxHash", "BSD-3-Clause, BSD-2-Clause"),
       ('<a href="https://github.com/mono/SkiaSharp">SkiaSharp</a>, HarfBuzzSharp (Skia, HarfBuzz, libjpeg-turbo, libpng, libwebp, zlib)', "MIT, BSD, IJG, zlib"),
       ("Roboto Light", "Apache-2.0"),
       ("MicroCom.Runtime, Tmds.DBus.Protocol", "MIT"),
       ('<a href="https://github.com/dotnet/runtime">.NET 10</a>', "MIT"),
       ('<a href="https://github.com/velopack/velopack">Velopack</a>, NuGet.Versioning, Rust crates', "MIT, Apache-2.0, ISC, BSD-3-Clause, Zlib, Unicode-3.0, CDLA-Permissive-2.0"),
       ('<a href="https://github.com/NVIDIA/nvapi">NVAPI</a>', "MIT"),
       ("C++/WinRT, Microsoft C/C++ runtime", "MIT, Apache-2.0 WITH LLVM-exception"),
       ('<a href="https://www.nayuki.io/page/qr-code-generator-library">QR Code generator</a> (Project Nayuki)', "MIT")]

# The newest revision's line in the revision box, with its computed dates (RN) and the notice date from terms.json.
TERMS = {}
def revn():
    return (f'<br>• <b>{ko_date(RN)}</b>: <a href="#a5">제5조 제4항</a>의 게임 · 안티치트 책임 문구를 고쳐요. 판매자는 모든 게임과의 완전한 호환을 보장하지 않고 '
            f'게임의 이용약관과 운영정책은 직접 확인해야 하지만, 판매자의 귀책사유(고의 또는 과실)에 따른 책임과 청약철회 · 환불 · 손해배상 같은 소비자의 법정 권리는 그대로예요. '
            f'2027년 1월 8일부터 이 날까지도 판매자는 제5조 제4항을 바뀐 문구보다 불리하게 적용하지 않아요. '
            f'<a href="#a9">제9조</a>와 <a href="#a9-2">제9조의2</a>(청약철회 7일 안에는 키를 썼더라도 전액 환불, 나중에 막히거나 없어진 기능의 환불, 환급과 중도 해지)가 바뀌거나 새로 생기고, <a href="#oc">제6조의2 제3항</a>(오버클럭 책임의 예외), <a href="#a3">제3조 제3항</a>, <a href="#a8">제8조 제1항</a>(결제한 주문과 환불한 주문의 기록은 법에 따라 5년 보관), <a href="#a10">제10조</a>(보증과 책임), '
            f'<a href="#a11">제11조 제2항</a>, <a href="#a13">제13조</a>(계약의 변경)가 바뀌어요({ko_date(TERMS["noticeDate"])}에 알림). '
            f'그 전에는 바뀌기 전 계약이 적용되고, 동의하지 않아도 그날 전까지는 그대로 쓸 수 있어요.')

def license_body(eula):
    s = K; t = LT
    head, secs = eula
    toc, body = eula_html(secs, {R8: t["rev"], R9: t["rev9"], R27: t["rev27"], R108: t["rev108"], RN: ko_date(RN) + " 개정"})
    rows = "".join("<tr>" + "".join(f"<td>{c}</td>" for c in r) + "</tr>" for r in t["rows"])
    if len(t["ossuse"]) != len(OSS): raise SystemExit(f"license: ossuse has {len(t['ossuse'])} rows for {len(OSS)} components")
    oss = "".join(f"<tr><td>{a}</td><td>{b}</td><td>{u}</td></tr>" for (a, b), u in zip(OSS, t["ossuse"]))
    return f'''{P.header("license.html")}
<main id="main">
<h1>{t["h1"]}</h1>
<div class="date">{t["sub"]}</div>
<div class="revbox"><b>{t["revh"]}</b><br>날짜는 계약 조항이 바뀌는 날이에요. 지금 무엇을 살 수 있는지는 <a href="pricing.html#sale">요금제 페이지</a>에 나와요.<br>{t["revp"].replace("계약이 네 번 바뀌어요.", "계약이 다섯 번 바뀌어요.").replace("<br>앱을 업데이트하면", revn() + "<br>앱을 업데이트하면")}</div>
<div class="toc"><b>{t["toc"]}</b><ol>{"".join(toc)}<li><a href="#privacy">{t["priv"]}</a></li><li><a href="#oss">{t["oss"]}</a></li><li><a href="#contact">{t["contact"]}</a></li></ol></div>
<p class="note">{"<br>".join(html.escape(h) for h in head)}<br>{t["imp"]}</p>
{body}
<h2 id="privacy">{t["priv"]}</h2>
<div class="sum">{t["privsum"]}</div>
<div class="tbl"><table><tr>{"".join(f"<th>{c}</th>" for c in t["cols"])}</tr>{rows}</table></div>
<p>{t["privfoot"]}</p>
<h2 id="oss">{t["oss"]}</h2>
<p>{t["ossp"]}</p>
<div class="tbl"><table><tr>{"".join(f"<th>{c}</th>" for c in t["osscols"])}</tr>{oss}</table></div>
<p>{t["own"]}</p>
<h2 id="contact">{t["contact"]}</h2>
<p>{t["contactp"]}</p>
</main>
{P.footer(t["tm"])}'''

SELLERJS = """<script>
(function () {
  const boxes = document.querySelectorAll("[data-seller]"); if (!boxes.length) return;
  const F = [["name", "상호"], ["rep", "대표자"], ["address", "주소"], ["phone", "전화번호"], ["email", "전자우편주소"],
             ["bizNo", "사업자등록번호"], ["mailOrderNo", "통신판매업 신고번호"], ["hours", "운영 시간"]];
  fetch(%s, { cache: "no-store" }).then(r => r.ok ? r.json() : null).then(j => {
    if (!j || typeof j !== "object") return;
    for (const box of boxes) {
      for (const [k, label] of F) {
        const v = typeof j[k] === "string" || typeof j[k] === "number" ? String(j[k]).trim() : "";
        if (!v) continue;
        const row = document.createElement("span"), b = document.createElement("b");
        row.className = "sr"; b.textContent = label; row.append(b, " " + v); box.appendChild(row);
      }
      box.hidden = !box.childElementCount;
    }
    if (boxes[0].childElementCount) document.querySelectorAll("[data-seller-missing]").forEach(e => { e.hidden = true; });
  }).catch(() => {});
})();
</script>""" % json.dumps(SELLER_API)

# SystemBoost is sold and released for Windows only. On Windows the big button downloads the installer; on any other
# system (macOS, Linux, phones) it turns into a plain "Windows only for now" box. The two small Windows links stay
# for people fetching the file for a Windows PC. Every main button (the hero and the 다운로드 section) gets the same.
DLJS = '''<script>
const REPO = "%s";
const FILES = { "win-setup": "SystemBoost-Windows-Setup.exe", "win-portable": "SystemBoost-Windows-Portable.zip" };
const DLKEY = %s;
const url = k => `https://github.com/${REPO}/releases/latest/download/${FILES[k]}`;
const plat = (navigator.userAgentData && navigator.userAgentData.platform) || navigator.platform || "";
const isWin = plat ? /^win/i.test(plat) : /Windows NT/i.test(navigator.userAgent);
(function () {
  document.querySelectorAll("[data-k]").forEach(a => a.href = url(a.dataset.k));
  document.querySelectorAll(".btn.main").forEach(m => {
    if (isWin) { m.href = url("win-setup"); m.textContent = DLKEY.win; return; }
    m.removeAttribute("href"); m.classList.add("off"); m.setAttribute("role", "status"); m.textContent = DLKEY.only;
  });
})();
</script>'''

# 제9조 and 제9조의2 of the agreement as eula.txt has them: a short summary, then the paragraphs word for word.
def refund_html(secs):
    arts = {art_no(s["t"]): s for s in secs}
    for a in ("9", "9-2"):
        if a not in arts: raise SystemExit(f"eula.txt: 제{a.replace('-', '조의')}{'' if '-' in a else '조'} not found for the refund summary")
    def paras(no):
        return "".join(f"<p>{html.escape(ln[2:] if ln.startswith('! ') else ln)}</p>" for ln in arts[no]["l"])
    summary = ["키를 받은 날부터 <b>7일 안에</b> 청약을 철회하면, 키를 <b>이미 썼더라도 낸 돈을 모두</b> 돌려드려요(제9조).",
               "판매자가 구매할 때 쓸 수 있던 기능이나 게임을 나중에 막거나 없애면, 바뀐 날부터 <b>30일 안에</b> 요청해 주세요. 지금 이용 기간에 낸 돈을 3영업일 안에 모두 돌려드려요. 법이 정한 권리는 이와 별개로 그대로예요.",
               "표시 · 광고와 다르면 받은 날부터 3개월 안에, 그 사실을 안 날부터 30일 안에 철회할 수 있어요(제9조 제3항).",
               "청약철회한 대금은 철회한 날부터 3영업일 안에 돌려주고, 카드 결제는 결제 취소를 요청해요(제9조의2 제1항).",
               "월간 · 연간 키와 카드 구독은 기간 중에도 해지하고 남은 기간의 환급을 요청할 수 있어요. 금액은 관계 법령과 소비자분쟁해결기준을 따라요(제9조의2 제2항).",
               "판매자의 잘못으로 유료 기능을 쓸 수 없게 되면 남은 기간의 대금 등을 돌려줘요(제9조의2 제3항).",
               "환불이 끝나면 그 키는 막혀요(제9조 제4항)."]
    return (f'<ul>{"".join(f"<li>{x}</li>" for x in summary)}</ul>'
            f'<p class="fine">제9조의2는 {ko_date(RN)}부터 시행돼요. 그 전에도 법령이 소비자에게 보장하는 청약철회 · 해지 · 환급의 권리는 그대로예요.</p>'
            f'<details class="orig"><summary>계약 원문 보기 (제9조, 제9조의2)</summary><h3>{html.escape(arts["9"]["t"])}</h3>{paras("9")}'
            f'<h3>{html.escape(arts["9-2"]["t"])}</h3>{paras("9-2")}<p><a href="license.html#a9">사용권 계약 전문에서 보기</a></p></details>')

# compat.html (게임별 · 기능별 판단과 근거) is generated from the app's own list by the app repository's
# tools/compat/build_site_page.mjs (Node), so the site and the app's protection mode read one list. It is made on
# every build, passes the same checks as the other pages, and its frame-generation count has to match the one the
# safety page shows (app_facts.compat_games).
def compat_page(app):
    import datetime, subprocess, tempfile
    tool = os.path.join(app.repo, "tools", "compat", "build_site_page.mjs")
    if not os.path.isfile(tool): raise SystemExit(f"compat.html: {tool} not found")
    today = (datetime.datetime.now(datetime.timezone.utc) + datetime.timedelta(hours=9)).strftime("%Y-%m-%d")
    with tempfile.TemporaryDirectory() as tmp:
        dst = os.path.join(tmp, "compat.html")
        r = subprocess.run(["node", tool, "--in", os.path.join(app.assets, "game-compat.json"), "--out", dst, "--today", today],
                           capture_output=True, text=True, encoding="utf-8")
        if r.returncode != 0: raise SystemExit("compat.html: build_site_page.mjs failed\n" + r.stdout + r.stderr)
        markup = read(dst).replace("\r\n", "\n")
    m = re.search(r"frame generation possible in (\d+)", r.stdout)
    games = app.compat_games(today)
    if not m or int(m.group(1)) != sum(1 for g in games if not g["blocked"]):
        raise SystemExit(f"compat.html and safety.html disagree on the games frame generation is possible in: {r.stdout.strip()}")
    if 'href="safety.html#compat"' not in markup: raise SystemExit("compat.html: no link back to safety.html#compat")
    return markup

# The sales state on pricing.html (sale.js): read from the licence server's public GET /status when the page opens.
STATUS_API = SELLER_API.rsplit("/", 1)[0] + "/status"
SALEJS = "<script>\n" + read(os.path.join(HERE, "sale.js")).replace("__STATUS_API__", STATUS_API).replace("__SELLER_API__", SELLER_API) + "</script>"

def page(kind, body, title, desc, extra="", css=CSS):
    return f"""<!DOCTYPE html>
<html lang="ko">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>{html.escape(title)}</title>
<meta name="description" content="{html.escape(desc)}">
<link rel="icon" type="image/png" href="favicon.png">
<style>{css}</style>
</head>
<body class="{kind}">
<div class="wrap" id="root">{body}</div>
{extra}
{SELLERJS}
</body>
</html>"""

if __name__ == "__main__":
    TERMS.update(load_terms(sys.argv[1]))
    check_game_notice(sys.argv[1])
    app = App(sys.argv[1])
    eula = parse_eula(sys.argv[1])   # sys.argv[2] (eula.en.txt), if given, is not used
    LT["rows"].append(PRE["ko"]["prow"])   # pre-registration (사전예약, closed): its entries are kept until 2027-02-28
    if len(PRE["ko"]["plans"]) != len(PLAN_IDS): raise SystemExit("i18n_pre: wrong plan list")
    if K["gw_fact"] != app.notice["fact"] or K["gw_t"] != app.notice["title"]:
        raise SystemExit("i18n.py gw_t / gw_fact differ from the app's GameNotice.Title / Fact")
    foot = P.footer(K["ft4"])
    bodies = {
        "index.html": (P.index_body(app, K, agreement_html(), ROOT), K["title"], K["desc"]),
        "features.html": (P.features_body(app), "기능 · SystemBoost", "프레임 생성, 업스케일, 게임 부스트, 모니터링, PC 맞춤 추천, 오버클럭, 측정 도구, 게임 호환성 보호 모드를 하나씩 설명해요."),
        "performance.html": (P.performance_body(), "성능 · SystemBoost", "SystemBoost의 성능 측정 방법과 지금 상태. 공개한 측정 결과는 아직 없어요."),
        "tech.html": (P.tech_body(), "기술 소개 · 지원 하드웨어 · SystemBoost", "캡처 → 생성 → 따로 띄운 창. 게임에 주입하지 않아요. 지원하는 Windows와 그래픽카드."),
        "safety.html": (P.safety_body(app, ROOT), "안전성 · 게임 호환성 · SystemBoost", "SystemBoost가 바꾸는 설정과 되돌리는 방법, 안티치트 정책, 게임 호환성 목록."),
        "pricing.html": (P.pricing_body(app, K, refund_html(eula[1])), "요금제 · 환불 정책 · SystemBoost", "무료, 프로, 울트라, 산업 플랜의 가격과 기능, 결제 방법, 환불 정책."),
        "changelog.html": (P.changelog_body(app), "업데이트 내역 · SystemBoost", "SystemBoost 버전별 바뀐 점."),
        "support.html": (P.support_body(), "고객지원 · FAQ · 서비스 상태 · SystemBoost", "공식 디스코드와 앱 고객센터, 자주 묻는 질문, 서비스 상태 안내."),
    }
    check_trademarks("".join(b for b, _, _ in bodies.values()))
    css = CSS_INDEX
    dlkey = {"win": K["dl_win"], "only": K["dl_only"]}
    out = {name: page(name[:-5], body + foot, title, desc,
                      DLJS % (RELEASES_REPO, json.dumps(dlkey, ensure_ascii=False)) if name == "index.html" else SALEJS if name == "pricing.html" else "", css)
           for name, (body, title, desc) in bodies.items()}
    out["license.html"] = page("license", license_body(eula), "SystemBoost 사용권 계약 · 개인정보", K["desc"], css=css)
    out["compat.html"] = compat_page(app)
    allowed = app.allowed_won()
    for name, markup in out.items():
        C.check_forbidden(name, markup)
        C.check_perf(name, markup, ROOT)
        C.check_prices(name, markup, allowed)
        n = C.check_notice(name, markup, app.notice)
        if name in ("index.html", "safety.html") and n != 1: raise SystemExit(f"{name}: the game notice box is missing")
    C.check_sale("pricing.html", out["pricing.html"], P.SALE_UNKNOWN[0])
    for name, markup in out.items():
        if name != "pricing.html" and "data-buy" in markup: raise SystemExit(f"{name}: buy buttons belong to pricing.html")
    C.check_buyer(out)
    C.check_links(out, ROOT)
    tpn = os.path.join(app.repo, "THIRD_PARTY_NOTICES.txt")
    notices = read(tpn).replace("\r\n", "\n")
    if "Third-party notices" not in notices.splitlines()[0]: raise SystemExit("THIRD_PARTY_NOTICES.txt not found next to the agreement's repository")
    out["third_party_notices.txt"] = notices
    for name, text in out.items():
        with open(os.path.join(ROOT, name), "w", encoding="utf-8", newline="\n") as fh: fh.write(text)
    print(" ".join(f"{n} {len(t)}" for n, t in out.items()))
