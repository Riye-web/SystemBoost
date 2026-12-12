// SB live engine - stdout lines (pure, no Windows dependencies). One JSON object per line,
// the same types and field names the app's parser reads today (FrameGenEngine.cs, MeasureRunner.cs,
// FgBenchProtocol.cs). Numbers are written with '.' whatever the locale.
#pragma once
#include <charconv>
#include <cmath>
#include <cstdint>
#include <string>
#include <vector>

namespace sbfe2 {

class JsonLine {
public:
    explicit JsonLine(const char* type) { s_ = "{\"type\":"; Quote(type); }
    JsonLine& Num(const char* k, double v, int decimals = 2) {
        Key(k);
        if (!std::isfinite(v)) v = 0;
        char b[64];
        const auto r = std::to_chars(b, b + sizeof b, v, std::chars_format::fixed, decimals);
        if (r.ec == std::errc()) s_.append(b, r.ptr); else s_ += '0';
        return *this;
    }
    JsonLine& Int(const char* k, int64_t v) { Key(k); s_ += std::to_string(v); return *this; }
    JsonLine& Bool(const char* k, bool v) { Key(k); s_ += v ? "true" : "false"; return *this; }
    JsonLine& Str(const char* k, const std::string& v) { Key(k); Quote(v); return *this; }
    JsonLine& Raw(const char* k, const std::string& json) { Key(k); s_ += json; return *this; }
    JsonLine& Nums(const char* k, const std::vector<double>& v) {
        Key(k);
        s_ += '[';
        for (size_t i = 0; i < v.size(); ++i) {
            char b[48];
            const auto r = std::to_chars(b, b + sizeof b, v[i], std::chars_format::fixed, 3);
            if (i) s_ += ',';
            s_.append(b, r.ptr);
        }
        s_ += ']';
        return *this;
    }
    std::string End() const { return s_ + "}"; }

private:
    void Key(const char* k) { s_ += ','; Quote(k); s_ += ':'; }
    void Quote(const std::string& v) {
        s_ += '"';
        for (const char c : v) {
            const unsigned char u = static_cast<unsigned char>(c);
            if (c == '"' || c == '\\') { s_ += '\\'; s_ += c; }
            else if (u < 0x20) s_ += ' ';
            else s_ += c;
        }
        s_ += '"';
    }
    std::string s_;
};

inline std::string MessageLine(const char* type, const std::string& msg) { return JsonLine(type).Str("msg", msg).End(); }
inline std::string AliveLine() { return "{\"type\":\"alive\"}"; }   // compared as a whole by the app's watchdog
inline std::string ExitLine() { return "{\"type\":\"exit\"}"; }

struct StatsData {
    double srcFps = 0, outFps = 0, refreshHz = 0, latencyMs = 0, genMs = 0, analyzeMs = 0, gpuMs = 0;
    int mode = 1, multiplier = 1;           // mode: 0 auto, 1 off, 2..8; multiplier: the one in force
    uint64_t srcFrames = 0, outFrames = 0, shownFrames = 0, late = 0;
    double clockSec = 0, measuredSec = 0, activeSec = 0, intervalMs = 0, p10 = 0, p50 = 0, p90 = 0;
    int presents = 0;
    double presentMs = 0, maxPresentMs = 0;
    const char* state = "off";              // off | upscale | shown
    const char* quality = "balanced";
    bool tooSlow = false;
    const std::vector<double>*src = nullptr, *out = nullptr;   // frame gaps (--frame-times)
    uint64_t srcCut = 0, outCut = 0;
};

inline std::string StatsLine(const StatsData& d) {
    JsonLine j("stats");
    j.Num("srcFps", d.srcFps, 1).Num("outFps", d.outFps, 1).Num("multiplier", d.srcFps > 0.5 ? d.outFps / d.srcFps : 0)
        .Int("mode", d.mode).Num("refreshHz", d.refreshHz).Num("delayMs", d.latencyMs, 1).Num("addedLatencyMs", d.latencyMs, 1)
        .Num("genMs", d.genMs).Num("analyzeMs", d.analyzeMs).Num("transferMs", 0).Int("late", int64_t(d.late)).Int("skipped", 0)
        .Int("srcFrames", int64_t(d.srcFrames)).Int("outFrames", int64_t(d.outFrames)).Int("repeatFrames", 0)
        .Int("shownFrames", int64_t(d.shownFrames)).Num("clockSec", d.clockSec, 4).Num("measuredSec", d.measuredSec, 3)
        .Num("activeSec", d.activeSec, 3).Int("divider", 1).Num("intervalMs", d.intervalMs, 3).Num("p10Ms", d.p10, 3)
        .Num("p50Ms", d.p50, 3).Num("p90Ms", d.p90, 3).Int("presents", d.presents).Num("waitMs", 0)
        .Num("presentMs", d.presentMs).Num("maxPresentMs", d.maxPresentMs).Num("aloneFps", 0, 1).Bool("idle", false)
        .Int("gpuBusy", 0).Bool("trial", false).Str("state", d.state).Str("engine", "sbfe2").Str("quality", d.quality)
        .Int("fixedMultiplier", d.multiplier).Num("gpuMs", d.gpuMs).Bool("tooSlow", d.tooSlow);
    if (d.src && d.out)
        j.Nums("srcMs", *d.src).Nums("outMs", *d.out).Int("srcCut", int64_t(d.srcCut)).Int("outCut", int64_t(d.outCut));
    return j.End();
}

// A cost step down. The app shows its own text for it.
inline std::string StepDownLine(const char* quality) { return JsonLine("fit").Str("quality", quality).End(); }
// The cheapest step is still too slow: generation goes on, the app can offer to switch it off.
// A plain warning on purpose: the app answers {"type":"fit","stopped":true} by lowering the game's frame
// rate and switching generation on again by itself, and here only the user may do that.
inline std::string TooSlowLine() {
    return JsonLine("warning").Str("msg", "이 그래픽카드로는 가장 가벼운 단계도 느려요. 프레임 생성은 계속 켜져 있어요. 게임이 끊기면 프레임 생성을 꺼 주세요.")
        .Bool("tooSlow", true).End();
}

inline std::string BenchLine(const char* quality, unsigned w, unsigned h, double analyzeMs, double genMs, const std::string& gpu) {
    return JsonLine("bench").Str("quality", quality).Int("width", w).Int("height", h).Num("analyzeMs", analyzeMs, 3)
        .Num("genMs", genMs, 3).Str("gpu", gpu).End();
}
inline std::string BenchLoadLine(int sec, double framesPerSec, const std::string& gpu) {
    return JsonLine("bench_load").Int("sec", sec).Num("framesPerSec", framesPerSec, 1).Str("gpu", gpu).End();
}

// Gaps between frames for --frame-times: timestamps in, milliseconds out.
class GapList {
public:
    static constexpr size_t kMax = 4000;
    void Add(double t) {
        if (last_ >= 0 && t > last_) { if (ms.size() < kMax) ms.push_back((t - last_) * 1000.0); else ++cut; }
        if (t > last_) last_ = t;
    }
    void Break() { last_ = -1; }
    void Clear() { ms.clear(); cut = 0; }
    std::vector<double> ms;
    uint64_t cut = 0;

private:
    double last_ = -1;
};

}  // namespace sbfe2
