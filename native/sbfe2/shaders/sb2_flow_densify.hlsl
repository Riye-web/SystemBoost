// Variant C, step 2: dense flow from overlapping patches, each weighted by
// 1 / max(eps, |photometric error of that patch's vector at this pixel|) (DIS densification).
// Output: xy = flow (level px), z = residual, w = match confidence.
#include "sb2_common.hlsli"

Texture2D<float>  SrcL    : register(t0);
Texture2D<float>  DstL    : register(t1);
Texture2D<float4> Patches : register(t2);
RWTexture2D<float4> OutFlow : register(u0);

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= lvlSize.x || id.y >= lvlSize.y) return;
    int2 x = int2(id.xy);
    float i0 = SrcL.Load(int3(x, 0));
    int ps = int(blockSize), st = int(stride);
    uint2 ux = id.xy;
    int2 lo = int2(uint2(max(x - ps, int2(0, 0))) / uint(st));
    int2 hi = min(int2(ux / uint(st)) + 1, int2(gridSize) - 1);
    float2 acc = 0;
    float wsum = 0;
    [loop] for (int cy = lo.y; cy <= hi.y; ++cy)
        [loop] for (int cx = lo.x; cx <= hi.x; ++cx)
        {
            int2 c = int2(cx, cy);
            int2 o = min(c * st, int2(lvlSize) - ps);
            if (any(x < o) || any(x >= o + ps)) continue;
            float4 pt = Patches.Load(int3(c, 0));
            float i1 = DstL.SampleLevel(LinearClamp, (float2(x) + pt.xy + 0.5) / float2(lvlSize), 0);
            float w = 1.0 / max(abs(i1 - i0), 0.004);
            acc += w * pt.xy;
            wsum += w;
        }
    float2 u = wsum > 0 ? acc / wsum : Patches.Load(int3(min(int2(ux / uint(st)), int2(gridSize) - 1), 0)).xy;
    float r = abs(DstL.SampleLevel(LinearClamp, (float2(x) + u + 0.5) / float2(lvlSize), 0) - i0);
    OutFlow[id.xy] = float4(u, r, exp(-r / costSigma));
}
