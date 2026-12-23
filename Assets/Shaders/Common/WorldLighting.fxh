#ifndef APOTHEOSIS_WORLD_LIGHTING_FXH
#define APOTHEOSIS_WORLD_LIGHTING_FXH

// 世界光照纹理公共参数（采样器由具体 .fx 按连续寄存器自行绑定，避免跳槽）
texture2D uWorldLightMap;
float4 uWorldLightBounds; // xy = 世界原点偏移 (px), zw = 覆盖尺寸倒数 (1/w, 1/h)

float2 ComputeWorldLightUV(float2 worldPos)
{
    return (worldPos - uWorldLightBounds.xy) * uWorldLightBounds.zw;
}

float3 SampleWorldLight(sampler2D lightSampler, float2 lightUV)
{
    return tex2D(lightSampler, lightUV).rgb;
}

#endif
