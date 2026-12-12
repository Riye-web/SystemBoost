// SB live engine - command line and stdin commands (pure, no Windows dependencies).
// Same options and meanings as the engine the app starts today, so the app needs no change
// to start this one. Differences in meaning are marked (*).
#pragma once
#include "../core/Types.h"
#include <cstdint>
#include <cstdlib>
#include <string>
#include <vector>

namespace sbfe2 {

struct Options {
    uint64_t hwnd = 0;
    int mult = 0;              // --mode: 1 off, 2..8 fixed; (*) 0 "auto" = the last chosen one, else x2
    int maxMul = 4;            // (*) accepted, not used: the engine never picks a multiplier
    double targetFps = 0;      // (*) accepted, not used: the output is source x multiplier
    Mode quality = Mode::Balanced;
    bool upscale = false;
    float sharpness = 0.5f;
    std::string genGpu = "same";   // same | igpu | warp (tests) | adapter index
    std::string capture = "wgc";   // wgc | dxgi (explicit choice only)
    bool captureCursor = false;
    bool clipCursor = true;
    int statsMs = 500;
    bool frameTimes = false;
    bool listGpus = false, listWindows = false;
    bool alwaysActive = false;     // tests only
    bool showInCapture = false;    // tests only
    std::string gpuPriority = "auto";   // auto | off | 0..5
    uint32_t parentPid = 0;
    std::string shaderDir;
    bool bench = false;
    int benchLoadSec = 0;
    unsigned benchW = 0, benchH = 0;
    bool BenchMode() const { return bench || benchLoadSec > 0; }
};

inline bool ParseWhole(const std::string& v, long lo, long hi, long& out) {
    if (v.empty() || v.size() > 10) return false;
    long long n = 0;
    for (char c : v) { if (c < '0' || c > '9') return false; n = n * 10 + (c - '0'); }
    if (n < lo || n > hi) return false;
    out = long(n);
    return true;
}

// "auto" 0, "off" 1, "x2".."x8"; -1 = not a mode
inline int ParseMode(const std::string& v) {
    if (v == "auto") return 0;
    if (v == "off") return 1;
    if (v.size() == 2 && v[0] == 'x' && IsSupportedMultiplier(v[1] - '0')) return v[1] - '0';
    return -1;
}
inline bool ParseTarget(const std::string& v, double& out) {
    const double d = std::atof(v.c_str());
    if (!(d == 0 || (d >= 10 && d <= 1000))) return false;
    out = d;
    return true;
}

// Returns an error text, empty when fine.
inline std::string ParseOptions(const std::vector<std::string>& a, Options& o) {
    bool size = false;
    for (size_t i = 0; i < a.size(); ++i) {
        const std::string& k = a[i];
        if (k == "--bench") { o.bench = true; continue; }
        if (k == "--list-gpus") { o.listGpus = true; continue; }
        if (k == "--list-windows") { o.listWindows = true; continue; }
        if (k == "--capture-cursor") { o.captureCursor = true; continue; }
        if (k == "--no-clip-cursor") { o.clipCursor = false; continue; }
        if (k == "--upscale") { o.upscale = true; continue; }
        if (k == "--always-active") { o.alwaysActive = true; continue; }
        if (k == "--show-in-capture") { o.showInCapture = true; continue; }
        if (k == "--frame-times") { o.frameTimes = true; continue; }
        if (i + 1 >= a.size()) return "missing value for " + k;
        const std::string& v = a[++i];
        long n = 0;
        if (k == "--hwnd") o.hwnd = std::strtoull(v.c_str(), nullptr, 0);
        else if (k == "--mode") { o.mult = ParseMode(v); if (o.mult < 0) return "bad --mode " + v; }
        else if (k == "--target-fps") { if (!ParseTarget(v, o.targetFps)) return "--target-fps must be 0 or 10..1000"; }
        else if (k == "--max-mul") { if (!ParseWhole(v, 2, 8, n)) return "--max-mul must be 2..8"; o.maxMul = int(n); }
        else if (k == "--quality") {
            bool ok = false;
            for (Mode m : {Mode::Light, Mode::Performance, Mode::Balanced, Mode::Quality})
                if (v == ModeName(m)) { o.quality = m; ok = true; }
            if (!ok) return "bad --quality " + v;
        } else if (k == "--sharpness") {
            o.sharpness = float(std::atof(v.c_str()));
            if (o.sharpness < 0 || o.sharpness > 1) return "--sharpness must be 0..1";
        } else if (k == "--gen-gpu") {
            if (v != "same" && v != "igpu" && v != "warp" && !ParseWhole(v, 0, 63, n)) return "bad --gen-gpu " + v;
            o.genGpu = v;
        } else if (k == "--capture") { if (v != "wgc" && v != "dxgi") return "bad --capture " + v; o.capture = v; }
        else if (k == "--gpu-priority") {
            if (v != "auto" && v != "off" && !ParseWhole(v, 0, 5, n)) return "bad --gpu-priority " + v;
            o.gpuPriority = v;
        } else if (k == "--parent-pid") {
            const unsigned long long pid = std::strtoull(v.c_str(), nullptr, 10);
            if (pid == 0 || pid > 0xFFFFFFFFull) return "bad --parent-pid " + v;
            o.parentPid = uint32_t(pid);
        } else if (k == "--stats-ms") { const int ms = std::atoi(v.c_str()); o.statsMs = ms < 100 ? 100 : ms; }
        else if (k == "--shader-dir") o.shaderDir = v;
        else if (k == "--bench-load") { if (!ParseWhole(v, 1, 60, n)) return "--bench-load must be 1..60 seconds"; o.benchLoadSec = int(n); }
        else if (k == "--bench-width" || k == "--bench-height") {
            if (!ParseWhole(v, 64, 8192, n)) return k + " must be 64..8192";
            (k == "--bench-width" ? o.benchW : o.benchH) = unsigned(n);
            size = true;
        } else return "unknown option " + k;
    }
    if (o.BenchMode()) {
        if (o.bench && o.benchLoadSec > 0) return "use --bench or --bench-load, not both";
        if (o.listGpus || o.listWindows) return "--bench cannot be combined with --list-gpus or --list-windows";
        if (o.benchW == 0 || o.benchH == 0) return "--bench-width and --bench-height are required";
        return {};
    }
    if (size) return "--bench-width and --bench-height need --bench or --bench-load";
    if (!o.listGpus && !o.listWindows && o.hwnd == 0) return "--hwnd is required";
    return {};
}

}  // namespace sbfe2
