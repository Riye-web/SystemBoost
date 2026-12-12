// 2x box downsample of a luma level (lvlSize = destination size).
#include "sb2_common.hlsli"

Texture2D<float> Src : register(t0);
RWTexture2D<float> Dst : register(u0);

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= lvlSize.x || id.y >= lvlSize.y) return;
    uint w, h;
    Src.GetDimensions(w, h);
    int2 p = int2(id.xy) * 2;
    int2 m = int2(w, h) - 1;
    Dst[id.xy] = 0.25 * (Src.Load(int3(min(p, m), 0)) + Src.Load(int3(min(p + int2(1, 0), m), 0)) +
                         Src.Load(int3(min(p + int2(0, 1), m), 0)) + Src.Load(int3(min(p + int2(1, 1), m), 0)));
}
