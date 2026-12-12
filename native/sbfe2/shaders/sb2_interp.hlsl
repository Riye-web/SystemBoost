// Single-hypothesis interpolation at the fixed phase t between A (t = 0) and B (t = 1)
// (baseline for variants B and C): fixed-point lookup in both fields and a blend
// weighted by (1-t) : t and each side's confidence.
#include "sb2_common.hlsli"
#include "sb2_out.hlsli"

Texture2D<float4> FrameA : register(t0);
Texture2D<float4> FrameB : register(t1);
Texture2D<float4> FieldF : register(t2);
Texture2D<float4> FieldB : register(t3);
Texture2D<float>  LumA   : register(t4);
Texture2D<float>  LumB   : register(t5);
Texture2D<float>  Hold   : register(t6);

float4 F(Texture2D<float4> f, float2 p) { return f.SampleLevel(LinearClamp, p * fieldUv, 0); }
float Inside(float2 p) { return (all(p >= 0) && all(p <= float2(procSize))) ? 1.0 : 0.0; }

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= capSize.x || id.y >= capSize.y) return;
    float t = phase;
    float2 inv = 1.0 / float2(procSize);
    float2 x = (float2(id.xy) + 0.5) * float2(procSize) / float2(capSize);
    float2 f = F(FieldF, x).xy, g = F(FieldB, x).xy;
    [loop] for (uint i = 0; i < fpIters; ++i)
    {
        f = F(FieldF, x - t * f).xy;
        g = F(FieldB, x - (1 - t) * g).xy;
    }
    float2 pa = x - t * f, pb = x - (1 - t) * g;
    float wA = (1 - t) * (F(FieldF, pa).w * Inside(pa) + 1e-4);
    float wB = t * (F(FieldB, pb).w * Inside(pb) + 1e-4);
    float3 o = (FrameA.SampleLevel(LinearClamp, pa * inv, 0).rgb * wA + FrameB.SampleLevel(LinearClamp, pb * inv, 0).rgb * wB) / (wA + wB);
    if ((flags & F_HOLD) != 0 && Hold.SampleLevel(LinearClamp, (float2(id.xy) + 0.5) / float2(capSize), 0) > 0.5)
        o = FrameB.Load(int3(id.xy, 0)).rgb;
    Out[id.xy] = Finish(float4(o, 1));
}
