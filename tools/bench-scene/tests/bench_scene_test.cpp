// Test scene logic without a window or a GPU: the command line, the frame timeline (no drift, missed slots counted),
// the scene clock and the exit line. Exit code 1 when a check fails.
//   g++ -std=c++20 -I tools/bench-scene/src tools/bench-scene/tests/bench_scene_test.cpp   (or CMake SB_BENCH_TESTS)
#include <cmath>
#include <cstdio>
#include <string>
#include <vector>

#include "BenchScene.h"

static int g_fail = 0, g_pass = 0;

static void Check(bool ok, const char* what) {
    if (ok) { ++g_pass; return; }
    ++g_fail;
    std::printf("FAIL  %s\n", what);
}

static bench::Options P(std::vector<std::string> a) { return bench::Parse(a); }

int main() {
    // defaults
    auto d = P({});
    Check(d.error.empty() && d.fps == 60 && d.width == 1920 && d.height == 1080, "defaults 1080p60");
    Check(d.mode == bench::WindowMode::Windowed && d.load == bench::Load::Medium, "default windowed medium");

    // the five offered rates and the three resolutions
    for (int f : bench::kFpsChoices) Check(P({"--fps", std::to_string(f)}).fps == f, "fps choice");
    auto q = P({"--res", "1440p"});
    Check(q.width == 2560 && q.height == 1440, "1440p");
    auto k = P({"--res", "4k", "--mode", "borderless", "--load", "heavy"});
    Check(k.width == 3840 && k.height == 2160 && k.mode == bench::WindowMode::Borderless && k.load == bench::Load::Heavy, "4k borderless heavy");
    auto x = P({"--res", "1920x1080"});
    Check(x.width == 1920 && x.height == 1080 && x.error.empty(), "WxH");
    auto u = P({"--res", "2560\xC3\x97" "1440"});
    Check(u.width == 2560 && u.height == 1440 && u.error.empty(), "W×H in UTF-8");

    // bad input is an error, never a silent default
    Check(!P({"--fps", "0"}).error.empty(), "fps 0");
    Check(!P({"--fps", "59.94"}).error.empty(), "fps not whole");
    Check(!P({"--fps", "abc"}).error.empty(), "fps text");
    Check(!P({"--res", "100x100"}).error.empty(), "res too small");
    Check(!P({"--res", "1920x"}).error.empty(), "res half");
    Check(!P({"--mode", "fullscreen"}).error.empty(), "exclusive fullscreen is not offered");
    Check(!P({"--load", "ultra"}).error.empty(), "load");
    Check(!P({"--seconds", "-1"}).error.empty(), "seconds");
    Check(!P({"--frames", "1.5"}).error.empty(), "frames");
    Check(!P({"--bogus", "1"}).error.empty(), "unknown option");
    Check(!P({"--fps"}).error.empty(), "missing value");
    Check(P({"--help"}).help, "help");
    auto lim = P({"--seconds", "2.5", "--frames", "120", "--cut", "3", "--log", "a b.csv"});
    Check(lim.error.empty() && lim.seconds == 2.5 && lim.frames == 120 && lim.cutSeconds == 3 && lim.log == "a b.csv", "limits");

    // done: frames or seconds, whichever first
    Check(!bench::Done(lim, 119, 1.0) && bench::Done(lim, 120, 1.0) && bench::Done(lim, 5, 2.5), "done");
    Check(!bench::Done(d, 1000000, 1e6), "no limit runs until closed");

    // timeline: exact deadlines, no drift after many frames
    bench::Timeline t(100.0, 60);
    double now = 100.0;
    long long slots = 0;
    for (int i = 0; i < 6000; ++i) {
        now = std::max(now, t.Due(t.next));   // a PC that is always on time
        const long long s = t.Take(now);
        Check(s == slots, "slot in order");
        ++slots;
    }
    Check(t.missed == 0, "no missed slots on time");
    Check(std::fabs(t.Due(6000) - 200.0) < 1e-9, "slot 6000 at exactly +100 s");

    // a PC that falls 3.5 frames behind skips the slots that passed and counts them
    bench::Timeline m(0.0, 60);
    m.Take(0.0);                           // slot 0
    const long long late = m.Take(4.5 / 60);   // slots 1..3 passed; slot 4 is current
    Check(late == 4 && m.missed == 3, "missed slots counted, scene keeps its clock");
    Check(m.WaitFor(4.5 / 60) > 0, "waits for slot 5");
    // a little late (less than a frame) is not missed
    bench::Timeline s(0.0, 30);
    s.Take(0.0);
    Check(s.Take(1.0 / 30 + 0.01) == 1 && s.missed == 0, "slightly late is not missed");

    // scene clock: the same slot is the same picture everywhere
    Check(bench::SceneTime(90, 30) == 3.0, "scene time");
    Check(bench::SceneIndex(0, 60, 5) == 0 && bench::SceneIndex(299, 60, 5) == 0 && bench::SceneIndex(300, 60, 5) == 1, "cut every 5 s");
    Check(bench::SceneIndex(1200, 60, 5) == 0, "four scenes then again");
    Check(bench::SceneIndex(10, 45, 1) == 0 && bench::SceneIndex(45, 45, 1) == 1, "cut at 45 fps");

    // summary and the exit line
    auto g = bench::Summarize({16.0, 17.0, 18.0, 100.0});
    Check(g.count == 4 && std::fabs(g.medianMs - 17.5) < 1e-9 && g.maxMs == 100.0, "gap summary");
    Check(bench::Summarize({}).count == 0, "empty summary");
    const std::string j = bench::ExitJson(d, 600, 2, 10.0, bench::Summarize(std::vector<double>(599, 1000.0 / 60)), "seconds");
    Check(j.find("\"frames\":600") != std::string::npos && j.find("\"avgFps\":60.00") != std::string::npos &&
          j.find("\"missed\":2") != std::string::npos && j.find("\"end\":\"seconds\"") != std::string::npos, "exit json");
    Check(j.front() == '{' && j.back() == '}', "one JSON object");
    Check(bench::TitleUtf8(k).rfind("SystemBoost \xED\x85\x8C\xEC\x8A\xA4\xED\x8A\xB8 \xEC\x9E\xA5\xEB\xA9\xB4 3840x2160", 0) == 0, "title prefix the app recognises");
    Check(bench::LoadIterations(bench::Load::Light) < bench::LoadIterations(bench::Load::Medium) &&
          bench::LoadIterations(bench::Load::Medium) < bench::LoadIterations(bench::Load::Heavy), "load grows");

    std::printf("%d passed, %d failed\n", g_pass, g_fail);
    return g_fail == 0 ? 0 : 1;
}
