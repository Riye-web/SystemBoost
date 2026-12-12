// Puts a finished frame into the output window: copied pixel for pixel, or enlarged
// (Catmull-Rom, Keys 1981, with an unsharp term limited to the local range), and the
// mouse pointer on top when the window is enlarged.
cbuffer C : register(b0)
{
    float2 picPos, picSize;
    float2 srcSize; float sharp; float scale;
    float2 curPos, curSize;
};
Texture2D<float4> Src : register(t0);
Texture2D<float4> Cur : register(t1);
SamplerState LinearClamp : register(s0);

float3 Cubic(float2 p)   // p in source pixels
{
    float2 c = floor(p - 0.5) + 0.5, f = p - c;
    float2 w0 = f * (-0.5 + f * (1 - 0.5 * f)), w1 = 1 + f * f * (1.5 * f - 2.5);
    float2 w2 = f * (0.5 + f * (2 - 1.5 * f)), w3 = f * f * (0.5 * f - 0.5);
    float2 w12 = w1 + w2;
    float2 p0 = (c - 1) / srcSize, p12 = (c + w2 / w12) / srcSize, p3 = (c + 2) / srcSize;
    float3 s = 0;
    s += Src.SampleLevel(LinearClamp, float2(p12.x, p0.y), 0).rgb * w12.x * w0.y;
    s += Src.SampleLevel(LinearClamp, float2(p0.x, p12.y), 0).rgb * w0.x * w12.y;
    s += Src.SampleLevel(LinearClamp, p12, 0).rgb * w12.x * w12.y;
    s += Src.SampleLevel(LinearClamp, float2(p3.x, p12.y), 0).rgb * w3.x * w12.y;
    s += Src.SampleLevel(LinearClamp, float2(p12.x, p3.y), 0).rgb * w12.x * w3.y;
    float w = w12.x * w0.y + w0.x * w12.y + w12.x * w12.y + w3.x * w12.y + w12.x * w3.y;
    return saturate(s / w);
}

float4 main(float4 pos : SV_Position) : SV_Target
{
    float2 q = pos.xy - picPos;
    float3 o = 0;
    if (all(q >= 0) && all(q < picSize))
    {
        if (scale == 0) o = Src.Load(int3(q, 0)).rgb;
        else
        {
            float2 k = srcSize / picSize, p = q * k;
            o = Cubic(p);
            if (sharp > 0)
            {
                float3 a = Cubic(p + float2(k.x, 0)), b = Cubic(p - float2(k.x, 0)), c = Cubic(p + float2(0, k.y)), d = Cubic(p - float2(0, k.y));
                float3 lo = min(o, min(min(a, b), min(c, d))), hi = max(o, max(max(a, b), max(c, d)));
                o = clamp(o + sharp * (o - 0.25 * (a + b + c + d)), lo, hi);
            }
        }
    }
    float2 m = q - curPos;
    if (curSize.x > 0 && all(m >= 0) && all(m < curSize))
    {
        float4 c = Cur.SampleLevel(LinearClamp, m / curSize, 0);
        o = c.a < 0 ? lerp(o, 1 - o, -c.a) : lerp(o, c.rgb, c.a);
    }
    return float4(o, 1);
}
