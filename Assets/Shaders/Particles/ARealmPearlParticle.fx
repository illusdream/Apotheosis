float4x4 uTransformMatrix;

// A 界通用菱形珠光微粒（纯解析 45° 菱形 SDF + 共享珠光 LUT + 世界网格 3主1副 四角双色珠光 + 粒子局部等比整数像素 BiDirDiagBayer 4x4 半调瓦解 + 双 Pass）
float uWorldPixelSize;
float uColorGridSize;
float uTintRatio;
float uWhiteCore;
float uBloomIntensity;

// 粒子局部等比像素半调调制参数（由 ../Common/Halftone.fxh 评估；uHalftoneFloor >= 1.0 时无分支退化为纯平滑）
float uHalftoneInvSize;
float uHalftoneLumaWeight;
float uHalftoneAlphaWeight;
float uHalftoneRangeMin;
float uHalftoneRangeMax;
float uHalftoneFloor;

#include "../Common/Halftone.fxh"

texture2D uImage0; // ARealmPearlescentLut.png（A 界共享四段珠光循环 1D LUT，LinearWrap；MainPass/BloomPass 均从 s0 起连续绑定）
sampler2D uSampler0 : register(s0) = sampler_state
{
    Texture = <uImage0>;
};

texture2D uImage1; // Halftone_BiDirDiagBayer_4x4.png（A 界定制无缝 4x4 半调阈值图，PointWrap；MainPass 连续使用 s0/s1）
sampler2D uSampler1 : register(s1) = sampler_state
{
    Texture = <uImage1>;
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
    // InstCustom: [x=seed(0..1), y=保留(0), z=life(0..1), w=brightness(含可选细胞闪烁倍率)]
    float4 TransformCol0 : TEXCOORD2;
    float4 TransformCol1 : TEXCOORD3;
    float4 TransformCol2 : TEXCOORD4;
    float4 InstColor     : TEXCOORD5;
    float4 InstCustom    : TEXCOORD6;
};

struct VSOutput
{
    float4 Position  : POSITION0;
    float4 Color     : COLOR0;    // rgb 含亮度/闪烁倍率，a 含生命周期淡入淡出
    float4 LocalGrid : TEXCOORD0; // [xy=粒子局部等比像素坐标 localPx, zw=整数对齐后的像素宽高 gridSize]
    float4 ColorLut  : TEXCOORD1; // [x=primaryT, y=secondaryT, z=副色角cx(0/1), w=副色角cy(0/1)]
};

VSOutput VS_Instanced(VSInstancedInput input)
{
    float seed = input.InstCustom.x;
    float life = saturate(input.InstCustom.z);
    float brightness = max(input.InstCustom.w, 0.0);

    // 提取实例 2D 世界基向量与中心坐标（InstanceData.From2D: Col0=(m11,m21,0,tx), Col1=(m12,m22,0,ty)）
    float2 uAxis = float2(input.TransformCol0.x, input.TransformCol1.x);
    float2 vAxis = float2(input.TransformCol0.y, input.TransformCol1.y);
    float2 centerWorld = float2(input.TransformCol0.w, input.TransformCol1.w);

    float4 localPos = float4(input.Position, 1.0);
    float worldZ = dot(localPos, input.TransformCol2);
    float2 worldXY = centerWorld + input.Position.x * uAxis + input.Position.y * vAxis;

    // 精确提取当前粒子真实世界像素宽高并取整格，生成 1:1 等比局部像素坐标（非等比拉伸如 6x16 星针依然保持正方像素格）
    float safePx = max(uWorldPixelSize, 0.25);
    float2 worldSizePx = float2(max(length(uAxis), safePx), max(length(vAxis), safePx));
    float2 gridSize = max(floor(worldSizePx / safePx + 0.5), 1.0);
    float2 localPx = input.TexCoord * gridSize;

    // 世界网格 3主1副 四角双色珠光相位（VS 无分支哈希预计算，同区域主色统一不杂乱）
    float2 worldGrid = floor(centerWorld / max(uColorGridSize, 4.0));
    float gridHue = frac(sin(dot(worldGrid, float2(127.1, 311.7))) * 43758.5453);
    float hash2 = frac(sin(dot(worldGrid + seed * 19.37, float2(269.5, 183.3))) * 43758.5453);
    float cornerHash = frac(sin(dot(worldGrid * 0.73 + float2(seed * 53.1, seed * 97.7), float2(419.2, 371.9))) * 43758.5453);

    float primaryT = frac(gridHue + (seed - 0.5) * 0.16);
    float secondaryT = frac(primaryT + 0.24 + hash2 * 0.10);

    float cornerIdx = floor(cornerHash * 4.0);
    float secCx = step(0.5, frac(cornerIdx * 0.5));
    float secCy = step(1.5, cornerIdx);

    // 生命周期淡入淡出：前半段维持高能实心菱晶，后半段平滑下穿 0.50 驱动整颗菱形进入半调瓦解
    float lifeFade = smoothstep(0.0, 0.07, life) * (1.0 - smoothstep(0.35, 1.0, life));
    float4 baseCol = input.Color * input.InstColor;

    VSOutput output;
    output.Position = mul(float4(worldXY, worldZ, 1.0), uTransformMatrix);
    output.Color = float4(baseCol.rgb * brightness, baseCol.a * lifeFade);
    output.LocalGrid = float4(localPx, gridSize);
    output.ColorLut = float4(primaryT, secondaryT, secCx, secCy);
    return output;
}

void EvaluatePearlParticle(VSOutput input, out float mask, out float whiteBlend, out float3 softPearl, out float3 finalPearl, out float3 coolWhite)
{
    // 1. 粒子局部等比整数像素对齐 + 纯解析 45° 旋转正方形（菱形 SDF）
    float2 sizePx = max(input.LocalGrid.zw, 1.0);
    float2 snappedLocalUv = (floor(input.LocalGrid.xy) + 0.5) / sizePx;
    float2 centered = snappedLocalUv * 2.0 - 1.0;
    float diamondDist = abs(centered.x) + abs(centered.y);

    float rawDistMask = saturate(1.0 - diamondDist);
    clip(rawDistMask - 0.002);

    // 凸幂顶 1 - d^3.6：中心饱满透亮、外沿干脆利落收边，避免 0 处 pow(0, p) 的 SM 3.0 log2(0) NaN 隐患
    mask = saturate(1.0 - pow(max(diamondDist, 1e-4), 3.6));

    // 2. 3主1副 四角双线性珠光混合（采样 s0 = ARealmPearlescentLut）
    float3 rawPrimary = tex2D(uSampler0, float2(input.ColorLut.x, 0.5)).rgb;
    float3 rawSecondary = tex2D(uSampler0, float2(input.ColorLut.y, 0.5)).rgb;

    float rawSecWeight = lerp(1.0 - snappedLocalUv.x, snappedLocalUv.x, input.ColorLut.z) * lerp(1.0 - snappedLocalUv.y, snappedLocalUv.y, input.ColorLut.w);
    float secWeight = saturate(rawSecWeight * 1.45);
    float3 vividPearl = lerp(rawPrimary, rawSecondary, secWeight);

    // 温和冷瓷白中心 + 克制四段珠光外圈，杜绝糖果色感与死白过曝
    coolWhite = float3(0.96, 0.98, 1.00);
    softPearl = lerp(coolWhite, vividPearl, saturate(uTintRatio));
    whiteBlend = smoothstep(saturate(uWhiteCore), 0.96, mask);
    finalPearl = lerp(softPearl, coolWhite, whiteBlend * 0.46);
}

float4 PS_PearlMain(VSOutput input) : COLOR0
{
    float mask;
    float whiteBlend;
    float3 softPearl;
    float3 finalPearl;
    float3 coolWhite;
    EvaluatePearlParticle(input, mask, whiteBlend, softPearl, finalPearl, coolWhite);

    float rawAlpha = saturate(mask * input.Color.a);
    clip(rawAlpha - 0.004);

    float3 finalRgb = finalPearl * input.Color.rgb;
    float outAlpha = ApplyWorldHalftoneAlpha(uSampler1, input.LocalGrid.xy, uHalftoneInvSize, finalRgb, rawAlpha,
        uHalftoneLumaWeight, uHalftoneAlphaWeight, uHalftoneRangeMin, uHalftoneRangeMax, uHalftoneFloor);
    clip(outAlpha - 0.004);

    // BlendState.Additive (SourceAlpha, One) 非预乘输出，不做硬提亮避免三通道顶爆截断成纯白
    return float4(finalRgb, outAlpha);
}

float4 PS_PearlBloom(VSOutput input) : COLOR0
{
    float mask;
    float whiteBlend;
    float3 softPearl;
    float3 finalPearl;
    float3 coolWhite;
    EvaluatePearlParticle(input, mask, whiteBlend, softPearl, finalPearl, coolWhite);

    float bloomAlpha = saturate(pow(saturate(mask), 1.20) * input.Color.a);
    clip(bloomAlpha - 0.004);

    // 柔和 softPearl 驱动通透珠光微晕，中心白核保底权重放宽至 40% 兼顾外圈珠光优先与钻核通透亮度
    float coreBloomWeight = lerp(1.0, 0.40, whiteBlend) * 2.5;
    float3 bloomTint = lerp(softPearl, coolWhite, whiteBlend * 0.15);
    float3 bloomRgb = bloomTint * input.Color.rgb * (max(uBloomIntensity, 0.0) * coreBloomWeight);
    return float4(bloomRgb, bloomAlpha);
}

technique InstancedTech
{
    pass MainPass
    {
        VertexShader = compile vs_3_0 VS_Instanced();
        PixelShader = compile ps_3_0 PS_PearlMain();
    }

    pass BloomPass
    {
        VertexShader = compile vs_3_0 VS_Instanced();
        PixelShader = compile ps_3_0 PS_PearlBloom();
    }
}
