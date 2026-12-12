// SB cost control (pure, no Windows dependencies).
//
// Generation is on while the user has it on, with the multiplier the user chose. This class
// can do one thing: lower the analysis cost one step when the measured GPU time of a batch
// stays too close to the source interval. Multiplier, phases and pairing do not change. At
// the lowest step it only reports "too slow", once, so the app can tell the user; the engine
// keeps running. It never raises the cost, never switches generation on or off, and has no
// input from the picture.
#pragma once
#include "../core/Types.h"

namespace sbfe2 {

struct CostConfig {
    double share = 0.90;       // GPU time / source interval above this counts as too slow
    double holdSec = 3.0;      // for this long without a break
    double settleSec = 1.5;    // after a start or a step: shaders and clocks settle, nothing is judged
};

enum class CostAction { None, StepDown, TooSlow };

class CostController {
public:
    explicit CostController(const CostConfig& c = {}) : cfg_(c) {}

    // The user switched generation on or chose a multiplier: back to the chosen cost.
    void UserStart(Mode chosen, double now) {
        mode_ = chosen;
        tooSlow_ = false;
        Settle(now);
    }
    Mode Current() const { return mode_; }
    bool TooSlow() const { return tooSlow_; }

    // One batch finished on the GPU: gpuMs from its start to its completion, measured.
    CostAction OnBatch(double now, double gpuMs, double sourceInterval) {
        if (tooSlow_ || now < settled_) return CostAction::None;
        if (!(sourceInterval > 0 && gpuMs > cfg_.share * sourceInterval * 1000.0)) { since_ = -1; return CostAction::None; }
        if (since_ < 0) since_ = now;
        if (now - since_ < cfg_.holdSec) return CostAction::None;
        if (mode_ == Mode::Light) { tooSlow_ = true; return CostAction::TooSlow; }
        mode_ = Mode(int(mode_) - 1);
        Settle(now);
        return CostAction::StepDown;
    }

private:
    void Settle(double now) { settled_ = now + cfg_.settleSec; since_ = -1; }
    CostConfig cfg_;
    Mode mode_ = Mode::Balanced;
    bool tooSlow_ = false;
    double settled_ = 0, since_ = -1;
};

// The multiplier is the user's. "auto" is accepted from the command line for the app's sake and
// means the last multiplier the user chose, x2 when there is none. Nothing measured enters here.
class UserMultiplier {
public:
    static constexpr int kDefault = 2;
    void Set(int mode) {          // 0 auto, 1 off, 2..8
        off_ = mode == 1;
        if (mode >= 2) chosen_ = mode;
    }
    bool Off() const { return off_; }
    int Value() const { return off_ ? 1 : chosen_; }

private:
    int chosen_ = kDefault;
    bool off_ = false;
};

}  // namespace sbfe2
