// SB Frame Engine 2.0 - mode profiles (pure). Each mode is a real difference in
// algorithm and compute, not a label.
#pragma once
#include "Types.h"

namespace sbfe2 {

struct ModeProfile {
    Mode mode = Mode::Balanced;
    Variant variant = Variant::Fusion;
    bool useBlock = true;      // block field estimated
    bool useFlow = true;       // dense flow estimated
    int procFactor = 2;        // analysis resolution = capture / procFactor
    int blockSize = 8;         // block size at the finest level
    int searchRadius = 5;      // full-search radius at the coarsest level
    int refineIters = 1;       // 3x3 refinement rounds per level
    bool bidirectional = true; // backward block field estimated separately (else negated forward)
    bool variableBlocks = true;   // every 8x8 block split into 4x4 cells, over the whole frame
    int lkIters = 0;           // dense flow: Gauss-Newton iterations per patch
    int smoothIters = 0;       // dense flow: edge-aware variational (Jacobi) iterations per level
    int patchStride = 4;       // dense flow: patch spacing
    bool blockSeedsFlow = true;   // dense flow: block vector as one more starting candidate
    bool temporalCandidate = false;   // previous pair's vectors as one more search candidate (off: a pair's
                                      // picture depends on its two frames only)
    int fpIters = 2;           // fixed-point iterations of the lookup at phase t
    bool fuse = false;         // per-pixel fusion of the fields (dense result)
    bool synth = false;        // several hypotheses per output pixel
    bool neighbours = false;   // synth: four more hypotheses from the surroundings
    bool regionHold = true;    // regional mismatch: nearer real frame, weighted per pixel
    float accelDamping = 0.5f; // extrapolation: weight of the acceleration term
};

inline ModeProfile ProfileFor(Mode m) {
    ModeProfile p;
    p.mode = m;
    switch (m) {
        // Measured 2026-12-12 (12 harness scenes at 60 fps, 5 at 30 fps; 1080p GPU timing). The dense flow alone
        // is cheapest and good at 60 fps but loses large motions at 30 fps; Balanced and Quality add a one-way
        // block search that seeds the flow and joins the per-pixel fusion.
        case Mode::Light:
            p.useBlock = false; p.blockSeedsFlow = false; p.procFactor = 4; p.lkIters = 1; p.smoothIters = 0; p.fpIters = 1;
            p.fuse = true; p.synth = true;
            break;
        case Mode::Performance:
            p.useBlock = false; p.blockSeedsFlow = false; p.procFactor = 4; p.lkIters = 2; p.smoothIters = 1; p.fpIters = 1;
            p.fuse = true; p.synth = true;
            break;
        case Mode::Balanced:
            p.useBlock = true; p.blockSeedsFlow = true; p.bidirectional = false; p.variableBlocks = false; p.searchRadius = 4;
            p.procFactor = 4; p.lkIters = 1; p.smoothIters = 0; p.fpIters = 1; p.fuse = true; p.synth = true;
            break;
        case Mode::Quality:
            p.useBlock = true; p.blockSeedsFlow = true; p.bidirectional = false; p.variableBlocks = false; p.searchRadius = 4;
            p.procFactor = 2; p.lkIters = 1; p.smoothIters = 0; p.fpIters = 1; p.fuse = true; p.synth = true;
            break;
        case Mode::LowLatency:
            p.variant = Variant::Extrapolate; p.useFlow = false; p.procFactor = 2;
            break;
    }
    return p;
}

// Plain variants at the Balanced parameters (harness comparison).
inline ModeProfile WithVariant(ModeProfile p, Variant v) {
    p.variant = v;
    p.fuse = p.synth = p.neighbours = false;
    p.useBlock = v == Variant::Block || v == Variant::Extrapolate;
    p.useFlow = v == Variant::Flow;
    p.blockSeedsFlow = false;
    if (v == Variant::Flow) { p.lkIters = 4; p.smoothIters = 6; }
    if (v == Variant::Blend) p.regionHold = false;
    return p;
}

}  // namespace sbfe2
