// The whole live path (session, engine, scheduler, output window, stdout lines) with a made-up
// source in place of the window capture, on the CPU renderer. Runs on a desktop of its own, so
// nothing appears on the user's screen and no real window is captured.
//
//   sbfe2_livetest [--soak SECONDS] [--shader-dir DIR]
//
// The RULE cases show the set, the order and the multiplier of what reaches the output window stay
// the same whatever the picture does (still, moving, noise, cuts, repeated frames) and whatever
// the source rate does.
#include "../src/live/Capture.h"
#include "../src/live/Session.h"
#include "../src/engine/Engine.h"
#include "../src/core/Modes.h"
#include <psapi.h>
#include <algorithm>
#include <cmath>
#include <cstring>
#include <cstdio>
#include <filesystem>
#include <thread>

#pragma comment(lib, "psapi.lib")

using namespace sbfe2;

namespace {

int gPass = 0, gFail = 0;
std::string gCase;
std::wstring gShaders;
#define CHECK(c) do { if (c) ++gPass; else { ++gFail; std::printf("  FAIL [%s] line %d: %s\n", gCase.c_str(), __LINE__, #c); } } while (0)

enum class Picture { Still, Moving, Noise, Cuts, Repeats };

struct Plan {
    UINT w = 320, h = 180;
    Picture picture = Picture::Moving;
    std::function<double(int)> gap = [](int) { return 1 / 30.0; };   // seconds before frame n
    int frames = 60;
    int loseDeviceAt = -1;    // throws as a removed GPU does
    int loseCaptureAt = -1;
    int resizeAt = -1;
    int stallAt = -1;         // the main loop is held 300 ms here
};

// Kept outside the capture, so a new one goes on where the old one ended.
struct SourceState { std::atomic<int> n{0}; double next = 0; bool lostDevice = false, lostCapture = false; std::vector<double> times; };

class FakeCapture final : public ICapture {
public:
    FakeCapture(ID3D11Device* dev, const Plan& p, SourceState& s) : dev_(dev), p_(p), s_(s) { dev->GetImmediateContext(&ctx_); }

    bool Next(CapturedFrame& f) override {
        const double now = Now();
        if (s_.next == 0) s_.next = now;
        const int n = s_.n;
        if (lost_ || n >= p_.frames || now < s_.next) return false;
        if (n == p_.loseDeviceAt && !s_.lostDevice) { s_.lostDevice = true; throw GpuError(DXGI_ERROR_DEVICE_REMOVED, "test: device removed"); }
        if (n == p_.loseCaptureAt && !s_.lostCapture) { s_.lostCapture = true; lost_ = true; return false; }
        if (n == p_.stallAt) Sleep(300);
        const bool big = p_.resizeAt >= 0 && n >= p_.resizeAt;
        const UINT w = big ? p_.w * 3 / 2 : p_.w, h = big ? p_.h * 3 / 2 : p_.h;
        Draw(w, h, n);
        f.tex = tex_.Get();
        f.box = {0, 0, 0, w, h, 1};
        f.time = s_.next;
        s_.times.push_back(s_.next);
        s_.n = n + 1;
        s_.next += p_.gap(n + 1);
        return true;
    }
    void Release() override {}
    bool Lost() const override { return lost_; }
    const char* Name() const override { return "test"; }

private:
    void Draw(UINT w, UINT h, int n) {
        if (w != w_ || h != h_) {
            w_ = w; h_ = h;
            const D3D11_TEXTURE2D_DESC d{w, h, 1, 1, DXGI_FORMAT_B8G8R8A8_UNORM, {1, 0}, D3D11_USAGE_DEFAULT, D3D11_BIND_SHADER_RESOURCE, 0, 0};
            tex_.Reset();
            Check(dev_->CreateTexture2D(&d, nullptr, &tex_), "test frame");
            px_.assign(size_t(w) * h, 0);
        }
        int scene = 0;
        if (p_.picture == Picture::Still) n = 0;
        if (p_.picture == Picture::Repeats) n = n / 3;
        if (p_.picture == Picture::Cuts) scene = n / 4;
        for (UINT y = 0; y < h; ++y)
            for (UINT x = 0; x < w; ++x) {
                uint32_t c;
                if (p_.picture == Picture::Noise) c = (x * 73856093u) ^ (y * 19349663u) ^ (uint32_t(n) * 83492791u);
                else {
                    const int u = int(x) + 3 * n + scene * 977, v = int(y) + scene * 311;
                    c = uint32_t(((u / 12 + v / 9) & 1 ? 190 : 60) + ((u * 7 + v * 13) & 31));
                    c = scene & 1 ? (c << 16) | (40 << 8) : (c << 8) | c;
                }
                px_[size_t(y) * w + x] = 0xFF000000u | (c & 0xFFFFFF);
            }
        ctx_->UpdateSubresource(tex_.Get(), 0, nullptr, px_.data(), w * 4, 0);
    }
    ID3D11Device* dev_;
    ComPtr<ID3D11DeviceContext> ctx_;
    Plan p_;
    SourceState& s_;
    ComPtr<ID3D11Texture2D> tex_;
    std::vector<uint32_t> px_;
    UINT w_ = 0, h_ = 0;
    bool lost_ = false;
};

struct Result {
    int rc = -1;
    std::vector<OutputEntry> shown;
    std::vector<double> at, arrived;
    std::vector<std::string> lines;
    int sourceFrames = 0;
    int Count(const char* t) const { int n = 0; for (const auto& l : lines) n += l.find(t) != std::string::npos; return n; }
};

LRESULT CALLBACK GameProc(HWND h, UINT m, WPARAM w, LPARAM l) { return DefWindowProcW(h, m, w, l); }

HWND GameWindow() {
    WNDCLASSW c{};
    c.lpfnWndProc = GameProc;
    c.hInstance = GetModuleHandleW(nullptr);
    c.lpszClassName = L"sbfe2-test-game";
    RegisterClassW(&c);
    return CreateWindowExW(0, c.lpszClassName, L"test", WS_POPUP | WS_VISIBLE, 0, 0, 320, 180, nullptr, nullptr, c.hInstance, nullptr);
}

// script: (source frames so far, command); "close" closes the game window
Result RunPlan(const Plan& p, Options o, const std::vector<std::pair<int, std::string>>& script = {}, double maxSec = 60) {
    Result r;
    SourceState src;
    const HWND game = GameWindow();
    o.hwnd = reinterpret_cast<uintptr_t>(game);
    o.genGpu = "warp";
    o.alwaysActive = true;
    o.statsMs = 200;
    Commands cmd;
    SessionEnv env;
    env.commands = &cmd;
    env.shaderDir = gShaders;
    env.emit = [&](const std::string& l) { r.lines.push_back(l); };
    env.hooks.capture = [&](ID3D11Device* d) { return std::make_unique<FakeCapture>(d, p, src); };
    env.hooks.presented = [&](const OutputEntry& e, double now) { r.shown.push_back(e); r.at.push_back(now); };
    std::atomic<bool> over{false};
    std::thread driver([&] {   // commands, then "quit" a little after the last source frame
        const double t0 = Now();
        size_t i = 0;
        double doneAt = 0;
        while (!over) {
            const double t = Now() - t0;
            for (; i < script.size() && script[i].first <= src.n; ++i) {
                if (script[i].second == "close") PostMessageW(game, WM_CLOSE, 0, 0);
                else if (const auto w = cmd.Apply(script[i].second); !w.empty()) std::printf("  %s\n", w.c_str());
            }
            if (doneAt == 0 && src.n >= p.frames) doneAt = t;
            if ((doneAt > 0 && t > doneAt + 0.5 && i >= script.size()) || t > maxSec) cmd.quit = true;
            Sleep(5);
        }
    });
    try { r.rc = RunSession(o, env); }
    catch (const GpuError& e) { std::printf("  GPU error: %s 0x%08lX\n", e.what(), static_cast<unsigned long>(e.hr)); }
    over = true;
    driver.join();
    if (IsWindow(game)) DestroyWindow(game);
    r.sourceFrames = src.n;
    r.arrived = src.times;
    return r;
}

Options Opt(int mult, Mode q = Mode::Light) {
    Options o;
    o.mult = mult;
    o.quality = q;
    return o;
}

// "seq.index/M" of everything shown: the set and the order, without the clock
std::string Order(const Result& r) {
    std::string s;
    for (const auto& e : r.shown) s += std::to_string(e.seq) + "." + std::to_string(e.index) + "/" + std::to_string(e.multiplier) + (e.real ? "r " : " ");
    return s;
}
std::string Expected(int frames, int M) {
    std::string s;
    const std::string m = std::to_string(M);
    for (int n = 0; n < frames; ++n)
        for (int k = n == 0 ? M : 1; k <= M; ++k) s += std::to_string(n) + "." + std::to_string(k) + "/" + m + (k == M ? "r " : " ");
    return s;
}

std::string gOnly;   // --only TEXT: just the cases whose name contains it

void Case(const char* name, const std::function<void()>& f) {
    if (!gOnly.empty() && std::string(name).find(gOnly) == std::string::npos) return;
    gCase = name;
    const int before = gFail;
    const double t = Now();
    f();
    std::printf("%s %s (%.1f s)\n", gFail == before ? "ok  " : "FAIL", name, Now() - t);
    std::fflush(stdout);
}

void PictureCases() {
    Case("RULE 2: the same frames come out whatever the picture does", [] {
        for (int M : {2, 4}) {
            for (Picture pic : {Picture::Still, Picture::Moving, Picture::Noise, Picture::Cuts, Picture::Repeats}) {
                Plan p;
                p.picture = pic;
                p.frames = 45;
                const Result r = RunPlan(p, Opt(M));
                CHECK(r.rc == 0);
                CHECK(Order(r) == Expected(45, M));
                std::vector<double> g;
                for (size_t i = r.at.size() / 2; i < r.at.size(); ++i) g.push_back((r.at[i] - r.at[i - 1]) * 1000);
                std::sort(g.begin(), g.end());
                const double med = g.empty() ? 0 : g[g.size() / 2];
                CHECK(std::abs(med - 1000.0 / 30 / M) < 1.5);   // median spacing
                if (std::abs(med - 1000.0 / 30 / M) >= 1.5) std::printf("    picture %d x%d: median spacing %.2f ms\n", int(pic), M, med);
            }
        }
    });
    Case("RULE 2: cuts at the default cost", [] {
        Plan p;
        p.picture = Picture::Cuts;
        p.frames = 30;
        p.gap = [](int) { return 0.1; };
        CHECK(Order(RunPlan(p, Opt(3, Mode::Balanced))) == Expected(30, 3));
    });
}

void RateCases() {
    Case("RULE 1: falling and rising source rates", [] {
        Plan p;
        p.frames = 130;
        p.gap = [](int n) { return n < 40 ? 1 / 60.0 : n < 70 ? 1 / 15.0 : n < 110 ? 1 / 60.0 : 1 / 30.0; };
        const Result r = RunPlan(p, Opt(2));
        CHECK(Order(r) == Expected(130, 2));
        CHECK(r.Count("\"type\":\"fit\"") == 0);
        CHECK(r.Count("\"state\":\"off\"") == 0);
    });
    Case("RULE 2: a pause is a pair like any other", [] {
        Plan p;
        p.frames = 40;
        p.gap = [](int n) { return n == 20 ? 1.5 : 1 / 30.0; };
        CHECK(Order(RunPlan(p, Opt(3))) == Expected(40, 3));
    });
    Case("irregular intervals", [] {
        Plan p;
        p.frames = 80;
        p.gap = [](int n) { return (0.5 + std::fmod(std::abs(std::sin(n * 12.9) * 4375.5), 1.0)) / 30; };
        CHECK(Order(RunPlan(p, Opt(2))) == Expected(80, 2));
    });
    Case("RULE 1: auto is the last chosen multiplier, x2 at first", [] {
        Plan p;
        p.frames = 60;
        const Result a = RunPlan(p, Opt(0));
        CHECK(Order(a) == Expected(60, 2));
        CHECK(a.Count("\"autoMultiplier\":false") == 1);
        const Result b = RunPlan(p, Opt(0), {{20, "mode x4"}, {40, "mode auto"}});
        CHECK(!b.shown.empty() && b.shown.front().multiplier == 2 && b.shown.back().multiplier == 4);
    });
    Case("a multiplier change keeps every source frame", [] {
        Plan p;
        p.frames = 60;
        const Result r = RunPlan(p, Opt(2), {{25, "mode x3"}});
        uint64_t real = 0;
        for (const auto& e : r.shown) if (e.real) { CHECK(e.seq == real); ++real; }
        CHECK(real == 60);
    });
    Case("RULE 1: overload lowers the cost, reports once, generation goes on", [] {
        Plan p;
        p.w = 960; p.h = 540;         // far more than the CPU renderer can do in 8 ms
        p.frames = 100000;
        p.gap = [](int) { return 1 / 120.0; };
        const Result r = RunPlan(p, Opt(4, Mode::Performance), {}, 20);
        CHECK(r.rc == 0);
        const int before = gFail;
        CHECK(r.Count("\"type\":\"fit\",\"quality\":\"low\"}") == 1);
        CHECK(r.Count("\"type\":\"warning\"") == 1);
        CHECK(r.Count("\"tooSlow\":true") >= 2);
        CHECK(r.Count("\"state\":\"off\"") == 0);
        bool whole = true;
        for (size_t i = 1; i < r.shown.size(); ++i) whole = whole && r.shown[i].index == r.shown[i - 1].index % 4 + 1;
        CHECK(whole);
        CHECK(!r.lines.empty() && r.lines.back() == "{\"type\":\"exit\"}");
        if (gFail != before)
            for (const auto& l : r.lines)
                if (l.find("\"stats\"") == std::string::npos || l.find("gpuMs") != std::string::npos) std::printf("    %s\n", l.c_str());
    });
}


// ---------------------------------------------------------------- picture-level rules (engine only, CPU renderer)
namespace pix {
constexpr UINT W = 480, H = 272;

// a smooth, detailed, deterministic pattern; (ox, oy) moves it
uint8_t Pat(double x, double y, int ch, int seed) {
    const double v = 0.5 + 0.22 * std::sin(x * 0.21 + seed + ch) * std::cos(y * 0.17 - seed) + 0.18 * std::sin((x + 2 * y) * 0.093 + ch * 1.7 + seed * 0.3)
                   + 0.08 * std::sin(x * 0.61 - y * 0.47 + seed);
    return uint8_t(std::clamp(v, 0.0, 1.0) * 255 + 0.5);
}
// background shifted by bg, a square patch (patchX..+P) shifted by pm; noise = an unrelated picture
std::vector<uint8_t> Frame(double bg, double pm, int seed, bool noise = false) {
    std::vector<uint8_t> px(size_t(W) * H * 4);
    const int P = 176, X0 = (int(W) - P) / 2, Y0 = (int(H) - P) / 2;
    for (UINT y = 0; y < H; ++y)
        for (UINT x = 0; x < W; ++x) {
            const bool in = int(x) >= X0 && int(x) < X0 + P && int(y) >= Y0 && int(y) < Y0 + P;
            for (int c = 0; c < 3; ++c) {
                uint8_t v;
                if (noise) v = uint8_t((x * 7919u + y * 104729u + c * 31u + seed * 2654435761u) * 2246822519u >> 24);
                else v = in ? Pat(x - pm, y, c, 7) : Pat(x - bg, y, c, seed);
                px[(size_t(y) * W + x) * 4 + c] = v;
            }
            px[(size_t(y) * W + x) * 4 + 3] = 255;
        }
    return px;
}
struct Rig {
    Gpu gpu{gShaders, Gpu::SoftwareAdapter()};
    Engine eng{gpu};
    ComPtr<ID3D11Texture2D> src;
    explicit Rig(Mode m) {
        eng.Configure(W, H, DXGI_FORMAT_R8G8B8A8_UNORM, ProfileFor(m), 2);
        const D3D11_TEXTURE2D_DESC d{W, H, 1, 1, DXGI_FORMAT_R8G8B8A8_UNORM, {1, 0}, D3D11_USAGE_DEFAULT, D3D11_BIND_SHADER_RESOURCE, 0, 0};
        Check(gpu.Dev()->CreateTexture2D(&d, nullptr, &src), "test src");
    }
    PairResult Feed(const std::vector<uint8_t>& px) {
        gpu.Ctx()->UpdateSubresource(src.Get(), 0, nullptr, px.data(), W * 4, 0);
        return eng.OnSourceFrame(src.Get(), nullptr);
    }
    std::vector<uint8_t> Read(ID3D11Texture2D* t) {
        D3D11_TEXTURE2D_DESC d{};
        t->GetDesc(&d);
        d.BindFlags = 0; d.Usage = D3D11_USAGE_STAGING; d.CPUAccessFlags = D3D11_CPU_ACCESS_READ; d.MiscFlags = 0;
        ComPtr<ID3D11Texture2D> st;
        Check(gpu.Dev()->CreateTexture2D(&d, nullptr, &st), "staging");
        gpu.Ctx()->CopyResource(st.Get(), t);
        D3D11_MAPPED_SUBRESOURCE m{};
        Check(gpu.Ctx()->Map(st.Get(), 0, D3D11_MAP_READ, 0, &m), "map");
        std::vector<uint8_t> v(size_t(W) * H * 4);
        for (UINT y = 0; y < H; ++y) std::memcpy(&v[size_t(y) * W * 4], static_cast<uint8_t*>(m.pData) + size_t(y) * m.RowPitch, W * 4);
        gpu.Ctx()->Unmap(st.Get(), 0);
        return v;
    }
    // the middle frame of the last pair
    std::vector<uint8_t> Middle(const PairResult& r) { return Read(eng.Out(r.frames.at(0).slot).tex.Get()); }
};
// mean absolute difference (0..255) inside a rectangle
double Mad(const std::vector<uint8_t>& a, const std::vector<uint8_t>& b, int x0, int y0, int x1, int y1) {
    double s = 0; size_t n = 0;
    for (int y = y0; y < y1; ++y)
        for (int x = x0; x < x1; ++x)
            for (int c = 0; c < 3; ++c) { s += std::abs(int(a[(size_t(y) * W + x) * 4 + c]) - int(b[(size_t(y) * W + x) * 4 + c])); ++n; }
    return n ? s / double(n) : 0;
}
}  // namespace pix

void PixelCases() {
    using namespace pix;
    for (Mode m : {Mode::Light, Mode::Balanced, Mode::Quality}) {
        const std::string mn = ModeName(m);
        Case(("RULE 2/4: a pair's picture depends on its two frames only, " + mn).c_str(), [m] {
            // After 12 unmatchable pairs and after none, the same frames must give the identical picture:
            // no failure count, no switched method or division, no vector or mode carried from earlier pairs.
            std::vector<uint8_t> o[2];
            for (int h = 0; h < 2; ++h) {
                Rig r(m);
                if (h == 0) for (int i = 0; i < 12; ++i) r.Feed(Frame(0, 0, i + 10, true));
                r.Feed(Frame(0, 0, 3));
                r.Feed(Frame(-3, 2, 3));
                o[h] = r.Middle(r.Feed(Frame(-6, 4, 3)));
            }
            CHECK(o[0] == o[1]);
        });
        Case(("RULE 4: the patch's own motion decides, not the rest of the picture, " + mn).c_str(), [m] {
            // patch moves +4 px; background still vs background moving -6 px: the patch inside must come out alike
            std::vector<uint8_t> o[2];
            for (int h = 0; h < 2; ++h) {
                Rig r(m);
                const double bg = h == 0 ? 0 : -6;
                r.Feed(Frame(0, 0, 3));
                o[h] = r.Middle(r.Feed(Frame(bg, 4, 3)));
            }
            const int P = 176, X0 = (int(W) - P) / 2, Y0 = (int(H) - P) / 2;
            const double d = Mad(o[0], o[1], X0 + 40, Y0 + 40, X0 + P - 40, Y0 + P - 40);
            std::printf("    patch interior difference %.3f / 255\n", d);
            CHECK(d < 1.0);
        });
        Case(("RULE 2: a cut is one source frame per pixel, never a mix, " + mn).c_str(), [m] {
            Rig r(m);
            const auto a = Frame(0, 0, 3), b = Frame(0, 0, 0, true);
            r.Feed(a);
            const PairResult p = r.Feed(b);
            CHECK(p.frames.size() == 1);                       // the pair was generated like any other
            const auto o = r.Middle(p);
            size_t same = 0, n = size_t(W) * H;
            for (size_t i = 0; i < n; ++i) {
                bool eqB = true;
                for (int c = 0; c < 3; ++c) eqB = eqB && o[i * 4 + c] == b[i * 4 + c];
                same += eqB;
            }
            std::printf("    %.2f%% of the pixels are the newer frame unchanged\n", 100.0 * double(same) / double(n));
            CHECK(double(same) / double(n) > 0.99);
        });
    }
}

void FaultCases() {
    Case("a stalled main loop loses nothing", [] {
        Plan p;
        p.frames = 60;
        p.stallAt = 25;
        CHECK(Order(RunPlan(p, Opt(2))) == Expected(60, 2));
    });
    Case("GPU device lost: rebuilt, the user's choice stays", [] {
        Plan p;
        p.frames = 60;
        p.loseDeviceAt = 40;
        const Result r = RunPlan(p, Opt(2), {{20, "mode x3"}});
        CHECK(r.rc == 0);
        CHECK(r.Count("\"type\":\"ready\"") == 2);
        CHECK(r.Count("\"type\":\"exit\"") == 1);
        CHECK(!r.shown.empty() && r.shown.back().multiplier == 3 && r.shown.back().real);
        CHECK(r.sourceFrames == 60);
    });
    Case("capture lost: connected again", [] {
        Plan p;
        p.frames = 60;
        p.loseCaptureAt = 30;
        const Result r = RunPlan(p, Opt(2));
        CHECK(r.rc == 0);
        CHECK(r.Count("\"type\":\"ready\"") == 1);
        CHECK(r.Count("\"type\":\"warning\"") == 1);
        CHECK(r.sourceFrames == 60);
    });
    Case("the game window changes size", [] {
        Plan p;
        p.frames = 60;
        p.resizeAt = 30;
        const Result r = RunPlan(p, Opt(2));
        CHECK(r.rc == 0);
        CHECK(!r.shown.empty() && r.shown.back().real);
    });
    Case("the game window closes", [] {
        Plan p;
        p.frames = 100000;
        const Result r = RunPlan(p, Opt(2), {{40, "close"}}, 10);
        CHECK(r.rc == 0);
        CHECK(!r.lines.empty() && r.lines.back() == "{\"type\":\"exit\"}");
        CHECK(r.sourceFrames < 200);
    });
    Case("disable, enable, off and on", [] {
        Plan p;
        p.frames = 100;
        const Result r = RunPlan(p, Opt(2), {{20, "disable"}, {35, "enable"}, {50, "mode off"}, {70, "mode x2"}, {75, "sharp 0.3"}, {78, "target 120"}});
        CHECK(r.rc == 0);
        CHECK(r.Count("\"state\":\"off\"") >= 1);
        CHECK(r.Count("\"state\":\"shown\"") >= 2);
        CHECK(!r.shown.empty() && r.shown.back().multiplier == 2);
    });
}

void Soak(double sec) {
    Case("long run", [&] {
        Plan p;
        p.picture = Picture::Cuts;
        p.frames = int(sec * 60);
        p.gap = [](int n) { return n % 977 == 0 ? 0.6 : n % 131 == 0 ? 0.05 : (0.8 + 0.4 * std::fmod(std::abs(std::sin(n * 12.9) * 4375.5), 1.0)) / 60; };
        PROCESS_MEMORY_COUNTERS_EX a{}, b{};
        DWORD h0 = 0, h1 = 0;
        GetProcessMemoryInfo(GetCurrentProcess(), reinterpret_cast<PROCESS_MEMORY_COUNTERS*>(&a), sizeof a);
        GetProcessHandleCount(GetCurrentProcess(), &h0);
        const Result r = RunPlan(p, Opt(2), {}, sec * 3 + 10);
        GetProcessMemoryInfo(GetCurrentProcess(), reinterpret_cast<PROCESS_MEMORY_COUNTERS*>(&b), sizeof b);
        GetProcessHandleCount(GetCurrentProcess(), &h1);
        CHECK(Order(r) == Expected(p.frames, 2));
        // the real frame leaves soon after it arrived: no queue builds up over time
        double worst = 0, sum = 0;
        int n = 0;
        for (size_t i = 0; i < r.shown.size(); ++i)
            if (r.shown[i].real && r.shown[i].seq < r.arrived.size()) {
                const double l = r.at[i] - r.arrived[size_t(r.shown[i].seq)];
                worst = std::max(worst, l);
                sum += l;
                ++n;
            }
        std::printf("  %d source frames, arrival to output mean %.1f ms, worst %.1f ms; private memory %.1f -> %.1f MB, handles %lu -> %lu\n", p.frames,
                    sum / std::max(1, n) * 1000, worst * 1000, double(a.PrivateUsage) / 1e6, double(b.PrivateUsage) / 1e6, h0, h1);
        CHECK(sum / std::max(1, n) < 0.04);
        CHECK(double(b.PrivateUsage) - double(a.PrivateUsage) < 80e6);
    });
}

}  // namespace

int wmain(int argc, wchar_t** argv) {
    double soak = 0;
    wchar_t exe[MAX_PATH];
    GetModuleFileNameW(nullptr, exe, MAX_PATH);
    gShaders = (std::filesystem::path(exe).parent_path() / L"shaders").wstring();
    for (int i = 1; i + 1 < argc; ++i) {
        if (std::wstring(argv[i]) == L"--soak") soak = std::stod(argv[i + 1]);
        if (std::wstring(argv[i]) == L"--shader-dir") gShaders = argv[i + 1];
        if (std::wstring(argv[i]) == L"--only") for (const wchar_t* c = argv[i + 1]; *c; ++c) gOnly += char(*c);
    }
    (void)CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    const HDESK desk = CreateDesktopW(L"sbfe2-livetest", nullptr, nullptr, 0, GENERIC_ALL, nullptr);
    if (!desk || !SetThreadDesktop(desk)) { std::printf("no test desktop: nothing was run\n"); return 2; }
    SetPriorityClass(GetCurrentProcess(), BELOW_NORMAL_PRIORITY_CLASS);
    if (soak > 0) Soak(soak);
    else {
        PixelCases();
        PictureCases();
        RateCases();
        FaultCases();
        Soak(10);
    }
    std::printf("%d checks passed, %d failed\n", gPass, gFail);
    return gFail ? 1 : 0;
}
