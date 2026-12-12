// Regional mismatch, step 2: wide average of both directions' tiles -> hold weight 0..1.
// High only where a whole neighbourhood has no usable match (a cut, or a part of the
// picture that was replaced). It changes how pixels there are composed, nothing else.
// misc.x / misc.y = error where the weight starts / is full, misc.z = required share of the zero-motion error.
#include "sb2_common.hlsli"

Texture2D<float2> TileF : register(t0);
Texture2D<float2> TileB : register(t1);
RWTexture2D<float> OutHold : register(u0);

[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= gridSize.x || id.y >= gridSize.y) return;
    float2 s = 0;
    float ws = 0;
    int R = radius;
    [loop] for (int y = -R; y <= R; ++y)
        [loop] for (int x = -R; x <= R; ++x)
        {
            int2 p = int2(id.xy) + int2(x, y);
            if (any(p < 0) || any(p >= int2(gridSize))) continue;
            float w = 1.0 - float(x * x + y * y) / float(2 * (R + 1) * (R + 1));
            s += w * 0.5 * (TileF.Load(int3(p, 0)) + TileB.Load(int3(p, 0)));
            ws += w;
        }
    s /= max(ws, 1e-6);
    float a = smoothstep(misc.x, misc.y, s.x);
    float b = smoothstep(misc.z, misc.z + 0.1, s.x / max(s.y, 1e-4));
    OutHold[id.xy] = a * b;
}
