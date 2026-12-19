// Variant C, step 1: patch inverse search (after Kroeger et al., ECCV 2016, "Fast
// Optical Flow using Dense Inverse Search"). One thread per patch (size blockSize,
// stride `stride`). Initial vector: best of parent flow x2, the block field (when
// bound), previous pair's flow, zero and, at the coarsest level, the winner of an integer
// full search (sb2_flow_coarse) that both directions agree on; the best by mean-normalized
// SSD. Then inverse-compositional Gauss-Newton (Baker & Matthews, IJCV 2004) on the translation.
// Output: xy = flow (level px), z = mean abs residual, w = 1.
#include "sb2_common.hlsli"

Texture2D<float>  SrcL     : register(t0);
Texture2D<float>  DstL     : register(t1);
Texture2D<float4> ParentF  : register(t2);   // dense flow of the coarser level
Texture2D<float4> Temporal : register(t3);   // dense finest flow of the previous pair
Texture2D<float4> Blocks   : register(t4);   // block field of the same direction (finest level px)
Texture2D<float4> Coarse   : register(t5);   // coarsest level: full-search winner per patch (sb2_flow_coarse)
Texture2D<float4> CoarseO  : register(t6);   // the same for the other direction
RWTexture2D<float4> OutPatch : register(u0);

float2 Origin(uint2 cell)
{
    uint ps = blockSize;
    return float2(min(cell * stride, lvlSize - ps));
}

float SrcAt(int2 p) { return SrcL.Load(int3(clamp(p, int2(0, 0), int2(lvlSize) - 1), 0)); }
float DstAt(float2 q) { return DstL.SampleLevel(LinearClamp, (q + 0.5) / float2(lvlSize), 0); }

float PatchMean(float2 o)
{
    float s = 0;
    uint ps = blockSize;
    [loop] for (uint y = 0; y < ps; ++y) [loop] for (uint x = 0; x < ps; ++x) s += SrcAt(int2(o) + int2(x, y));
    return s / float(ps * ps);
}

float Ssd(float2 o, float tm, float2 u)
{
    uint ps = blockSize;
    float im = 0;
    [loop] for (uint y = 0; y < ps; ++y) [loop] for (uint x = 0; x < ps; ++x) im += DstAt(o + float2(x, y) + u);
    im /= float(ps * ps);
    float s = 0;
    [loop] for (uint y2 = 0; y2 < ps; ++y2)
        [loop] for (uint x2 = 0; x2 < ps; ++x2)
        {
            float d = (DstAt(o + float2(x2, y2) + u) - im) - (SrcAt(int2(o) + int2(x2, y2)) - tm);
            s += d * d;
        }
    return s / float(ps * ps);
}

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint2 cell = id.xy;
    if (cell.x >= gridSize.x || cell.y >= gridSize.y) return;
    uint ps = blockSize;
    float2 o = Origin(cell);
    float2 center = o + 0.5 * float(ps);
    float tm = PatchMean(o);

    // initial candidates
    float2 cand[5];
    int nc = 0;
    if ((flags & F_COARSE) != 0)
    {
        // the full-search winner counts where the other direction's winner, at the patch it
        // points to, points back (on a cut some candidate always fits a little, but not both ways)
        float2 v = Coarse.Load(int3(cell, 0)).xy;
        int2 back = clamp(int2(round((center + v - 0.5 * float(ps)) / float(stride))), int2(0, 0), int2(gridSize) - 1);
        if (length(v + CoarseO.Load(int3(back, 0)).xy) <= 1.5) cand[nc++] = v;
    }
    if ((flags & F_PARENT) != 0)
    {
        uint pw, ph;
        ParentF.GetDimensions(pw, ph);
        cand[nc++] = ParentF.SampleLevel(LinearClamp, (center * 0.5) / float2(pw, ph), 0).xy * 2.0;
    }
    cand[nc++] = float2(0, 0);
    if ((flags & F_BLOCK) != 0)
    {
        float s = float(1u << level);
        uint bw, bh;
        Blocks.GetDimensions(bw, bh);
        int2 c = min(int2(center * s / misc.y), int2(bw, bh) - 1);
        cand[nc++] = Blocks.Load(int3(c, 0)).xy / s;
    }
    if ((flags & F_TEMPORAL) != 0)
    {
        uint tw, th;
        Temporal.GetDimensions(tw, th);
        float s = float(1u << level);
        cand[nc++] = Temporal.SampleLevel(LinearClamp, (center * s) / float2(tw, th), 0).xy / s;
    }
    float2 u = cand[0];
    float best = Ssd(o, tm, u);
    [loop] for (int k = 1; k < nc; ++k)
    {
        float c = Ssd(o, tm, cand[k]);
        if (c < best) { best = c; u = cand[k]; }
    }

    // Hessian of the template (central differences)
    float h11 = 1e-4, h12 = 0, h22 = 1e-4;
    [loop] for (uint y = 0; y < ps; ++y)
        [loop] for (uint x = 0; x < ps; ++x)
        {
            int2 p = int2(o) + int2(x, y);
            float gx = 0.5 * (SrcAt(p + int2(1, 0)) - SrcAt(p - int2(1, 0)));
            float gy = 0.5 * (SrcAt(p + int2(0, 1)) - SrcAt(p - int2(0, 1)));
            h11 += gx * gx; h12 += gx * gy; h22 += gy * gy;
        }
    float det = h11 * h22 - h12 * h12;
    float res = 0;
    [loop] for (uint it = 0; it < iters; ++it)
    {
        float im = 0;
        [loop] for (uint y = 0; y < ps; ++y) [loop] for (uint x = 0; x < ps; ++x) im += DstAt(o + float2(x, y) + u);
        im /= float(ps * ps);
        float b1 = 0, b2 = 0;
        res = 0;
        [loop] for (uint y2 = 0; y2 < ps; ++y2)
            [loop] for (uint x2 = 0; x2 < ps; ++x2)
            {
                int2 p = int2(o) + int2(x2, y2);
                float gx = 0.5 * (SrcAt(p + int2(1, 0)) - SrcAt(p - int2(1, 0)));
                float gy = 0.5 * (SrcAt(p + int2(0, 1)) - SrcAt(p - int2(0, 1)));
                float e = (DstAt(float2(p) + u) - im) - (SrcAt(p) - tm);
                b1 += gx * e; b2 += gy * e;
                res += abs(e);
            }
        if (det < 1e-8) break;   // no texture: keep the candidate
        float2 du = float2(h22 * b1 - h12 * b2, h11 * b2 - h12 * b1) / det;
        du = clamp(du, -2.0, 2.0);
        u -= du;
        if (dot(du, du) < 1e-4) break;
    }
    OutPatch[cell] = float4(u, res / float(ps * ps), 1);
}
