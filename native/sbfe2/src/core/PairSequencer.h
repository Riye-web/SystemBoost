// SB Frame Engine 2.0 - arrival-order pairing (pure, no Windows dependencies).
//
// Every source frame is paired with the frame that arrived just before it, and with
// nothing else. Every pair gets the same plan: the intermediates at the fixed phases
// k/M, then the real frame. The plan takes no input from the picture, from the display
// or from the length of the gap: a pair after a long pause is planned like any other.
// Only the first frame (after a start or a size change) has no predecessor.
#pragma once
#include "Types.h"
#include <cstdint>
#include <vector>

namespace sbfe2 {

struct PairPlan {
    uint64_t prevSeq = 0, curSeq = 0;
    bool pair = false;            // false only for the first frame
    std::vector<float> phases;    // fixed phases to generate, in order
};

class PairSequencer {
public:
    void Reset() { count_ = 0; }

    // A source frame arrived (arrival order = call order).
    PairPlan OnArrival(int multiplier) {
        PairPlan p;
        p.curSeq = count_;
        p.prevSeq = count_ > 0 ? count_ - 1 : 0;
        p.pair = count_ > 0;
        ++count_;
        if (p.pair) p.phases = FixedPhases(multiplier);
        return p;
    }
    uint64_t Count() const { return count_; }

private:
    uint64_t count_ = 0;
};

}  // namespace sbfe2
