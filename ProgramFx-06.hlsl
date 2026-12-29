// CPU/lab Program processing contract for a future D3D11 host.
// Read a B8G8R8A8_UNORM SRV as RGBA. Write a separate R8G8B8A8_UNORM UAV.
// Authorization, texture lifetime, fences and timestamp ownership belong to Studio.
Texture2D<float4> Source : register(t0);
Texture3D<float4> Lut : register(t1);
RWTexture2D<float4> Program : register(u0);
SamplerState LinearClamp : register(s0);

cbuffer Profile : register(b0)
{
    uint2 Raster;
    float Zoom;
    float LensStrength;
    float TanHalfFov;
    float Brightness;
    float Contrast;
    float Saturation;
    float2 MotionOffset;
    float LutStrength;
    float LutSide;
    float3 LutMinimum;
    float UseProfile;
    float3 LutInverseDomain;
    float Padding;
    float4 ColorGain;
};

[numthreads(16, 16, 1)]
void Main(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= Raster)) return;
    if (UseProfile < 0.5)
    {
        Program[id.xy] = Source.Load(int3(id.xy, 0));
        return;
    }

    float2 size = float2(Raster);
    float aspect = size.x / size.y;
    float2 ray = ((float2(id.xy) + 0.5) / size * 2.0 - 1.0) * float2(aspect, 1.0) / max(Zoom, 1.0);
    float radius = length(ray);
    if (LensStrength > 0.0 && radius > 0.00001 && TanHalfFov > 0.0)
    {
        float corrected = atan(radius * TanHalfFov) / atan(TanHalfFov);
        ray *= lerp(1.0, corrected / radius, LensStrength);
    }
    float2 uv = (ray / float2(aspect, 1.0) + 1.0) * 0.5 + MotionOffset;
    float2 border = 0.5 / size;
    float3 color = 0.0;
    if (all(uv >= border - 0.000001) && all(uv <= 1.0 - border + 0.000001))
    {
        color = Source.SampleLevel(LinearClamp, uv, 0).rgb;
        color = (color - 0.5) * Contrast + 0.5 + Brightness;
        float luma = dot(color, float3(0.2126, 0.7152, 0.0722));
        color = lerp(luma.xxx, color, Saturation) * ColorGain.rgb;
        if (LutStrength > 0.0 && LutSide >= 2.0)
        {
            float3 lutUv = saturate((color - LutMinimum) * LutInverseDomain);
            color = lerp(color, Lut.SampleLevel(LinearClamp, (lutUv * (LutSide - 1.0) + 0.5) / LutSide, 0).rgb, LutStrength);
        }
    }

    Program[id.xy] = float4(saturate(color), 1.0);
}
