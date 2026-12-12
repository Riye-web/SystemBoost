// Variant B (variable block size): every block of the finest field is split into
// 2x2 sub-blocks; a sub-block takes a neighbour's vector only when that lowers
// its error by more than splitGain (relative). Sub-pixel vectors, bilinear cost.
// blockSize = sub-block size (finest level px); InField grid = 2x coarser.
#include "sb2_common.hlsli"

Texture2D<float>  SrcL    : register(t0);
Texture2D<float>  DstL    : register(t1);
Texture2D<float4> InField : register(t2);
RWTexture2D<float4> OutField : register(u0);

float SubCost(uint2 sb, float2 v)
{
    float s = 0;
    uint bs = blockSize;
    float2 inv = 1.0 / float2(lvlSize);
    [loop] for (uint y = 0; y < bs; ++y)
        [loop] for (uint x = 0; x < bs; ++x)
        {
            int2 p = min(int2(sb * bs + uint2(x, y)), int2(lvlSize) - 1);
            float2 q = float2(p) + v;
            float d;
            if (any(q < -0.5) || any(q > float2(lvlSize) - 0.5)) d = 0.25;
            else d = abs(SrcL.Load(int3(p, 0)) - DstL.SampleLevel(LinearClamp, (q + 0.5) * inv, 0));
            s += d;
        }
    return s / float(bs * bs);
}

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint2 sb = id.xy;
    if (sb.x >= gridSize.x || sb.y >= gridSize.y) return;
    int2 pc = min(int2(sb / 2), int2(parentSize) - 1);
    float4 own = InField.Load(int3(pc, 0));
    float bestE = SubCost(sb, own.xy);
    float2 best = own.xy;
    float ownE = bestE;
    // the neighbours on the side of this sub-block first matter most; test all 8
    [unroll] for (int dy = -1; dy <= 1; ++dy)
        [unroll] for (int dx = -1; dx <= 1; ++dx)
        {
            if (dx == 0 && dy == 0) continue;
            int2 n = clamp(pc + int2(dx, dy), int2(0, 0), int2(parentSize) - 1);
            float2 v = InField.Load(int3(n, 0)).xy;
            float e = SubCost(sb, v);
            if (e < bestE) { bestE = e; best = v; }
        }
    if (bestE > ownE * (1.0 - splitGain)) { best = own.xy; bestE = ownE; }
    OutField[sb] = float4(best, bestE, exp(-bestE / costSigma));
}
