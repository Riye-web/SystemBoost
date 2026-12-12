// SB Frame Engine 2.0 - C++ mirror of cbuffer Params (shaders/sb2_common.hlsli).
#pragma once
#include <cstdint>

namespace sbfe2 {

struct Params {
    uint32_t capSize[2], procSize[2];
    uint32_t lvlSize[2], gridSize[2];
    uint32_t parentSize[2], blockSize, flags;
    int32_t radius; uint32_t iters; float lam, zeroBias;
    float phase, alpha, fieldUv[2];
    float fbSigma, fbSigmaK, costSigma, splitGain;
    uint32_t level, stride, fpIters, hdr;
    float misc[4];
};
static_assert(sizeof(Params) == 128, "Params layout must match sb2_common.hlsli");

enum : uint32_t {
    F_COARSE = 1, F_FINEST = 2, F_TEMPORAL = 4, F_PARENT = 8, F_FLOW = 16, F_BLOCK = 32, F_HYPO = 64, F_HOLD = 128,
};

}  // namespace sbfe2
