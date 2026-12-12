// Frame -> luma at analysis resolution (box average of the covered pixels).
#include "sb2_common.hlsli"

Texture2D<float4> Src : register(t0);
RWTexture2D<float> Dst : register(u0);

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= procSize.x || id.y >= procSize.y) return;
    uint fx = max(1u, capSize.x / procSize.x);
    uint fy = max(1u, capSize.y / procSize.y);
    float s = 0;
    [loop] for (uint y = 0; y < fy; ++y)
        [loop] for (uint x = 0; x < fx; ++x)
        {
            uint2 p = min(uint2(id.x * fx + x, id.y * fy + y), capSize - 1);
            s += LumaOf(Src.Load(int3(p, 0)).rgb);
        }
    Dst[id.xy] = s / float(fx * fy);
}
