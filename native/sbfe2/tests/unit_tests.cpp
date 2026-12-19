// Unit tests of the pure modules. No GPU, no window.
// The RULE cases fail when one of the engine's design rules is broken:
//   1 generation is the user's: no rate, load or time switches it on or off or changes the multiplier
//   2 every consecutive pair is planned alike, whatever its interval
//   3 output order and spacing come from arrival intervals only; nothing is picked or dropped
#include "../src/control/CostController.h"
#include "../src/core/Modes.h"
#include "../src/core/PairSequencer.h"
#include "../src/live/Options.h"
#include "../src/live/Protocol.h"
#include "../src/pacing/OutputScheduler.h"
#include <cmath>
#include <cstdio>
#include <functional>
#include <string>
#include <type_traits>
#include <vector>

using namespace sbfe2;

static int gPass = 0, gFail = 0, gCases = 0;
static std::string gCase;
#define CHECK(cond)                                                                      \
    do {                                                                                 \
        if (cond) ++gPass;                                                               \
        else { ++gFail; std::printf("FAIL [%s] %s:%d  %s\n", gCase.c_str(), __FILE__, __LINE__, #cond); } \
    } while (0)
#define NEAR(a, b, eps) CHECK(std::abs(double(a) - double(b)) <= (eps))

static void Case(const char* name, const std::function<void()>& f) { gCase = name; ++gCases; f(); }

// What the planner and the scheduler can know: an arrival count, arrival times, a completion time.
// A picture statistic, a refresh rate or a display time would need another signature.
static_assert(std::is_same_v<decltype(&PairSequencer::OnArrival), PairPlan (PairSequencer::*)(int)>);
static_assert(std::is_same_v<decltype(&OutputScheduler::OnArrival), void (OutputScheduler::*)(double)>);
static_assert(std::is_same_v<decltype(&OutputScheduler::Submit), void (OutputScheduler::*)(std::vector<OutputEntry>, double)>);
static_assert(std::is_same_v<decltype(&OutputScheduler::Next), std::optional<OutputEntry> (OutputScheduler::*)(double)>);
static_assert(std::is_same_v<decltype(&CostController::OnBatch), CostAction (CostController::*)(double, double, double)>);

// ------------------------------------------------------------------ the real modules driven by a clock
struct Shown { uint64_t seq; int index, multiplier; float phase; double at; };
struct Sim {
    UserMultiplier mult;
    CostController cost;
    PairSequencer seq;
    OutputScheduler queue;
    std::vector<Shown> shown;
    std::vector<size_t> batchSizes;
    int steps = 0, slow = 0;

    // intervals: gaps between source frames; gpuMs: measured batch time, per frame
    void Run(int mode, const std::vector<double>& intervals, const std::function<double(int)>& gpuMs, double polls = 0.0005) {
        mult.Set(mode);
        cost.UserStart(Mode::Balanced, 0);
        double arrival = 1, now = 1;
        for (size_t n = 0; n <= intervals.size(); ++n) {
            if (n > 0) arrival += intervals[n - 1];
            const double ms = gpuMs(int(n)), ready = std::max(arrival + ms / 1000, lastReady_);
            lastReady_ = ready;
            while (now < ready) { now += polls; Drain(now); }
            const PairPlan p = seq.OnArrival(mult.Value());
            std::vector<OutputEntry> b;
            for (size_t k = 0; k < p.phases.size(); ++k) b.push_back({p.curSeq, int(k) + 1, mult.Value(), p.phases[k], false});
            b.push_back({p.curSeq, mult.Value(), mult.Value(), 1.f, true});
            batchSizes.push_back(b.size());
            queue.OnArrival(arrival);
            queue.Submit(b, ready);
            const CostAction a = cost.OnBatch(ready, ms, queue.SourceInterval());
            steps += a == CostAction::StepDown;
            slow += a == CostAction::TooSlow;
        }
        for (int i = 0; i < 4000 && queue.Pending() > 0; ++i) { now += polls; Drain(now); }
    }
    void Drain(double now) { while (auto e = queue.Next(now)) shown.push_back({e->seq, e->index, e->multiplier, e->phase, now}); }
    double lastReady_ = 0;
};

// Every pair complete, every frame out, in order, at the fixed phases.
static void CheckWhole(const Sim& s, size_t frames, int M) {
    CHECK(s.batchSizes.size() == frames);
    for (size_t i = 0; i < s.batchSizes.size(); ++i) CHECK(s.batchSizes[i] == (i == 0 ? 1u : size_t(M)));
    CHECK(s.shown.size() == 1 + (frames - 1) * size_t(M));
    CHECK(s.queue.Submitted() == s.queue.Shown());
    size_t i = 0;
    bool ok = true;
    for (size_t n = 0; n < frames; ++n)
        for (int k = n == 0 ? M : 1; k <= M && i < s.shown.size(); ++k, ++i) {
            ok = ok && s.shown[i].seq == n && s.shown[i].index == k && std::abs(s.shown[i].phase - float(k) / float(M)) < 1e-6f;
            ok = ok && (i == 0 || s.shown[i].at >= s.shown[i - 1].at);
        }
    CHECK(ok);
}

static std::vector<double> Steady(double fps, int n) { return std::vector<double>(size_t(n), 1 / fps); }
static std::vector<double> Join(std::vector<std::vector<double>> v) {
    std::vector<double> o;
    for (auto& x : v) o.insert(o.end(), x.begin(), x.end());
    return o;
}
static double Wobble(int n) { return std::fmod(std::abs(std::sin(n * 12.9898) * 43758.5453), 1.0); }
static std::vector<double> Irregular(double fps, int n, double amount) {
    std::vector<double> v;
    for (int i = 0; i < n; ++i) v.push_back((1 + amount * (2 * Wobble(i) - 1)) / fps);
    return v;
}
static const auto kFast = [](int) { return 2.0; };

// ------------------------------------------------------------------ cases
static void Phases() {
    Case("fixed phases k/M", [] {
        for (int m : kMultipliers) {
            const auto p = FixedPhases(m);
            CHECK(p.size() == size_t(m - 1));
            for (int k = 1; k < m; ++k) NEAR(p[size_t(k) - 1], double(k) / m, 1e-6);
        }
        CHECK(FixedPhases(1).empty());
        CHECK(FixedPhases(0).empty());
    });
}

static void RuleCases() {
    struct Pattern { const char* name; std::vector<double> gaps; };
    const std::vector<Pattern> patterns = {
        {"steady 60", Steady(60, 240)},
        {"steady 143 (next to a 144 Hz refresh)", Steady(143, 400)},
        {"steady 200 (above the refresh)", Steady(200, 400)},
        {"steady 12", Steady(12, 60)},
        {"falls 144 to 60", Join({Steady(144, 300), Steady(60, 200)})},
        {"falls 60 to 20 and comes back", Join({Steady(60, 200), Steady(20, 80), Steady(60, 200)})},
        {"rises 30 to 160", Join({Steady(30, 100), Steady(160, 500)})},
        {"crosses any threshold slowly", [] { std::vector<double> v; for (int i = 0; i < 600; ++i) v.push_back(1 / (90 + 70 * std::sin(i * 0.02))); return v; }()},
        {"irregular 30 %", Irregular(60, 300, 0.3)},
        {"hitches", [] { auto v = Steady(60, 300); for (size_t i = 10; i < v.size(); i += 23) v[i] *= 2.2; return v; }()},
        {"pauses of 0.5 s and 5 s", Join({Steady(60, 90), {0.5}, Steady(60, 90), {5.0}, Steady(60, 90)})},
        {"two frames at one instant", Join({Steady(60, 50), {0.0}, Steady(60, 50)})},
    };
    for (const auto& p : patterns)
        for (int M : {2, 3, 4, 8})
            Case((std::string("RULE 1-3: every pair whole, ") + p.name + ", x" + std::to_string(M)).c_str(), [&] {
                Sim s;
                s.Run(M, p.gaps, kFast);
                CheckWhole(s, p.gaps.size() + 1, M);
                CHECK(s.steps == 0);
                CHECK(s.slow == 0);
                CHECK(s.mult.Value() == M);
            });
    Case("RULE 1: auto is not a choice of the engine", [] {
        for (double fps : {15.0, 47.0, 90.0, 143.0, 300.0}) {
            Sim s;
            s.Run(0, Steady(fps, 200), kFast);
            CheckWhole(s, 201, UserMultiplier::kDefault);
        }
        UserMultiplier m;
        m.Set(0); CHECK(m.Value() == 2);
        m.Set(4); CHECK(m.Value() == 4);
        m.Set(0); CHECK(m.Value() == 4);        // the last one the user chose
        m.Set(1); CHECK(m.Off()); CHECK(m.Value() == 1);
        m.Set(0); CHECK(!m.Off()); CHECK(m.Value() == 4);
    });
    Case("RULE 1: overload lowers the cost, reports once, keeps generating", [] {
        Sim s;
        s.Run(4, Steady(60, 1500), [](int) { return 16.0; });
        CheckWhole(s, 1501, 4);
        CHECK(s.steps == 2);                     // balanced -> performance -> low
        CHECK(s.slow == 1);
        CHECK(s.cost.Current() == Mode::Light);
    });
    Case("RULE 1: a rate drop never changes the cost, and never raises it again", [] {
        CostController c;
        c.UserStart(Mode::Quality, 0);
        double t = 2;
        for (int i = 0; i < 600; ++i) { t += 1 / 60.0; CHECK(c.OnBatch(t, 12.0, 1 / 60.0) == CostAction::None); }
        for (int i = 0; i < 600; ++i) { t += 1 / 20.0; CHECK(c.OnBatch(t, 12.0, 1 / 20.0) == CostAction::None); }
        for (int i = 0; i < 600; ++i) { t += 1 / 60.0; c.OnBatch(t, 16.0, 1 / 60.0); }
        const Mode low = c.Current();
        CHECK(low < Mode::Quality);
        for (int i = 0; i < 6000; ++i) { t += 1 / 60.0; CHECK(c.OnBatch(t, 0.1, 1 / 20.0) == CostAction::None); }
        CHECK(c.Current() == low);
        c.UserStart(Mode::Quality, t);           // only the user
        CHECK(c.Current() == Mode::Quality);
    });
    Case("short spikes are not an overload", [] {
        CostController c;
        c.UserStart(Mode::Balanced, 0);
        for (int i = 0; i < 2000; ++i) CHECK(c.OnBatch(2 + i / 60.0, i % 60 < 50 ? 30.0 : 2.0, 1 / 60.0) == CostAction::None);
    });
    Case("RULE 2: a pair is always the two newest frames", [] {
        PairSequencer s;
        CHECK(!s.OnArrival(3).pair);
        for (uint64_t n = 1; n < 500; ++n) {
            const auto p = s.OnArrival(3);
            CHECK(p.pair && p.curSeq == n && p.prevSeq == n - 1 && p.phases.size() == 2);
        }
    });
    Case("RULE 3: a stalled display gets every frame, in order", [] {
        OutputScheduler q;
        double t = 1;
        for (uint64_t n = 0; n < 12; ++n) {      // nobody asks for 200 ms
            q.OnArrival(t);
            std::vector<OutputEntry> b;
            for (int k = 1; k <= 4; ++k) b.push_back({n, k, 4, float(k) / 4, k == 4});
            q.Submit(b, t + 0.002);
            t += 1 / 60.0;
        }
        int seen = 0;
        while (auto e = q.Next(t + 1)) { CHECK(e->seq == uint64_t(seen / 4) && e->index == seen % 4 + 1); ++seen; }
        CHECK(seen == 48);
    });
}

static std::vector<double> Gaps(const Sim& s, size_t from) {
    std::vector<double> g;
    for (size_t i = from; i < s.shown.size(); ++i) g.push_back((s.shown[i].at - s.shown[i - 1].at) * 1000);
    return g;
}
static double Spread(const std::vector<double>& g) {
    double m = 0, v = 0;
    for (double x : g) m += x;
    m /= double(g.size());
    for (double x : g) v += (x - m) * (x - m);
    return std::sqrt(v / double(g.size()));
}

// A captured window's frames: the game renders every 1/fps s, the capture hands each frame over
// at the desktop's next refresh tick.
static std::vector<double> TickArrivals(double fps, double hz, int n) {
    std::vector<double> t;
    for (int i = 0; i < n; ++i) t.push_back(std::ceil((1.0 + 0.0021 + i / fps) * hz) / hz);
    return t;
}
static std::vector<double> Gaps(const std::vector<double>& times) {
    std::vector<double> g;
    for (size_t i = 1; i < times.size(); ++i) g.push_back(times[i] - times[i - 1]);
    return g;
}

static void Spacing() {
    Case("even output for a steady source", [] {
        for (int M : {2, 3, 4}) {
            Sim s;
            s.Run(M, Steady(60, 200), kFast, 0.0001);
            for (double g : Gaps(s, size_t(8 * M))) NEAR(g, 1000.0 / 60 / M, 0.25);
        }
    });
    Case("a jittering GPU does not reach the output", [] {
        Sim s;
        s.Run(2, Steady(60, 400), [](int n) { return 2 + 3 * Wobble(n); }, 0.0001);
        CHECK(Spread(Gaps(s, 100)) < 0.8);
    });
    Case("follows a new rate within a few frames", [] {
        Sim s;
        s.Run(2, Join({Steady(60, 100), Steady(120, 200)}), kFast, 0.0001);
        const auto g = Gaps(s, s.shown.size() - 200);
        for (double x : g) NEAR(x, 1000.0 / 240, 0.3);
    });
    Case("lag after a pause or a burst is worked off", [] {
        Sim s;
        s.Run(2, Join({Steady(60, 60), {0.004, 0.004, 0.004, 0.004}, Steady(60, 60)}), kFast, 0.0001);
        // the last real frame: arrival of the last frame + GPU time + half an interval
        double arrival = 1;
        for (double x : Join({Steady(60, 60), {0.004, 0.004, 0.004, 0.004}, Steady(60, 60)})) arrival += x;
        CHECK(s.shown.back().at - arrival < 0.013);
    });
    Case("interval leaves out a pause", [] {
        OutputScheduler q;
        double t = 1;
        for (int i = 0; i < 20; ++i) { q.OnArrival(t); t += i == 15 ? 0.2 : 0.01; }
        NEAR(q.SourceInterval(), 0.01, 1e-6);
        q.Clear();
        NEAR(q.SourceInterval(), 0, 0);
        CHECK(!q.Next(1e9));
    });
    Case("interval of frames that arrive on refresh ticks is the game's", [] {
        for (double fps : {60.0, 45.0, 40.0}) {
            OutputScheduler q;
            for (const double t : TickArrivals(fps, 144, 120)) q.OnArrival(t);
            NEAR(q.SourceInterval(), 1 / fps, 0.0015);
        }
    });
    Case("frames that arrive on refresh ticks come out evenly", [] {
        for (int M : {2, 3}) {
            Sim s;
            s.Run(M, Gaps(TickArrivals(60, 144, 400)), [](int n) { return 1 + 1.5 * Wobble(n); }, 0.0001);
            const auto g = Gaps(s, 100);
            CHECK(Spread(g) < 0.8);
            double m = 0;
            for (double x : g) m += x;
            NEAR(m / double(g.size()), 1000.0 / 60 / M, 0.2);
        }
    });
}

static void OptionCases() {
    const auto parse = [](std::vector<std::string> a, Options& o) { return ParseOptions(a, o); };
    Case("the app's command line", [&] {   // FrameGenEngine.cs Start()
        Options o;
        CHECK(parse({"--hwnd", "132456", "--mode", "x3", "--max-mul", "4", "--quality", "performance", "--sharpness", "0.50", "--gen-gpu", "same",
                     "--capture", "wgc", "--parent-pid", "4242", "--upscale", "--target-fps", "120", "--frame-times", "--stats-ms", "1000"}, o).empty());
        CHECK(o.hwnd == 132456 && o.mult == 3 && o.quality == Mode::Performance && o.upscale && o.parentPid == 4242 && o.frameTimes && o.statsMs == 1000);
        CHECK(o.capture == "wgc");
    });
    Case("modes", [&] {
        for (const auto& [t, n] : std::vector<std::pair<std::string, int>>{{"auto", 0}, {"off", 1}, {"x2", 2}, {"x3", 3}, {"x4", 4}, {"x6", 6}, {"x8", 8}, {"x7", -1}, {"", -1}, {"x22", -1}})
            CHECK(ParseMode(t) == n);
    });
    Case("errors", [&] {
        for (const auto& a : std::vector<std::vector<std::string>>{{}, {"--hwnd"}, {"--hwnd", "1", "--mode", "x9"}, {"--hwnd", "1", "--nope", "1"},
                 {"--hwnd", "1", "--target-fps", "5"}, {"--hwnd", "1", "--quality", "ultra"}, {"--bench"}, {"--bench-load", "61", "--bench-width", "64", "--bench-height", "64"},
                 {"--hwnd", "1", "--bench-width", "640"}, {"--hwnd", "1", "--capture", "auto"}}) {
            Options o;
            CHECK(!parse(a, o).empty());
        }
        Options o;
        CHECK(parse({"--bench", "--bench-width", "1920", "--bench-height", "1080", "--gen-gpu", "1"}, o).empty() && o.BenchMode());
    });
    Case("screen duplication only when asked for", [&] {
        Options o;
        CHECK(parse({"--hwnd", "1"}, o).empty() && o.capture == "wgc");
        CHECK(parse({"--hwnd", "1", "--capture", "dxgi"}, o).empty() && o.capture == "dxgi");
    });
}

static void Lines() {
    Case("numbers and text", [] {
        CHECK(JsonLine("x").Num("a", 1.005, 1).Num("b", std::nan("")).Bool("c", true).Int("d", -3).Str("e", "a\"b\\c\n").End() ==
              "{\"type\":\"x\",\"a\":1.0,\"b\":0.00,\"c\":true,\"d\":-3,\"e\":\"a\\\"b\\\\c \"}");
        CHECK(AliveLine() == "{\"type\":\"alive\"}");
    });
    Case("too slow is a message, never the app's stop event", [] {
        CHECK(TooSlowLine().find("\"type\":\"warning\"") != std::string::npos);
        CHECK(TooSlowLine().find("stopped") == std::string::npos);
        CHECK(StepDownLine("low") == "{\"type\":\"fit\",\"quality\":\"low\"}");
    });
    Case("frame gaps", [] {
        GapList g;
        g.Add(1); g.Add(1.01); g.Break(); g.Add(5); g.Add(5.02);
        CHECK(g.ms.size() == 2);
        NEAR(g.ms[1], 20, 1e-6);
    });
}

// Sample lines for the test against the app's own parser (tests/app-parser).
static int PrintSamples() {
    StatsData d;
    d.srcFps = 60.04; d.outFps = 119.9; d.refreshHz = 144; d.latencyMs = 12.3; d.genMs = 0.21; d.analyzeMs = 1.75; d.gpuMs = 2.2;
    d.mode = d.multiplier = 2; d.srcFrames = 600; d.outFrames = 1200; d.shownFrames = 1100; d.late = 3;
    d.clockSec = 12.5; d.measuredSec = 0.5; d.activeSec = 10.25; d.state = "shown";
    const std::vector<double> a{16.6, 16.7}, b{8.3, 8.4, 8.3};
    d.src = &a; d.out = &b;
    for (const auto& l : {StatsLine(d), AliveLine(), StepDownLine("performance"), TooSlowLine(), MessageLine("error", "wgc_failed: x"), ExitLine(),
                          BenchLine("balanced", 1920, 1080, 1.5, 0.25, "GPU \"x\""), BenchLoadLine(3, 812.5, "GPU"), JsonLine("bench_done").End(),
                          JsonLine("error").Str("message", "no GPU").End()})
        std::printf("%s\n", l.c_str());
    return 0;
}

int main(int argc, char** argv) {
    if (argc > 1 && std::string(argv[1]) == "--samples") return PrintSamples();
    Phases();
    RuleCases();
    Spacing();
    OptionCases();
    Lines();
    std::printf("%d cases, %d checks passed, %d failed\n", gCases, gPass, gFail);
    return gFail ? 1 : 0;
}
