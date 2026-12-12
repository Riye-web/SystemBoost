// Backward field from the forward field (one-direction modes): for a cell at
// position c in the newer frame find y with y + F(y) = c (fixed point), B(c) = -F(y).
#include "sb2_common.hlsli"

Texture2D<float4> Fwd : register(t0);
RWTexture2D<float4> OutField : register(u0);

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= gridSize.x || id.y >= gridSize.y) return;
    float cell = float(blockSize);
    float2 c = (float2(id.xy) + 0.5) * cell;
    float2 norm = 1.0 / (cell * float2(gridSize));
    float4 f = Fwd.SampleLevel(LinearClamp, c * norm, 0);
    [loop] for (uint i = 0; i < 3; ++i) f = Fwd.SampleLevel(LinearClamp, (c - f.xy) * norm, 0);
    OutField[id.xy] = float4(-f.xy, f.z, f.w);
}
