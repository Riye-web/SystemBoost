// Variant A: fixed-ratio blend of the pair at the phase (no motion).
#include "sb2_common.hlsli"
#include "sb2_out.hlsli"

Texture2D<float4> FrameA : register(t0);
Texture2D<float4> FrameB : register(t1);

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= capSize.x || id.y >= capSize.y) return;
    Out[id.xy] = Finish(lerp(FrameA.Load(int3(id.xy, 0)), FrameB.Load(int3(id.xy, 0)), phase));
}
