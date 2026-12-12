// Forward-backward consistency for a vector field on a cell grid (cell = blockSize
// proc px; dense fields use 1). conf = match confidence * exp(-(|v + o(c + v)| / sigma)^2).
#include "sb2_common.hlsli"

Texture2D<float4> Self  : register(t0);
Texture2D<float4> Other : register(t1);
RWTexture2D<float4> OutField : register(u0);

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= gridSize.x || id.y >= gridSize.y) return;
    float4 s = Self.Load(int3(id.xy, 0));
    float cell = float(blockSize);
    float2 c = (float2(id.xy) + 0.5) * cell;          // proc px
    float2 uv = (c + s.xy) / (cell * float2(gridSize));
    float2 o = Other.SampleLevel(LinearClamp, uv, 0).xy;
    float err = length(s.xy + o);
    float sig = (fbSigma + fbSigmaK * length(s.xy));
    float k = err / sig;
    OutField[id.xy] = float4(s.xy, s.z, s.w * exp(-k * k));
}
