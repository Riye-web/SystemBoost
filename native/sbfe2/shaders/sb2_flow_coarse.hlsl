// Variant C, coarsest level only: integer full search over +-radius for every patch
// (size 8, stride `stride`, the patches of sb2_flow_patch). One thread group per patch:
// the patch and its search window are read once into group memory, the candidates are
// shared among the threads, the lowest mean-normalized SSD wins (a small preference for
// shorter vectors). Run for both directions; sb2_flow_patch takes the winner as one more
// starting candidate where the other direction's winner points back to it, so a motion
// larger than one Gauss-Newton step at this level is still found.
// Output: xy = vector (level px).
#include "sb2_common.hlsli"

#define P 8
#define MAXR 12
#define WIN (P + 2 * MAXR)

Texture2D<float> SrcL : register(t0);
Texture2D<float> DstL : register(t1);
RWTexture2D<float4> OutCoarse : register(u0);

groupshared float gSrc[P * P];
groupshared float gDst[WIN * WIN];
groupshared float gCost[64];
groupshared uint gBest[64];

[numthreads(64, 1, 1)]
void main(uint3 gid : SV_GroupID, uint gi : SV_GroupIndex)
{
    uint2 cell = gid.xy;   // dispatched as gridSize groups
    int R = clamp(radius, 0, MAXR);
    int W = P + 2 * R;
    int2 o = int2(min(cell * stride, lvlSize - P));
    int2 hi = int2(lvlSize) - 1;
    gSrc[gi] = SrcL.Load(int3(clamp(o + int2(gi % P, gi / P), int2(0, 0), hi), 0));
    for (uint i = gi; i < uint(W * W); i += 64)
        gDst[i] = DstL.Load(int3(clamp(o - R + int2(i % uint(W), i / uint(W)), int2(0, 0), hi), 0));
    GroupMemoryBarrierWithGroupSync();

    uint side = uint(2 * R + 1);
    float bestC = 1e30;
    uint best = uint(R) * side + uint(R);   // zero vector
    for (uint c = gi; c < side * side; c += 64)
    {
        int dx = int(c % side), dy = int(c / side);   // window offset of the candidate
        float s1 = 0, s2 = 0;
        [unroll] for (int y = 0; y < P; ++y)
            [unroll] for (int x = 0; x < P; ++x)
            {
                float d = gDst[(dy + y) * W + dx + x] - gSrc[y * P + x];
                s1 += d; s2 += d * d;
            }
        float cost = (s2 - s1 * s1 / float(P * P)) / float(P * P) + 2e-6 * float(abs(dx - R) + abs(dy - R));
        if (cost < bestC) { bestC = cost; best = c; }
    }
    gCost[gi] = bestC;
    gBest[gi] = best;
    GroupMemoryBarrierWithGroupSync();
    [unroll] for (uint s = 32; s > 0; s >>= 1)
    {
        if (gi < s && (gCost[gi + s] < gCost[gi] || (gCost[gi + s] == gCost[gi] && gBest[gi + s] < gBest[gi])))
        {
            gCost[gi] = gCost[gi + s];
            gBest[gi] = gBest[gi + s];
        }
        GroupMemoryBarrierWithGroupSync();
    }
    if (gi == 0) OutCoarse[cell] = float4(float(int(gBest[0] % side) - R), float(int(gBest[0] / side) - R), 0, 0);
}
