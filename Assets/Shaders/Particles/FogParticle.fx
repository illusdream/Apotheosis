float4x4 uTransformMatrix;

// 雾粒子风格、世界像素对齐、径向防硬边、FBM 扭曲与消融控制参数
float uWorldPixelSize;
float uPosterizeSteps;
float uAlphaGain;
float uRadialFadeStart;
float uVelocityScale;
float uVelocityDissolveStrength;
float uDissolveSoftness;
float uFadeInEnd;
float uEdgeNoiseStrength;
float uEdgeNoiseScale;
float uWarpStrength;
float uWarpNoiseScale;

texture2D uImage0;
sampler2D uSampler0 : register(s0) = sampler_state
{
    Texture = <uImage0>;
};

#include "../Common/WorldLighting.fxh"

sampler2D uWorldLightSampler : register(s1) = sampler_state
{
    Texture = <uWorldLightMap>;
};

struct VSInstancedInput
{
    // Stream 0: UnifiedVertex
    float3 Position      : POSITION0;
    float3 Normal        : NORMAL0;
    float4 Color         : COLOR0;
    float2 TexCoord      : TEXCOORD0;
    float4 Custom        : TEXCOORD1;

    // Stream 1: InstanceData (3x4 仿射矩阵 + Color + Custom)
    // InstCustom: [x=形态帧号(0..3)+小数部异或种子, y=Life(0..1), z=世界速度X, w=世界速度Y]
    float4 TransformCol0 : TEXCOORD2;
    float4 TransformCol1 : TEXCOORD3;
    float4 TransformCol2 : TEXCOORD4;
    float4 InstColor     : TEXCOORD5;
    float4 InstCustom    : TEXCOORD6;
};

struct VSOutput
{
    float4 Position : POSITION0;
    float4 Color    : COLOR0;
    float4 UvWorld  : TEXCOORD0; // [xy=localUv, zw=worldPosXY]
    float4 FogData  : TEXCOORD1; // [x=frameIndex+seed, y=lifeStep, z=localVelX, w=localVelY]
    float4 InvAxes  : TEXCOORD2; // [xy=invU, zw=invV] 用于将对齐后的世界坐标差值反算为局部 UV
    float2 Center   : TEXCOORD3; // 粒子面片中心世界坐标
    float2 LightUV  : TEXCOORD4; // 世界光照纹理坐标
};

float hash21(float2 p)
{
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

float valueNoise2D(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    float2 u = f * f * (3.0 - 2.0 * f);
    float a = hash21(i);
    float b = hash21(i + float2(1.0, 0.0));
    float c = hash21(i + float2(0.0, 1.0));
    float d = hash21(i + float2(1.0, 1.0));
    return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
}

// 3 层八度 FBM（归一化至 [0, 1]，SM 3.0 轻量展开）
float fbm3(float2 p)
{
    float sum = valueNoise2D(p) * 0.5;
    p = p * 2.03 + float2(17.1, 31.7);
    sum += valueNoise2D(p) * 0.25;
    p = p * 2.05 + float2(43.3, 13.9);
    sum += valueNoise2D(p) * 0.125;
    return sum * 1.1428571; // 1.0 / 0.875
}

VSOutput VS_Instanced(VSInstancedInput input)
{
    float4 localPos = float4(input.Position, 1.0);
    float3 worldPos = float3(
        dot(localPos, input.TransformCol0),
        dot(localPos, input.TransformCol1),
        dot(localPos, input.TransformCol2));

    // 提取面片 2D 世界基向量及其 2x2 逆矩阵对偶轴，供 PS 将世界网格中心坐标无损转回旋转/缩放后的局部 UV
    float2 uAxis = float2(input.TransformCol0.x, input.TransformCol1.x);
    float2 vAxis = float2(input.TransformCol0.y, input.TransformCol1.y);
    float det = uAxis.x * vAxis.y - uAxis.y * vAxis.x;
    float safeDet = abs(det) > 1e-5 ? det : (det < 0.0 ? -1e-5 : 1e-5);
    float invDet = 1.0 / safeDet;
    float2 invU = float2(vAxis.y, -vAxis.x) * invDet;
    float2 invV = float2(-uAxis.y, uAxis.x) * invDet;

    // 将世界速度投影至面片局部单位轴，保证粒子旋转时风向消融与流动扭曲始终严格对齐世界运动方向
    float2 axisX = uAxis / max(length(uAxis), 1e-5);
    float2 axisY = vAxis / max(length(vAxis), 1e-5);
    float2 worldVel = input.InstCustom.zw;
    float2 localVel = float2(dot(worldVel, axisX), dot(worldVel, axisY));

    VSOutput output;
    output.Position = mul(float4(worldPos, 1.0), uTransformMatrix);
    output.Color = input.Color * input.InstColor;
    output.UvWorld = float4(input.TexCoord, worldPos.xy);
    output.FogData = float4(input.InstCustom.x, input.InstCustom.y, localVel.x, localVel.y);
    output.InvAxes = float4(invU, invV);
    output.Center = float2(input.TransformCol0.w, input.TransformCol1.w);
    output.LightUV = ComputeWorldLightUV(worldPos.xy);
    return output;
}

float4 PS_Fog(VSOutput input) : COLOR0
{
    // 1. 无分支世界空间像素对齐（中心差值法）：规避 SM 3.0 preshader 下 if (uWorldPixelSize > 0.25) 失效，
    // 量化世界坐标到纯平网格中心再反算局部 UV，杜绝依赖 frac 偏移抵消产生的周期锯齿网格
    float useSnap = step(0.25, uWorldPixelSize);
    float safePx = max(uWorldPixelSize, 0.25);
    float2 snappedWorld = (floor(input.UvWorld.zw / safePx) + 0.5) * safePx;
    float2 relWorld = snappedWorld - input.Center;
    float2 snappedUv = float2(dot(relWorld, input.InvAxes.xy), dot(relWorld, input.InvAxes.zw)) + 0.5;
    float2 localUv = lerp(input.UvWorld.xy, snappedUv, useSnap);

    float inBounds = step(0.0, localUv.x) * step(localUv.x, 1.0) * step(0.0, localUv.y) * step(localUv.y, 1.0);
    clip(inBounds - 0.5);

    // 2. 径向软边遮罩（基于未扭曲 localUv 计算，保证扭曲绝不会把浓雾拉到面片边界产生硬切边）
    float2 centered = localUv - 0.5;
    float radialDist = length(centered) * 2.0;
    float radialMask = 1.0 - smoothstep(uRadialFadeStart, 1.0, radialDist);
    clip(radialMask - 0.001);

    // 3. 解析形态帧号、异或种子、Life 与局部速度，生成基于 Seed + 速度平流的 FBM UV 扭曲偏移
    float frameIndex = floor(clamp(input.FogData.x, 0.0, 3.999));
    float particleSeed = frac(input.FogData.x);
    float lifeStep = saturate(input.FogData.y);

    float2 localVel = input.FogData.zw;
    float speed = length(localVel);
    float speedFactor = saturate(speed / max(uVelocityScale, 1.0));
    float2 velDir = speed > 0.001 ? (localVel / speed) : float2(0.0, 0.0);

    float2 seedOffset = float2(particleSeed * 37.17, frac(particleSeed * 19.31) * 53.73);
    float2 flowOffset = -velDir * (lifeStep * speedFactor * 1.4);

    float fbmPrimary = 0.5;
    float2 sampleUv = localUv;
    if (uWarpStrength > 0.0005)
    {
        float2 warpCoord = localUv * max(uWarpNoiseScale, 0.5) + seedOffset + flowOffset;
        fbmPrimary = fbm3(warpCoord);
        float fbmSecondary = fbm3(warpCoord + float2(11.3, 27.9));
        float warpAmp = uWarpStrength * (1.0 + speedFactor * 0.5);
        sampleUv = localUv + (float2(fbmPrimary, fbmSecondary) - 0.5) * warpAmp;
    }

    // 4. 映射到 1x4 竖排图集并钳位单帧内缩 1px，确保 UV 扭曲绝不渗入相邻形态帧
    float safeU = clamp(sampleUv.x, 0.004, 0.996);
    float safeV = clamp(sampleUv.y, 0.004, 0.996);
    float2 atlasUv = float2(safeU, (frameIndex + safeV) * 0.25);

    float density = saturate(tex2D(uSampler0, atlasUv).a * uAlphaGain) * radialMask;

    // 5. Life 作为消融 Step + 迎风前缘强消融 / 顺风尾缘弱消融
    float fadeIn = smoothstep(0.0, max(uFadeInEnd, 0.001), lifeStep);
    float dissolveProgress = saturate((lifeStep - uFadeInEnd) / max(1.0 - uFadeInEnd, 0.001));

    float dirProj = clamp(dot(centered, velDir) * 2.0, -1.0, 1.0); // +1 = 迎风前缘, -1 = 顺风尾缘
    float windBias = (dirProj * 0.55 + 0.30) * speedFactor * uVelocityDissolveStrength;
    float baseThreshold = dissolveProgress * (1.0 + 0.30 * speedFactor * uVelocityDissolveStrength);
    float threshold = max(0.0, baseThreshold + windBias);

    float baseDissolve = smoothstep(threshold, threshold + max(uDissolveSoftness, 0.001), density);

    // 6. 消散边缘带噪声扰动：约束在几何外缘（及生命末期）按 lerp(-value, value) 叠回，保护雾团核心不断开
    float finalDissolve = baseDissolve;
    if (uEdgeNoiseStrength > 0.001)
    {
        float noiseScale = max(uEdgeNoiseScale, 0.5);
        float nCoarse = uWarpStrength > 0.0005 ? fbmPrimary : valueNoise2D(localUv * noiseScale + seedOffset + flowOffset);
        float nFine = hash21(floor(localUv * (noiseScale * 3.0) + seedOffset));
        float noise01 = lerp(nCoarse, nFine, 0.35);

        float outerEdgeMask = smoothstep(0.28, 0.78, radialDist);
        float lateDissolveMask = smoothstep(0.65, 0.95, dissolveProgress);
        float edgeMask = max(outerEdgeMask, lateDissolveMask);

        float edgeBand = 4.0 * baseDissolve * (1.0 - baseDissolve) * edgeMask;
        float noiseDelta = lerp(-uEdgeNoiseStrength, uEdgeNoiseStrength, noise01);
        finalDissolve = saturate(baseDissolve + noiseDelta * edgeBand);
    }

    float tailFade = 1.0 - smoothstep(0.90, 1.0, lifeStep);
    float mask = finalDissolve * density * fadeIn * tailFade;

    // 7. 无分支色阶量化 (Posterize)
    float usePosterize = step(0.5, uPosterizeSteps);
    float safeSteps = max(uPosterizeSteps, 1.0);
    mask = lerp(mask, floor(mask * safeSteps + 0.5) / safeSteps, usePosterize);

    clip(mask - 0.001);
    // 额外寿命透明度乘数：按 lerp(lifeStep, 1.0, 0.3) 叠乘到最终 Alpha/预乘颜色上，仅对 RGB 叠乘原版世界光照保持预乘 Alpha 语义
    float lifeAlpha = lerp(lifeStep, 1.0, 0.3);
    float4 result = input.Color * (mask * lifeAlpha);
    result.rgb *= SampleWorldLight(uWorldLightSampler, input.LightUV);
    return result;
}

technique InstancedTech
{
    pass DefaultPass
    {
        VertexShader = compile vs_3_0 VS_Instanced();
        PixelShader = compile ps_3_0 PS_Fog();
    }
}
