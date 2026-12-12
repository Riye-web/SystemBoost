// SB Frame Engine 2.0 - constants shared by all compute shaders.
// Mirror: struct Params in src/gpu/Params.h (16-byte rows, keep in sync).
#ifndef SB2_COMMON_HLSLI
#define SB2_COMMON_HLSLI

cbuffer Params : register(b0)
{
    uint2  capSize;      // capture (frame) size
    uint2  procSize;     // analysis size (finest pyramid level)
    uint2  lvlSize;      // size of the level being processed
    uint2  gridSize;     // cell grid written (or read) by this pass
    uint2  parentSize;   // cell grid of the coarser level
    uint   blockSize;    // block / patch / cell size in level pixels
    uint   flags;
    int    radius;       // full-search radius (coarsest level)
    uint   iters;        // refinement / Gauss-Newton / Jacobi iterations
    float  lam;          // smoothness penalty of candidate costs
    float  zeroBias;     // bias towards the zero vector
    float  phase;        // generation phase 0..1
    float  alpha;        // variational smoothness weight
    float2 fieldUv;      // proc px -> field uv
    float  fbSigma;      // consistency tolerance (proc px)
    float  fbSigmaK;     // consistency tolerance per px of motion
    float  costSigma;    // confidence fall-off of the match residual
    float  splitGain;    // variable blocks: required relative cost gain to split
    uint   level;        // pyramid level index
    uint   stride;       // patch stride (dense flow)
    uint   fpIters;      // fixed-point iterations of the lookup at phase t
    uint   hdr;          // 1 = float frames (values may exceed 1)
    float4 misc;         // pass specific, see each shader
};

// flags
#define F_COARSE      1u
#define F_FINEST      2u
#define F_TEMPORAL    4u
#define F_PARENT      8u
#define F_FLOW        16u    // fusion: a dense flow is bound
#define F_BLOCK       32u    // fusion: a block field is bound
#define F_HYPO        64u    // synthesis: extra hypotheses from the surroundings
#define F_HOLD        128u   // synthesis: regional mismatch map is bound

SamplerState LinearClamp : register(s0);

static const float3 LUMA_W = float3(0.2126, 0.7152, 0.0722);

float LumaOf(float3 c)
{
    float y = dot(max(c, 0), LUMA_W);
    return hdr != 0 ? y / (1.0 + y) : y;   // float frames: compress so costs stay comparable
}

#endif
