# Self-test of site_checks.py: each check must stop a bad page and pass a good one.
#   python -X utf8 -I src/test_checks.py
import os, sys, tempfile
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import site_checks as C

N = {"title": "제목", "game": "게임 문구예요.", "fact": "사실 문구예요."}
passed = failed = 0

def expect(fails, fn, *a):
    global passed, failed
    try: fn(*a); ok = not fails
    except SystemExit: ok = fails
    if ok: passed += 1
    else: failed += 1; print("FAIL", fn.__name__, a[:2])

root = tempfile.mkdtemp()
os.makedirs(os.path.join(root, "data", "measurements"))
open(os.path.join(root, "data", "measurements", "m1.json"), "w").close()

expect(False, C.check_forbidden, "p", "<p>무료로 먼저 확인해 보세요.</p>")
for bad in ("100% 안전해요", "계정 정지 위험 없음", "모든 게임 지원", "무조건 FPS 향상", "안티치트에 안전", "정지되지 않아요", "측정 결과 준비 중"):
    expect(True, C.check_forbidden, "p", f"<p>{bad}</p>")
expect(False, C.check_perf, "p", "<p>프레임 생성 2배부터 8배, 1% · 0.1% 저점</p>", root)
expect(False, C.check_perf, "p", "<td>11.0</td><td>FPS 표시</td>", root)
for bad in ("<p>평균 120 fps</p>", "<p>지연 8ms</p>", "<p>FPS 30% 향상</p>", "<p>2배 빨라져요</p>"):
    expect(True, C.check_perf, "p", bad, root)
expect(False, C.check_perf, "p", '<span data-src="data/measurements/m1.json">평균 120 fps</span>', root)
expect(True, C.check_perf, "p", '<span data-src="data/measurements/none.json">평균 120 fps</span>', root)
expect(False, C.check_prices, "p", "<p>₩2,900 / 월, ₩0</p>", {0, 2900})
expect(True, C.check_prices, "p", "<p>₩3,900 / 월</p>", {0, 2900})
expect(True, C.check_prices, "p", "<p>14,000원</p>", {0, 2900})
good = f'<div class="gw"><b>{N["title"]}</b><p>{N["game"]}</p><p>{N["fact"]}</p></div>'
expect(False, C.check_notice, "p", good, N)
expect(True, C.check_notice, "p", good.replace("게임 문구", "다른 문구"), N)
expect(False, C.check_links, {"a.html": '<a href="b.html#x">', "b.html": '<h2 id="x">'}, root)
expect(True, C.check_links, {"a.html": '<a href="b.html#y">', "b.html": '<h2 id="x">'}, root)
expect(True, C.check_links, {"a.html": '<a href="c.html">'}, root)
ok_pages = {"pricing.html": '<div data-note="blocked"><a href="safety.html#compat">목록</a></div><div class="tp">₩0</div><section id="seller-info"></section>',
            "support.html": '<section id="seller-info"></section>', "license.html": '<p>고의 또는 중대한 과실</p><div class="revbox">x</div>'}
expect(False, C.check_buyer, ok_pages)
expect(True, C.check_buyer, {**ok_pages, "pricing.html": '<div class="tp">₩0</div><div data-note="blocked"><a href="safety.html#compat">목록</a></div><section id="seller-info"></section>'})
expect(True, C.check_buyer, {**ok_pages, "support.html": ""})
for bad in ("기능을 쓰면 철회가 제한될 수 있어요", "카드 구독은 2026년 12월 8일부터 열려요", "묶음 키 (2026년 12월 9일부터)", "묶음 키는 그날부터 팔아요", "입력 지연이 조금 늘어요", "SystemBoost의 고의 또는 중대한 과실"):
    expect(True, C.check_buyer, {**ok_pages, "index.html": f"<p>{bad}</p>"})
expect(True, C.check_buyer, {**ok_pages, "license.html": '<div class="revbox">카드 구독도 그날부터 팔아요</div>'})
U = "판매 상태를 확인하지 못했어요"
js = "<script>AbortController " + " ".join(C.SALE_STATES) + "</script>"
sale = f'<div class="state" id="sale-state" data-state="unknown" role="status"><b>{U}</b><p>x</p></div><button type="button" class="buy" data-buy="yearly" disabled>사기</button>' + js
expect(False, C.check_sale, "p", sale, U)
expect(True, C.check_sale, "p", sale.replace(" disabled", ""), U)
expect(True, C.check_sale, "p", sale.replace(" disabled", ' data-note="disabled"'), U)
expect(True, C.check_sale, "p", sale.replace('data-state="unknown"', 'data-state="manual"'), U)
expect(True, C.check_sale, "p", sale.replace(U, "수동 결제 가능"), U)
expect(True, C.check_sale, "p", sale + "<p>지금 카드 결제 가능</p>", U)
expect(True, C.check_sale, "p", sale.replace("점검 중", ""), U)
expect(True, C.check_sale, "p", sale.replace(js, ""), U)
expect(True, C.check_sale, "p", "<p>버튼 없음</p>", U)
# the page as it is committed
PRICING = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "pricing.html")
built = open(PRICING, encoding="utf-8").read()
expect(False, C.check_sale, "pricing.html", built, U)
expect(True, C.check_sale, "pricing.html", built.replace('data-buy="yearly" disabled', 'data-buy="yearly"'), U)
# The safety page's count follows the app's rules for list format 2 (app_facts.compat_games), as compat.html does.
from app_facts import App
def facts(games, emergency=()):
    a = App.__new__(App)
    a.compat = {"statusCodes": {"unknown": "정책 미확인", "allowed": "공식 허용 확인"}, "antiCheats": [{"id": "eac", "name": "EAC"}],
                "games": games, "emergency": list(emergency)}
    return a
def blocked(game, emergency=(), today="2026-12-10"):
    return facts([dict({"id": "g", "name": "G", "status": "unknown", "antiCheat": ["eac"]}, **game)], emergency).compat_games(today)[0]["blocked"]
def expect_eq(a, b, what):
    global passed, failed
    if a == b: passed += 1
    else: failed += 1; print("FAIL", what, a, b)
expect_eq(blocked({"protected": True}), True, "protected, no allowance")
expect_eq(blocked({"protected": False}), False, "no anti-cheat")
expect_eq(blocked({"protected": True, "validUntil": "2027-03-10", "features": {"frameGeneration": {"status": "allowed"}}}), False, "official allowance")
expect_eq(blocked({"protected": True, "validUntil": "2026-01-01", "features": {"frameGeneration": {"status": "allowed"}}}), True, "allowance run out")
expect_eq(blocked({"protected": False, "features": {"frameGeneration": "restricted"}}), True, "feature restricted")
expect_eq(blocked({"protected": False, "status": "notRecommended"}), True, "game not recommended")
expect_eq(blocked({"protected": False}, emergency=[{"game": "*", "feature": "frameGeneration"}]), True, "emergency block")
print(f"site checks: {passed} passed, {failed} failed")
sys.exit(1 if failed else 0)
