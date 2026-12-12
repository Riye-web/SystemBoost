// Motion fusion: one vector per analysis pixel, chosen by image evidence only.
// Candidates at pixel x of the source frame: the dense flow at x (F_FLOW), the
// vectors of the four nearest block cells (F_BLOCK) and the zero vector. Each is
// scored by the photometric error of a small window around x; the dense flow gets a
// small advantage because it is smoother. No candidate is judged by its likeness to
// another vector, and there is no frame-wide vector.
// Output: xy = vector (proc px), z = window error of the winner, w = match confidence.
#include "sb2_common.hlsli"

Texture2D<float>  SrcL : register(t0);
Texture2D<float>  DstL : register(t1);
Texture2D<float4> Flow : register(t2);   // dense, proc px
Texture2D<float4> Blk  : register(t3);   // cells of blockSize proc px, gridSize cells
RWTexture2D<float4> OutField : register(u0);

// 13 taps: 3x3 plus four at distance 2
static const int2 TAP[13] = {
    int2(0, 0), int2(-1, 0), int2(1, 0), int2(0, -1), int2(0, 1), int2(-1, -1), int2(1, -1), int2(-1, 1), int2(1, 1),
    int2(-2, 0), int2(2, 0), int2(0, -2), int2(0, 2) };

static float gSrc[13];

float Err(int2 x, float2 v)
{
    float s = 0;
    float2 inv = 1.0 / float2(procSize);
    float2 c = float2(x) + v + 0.5;
    [unroll] for (int i = 0; i < 13; ++i) s += abs(gSrc[i] - DstL.SampleLevel(LinearClamp, (c + float2(TAP[i])) * inv, 0));
    float2 o = max(max(-c, c - float2(procSize)), 0);   // outside the frame: no evidence
    return s / 13.0 + 0.02 * saturate(o.x + o.y);
}

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= procSize.x || id.y >= procSize.y) return;
    int2 x = int2(id.xy);
    [unroll] for (int i = 0; i < 13; ++i) gSrc[i] = SrcL.Load(int3(clamp(x + TAP[i], int2(0, 0), int2(procSize) - 1), 0));

    float2 best = 0;
    float e0 = Err(x, best);
    float bestC = e0 + zeroBias, bestE = e0;
    if ((flags & F_FLOW) != 0)
    {
        float2 f = Flow.Load(int3(x, 0)).xy;
        float e = Err(x, f);
        if (e - lam < bestC) { bestC = e - lam; bestE = e; best = f; }
    }
    if ((flags & F_BLOCK) != 0)
    {
        float2 g = (float2(x) + 0.5) / float(blockSize) - 0.5;
        int2 c0 = int2(floor(g));
        [loop] for (int k = 0; k < 4; ++k)
        {
            int2 c = clamp(c0 + int2(k & 1, k >> 1), int2(0, 0), int2(gridSize) - 1);
            float2 v = Blk.Load(int3(c, 0)).xy;
            float e = Err(x, v);
            if (e < bestC) { bestC = e; bestE = e; best = v; }
        }
    }
    OutField[id.xy] = float4(best, bestE, exp(-bestE / costSigma));
}
