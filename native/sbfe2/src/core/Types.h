// SB Frame Engine 2.0 - shared plain types (no Windows dependencies).
#pragma once
#include <array>
#include <cstdint>
#include <string>
#include <vector>

namespace sbfe2 {

// Engine variants: separate implementations behind the same interfaces.
enum class Variant : int {
    Blend = 0,        // A: fixed-ratio blend, no motion
    Block = 1,        // B: multi-resolution block matching
    Flow = 2,         // C: bidirectional dense optical flow
    Extrapolate = 3,  // D: prediction past the newest frame
    Fusion = 6,       // G: block and / or flow fields fused per pixel, several hypotheses per output pixel
    Repeat = 9,       // harness reference only: show the nearest real frame
    Shipping = 10,    // harness reference only: the current shipping engine (read-only build)
};

// Cost steps, cheapest first. The user picks the highest one; measured GPU time may lower it.
enum class Mode : int { Light = 0, Performance = 1, Balanced = 2, Quality = 3, LowLatency = 10 };

inline const char* VariantName(Variant v) {
    switch (v) {
        case Variant::Blend: return "A-blend";
        case Variant::Block: return "B-block";
        case Variant::Flow: return "C-flow";
        case Variant::Extrapolate: return "D-extrap";
        case Variant::Fusion: return "G-fusion";
        case Variant::Repeat: return "R-repeat";
        case Variant::Shipping: return "S-shipping";
    }
    return "?";
}

// Names of the command line (--quality) for the four steps.
inline const char* ModeName(Mode m) {
    switch (m) {
        case Mode::Light: return "low";
        case Mode::Performance: return "performance";
        case Mode::Balanced: return "balanced";
        case Mode::Quality: return "quality";
        case Mode::LowLatency: return "low-latency";
    }
    return "?";
}

// Supported multipliers (output frames per source frame).
constexpr std::array<int, 6> kMultipliers = {2, 3, 4, 5, 6, 8};
constexpr int kMaxMultiplier = 8;

inline bool IsSupportedMultiplier(int m) {
    for (int k : kMultipliers) if (k == m) return true;
    return false;
}

// Fixed phases for a multiplier: k / M for k = 1 .. M-1. They depend on M only.
inline std::vector<float> FixedPhases(int multiplier) {
    std::vector<float> p;
    if (multiplier < 2) return p;
    for (int k = 1; k < multiplier; ++k) p.push_back(float(k) / float(multiplier));
    return p;
}

}  // namespace sbfe2
