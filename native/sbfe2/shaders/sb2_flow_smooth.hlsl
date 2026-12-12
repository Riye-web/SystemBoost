// Variant C, step 3: variational refinement, one Jacobi iteration of a
// linearized brightness-constancy + edge-aware smoothness energy around the
// densified flow U0 (Horn & Schunck 1981, with a robust Charbonnier data weight
// as in Brox et al. 2004 and image-driven smoothness weights).
#include "sb2_common.hlsli"

Texture2D<float4> Ucur : register(t0);
Texture2D<float4> U0   : register(t1);
Texture2D<float>  SrcL : register(t2);
Texture2D<float>  DstL : register(t3);
RWTexture2D<float4> OutFlow : register(u0);

float I0(int2 p) { return SrcL.Load(int3(clamp(p, int2(0, 0), int2(lvlSize) - 1), 0)); }
float I1(float2 q) { return DstL.SampleLevel(LinearClamp, (q + 0.5) / float2(lvlSize), 0); }

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= lvlSize.x || id.y >= lvlSize.y) return;
    int2 x = int2(id.xy);
    float4 u0 = U0.Load(int3(x, 0));
    float c = I0(x);
    float es = misc.x;
    int2 nb[4] = { int2(1, 0), int2(-1, 0), int2(0, 1), int2(0, -1) };
    float2 ub = 0;
    float ws = 0;
    [unroll] for (int k = 0; k < 4; ++k)
    {
        int2 n = clamp(x + nb[k], int2(0, 0), int2(lvlSize) - 1);
        float w = exp(-abs(I0(n) - c) / es);
        ub += w * Ucur.Load(int3(n, 0)).xy;
        ws += w;
    }
    ub /= max(ws, 1e-6);
    float2 q = float2(x) + u0.xy;
    float iw = I1(q);
    float2 g = 0.5 * float2(I1(q + float2(1, 0)) - I1(q - float2(1, 0)), I1(q + float2(0, 1)) - I1(q - float2(0, 1)));
    float it = iw - c;
    float2 db = ub - u0.xy;
    float r = it + dot(g, db);
    float eps = 0.02;
    float wd = rsqrt(r * r / (eps * eps) + 1.0);
    float2 du = db - wd * g * r / (alpha * alpha + wd * dot(g, g));
    float2 u = u0.xy + du;
    OutFlow[id.xy] = float4(u, u0.z, u0.w);
}
