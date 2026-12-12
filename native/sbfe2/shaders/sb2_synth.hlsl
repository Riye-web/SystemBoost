// Frame at the fixed phase t between A (t = 0) and B (t = 1), for every output pixel:
//  1. vector hypotheses through the pixel: fixed-point lookup in the A->B field and in
//     the B->A field, and (F_HYPO) lookups started from four neighbours;
//  2. each hypothesis is scored by how well A and B agree along it (small window);
//  3. the colours of all hypotheses are averaged with weights that fall off
//     with the square of that score; inside a hypothesis the two warped samples (Catmull-Rom) are mixed with
//     (1-t) : t and each side's confidence;
//  4. one unwarped source replaces the result at a pixel, never a mix: the newer frame
//     where A and B are the same there and no hypothesis explains the pixel better
//     (static display elements), and also where a whole region has no usable match
//     (Hold: a cut or a replaced part of the picture). There is no frame-wide decision.
// misc.x = score floor, misc.y = confidence floor, misc.z = neighbour distance (proc px), misc.w = static threshold
#include "sb2_common.hlsli"
#include "sb2_out.hlsli"

Texture2D<float4> FrameA : register(t0);
Texture2D<float4> FrameB : register(t1);
Texture2D<float4> FieldF : register(t2);   // A -> B at A positions, proc px; w = confidence
Texture2D<float4> FieldB : register(t3);   // B -> A at B positions
Texture2D<float>  LumA   : register(t4);
Texture2D<float>  LumB   : register(t5);
Texture2D<float>  Hold   : register(t6);

static const float2 TAP[5] = { float2(0, 0), float2(-1.5, -0.5), float2(0.5, -1.5), float2(1.5, 0.5), float2(-0.5, 1.5) };

static float2 gInvProc;

// Catmull-Rom colour lookup (Keys 1981) in five bilinear fetches; p in frame pixels
float3 Cubic(Texture2D<float4> f, float2 p)
{
    float2 inv = 1.0 / float2(capSize);
    float2 c = floor(p - 0.5) + 0.5, d = p - c;
    float2 w0 = d * (-0.5 + d * (1 - 0.5 * d)), w1 = 1 + d * d * (1.5 * d - 2.5);
    float2 w2 = d * (0.5 + d * (2 - 1.5 * d)), w3 = d * d * (0.5 * d - 0.5);
    float2 w12 = w1 + w2;
    float2 p0 = (c - 1) * inv, p12 = (c + w2 / w12) * inv, p3 = (c + 2) * inv;
    float3 m = f.SampleLevel(LinearClamp, p12, 0).rgb;
    float3 s = m * (w12.x * w12.y);
    s += f.SampleLevel(LinearClamp, float2(p12.x, p0.y), 0).rgb * (w12.x * w0.y);
    s += f.SampleLevel(LinearClamp, float2(p0.x, p12.y), 0).rgb * (w0.x * w12.y);
    s += f.SampleLevel(LinearClamp, float2(p3.x, p12.y), 0).rgb * (w3.x * w12.y);
    s += f.SampleLevel(LinearClamp, float2(p12.x, p3.y), 0).rgb * (w12.x * w3.y);
    return max(s / (w12.x * w0.y + w0.x * w12.y + w12.x * w12.y + w3.x * w12.y + w12.x * w3.y), 0);
}

float4 F(Texture2D<float4> f, float2 p) { return f.SampleLevel(LinearClamp, p * fieldUv, 0); }

// pa, pb: proc px positions (continuous, pixel centres at .5)
float Score(float2 pa, float2 pb)
{
    float s = 0;
    [unroll] for (int i = 0; i < 5; ++i)
        s += abs(LumA.SampleLevel(LinearClamp, (pa + TAP[i]) * gInvProc, 0) - LumB.SampleLevel(LinearClamp, (pb + TAP[i]) * gInvProc, 0));
    return s / 5.0;
}

float Inside(float2 p) { return (all(p >= 0) && all(p <= float2(procSize))) ? 1.0 : 0.0; }

static float3 gCol;
static float gW;
static float gBest;   // lowest score of the warped hypotheses

void Add(float2 pa, float2 pb, float cA, float cB, float bias)
{
    float t = phase;
    cA *= Inside(pa); cB *= Inside(pb);
    float both = Inside(pa) * Inside(pb);
    float e = both > 0 ? Score(pa, pb) : 0.05;
    gBest = min(gBest, e);
    float w = (min(cA, cB) + misc.y) / ((e + bias + misc.x) * (e + bias + misc.x));
    float wa = (1 - t) * (cA + 1e-3), wb = t * (cB + 1e-3);
    float3 ca = Cubic(FrameA, pa * gInvProc * float2(capSize));
    float3 cb = Cubic(FrameB, pb * gInvProc * float2(capSize));
    gCol += w * (ca * wa + cb * wb) / (wa + wb);
    gW += w;
}

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= capSize.x || id.y >= capSize.y) return;
    float t = phase;
    gInvProc = 1.0 / float2(procSize);
    float2 x = (float2(id.xy) + 0.5) * float2(procSize) / float2(capSize);   // proc px
    gCol = 0; gW = 0; gBest = 1;

    // A -> B lookup
    float2 v = F(FieldF, x).xy;
    [loop] for (uint i = 0; i < fpIters; ++i) v = F(FieldF, x - t * v).xy;
    float2 pa = x - t * v, pb = x + (1 - t) * v;
    Add(pa, pb, F(FieldF, pa).w, F(FieldB, pb).w, 0);
    // B -> A lookup
    float2 g = F(FieldB, x).xy;
    [loop] for (uint j = 0; j < fpIters; ++j) g = F(FieldB, x - (1 - t) * g).xy;
    pb = x - (1 - t) * g; pa = x + t * g;
    Add(pa, pb, F(FieldF, pa).w, F(FieldB, pb).w, 0);
    if ((flags & F_HYPO) != 0)
    {
        static const float2 NB[4] = { float2(1, 0), float2(-1, 0), float2(0, 1), float2(0, -1) };
        [loop] for (int k = 0; k < 4; ++k)
        {
            float2 s = x + NB[k] * misc.z;
            float2 u = F(FieldF, s - t * F(FieldF, s).xy).xy;
            pa = x - t * u; pb = x + (1 - t) * u;
            Add(pa, pb, F(FieldF, pa).w, F(FieldB, pb).w, 0.002);
        }
    }
    float3 o = gCol / max(gW, 1e-9);
    float s0 = Score(x, x);
    if (s0 < misc.w && s0 <= gBest) o = FrameB.Load(int3(id.xy, 0)).rgb;
    if ((flags & F_HOLD) != 0 && Hold.SampleLevel(LinearClamp, (float2(id.xy) + 0.5) / float2(capSize), 0) > 0.5)
        o = FrameB.Load(int3(id.xy, 0)).rgb;
    Out[id.xy] = Finish(float4(o, 1));
}
