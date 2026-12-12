// Output target type: unorm (R8G8B8A8 / R10G10B10A2) or float (R16G16B16A16).
#ifdef SB_OUT_FLOAT
RWTexture2D<float4> Out : register(u0);
float4 Finish(float4 o) { return float4(max(o.rgb, 0), 1); }
#else
RWTexture2D<unorm float4> Out : register(u0);
float4 Finish(float4 o) { return float4(saturate(o.rgb), 1); }
#endif
