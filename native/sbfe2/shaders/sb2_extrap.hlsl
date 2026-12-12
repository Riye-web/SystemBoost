// Variant D: prediction past the newest frame B at fraction p of the next interval.
// v = motion over the last interval seen at B (negated B->A field), a = change of
// motion against the previous interval; displacement over p:
//   d = p * (v + alpha * a * (p + 1) / 2)   (constant acceleration, damped by alpha)
// Backward lookup y = x - d(y) by fixed point, output B(y); low confidence falls back to B(x).
#include "sb2_common.hlsli"
#include "sb2_out.hlsli"

Texture2D<float4> FrameB  : register(t0);
Texture2D<float4> FieldB  : register(t1);   // B -> A at B positions (this pair), proc px
Texture2D<float4> FieldBp : register(t2);   // previous pair's B -> A (at A positions)

float4 F(Texture2D<float4> f, float2 p) { return f.SampleLevel(LinearClamp, p * fieldUv, 0); }

float2 Disp(float2 y, float p, out float conf)
{
    float4 b = F(FieldB, y);
    float2 v = -b.xy;
    conf = b.w;
    float2 a = 0;
    if ((flags & F_TEMPORAL) != 0)
    {
        a = v + F(FieldBp, y - v).xy;
        float lim = 0.5 * length(v) + 1.0;
        float la = length(a);
        if (la > lim) a *= lim / la;
    }
    return p * (v + alpha * a * (p + 1) * 0.5);
}

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= capSize.x || id.y >= capSize.y) return;
    float2 x = (float2(id.xy) + 0.5) * float2(procSize) / float2(capSize);
    float conf;
    float2 d = Disp(x, phase, conf);
    [loop] for (uint i = 0; i < fpIters; ++i) d = Disp(x - d, phase, conf);
    float4 o = FrameB.SampleLevel(LinearClamp, (x - d) / float2(procSize), 0);
    if (conf < 0.1) o = FrameB.Load(int3(id.xy, 0));
    Out[id.xy] = Finish(o);
}
