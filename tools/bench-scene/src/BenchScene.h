// SystemBoost test scene - the parts without Windows: the command line, the frame timeline, the scene clock
// and the summary printed at exit. Header-only so tests/bench_scene_test.cpp (and run_all.sh with g++) reach it.
//
// What is on screen depends only on the frame slot (slot / fps seconds), never on the wall clock, so frame N looks
// the same on every PC and in every run. A slot the PC could not render in time is skipped and counted (missed),
// so the scene keeps its pace and the count says how often the PC fell behind.
#pragma once
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cctype>
#include <cstdlib>
#include <string>
#include <vector>

namespace bench {

enum class WindowMode { Windowed, Borderless };

// GPU work per pixel on top of the scene: light ~ an old game, heavy ~ a demanding one at the same resolution.
enum class Load { Light = 0, Medium = 1, Heavy = 2 };

inline int LoadIterations(Load l) { return l == Load::Light ? 0 : l == Load::Medium ? 48 : 192; }
inline const char* LoadName(Load l) { return l == Load::Light ? "light" : l == Load::Medium ? "medium" : "heavy"; }
inline const char* ModeName(WindowMode m) { return m == WindowMode::Windowed ? "windowed" : "borderless"; }

struct Options {
    int fps = 60;
    int width = 1920, height = 1080;
    WindowMode mode = WindowMode::Windowed;
    Load load = Load::Medium;
    double seconds = 0;        // 0: until the window is closed (or --frames)
    long long frames = 0;      // 0: no frame limit
    double cutSeconds = 5;     // a scene cut every this many seconds
    std::string log;           // --log file.csv: every presented frame (UTF-8 path)
    bool help = false;
    std::string error;         // not empty: the command line was wrong
};

inline const int kFpsChoices[] = {30, 45, 60, 72, 90};

inline bool ParseNumber(const std::string& s, double& out) {
    if (s.empty()) return false;
    char* end = nullptr;
    const double v = std::strtod(s.c_str(), &end);
    if (end == s.c_str() || *end != '\0' || !std::isfinite(v)) return false;
    out = v;
    return true;
}

/// "1920x1080", "1920×1080" (UTF-8), "1080p", "1440p", "4k" / "2160p".
inline bool ParseResolution(std::string s, int& w, int& h) {
    for (auto& c : s) c = char(std::tolower((unsigned char)c));
    if (s == "1080p" || s == "fhd") { w = 1920; h = 1080; return true; }
    if (s == "1440p" || s == "qhd") { w = 2560; h = 1440; return true; }
    if (s == "2160p" || s == "4k" || s == "uhd") { w = 3840; h = 2160; return true; }
    const std::string times = "\xC3\x97";   // ×
    size_t at = s.find(times);
    size_t len = times.size();
    if (at == std::string::npos) { at = s.find('x'); len = 1; }
    if (at == std::string::npos) return false;
    double a = 0, b = 0;
    if (!ParseNumber(s.substr(0, at), a) || !ParseNumber(s.substr(at + len), b)) return false;
    if (a < 320 || b < 240 || a > 7680 || b > 4320 || a != std::floor(a) || b != std::floor(b)) return false;
    w = int(a);
    h = int(b);
    return true;
}

inline Options Parse(const std::vector<std::string>& args) {
    Options o;
    auto fail = [&](const std::string& why) { if (o.error.empty()) o.error = why; };
    for (size_t i = 0; i < args.size(); ++i) {
        const std::string& k = args[i];
        if (k == "--help" || k == "-h" || k == "/?") { o.help = true; continue; }
        if (i + 1 >= args.size()) { fail("missing value for " + k); break; }
        const std::string v = args[++i];
        double n = 0;
        if (k == "--fps") {
            if (!ParseNumber(v, n) || n < 10 || n > 360 || n != std::floor(n)) fail("--fps must be a whole number 10-360");
            else o.fps = int(n);
        } else if (k == "--res" || k == "--resolution") {
            if (!ParseResolution(v, o.width, o.height)) fail("--res must look like 1920x1080, 1440p or 4k");
        } else if (k == "--mode") {
            if (v == "windowed" || v == "window") o.mode = WindowMode::Windowed;
            else if (v == "borderless") o.mode = WindowMode::Borderless;
            else fail("--mode must be windowed or borderless");
        } else if (k == "--load") {
            if (v == "light") o.load = Load::Light;
            else if (v == "medium") o.load = Load::Medium;
            else if (v == "heavy") o.load = Load::Heavy;
            else fail("--load must be light, medium or heavy");
        } else if (k == "--seconds") {
            if (!ParseNumber(v, n) || n <= 0 || n > 24 * 3600) fail("--seconds must be above 0");
            else o.seconds = n;
        } else if (k == "--frames") {
            if (!ParseNumber(v, n) || n < 1 || n > 1e9 || n != std::floor(n)) fail("--frames must be a whole number above 0");
            else o.frames = (long long)n;
        } else if (k == "--cut") {
            if (!ParseNumber(v, n) || n < 1 || n > 600) fail("--cut must be 1-600 seconds");
            else o.cutSeconds = n;
        } else if (k == "--log") {
            o.log = v;
        } else {
            fail("unknown option " + k);
        }
    }
    return o;
}

inline const char* Usage() {
    return "SystemBoost test scene\n"
           "  --fps 30|45|60|72|90     fixed frame rate (any whole number 10-360)\n"
           "  --res 1920x1080|1440p|4k client size in pixels\n"
           "  --mode windowed|borderless\n"
           "  --load light|medium|heavy GPU work per pixel\n"
           "  --seconds S / --frames N  end after S seconds or N frames (whichever first)\n"
           "  --cut S                   scene cut every S seconds (default 5)\n"
           "  --log file.csv            every presented frame: frame,slot,t_ms,gap_ms\n"
           "Prints one JSON line when ready and one at exit. Esc closes the window.\n";
}

/// The window title SystemBoost's measurement page recognises (MeasureConditions.IsBenchScene).
inline std::string TitleUtf8(const Options& o) {
    char buf[160];
    std::snprintf(buf, sizeof buf, "SystemBoost \xED\x85\x8C\xEC\x8A\xA4\xED\x8A\xB8 \xEC\x9E\xA5\xEB\xA9\xB4 %dx%d %dfps %s",
                  o.width, o.height, o.fps, LoadName(o.load));   // "SystemBoost 테스트 장면 ..."
    return buf;
}

/// The frame timeline: slot k is due at start + k / fps. Times in seconds from any steady clock.
struct Timeline {
    double start = 0, period = 1.0 / 60;
    long long next = 0;      // the slot to render next
    long long missed = 0;    // slots skipped because the PC was late by a whole frame or more

    Timeline(double startSec, int fps) : start(startSec), period(1.0 / fps) {}

    double Due(long long slot) const { return start + double(slot) * period; }

    /// How long to wait before the next slot is due (<= 0: render now).
    double WaitFor(double now) const { return Due(next) - now; }

    /// Called when it is time to render: the slot to draw. When the PC is a whole frame or more behind, the slots
    /// that passed are skipped (counted in missed), so the scene stays on its clock.
    long long Take(double now) {
        const long long current = (long long)std::floor((now - start) / period + 1e-9);
        if (current > next) { missed += current - next; next = current; }
        return next++;
    }
};

/// Scene time and the scene shown in a slot: everything the shader draws comes from these.
inline double SceneTime(long long slot, int fps) { return double(slot) / double(fps); }
inline int SceneIndex(long long slot, int fps, double cutSeconds, int scenes = 4) {
    const long long perScene = std::max<long long>(1, (long long)std::llround(cutSeconds * fps));
    return int((slot / perScene) % scenes);
}

struct GapSummary {
    size_t count = 0;
    double avgMs = 0, medianMs = 0, p99Ms = 0, maxMs = 0;
};

inline double Percentile(const std::vector<double>& sorted, double q) {
    if (sorted.empty()) return 0;
    if (q <= 0) return sorted.front();
    if (q >= 1) return sorted.back();
    const double pos = q * double(sorted.size() - 1);
    const size_t lo = size_t(pos);
    const size_t hi = std::min(lo + 1, sorted.size() - 1);
    return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - double(lo));
}

inline GapSummary Summarize(std::vector<double> gaps) {
    GapSummary s;
    if (gaps.empty()) return s;
    std::sort(gaps.begin(), gaps.end());
    double sum = 0;
    for (double g : gaps) sum += g;
    s.count = gaps.size();
    s.avgMs = sum / double(gaps.size());
    s.medianMs = Percentile(gaps, 0.5);
    s.p99Ms = Percentile(gaps, 0.99);
    s.maxMs = gaps.back();
    return s;
}

/// The last line on stdout: what the scene itself presented (its own Present calls, its own clock). avgFps is over the
/// gaps between presents (1000 / their average), so the start-up before the first frame does not count.
inline std::string ExitJson(const Options& o, long long frames, long long missed, double seconds, const GapSummary& g,
                            const char* end) {
    char buf[512];
    std::snprintf(buf, sizeof buf,
                  "{\"frames\":%lld,\"missed\":%lld,\"seconds\":%.3f,\"avgFps\":%.2f,\"targetFps\":%d,"
                  "\"gapMedianMs\":%.3f,\"gapP99Ms\":%.3f,\"gapMaxMs\":%.3f,\"width\":%d,\"height\":%d,"
                  "\"mode\":\"%s\",\"load\":\"%s\",\"end\":\"%s\"}",
                  frames, missed, seconds, g.avgMs > 0 ? 1000.0 / g.avgMs : 0.0, o.fps, g.medianMs, g.p99Ms,
                  g.maxMs, o.width, o.height, ModeName(o.mode), LoadName(o.load), end);
    return buf;
}

/// Whether the run should end now: --frames presented or --seconds passed.
inline bool Done(const Options& o, long long frames, double elapsed) {
    return (o.frames > 0 && frames >= o.frames) || (o.seconds > 0 && elapsed >= o.seconds);
}

}  // namespace bench
