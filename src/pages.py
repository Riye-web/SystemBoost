# The site's pages besides license.html: shared header and footer, and one body function per page.
# Korean only (해요체). Facts about prices, plans, the game notice, the compatibility list and the update history come
# from the app's source through app_facts.App; nothing here repeats them by hand.
import html, os, re

DC = "https://discord.gg/zUyeV2SJwm"
RELEASES_REPO = "Riye-web/SystemBoost"
REL = f"https://github.com/{RELEASES_REPO}/releases"

# (file, nav label). compat.html (the per-game compatibility page) is made by the app repository's
# tools/compat/build_site_page.mjs on every build (build.py compat_page); safety.html#compat links to it.
NAV = [("features.html", "기능"), ("performance.html", "성능"), ("tech.html", "기술 · 사양"), ("safety.html#compat", "게임 호환성"),
       ("safety.html", "안전성"), ("pricing.html", "요금제"), ("changelog.html", "업데이트"), ("support.html", "고객지원")]

def won(v): return f"₩{v:,}"
def esc(s): return html.escape(s, quote=False)

def header(page):
    cur = ' aria-current="page"'
    links = "".join(f'<a href="{href}"{cur if href == page else ""}>{label}</a>' for href, label in NAV)
    dl = "#download" if page == "index.html" else "./#download"
    return (f'<a class="skip" href="#main">본문으로 건너뛰기</a>'
            f'<header><a class="brand" href="./"><img src="icon.png" alt="" width="30" height="30"><b>System<span>Boost</span></b></a>'
            f'<nav aria-label="사이트 메뉴">{links}</nav><a class="btn sm" href="{dl}">다운로드</a></header>')

def footer(ft4):
    cols = [("제품", [("features.html", "기능별 설명"), ("performance.html", "성능"), ("tech.html", "기술 소개 · 지원 하드웨어"), ("./#download", "다운로드")]),
            ("안내", [("safety.html", "안전성 안내"), ("safety.html#compat", "게임 호환성"), ("pricing.html", "요금제"), ("changelog.html", "업데이트 내역")]),
            ("정책", [("license.html", "이용약관(사용권 계약)"), ("license.html#privacy", "개인정보 처리 안내"), ("pricing.html#refund", "환불 정책"), ("license.html#oss", "오픈소스 라이선스")]),
            ("지원", [("support.html", "고객지원"), ("support.html#faq", "자주 묻는 질문"), ("support.html#status", "서비스 상태"), (DC, "공식 디스코드")])]
    grid = "".join(f'<div><b>{t}</b><ul>' + "".join(f'<li><a href="{h}">{l}</a></li>' for h, l in items) + "</ul></div>" for t, items in cols)
    return (f'<footer><div class="fcols">{grid}</div>'
            f'<p>SystemBoost · 판매자 Riye · 대한민국에서만 판매해요. 가격은 원화(KRW) 기준이에요.</p>'
            f'<p>공식 다운로드는 이 사이트와 <a href="{REL}">GitHub Releases</a>뿐이에요. 다른 곳에 올라온 파일은 받지 마세요. '
            f'운영진은 디스코드 DM으로 먼저 연락하지 않고, 앱의 ★ 플랜 화면이 열어 주는 결제 페이지 말고 다른 곳에서 결제를 요구하지 않아요.</p>'
            f'<p class="tm">{ft4}</p><div class="seller" data-seller hidden></div></footer>')

def notice_box(n, link=True):
    more = ' <a href="license.html#a5">사용권 계약 제5조</a>' if link else ""
    return f'<div class="gw" role="note"><b>{esc(n["title"])}</b><p>{esc(n["game"])}</p><p>{esc(n["fact"])}{more}</p></div>'

# Above every price and on the front page: the paid features do not open these games. Counted from the app's list.
def blocked_note(app):
    games = app.compat_games()
    names = [g["name"] for g in games if g["blocked"]]
    n = len(names)
    which = "" if not n else (f'목록에 있는 인기 게임 {n}개({esc(", ".join(names))})는 지금 모두 막혀 있어요. ' if n == len(games)
                              else f'목록에 있는 게임 {len(games)}개 중 {n}개({esc(", ".join(names))})가 지금 막혀 있어요. ')
    return (f'<div class="state" data-note="blocked" role="note"><b>안티치트가 있는 게임에서는 프레임 생성과 업스케일이 켜지지 않아요. 유료 플랜을 사도 같아요.</b>'
            f'<p>{which}목록은 바뀔 수 있으니, 사기 전에 <a href="safety.html#compat">막힌 게임 목록</a>과 앱의 ‘호환성 검사’에서 내 게임을 먼저 확인해 주세요.</p></div>')

# The seller's details, filled in from the licence server when the page opens (build.py SELLERJS). As written it says
# where else they are, and that is what stays when the server does not answer.
def seller_section():
    return ('<section class="sec" id="seller-info"><h2>판매자 정보</h2>'
            '<div class="card"><div data-seller hidden></div><p data-seller-missing>판매자 정보를 아직 불러오지 못했어요. 그동안에는 유료 플랜을 살 수 없어요. '
            '앱의 ‘고객센터’와 <a href="https://systemboost-license.euning97.workers.dev/help">판매자 서버의 도움말 페이지</a>에도 같은 정보가 있어요.</p></div></section>')

def section(id_, title, inner, lead=""):
    return f'<section id="{id_}" class="sec"><h2>{title}</h2>' + (f'<p class="lead2">{lead}</p>' if lead else "") + inner + "</section>"

def ul(items): return "<ul>" + "".join(f"<li>{x}</li>" for x in items) + "</ul>"

def page_head(h1, sub):
    return f'<div class="pagehead"><h1>{h1}</h1><p>{sub}</p></div>'

# ---------------------------------------------------------------------------------------------------------- index
def index_body(app, s, agr_html, root):
    games = app.compat_games()
    blocked = [g for g in games if g["blocked"]]
    newest = re.search(r"^## (.+)$", app.notes, re.M).group(1)
    feats = [("features.html#fg", "프레임 생성", "캡처한 게임 화면의 프레임 사이에 중간 프레임을 만들어 따로 띄운 창에 보여 줘요. 화면에 보이는 프레임이 늘 뿐, 게임이 빨라지지는 않아요."),
             ("features.html#upscale", "업스케일 + 선명화", "낮은 해상도의 창 모드 게임을 화면 크기로 키우고 선명도를 조절해요."),
             ("features.html#boost", "게임 부스트", "전원 계획, 우선순위, 알림 같은 Windows 설정을 게임 중에만 바꾸고 끝나면 되돌려요."),
             ("features.html#monitor", "모니터링", "FPS 표시와 CPU · GPU · RAM 사용량을 보여 주고, 프로그램별 우선순위를 나눠요."),
             ("features.html#pccheck", "PC 맞춤 추천", "이 PC의 사양을 읽고 짧은 벤치마크를 돌려 설정을 추천해요(울트라 · 산업)."),
             ("features.html#oc", "오버클럭 · 전력 제한", "NVIDIA 그래픽카드의 값을 바꿔요. 위험이 있어 안내에 동의해야 켜져요(울트라 · 산업)."),
             ("features.html#measure", "측정 도구", "프레임 생성 없이 한 번, 켜고 한 번 재서 이 PC에서 직접 비교해요."),
             ("features.html#protect", "게임 호환성 보호", f"안티치트가 있는 게임을 확인해 프레임 생성과 업스케일을 막아요. 지금 목록의 인기 게임 {len(games)}개 중 {len(blocked)}개({esc(", ".join(g["name"] for g in blocked[:4]))} 등)에서 켜지지 않아요.")]
    cards = "".join(f'<a class="card fc" href="{h}"><h3>{t}</h3><p>{d}</p></a>' for h, t, d in feats)
    return f'''{header("index.html")}
<main id="main">
<section class="hero" id="top">
  <img src="icon.png" alt="SystemBoost 로고" width="112" height="112">
  <h1>{s["h1"]}</h1>
  <p class="lead">{s["lead"]}</p>
  <a class="btn main" href="#download">{s["dl_win"]}</a>
  <div class="ver">Windows 10(2004 이상) · Windows 11 · 64비트 · 무료 플랜 있음</div>
</section>
{notice_box(app.notice)}
<section class="sec" id="about"><h2>제품 소개</h2>
<p class="lead2">SystemBoost는 Windows PC용 게임 화면 · 성능 도구예요. 게임 파일이나 메모리를 건드리지 않고, 화면을 캡처해서 따로 띄운 창에 그려요. Windows 설정을 바꾸는 기능은 바꾸기 전에 원래 값을 저장하고 되돌릴 수 있어요.</p>
<div class="grid">{cards}</div>
</section>
<section class="sec" id="honest"><h2>지금 확인된 것과 아닌 것</h2>
<div class="two">
<div class="card"><h3>확인한 것</h3>{ul(["만든 화면이 설계한 대로 나오는지(참조 프로그램의 결과와 비교)", "게임 부스트 항목이 값을 바꾸고 원래대로 되돌리는지", "오버클럭 · 전력 제한의 값 변경, 시간 초과 · 온도 초과 · 앱 종료 때의 복구(NVIDIA)", "막아야 할 게임을 막는지(판매자 PC에서 흉내 낸 시험)"])}</div>
<div class="card"><h3>아직 확인하지 못한 것</h3>{ul(["실제 게임에서 프레임 생성이 원래 화면보다 나은지", "게임 부스트가 게임 FPS를 올리는지", "실제 안티치트가 있는 게임에서의 동작(시험하지 않았어요)", "NVIDIA 말고 다른 그래픽카드의 실기기 동작"])}</div>
</div>
<p class="more"><a href="performance.html">성능 측정 방법과 현재 상태 보기</a></p>
</section>
<section class="sec" id="download"><h2>다운로드</h2>
<div class="dlbox">
  <div><a class="btn main" href="#">{s["dl_win"]}</a><div class="ver">{s["dl_sub"]} · 최신 버전은 <a href="changelog.html">업데이트 내역</a>에서 확인해요</div>
  <div class="others"><a data-k="win-setup" href="#">{s["o_win"]}</a><a data-k="win-portable" href="#">{s["o_winp"]}</a></div></div>
  <div class="note"><b>{s["iw"]} 설치</b><ol>{"".join(f"<li>{x}</li>" for x in s["iwl"])}</ol></div>
</div>
<p class="fine">출시 파일마다 SHA-256 값(SHA256SUMS.txt)을 <a href="{REL}">GitHub Releases</a>에 함께 올려요. macOS · Linux용은 없어요.</p>
</section>
<section class="sec" id="latest"><h2>최근 업데이트</h2>
<p>{esc(newest)} · <a href="changelog.html">전체 업데이트 내역</a></p>
</section>
{agr_html}
<section class="sec" id="plans"><h2>요금제</h2>
{blocked_note(app)}
<div class="tiers">{tiers_html(app, s)}</div>
<p class="more"><a href="pricing.html">플랜별 기능 비교, 결제 방법, 환불 정책 보기</a></p>
</section>
<div class="discord"><div class="t"><h2>{s["dch"]}</h2><p>공지, 업데이트 소식, 도움말, 버그 신고를 받아요. 라이선스 · 결제 · 환불 문의는 #help에 남겨 주세요.</p></div><a class="btn dcb" href="{DC}">{s["dcb"]}</a></div>
</main>'''

# The sales state in words when nothing is known: what the page says without JavaScript, and what sale.js goes back to.
SALE_UNKNOWN = ("판매 상태를 확인하지 못했어요", "지금 결제할 수 있는지는 앱의 ★ 플랜 화면에서 확인해 주세요. 무료 플랜은 언제든 받아서 쓸 수 있어요.")
SALE_PLANS = {"premium": ("monthly", "yearly"), "ultra": ("ultra_monthly", "ultra_yearly"), "biz": ("biz_monthly", "biz_yearly")}
SALE_TIERS = {"premium": "yearly", "ultra": "ultra_yearly", "biz": "biz_yearly"}   # bundles: <plan>_x5, <plan>_x10

# A buy button: always written disabled; sale.js opens it when the server says that plan can be bought now.
def buy(plan, label):
    return (f'<div class="buyrow"><button type="button" class="buy" data-buy="{plan}" disabled>{label}</button>'
            f'<span class="w" data-sale-plan="{plan}">확인하지 못함</span></div>')

def tiers_html(app, s, buttons=False):
    p = app.prices
    def tier(cls, name, tier_id, sub):
        m, y = p[tier_id]
        return (f'<div class="tier {cls}"><div class="tn">{name}</div><div class="tp">{won(m)}<small> / 월</small></div>'
                f'<div class="ts">또는 {won(y)} / 년 (월 {won(y // 12)}꼴) · {sub}</div>'
                + ("".join(buy(x, f"{name} {per} 사기") for x, per in zip(SALE_PLANS[tier_id], ("월간", "연간"))) if buttons else "") + '</div>')
    return (f'<div class="tier"><div class="tn">무료</div><div class="tp">{won(0)}</div><div class="ts">키 없이 바로 · 프레임 생성 2배, 업스케일, 게임 부스트, 모니터링</div></div>'
            + tier("hot", "프로", "premium", "자동 · 3 · 4배와 품질 모드")
            + tier("ultra", "울트라", "ultra", "6 · 8배, 듀얼 GPU, 오버클럭, PC 맞춤 추천")
            + tier("biz", "산업", "biz", "울트라 + 방송 · 업무 모드"))

# ---------------------------------------------------------------------------------------------------------- features
def features_body(app):
    rows = {r[0]: r for r in app.plan_rows}
    fg = next(r for r in app.plan_rows if r[0] == "프레임 생성 배수")
    q = next(r for r in app.plan_rows if r[0] == "품질 모드")
    blocks = [
        ("fg", "프레임 생성", "모든 플랜(배수는 플랜마다 달라요)",
         [f"게임 창을 캡처해서 실제 프레임 사이에 중간 프레임을 만들어 넣고, 게임 위에 따로 띄운 창에 보여 줘요. 배수는 무료 {fg[1]}, 프로 {fg[2]}, 울트라 · 산업 {fg[3]}예요.",
          "배수는 사용자가 고른 대로예요. ‘자동’은 마지막으로 고른 배수로 돌고, 처음에는 2배예요. 출력은 원본 FPS × 배수이고, 화면에는 모니터 주사율까지만 보여요.",
          "엔진은 모니터 주사율에 맞춰 기다리지 않아요. 주사율이 고정된 모니터에서는 출력이 주사율과 맞지 않으면 화면 간격이 고르지 않게 보일 수 있어요. G-SYNC · FreeSync 같은 가변 주사율(VRR) 모니터를 권해요.",
          f"품질 모드: 무료 {q[1]}, 프로 이상 {q[2]}.",
          "배수는 화면에 보여 주는 프레임의 배수예요. 게임 자체의 FPS가 그만큼 오르는 것이 아니고, 입력은 게임의 원래 속도로 처리돼요.",
          "다음 프레임을 기다려야 해서 화면이 그만큼 늦게 보여요: 게임의 원본 프레임 1장 간격에 처리 시간을 더한 만큼이고, 원본 FPS가 낮을수록 길어져요. 앱에 나오는 값은 엔진이 게임 화면을 받은 때부터 다시 내보낼 때까지 엔진 안에서 잰 시간이고, 캡처 전, 모니터 표시, 마우스 · 키보드 입력에 걸리는 시간은 빠져 있어요. 빠른 반응이 중요한 경쟁 게임에는 권하지 않아요.",
          "HDR은 지원하지 않아요. 켜면 밝기와 색이 달라질 수 있으니 Windows와 게임의 HDR을 끄고 쓰세요.",
          "듀얼 GPU(울트라 · 산업): 내장 그래픽에 생성을 맡길 수 있지만 오히려 느려질 수 있어요. 특히 모니터가 외장 그래픽카드에 꽂혀 있으면 화면이 두 GPU 사이를 오가요. 효과를 잰 기록이 아직 없으니 켜기 전과 후를 먼저 재 보세요.",
          "켜고 끄는 것은 사용자만 해요. 엔진이 스스로 쉬거나 멈추지 않아요. 그래픽카드가 따라가지 못하면 품질을 한 단계씩 낮추고, 가장 낮은 단계에서도 느리면 한 번 알려 줘요.",
          "멈춰 있는 부분(HUD 같은)과 한꺼번에 바뀐 부분(장면 전환 같은)은 만든 프레임 대신 새 게임 화면을 그대로 보여 줘요.",
          "게임은 창 모드나 테두리 없는 창 모드로 실행해 주세요. 기본 캡처는 창 캡처(Windows Graphics Capture)이고, 화면 캡처(DXGI)를 고를 수도 있어요."]),
        ("upscale", "업스케일 + 선명화", "모든 플랜",
         ["낮은 해상도로 띄운 창 모드 게임을 화면 크기로 키우고 선명도를 조절해요. 게임의 렌더링 해상도를 바꾸지는 않아요.",
          "프레임 생성과 같은 방식(캡처 → 따로 띄운 창)으로 동작하고, 같은 보호 모드 확인을 거쳐요."]),
        ("boost", "게임 부스트", "모든 플랜 · 게임별 자동 최적화는 울트라 · 산업",
         ["원클릭 게임 부스트: 고른 프로필의 항목을 한 번에 켜고, 게임이 끝나면 게임 중에만 쓰는 항목을 되돌려요.",
          "항목: 고성능 전원 계획(게임 중에만), 게임 우선순위 ‘보통 이상’(‘높음’ · ‘실시간’은 쓰지 않아요), 다른 프로그램을 CPU의 절전 코어(E코어)로 보내기, 대기 메모리 정리, 게임을 고성능 GPU로 지정, 하드웨어 가속 GPU 스케줄링, Windows 게임 모드, Xbox 백그라운드 녹화 끄기, 게임 중 알림 · 업데이트 일시정지, 네트워크 어댑터 절전 끄기, 대용량 다운로드 감지, NVIDIA 드라이버 게임 프로필.",
          "바꾸기 전에 원래 값을 저장하고, ‘백업 · 되돌리기’에서 한 번에 원래대로 돌릴 수 있어요. 일부 항목은 관리자 권한을 묻고, 일부는 재부팅 뒤에 적용돼요.",
          "게임별 자동 최적화(울트라 · 산업): 고성능 전원 계획과 E코어 배치를 게임마다 재서, 효과가 확인된 것만 그 게임에서 켜요. 시험용 프로그램으로 확인했고 실제 게임에서는 아직 재지 않았어요.",
          "게임 부스트가 게임 FPS를 올리는지는 아직 재지 않았어요. 바뀌는 것은 Windows 설정이고, 안티치트 프로그램은 건드리지 않아요."]),
        ("monitor", "모니터링", "모든 플랜 · CPU 최대 사용량 제한은 프로 이상",
         ["FPS 표시: Windows가 기록하는 프레임 이벤트를 읽어 화면 구석에 보여 줘요. 프레임 생성이 켜져 있으면 원본과 출력 값을 함께 보여 줘요.",
          "자원 분배: 프로그램별 CPU · GPU · RAM 사용량 그래프를 보고, 게임이 아닌 프로그램의 우선순위를 낮추거나(모든 플랜) CPU 최대 사용량을 제한해요(프로 이상). 끄면 원래대로 돌아가요.",
          "벤치마크 · 기록: 프레임 생성 세션이 끝날 때마다 평균 원본 · 출력 FPS, 추가 지연, 늦은 프레임 수를 이 PC에 남겨요."]),
        ("pccheck", "PC 맞춤 추천", "울트라 · 산업",
         ["‘검사 시작’을 누르면 1분쯤 CPU, RAM, 그래픽카드, 모니터를 읽고 짧은 벤치마크를 돌려요. 게임을 끈 뒤에 검사해요.",
          "결과로 프레임 생성 설정(배수, 품질), 부스트 항목, 직접 바꿔야 하는 참고 사항을 추천하고, 고른 것만 한 번에 적용하거나 되돌려요. 바꾸는 설정은 적용 전에 백업돼요.",
          "그래픽카드는 전력 제한만 추천하고 클럭 값은 바꾸지 않아요. 벤치마크 값은 게임 FPS가 아니에요.",
          "검사 결과는 이 PC에만 저장하고 어디로도 보내지 않아요."]),
        ("oc", "오버클럭 · 전력 제한", "울트라 · 산업 · NVIDIA 그래픽카드만",
         ["NVIDIA가 공개한 드라이버 라이브러리로 그래픽카드의 전력 제한과 클럭 값을 바꿔요. 기본은 꺼져 있고, 앱이 켜져 있는 동안만 적용돼요.",
          "<b>위험:</b> 오버클럭과 전력 제한 변경은 그래픽카드를 제조사 기본값보다 높은 조건에서 동작하게 해요. 시스템 불안정, 게임 충돌, 발열 증가, 부품 수명 단축, 하드웨어 손상이 생길 수 있고, 그래픽카드 · PC 제조사의 보증을 받지 못할 수도 있어요.",
          "처음 켤 때 ‘오버클럭 · 전력 제한 안내’가 나오고, 동의해야 켜져요. 그래픽카드나 안내 문구가 바뀌면 다시 물어요. ‘동의 철회’를 누르면 끄고 공장 초기값으로 돌려요.",
          "온도 초과나 드라이버 오류를 감지하면 공장 초기값으로 돌려요. 값 변경, 시간 초과, 온도 초과, 앱 종료 때의 복구는 확인했지만, 실제 드라이버 오류로 복구되는 경로는 시험하지 못했어요. 모든 문제를 막을 수는 없어요.",
          "AMD 라데온과 인텔 그래픽카드에서는 이 기능을 쓸 수 없어요. 자세한 조건은 <a href=\"license.html#oc\">사용권 계약 제6조의2</a>에 있어요."]),
        ("measure", "측정 도구", "모든 플랜",
         ["실제 게임 측정: 같은 게임 창에서 프레임 생성 없이 한 번, 켜고 한 번 재서 원본 · 출력 FPS, 프레임 간격, 1% · 0.1% 저점을 비교해요. 단계마다 1 · 3 · 5번 반복하고 평균, 표준편차, 범위를 보여 줘요.",
          "재는 동안 1초마다 CPU, RAM, GPU 사용률과 VRAM을 기록해요. GPU 온도와 전력은 NVIDIA에서만 읽고, CPU 온도는 읽지 않아요.",
          "30분 안정성 측정, 다른 장비로 직접 잰 입력 지연을 따로 적는 칸, JSON · CSV · HTML 보고서 내보내기가 있어요.",
          "SystemBoost 테스트 장면: 정해진 속도와 해상도로 늘 같은 장면을 그리는 시험용 프로그램이에요. 온라인 게임 없이 같은 조건으로 잴 때 써요.",
          "측정 값은 그 PC, 그 장면, 그 설정에서 잰 값이에요. 기록은 이 PC에만 저장돼요."]),
        ("protect", "게임 호환성 보호 모드", "모든 플랜 · 끌 수 없어요",
         ["프레임 생성, 업스케일, 화면 캡처, FPS 표시 창, FPS 측정, 게임별 설정을 쓰기 전에 게임과 안티치트를 확인하고, 켜진 동안에도 2초마다 다시 확인해요. 안티치트가 새로 보이면 바로 멈추고 이유를 보여 줘요.",
          "읽는 것은 게임 프로그램의 경로와 창 이름, 실행 중인 프로그램과 서비스 이름, 게임 폴더에 있는 파일 이름뿐이에요. 게임 파일이나 메모리는 읽거나 바꾸지 않아요.",
          "호환성 목록이 ‘공식 제한 확인’이나 ‘사용 비권장’으로 정한 게임, 안티치트가 있는데 게임사가 공식적으로 허용한다고 확인되지 않은 게임, 어떤 게임인지 확인하지 못한 창에서는 기본으로 켜지지 않아요. 설정이나 ‘다시 보지 않기’로는 풀 수 없어요.",
          "사용자가 그 게임 하나에 직접 동의하면 그 게임에서 프레임 생성, 업스케일, 화면 캡처, FPS 표시 창, FPS 측정, 게임별 설정, 오버클럭을 켤 수 있어요. 게임사가 공식적으로 제한한 게임은 약관 위반과 계정 조치 가능성을 알리는 별도 동의(두 항목 확인, 10초)를 해야 해요. 동의는 게임마다 따로이고 언제든 철회할 수 있어요. 긴급 차단, 런처 창, 어떤 게임인지 확인하지 못한 창은 동의로도 켜지 않아요.",
          "이런 게임에서도 온도 · CPU · GPU 모니터링, Windows 최적화(게임과 안티치트 프로그램은 건드리지 않음), 게임 설정 추천은 쓸 수 있어요. 동의하지 않은 보호 게임이 실행 중인 동안에는 오버클럭을 바꾸지 않아요. 막힌 게임 목록은 <a href=\"safety.html#compat\">게임 호환성</a>에 있어요."]),
        ("biz", "방송 · 업무 모드", "산업",
         ["방송 모드: 방송 프로그램이 켜져 있는 동안 우선순위를 ‘보통 이상’으로 올리고 Windows 알림을 꺼요. 방송 중에는 SystemBoost 알림 창을 띄우지 않아요.",
          "업무 모드: 화상 회의와 고른 업무 프로그램이 켜져 있는 동안 우선순위를 올려요. 시작 프로그램 정리도 있어요. 프로그램이 꺼지면 원래대로 돌아가요."]),
    ]
    toc = "".join(f'<a href="#{i}">{t}</a>' for i, t, _, _ in blocks)
    secs = "".join(f'<section id="{i}" class="sec feat"><h2>{t}</h2><p class="tag">{plan}</p>{ul(items)}</section>' for i, t, plan, items in blocks)
    return f'''{header("features.html")}
<main id="main">{page_head("기능별 상세 설명", "각 기능이 무엇을 하고, 어느 플랜에서 쓰며, 무엇을 아직 확인하지 못했는지 적었어요.")}
<nav class="toc2" aria-label="기능 목록">{toc}</nav>
{secs}
</main>'''

# ---------------------------------------------------------------------------------------------------------- performance
def performance_body():
    return f'''{header("performance.html")}
<main id="main">{page_head("성능", "SystemBoost가 공개하는 성능 수치는 측정 파일과 조건이 함께 있는 것만이에요.")}
<section class="sec" id="status"><h2>지금 상태</h2>
<div class="state"><b>공개한 측정 결과가 아직 없어요.</b>
<p>판매자가 실제 게임과 테스트 장면을 여러 조건에서 잰 뒤, 조건과 원본 파일을 함께 이 페이지에 올릴 거예요. 그 전에는 프레임 생성이나 게임 부스트가 FPS를 얼마나 올린다고 말하지 않아요.</p></div>
{ul(["프레임 생성: 0.9.0부터 새로 만든 엔진을 써요. 만든 화면이 설계한 대로 나오는지는 시험용 장면에서 확인했어요. 실제 게임에서 원래 화면보다 나은지는 아직 확인하지 못했어요. 0.8.x 엔진으로 판매자 PC에서 실제 게임을 본 초기 기록에서는 만든 프레임이 원래 화면보다 낫지 않은 경우가 있었어요.",
      "게임 부스트: 설정이 바뀌고 되돌아가는 것은 확인했지만, 게임 FPS에 주는 효과는 아직 재지 않았어요.",
      "게임별 자동 최적화: 측정과 자동 적용을 시험용 프로그램으로 확인했고, 실제 게임에서는 아직 재지 않았어요.",
      "효과는 게임, PC, 설정마다 달라요. 무료 플랜의 프레임 생성 2배와 측정 도구로 내 PC에서 먼저 확인해 보세요."])}
</section>
<section class="sec" id="method"><h2>측정 방법</h2>
<p class="lead2">같은 PC, 같은 장면, 같은 설정에서 프레임 생성을 끈 상태(기준)와 켠 상태를 번갈아 재고 비교해요. 측정은 앱의 ‘실제 게임 측정’ 화면과 테스트 장면용 측정 스크립트로 해요.</p>
<div class="tbl"><table><tr><th>항목</th><th>내용</th></tr>
<tr><td>장면</td><td>SystemBoost 테스트 장면(정해진 원본 속도와 해상도로 늘 같은 장면) · 안티치트가 없는 실제 게임</td></tr>
<tr><td>조건</td><td>해상도 1920×1080 · 2560×1440 · 3840×2160, 테스트 장면의 원본 속도 30 · 45 · 60, 장면 부하, 캡처 방식(창 캡처 · 화면 캡처)</td></tr>
<tr><td>비교</td><td>기준(프레임 생성 끔) 한 번과 2배 · 3배 · 4배를 조건마다 3번씩 반복</td></tr>
<tr><td>재는 값</td><td>원본 FPS, 출력 FPS, 프레임 간격, 1% · 0.1% 저점, 엔진의 GPU 처리 시간, 엔진 안에서 잰 추가 지연과 보고서의 추정치, 늦은 프레임 수, CPU · GPU 사용률, RAM, VRAM, GPU 온도 · 전력(NVIDIA)</td></tr>
<tr><td>함께 적는 것</td><td>CPU, 그래픽카드와 드라이버 버전, Windows 버전, 모니터 주사율, 앱 버전, 게임 그래픽 설정</td></tr>
<tr><td>입력 지연</td><td>앱의 지연 값은 엔진 안에서 잰 일부 시간이에요(캡처 전, 모니터 표시, 입력은 빠져요). 실제 입력에서 화면까지의 지연은 고속 카메라 같은 다른 장비로 잰 값만 따로 적어요.</td></tr>
</table></div>
</section>
<section class="sec" id="rules"><h2>공개 원칙</h2>
{ul(["수치마다 측정 파일(JSON · CSV)과 조건을 함께 올려요. 파일이 없는 수치는 이 사이트에 올리지 않아요(사이트를 만드는 프로그램이 검사해요).",
      "한 PC에서 잰 값을 다른 PC나 다른 게임의 결과로 약속하지 않아요.",
      "좋지 않은 결과(출력이 원본보다 낮거나 끊김이 많은 경우)도 그대로 올려요.",
      "안티치트가 있는 게임은 재지 않아요."])}
</section>
<section class="sec" id="self"><h2>내 PC에서 재 보기</h2>
<ol class="steps"><li>게임을 창 모드나 테두리 없는 창 모드로 켜고, 게임의 FPS 제한을 정해 두세요.</li>
<li>앱의 ‘실제 게임 측정’에서 게임 창을 고르고 반복 횟수를 정한 뒤 시작해요.</li>
<li>기준과 프레임 생성 결과를 비교하고, 필요하면 JSON · CSV · HTML로 내보내요.</li></ol>
<p class="fine">측정 기록은 이 PC에만 저장돼요. 보호 모드가 막는 게임에서는 프레임 생성 단계가 시작되지 않아요.</p>
</section>
</main>'''

# ---------------------------------------------------------------------------------------------------------- tech + hardware
def tech_body():
    flow = [("캡처", "Windows가 제공하는 창 캡처(Windows Graphics Capture) 또는 화면 캡처(DXGI)로 게임 화면을 받아요."),
            ("분석 · 생성", "그래픽카드에서 두 프레임 사이의 움직임을 계산하고 중간 프레임을 만들어요(DirectX 11)."),
            ("표시", "게임 위에 따로 띄운 창에 캡처한 프레임과 그 사이에 만든 프레임을 차례로 보여 줘요. 간격은 원본 프레임 간격을 배수로 나눈 만큼이고, 모니터 주사율에 맞춰 기다리지 않아요. 업스케일도 이 창에서 해요."),
            ("확인", "켜기 전과 켜진 동안 2초마다 보호 모드가 게임과 안티치트를 확인해요.")]
    steps = "".join(f'<li><b>{t}</b><span>{d}</span></li>' for t, d in flow)
    hw = [("운영체제", "Windows 10 버전 2004 이상, Windows 11 (64비트). 창 캡처에 Windows 10 2004 이상이 필요해요. macOS · Linux는 지원하지 않아요."),
          ("그래픽카드", "DirectX 11(기능 수준 11.0)을 지원하는 NVIDIA · AMD · Intel 그래픽용으로 만들었어요. 내 PC가 되는지는 앱의 ‘호환성 검사’에서 볼 수 있어요. 실기기에서 시험한 것은 아직 NVIDIA 그래픽카드뿐이에요."),
          ("게임", "창 모드나 테두리 없는 창 모드로 실행되는 게임. 전체 화면 전용 게임은 캡처되지 않을 수 있어요."),
          ("HDR", "지원하지 않아요. Windows와 게임의 HDR을 끄고 쓰세요."),
          ("설치", "설치판은 관리자 권한 없이 설치돼요. .NET 런타임이 함께 들어 있어서 따로 설치할 것이 없어요. 일부 부스트 항목만 관리자 권한을 물어요."),
          ("인터넷", "무료 플랜은 인터넷 없이도 써요. 키 확인, 결제, 고객센터, 업데이트 확인에는 인터넷이 필요해요.")]
    hwrows = "".join(f"<tr><td>{a}</td><td>{b}</td></tr>" for a, b in hw)
    vend = [("프레임 생성 · 업스케일", "●", "●", "●", "DirectX 11 기능 수준 11.0"),
            ("FPS 표시 · 사용량 모니터링", "●", "●", "●", ""),
            ("드라이버 게임 프로필", "●", "—", "—", "NVIDIA 드라이버 API"),
            ("오버클럭 · 전력 제한", "●", "—", "—", "울트라 · 산업"),
            ("측정 중 GPU 온도 · 전력 읽기", "●", "—", "—", ""),
            ("듀얼 GPU(생성을 다른 GPU에)", "●", "●", "●", "내장 + 외장 그래픽이 모두 있는 PC, 울트라 · 산업. 느려질 수도 있어서 먼저 재 봐야 해요")]
    vrows = "".join(f'<tr><td>{a}</td>' + "".join(f'<td class="{"n" if x == "—" else ""}" aria-label="{"지원 안 함" if x == "—" else "지원"}">{x}</td>' for x in (b, c, d)) + f"<td>{e}</td></tr>" for a, b, c, d, e in vend)
    return f'''{header("tech.html")}
<main id="main">{page_head("기술 소개 · 지원 하드웨어", "어떻게 동작하는지, 어떤 PC에서 쓰는지 코드에 적힌 그대로 정리했어요.")}
<section class="sec" id="how"><h2>기술 소개</h2>
<p class="lead2">SystemBoost는 게임에 주입하지 않아요. DLL을 넣거나 게임의 메모리를 읽고 쓰지 않고, DirectX · Vulkan 함수를 가로채지도 않아요. 프레임 생성 엔진은 게임 프로세스를 열지 않아요. 앱은 작업 관리자처럼 조회만 되는 권한으로 게임 프로그램의 파일 위치를 확인해요(E코어 항목을 켜면 게임이 어느 코어에서 도는지도 한 번 봐요). 화면을 캡처해서 따로 띄운 창에 그려요.</p>
<ol class="flow">{steps}</ol>
{ul(["엔진(sb_framegen.exe)은 앱이 켜고 끄는 별도 프로그램이고, 앱과는 표준 입출력으로만 주고받아요.",
      "Windows 설정을 바꾸는 부스트 항목은 바꾸기 전 값을 먼저 저장해요. 앱이 강제로 꺼져도 다음 실행 때 게임 중에만 쓰는 항목을 되돌려요.",
      "관리자 권한이 필요한 항목은 정해진 명령만 받는 도우미(sb_helper.exe)가 처리해요.",
      "앱 화면은 Avalonia(.NET 10)로, 엔진은 C++과 DirectX 11로 만들었어요. 쓰는 오픈소스는 <a href=\"license.html#oss\">오픈소스 라이선스</a>에 있어요."])}
</section>
<section class="sec" id="hardware"><h2>지원 하드웨어</h2>
<div class="tbl"><table><tr><th>항목</th><th>조건</th></tr>{hwrows}</table></div>
<h3>그래픽카드 제조사별 기능</h3>
<div class="tbl"><table><tr><th>기능</th><th>NVIDIA</th><th>AMD 라데온</th><th>Intel</th><th>조건</th></tr>{vrows}</table></div>
<p class="fine">AMD 라데온의 드라이버 기능(Anti-Lag, Radeon Chill 등)은 지금 출시판에 들어 있지 않아요. 프레임 생성은 라데온에서도 쓸 수 있어요. 시험한 환경은 판매자 PC(Windows 11, NVIDIA 그래픽카드)예요.</p>
</section>
</main>'''

# ---------------------------------------------------------------------------------------------------------- safety + compat
def safety_body(app, root):
    games = app.compat_games()
    blocked = [g for g in games if g["blocked"]]
    rows = "".join(f'<tr><td>{esc(g["name"])}</td><td>{esc(", ".join(g["anticheat"]) or "—")}</td><td>{esc(g["status"])}</td>'
                   f'<td>{("막음(별도 동의 시 사용 가능)" if "공식 제한" in g["status"] else "막음(동의 시 사용 가능)") if g["blocked"] else "켤 수 있음(안내 후)"}</td></tr>' for g in games)
    more = ('<p class="more"><a href="compat.html">게임별 · 기능별 판단과 근거 자세히 보기</a></p>'
            '<p class="fine">구매하지 않아도 앱의 ‘호환성 검사’ 화면에서 이 PC의 사양과 설치된 게임으로 같은 판단을 볼 수 있어요.</p>')
    changes = [("게임 부스트 항목", "전원 계획, 게임 우선순위, 알림 · 업데이트 일시정지, Xbox 녹화, 게임 모드, GPU 지정, 네트워크 절전 같은 Windows 설정", "바꾸기 전 값을 저장해요. 게임 중에만 쓰는 항목은 게임이 끝나면, 나머지는 끄거나 ‘백업 · 되돌리기’ → ‘전체 되돌리기’로 돌아가요."),
               ("가상 메모리", "Windows 페이지 파일 크기", "‘RAM 확보’ 화면의 ‘원래대로’로 돌아가요."),
               ("오버클럭 · 전력 제한", "NVIDIA 그래픽카드의 전력 제한과 클럭", "앱이 켜져 있는 동안만 적용돼요. 끄거나, 앱을 끄거나, ‘동의 철회’를 누르면 공장 초기값으로 돌아가요."),
               ("PC 맞춤 추천", "고른 추천 항목", "적용 전에 백업하고 ‘추천 적용 되돌리기’로 돌려요."),
               ("자원 분배", "다른 프로그램의 우선순위, CPU 사용량 제한, GPU 지정", "끄거나 앱을 끄면 원래대로 돌아가요."),
               ("프레임 생성 · 업스케일", "게임 위에 띄우는 창(설정은 바꾸지 않아요)", "끄면 창이 사라지고 커서와 게임 프레임 제한이 원래대로 돌아가요.")]
    crow = "".join(f"<tr><td>{a}</td><td>{b}</td><td>{c}</td></tr>" for a, b, c in changes)
    return f'''{header("safety.html")}
<main id="main">{page_head("안전성 안내", "무엇을 바꾸고 어떻게 되돌리는지, 게임과 안티치트에 대해 어떻게 하는지 적었어요.")}
{notice_box(app.notice)}
<section class="sec" id="changes"><h2>SystemBoost가 바꾸는 것과 되돌리는 방법</h2>
<div class="tbl"><table><tr><th>기능</th><th>바꾸는 것</th><th>되돌리는 방법</th></tr>{crow}</table></div>
<p class="fine">앱을 지우기 전에 ‘백업 · 되돌리기’ → ‘전체 되돌리기’를 눌러 주세요. 관리자 권한으로 바꾼 설정은 앱을 지울 때 한 번 묻고 되돌리는데, 그때 ‘아니요’를 누르면 그대로 남아요.</p>
</section>
<section class="sec" id="anticheat"><h2>안티치트 정책</h2>
{ul(["SystemBoost는 게임 파일이나 메모리를 읽거나 바꾸지 않고, 게임에 코드를 넣지 않아요. 그래도 게임사나 안티치트가 화면 위에 뜨는 창이나 외부 프로그램을 어떻게 판단할지는 보장할 수 없어요.",
      "안티치트가 있는 게임에서는 시험하지 않았어요. 안티치트가 있는 게임과 경쟁 게임에서는 쓰지 않는 것을 권해요.",
      "보호 모드는 호환성 목록과 PC에서 찾은 안티치트로 프레임 생성 · 업스케일 · 화면 캡처 · FPS 표시 창 · FPS 측정 · 게임별 설정을 막아요. 이 막음은 설정으로 풀 수 없고, 사용자가 그 게임에 직접 동의해야만 켤 수 있어요. 게임사가 공식적으로 제한한 게임은 별도 동의가 필요해요.",
      "목록에 없는 게임이라도 안티치트가 없다는 뜻은 아니에요. 쓰기 전에 그 게임의 이용약관과 운영정책을 직접 확인하세요.",
      "게임 부스트는 Windows 설정만 바꾸고, 안티치트 프로그램의 우선순위나 설정은 건드리지 않아요."])}
</section>
<section class="sec" id="compat"><h2>게임 호환성</h2>
{blocked_note(app)}
<p class="lead2">앱에 든 호환성 목록 {app.compat["revision"]}판({app.compat["updated"]} 확인) 기준이에요. <b>목록의 게임 {len(games)}개 중 {len(blocked)}개는 프레임 생성과 업스케일이 막혀 있어요.</b> 이 게임들은 안티치트가 있고 게임사가 이런 도구를 공식적으로 허용한다고 확인되지 않았거나, 제한하고 있어요. 같은 이유로 화면 캡처, FPS 표시 창, FPS 측정, 게임별 설정도 막히고, 오버클럭은 게임이 실행 중인 동안 바꾸지 않아요. 온도 · CPU · GPU 모니터링과 Windows 최적화(게임과 안티치트 프로그램은 건드리지 않음)는 쓸 수 있어요.</p>
<div class="tbl"><table><tr><th>게임</th><th>안티치트</th><th>정책 상태</th><th>프레임 생성 · 업스케일</th></tr>{rows}</table></div>
{more}
<p class="fine">정책 상태는 확인한 날 기준이고 게임사 정책은 바뀔 수 있어요. 목록이 틀렸거나 게임이 잘못 막히면 앱의 ‘호환성 문제 신고’나 <a href="{DC}">공식 디스코드</a>로 알려 주세요.</p>
</section>
<section class="sec" id="oc-risk"><h2>오버클럭 위험</h2>
<p>오버클럭과 전력 제한 변경은 시스템 불안정, 게임 충돌, 발열 증가, 부품 수명 단축, 하드웨어 손상을 일으킬 수 있고, 제조사의 보증을 받지 못할 수도 있어요. 안내에 동의해야 켜지고, 켜고 쓰는 결정의 책임은 사용자 본인에게 있어요. 단, 판매자의 고의나 과실로 생긴 손해와 법이 보장하는 사용자의 권리는 예외예요. <a href="license.html#oc">사용권 계약 제6조의2</a></p>
</section>
<section class="sec" id="data"><h2>보내는 정보</h2>
<p>앱은 켤 때와 하루에 한 번쯤 판매자 서버에서 게임 호환성 목록과 기능 스위치(문제가 생긴 기능을 끄는 파일)를 받고, ★ 플랜 화면을 열면 판매 상태와 판매자 정보를 물어봐요. 무료 사용자도 같아요. 이때 IP 주소와 앱 버전이 서버(Cloudflare)에 보여요. 키, 게임 이름, PC 사양은 보내지 않아요.</p>
<p>측정 기록과 PC 맞춤 추천 결과는 이 PC에만 남아요. 키 확인, 결제, 회원 계정, 고객센터, 사용 통계(처음에는 꺼져 있음)에서 보내는 정보는 <a href="license.html#privacy">개인정보 처리 안내</a>에 모두 적었어요.</p>
</section>
</main>'''

# ---------------------------------------------------------------------------------------------------------- pricing
def pricing_body(app, s, refund):
    head = '<tr><th>기능</th><th>무료</th><th class="ph">프로</th><th class="uh">울트라</th><th class="bh">산업</th></tr>'
    def cell(v, cls):
        return f'<td class="n" aria-label="없음">—</td>' if v == "—" else f'<td class="{cls}">{esc(v)}</td>'
    body = "".join(f"<tr><td>{esc(f)}</td>{cell(a, '')}{cell(b, 'p')}{cell(c, 'u')}{cell(d, 'b')}</tr>" for f, a, b, c, d in app.plan_rows)
    names = {"premium": ("프로", "p"), "ultra": ("울트라", "u"), "biz": ("산업", "b")}
    btable = '<tr><th>플랜</th><th>5대 (연간)</th><th>10대 (연간)</th></tr>' + "".join(
        f'<tr><td class="{names[t][1]}">{names[t][0]}</td>' + "".join(
            f'<td>{won(app.bundles[t][n][0])} <span class="w">대당 {won(app.bundles[t][n][1])}</span>{buy(f"{SALE_TIERS[t]}_x{n}", f"{n}대 사기")}</td>' for n in (5, 10)) + "</tr>"
        for t in ("premium", "ultra", "biz"))
    return f'''{header("pricing.html")}
<main id="main">{page_head("가격 및 상품 비교", "무료 플랜으로 기본 기능을 계속 쓸 수 있어요. 유료 플랜에만 있는 기능은 구매 전에 써 볼 수 없어서, 무료로 내 PC에서 먼저 확인해 보세요.")}
<section class="sec" id="sale"><h2>지금 결제할 수 있나요?</h2>
<div class="state" id="sale-state" data-state="unknown" role="status" aria-live="polite"><b>{SALE_UNKNOWN[0]}</b><p>{SALE_UNKNOWN[1]}</p></div>
<p class="fine" id="sale-note" hidden></p>
<p class="fine">이 상태는 페이지를 열 때 판매자 서버에서 읽어요. 사기 버튼은 서버가 그 플랜을 지금 살 수 있다고 답할 때만 켜져요. 바뀐 소식은 <a href="{DC}">공식 디스코드</a>에 알려요.</p>
</section>
<section class="sec" id="plans"><h2>플랜과 가격</h2>
{blocked_note(app)}
<div class="tiers">{tiers_html(app, s, buttons=True)}</div>
<p class="swipe">표를 옆으로 밀면 울트라와 산업 플랜도 보여요.</p>
<div class="card tbl"><table>{head}{body}</table></div>
<p class="fine">오버클럭 / 전력 제한은 NVIDIA 그래픽카드만 돼요. 산업 키는 0.8.10 이상에서 써요. 이미 받은 프리미엄 키는 그대로 프로로 써요.</p>
</section>
<section class="sec" id="bundles"><h2>5대 · 10대 묶음 키</h2>
<div class="card tbl"><table class="bund">{btable}</table></div>
<p class="fine">같은 플랜의 연간 키 5개나 10개를 한 번에 사요. 키 하나에 PC 한 대이고, 회사 업무용 PC나 가족 PC처럼 구매자가 관리하는 PC에 써요. 판매자가 직접 확인하는 결제로만 팔고, 자동 결제와 할인 티켓은 없어요. 앱의 계좌이체 주문은 월간 · 연간 단일 플랜에만 있어요.</p>
</section>
<section class="sec" id="buy"><h2>사는 방법</h2>
<p class="lead2">결제는 이 사이트가 아니라 앱 안에서만 해요.</p>
<ol><li><a href="./#download">SystemBoost를 받아</a> 설치하고, ‘호환성 검사’에서 이 PC에서 쓸 수 있는 기능을 먼저 확인해요.</li><li>왼쪽 ‘★ 플랜’에서 플랜을 고르고, 열려 있는 결제 방법을 눌러요.</li><li>결제가 확인되면 키가 앱에 등록돼요. 직접 결제는 입금을 알린 때부터 24시간 안에 판매자가 확인해요.</li><li>계좌이체는 로그인한 뒤에 골라요. 앱이 알려 주는 계좌로 48시간 안에 안내한 금액 그대로, 안내한 입금자명 코드로 보내면 판매자가 확인하고 키를 보내요.</li></ol>
</section>
<section class="sec" id="pay"><h2>결제와 키</h2>
{ul(["결제가 확인되면 라이선스 키가 앱에 등록돼요. 키 하나는 PC 한 대에서 써요.",
      "직접 결제나 계좌이체로 산 키는 자동으로 결제되지 않아요. 기간이 끝나면 무료 플랜으로 돌아가요.",
      "계좌이체(판매자가 열어 둔 때만 앱에 보여요): ★ 플랜 화면에서 로그인하고 플랜과 계좌이체를 고르면, 입금할 계좌, 금액, 짧은 입금자명 코드, 48시간 기한을 알려 드려요. 그 금액을 그 입금자명으로 보내면 판매자가 확인하고, 키가 앱과 회원 계정에 들어와요.",
      "카드 정기구독(지금은 열려 있지 않아요. 열리면 맨 위의 판매 상태에 나와요): 해지할 때까지 기간마다 자동으로 결제되고 키도 자동으로 연장돼요. 해지하면 다음 결제가 멈추고, 이미 결제한 기간까지 쓴 뒤 무료 플랜으로 돌아가요.",
      "추천 코드나 초대 코드는 ★ 플랜 화면과 계정 메뉴에서 넣어요. 초대 보상인 할인 티켓은 직접 결제에만 쓸 수 있어요."])}
</section>
<section class="sec" id="refund"><h2>환불 정책</h2>
<p class="lead2">사용권 계약 제9조와 제9조의2를 요약했어요. 요약과 계약이 다르면 구매자에게 유리한 쪽을 따르고, 법령이 더 유리하면 법령을 따라요.</p>
{refund}
<p>계좌이체로 산 키를 환불할 때는 돈을 돌려받을 계좌를 여쭤봐요. 환불을 요청할 때만 묻고, 환불이 끝나면 지워요.</p>
<p>청약철회와 환불 문의: 앱의 고객센터, 또는 <a href="{DC}">공식 디스코드</a> #help. 키 전체를 공개 채널에 올리지 마세요.</p>
</section>
{seller_section()}
</main>'''

# ---------------------------------------------------------------------------------------------------------- changelog
def changelog_body(app):
    out, ids = [], []
    open_list = False
    for line in app.notes.split("\n"):
        t = line.rstrip()
        if open_list and not t.startswith("- "): out.append("</ul>"); open_list = False
        if not t: continue
        inline = lambda x: re.sub(r"`([^`]+)`", r"<code>\1</code>", re.sub(r"\*\*([^*]+)\*\*", r"<b>\1</b>", esc(x)))
        if t.startswith("## "):
            m = re.search(r"(\d+)\.(\d+)\.(\d+)", t)
            id_ = "v" + "-".join(m.groups()) if m else f"r{len(ids)}"
            ids.append((id_, t[3:]))
            out.append(f'<h2 id="{id_}" class="rel">{esc(t[3:])}</h2>')
        elif t.startswith("### "): out.append(f"<h3>{esc(t[4:])}</h3>")
        elif t.startswith("- "):
            if not open_list: out.append("<ul>"); open_list = True
            out.append(f"<li>{inline(t[2:])}</li>")
        else: out.append(f"<p>{inline(t)}</p>")
    if open_list: out.append("</ul>")
    toc = "".join(f'<a href="#{i}">{esc(t)}</a>' for i, t in ids)
    return f'''{header("changelog.html")}
<main id="main">{page_head("업데이트 내역", "앱의 업데이트 화면과 GitHub 릴리스에 나오는 바뀐 점과 같은 내용이에요.")}
<nav class="toc2" aria-label="버전 목록">{toc}</nav>
<div class="notes">{"".join(out)}</div>
<p class="fine">{esc(ids[-1][1]) if ids else "이 목록"} 이전의 내역과 설치 파일은 <a href="{REL}">GitHub Releases</a>에 있어요. 앱은 새 버전을 자동으로 받아 두고, 끌 때 적용해요.</p>
</main>'''

# ---------------------------------------------------------------------------------------------------------- support
FAQ = [
    ("무료로 쓸 수 있나요?", "네. 키 없이 프레임 생성 2배, 업스케일, 게임 부스트, 모니터링, 측정 도구를 계속 쓸 수 있어요. 유료 플랜은 배수와 추가 기능을 열어요."),
    ("게임 FPS가 올라가나요?", "프레임 생성은 화면에 보여 주는 프레임을 늘리는 기능이고, 게임 자체의 FPS를 올리지는 않아요. 실제 게임에서 원래 화면보다 나은지는 아직 공개한 측정이 없어요. 무료로 내 PC에서 먼저 재 보세요."),
    ("계정이 정지될 수 있나요?", "그럴 수 있어요. 게임사나 안티치트가 외부 프로그램을 어떻게 판단할지는 보장할 수 없어요. 안티치트가 있는 게임과 경쟁 게임에서는 쓰지 않는 것을 권하고, 앱은 목록에 있는 안티치트 게임에서 프레임 생성과 업스케일을 막아요."),
    ("왜 이 게임에서 프레임 생성이 안 켜지나요?", "보호 모드가 안티치트를 찾았거나, 호환성 목록이 막아 둔 게임이거나, 어떤 게임인지 확인하지 못한 경우예요. 이유는 앱의 프레임 생성 화면에 나와요. 이 막음은 설정으로 풀 수 없지만, 그 화면에서 그 게임에 직접 동의하면 사용자의 책임으로 켤 수 있어요. 동의하면 계정 조치를 받을 수 있다는 점을 꼭 읽어 주세요."),
    ("어떤 그래픽카드에서 되나요?", "DirectX 11을 지원하는 NVIDIA · AMD · Intel 그래픽용으로 만들었고, 실기기 시험은 아직 NVIDIA뿐이에요. 오버클럭 · 전력 제한과 드라이버 게임 프로필은 NVIDIA만 돼요."),
    ("바꾼 설정을 원래대로 돌릴 수 있나요?", "네. 바꾸기 전 값을 저장해 두고, ‘백업 · 되돌리기’ → ‘전체 되돌리기’로 한 번에 돌려요. 앱을 지우기 전에도 눌러 주세요."),
    ("‘Windows의 PC 보호’ 창이 떠요.", "아직 코드 서명 전이라 처음 한 번 떠요. 이 사이트나 GitHub Releases에서 받은 파일이면 ‘추가 정보 → 실행’을 누르세요."),
    ("결제는 어떻게 하나요?", "앱의 ★ 플랜 화면에서만 해요. 지금 살 수 있는 플랜과 결제 방법은 요금제 페이지 맨 위와 앱의 ★ 플랜 화면에 나와요. 열려 있지 않은 결제는 버튼이 꺼져 있어요. 계좌이체는 앱에서 로그인한 뒤에 고를 수 있고, 입금할 계좌와 금액, 입금자명 코드는 앱이 알려 드려요."),
    ("환불받을 수 있나요?", "네. 키를 받은 날부터 7일 안에 청약을 철회하면, 키를 이미 썼더라도 낸 돈을 모두 돌려드려요. 판매자가 구매할 때 쓸 수 있던 기능이나 게임을 나중에 막거나 없애면, 바뀐 날부터 30일 안에 요청해 지금 이용 기간에 낸 돈을 모두 돌려받을 수 있어요. 자세한 내용은 환불 정책에 있어요."),
    ("인터넷 없이 쓸 수 있나요?", "무료 플랜 기능은 인터넷 없이 써요. 키 확인, 결제, 고객센터, 업데이트 확인에는 인터넷이 필요해요."),
    ("macOS에서 쓸 수 있나요?", "아니요. 지금은 Windows용만 출시하고 판매해요."),
    ("어떤 정보를 보내나요?", "무료로 쓰고 사용 통계(처음에는 꺼져 있음)를 켜지 않아도, 앱은 켤 때와 하루에 한 번쯤 판매자 서버에서 게임 호환성 목록과 기능 스위치를 받아요. ★ 플랜 화면을 열면 판매 상태와 판매자 정보도 물어봐요. 이때 IP 주소와 앱 버전이 서버(Cloudflare)에 보여요. 업데이트는 GitHub에서 확인해요. 키, 결제, 계정, 고객센터를 쓸 때 보내는 정보는 개인정보 처리 안내에 모두 적었어요."),
]
FAQ_LINKS = {"결제는 어떻게 하나요?": "pricing.html#sale", "환불받을 수 있나요?": "pricing.html#refund", "어떤 정보를 보내나요?": "license.html#privacy",
             "왜 이 게임에서 프레임 생성이 안 켜지나요?": "safety.html#compat", "어떤 그래픽카드에서 되나요?": "tech.html#hardware"}

def support_body():
    faq = "".join(f'<details><summary>{q}</summary><p>{a}' + (f' <a href="{FAQ_LINKS[q]}">자세히</a>' if q in FAQ_LINKS else "") + "</p></details>" for q, a in FAQ)
    services = [("다운로드 · 업데이트 파일", "GitHub Releases", "받을 수 없으면 잠시 뒤 다시 받아 주세요. 앱은 계속 쓸 수 있어요."),
                ("업데이트 확인", "GitHub", "확인에 실패해도 지금 버전은 그대로 써요."),
                ("키 확인 · 결제 · 계정 · 고객센터", "판매자 서버(Cloudflare)", "서버에 닿지 않으면 키 확인을 나중에 다시 해요. 고객센터 글은 공식 디스코드로 보내 주세요."),
                ("이 사이트", "GitHub Pages", "열리지 않으면 GitHub Releases에서 직접 받을 수 있어요.")]
    srows = "".join(f"<tr><td>{a}</td><td>{b}</td><td>{c}</td></tr>" for a, b, c in services)
    return f'''{header("support.html")}
<main id="main">{page_head("고객지원", "문의, 버그 신고, 기능 건의는 공식 디스코드와 앱의 고객센터에서 받아요.")}
<section class="sec" id="contact"><h2>문의하는 곳</h2>
<div class="two">
<div class="card"><h3>공식 디스코드</h3><p>공지, 업데이트 소식, 도움말, 버그 신고, 기능 건의를 받아요. 라이선스 · 결제 · 환불 · 개인정보 문의는 #help에 남겨 주세요.</p><p><a class="btn dcb" href="{DC}">디스코드 참여하기</a></p></div>
<div class="card"><h3>앱의 고객센터</h3><p>앱 왼쪽의 ‘고객센터’에서 문의를 남기면 답이 앱에 와요. ‘앱 정보 함께 보내기’를 고르면 앱 버전, Windows 버전, 그래픽카드 이름을 함께 보내요(선택).</p></div>
</div>
{ul(["운영진은 디스코드 DM으로 먼저 연락하지 않아요. DM으로 키나 결제를 요구하면 응하지 마세요.", "키 전체를 공개 채널에 올리지 마세요.", "계좌이체로 보낼 계좌, 금액, 입금자명 코드는 앱의 ★ 플랜 화면에서만 알려 드려요. 디스코드나 DM에서 다른 계좌로 보내라고 하면 보내지 마세요.", "판매자 정보는 <a href=\"#seller-info\">이 페이지 아래</a>에 있어요."])}
</section>
<section class="sec" id="faq"><h2>자주 묻는 질문</h2><div class="faq">{faq}</div></section>
{seller_section()}
<section class="sec" id="status"><h2>서비스 상태</h2>
<p class="lead2">SystemBoost는 실시간 상태 페이지를 따로 운영하지 않아요. 아래 서비스에 문제가 생기면 <a href="{DC}">공식 디스코드</a>의 공지 채널에 알려요. 프레임 생성, 게임 부스트, 모니터링은 PC 안에서 동작해서 서버 상태와 관계없이 써요.</p>
<div class="tbl"><table><tr><th>서비스</th><th>운영</th><th>문제가 생기면</th></tr>{srows}</table></div>
</section>
</main>'''
