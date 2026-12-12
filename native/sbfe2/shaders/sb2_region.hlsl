// Regional mismatch, step 1: one value per tile of blockSize analysis pixels.
// x = mean motion-compensated window error, y = mean error at zero motion.
#include "sb2_common.hlsli"

Texture2D<float>  SrcL  : register(t0);
Texture2D<float>  DstL  : register(t1);
Texture2D<float4> Field : register(t2);   // fused field (z = window error)
RWTexture2D<float2> OutTile : register(u0);

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= gridSize.x || id.y >= gridSize.y) return;
    float e = 0, z = 0;
    uint n = blockSize / 2;
    [loop] for (uint y = 0; y < n; ++y)
        [loop] for (uint x = 0; x < n; ++x)
        {
            int2 p = min(int2(id.xy * blockSize + uint2(x, y) * 2), int2(procSize) - 1);
            float4 f = Field.SampleLevel(LinearClamp, (float2(p) + 0.5) * fieldUv, 0);
            e += f.z;
            z += abs(SrcL.Load(int3(p, 0)) - DstL.Load(int3(p, 0)));
        }
    OutTile[id.xy] = float2(e, z) / float(n * n);
}
