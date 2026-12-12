// Variant B: 3x3 vector median, error recompute; at the finest level parabolic
// sub-pixel refinement and match confidence.
// Output: xy = vector (level px), z = mean abs error, w = match confidence.
#include "sb2_common.hlsli"

Texture2D<float>  SrcL    : register(t0);
Texture2D<float>  DstL    : register(t1);
Texture2D<float4> InField : register(t2);
RWTexture2D<float4> OutField : register(u0);

float BlockCost(uint2 blk, int2 v)
{
    float s = 0;
    uint bs = blockSize;
    [loop] for (uint y = 0; y < bs; ++y)
    {
        [loop] for (uint x = 0; x < bs; ++x)
        {
            int2 p = min(int2(blk * bs + uint2(x, y)), int2(lvlSize) - 1);
            int2 q = p + v;
            float d;
            if (any(q < 0) || any(q >= int2(lvlSize))) d = 0.25;
            else d = abs(SrcL.Load(int3(p, 0)) - DstL.Load(int3(q, 0)));
            s += d;
        }
    }
    return s / float(bs * bs);
}

float Median9(float v[9])
{
    [unroll] for (int i = 0; i <= 4; ++i)
    {
        int m = i;
        [unroll] for (int j = i + 1; j < 9; ++j) if (v[j] < v[m]) m = j;
        float t = v[i]; v[i] = v[m]; v[m] = t;
    }
    return v[4];
}

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint2 blk = id.xy;
    if (blk.x >= gridSize.x || blk.y >= gridSize.y) return;
    float vx[9], vy[9];
    int k = 0;
    [unroll] for (int dy = -1; dy <= 1; ++dy)
        [unroll] for (int dx = -1; dx <= 1; ++dx)
        {
            int2 i = clamp(int2(blk) + int2(dx, dy), int2(0, 0), int2(gridSize) - 1);
            float2 v = InField.Load(int3(i, 0)).xy;
            vx[k] = v.x; vy[k] = v.y; ++k;
        }
    int2 vm = int2(round(float2(Median9(vx), Median9(vy))));
    int2 vi = vm;
    float c0 = BlockCost(blk, vi);
    float2 v = float2(vi);
    float conf = 1;
    if ((flags & F_FINEST) != 0)
    {
        float a = BlockCost(blk, vi - int2(1, 0)), c = BlockCost(blk, vi + int2(1, 0));
        float den = a - 2 * c0 + c;
        if (den > 1e-6) v.x += clamp(0.5 * (a - c) / den, -0.5, 0.5);
        a = BlockCost(blk, vi - int2(0, 1)); c = BlockCost(blk, vi + int2(0, 1));
        den = a - 2 * c0 + c;
        if (den > 1e-6) v.y += clamp(0.5 * (a - c) / den, -0.5, 0.5);
        conf = exp(-c0 / costSigma);
    }
    OutField[blk] = float4(v, c0, conf);
}
